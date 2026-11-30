namespace VoiceFoundry.OrtAdapter;

/// <summary>Resolves a default execution provider with optional per-model-role overrides.</summary>
public sealed class OnnxSessionPolicy
{
    private readonly IReadOnlyDictionary<string, OnnxExecutionProviderOptions> _profiles;

    public OnnxSessionPolicy(
        OnnxExecutionProviderOptions defaultOptions,
        IReadOnlyDictionary<string, OnnxExecutionProviderOptions>? profiles = null)
    {
        Default = (defaultOptions ?? throw new ArgumentNullException(nameof(defaultOptions)))
            .NormalizeAndValidate("ONNX default profile");
        var normalizedProfiles = new Dictionary<string, OnnxExecutionProviderOptions>(StringComparer.OrdinalIgnoreCase);
        foreach (var (profile, options) in profiles ?? new Dictionary<string, OnnxExecutionProviderOptions>())
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(profile);
            ArgumentNullException.ThrowIfNull(options);
            normalizedProfiles.Add(profile, options.NormalizeAndValidate($"ONNX profile '{profile}'"));
        }
        _profiles = normalizedProfiles;
    }

    public static OnnxSessionPolicy CpuOnly { get; } = new(OnnxExecutionProviderOptions.Cpu);

    public OnnxExecutionProviderOptions Default { get; }

    public OnnxExecutionProviderOptions Resolve(string profile)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profile);
        return _profiles.TryGetValue(profile, out var options) ? options : Default;
    }

    public static OnnxSessionPolicy Parse(
        Func<string, string?> getValue,
        IEnumerable<string> profiles,
        string sectionName = "VoiceFoundry:Onnx")
    {
        ArgumentNullException.ThrowIfNull(getValue);
        ArgumentNullException.ThrowIfNull(profiles);

        var defaultSection = $"{sectionName}:Default";
        var defaultOptions = OnnxExecutionProviderOptions.Parse(
            getValue($"{defaultSection}:Provider"),
            getValue($"{defaultSection}:Device"),
            defaultSection);
        var overrides = new Dictionary<string, OnnxExecutionProviderOptions>(StringComparer.OrdinalIgnoreCase);
        foreach (var profile in profiles)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(profile);
            var profileSection = $"{sectionName}:Profiles:{profile}";
            var provider = getValue($"{profileSection}:Provider");
            var device = getValue($"{profileSection}:Device");
            if (string.IsNullOrWhiteSpace(provider) && string.IsNullOrWhiteSpace(device))
                continue;
            if (string.IsNullOrWhiteSpace(provider))
            {
                throw new InvalidOperationException(
                    $"{profileSection}:Provider is required when a profile override is configured.");
            }

            overrides.Add(profile, OnnxExecutionProviderOptions.Parse(provider, device, profileSection));
        }

        return new OnnxSessionPolicy(defaultOptions, overrides);
    }
}
