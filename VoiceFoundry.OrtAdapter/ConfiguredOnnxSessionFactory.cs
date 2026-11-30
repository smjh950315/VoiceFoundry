namespace VoiceFoundry.OrtAdapter;

public sealed class ConfiguredOnnxSessionFactory : IOnnxSessionFactory
{
    private readonly OnnxSessionPolicy _policy;
    private readonly Func<OnnxExecutionProviderOptions, string?, IOrtSessionFactory> _selectFactory;

    public ConfiguredOnnxSessionFactory(
        OnnxSessionPolicy policy,
        Func<OnnxExecutionProviderOptions, string?, IOrtSessionFactory> selectFactory)
    {
        _selectFactory = selectFactory ?? throw new ArgumentNullException(nameof(selectFactory));
        _policy = policy ?? throw new ArgumentNullException(nameof(policy));
    }

    public OnnxExecutionProviderOptions GetOptions(string profile) => _policy.Resolve(profile);

    public IOnnxSessionFactory WithPolicy(OnnxSessionPolicy policy) =>
        new ConfiguredOnnxSessionFactory(policy, _selectFactory);

    public IOrtSession Create(
        string modelPath,
        string profile,
        string? applicationId = null) =>
        _selectFactory(GetOptions(profile), applicationId).Create(modelPath);
}
