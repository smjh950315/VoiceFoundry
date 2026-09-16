using System.Text;
using FFMpegAdaptor.Native;
using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Processing.Extraction.FFmpeg;

/// <summary>Extracts normalized WAV audio through the native FFmpeg wrapper.</summary>
public sealed class FFmpegAudioExtractor : IAudioExtractor
{
    private const int DecodeBufferSampleFrames = 4096;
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

            var bytesPerSample = GetBytesPerSample(audioFormat.Format);
            var blockAlign = checked(audioFormat.Channels * bytesPerSample);
            var extraction = ExtractAudio(
                media,
                outputPath,
                audioFormat,
                blockAlign,
                cancellationToken);

            if (extraction.DataBytes == 0 || extraction.SampleFrames == 0)
            {
                return WorkerResult<AudioArtifact>.Failed(
                    "The source media produced no audio samples.",
                    "EmptyAudio");
            }

            completed = true;
            var extractedDuration = TimeSpan.FromSeconds(
                extraction.SampleFrames / (double)audioFormat.SampleRate);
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

    private static AudioExtractionResult ExtractAudio(
        NativeAudioDecoder media,
        string outputPath,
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
        ulong dataBytes = 0;
        ulong sampleFrames = 0;
        using var reader = media.OpenSequentialAudioReader();
        ValidateConfiguredFormat(
            audioFormat.SampleRate,
            audioFormat.Channels,
            audioFormat.Format,
            reader.Format);
        if (reader.BytesPerFrame != blockAlign)
        {
            throw new InvalidDataException(
                "The sequential decoder returned an unexpected packed sample-frame size.");
        }

        var buffer = new byte[checked(DecodeBufferSampleFrames * blockAlign)];

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var framesRead = reader.ReadAudio(buffer, cancellationToken);
            if (framesRead == 0)
            {
                break;
            }

            var bytesRead = checked(framesRead * blockAlign);
            output.Write(buffer, 0, bytesRead);
            sampleFrames = checked(sampleFrames + (ulong)framesRead);
            dataBytes = checked(dataBytes + (ulong)bytesRead);
        }

        if (reader.DecodedSampleFrames != sampleFrames)
        {
            throw new InvalidDataException(
                "The sequential decoder's final sample count does not match the written WAV data.");
        }

        WriteWaveHeader(output, audioFormat, dataBytes);
        output.Flush(flushToDisk: true);
        return new AudioExtractionResult(dataBytes, sampleFrames);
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

    private sealed record AudioExtractionResult(ulong DataBytes, ulong SampleFrames);
}
