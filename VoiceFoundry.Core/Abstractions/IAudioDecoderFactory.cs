namespace VoiceFoundry.Core.Abstractions;

public enum PcmSampleFormat { S16, S32, F32 }

public sealed record PcmAudioFormat(int SampleRate, int Channels, PcmSampleFormat Format);

public interface IAudioDecoderFactory
{
    /// <summary>Creates an independent decoder owned by the caller.</summary>
    IAudioDecoder Create();
}

public interface IAudioDecoder : IDisposable
{
    bool SetAudioFormat(int sampleRate, int channels, PcmSampleFormat format);
    bool Load(string path);
    bool TryGetAudioFormat(out PcmAudioFormat format);
    string LastError { get; }
    ISequentialAudioReader OpenSequentialAudioReader();
}

public interface ISequentialAudioReader : IDisposable
{
    PcmAudioFormat Format { get; }
    int BytesPerFrame { get; }
    ulong DecodedSampleFrames { get; }
    int ReadAudio(byte[] buffer, CancellationToken cancellationToken = default);
}
