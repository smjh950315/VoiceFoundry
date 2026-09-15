using CyhOrtAdapter.Native;
using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;
using VoiceFoundry.Hosting.Pipeline;
using VoiceFoundry.Processing.Diarization.CommunityOnnx;
using VoiceFoundry.Processing.Diarization.SingleSpeaker;

namespace VoiceFoundry.Web.Processing;

/// <summary>Creates M4 workers with sessions bound to the execution providers captured by each job.</summary>
internal sealed class WebJobDiarizationWorkerFactory : IJobDiarizationWorkerFactory
{
    private readonly IDiarizationWorker _deploymentWorker;

    public WebJobDiarizationWorkerFactory(IDiarizationWorker deploymentWorker) =>
        _deploymentWorker = deploymentWorker;

    public IDiarizationWorker Create(PipelineJobDiarizationConfiguration? configuration)
    {
        if (configuration is null)
            return _deploymentWorker;

        if (string.Equals(configuration.Backend, "single_speaker", StringComparison.OrdinalIgnoreCase))
        {
            if (configuration.ExecutionProviders.Count != 0)
                throw new InvalidOperationException("The single-speaker backend cannot use ONNX execution providers.");
            return new SingleSpeakerDiarizationWorker();
        }

        if (!string.Equals(configuration.Backend, "community1_onnx", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Unsupported queued diarization backend '{configuration.Backend}'.");

        var providers = configuration.ExecutionProviders.ToDictionary(
            provider => provider.Role,
            provider => OnnxExecutionProviderOptions.Parse(
                provider.Provider,
                provider.Device,
                $"queued M4 profile '{configuration.ExecutionProfileId ?? "legacy"}' role '{provider.Role}'"),
            StringComparer.OrdinalIgnoreCase);
        var requiredRoles = new[]
        {
            OnnxSessionProfiles.DiarizationSegmentation,
            OnnxSessionProfiles.DiarizationEmbedding,
        };
        foreach (var role in requiredRoles)
        {
            if (!providers.ContainsKey(role))
                throw new InvalidOperationException($"The queued M4 execution profile does not contain role '{role}'.");
        }
        if (providers.Count != requiredRoles.Length)
            throw new InvalidOperationException("The queued M4 execution profile contains unsupported model roles.");

        return new CommunityOnnxDiarizationWorker(
            new ConfiguredOnnxSessionFactory(new OnnxSessionPolicy(OnnxExecutionProviderOptions.Cpu, providers)));
    }
}
