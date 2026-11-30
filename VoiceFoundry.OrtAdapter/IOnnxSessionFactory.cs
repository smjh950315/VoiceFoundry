namespace VoiceFoundry.OrtAdapter;

/// <summary>Creates model sessions from the deployment's explicit execution-provider policy.</summary>
public interface IOnnxSessionFactory
{
    /// <summary>Uses the same backend with the supplied role settings, leaving this factory's policy intact.</summary>
    IOnnxSessionFactory WithPolicy(OnnxSessionPolicy policy);

    OnnxExecutionProviderOptions GetOptions(string profile);

    IOrtSession Create(
        string modelPath,
        string profile,
        string? applicationId = null);
}
