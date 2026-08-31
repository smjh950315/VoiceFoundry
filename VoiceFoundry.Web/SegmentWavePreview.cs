using System.Buffers.Binary;
using System.Text;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Web;

internal static class SegmentWavePreview
{
    private const double MaximumPreviewSeconds = 60;

    public static async Task<byte[]> CreateAsync(VoiceSegment segment, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(segment);
        if (string.IsNullOrWhiteSpace(segment.AudioPath) || !File.Exists(segment.AudioPath))
            throw new FileNotFoundException("The segment audio artifact is unavailable.", segment.AudioPath);
        if (segment.StartSeconds < 0 || segment.EndSeconds <= segment.StartSeconds)
            throw new InvalidDataException("The segment interval is invalid.");
        if (segment.EndSeconds - segment.StartSeconds > MaximumPreviewSeconds)
            throw new InvalidDataException($"Segment previews cannot exceed {MaximumPreviewSeconds:0} seconds.");

        await using var input = new FileStream(segment.AudioPath, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var header = new byte[12];
        await input.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
        if (!header.AsSpan(0, 4).SequenceEqual("RIFF"u8) || !header.AsSpan(8, 4).SequenceEqual("WAVE"u8))
            throw new InvalidDataException("Segment preview currently requires a RIFF WAVE audio artifact.");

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
            else if (chunkId == "data")
            {
                dataOffset = chunkDataOffset;
                dataLength = chunkLength;
                input.Position = checked(chunkDataOffset + chunkLength);
            }
            else
            {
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
        var startFrame = Math.Min(totalFrames, checked((uint)Math.Floor(segment.StartSeconds * sampleRate)));
        var endFrame = Math.Min(totalFrames, checked((uint)Math.Ceiling(segment.EndSeconds * sampleRate)));
        if (endFrame <= startFrame)
            throw new InvalidDataException("The segment interval falls outside the audio artifact.");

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
}
