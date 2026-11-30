using System.Buffers.Binary;
using System.Text;
using VoiceFoundry.OrtAdapter;
using VoiceFoundry.OrtAdapter.Implementation.Cyh;
using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Processing.Separation.CyhOrt;

/// <summary>Separates HT-Demucs stems through the CyhOrt ONNX adapter.</summary>
public sealed class DemucsVocalSeparator : IVocalSeparator
{
    private const int ModelSampleRate = 44_100;
    private const int ModelChannels = 2;
    private const int ModelSamples = 343_980;
    private const int StemCount = 4;
    private const int OverlapSamples = ModelSamples / 4;
    private const int StrideSamples = ModelSamples - OverlapSamples;
    private static readonly string[] StemNames = { "drums", "bass", "other", "vocals" };
    private readonly IOnnxSessionFactory _sessionFactory;

    public DemucsVocalSeparator()
        : this(CyhOrtSessionFactory.ForPolicy(OnnxSessionPolicy.CpuOnly))
    {
    }

    public DemucsVocalSeparator(IOnnxSessionFactory sessionFactory)
    {
        _sessionFactory = sessionFactory ?? throw new ArgumentNullException(nameof(sessionFactory));
    }

    public string Name => "separation.demucs.cyh-ort";

    public PipelineStage Stage => PipelineStage.Separate;

    public Task<WorkerResult<AudioArtifact>> RunAsync(
        SeparateAudioArguments arguments,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        return Task.Run(
            () => RunCore(arguments, cancellationToken),
            CancellationToken.None);
    }

    private WorkerResult<AudioArtifact> RunCore(
        SeparateAudioArguments arguments,
        CancellationToken cancellationToken)
    {
        string? outputPath = null;
        var completed = false;

        try
        {
            ValidateArguments(arguments);
            cancellationToken.ThrowIfCancellationRequested();

            var wave = ReadWave(arguments.InputAudio.Path);
            if (wave.SampleRate != ModelSampleRate)
            {
                throw new InvalidDataException(
                    $"HT-Demucs requires {ModelSampleRate} Hz input, but the artifact is {wave.SampleRate} Hz.");
            }

            var mix = ToStereoFloat(wave);
            outputPath = BuildOutputPath(arguments);
            Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);

            using var session = _sessionFactory.Create(
                arguments.ModelPath,
                OnnxSessionProfiles.Separation,
                "VoiceFoundry.Demucs");
            ValidateModel(session);
            var separated = Separate(session, mix, mix.Length / ModelChannels, arguments.Target, cancellationToken);
            WritePcm16Wave(outputPath, separated, mix.Length / ModelChannels);
            completed = true;

            return WorkerResult<AudioArtifact>.Completed(new AudioArtifact
            {
                Path = outputPath,
                SampleRate = ModelSampleRate,
                Channels = ModelChannels,
                Duration = TimeSpan.FromSeconds((mix.Length / ModelChannels) / (double)ModelSampleRate),
            }, $"HT-Demucs produced the '{arguments.Target}' stem.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return WorkerResult<AudioArtifact>.Failed(exception.Message, exception.GetType().Name);
        }
        finally
        {
            if (!completed && outputPath is not null)
                TryDelete(outputPath);
        }
    }

