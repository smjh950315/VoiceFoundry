using System.Text;
using FFMpegAdaptor.Native;
using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Processing.Extraction.FFmpeg;

/// <summary>Extracts normalized WAV audio through the native FFmpeg wrapper.</summary>
public sealed class FFmpegAudioExtractor : IAudioExtractor
{
    private const ulong SegmentDurationMillis = 10_000;
    private const int FileBufferSize = 64 * 1024;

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

            using var media = new NativeAudioDecoder();
            var requestedFormat = GetRequestedFormat(arguments.AudioCodec);
            EnsureNativeSuccess(
                media.SetAudioFormat(arguments.SampleRate, arguments.Channels, requestedFormat),
                "configure audio format");

            EnsureNativeSuccess(media.Load(sourcePath), "load media");

            EnsureNativeSuccess(media.TryGetAudioFormat(out var audioFormat), "read audio format");

            ValidateConfiguredFormat(
                arguments.SampleRate,
                arguments.Channels,
                requestedFormat,
                audioFormat);

            EnsureNativeSuccess(media.TryGetTotalDuration(out var durationMillis), "read media duration");

            if (durationMillis == 0)
            {
                return WorkerResult<AudioArtifact>.Failed(
                    "The source media has no decodable audio duration.",
                    "EmptyAudio");
            }

            var bytesPerSample = GetBytesPerSample(audioFormat.Format);
            var blockAlign = checked(audioFormat.Channels * bytesPerSample);
            var dataBytes = ExtractAudio(
                media,
                outputPath,
                durationMillis,
                audioFormat,
                blockAlign,
                cancellationToken);

            if (dataBytes == 0)
            {
                return WorkerResult<AudioArtifact>.Failed(
                    "The source media produced no audio samples.",
                    "EmptyAudio");
            }

            completed = true;
            var extractedDuration = TimeSpan.FromSeconds(
                dataBytes / (double)blockAlign / audioFormat.SampleRate);
            var artifact = new AudioArtifact
            {
                Path = outputPath,
                SampleRate = audioFormat.SampleRate,
                Channels = audioFormat.Channels,
                Duration = extractedDuration,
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
        NativeAudioDecoder media,
        string outputPath,
        ulong durationMillis,
        NativeAudioFormat audioFormat,
        int blockAlign,
        CancellationToken cancellationToken)
    {
        using var output = new FileStream(
            outputPath,
            FileMode.Create,
            FileAccess.ReadWrite,
            FileShare.Read,
            FileBufferSize,
            FileOptions.SequentialScan);

        output.Position = 44;
        ulong offsetMillis = 0;
        ulong dataBytes = 0;
        ulong perFetchMillis = SegmentDurationMillis;

        while (offsetMillis < durationMillis)
        {
            var remaining = durationMillis - offsetMillis;
            // when the remaining duration is in 1X~2X perfetch, split in two segments
            if (perFetchMillis * 1 < remaining && remaining < perFetchMillis * 2)
                perFetchMillis = (remaining % 2 == 0 ? (remaining / 2) : ((remaining + 1) / 2));

            cancellationToken.ThrowIfCancellationRequested();

            var requestedDuration = Math.Min(
                perFetchMillis,
                durationMillis - offsetMillis);

            EnsureNativeSuccess(
                media.TryGetAudioSegment(
                    offsetMillis,
                    out var segment,
                    out var fetchedDurationMillis,
                    requestedDuration),
                "decode audio segment");

            if (segment is null || segment.Data.Length == 0)
            {
                throw new InvalidDataException(
                    "The native decoder reported duration but returned no audio data.");
            }

            if (segment.Data.Length % blockAlign != 0)
            {
                throw new InvalidDataException(
                    "The native audio segment is not aligned to a complete sample frame.");
            }

            output.Write(segment.Data, 0, segment.Data.Length);
            dataBytes = checked(dataBytes + (ulong)segment.Data.Length);

            // A decoder may return a valid short final segment because codec delay and
            // time-base rounding make the stream slightly shorter than container duration.
            // Persist those samples, then stop instead of issuing a tiny EOF request.
            if (fetchedDurationMillis < requestedDuration)
            {
                break;
            }

            offsetMillis = checked(offsetMillis + fetchedDurationMillis);
        }

        WriteWaveHeader(output, audioFormat, dataBytes);
        output.Flush(flushToDisk: true);
        return dataBytes;
    }

    private static void WriteWaveHeader(
        FileStream output,
        NativeAudioFormat audioFormat,
        ulong dataBytes)
    {
        if (dataBytes > uint.MaxValue - 36)
        {
            throw new InvalidDataException("The extracted audio exceeds the classic WAV size limit.");
        }

        var bytesPerSample = GetBytesPerSample(audioFormat.Format);
        var blockAlign = checked(audioFormat.Channels * bytesPerSample);
        var formatTag = audioFormat.Format == NativeSampleFormat.F32 ? (ushort)3 : (ushort)1;
        var bitsPerSample = checked((ushort)(bytesPerSample * 8));

        output.Position = 0;
        using var writer = new BinaryWriter(output, Encoding.ASCII, leaveOpen: true);
        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(checked((uint)(36 + dataBytes)));
        writer.Write(Encoding.ASCII.GetBytes("WAVE"));
        writer.Write(Encoding.ASCII.GetBytes("fmt "));
        writer.Write((uint)16);
        writer.Write(formatTag);
        writer.Write(checked((ushort)audioFormat.Channels));
        writer.Write((uint)audioFormat.SampleRate);
        writer.Write(checked((uint)(audioFormat.SampleRate * blockAlign)));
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
        NativeAudioFormat actualFormat)
    {
        if (requestedSampleRate != actualFormat.SampleRate || requestedChannels != actualFormat.Channels)
        {
            throw new InvalidOperationException(
                $"The native decoder returned {actualFormat.SampleRate} Hz/{actualFormat.Channels} channels after format configuration, " +
                $"but {requestedSampleRate} Hz/{requestedChannels} channels were requested.");
        }

        if (requestedFormat != actualFormat.Format)
        {
            throw new InvalidOperationException(
                $"The native decoder returned {actualFormat.Format} after format configuration, " +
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

    private static void EnsureNativeSuccess(bool success, string operation)
    {
        if (success)
        {
            return;
        }

        var detail = NativeAudioDecoder.LastError;
        var suffix = string.IsNullOrWhiteSpace(detail) ? string.Empty : $": {detail}";
        throw new InvalidOperationException(
            $"Native FFmpeg failed to {operation}{suffix}");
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
