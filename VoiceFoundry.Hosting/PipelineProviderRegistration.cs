using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using FFMpegAdaptor.Native;
using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Hosting.Stages;
using VoiceFoundry.OrtAdapter;
using VoiceFoundry.Processing.Alignment.Proportional;
using VoiceFoundry.Processing.Diarization.CommunityOnnx;
using VoiceFoundry.Processing.Diarization.SingleSpeaker;
using VoiceFoundry.Processing.Extraction.FFmpeg;
using VoiceFoundry.Processing.Export.Wav;
using VoiceFoundry.Processing.Quality.Rules;
using VoiceFoundry.Processing.Separation.CyhOrt;
using VoiceFoundry.Processing.Separation.DemucsPython;
using VoiceFoundry.Processing.SpeakerIdentification.EcapaOnnx;
using VoiceFoundry.Processing.Transcription.WhisperOnnx;
using VoiceFoundry.Processing.Vad.Energy;
using VoiceFoundry.Processing.Vad.SileroPython;

namespace VoiceFoundry.Hosting;

/// <summary>Registers the configured processing workers used by the managed CLI and Web pipelines.</summary>
public static class PipelineProviderRegistration
{
    public static IServiceCollection AddVoiceFoundryStandaloneStages(this IServiceCollection services)
    {
        RegisterStageBackends(services);
        services.TryAddScoped<StageExecution>();
        return services;
    }

    private static void RegisterStageBackends(IServiceCollection services, OnnxSessionPolicy? policy = null)
    {
        services.AddDefaultOnnxSessionFactory(policy);
        services.TryAddSingleton<IAudioDecoderFactory, NativeAudioDecoderFactory>();
        services.TryAddScoped<IAudioExtractor, FFmpegAudioExtractor>();
    }

    public static IServiceCollection AddVoiceFoundryPipelineProviders(this IServiceCollection services, VoiceFoundryPipelineOptions options)
    {
        RegisterStageBackends(services, options.OnnxSessionPolicy);
        RegisterSeparationWorker(services, options);
        RegisterVadWorker(services, options);
        RegisterDiarizationWorker(services, options);
        services.AddScoped<ISpeakerIdentificationWorker, EcapaOnnxSpeakerIdentificationWorker>();
        services.AddScoped<ITranscriptionWorker, WhisperOnnxTranscriptionWorker>();
        services.AddScoped<IWordAlignmentWorker, ProportionalWordAlignmentWorker>();
        services.AddScoped<IQualityWorker, RulesQualityWorker>();
        services.AddScoped<IExportWorker, WavDatasetExportWorker>();
        return services;
    }

    private static void RegisterVadWorker(IServiceCollection services, VoiceFoundryPipelineOptions options)
    {
        var backend = options.VadBackend;
        switch (backend.ToLowerInvariant())
        {
            case "energy":
                services.AddScoped<IVadWorker, EnergyVadWorker>();
                return;

            case "silero_python":
            {
                var executablePath = options.VadExecutablePath;
                if (string.IsNullOrWhiteSpace(executablePath))
                {
                    throw new InvalidOperationException(
                        "VoiceFoundry:Pipeline:Stages:Vad:SileroPython:ExecutablePath is required when the VAD backend is 'silero_python'.");
                }

                services.AddScoped<IVadWorker>(_ => new SileroVadPythonWorker(
                    executablePath,
                    options.VadWorkingDirectory,
                    TimeSpan.FromSeconds(options.VadTimeoutSeconds)));
                return;
            }

            default:
                throw new InvalidOperationException(
                    $"Unsupported VAD backend '{backend}'. Expected 'energy' or 'silero_python'.");
        }
    }

    private static void RegisterSeparationWorker(IServiceCollection services, VoiceFoundryPipelineOptions options)
    {
        if (!options.EnableSeparation)
            return;

        var backend = options.SeparationBackend;
        switch (backend.ToLowerInvariant())
        {
            case "cyh_ort":
                services.AddScoped<IVocalSeparator, DemucsVocalSeparator>();
                return;
            case "python":
            {
                var executablePath = options.SeparationExecutablePath;
                if (string.IsNullOrWhiteSpace(executablePath))
                    throw new InvalidOperationException("A separation executable path is required for the Python backend.");
                services.AddScoped<IVocalSeparator>(_ => new DemucsPythonVocalSeparator(
                    executablePath,
                    options.SeparationWorkingDirectory,
                    TimeSpan.FromSeconds(options.SeparationTimeoutSeconds)));
                return;
            }
            default:
                throw new InvalidOperationException($"Unsupported separation backend '{backend}'. Expected 'cyh_ort' or 'python'.");
        }
    }

    private static void RegisterDiarizationWorker(IServiceCollection services, VoiceFoundryPipelineOptions options)
    {
        var backend = options.DiarizationBackend;
        switch (backend.ToLowerInvariant())
        {
            case "single_speaker":
                services.AddScoped<IDiarizationWorker, SingleSpeakerDiarizationWorker>();
                return;
            case "community1_onnx":
                services.AddScoped<IDiarizationWorker, CommunityOnnxDiarizationWorker>();
                return;
            default:
                throw new InvalidOperationException($"Unsupported diarization backend '{backend}'. Expected 'single_speaker' or 'community1_onnx'.");
        }
    }
}
