using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;
using VoiceFoundry.Hosting;
using VoiceFoundry.Hosting.Configuration;
using VoiceFoundry.Hosting.Stages;
using VoiceFoundry.OrtAdapter;

namespace VoiceFoundry.Validation.Workflow;

internal static partial class Program
{
    private static async Task VerifyStandaloneBackendOverridesAsync(string root, FixtureAssets assets)
    {
        OnnxExecutionProviderOptions? selected = null;
        var sessions = new ConfiguredOnnxSessionFactory(OnnxSessionPolicy.CpuOnly, (options, _) =>
        {
            selected = options;
            throw new InvalidOperationException("Fixture session requested.");
        });
        var services = new ServiceCollection();
        services.AddSingleton<IOnnxSessionFactory>(sessions);
        services.AddSingleton<IAudioDecoderFactory>(new UnavailableDecoderFactory());
        services.AddVoiceFoundryStandaloneStages();
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using var scope = provider.CreateScope();
        var stages = scope.ServiceProvider.GetRequiredService<StageExecution>();
        var database = Path.Combine(root, "standalone.db");
        var extraction = await stages.RunExtractionAsync(assets.AudioPath, root, database, CancellationToken.None);
        Assert(extraction.Artifact is null && extraction.Error == UnavailableDecoderFactory.Error,
            "Standalone extraction bypassed the host decoder factory.");

        var config = Path.Combine(root, "standalone-onnx.json");
        await File.WriteAllTextAsync(config, """{"VoiceFoundry":{"Onnx":{"Profiles":{"SpeakerIdentification":{"Provider":"openvino","Device":"GPU"}}}}}""");
        var audio = new AudioArtifact { Path = assets.AudioPath };
        var status = await stages.ExecuteOnnxSpeakerIdentificationAsync(
            (extraction.Source, extraction.RunId, audio, null), database, Path.Combine(root, "matches.json"),
            assets.ModelPath, [audio], [], "fixture", 0.5, "turn", 1, config, CancellationToken.None);
        Assert(status == 1 && selected is { Provider: OnnxExecutionProviderKind.OpenVino, Device: "GPU" } &&
            sessions.GetOptions(OnnxSessionProfiles.SpeakerIdentification).Provider == OnnxExecutionProviderKind.Cpu,
            "Standalone identification did not apply the command policy to the registered backend independently.");
    }

    private sealed class UnavailableDecoderFactory : IAudioDecoderFactory
    {
        public const string Error = "Fixture decoder unavailable.";
        public IAudioDecoder Create() => throw new InvalidOperationException(Error);
    }

    private static void VerifyPipelineProviderRegistration()
    {
        var settings = ResolvedVoiceFoundryConfiguration.Resolve(new ConfigurationBuilder().Build());
        var options = settings.Pipeline with { EnableSeparation = false, VadBackend = "energy", DiarizationBackend = "single_speaker" };
        Check(options, null, "vad.energy", "diarization.single-speaker.development");
        var onnx = options with { EnableSeparation = true, SeparationBackend = "cyh_ort", DiarizationBackend = "community1_onnx" };
        Check(onnx, "separation.demucs.cyh-ort", "vad.energy", "diarization.community1-onnx", addManagement: false);
        Check(onnx,
            "separation.demucs.cyh-ort", "vad.energy", "diarization.community1-onnx",
            hostFactory: new ConfiguredOnnxSessionFactory(OnnxSessionPolicy.CpuOnly,
                (_, _) => throw new InvalidOperationException("Resolving a worker should not open a model.")));
        Check(options with
        {
            EnableSeparation = true, SeparationBackend = "python", SeparationExecutablePath = "Demucs.Python.exe",
            VadBackend = "silero_python", VadExecutablePath = "SileroVAD.Python.exe",
        }, "separation.demucs.python", "vad.silero.python", "diarization.single-speaker.development");

        void Check(VoiceFoundryPipelineOptions pipeline, string? separator, string vad, string diarization,
            bool addManagement = true, IOnnxSessionFactory? hostFactory = null)
        {
            var services = new ServiceCollection();
            if (hostFactory is not null)
                services.AddSingleton(hostFactory);
            services.AddVoiceFoundryPipelineProviders(pipeline);
            if (addManagement)
                services.AddVoiceFoundryManagement(settings with { Pipeline = pipeline });
            using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
            using var scope = provider.CreateScope();
            var workers = scope.ServiceProvider;
            var factory = workers.GetServices<IOnnxSessionFactory>().Single();
            if (hostFactory is not null)
                Assert(ReferenceEquals(factory, hostFactory), "Host-supplied ONNX factory was replaced.");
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
