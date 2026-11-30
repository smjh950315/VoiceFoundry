namespace VoiceFoundry.OrtAdapter;

/// <summary>Stable profile names for independently configurable VoiceFoundry ONNX model roles.</summary>
public static class OnnxSessionProfiles
{
    public const string Separation = "Separation";
    public const string DiarizationSegmentation = "DiarizationSegmentation";
    public const string DiarizationEmbedding = "DiarizationEmbedding";
    public const string SpeakerIdentification = "SpeakerIdentification";
    public const string TranscriptionEncoder = "TranscriptionEncoder";
    public const string TranscriptionDecoder = "TranscriptionDecoder";

    public static IReadOnlyList<string> All { get; } =
    [
        Separation,
        DiarizationSegmentation,
        DiarizationEmbedding,
        SpeakerIdentification,
        TranscriptionEncoder,
        TranscriptionDecoder,
    ];
}
