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

        return new CommunityOnnxDiarizationWorker(
            DiarizationSessionFactoryBuilder.Create(configuration));
    }
}
