using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Hosting;
using VoiceFoundry.Hosting.Configuration;

namespace VoiceFoundry.Validation.Workflow;

internal static partial class Program
{
    private static void VerifyPipelineProviderRegistration()
    {
        var settings = ResolvedVoiceFoundryConfiguration.Resolve(new ConfigurationBuilder().Build());
        var options = settings.Pipeline with { EnableSeparation = false, VadBackend = "energy", DiarizationBackend = "single_speaker" };
        Check(options, null, "vad.energy", "diarization.single-speaker.development");
        Check(options with { EnableSeparation = true, SeparationBackend = "cyh_ort", DiarizationBackend = "community1_onnx" },
            "separation.demucs.cyh-ort", "vad.energy", "diarization.community1-onnx");
        Check(options with
        {
            EnableSeparation = true, SeparationBackend = "python", SeparationExecutablePath = "Demucs.Python.exe",
            VadBackend = "silero_python", VadExecutablePath = "SileroVAD.Python.exe",
        }, "separation.demucs.python", "vad.silero.python", "diarization.single-speaker.development");

        void Check(VoiceFoundryPipelineOptions pipeline, string? separator, string vad, string diarization)
        {
            var services = new ServiceCollection();
            services.AddVoiceFoundryPipelineProviders(pipeline);
            services.AddVoiceFoundryManagement(settings with { Pipeline = pipeline });
            using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
            using var scope = provider.CreateScope();
            var workers = scope.ServiceProvider;
            Assert(workers.GetService<IVocalSeparator>()?.Name == separator &&
                workers.GetRequiredService<IVadWorker>().Name == vad &&
                workers.GetRequiredService<IDiarizationWorker>().Name == diarization,
                $"Unexpected workers for separation '{separator}', VAD '{vad}', and diarization '{diarization}'.");
            foreach (var contract in new[] { typeof(IAudioExtractor), typeof(ISpeakerIdentificationWorker), typeof(ITranscriptionWorker),
                typeof(IWordAlignmentWorker), typeof(IQualityWorker), typeof(IExportWorker) })
                workers.GetRequiredService(contract);
            Assert(!workers.GetServices<IPipelineStageReadinessProbe>().Any(), "Managed CLI registration acquired Web readiness probes.");
        }
    }
}