    private static void ValidateArguments(SeparateAudioArguments arguments)
    {
        if (!string.Equals(arguments.Backend, "cyh_ort", StringComparison.OrdinalIgnoreCase))
        {
            throw new NotSupportedException(
                $"Separation backend '{arguments.Backend}' is not implemented by {nameof(DemucsVocalSeparator)}. " +
                "Select the explicit 'cyh_ort' backend.");
        }

        if (!string.Equals(arguments.Model, "htdemucs", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("The CyhOrt separator currently supports only the 'htdemucs' model.");
        if (!string.Equals(arguments.Device, "auto", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(arguments.Device, "cpu", StringComparison.OrdinalIgnoreCase))
        {
            throw new NotSupportedException(
                $"CyhOrt execution providers are selected by host configuration; argument device '{arguments.Device}' is unsupported.");
        }
        if (arguments.SegmentSeconds is not null &&
            Math.Abs(arguments.SegmentSeconds.Value - (ModelSamples / (double)ModelSampleRate)) > 0.0001)
        {
            throw new ArgumentException(
                $"HT-Demucs requires {ModelSamples / (double)ModelSampleRate:0.0} second segments.",
                nameof(arguments.SegmentSeconds));
        }
        if (arguments.Shifts != 0 || arguments.ExtraArguments.Count != 0)
            throw new NotSupportedException("CyhOrt HT-Demucs does not support shifts or extra provider arguments.");
        if (string.IsNullOrWhiteSpace(arguments.InputAudio.Path) || !File.Exists(arguments.InputAudio.Path))
            throw new FileNotFoundException("The input audio artifact was not found.", arguments.InputAudio.Path);
        if (string.IsNullOrWhiteSpace(arguments.OutputDirectory))
            throw new ArgumentException("An output directory is required.", nameof(arguments));
        if (string.IsNullOrWhiteSpace(arguments.ModelPath) || !File.Exists(arguments.ModelPath))
            throw new FileNotFoundException("The ONNX model was not found.", arguments.ModelPath);
        if (Array.IndexOf(StemNames, arguments.Target.Trim().ToLowerInvariant()) < 0)
            throw new ArgumentException(
                $"Unsupported target '{arguments.Target}'. Expected one of: {string.Join(", ", StemNames)}.",
                nameof(arguments.Target));
    }

    internal static void ValidateModel(IOrtSession session)
    {
        if (session.Inputs.Count != 1)
            throw new InvalidDataException($"The HT-Demucs ONNX model must have exactly one input; found {session.Inputs.Count}.");

        var input = session.Inputs[0];
        if (!string.Equals(input.Name, "mix", StringComparison.Ordinal) ||
            input.ElementType != typeof(float) ||
            !input.Shape.SequenceEqual(new long[] { 1, ModelChannels, ModelSamples }))
        {
            throw new InvalidDataException(
                $"The ONNX input contract is unexpected: {input.Name} [{string.Join(",", input.Shape)}].");
        }

        var output = session.Outputs.FirstOrDefault(value => string.Equals(value.Name, "stems", StringComparison.Ordinal));
        if (output is null ||
            output.ElementType != typeof(float) ||
            !output.Shape.SequenceEqual(new long[] { 1, StemCount, ModelChannels, ModelSamples }))
        {
            throw new InvalidDataException("The ONNX output contract is not the expected htdemucs stems tensor.");
        }
    }

    private static float[] Separate(
        IOrtSession session,
        float[] mix,
        int sampleCount,
        string target,
        CancellationToken cancellationToken)
    {
        var targetIndex = Array.IndexOf(StemNames, target.Trim().ToLowerInvariant());
        var chunkCount = Math.Max(1, (sampleCount + StrideSamples - 1) / StrideSamples);
        var window = MakeWindow(ModelSamples, OverlapSamples);
        var separated = new float[ModelChannels * sampleCount];
        var weights = new float[sampleCount];
        var input = new float[ModelChannels * ModelSamples];
        var inputShape = new long[] { 1, ModelChannels, ModelSamples };

        for (var chunkIndex = 0; chunkIndex < chunkCount; chunkIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var start = chunkIndex * StrideSamples;
            var end = Math.Min(start + ModelSamples, sampleCount);
            var chunkLength = end - start;
            Array.Clear(input);
            for (var channel = 0; channel < ModelChannels; channel++)
            {
                Array.Copy(
                    mix,
                    channel * sampleCount + start,
                    input,
                    channel * ModelSamples,
                    chunkLength);
            }

            var result = session.RunFirstOutput([new OrtTensor(input, inputShape)]).GetData<float>();
            var expectedOutputLength = StemCount * ModelChannels * ModelSamples;
            if (result.Length != expectedOutputLength)
                throw new InvalidDataException("The ONNX stems output has an unexpected element count.");

            for (var sample = 0; sample < chunkLength; sample++)
            {
                var weight = window[sample];
                weights[start + sample] += weight;
                for (var channel = 0; channel < ModelChannels; channel++)
                {
                    var sourceIndex = ((targetIndex * ModelChannels + channel) * ModelSamples) + sample;
                    separated[channel * sampleCount + start + sample] += result[sourceIndex] * weight;
                }
            }
        }

        for (var sample = 0; sample < sampleCount; sample++)
        {
            var weight = Math.Max(weights[sample], 1e-8f);
            for (var channel = 0; channel < ModelChannels; channel++)
                separated[channel * sampleCount + sample] /= weight;
        }

        return separated;
    }

    private static float[] MakeWindow(int length, int overlap)
    {
        var window = Enumerable.Repeat(1f, length).ToArray();
        for (var index = 0; index < overlap; index++)
        {
            var fade = index / (float)overlap;
            window[index] = fade;
            window[length - overlap + index] = 1f - fade;
        }
        return window;
    }

    private static WaveInfo ReadWave(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length < 12 || !IsAscii(bytes, 0, "RIFF") || !IsAscii(bytes, 8, "WAVE"))
            throw new InvalidDataException("The input audio is not a RIFF/WAVE file.");

        ushort format = 0;
        ushort channels = 0;
        var sampleRate = 0;
        ushort blockAlign = 0;
        ushort bitsPerSample = 0;
        var dataOffset = -1;
        var dataLength = 0;
        var offset = 12;

        while (offset + 8 <= bytes.Length)
        {
            var chunkLength = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset + 4, 4)));
            var chunkOffset = offset + 8;
            if (chunkOffset > bytes.Length || chunkLength > bytes.Length - chunkOffset)
                throw new InvalidDataException("The WAVE chunk extends beyond the file.");

            if (IsAscii(bytes, offset, "fmt ") && chunkLength >= 16)
            {
                format = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(chunkOffset, 2));
                channels = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(chunkOffset + 2, 2));
                sampleRate = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(chunkOffset + 4, 4)));
                blockAlign = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(chunkOffset + 12, 2));
                bitsPerSample = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(chunkOffset + 14, 2));
            }
            else if (IsAscii(bytes, offset, "data"))
            {
                dataOffset = chunkOffset;
                dataLength = chunkLength;
            }

            offset = checked(chunkOffset + chunkLength + (chunkLength & 1));
        }

        if (format is not (1 or 3) || channels is < 1 or > 2 || sampleRate <= 0 || blockAlign == 0)
            throw new InvalidDataException("The WAVE format is unsupported. Expected mono/stereo PCM or float audio.");
        if (format == 3 && bitsPerSample != 32)
            throw new InvalidDataException("Only 32-bit IEEE float WAVE audio is supported.");
        if (format == 1 && bitsPerSample is not (8 or 16 or 24 or 32))
            throw new InvalidDataException("The PCM bit depth is unsupported.");
        if (dataOffset < 0 || dataLength == 0 || dataLength % blockAlign != 0)
            throw new InvalidDataException("The WAVE audio data is missing or not frame-aligned.");

        return new WaveInfo(bytes, format, channels, sampleRate, blockAlign, bitsPerSample, dataOffset, dataLength / blockAlign);
    }

    private static float[] ToStereoFloat(WaveInfo wave)
    {
        var bytesPerSample = wave.BitsPerSample / 8;
        var stereo = new float[ModelChannels * wave.SampleCount];
        for (var sample = 0; sample < wave.SampleCount; sample++)
        {
            var sourceOffset = wave.DataOffset + sample * wave.BlockAlign;
            for (var channel = 0; channel < ModelChannels; channel++)
            {
                var sourceChannel = Math.Min(channel, wave.Channels - 1);
                stereo[channel * wave.SampleCount + sample] = ReadSample(
                    wave,
                    sourceOffset + sourceChannel * bytesPerSample);
            }
        }
        return stereo;
    }

    private static float ReadSample(WaveInfo wave, int offset)
    {
        if (wave.Format == 3)
        {
            var value = BitConverter.Int32BitsToSingle(
                BinaryPrimitives.ReadInt32LittleEndian(wave.Bytes.AsSpan(offset, 4)));
            return float.IsFinite(value) ? Math.Clamp(value, -1f, 1f) : 0f;
        }

        return wave.BitsPerSample switch
        {
            8 => (wave.Bytes[offset] - 128) / 128f,
            16 => BinaryPrimitives.ReadInt16LittleEndian(wave.Bytes.AsSpan(offset, 2)) / 32768f,
            24 => ReadInt24(wave.Bytes, offset) / 8_388_608f,
            32 => BinaryPrimitives.ReadInt32LittleEndian(wave.Bytes.AsSpan(offset, 4)) / 2_147_483_648f,
            _ => throw new InvalidDataException("The PCM bit depth is unsupported."),
        };
    }

    private static int ReadInt24(byte[] bytes, int offset)
    {
        var value = bytes[offset] | (bytes[offset + 1] << 8) | (bytes[offset + 2] << 16);
        return (value & 0x80_0000) != 0 ? value | unchecked((int)0xFF00_0000) : value;
    }

    private static void WritePcm16Wave(string path, float[] samples, int sampleCount)
    {
        var dataSize = checked(sampleCount * ModelChannels * sizeof(short));
        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: false);
        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(36 + dataSize);
        writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)ModelChannels);
        writer.Write(ModelSampleRate);
        writer.Write(ModelSampleRate * ModelChannels * sizeof(short));
        writer.Write((short)(ModelChannels * sizeof(short)));
        writer.Write((short)16);
        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write(dataSize);

        for (var sample = 0; sample < sampleCount; sample++)
        {
            for (var channel = 0; channel < ModelChannels; channel++)
            {
                var value = Math.Clamp(samples[channel * sampleCount + sample], -1f, 1f);
                writer.Write(value <= -1f ? short.MinValue : (short)Math.Round(value * short.MaxValue));
            }
        }
    }

    private static string BuildOutputPath(SeparateAudioArguments arguments)
    {
        var sourceName = Path.GetFileNameWithoutExtension(arguments.Source.FileName ?? arguments.Source.Path);
        sourceName = Sanitize(string.IsNullOrWhiteSpace(sourceName) ? "audio" : sourceName);
        var sourceId = Sanitize(string.IsNullOrWhiteSpace(arguments.Source.Id) ? "source" : arguments.Source.Id);
        var target = Sanitize(arguments.Target.Trim().ToLowerInvariant());
        return Path.Combine(Path.GetFullPath(arguments.OutputDirectory), $"{sourceName}_{sourceId}_{target}.wav");
    }

    private static string Sanitize(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(value.Select(character => invalid.Contains(character) ? '_' : character).ToArray());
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

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Preserve the original worker failure if cleanup also fails.
        }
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
}
