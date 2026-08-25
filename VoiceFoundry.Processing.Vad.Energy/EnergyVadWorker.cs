using System.Buffers.Binary;
using System.Text.Json;
using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Processing.Vad.Energy;

/// <summary>Runs an explicit, dependency-free RMS-energy VAD over normalized WAV audio.</summary>
public sealed class EnergyVadWorker : IVadWorker
{
    private const double FrameDurationMilliseconds = 20.0;

    public string Name => "vad.energy";

    public PipelineStage Stage => PipelineStage.Vad;

    public Task<WorkerResult<IReadOnlyList<SpeechInterval>>> RunAsync(
        VadArguments arguments,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        return Task.Run(
            () => RunCore(arguments, cancellationToken),
            CancellationToken.None);
    }

    private static WorkerResult<IReadOnlyList<SpeechInterval>> RunCore(
        VadArguments arguments,
        CancellationToken cancellationToken)
    {
        try
        {
            ValidateArguments(arguments);
            cancellationToken.ThrowIfCancellationRequested();

            var wave = ReadWave(arguments.InputAudio.Path);
            if (wave.SampleRate != arguments.SampleRate)
            {
                throw new InvalidDataException(
                    $"The energy backend does not resample audio. The input is {wave.SampleRate} Hz, " +
                    $"but {arguments.SampleRate} Hz was requested.");
            }

            var energies = CalculateFrameEnergies(wave, cancellationToken);
            var intervals = BuildIntervals(
                energies,
                wave.SampleRate,
                wave.SampleCount,
                arguments,
                cancellationToken);

            var outputPath = Path.GetFullPath(arguments.OutputPath);
            Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
            File.WriteAllText(
                outputPath,
                JsonSerializer.Serialize(intervals, new JsonSerializerOptions(JsonSerializerDefaults.Web)
                {
                    WriteIndented = true,
                }));

            return WorkerResult<IReadOnlyList<SpeechInterval>>.Completed(
                intervals,
                $"Energy VAD produced {intervals.Count} speech interval(s).");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return WorkerResult<IReadOnlyList<SpeechInterval>>.Failed(
                exception.Message,
                exception.GetType().Name);
        }
    }

    private static void ValidateArguments(VadArguments arguments)
    {
        if (!string.Equals(arguments.Backend, "energy", StringComparison.OrdinalIgnoreCase))
        {
            throw new NotSupportedException(
                $"VAD backend '{arguments.Backend}' is not implemented by {nameof(EnergyVadWorker)}. " +
                "Select the explicit 'energy' development backend.");
        }

        if (string.IsNullOrWhiteSpace(arguments.InputAudio.Path))
            throw new ArgumentException("An input audio path is required.", nameof(arguments));
        if (!File.Exists(arguments.InputAudio.Path))
            throw new FileNotFoundException("The input audio artifact was not found.", arguments.InputAudio.Path);
        if (string.IsNullOrWhiteSpace(arguments.OutputPath))
            throw new ArgumentException("A VAD output path is required.", nameof(arguments));
        if (arguments.SampleRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(arguments.SampleRate));
        if (arguments.Threshold is < 0 or > 1)
            throw new ArgumentOutOfRangeException(nameof(arguments.Threshold), "Threshold must be between 0 and 1.");
        if (arguments.MinSpeechDurationMilliseconds <= 0 || arguments.MinSilenceDurationMilliseconds < 0)
            throw new ArgumentOutOfRangeException(nameof(arguments), "VAD duration thresholds are invalid.");
    }

    private static WaveInfo ReadWave(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length < 12 ||
            !IsAscii(bytes, 0, "RIFF") ||
            !IsAscii(bytes, 8, "WAVE"))
        {
            throw new InvalidDataException("The input audio is not a RIFF/WAVE file.");
        }

