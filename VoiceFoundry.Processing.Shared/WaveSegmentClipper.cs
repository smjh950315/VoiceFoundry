using System.Buffers.Binary;
using System.Text;

namespace VoiceFoundry.Processing.Shared.Audio;

public static class WaveSegmentClipper
{
    public static async Task<byte[]> CreateAsync(
        string inputPath,
        double startSeconds,
        double endSeconds,
        double maximumDurationSeconds,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(inputPath) || !File.Exists(inputPath))
            throw new FileNotFoundException("The input WAVE artifact is unavailable.", inputPath);
        if (startSeconds < 0 || endSeconds <= startSeconds)
            throw new InvalidDataException("The audio interval is invalid.");
        if (maximumDurationSeconds <= 0 || endSeconds - startSeconds > maximumDurationSeconds)
            throw new InvalidDataException($"The audio interval cannot exceed {maximumDurationSeconds:0.###} seconds.");

        await using var input = new FileStream(inputPath, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var header = new byte[12];
        await input.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
        if (!header.AsSpan(0, 4).SequenceEqual("RIFF"u8) || !header.AsSpan(8, 4).SequenceEqual("WAVE"u8))
            throw new InvalidDataException("Audio clipping requires a RIFF WAVE artifact.");

        byte[]? format = null;
        long dataOffset = -1;
        uint dataLength = 0;
        var chunkHeader = new byte[8];
        while (input.Position + chunkHeader.Length <= input.Length)
        {
            await input.ReadExactlyAsync(chunkHeader, cancellationToken).ConfigureAwait(false);
            var chunkLength = BinaryPrimitives.ReadUInt32LittleEndian(chunkHeader.AsSpan(4));
            var chunkDataOffset = input.Position;
            var chunkId = Encoding.ASCII.GetString(chunkHeader, 0, 4);
            if (chunkId == "fmt ")
            {
                if (chunkLength is < 16 or > 1_048_576)
                    throw new InvalidDataException("The WAVE format chunk is invalid.");
                format = new byte[checked((int)chunkLength)];
                await input.ReadExactlyAsync(format, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                if (chunkId == "data")
                {
                    dataOffset = chunkDataOffset;
                    dataLength = chunkLength;
                }
                input.Position = checked(chunkDataOffset + chunkLength);
            }

            if ((chunkLength & 1) != 0 && input.Position < input.Length)
                input.Position++;
            if (format is not null && dataOffset >= 0)
                break;
        }

        if (format is null || dataOffset < 0)
            throw new InvalidDataException("The WAVE artifact is missing its format or data chunk.");
        var audioFormat = BinaryPrimitives.ReadUInt16LittleEndian(format.AsSpan(0, 2));
        var sampleRate = BinaryPrimitives.ReadUInt32LittleEndian(format.AsSpan(4, 4));
        var blockAlign = BinaryPrimitives.ReadUInt16LittleEndian(format.AsSpan(12, 2));
        if (audioFormat is not (1 or 3) || sampleRate == 0 || blockAlign == 0)
            throw new InvalidDataException("The WAVE artifact uses an unsupported audio format.");

        var totalFrames = dataLength / blockAlign;
        var startFrame = Math.Min(totalFrames, checked((uint)Math.Floor(startSeconds * sampleRate)));
        var endFrame = Math.Min(totalFrames, checked((uint)Math.Ceiling(endSeconds * sampleRate)));
        if (endFrame <= startFrame)
            throw new InvalidDataException("The audio interval falls outside the artifact.");

        var previewLength = checked((int)((endFrame - startFrame) * blockAlign));
        var audio = new byte[previewLength];
        input.Position = checked(dataOffset + (long)startFrame * blockAlign);
        await input.ReadExactlyAsync(audio, cancellationToken).ConfigureAwait(false);

        using var output = new MemoryStream(checked(12 + 8 + format.Length + (format.Length & 1) + 8 + audio.Length + (audio.Length & 1)));
        using var writer = new BinaryWriter(output, Encoding.ASCII, leaveOpen: true);
        writer.Write("RIFF"u8);
        writer.Write(checked((uint)(4 + 8 + format.Length + (format.Length & 1) + 8 + audio.Length + (audio.Length & 1))));
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write((uint)format.Length);
        writer.Write(format);
        if ((format.Length & 1) != 0) writer.Write((byte)0);
        writer.Write("data"u8);
        writer.Write((uint)audio.Length);
        writer.Write(audio);
        if ((audio.Length & 1) != 0) writer.Write((byte)0);
        writer.Flush();
        return output.ToArray();
    }

    public static async Task WriteAsync(
        string inputPath,
        double startSeconds,
        double endSeconds,
        string outputPath,
        double maximumDurationSeconds,
        CancellationToken cancellationToken = default)
    {
        var bytes = await CreateAsync(inputPath, startSeconds, endSeconds, maximumDurationSeconds, cancellationToken).ConfigureAwait(false);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
        await File.WriteAllBytesAsync(outputPath, bytes, cancellationToken).ConfigureAwait(false);
    }
}
