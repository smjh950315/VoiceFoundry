namespace VoiceFoundry.OrtAdapter;

/// <summary>Creates model sessions from the deployment's explicit execution-provider policy.</summary>
public interface IOnnxSessionFactory
{
    OnnxExecutionProviderOptions GetOptions(string profile);

    IOrtSession Create(
        string modelPath,
        string profile,
        string? applicationId = null);
}
