using CyhOrtAdapter.Native;
using Microsoft.Extensions.Configuration;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Hosting.Pipeline;

/// <summary>A named, allowlisted set of execution providers available to M4 jobs.</summary>
public sealed record DiarizationExecutionProfile
{
    public required string Id { get; init; }
    public required string DisplayName { get; init; }
    public bool IsDefault { get; init; }
    public IReadOnlyList<StageExecutionProvider> ExecutionProviders { get; init; } = Array.Empty<StageExecutionProvider>();
}

/// <summary>Parses and resolves M4 execution profiles without probing hardware or falling back.</summary>
public sealed class DiarizationExecutionProfileCatalog
{
    public const string DeploymentProfileId = "deployment";
    private const string SectionName = "VoiceFoundry:Processing:Diarization";
    private readonly IReadOnlyDictionary<string, DiarizationExecutionProfile> _profiles;

    private DiarizationExecutionProfileCatalog(
        string defaultProfileId,
        IReadOnlyDictionary<string, DiarizationExecutionProfile> profiles)
    {
        if (!profiles.TryGetValue(defaultProfileId, out var defaultProfile))
            throw new InvalidOperationException($"The default M4 execution profile '{defaultProfileId}' is not configured.");

        DefaultProfile = defaultProfile with { IsDefault = true };
        _profiles = profiles.ToDictionary(
            pair => pair.Key,
            pair => string.Equals(pair.Key, defaultProfileId, StringComparison.OrdinalIgnoreCase)
                ? DefaultProfile
                : pair.Value,
            StringComparer.OrdinalIgnoreCase);
        Profiles = _profiles.Values
            .OrderByDescending(profile => profile.IsDefault)
            .ThenBy(profile => profile.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public DiarizationExecutionProfile DefaultProfile { get; }

    public IReadOnlyList<DiarizationExecutionProfile> Profiles { get; }

    public DiarizationExecutionProfile Resolve(string? profileId)
    {
        var id = string.IsNullOrWhiteSpace(profileId) ? DefaultProfile.Id : profileId.Trim();
        return _profiles.TryGetValue(id, out var profile)
            ? profile
            : throw new ArgumentException($"M4 execution profile '{id}' is not configured.", nameof(profileId));
    }

    public static DiarizationExecutionProfileCatalog Create(
        IConfiguration configuration,
        OnnxSessionPolicy deploymentPolicy)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(deploymentPolicy);

        var profiles = new Dictionary<string, DiarizationExecutionProfile>(StringComparer.OrdinalIgnoreCase)
        {
            [DeploymentProfileId] = new DiarizationExecutionProfile
            {
                Id = DeploymentProfileId,
                DisplayName = "Deployment default",
                ExecutionProviders = ResolveDeploymentProviders(deploymentPolicy),
            },
        };

        foreach (var section in configuration.GetSection($"{SectionName}:ExecutionProfiles").GetChildren())
        {
            var id = ValidateId(section.Key);
            if (string.Equals(id, DeploymentProfileId, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"M4 execution profile id '{DeploymentProfileId}' is reserved.");

            var common = ParseOptionalProvider(section, $"{SectionName}:ExecutionProfiles:{id}");
            var segmentation = ParseRoleProvider(section, "Segmentation", common, id);
            var embedding = ParseRoleProvider(section, "Embedding", common, id);
            profiles.Add(id, new DiarizationExecutionProfile
            {
                Id = id,
                DisplayName = string.IsNullOrWhiteSpace(section["DisplayName"]) ? id : section["DisplayName"]!.Trim(),
                ExecutionProviders =
                [
                    ToStageProvider(OnnxSessionProfiles.DiarizationSegmentation, segmentation),
                    ToStageProvider(OnnxSessionProfiles.DiarizationEmbedding, embedding),
                ],
            });
        }

        var defaultId = configuration[$"{SectionName}:ExecutionProfile"];
        return new DiarizationExecutionProfileCatalog(
            string.IsNullOrWhiteSpace(defaultId) ? DeploymentProfileId : defaultId.Trim(),
            profiles);
    }

    private static IReadOnlyList<StageExecutionProvider> ResolveDeploymentProviders(OnnxSessionPolicy policy) =>
    [
        ToStageProvider(OnnxSessionProfiles.DiarizationSegmentation, policy.Resolve(OnnxSessionProfiles.DiarizationSegmentation)),
        ToStageProvider(OnnxSessionProfiles.DiarizationEmbedding, policy.Resolve(OnnxSessionProfiles.DiarizationEmbedding)),
    ];

    private static OnnxExecutionProviderOptions ParseRoleProvider(
        IConfigurationSection profile,
        string role,
        OnnxExecutionProviderOptions? fallback,
        string profileId)
    {
        var section = profile.GetSection(role);
        var options = ParseOptionalProvider(section, $"{SectionName}:ExecutionProfiles:{profileId}:{role}");
        return options ?? fallback ?? throw new InvalidOperationException(
            $"M4 execution profile '{profileId}' must configure Provider at the profile level or for both Segmentation and Embedding.");
    }

    private static OnnxExecutionProviderOptions? ParseOptionalProvider(
        IConfiguration section,
        string settingName)
    {
        var provider = section["Provider"];
        var device = section["Device"];
        if (string.IsNullOrWhiteSpace(provider) && string.IsNullOrWhiteSpace(device))
            return null;
        if (string.IsNullOrWhiteSpace(provider))
            throw new InvalidOperationException($"{settingName}:Provider is required when Device is configured.");
        return OnnxExecutionProviderOptions.Parse(provider, device, settingName);
    }

    private static StageExecutionProvider ToStageProvider(
        string role,
        OnnxExecutionProviderOptions options) => new()
        {
            Role = role,
            Provider = options.ProviderName,
            Device = options.Device,
        };

    private static string ValidateId(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 64 ||
            id.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not '-' and not '_'))
        {
            throw new InvalidOperationException(
                $"M4 execution profile id '{id}' must contain only ASCII letters, digits, '-' or '_' and be at most 64 characters.");
        }
        return id;
    }
}
