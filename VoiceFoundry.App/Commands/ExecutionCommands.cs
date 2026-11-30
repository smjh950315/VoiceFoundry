using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using VoiceFoundry.Hosting.Stages;
using VoiceFoundry.Application.Management;
using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;
using VoiceFoundry.Hosting;
using VoiceFoundry.Hosting.Configuration;
using VoiceFoundry.Hosting.Pipeline;
using VoiceFoundry.Processing.Alignment.Proportional;
using VoiceFoundry.Processing.Export.Wav;
using VoiceFoundry.Processing.Quality.Rules;
using VoiceFoundry.Processing.Shared.Audio;

namespace VoiceFoundry.App.Commands;

internal static class ExecutionCommands
{
    internal static async Task<int?> TryRunAsync(string[] args, CancellationToken cancellationToken)
    {
        switch (args.Length)
        {
            case 4 when args[0].Equals("--extract-audio", StringComparison.OrdinalIgnoreCase):
                return await StageExecution.ExecuteExtractionAsync(args[1], args[2], args[3], cancellationToken);
            case 5 or 6 when args[0].Equals("--vad-audio", StringComparison.OrdinalIgnoreCase):
                return await StageExecution.ExecuteVadAsync(args[1], args[2], args[3], args[4], requireSpeech: false, args.Length == 6 ? args[5] : null, cancellationToken);
            case 5 or 6 when args[0].Equals("--separate-audio", StringComparison.OrdinalIgnoreCase):
                return await StageExecution.ExecuteSeparationAsync(args[1], args[2], args[3], args[4], requireOutput: false, args.Length == 6 ? args[5] : null, cancellationToken);
            case 6 or 7 when args[0].Equals("--diarize-onnx-audio", StringComparison.OrdinalIgnoreCase):
                return await StageExecution.ExecuteOnnxDiarizationAsync(
                    args[1],
                    args[2],
                    args[3],
                    Path.Combine(Path.GetFullPath(args[2]), "diarization.json"),
                    args[4],
                    args[5],
                    args.Length == 7 ? args[6] : null,
                    cancellationToken);
            case 8 or 9 when args[0].Equals("--identify-onnx-audio", StringComparison.OrdinalIgnoreCase):
                return await ExecuteOnnxSpeakerIdentificationAudioAsync(
                    args[1],
                    args[2],
                    args[3],
                    args[4],
                    args[5],
                    args[6],
                    args[7],
                    args.Length == 9 ? args[8] : null,
                    cancellationToken);
            case >= 6 and <= 8 when args[0].Equals("--transcribe-onnx-audio", StringComparison.OrdinalIgnoreCase):
                return await TranscribeAudioAsync(args, cancellationToken);
            case 4 when args[0].Equals("--align-words", StringComparison.OrdinalIgnoreCase):
                return await ExecuteWordAlignmentAsync(args[1], args[2], args[3], cancellationToken);
            case 4 when args[0].Equals("--quality-rules", StringComparison.OrdinalIgnoreCase):
                return await ExecuteQualityRulesAsync(args[1], args[2], args[3], cancellationToken);
            case 4 or 5 when args[0].Equals("--run-pipeline", StringComparison.OrdinalIgnoreCase):
                return await ExecuteManagedPipelineAsync(
                    args[1],
                    args[2],
                    args[3],
                    args.Length == 5 ? args[4] : null,
                    cancellationToken);
            case 4 when args[0].Equals("--export-dataset", StringComparison.OrdinalIgnoreCase):
                return await ExecuteDatasetExportAsync(args[1], args[2], args[3], cancellationToken);
            default:
                return null;
        }
    }

