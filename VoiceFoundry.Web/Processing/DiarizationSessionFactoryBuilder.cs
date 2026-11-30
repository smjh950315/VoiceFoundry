using VoiceFoundry.OrtAdapter;
using VoiceFoundry.OrtAdapter.Implementation.Cyh;
using VoiceFoundry.Core.Models;
using VoiceFoundry.Hosting.Pipeline;

namespace VoiceFoundry.Web.Processing;

internal static class DiarizationSessionFactoryBuilder
{
    public static IOnnxSessionFactory Create(PipelineJobDiarizationConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var providers = configuration.ExecutionProviders.ToDictionary(
            provider => provider.Role,
            provider => OnnxExecutionProviderOptions.Parse(
                provider.Provider,
                provider.Device,
                $"M4 profile '{configuration.ExecutionProfileId ?? "legacy"}' role '{provider.Role}'"),
            StringComparer.OrdinalIgnoreCase);
        var requiredRoles = new[]
        {
            OnnxSessionProfiles.DiarizationSegmentation,
            OnnxSessionProfiles.DiarizationEmbedding,
        };
        foreach (var role in requiredRoles)
        {
            if (!providers.ContainsKey(role))
                throw new InvalidOperationException($"The M4 execution profile does not contain role '{role}'.");
        }
        if (providers.Count != requiredRoles.Length)
            throw new InvalidOperationException("The M4 execution profile contains unsupported model roles.");

        return CyhOrtSessionFactory.ForPolicy(
            new OnnxSessionPolicy(OnnxExecutionProviderOptions.Cpu, providers));
    }
}
