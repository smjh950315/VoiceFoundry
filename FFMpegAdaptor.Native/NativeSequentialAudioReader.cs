using CyhFFmpeg;
using VoiceFoundry.Core.Abstractions;

namespace FFMpegAdaptor.Native;

/// <summary>
/// Continuous, non-seeking decoder used for canonical full-track extraction.
/// </summary>
public sealed class NativeSequentialAudioReader : ISequentialAudioReader
{
    private readonly SequentialAudioReader _reader;
    private bool _disposed;

    internal NativeSequentialAudioReader(SequentialAudioReader reader)
    {
        _reader = reader;
        try
        {
            Format = new NativeAudioFormat(
                reader.Format.SampleRate,
                reader.Format.Channels,
                reader.Format.Format switch
                {
                    SampleFormat.S16 => NativeSampleFormat.S16,
                    SampleFormat.S32 => NativeSampleFormat.S32,
                    SampleFormat.F32 => NativeSampleFormat.F32,
                    _ => throw new NotSupportedException(
                        $"Unsupported native sample format: {reader.Format.Format}."),
                });
        }
        catch
        {
            reader.Dispose();
            throw;
        }
    }

    public NativeAudioFormat Format { get; }

    PcmAudioFormat ISequentialAudioReader.Format => Format.ToPcmFormat();

    public int BytesPerFrame => _reader.BytesPerFrame;

    public ulong DecodedSampleFrames
    {
        get
        {
            ThrowIfDisposed();
            return _reader.DecodedSampleFrames;
        }
    }

    public int ReadAudio(byte[] buffer, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        return _reader.ReadAudio(buffer, cancellationToken);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _reader.Dispose();
        _disposed = true;
        GC.SuppressFinalize(this);
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
