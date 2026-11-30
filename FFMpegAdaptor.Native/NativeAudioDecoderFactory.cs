using VoiceFoundry.Core.Abstractions;

namespace FFMpegAdaptor.Native;

public sealed class NativeAudioDecoderFactory : IAudioDecoderFactory
{
    public IAudioDecoder Create() => new NativeAudioDecoder();
}
