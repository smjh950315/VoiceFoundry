using System.Runtime.InteropServices;
using System.Text;
using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Workers.FFmpeg;

/// <summary>Extracts normalized WAV audio through the native FFmpeg wrapper.</summary>
public sealed class FFmpegAudioExtractor : IAudioExtractor
{
    private const ulong SegmentDurationMillis = 10_000;
    private const int CopyBufferSize = 64 * 1024;

    public string Name => "ffmpeg.native";

    public PipelineStage Stage => PipelineStage.Extract;

    public Task<WorkerResult<AudioArtifact>> RunAsync(
        ExtractAudioArguments arguments,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        return Task.Run(
            () => RunCore(arguments, cancellationToken),
            CancellationToken.None);
    }

    private static WorkerResult<AudioArtifact> RunCore(
        ExtractAudioArguments arguments,
        CancellationToken cancellationToken)
    {
        string? outputPath = null;
        var completed = false;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            ValidateArguments(arguments);

            var sourcePath = Path.GetFullPath(arguments.Source.Path);
            if (!File.Exists(sourcePath))
            {
                return WorkerResult<AudioArtifact>.Failed(
                    $"Source media was not found: {sourcePath}",
                    "SourceNotFound");
            }

            outputPath = BuildOutputPath(arguments);
            Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);

            using var media = NativeMediaHandle.Create();
            var requestedFormat = GetRequestedFormat(arguments.AudioCodec);
            EnsureNativeResult(
                media,
                NativeMethods.MediaSetAudioFormat(
                    media,
                    arguments.SampleRate,
                    arguments.Channels,
                    requestedFormat),
                "configure audio format");

            EnsureNativeResult(
                media,
                NativeMethods.MediaLoad(media, sourcePath),
                "load media");

            EnsureNativeResult(
                media,
                NativeMethods.MediaGetAudioFormat(media, out var sampleRate, out var channels, out var format),
                "read audio format");

            ValidateConfiguredFormat(
                arguments.SampleRate,
                arguments.Channels,
                requestedFormat,
                sampleRate,
                channels,
                format);

            EnsureNativeResult(
                media,
                NativeMethods.MediaGetTotalDuration(media, out var durationMillis),
                "read media duration");

            if (durationMillis == 0)
            {
                return WorkerResult<AudioArtifact>.Failed(
                    "The source media has no decodable audio duration.",
                    "EmptyAudio");
            }

            var bytesPerSample = GetBytesPerSample(format);
            var blockAlign = checked(channels * bytesPerSample);
            var dataBytes = ExtractAudio(
                media,
                outputPath,
                durationMillis,
                sampleRate,
                channels,
                format,
                blockAlign,
                cancellationToken);

            if (dataBytes == 0)
            {
                return WorkerResult<AudioArtifact>.Failed(
                    "The source media produced no audio samples.",
                    "EmptyAudio");
            }

            completed = true;
            var artifact = new AudioArtifact
            {
                Path = outputPath,
                SampleRate = sampleRate,
                Channels = channels,
                Duration = TimeSpan.FromMilliseconds(checked((long)durationMillis)),
            };