    private static async Task<int> TranscribeAudioAsync(string[] args, CancellationToken cancellationToken)
    {
        var turnsPath = Path.GetFullPath(args[5]);
        if (!File.Exists(turnsPath))
        {
            Console.Error.WriteLine($"The speaker-turn JSON file was not found: {turnsPath}");
            return 1;
        }
        await using var turnsStream = File.OpenRead(turnsPath);
        var turns = await JsonSerializer.DeserializeAsync<SpeakerTurn[]>(
            turnsStream,
            new JsonSerializerOptions(JsonSerializerDefaults.Web),
            cancellationToken);
        if (turns is null)
        {
            Console.Error.WriteLine("The speaker-turn JSON file did not contain a valid array.");
            return 1;
        }
        return await StageExecution.ExecuteOnnxTranscriptionAsync(
            args[1],
            args[2],
            args[3],
            args[4],
            Path.Combine(Path.GetFullPath(args[2]), "transcription.json"),
            turns,
            args.Length >= 7 ? args[6] : "en",
            128,
            args.Length == 8 ? args[7] : null,
            cancellationToken);
    }

    private static async Task<int> ExecuteManagedPipelineAsync(
        string sourcePathArgument,
        string databasePathArgument,
        string outputRootArgument,
        string? configurationPath,
        CancellationToken cancellationToken)
    {
        var sourcePath = Path.GetFullPath(sourcePathArgument);
        if (!File.Exists(sourcePath))
        {
            Console.Error.WriteLine($"Pipeline source was not found: {sourcePath}");
            return 1;
        }

        var configurationBuilder = new ConfigurationBuilder()
            .AddVoiceFoundryBaseConfiguration();
        if (!string.IsNullOrWhiteSpace(configurationPath))
        {
            var fullConfigurationPath = Path.GetFullPath(configurationPath);
            configurationBuilder
                .SetBasePath(Path.GetDirectoryName(fullConfigurationPath)!)
                .AddJsonFile(Path.GetFileName(fullConfigurationPath), optional: false);
        }
        configurationBuilder.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["VoiceFoundry:Storage:DatabasePath"] = Path.GetFullPath(databasePathArgument),
            ["VoiceFoundry:Storage:PipelineOutputPath"] = Path.GetFullPath(outputRootArgument),
        });
        var configuration = configurationBuilder.Build();
        var voiceFoundry = ResolvedVoiceFoundryConfiguration.Resolve(configuration);

        var services = new ServiceCollection();
        services.AddVoiceFoundryPipelineProviders(voiceFoundry.Pipeline);
        services.AddVoiceFoundryManagement(voiceFoundry);
        await using var provider = services.BuildServiceProvider();

        var contentHash = await HashFileAsync(sourcePath, cancellationToken).ConfigureAwait(false);
        var source = new SourceMedia
        {
            Id = contentHash,
            Path = sourcePath,
            FileName = Path.GetFileName(sourcePath),
            ContentHash = contentHash,
        };
        await provider.GetRequiredService<ISourceCatalog>().UpsertAsync(source, cancellationToken).ConfigureAwait(false);

        var runId = Guid.NewGuid().ToString("N");
        var result = await provider.GetRequiredService<AvailablePipelineExecutor>().ExecuteAsync(
            source,
            runId,
            stage =>
            {
                Console.WriteLine($"Running {stage}...");
                return Task.CompletedTask;
            },
            cancellationToken).ConfigureAwait(false);
        Console.WriteLine($"Pipeline run {result.RunId} completed through {provider.GetRequiredService<AvailablePipelineExecutor>().GetAutomaticCompletionStage()}.");
        return 0;
    }

    private static async Task<int> ExecuteDatasetExportAsync(
        string databasePath,
        string outputRoot,
        string datasetName,
        CancellationToken cancellationToken)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["VoiceFoundry:DatabasePath"] = Path.GetFullPath(databasePath),
            ["VoiceFoundry:Export:OutputPath"] = Path.GetFullPath(outputRoot),
        }).Build();
        var services = new ServiceCollection();
        services.AddScoped<IExportWorker, WavDatasetExportWorker>();
        services.AddVoiceFoundryManagement(configuration);
        await using var provider = services.BuildServiceProvider();
        var dataset = await provider.GetRequiredService<IDatasetExportService>().ExportSelectedAsync(
            datasetName, Path.GetFullPath(outputRoot), "cli", cancellationToken);
        Console.WriteLine($"Dataset {dataset.DatasetId} exported: {dataset.ManifestPath} ({dataset.RecordCount} record(s)).");
        return 0;
    }

    private static async Task<string> HashFileAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static async Task<int> ExecuteOnnxSpeakerIdentificationAudioAsync(
        string sourcePathArgument,
        string outputDirectoryArgument,
        string databasePath,
        string modelPathArgument,
        string enrollmentAudioPathArgument,
        string speakerTurnsPathArgument,
        string targetSpeaker,
        string? configurationPath,
        CancellationToken cancellationToken)
    {
        var turnsPath = Path.GetFullPath(speakerTurnsPathArgument);
        var enrollmentPath = Path.GetFullPath(enrollmentAudioPathArgument);
        if (!File.Exists(turnsPath))
        {
            Console.Error.WriteLine($"The speaker-turn JSON file was not found: {turnsPath}");
            return 1;
        }
        if (!File.Exists(enrollmentPath))
        {
            Console.Error.WriteLine($"The enrollment WAV file was not found: {enrollmentPath}");
            return 1;
        }

        SpeakerTurn[]? turns;
        await using (var stream = File.OpenRead(turnsPath))
        {
            turns = await JsonSerializer.DeserializeAsync<SpeakerTurn[]>(
                stream,
                new JsonSerializerOptions(JsonSerializerDefaults.Web),
                cancellationToken).ConfigureAwait(false);
        }
        if (turns is null)
        {
            Console.Error.WriteLine("The speaker-turn JSON file did not contain a valid array.");
            return 1;
        }

        var extraction = await StageExecution.RunExtractionAsync(sourcePathArgument, outputDirectoryArgument, databasePath, cancellationToken);
        if (extraction.Artifact is null)
        {
            Console.Error.WriteLine(extraction.Error ?? "Audio extraction failed.");
            return 1;
        }

        var options = await VoiceFoundryHostOptions.LoadAsync(configurationPath, cancellationToken);

        return await StageExecution.ExecuteOnnxSpeakerIdentificationAsync(
            extraction,
            databasePath,
            Path.Combine(Path.GetFullPath(outputDirectoryArgument), "speaker-matches.json"),
            modelPathArgument,
            new[]
            {
                new AudioArtifact
                {
                    Path = enrollmentPath,
                    SampleRate = 16_000,
                    Channels = 1,
                    Duration = TimeSpan.Zero,
                },
            },
            turns,
            targetSpeaker,
            options.SpeakerIdentificationThreshold,
            options.SpeakerIdentificationScoringMode,
            options.SpeakerIdentificationMinimumScoringDurationSeconds,
            configurationPath,
            cancellationToken);
    }

    private static async Task<int> ExecuteWordAlignmentAsync(
        string audioPathArgument,
        string transcriptionPathArgument,
        string outputPathArgument,
        CancellationToken cancellationToken)
    {
        var audioPath = Path.GetFullPath(audioPathArgument);
        var transcriptionPath = Path.GetFullPath(transcriptionPathArgument);
        if (!File.Exists(audioPath))
        {
            Console.Error.WriteLine($"Alignment input audio was not found: {audioPath}");
            return 1;
        }

        if (!File.Exists(transcriptionPath))
        {
            Console.Error.WriteLine($"Alignment transcription was not found: {transcriptionPath}");
            return 1;
        }

        try
        {
            await using var transcriptionStream = File.OpenRead(transcriptionPath);
            var transcripts = await JsonSerializer.DeserializeAsync<TranscriptSegment[]>(
                transcriptionStream,
                new JsonSerializerOptions(JsonSerializerDefaults.Web),
                cancellationToken);
            if (transcripts is null)
            {
                Console.Error.WriteLine("Alignment transcription JSON contained no segments.");
                return 1;
            }

            var samples = WaveAudioReader.ReadMono(audioPath, out var sampleRate);
            var duration = samples.Length / (double)sampleRate;
            var result = await new ProportionalWordAlignmentWorker().RunAsync(new WordAlignmentArguments
            {
                RunId = Guid.NewGuid().ToString("N"),
                Source = new SourceMedia
                {
                    Id = "alignment-source",
                    Path = audioPath,
                    FileName = Path.GetFileName(audioPath),
                },
                InputAudio = new AudioArtifact
                {
                    Path = audioPath,
                    SampleRate = sampleRate,
                    Channels = 1,
                    Duration = TimeSpan.FromSeconds(duration),
                },
                Transcripts = transcripts,
                OutputPath = outputPathArgument,
                Backend = "proportional",
            }, cancellationToken);
            if (!result.IsSuccessful || result.Output is null)
            {
                Console.Error.WriteLine(result.Message ?? "Word alignment failed.");
                return 1;
            }

            Console.WriteLine($"M8 proportional word alignment completed: {result.Output.Sum(segment => segment.Words.Count)} word timing(s)");
            Console.WriteLine($"Aligned transcription persisted: {Path.GetFullPath(outputPathArgument)}");
            return 0;
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Word alignment failed: {exception.Message}");
            return 1;
        }
    }

    private static async Task<int> ExecuteQualityRulesAsync(
        string audioPathArgument,
        string segmentsPathArgument,
        string outputPathArgument,
        CancellationToken cancellationToken)
    {
        var audioPath = Path.GetFullPath(audioPathArgument);
        var segmentsPath = Path.GetFullPath(segmentsPathArgument);
        if (!File.Exists(audioPath))
        {
            Console.Error.WriteLine($"Quality input audio was not found: {audioPath}");
            return 1;
        }

        if (!File.Exists(segmentsPath))
        {
            Console.Error.WriteLine($"Quality segment JSON was not found: {segmentsPath}");
            return 1;
        }

        try
        {
            await using var segmentsStream = File.OpenRead(segmentsPath);
            var segments = await JsonSerializer.DeserializeAsync<VoiceSegment[]>(
                segmentsStream,
                new JsonSerializerOptions(JsonSerializerDefaults.Web),
                cancellationToken);
            if (segments is null)
            {
                Console.Error.WriteLine("Quality segment JSON contained no segments.");
                return 1;
            }

            var samples = WaveAudioReader.ReadMono(audioPath, out var sampleRate);
            var duration = samples.Length / (double)sampleRate;
            var result = await new RulesQualityWorker().RunAsync(new QualityArguments
            {
                RunId = Guid.NewGuid().ToString("N"),
                Source = new SourceMedia
                {
                    Id = "quality-source",
                    Path = audioPath,
                    FileName = Path.GetFileName(audioPath),
                },
                InputAudio = new AudioArtifact
                {
                    Path = audioPath,
                    SampleRate = sampleRate,
                    Channels = 1,
                    Duration = TimeSpan.FromSeconds(duration),
                },
                Segments = segments,
                OutputPath = outputPathArgument,
                MinimumDurationSeconds = 0.5,
                MaximumDurationSeconds = 20.0,
                RequireTranscript = true,
                RejectOverlap = true,
                RequireSpeakerMatch = true,
            }, cancellationToken);
            if (!result.IsSuccessful || result.Output is null)
            {
                Console.Error.WriteLine(result.Message ?? "Quality evaluation failed.");
                return 1;
            }

            var accepted = result.Output.Count(segment => segment.Quality?.Accepted == true);
            Console.WriteLine($"M9 rules quality evaluation completed: {accepted}/{result.Output.Count} segment(s) accepted");
            Console.WriteLine($"Quality result persisted: {Path.GetFullPath(outputPathArgument)}");
            return 0;
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Quality evaluation failed: {exception.Message}");
            return 1;
        }
    }
}
