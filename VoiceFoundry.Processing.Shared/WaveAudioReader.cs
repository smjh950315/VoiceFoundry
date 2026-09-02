using System.Buffers.Binary;

namespace VoiceFoundry.Processing.Shared.Audio;

public static class WaveAudioReader
{
    public static float[] ReadMono(string path, out int sampleRate)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length < 12 || !IsAscii(bytes, 0, "RIFF") || !IsAscii(bytes, 8, "WAVE"))
            throw new InvalidDataException("The input audio is not a RIFF/WAVE file.");

        ushort format = 0;
        ushort channels = 0;
        sampleRate = 0;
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

        if (format is not (1 or 3) || channels is < 1 or > 2 || sampleRate <= 0 || blockAlign == 0 || dataOffset < 0)
            throw new InvalidDataException("The WAVE format is unsupported. Expected mono/stereo PCM or float audio.");
        if (format == 3 && bitsPerSample != 32)
            throw new InvalidDataException("Only 32-bit IEEE float WAVE audio is supported.");
        if (format == 1 && bitsPerSample is not (8 or 16 or 24 or 32))
            throw new InvalidDataException("The PCM bit depth is unsupported.");

        var sampleCount = dataLength / blockAlign;
        var bytesPerSample = bitsPerSample / 8;
        var samples = new float[sampleCount];
        for (var sample = 0; sample < sampleCount; sample++)
        {
            var frameOffset = dataOffset + sample * blockAlign;
            var total = 0.0;
            for (var channel = 0; channel < channels; channel++)
                total += ReadSample(bytes, frameOffset + channel * bytesPerSample, format, bitsPerSample);
            samples[sample] = (float)(total / channels);
        }

        return samples;
    }

    public static float[] ResampleLinear(float[] samples, int sourceRate, int targetRate)
    {
        ArgumentNullException.ThrowIfNull(samples);
        if (sourceRate <= 0 || targetRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(sourceRate));
        if (samples.Length == 0)
            return Array.Empty<float>();
        if (sourceRate == targetRate)
            return samples;

        var requestedLength = Math.Round(samples.LongLength * (double)targetRate / sourceRate);
        if (requestedLength > int.MaxValue)
            throw new InvalidDataException("The resampled audio exceeds the supported in-memory sample count.");

        var outputLength = Math.Max(1, checked((int)requestedLength));
        var output = new float[outputLength];
        var scale = sourceRate / (double)targetRate;
        for (var index = 0; index < output.Length; index++)
        {
            var position = index * scale;
            var left = Math.Min((int)position, samples.Length - 1);
            var right = Math.Min(left + 1, samples.Length - 1);
            var fraction = position - left;
            output[index] = (float)(samples[left] + (samples[right] - samples[left]) * fraction);
        }
        return output;
    }

    private static float ReadSample(byte[] bytes, int offset, ushort format, ushort bitsPerSample) =>
        format == 3
            ? BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset, 4)))
            : bitsPerSample switch
            {
                8 => (bytes[offset] - 128) / 128f,
                16 => BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(offset, 2)) / 32768f,
                24 => ReadInt24(bytes, offset) / 8_388_608f,
                32 => BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset, 4)) / 2_147_483_648f,
                _ => throw new InvalidDataException("The PCM bit depth is unsupported."),
            };

    private static int ReadInt24(byte[] bytes, int offset)
    {
        var value = bytes[offset] | bytes[offset + 1] << 8 | bytes[offset + 2] << 16;
        return (value & 0x800000) != 0 ? value | unchecked((int)0xff000000) : value;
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
}
