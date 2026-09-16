using CyhFFmpeg;

namespace FFMpegAdaptor.Native;

public enum NativeSampleFormat
{
    S16,
    S32,
    F32,
}

public sealed record NativeAudioFormat(
    int SampleRate,
    int Channels,
    NativeSampleFormat Format);

public sealed record NativeAudioSegment(
    byte[] Data,
    ulong DurationMilliseconds);

/// <summary>Managed boundary around the CyhFFmpeg.NET native decoder.</summary>
public sealed class NativeAudioDecoder : IDisposable
{
    private readonly FFmpegWrapper _media = new();
    private bool _disposed;

    public bool SetAudioFormat(int sampleRate, int channels, NativeSampleFormat format)
    {
        ThrowIfDisposed();
        return _media.SetAudioFormat(sampleRate, channels, ToNativeFormat(format));
    }

    public bool Load(string path)
    {
        ThrowIfDisposed();
        return _media.LoadMedia(path);
    }

    public bool TryGetAudioFormat(out NativeAudioFormat format)
    {
        ThrowIfDisposed();

        if (_media.TryGetAudioFormat(out var nativeFormat))
        {
            format = new NativeAudioFormat(
                nativeFormat.SampleRate,
                nativeFormat.Channels,
                ToManagedFormat(nativeFormat.Format));
            return true;
        }

        format = null!;
        return false;
    }

    public bool TryGetTotalDuration(out ulong durationMilliseconds)
    {
        ThrowIfDisposed();
        return _media.TryGetTotalDuration(out durationMilliseconds);
    }

    public bool TryGetAudioSegment(
        ulong offsetMilliseconds,
        out NativeAudioSegment? segment,
        out ulong fetchedDurationMilliseconds,
        ulong requestedDurationMilliseconds)
    {
        ThrowIfDisposed();

        if (_media.TryGetAudioSegment(
            offsetMilliseconds,
            out var nativeSegment,
            out fetchedDurationMilliseconds,
            requestedDurationMilliseconds))
        {
            segment = nativeSegment is null
                ? null
                : new NativeAudioSegment(nativeSegment.Data, fetchedDurationMilliseconds);
            return true;
        }

        segment = null;
        return false;
    }

    public NativeSequentialAudioReader OpenSequentialAudioReader()
    {
        ThrowIfDisposed();
        return new NativeSequentialAudioReader(_media.OpenSequentialAudioReader());
    }

    public static string LastError => FFmpegWrapper.LastError;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _media.Dispose();
        _disposed = true;
        GC.SuppressFinalize(this);
    }

    private static SampleFormat ToNativeFormat(NativeSampleFormat format) => format switch
    {
        NativeSampleFormat.S16 => SampleFormat.S16,
        NativeSampleFormat.S32 => SampleFormat.S32,
        NativeSampleFormat.F32 => SampleFormat.F32,
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unsupported sample format."),
    };

    private static NativeSampleFormat ToManagedFormat(SampleFormat format) => format switch
    {
        SampleFormat.S16 => NativeSampleFormat.S16,
        SampleFormat.S32 => NativeSampleFormat.S32,
        SampleFormat.F32 => NativeSampleFormat.F32,
        _ => throw new NotSupportedException($"Unsupported native sample format: {format}."),
    };

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
