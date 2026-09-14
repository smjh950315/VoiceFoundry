namespace CyhOrtAdapter.Native;

/// <summary>Creates model sessions from the deployment's explicit execution-provider policy.</summary>
public interface IOnnxSessionFactory
{
    OnnxExecutionProviderOptions GetOptions(string profile);

    CyhOrtModelSession Create(
        string modelPath,
        string profile,
        string? applicationId = null);
}

public sealed class ConfiguredOnnxSessionFactory : IOnnxSessionFactory
{
    private readonly OnnxSessionPolicy _policy;

    public ConfiguredOnnxSessionFactory(OnnxSessionPolicy policy)
    {
        _policy = policy ?? throw new ArgumentNullException(nameof(policy));
    }

    public OnnxExecutionProviderOptions GetOptions(string profile) => _policy.Resolve(profile);

    public CyhOrtModelSession Create(
        string modelPath,
        string profile,
        string? applicationId = null) =>
        new(modelPath, _policy.Resolve(profile), applicationId);
}