        ushort format = 0;
        ushort channels = 0;
        int sampleRate = 0;
        ushort blockAlign = 0;
        ushort bitsPerSample = 0;
        var dataOffset = -1;
        var dataLength = 0;

        var offset = 12;
        while (offset + 8 <= bytes.Length)
        {
            var chunkLength = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset + 4, 4)));
            var chunkDataOffset = offset + 8;
            if (chunkDataOffset > bytes.Length || chunkLength > bytes.Length - chunkDataOffset)
                throw new InvalidDataException("The WAVE chunk extends beyond the file.");

            if (IsAscii(bytes, offset, "fmt ") && chunkLength >= 16)
            {
                format = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(chunkDataOffset, 2));
                channels = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(chunkDataOffset + 2, 2));
                sampleRate = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(chunkDataOffset + 4, 4)));
                blockAlign = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(chunkDataOffset + 12, 2));
                bitsPerSample = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(chunkDataOffset + 14, 2));
            }
            else if (IsAscii(bytes, offset, "data"))
            {
                dataOffset = chunkDataOffset;
                dataLength = chunkLength;
            }

            offset = checked(chunkDataOffset + chunkLength + (chunkLength & 1));
        }

        if (format is not (1 or 3) || channels == 0 || sampleRate <= 0 || blockAlign == 0 || bitsPerSample == 0)
            throw new InvalidDataException("The WAVE format is unsupported. Expected PCM or IEEE float audio.");
        if (dataOffset < 0 || dataLength == 0)
            throw new InvalidDataException("The WAVE file has no audio data chunk.");
        if (dataLength % blockAlign != 0)
            throw new InvalidDataException("The WAVE data is not aligned to complete sample frames.");
        if (format == 3 && bitsPerSample != 32)
            throw new InvalidDataException("Only 32-bit IEEE float WAVE audio is supported.");
        if (format == 1 && bitsPerSample is not (8 or 16 or 24 or 32))
            throw new InvalidDataException("The PCM bit depth is unsupported.");

        return new WaveInfo(
            bytes,
            format,
            channels,
            sampleRate,
            blockAlign,
            bitsPerSample,
            dataOffset,
            dataLength / blockAlign);
    }

    private static double[] CalculateFrameEnergies(WaveInfo wave, CancellationToken cancellationToken)
    {
        var bytesPerSample = wave.BitsPerSample / 8;
        var samplesPerFrame = Math.Max(1, (int)Math.Round(wave.SampleRate * FrameDurationMilliseconds / 1000.0));
        var frameCount = (wave.SampleCount + samplesPerFrame - 1) / samplesPerFrame;
        var energies = new double[frameCount];

        for (var frame = 0; frame < frameCount; frame++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var firstSample = frame * samplesPerFrame;
            var sampleCount = Math.Min(samplesPerFrame, wave.SampleCount - firstSample);
            double sumSquares = 0;
            var valueCount = 0;

            for (var sample = 0; sample < sampleCount; sample++)
            {
                var sampleOffset = wave.DataOffset + ((firstSample + sample) * wave.BlockAlign);
                for (var channel = 0; channel < wave.Channels; channel++)
                {
                    var valueOffset = sampleOffset + (channel * bytesPerSample);
                    var value = ReadSample(wave, valueOffset);
                    sumSquares += value * value;
                    valueCount++;
                }
            }

            energies[frame] = valueCount == 0 ? 0 : Math.Sqrt(sumSquares / valueCount);
        }

        return energies;
    }

    private static IReadOnlyList<SpeechInterval> BuildIntervals(
        IReadOnlyList<double> energies,
        int sampleRate,
        int sampleCount,
        VadArguments arguments,
        CancellationToken cancellationToken)
    {
        var active = energies.Select(energy => energy >= arguments.Threshold).ToArray();
        var minimumSpeechFrames = Math.Max(
            1,
            (int)Math.Ceiling(arguments.MinSpeechDurationMilliseconds / FrameDurationMilliseconds));
        var minimumSilenceFrames = Math.Max(
            0,
            (int)Math.Ceiling(arguments.MinSilenceDurationMilliseconds / FrameDurationMilliseconds));

        var runs = FindRuns(active, cancellationToken)
            .Where(run => run.Length >= minimumSpeechFrames)
            .ToList();
        var merged = new List<FrameRun>();
        foreach (var run in runs)
        {
            if (merged.Count == 0 || run.Start - merged[^1].End > minimumSilenceFrames)
            {
                merged.Add(run);
            }
            else
            {
                merged[^1] = new FrameRun(merged[^1].Start, run.End);
            }
        }

        var intervals = new List<SpeechInterval>(merged.Count);
        for (var index = 0; index < merged.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var run = merged[index];
            var startSeconds = run.Start * FrameDurationMilliseconds / 1000.0;
            var endSeconds = Math.Min(
                sampleCount / (double)sampleRate,
                run.End * FrameDurationMilliseconds / 1000.0);
            var maxEnergy = 0.0;
            for (var frame = run.Start; frame < run.End; frame++)
                maxEnergy = Math.Max(maxEnergy, energies[frame]);

            intervals.Add(new SpeechInterval
            {
                Id = $"speech-{index + 1:0000}",
                StartSeconds = startSeconds,
                EndSeconds = endSeconds,
                SpeechProbability = Math.Clamp(maxEnergy, 0, 1),
            });
        }

        return intervals;
    }

    private static IReadOnlyList<FrameRun> FindRuns(
        IReadOnlyList<bool> active,
        CancellationToken cancellationToken)
    {
        var runs = new List<FrameRun>();
        var start = -1;
        for (var index = 0; index < active.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (active[index])
            {
                start = start < 0 ? index : start;
            }
            else if (start >= 0)
            {
                runs.Add(new FrameRun(start, index));
                start = -1;
            }
        }

        if (start >= 0)
            runs.Add(new FrameRun(start, active.Count));
        return runs;
    }

    private static double ReadSample(WaveInfo wave, int offset)
    {
        if (wave.Format == 3)
        {
            var value = BitConverter.Int32BitsToSingle(
                BinaryPrimitives.ReadInt32LittleEndian(wave.Bytes.AsSpan(offset, 4)));
            return double.IsFinite(value) ? Math.Clamp(value, -1, 1) : 0;
        }

        return wave.BitsPerSample switch
        {
            8 => (wave.Bytes[offset] - 128) / 128.0,
            16 => BinaryPrimitives.ReadInt16LittleEndian(wave.Bytes.AsSpan(offset, 2)) / 32768.0,
            24 => ReadInt24(wave.Bytes, offset) / 8_388_608.0,
            32 => BinaryPrimitives.ReadInt32LittleEndian(wave.Bytes.AsSpan(offset, 4)) / 2_147_483_648.0,
            _ => throw new InvalidDataException("The PCM bit depth is unsupported."),
        };
    }

    private static int ReadInt24(byte[] bytes, int offset)
    {
        var value = bytes[offset] | (bytes[offset + 1] << 8) | (bytes[offset + 2] << 16);
        return (value & 0x80_0000) != 0 ? value | unchecked((int)0xFF00_0000) : value;
    }

    private static bool IsAscii(byte[] bytes, int offset, string value)
    {
        if (offset < 0 || offset + value.Length > bytes.Length)
            return false;
        for (var index = 0; index < value.Length; index++)
        {
            if (bytes[offset + index] != value[index])
                return false;
        }
        return true;
    }

    private sealed record WaveInfo(
        byte[] Bytes,
        ushort Format,
        ushort Channels,
        int SampleRate,
        ushort BlockAlign,
        ushort BitsPerSample,
        int DataOffset,
        int SampleCount);

    private readonly record struct FrameRun(int Start, int End)
    {
        public int Length => End - Start;
    }
}