            return WorkerResult<AudioArtifact>.Completed(artifact);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return WorkerResult<AudioArtifact>.Failed(
                $"{exception.Message}",
                exception.GetType().Name);
        }
        finally
        {
            if (!completed && outputPath is not null)
            {
                TryDelete(outputPath);
            }
        }
    }

    private static ulong ExtractAudio(
        NativeMediaHandle media,
        string outputPath,
        ulong durationMillis,
        int sampleRate,
        int channels,
        NativeSampleFormat format,
        int blockAlign,
        CancellationToken cancellationToken)
    {
        using var output = new FileStream(
            outputPath,
            FileMode.Create,
            FileAccess.ReadWrite,
            FileShare.Read,
            CopyBufferSize,
            FileOptions.SequentialScan);

        output.Position = 44;
        var copyBuffer = new byte[CopyBufferSize];
        ulong offsetMillis = 0;
        ulong dataBytes = 0;

        while (offsetMillis < durationMillis)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var requestedDuration = Math.Min(
                SegmentDurationMillis,
                durationMillis - offsetMillis);

            NativeAudioSegment segment = default;
            try
            {
                var result = NativeMethods.MediaGetAudioSegment(
                    media,
                    offsetMillis,
                    requestedDuration,
                    out segment,
                    out var fetchedDurationMillis);

                EnsureNativeResult(media, result, "decode audio segment");

                if (fetchedDurationMillis == 0)
                {
                    break;
                }

                if (segment.DataSize == 0 || segment.Data == IntPtr.Zero)
                {
                    throw new InvalidDataException(
                        "The native decoder reported duration but returned no audio data.");
                }

                if (segment.DataSize % (ulong)blockAlign != 0)
                {
                    throw new InvalidDataException(
                        "The native audio segment is not aligned to a complete sample frame.");
                }

                WriteNativeBuffer(output, segment.Data, segment.DataSize, copyBuffer);
                dataBytes = checked(dataBytes + segment.DataSize);
                offsetMillis = checked(offsetMillis + fetchedDurationMillis);
            }
            finally
            {
                NativeMethods.MediaFreeAudioSegment(ref segment);
            }
        }

        WriteWaveHeader(output, sampleRate, channels, format, dataBytes);
        output.Flush(flushToDisk: true);
        return dataBytes;
    }

    private static void WriteNativeBuffer(
        FileStream output,
        IntPtr source,
        ulong length,
        byte[] buffer)
    {
        ulong copied = 0;
        var sourceAddress = source.ToInt64();

        while (copied < length)
        {
            var count = checked((int)Math.Min((ulong)buffer.Length, length - copied));
            var address = new IntPtr(checked(sourceAddress + (long)copied));
            Marshal.Copy(address, buffer, 0, count);
            output.Write(buffer, 0, count);
            copied += (ulong)count;
        }
    }

    private static void WriteWaveHeader(
        FileStream output,
        int sampleRate,
        int channels,
        NativeSampleFormat format,
        ulong dataBytes)
    {
        if (dataBytes > uint.MaxValue - 36)
        {
            throw new InvalidDataException("The extracted audio exceeds the classic WAV size limit.");
        }

        var bytesPerSample = GetBytesPerSample(format);
        var blockAlign = checked(channels * bytesPerSample);
        var formatTag = format == NativeSampleFormat.F32 ? (ushort)3 : (ushort)1;
        var bitsPerSample = checked((ushort)(bytesPerSample * 8));

        output.Position = 0;
        using var writer = new BinaryWriter(output, Encoding.ASCII, leaveOpen: true);
        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(checked((uint)(36 + dataBytes)));
        writer.Write(Encoding.ASCII.GetBytes("WAVE"));
        writer.Write(Encoding.ASCII.GetBytes("fmt "));
        writer.Write((uint)16);
        writer.Write(formatTag);
        writer.Write(checked((ushort)channels));
        writer.Write((uint)sampleRate);
        writer.Write(checked((uint)(sampleRate * blockAlign)));
        writer.Write(checked((ushort)blockAlign));
        writer.Write(bitsPerSample);
        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write(checked((uint)dataBytes));
        writer.Flush();
    }

    private static void ValidateArguments(ExtractAudioArguments arguments)
    {
        if (string.IsNullOrWhiteSpace(arguments.Source.Path))
        {
            throw new ArgumentException("A source media path is required.", nameof(arguments));
        }

        if (string.IsNullOrWhiteSpace(arguments.OutputDirectory))
        {
            throw new ArgumentException("An output directory is required.", nameof(arguments));
        }

        if (arguments.SampleRate <= 0 || arguments.Channels <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(arguments),
                "Sample rate and channel count must be positive.");
        }
    }

    private static void ValidateConfiguredFormat(
        int requestedSampleRate,
        int requestedChannels,
        NativeSampleFormat requestedFormat,
        int sampleRate,
        int channels,
        NativeSampleFormat format)
    {
        if (requestedSampleRate != sampleRate || requestedChannels != channels)
        {
            throw new InvalidOperationException(
                $"The native decoder returned {sampleRate} Hz/{channels} channels after format configuration, " +
                $"but {requestedSampleRate} Hz/{requestedChannels} channels were requested.");
        }

        if (requestedFormat != format)
        {
            throw new InvalidOperationException(
                $"The native decoder returned {format} after format configuration, " +
                $"but {requestedFormat} was requested.");
        }
    }

    private static NativeSampleFormat GetRequestedFormat(string audioCodec)
    {
        return audioCodec.Trim().ToLowerInvariant() switch
        {
            "pcm_s16le" => NativeSampleFormat.S16,
            "pcm_s32le" => NativeSampleFormat.S32,
            "pcm_f32le" => NativeSampleFormat.F32,
            _ => throw new NotSupportedException(
                $"Unsupported audio codec '{audioCodec}'. " +
                "Supported values are pcm_s16le, pcm_s32le, and pcm_f32le."),
        };
    }

    private static string BuildOutputPath(ExtractAudioArguments arguments)
    {
        var sourceName = Path.GetFileNameWithoutExtension(
            arguments.Source.FileName ?? arguments.Source.Path);
        sourceName = SanitizeFileName(string.IsNullOrWhiteSpace(sourceName) ? "audio" : sourceName);

        var sourceId = SanitizeFileName(
            string.IsNullOrWhiteSpace(arguments.Source.Id) ? "source" : arguments.Source.Id);

        return Path.Combine(
            Path.GetFullPath(arguments.OutputDirectory),
            $"{sourceName}_{sourceId}.wav");
    }

    private static string SanitizeFileName(string value)
    {
        var invalidCharacters = Path.GetInvalidFileNameChars();
        var builder = new StringBuilder(value.Length);
        foreach (var character in value)
        {
            builder.Append(invalidCharacters.Contains(character) ? '_' : character);
        }

        return builder.ToString();
    }

    private static int GetBytesPerSample(NativeSampleFormat format) => format switch
    {
        NativeSampleFormat.S16 => 2,
        NativeSampleFormat.S32 or NativeSampleFormat.F32 => 4,
        _ => throw new NotSupportedException($"Unsupported native sample format: {format}."),
    };

    private static void EnsureNativeResult(
        NativeMediaHandle media,
        NativeMediaResult result,
        string operation)
    {
        if (result == NativeMediaResult.Ok)
        {
            return;
        }

        var detail = NativeMethods.GetLastError(media);
        var suffix = string.IsNullOrWhiteSpace(detail) ? string.Empty : $": {detail}";
        throw new InvalidOperationException(
            $"Native FFmpeg failed to {operation} ({result}){suffix}");
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Preserve the original worker failure if cleanup also fails.
        }
    }
}
