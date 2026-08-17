using System.Runtime.InteropServices;
using System.Text;

namespace VoiceFoundry.Workers.FFmpeg;

internal enum NativeMediaResult
{
    Ok = 0,
    Failed = 1,
    InvalidArgument = 2,
    NotLoaded = 3,
    Unavailable = 4,
    OutOfMemory = 5,
}

internal enum NativePixelFormat
{
    Rgba = 0,
    Bgra = 1,
}

internal enum NativeSampleFormat
{
    S16 = 0,
    S32 = 1,
    F32 = 2,
}

[StructLayout(LayoutKind.Sequential)]
internal struct NativeAudioSegment
{
    public IntPtr Data;
    public ulong DataSize;
    public IntPtr FrameOffsets;
    public ulong FrameOffsetCount;
    public ulong StartTimeMillis;
    public ulong DurationMillis;
    public int ValidFrameCount;
    public int SampleRate;
    public int Channels;
    public NativeSampleFormat Format;
}

internal sealed class NativeMediaHandle : SafeHandle
{
    private NativeMediaHandle()
        : base(IntPtr.Zero, ownsHandle: true)
    {
    }

    private NativeMediaHandle(IntPtr handle)
        : base(IntPtr.Zero, ownsHandle: true)
    {
        SetHandle(handle);
    }

    public override bool IsInvalid => handle == IntPtr.Zero;

    internal static NativeMediaHandle Create()
    {
        var handle = NativeMethods.MediaCreate();
        if (handle == IntPtr.Zero)
        {
            throw new InvalidOperationException("The native FFmpeg media handle could not be created.");
        }

        return new NativeMediaHandle(handle);
    }

    protected override bool ReleaseHandle()
    {
        NativeMethods.MediaDestroy(handle);
        return true;
    }
}

internal static class NativeMethods
{
    private const string LibraryName = "FFmpegWrapper.Native";

    [DllImport(LibraryName, EntryPoint = "media_create", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr MediaCreate();

    [DllImport(LibraryName, EntryPoint = "media_destroy", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern void MediaDestroy(IntPtr handle);

    [DllImport(LibraryName, EntryPoint = "media_load", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern NativeMediaResult MediaLoad(
        NativeMediaHandle handle,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string utf8FilePath);

    [DllImport(LibraryName, EntryPoint = "media_set_audio_format", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern NativeMediaResult MediaSetAudioFormat(
        NativeMediaHandle handle,
        int sampleRate,
        int channels,
        NativeSampleFormat format);

    [DllImport(LibraryName, EntryPoint = "media_unload", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern void MediaUnload(NativeMediaHandle handle);

    [DllImport(LibraryName, EntryPoint = "media_is_loaded", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern byte MediaIsLoaded(NativeMediaHandle handle);

    [DllImport(LibraryName, EntryPoint = "media_get_audio_format", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern NativeMediaResult MediaGetAudioFormat(
        NativeMediaHandle handle,
        out int sampleRate,
        out int channels,
        out NativeSampleFormat format);

    [DllImport(LibraryName, EntryPoint = "media_get_total_duration", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern NativeMediaResult MediaGetTotalDuration(
        NativeMediaHandle handle,
        out ulong durationMillis);

    [DllImport(LibraryName, EntryPoint = "media_get_audio_segment", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern NativeMediaResult MediaGetAudioSegment(
        NativeMediaHandle handle,
        ulong timeOffsetMillis,
        ulong requestedDurationMillis,
        out NativeAudioSegment segment,
        out ulong fetchedDurationMillis);

    [DllImport(LibraryName, EntryPoint = "media_free_audio_segment", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern void MediaFreeAudioSegment(ref NativeAudioSegment segment);

    [DllImport(LibraryName, EntryPoint = "media_get_last_error", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern ulong MediaGetLastError(
        NativeMediaHandle handle,
        StringBuilder? buffer,
        ulong bufferSize);

    internal static string GetLastError(NativeMediaHandle handle)
    {
        var length = MediaGetLastError(handle, null, 0);
        if (length == 0)
        {
            return string.Empty;
        }

        var capacity = checked((int)Math.Min(length, (ulong)int.MaxValue - 1) + 1);
        var buffer = new StringBuilder(capacity);
        MediaGetLastError(handle, buffer, (ulong)capacity);
        return buffer.ToString();
    }
}
