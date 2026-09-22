using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using VoiceFoundry.App.Host;
using VoiceFoundry.Application.Management;
using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;
using VoiceFoundry.Data.Sqlite;
using CyhOrtAdapter.Native;
using VoiceFoundry.Processing.Diarization.CommunityOnnx;
using VoiceFoundry.Processing.Diarization.SingleSpeaker;
using VoiceFoundry.Processing.Extraction.FFmpeg;
using VoiceFoundry.Processing.Export.Wav;
using VoiceFoundry.Processing.Separation.CyhOrt;
using VoiceFoundry.Processing.Separation.DemucsPython;
using VoiceFoundry.Processing.SpeakerIdentification.EcapaOnnx;
using VoiceFoundry.Processing.Transcription.WhisperOnnx;
using VoiceFoundry.Processing.Vad.Energy;
using VoiceFoundry.Processing.Vad.SileroPython;
using VoiceFoundry.Processing.Alignment.Proportional;
using VoiceFoundry.Processing.Quality.Rules;
using VoiceFoundry.Processing.Shared.Audio;
using VoiceFoundry.Validation.M7;
using VoiceFoundry.Hosting;
using VoiceFoundry.Hosting.Configuration;
using VoiceFoundry.Hosting.Pipeline;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        using var shutdown = new CancellationTokenSource();
        Console.CancelKeyPress += (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            shutdown.Cancel();
        };
        var cancellationToken = shutdown.Token;

        try
        {
            if (args.Length == 4 && string.Equals(args[0], "--extract-audio", StringComparison.OrdinalIgnoreCase))
            {
                return await ExecuteExtractionAsync(args[1], args[2], args[3], cancellationToken);
            }

            if (args.Length == 3 && string.Equals(args[0], "--extract-smoke", StringComparison.OrdinalIgnoreCase))
            {
                var workspaceDirectory = Path.GetFullPath(args[2]);
                Directory.CreateDirectory(workspaceDirectory);
                var fixturePath = Path.Combine(workspaceDirectory, "m1-fixture.wav");
                WriteTestWave(fixturePath);
                return await ExecuteExtractionAsync(fixturePath, Path.Combine(workspaceDirectory, "audio"), args[1], cancellationToken);
            }

            if ((args.Length == 5 || args.Length == 6) && string.Equals(args[0], "--vad-audio", StringComparison.OrdinalIgnoreCase))
            {
                return await ExecuteVadAsync(args[1], args[2], args[3], args[4], requireSpeech: false, args.Length == 6 ? args[5] : null, cancellationToken);
            }

            if ((args.Length == 3 || args.Length == 4) && string.Equals(args[0], "--vad-smoke", StringComparison.OrdinalIgnoreCase))
            {
                var workspaceDirectory = Path.GetFullPath(args[2]);
                Directory.CreateDirectory(workspaceDirectory);
                var fixturePath = Path.Combine(workspaceDirectory, "m2-fixture.wav");
                WriteTestWave(fixturePath);
                return await ExecuteVadAsync(
                    fixturePath,
                    Path.Combine(workspaceDirectory, "audio"),
                    args[1],
                    Path.Combine(workspaceDirectory, "vad.json"),
                    requireSpeech: true,
                    args.Length == 4 ? args[3] : null,
                    cancellationToken);
            }

            if ((args.Length == 5 || args.Length == 6) && string.Equals(args[0], "--separate-audio", StringComparison.OrdinalIgnoreCase))
            {
                return await ExecuteSeparationAsync(args[1], args[2], args[3], args[4], requireOutput: false, args.Length == 6 ? args[5] : null, cancellationToken);
            }

            if ((args.Length == 4 || args.Length == 5) && string.Equals(args[0], "--separate-smoke", StringComparison.OrdinalIgnoreCase))
            {
                var workspaceDirectory = Path.GetFullPath(args[2]);
                Directory.CreateDirectory(workspaceDirectory);
                var fixturePath = Path.Combine(workspaceDirectory, "m2b-fixture.wav");
                WriteTestWave(fixturePath);
                return await ExecuteSeparationAsync(
                    fixturePath,
                    Path.Combine(workspaceDirectory, "audio"),
                    args[1],
                    args[3],
                    requireOutput: true,
                    args.Length == 5 ? args[4] : null,
                    cancellationToken);
            }

            if ((args.Length == 3 || args.Length == 4) && string.Equals(args[0], "--diarize-smoke", StringComparison.OrdinalIgnoreCase))
            {
                var workspaceDirectory = Path.GetFullPath(args[2]);
                Directory.CreateDirectory(workspaceDirectory);
                var fixturePath = Path.Combine(workspaceDirectory, "m3-fixture.wav");
                WriteTestWave(fixturePath);
                return await ExecuteDiarizationAsync(
                    fixturePath,
                    Path.Combine(workspaceDirectory, "audio"),
                    args[1],
                    Path.Combine(workspaceDirectory, "diarization.json"),
                    args.Length == 4 ? args[3] : null,
                    cancellationToken);
            }

            if ((args.Length == 5 || args.Length == 6) && string.Equals(args[0], "--diarize-onnx-smoke", StringComparison.OrdinalIgnoreCase))
            {
                var workspaceDirectory = Path.GetFullPath(args[2]);
                Directory.CreateDirectory(workspaceDirectory);
                var fixturePath = Path.Combine(workspaceDirectory, "m4-fixture.wav");
                WriteTestWave(fixturePath, durationSeconds: 12);
                return await ExecuteOnnxDiarizationAsync(
                    fixturePath,
                    Path.Combine(workspaceDirectory, "audio"),
                    args[1],
                    Path.Combine(workspaceDirectory, "diarization.json"),
                    args[3],
                    args[4],
                    args.Length == 6 ? args[5] : null,
                    cancellationToken);
            }

            if ((args.Length == 6 || args.Length == 7) && string.Equals(args[0], "--diarize-onnx-audio", StringComparison.OrdinalIgnoreCase))
            {
                return await ExecuteOnnxDiarizationAsync(
                    args[1],
                    args[2],
                    args[3],
                    Path.Combine(Path.GetFullPath(args[2]), "diarization.json"),
                    args[4],
                    args[5],
                    args.Length == 7 ? args[6] : null,
                    cancellationToken);
            }

            if ((args.Length == 4 || args.Length == 5) && string.Equals(args[0], "--identify-onnx-smoke", StringComparison.OrdinalIgnoreCase))
            {
                var workspaceDirectory = Path.GetFullPath(args[2]);
                Directory.CreateDirectory(workspaceDirectory);
                var fixturePath = Path.Combine(workspaceDirectory, "m5-fixture.wav");
                WriteTestWave(fixturePath, durationSeconds: 12);
                return await ExecuteOnnxSpeakerIdentificationSmokeAsync(
                    args[1],
                    workspaceDirectory,
                    args[3],
                    args.Length == 5 ? args[4] : null,
                    cancellationToken);
            }

            if (args.Length is >= 2 and <= 4 && string.Equals(args[0], "--inspect-onnx", StringComparison.OrdinalIgnoreCase))
            {
                var executionProvider = args.Length == 2
                    ? OnnxExecutionProviderOptions.Cpu
                    : OnnxExecutionProviderOptions.Parse(
                        args[2],
                        args.Length == 4 ? args[3] : null,
                        "--inspect-onnx");
                using var session = new CyhOrtModelSession(args[1], executionProvider);
                Console.WriteLine($"Model: {Path.GetFullPath(args[1])}");
                Console.WriteLine($"Execution provider: {session.ExecutionProvider.ProviderName}" +
                    (session.ExecutionProvider.Device is null ? string.Empty : $"/{session.ExecutionProvider.Device}"));
                Console.WriteLine("Inputs:");
                foreach (var input in session.Inputs)
                    Console.WriteLine($"  {input.Name}: {input.ElementType} [{string.Join(',', input.Shape)}] {input.TypeName}");
                Console.WriteLine("Outputs:");
                foreach (var output in session.Outputs)
                    Console.WriteLine($"  {output.Name}: {output.ElementType} [{string.Join(',', output.Shape)}] {output.TypeName}");
                return 0;
            }

            if ((args.Length == 8 || args.Length == 9) && string.Equals(args[0], "--identify-onnx-audio", StringComparison.OrdinalIgnoreCase))
            {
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
            }

            if (args.Length == 4 && string.Equals(args[0], "--transcribe-onnx-smoke", StringComparison.OrdinalIgnoreCase))
            {
                var workspaceDirectory = Path.GetFullPath(args[2]);
                Directory.CreateDirectory(workspaceDirectory);
                var fixturePath = Path.Combine(workspaceDirectory, "m6-fixture.wav");
                WriteTestWave(fixturePath, durationSeconds: 12);
                return await ExecuteOnnxTranscriptionAsync(
                    fixturePath,
                    Path.Combine(workspaceDirectory, "audio"),
                    args[1],
                    args[3],
                    Path.Combine(workspaceDirectory, "transcription.json"),
                    new[]
                    {
                        new SpeakerTurn { Id = "turn-0000", StartSeconds = 0, EndSeconds = 3, Speaker = "speaker-1" },
                        new SpeakerTurn { Id = "turn-0001", StartSeconds = 3, EndSeconds = 6, Speaker = "speaker-1" },
                        new SpeakerTurn { Id = "turn-0002", StartSeconds = 6, EndSeconds = 9, Speaker = "speaker-1" },
                        new SpeakerTurn { Id = "turn-0003", StartSeconds = 9, EndSeconds = 12, Speaker = "speaker-1" },
                    },
                    "en",
                    32,
                    null,
                    cancellationToken);
            }

            if (args.Length is >= 6 and <= 8 && string.Equals(args[0], "--transcribe-onnx-audio", StringComparison.OrdinalIgnoreCase))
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
                return await ExecuteOnnxTranscriptionAsync(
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

            if (args.Length == 4 && string.Equals(args[0], "--align-words", StringComparison.OrdinalIgnoreCase))
            {
                return await ExecuteWordAlignmentAsync(args[1], args[2], args[3], cancellationToken);
            }

            if (args.Length == 4 && string.Equals(args[0], "--quality-rules", StringComparison.OrdinalIgnoreCase))
            {
                return await ExecuteQualityRulesAsync(args[1], args[2], args[3], cancellationToken);
            }

            if (args.Length == 2 && string.Equals(args[0], "--data-smoke", StringComparison.OrdinalIgnoreCase))
            {
                var databasePath = args[1];
                var smokeAudioPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(databasePath))!, "m11-preview.wav");
                WriteTestWave(smokeAudioPath, durationSeconds: 2);
                var source = new SourceMedia
                {
                    Id = "smoke-source",
                    Path = smokeAudioPath,
                    FileName = "smoke.wav",
                };
                var sourceCatalog = new SqliteSourceCatalog(databasePath);
                await sourceCatalog.UpsertAsync(source, cancellationToken);
                var storedSource = await sourceCatalog.GetAsync(source.Id, cancellationToken);

                var segment = new VoiceSegment
                {
                    Id = "smoke-segment",
                    SourceId = source.Id,
                    StartSeconds = 0,
                    EndSeconds = 1.5,
                    AudioPath = smokeAudioPath,
                    Text = "smoke",
                };
                var segmentCatalog = new SqliteSegmentCatalog(databasePath);
                await segmentCatalog.UpsertAsync(segment, cancellationToken);
                var storedSegments = await segmentCatalog.ListBySourceAsync(source.Id, cancellationToken);

                var dataset = new ExportedDataset
                {
                    ManifestPath = "smoke-manifest.json",
                    RecordCount = 1,
                };
                var datasetCatalog = new SqliteDatasetCatalog(databasePath);
                await datasetCatalog.UpsertAsync(dataset, cancellationToken);
                var storedDataset = await datasetCatalog.GetAsync(dataset.ManifestPath, cancellationToken);

                var alignment = new WordAlignmentRecord
                {
                    RunId = "smoke-alignment",
                    SourceId = source.Id,
                    InputRunId = "smoke-transcription",
                    Backend = "proportional",
                    InputAudioPath = source.Path,
                    OutputPath = "smoke-alignment.json",
                    Segments = new[]
                    {
                        new TranscriptSegment
                        {
                            Id = segment.Id,
                            StartSeconds = segment.StartSeconds,
                            EndSeconds = segment.EndSeconds,
                            Text = segment.Text,
                        },
                    },
                    CompletedAt = DateTimeOffset.UtcNow,
                };
                var alignmentCatalog = new SqliteWordAlignmentCatalog(databasePath);
                await alignmentCatalog.UpsertAsync(alignment, cancellationToken);
                var storedAlignment = await alignmentCatalog.GetAsync(alignment.RunId, cancellationToken);

                var assessedSegment = segment with
                {
                    SpeakerMatch = true,
                    Quality = new QualityAssessment { Accepted = true },
                };
                var quality = new QualityEvaluationRecord
                {
                    RunId = "smoke-quality",
                    SourceId = source.Id,
                    InputRunId = alignment.RunId,
                    Backend = "rules",
                    InputAudioPath = source.Path,
                    OutputPath = "smoke-quality.json",
                    Segments = new[] { assessedSegment },
                    CompletedAt = DateTimeOffset.UtcNow,
                };
                var qualityCatalog = new SqliteQualityAssessmentCatalog(databasePath);
                await qualityCatalog.UpsertAsync(quality, cancellationToken);
                var storedQuality = await qualityCatalog.GetAsync(quality.RunId, cancellationToken);

                await segmentCatalog.UpsertAsync(assessedSegment, cancellationToken);
                var management = new SegmentManagementService(segmentCatalog);
                await management.SetReviewAsync(source.Id, segment.Id, ReviewStatus.Approved, "smoke-reviewer", "approved", cancellationToken);
                await management.SetAuthorizationAsync(source.Id, segment.Id, AuthorizationStatus.Authorized, "smoke-reviewer", "authorized", cancellationToken);
                var selectedSegment = await management.SetEnrollmentAsync(source.Id, segment.Id, true, "smoke-reviewer", "enrollment", cancellationToken);
                var selectedPage = await management.QueryAsync(new SegmentQuery
                {
                    SourceId = source.Id,
                    EnrollmentSelected = true,
                    Limit = 10,
                }, cancellationToken);
                var rejectedSegment = await management.SetAuthorizationAsync(
                    source.Id, segment.Id, AuthorizationStatus.Rejected, "smoke-reviewer", "gate probe", cancellationToken);

                if (storedSource?.Id != source.Id ||
                    storedSegments.Count != 1 ||
                    storedDataset?.ManifestPath != dataset.ManifestPath ||
                    storedAlignment?.InputRunId != "smoke-transcription" ||
                    storedQuality?.InputRunId != alignment.RunId ||
                    storedQuality.Segments.Single().Quality?.Accepted != true ||
                    !selectedSegment.Enrollment.Selected ||
                    selectedPage.TotalCount != 1 ||
                    rejectedSegment.Enrollment.Selected ||
                    SegmentGateEvaluator.Evaluate(rejectedSegment).Code != "authorization_rejected")
                {
                    Console.Error.WriteLine("Data smoke failed.");
                    return 1;
                }

                Console.WriteLine("Data smoke passed: catalogs, review, authorization, enrollment gating, and paging persisted successfully.");
                return 0;
            }

            if ((args.Length == 2 || args.Length == 3) && string.Equals(args[0], "--m7-evaluate", StringComparison.OrdinalIgnoreCase))
            {
                return await ExecuteM7EvaluationAsync(args[1], args.Length == 3 ? args[2] : null, cancellationToken);
            }

            if ((args.Length == 4 || args.Length == 5) && string.Equals(args[0], "--run-pipeline", StringComparison.OrdinalIgnoreCase))
            {
                return await ExecuteManagedPipelineAsync(
                    args[1],
                    args[2],
                    args[3],
                    args.Length == 5 ? args[4] : null,
                    cancellationToken);
            }

            if (args.Length == 4 && string.Equals(args[0], "--export-dataset", StringComparison.OrdinalIgnoreCase))
                return await ExecuteDatasetExportAsync(args[1], args[2], args[3], cancellationToken);

            if (args.Length == 3 && string.Equals(args[0], "--export-smoke", StringComparison.OrdinalIgnoreCase))
                return await ExecuteDatasetExportSmokeAsync(args[1], args[2], cancellationToken);

            Console.WriteLine("VoiceFoundry host commands:");
            Console.WriteLine("  --extract-audio <sourcePath> <outputDirectory> <databasePath>");
            Console.WriteLine("  --extract-smoke <databasePath> <workspaceDirectory>");
            Console.WriteLine("  --vad-audio <sourcePath> <outputDirectory> <databasePath> <vadOutputPath> [configPath]");
            Console.WriteLine("  --vad-smoke <databasePath> <workspaceDirectory> [configPath]");
            Console.WriteLine("  --separate-audio <sourcePath> <outputDirectory> <databasePath> <modelPath> [configPath]");
            Console.WriteLine("  --separate-smoke <databasePath> <workspaceDirectory> <modelPath> [configPath]");
            Console.WriteLine("  --diarize-smoke <databasePath> <workspaceDirectory> [configPath]");
            Console.WriteLine("  --diarize-onnx-smoke <databasePath> <workspaceDirectory> <segmentationModelPath> <embeddingModelPath> [configPath]");
            Console.WriteLine("  --diarize-onnx-audio <sourcePath> <outputDirectory> <databasePath> <segmentationModelPath> <embeddingModelPath> [configPath]");
            Console.WriteLine("  --identify-onnx-smoke <databasePath> <workspaceDirectory> <modelPath> [configPath]");
            Console.WriteLine("  --identify-onnx-audio <sourcePath> <outputDirectory> <databasePath> <modelPath> <enrollmentAudioPath> <speakerTurnsPath> <targetSpeaker> [configPath]");
            Console.WriteLine("  --transcribe-onnx-smoke <databasePath> <workspaceDirectory> <modelDirectory>");
            Console.WriteLine("  --transcribe-onnx-audio <sourcePath> <outputDirectory> <databasePath> <modelDirectory> <speakerTurnsPath> [language] [configurationPath]");
            Console.WriteLine("  --align-words <audioPath> <transcriptionJson> <outputPath>");
            Console.WriteLine("  --quality-rules <audioPath> <segmentsJson> <outputPath>");
            Console.WriteLine("  --inspect-onnx <modelPath> [cpu|openvino] [CPU|GPU]");
            Console.WriteLine("  --data-smoke <databasePath>");
            Console.WriteLine("  --m7-evaluate <manifestPath> [reportPath]");
            Console.WriteLine("  --run-pipeline <sourcePath> <databasePath> <outputRoot> [configurationPath]");
            Console.WriteLine("  --export-dataset <databasePath> <outputRoot> <datasetName>");
            Console.WriteLine("  --export-smoke <databasePath> <workspaceDirectory>");
            return 0;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Console.Error.WriteLine("VoiceFoundry operation cancelled.");
            return 130;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception.Message);
            return 1;
        }
    }

    static async Task<int> ExecuteManagedPipelineAsync(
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
        RegisterManagedPipelineProviders(services, voiceFoundry.Pipeline);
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

    static void RegisterManagedPipelineProviders(
        IServiceCollection services,
        VoiceFoundryPipelineOptions options)
    {
        services.AddScoped<IAudioExtractor, FFmpegAudioExtractor>();

        if (options.EnableSeparation)
        {
            var backend = options.SeparationBackend;
            if (backend.Equals("python", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(options.SeparationExecutablePath))
                    throw new InvalidOperationException("A separation executable path is required for the Python backend.");
                services.AddScoped<IVocalSeparator>(_ => new DemucsPythonVocalSeparator(
                    options.SeparationExecutablePath,
                    options.SeparationWorkingDirectory,
                    TimeSpan.FromSeconds(options.SeparationTimeoutSeconds)));
            }
            else if (backend.Equals("cyh_ort", StringComparison.OrdinalIgnoreCase))
            {
                services.AddScoped<IVocalSeparator, DemucsVocalSeparator>();
            }
            else
            {
                throw new InvalidOperationException($"Unsupported separation backend '{backend}'.");
            }
        }

        var vadBackend = options.VadBackend;
        if (vadBackend.Equals("silero_python", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(options.VadExecutablePath))
                throw new InvalidOperationException("A Silero VAD executable path is required for the Python backend.");
            services.AddScoped<IVadWorker>(_ => new SileroVadPythonWorker(
                options.VadExecutablePath,
                options.VadWorkingDirectory,
                TimeSpan.FromSeconds(options.VadTimeoutSeconds)));
        }
        else if (vadBackend.Equals("energy", StringComparison.OrdinalIgnoreCase))
        {
            services.AddScoped<IVadWorker, EnergyVadWorker>();
        }
        else
        {
            throw new InvalidOperationException($"Unsupported VAD backend '{vadBackend}'.");
        }

        var diarizationBackend = options.DiarizationBackend;
        if (diarizationBackend.Equals("community1_onnx", StringComparison.OrdinalIgnoreCase))
            services.AddScoped<IDiarizationWorker, CommunityOnnxDiarizationWorker>();
        else if (diarizationBackend.Equals("single_speaker", StringComparison.OrdinalIgnoreCase))
            services.AddScoped<IDiarizationWorker, SingleSpeakerDiarizationWorker>();
        else
            throw new InvalidOperationException($"Unsupported diarization backend '{diarizationBackend}'.");

        services.AddScoped<ISpeakerIdentificationWorker, EcapaOnnxSpeakerIdentificationWorker>();
        services.AddScoped<ITranscriptionWorker, WhisperOnnxTranscriptionWorker>();
        services.AddScoped<IWordAlignmentWorker, ProportionalWordAlignmentWorker>();
        services.AddScoped<IQualityWorker, RulesQualityWorker>();
        services.AddScoped<IExportWorker, WavDatasetExportWorker>();
    }

    static async Task<int> ExecuteDatasetExportAsync(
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

    static async Task<int> ExecuteDatasetExportSmokeAsync(
        string databasePath,
        string workspaceDirectory,
        CancellationToken cancellationToken)
    {
        var workspace = Path.GetFullPath(workspaceDirectory);
        Directory.CreateDirectory(workspace);
        var audioPath = Path.Combine(workspace, "export-source.wav");
        WriteTestWave(audioPath, durationSeconds: 2);
        var source = new SourceMedia { Id = "export-source", Path = audioPath, FileName = "export-source.wav" };
        var segment = new VoiceSegment
        {
            Id = "export-segment",
            SourceId = source.Id,
            AudioPath = audioPath,
            StartSeconds = 0.25,
            EndSeconds = 1.75,
            Text = "export smoke",
            TargetSpeaker = "speaker-1",
            SpeakerMatch = true,
            Quality = new QualityAssessment { Accepted = true },
            Review = new ReviewDecision { Status = ReviewStatus.Approved, Reviewer = "smoke", ReviewedAt = DateTimeOffset.UtcNow },
            Authorization = new AuthorizationDecision { Status = AuthorizationStatus.Authorized, Reviewer = "smoke", DecidedAt = DateTimeOffset.UtcNow },
            Enrollment = new EnrollmentDecision { Selected = true, SelectedBy = "smoke", SelectedAt = DateTimeOffset.UtcNow },
        };
        var sourceCatalog = new SqliteSourceCatalog(databasePath);
        var segmentCatalog = new SqliteSegmentCatalog(databasePath);
        var datasetCatalog = new SqliteDatasetCatalog(databasePath);
        await sourceCatalog.UpsertAsync(source, cancellationToken);
        await segmentCatalog.UpsertAsync(segment, cancellationToken);
        var service = new DatasetExportService(segmentCatalog, sourceCatalog, datasetCatalog, new WavDatasetExportWorker());
        var outputRoot = Path.Combine(workspace, "datasets");
        var first = await service.ExportSelectedAsync("smoke-dataset", outputRoot, "smoke", cancellationToken);
        var second = await service.ExportSelectedAsync("smoke-dataset", outputRoot, "smoke", cancellationToken);
        if (first.DatasetId != second.DatasetId || first.ManifestHash != second.ManifestHash ||
            first.RecordCount != 1 || first.AudioPaths.Count != 1 || !File.Exists(first.ManifestPath))
            throw new InvalidOperationException("Idempotent dataset export smoke failed.");

        await segmentCatalog.UpsertAsync(segment with
        {
            Authorization = new AuthorizationDecision { Status = AuthorizationStatus.Rejected, Reviewer = "smoke", DecidedAt = DateTimeOffset.UtcNow },
        }, cancellationToken);
        try
        {
            await service.ExportSelectedAsync("blocked-dataset", outputRoot, "smoke", cancellationToken);
            throw new InvalidOperationException("Export gate smoke unexpectedly accepted a rejected segment.");
        }
        catch (InvalidOperationException exception) when (exception.Message.Contains("Authorization rejected", StringComparison.Ordinal))
        {
        }

        Console.WriteLine($"Dataset export smoke passed: {first.DatasetId}, idempotent manifest and gate rejection verified.");
        return 0;
    }

    static async Task<string> HashFileAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    static async Task<int> ExecuteM7EvaluationAsync(
        string manifestPathArgument,
        string? reportPathArgument,
        CancellationToken cancellationToken)
    {
        var evaluator = new M7ValidationEvaluator();
        var report = await evaluator.EvaluateAsync(
            manifestPathArgument,
            reportPathArgument,
            cancellationToken).ConfigureAwait(false);
        Console.WriteLine($"M7 validation {(report.Passed ? "passed" : "failed")}: {report.PassedCaseCount}/{report.CaseCount} case(s) passed.");
        Console.WriteLine($"M7 report: {report.ReportPath}");
        foreach (var result in report.Cases)
        {
            Console.WriteLine($"  {result.CaseId}: {(result.Passed ? "passed" : "failed")}" +
                (result.Errors.Count == 0 ? string.Empty : $" ({result.Errors.Count} error(s))"));
        }
        return report.Passed ? 0 : 1;
    }

    static async Task<int> ExecuteExtractionAsync(
        string sourcePathArgument,
        string outputDirectoryArgument,
        string databasePath,
        CancellationToken cancellationToken)
    {
        var execution = await RunExtractionAsync(sourcePathArgument, outputDirectoryArgument, databasePath, cancellationToken);
        if (execution.Artifact is null)
        {
            Console.Error.WriteLine(execution.Error ?? "Audio extraction failed.");
            return 1;
        }

        Console.WriteLine($"Audio extraction passed: {execution.Artifact.Path}");
        Console.WriteLine($"Source registered: {execution.Source.Id}; run persisted: {execution.RunId}");
        return 0;
    }

    static async Task<int> ExecuteVadAsync(
        string sourcePathArgument,
        string outputDirectoryArgument,
        string databasePath,
        string vadOutputPath,
        bool requireSpeech,
        string? configurationPath,
        CancellationToken cancellationToken)
    {
        var extraction = await RunExtractionAsync(sourcePathArgument, outputDirectoryArgument, databasePath, cancellationToken);
        if (extraction.Artifact is null)
        {
            Console.Error.WriteLine(extraction.Error ?? "Audio extraction failed.");
            return 1;
        }

        var options = await VoiceFoundryHostOptions.LoadAsync(configurationPath, cancellationToken);
        var vadWorker = CreateVadWorker(options, configurationPath);
        var result = await vadWorker.RunAsync(new VadArguments
        {
            RunId = extraction.RunId,
            Source = extraction.Source,
            InputAudio = extraction.Artifact,
            OutputPath = vadOutputPath,
            Backend = options.VadBackend,
            SampleRate = string.Equals(options.VadBackend, "silero_python", StringComparison.OrdinalIgnoreCase)
                ? 16_000
                : extraction.Artifact.SampleRate,
            Threshold = options.VadThreshold,
            MinSpeechDurationMilliseconds = options.VadMinimumSpeechDurationMilliseconds,
            MinSilenceDurationMilliseconds = options.VadMinimumSilenceDurationMilliseconds,
        }, cancellationToken);
        if (!result.IsSuccessful || result.Output is null)
        {
            Console.Error.WriteLine(result.Message ?? "Voice-activity detection failed.");
            return 1;
        }

        var detection = new SpeechDetectionRecord
        {
            RunId = extraction.RunId,
            SourceId = extraction.Source.Id,
            OutputPath = Path.GetFullPath(vadOutputPath),
            Intervals = result.Output,
            CompletedAt = DateTimeOffset.UtcNow,
        };
        var catalog = new SqliteSpeechIntervalCatalog(databasePath);
        await catalog.UpsertAsync(detection, cancellationToken);

        var storedDetection = await catalog.GetAsync(extraction.RunId, cancellationToken);
        var latestDetection = await catalog.GetLatestBySourceAsync(extraction.Source.Id, cancellationToken);
        if (storedDetection?.RunId != extraction.RunId ||
            latestDetection?.RunId != extraction.RunId ||
            storedDetection.Intervals.Count != result.Output.Count ||
            !File.Exists(detection.OutputPath) ||
            (requireSpeech && result.Output.Count == 0))
        {
            Console.Error.WriteLine("VAD completed but its persisted result could not be verified.");
            return 1;
        }

        Console.WriteLine($"M2 VAD passed: {result.Output.Count} speech interval(s)");
        Console.WriteLine($"VAD result persisted: {detection.OutputPath}");
        return 0;
    }

    static async Task<int> ExecuteDiarizationAsync(
        string sourcePathArgument,
        string outputDirectoryArgument,
        string databasePath,
        string diarizationOutputPath,
        string? configurationPath,
        CancellationToken cancellationToken)
    {
        var extraction = await RunExtractionAsync(sourcePathArgument, outputDirectoryArgument, databasePath, cancellationToken);
        if (extraction.Artifact is null)
        {
            Console.Error.WriteLine(extraction.Error ?? "Audio extraction failed.");
            return 1;
        }

        var diarizationDirectory = Path.GetDirectoryName(Path.GetFullPath(diarizationOutputPath))!;
        Directory.CreateDirectory(diarizationDirectory);
        var vadOutputPath = Path.Combine(diarizationDirectory, "vad.json");
        var options = await VoiceFoundryHostOptions.LoadAsync(configurationPath, cancellationToken);
        var vadWorker = CreateVadWorker(options, configurationPath);
        var vad = await vadWorker.RunAsync(new VadArguments
        {
            RunId = extraction.RunId,
            Source = extraction.Source,
            InputAudio = extraction.Artifact,
            OutputPath = vadOutputPath,
            Backend = options.VadBackend,
            SampleRate = string.Equals(options.VadBackend, "silero_python", StringComparison.OrdinalIgnoreCase)
                ? 16_000
                : extraction.Artifact.SampleRate,
            Threshold = options.VadThreshold,
            MinSpeechDurationMilliseconds = options.VadMinimumSpeechDurationMilliseconds,
            MinSilenceDurationMilliseconds = options.VadMinimumSilenceDurationMilliseconds,
        }, cancellationToken);
        if (!vad.IsSuccessful || vad.Output is null)
        {
            Console.Error.WriteLine(vad.Message ?? "Voice-activity detection failed.");
            return 1;
        }

        var detection = new SpeechDetectionRecord
        {
            RunId = extraction.RunId,
            SourceId = extraction.Source.Id,
            OutputPath = Path.GetFullPath(vadOutputPath),
            Intervals = vad.Output,
            CompletedAt = DateTimeOffset.UtcNow,
        };
        var vadCatalog = new SqliteSpeechIntervalCatalog(databasePath);
        await vadCatalog.UpsertAsync(detection, cancellationToken);

        var result = await new SingleSpeakerDiarizationWorker().RunAsync(new DiarizationArguments
        {
            RunId = extraction.RunId,
            Source = extraction.Source,
            InputAudio = extraction.Artifact,
            SpeechIntervals = vad.Output,
            OutputPath = diarizationOutputPath,
            Backend = options.DiarizationBackend,
            Model = options.DiarizationModel,
            ExpectedSpeakerCount = options.ExpectedSpeakerCount,
            MinimumSpeakerCount = options.MinimumSpeakerCount,
            MaximumSpeakerCount = options.MaximumSpeakerCount,
        }, cancellationToken);
        if (!result.IsSuccessful || result.Output is null)
        {
            Console.Error.WriteLine(result.Message ?? "Diarization failed.");
            return 1;
        }

        var diarization = new SpeakerDiarizationRecord
        {
            RunId = extraction.RunId,
            SourceId = extraction.Source.Id,
            Backend = options.DiarizationBackend,
            Model = options.DiarizationModel,
            InputAudioPath = extraction.Artifact.Path,
            OutputPath = Path.GetFullPath(diarizationOutputPath),
            Turns = result.Output,
            CompletedAt = DateTimeOffset.UtcNow,
        };
        var catalog = new SqliteSpeakerTurnCatalog(databasePath);
        await catalog.UpsertAsync(diarization, cancellationToken);

        var storedDiarization = await catalog.GetAsync(extraction.RunId, cancellationToken);
        var latestDiarization = await catalog.GetLatestBySourceAsync(extraction.Source.Id, cancellationToken);
        if (storedDiarization?.RunId != extraction.RunId ||
            latestDiarization?.RunId != extraction.RunId ||
            storedDiarization.Turns.Count != result.Output.Count ||
            !File.Exists(diarization.OutputPath))
        {
            Console.Error.WriteLine("Diarization completed but its persisted result could not be verified.");
            return 1;
        }

        Console.WriteLine($"M3 diarization passed: {result.Output.Count} speaker turn(s)");
        Console.WriteLine($"Diarization result persisted: {diarization.OutputPath}");
        return 0;
    }

    static async Task<int> ExecuteOnnxDiarizationAsync(
        string sourcePathArgument,
        string outputDirectoryArgument,
        string databasePath,
        string diarizationOutputPath,
        string segmentationModelPathArgument,
        string embeddingModelPathArgument,
        string? configurationPath,
        CancellationToken cancellationToken)
    {
        var extraction = await RunExtractionAsync(sourcePathArgument, outputDirectoryArgument, databasePath, cancellationToken);
        if (extraction.Artifact is null)
        {
            Console.Error.WriteLine(extraction.Error ?? "Audio extraction failed.");
            return 1;
        }

        var diarizationDirectory = Path.GetDirectoryName(Path.GetFullPath(diarizationOutputPath))!;
        Directory.CreateDirectory(diarizationDirectory);
        var vadOutputPath = Path.Combine(diarizationDirectory, "vad.json");
        var options = await VoiceFoundryHostOptions.LoadAsync(configurationPath, cancellationToken);
        var vadWorker = CreateVadWorker(options, configurationPath);
        var vad = await vadWorker.RunAsync(new VadArguments
        {
            RunId = extraction.RunId,
            Source = extraction.Source,
            InputAudio = extraction.Artifact,
            OutputPath = vadOutputPath,
            Backend = options.VadBackend,
            SampleRate = string.Equals(options.VadBackend, "silero_python", StringComparison.OrdinalIgnoreCase)
                ? 16_000
                : extraction.Artifact.SampleRate,
            Threshold = options.VadThreshold,
            MinSpeechDurationMilliseconds = options.VadMinimumSpeechDurationMilliseconds,
            MinSilenceDurationMilliseconds = options.VadMinimumSilenceDurationMilliseconds,
        }, cancellationToken);
        if (!vad.IsSuccessful || vad.Output is null)
        {
            Console.Error.WriteLine(vad.Message ?? "Voice-activity detection failed.");
            return 1;
        }

        var detection = new SpeechDetectionRecord
        {
            RunId = extraction.RunId,
            SourceId = extraction.Source.Id,
            OutputPath = Path.GetFullPath(vadOutputPath),
            Intervals = vad.Output,
            CompletedAt = DateTimeOffset.UtcNow,
        };
        var vadCatalog = new SqliteSpeechIntervalCatalog(databasePath);
        await vadCatalog.UpsertAsync(detection, cancellationToken);

        var result = await new CommunityOnnxDiarizationWorker(
            new ConfiguredOnnxSessionFactory(LoadOnnxSessionPolicy(configurationPath)),
            new CommunityOnnxDiagnosticOptions
            {
                WriteEmbeddingCachePath = ResolveOptionalConfiguredPath(
                    options.DiarizationWriteEmbeddingCachePath,
                    configurationPath),
                ReplayEmbeddingCachePath = ResolveOptionalConfiguredPath(
                    options.DiarizationReplayEmbeddingCachePath,
                    configurationPath),
                ClusterAssignmentsPath = ResolveOptionalConfiguredPath(
                    options.DiarizationClusterAssignmentsPath,
                    configurationPath),
            }).RunAsync(new DiarizationArguments
        {
            RunId = extraction.RunId,
            Source = extraction.Source,
            InputAudio = extraction.Artifact,
            SpeechIntervals = vad.Output,
            OutputPath = diarizationOutputPath,
            Backend = "community1_onnx",
            Model = "speaker-diarization-community-1-onnx",
            SegmentationModelPath = Path.GetFullPath(segmentationModelPathArgument),
            EmbeddingModelPath = Path.GetFullPath(embeddingModelPathArgument),
            EmbeddingDistanceThreshold = options.DiarizationEmbeddingDistanceThreshold,
            ExpectedSpeakerCount = options.ExpectedSpeakerCount,
            MinimumSpeakerCount = options.MinimumSpeakerCount,
            MaximumSpeakerCount = options.MaximumSpeakerCount,
        }, cancellationToken);
        if (!result.IsSuccessful || result.Output is null)
        {
            Console.Error.WriteLine(result.Message ?? "ONNX diarization failed.");
            return 1;
        }

        var diarization = new SpeakerDiarizationRecord
        {
            RunId = extraction.RunId,
            SourceId = extraction.Source.Id,
            Backend = "community1_onnx",
            Model = "speaker-diarization-community-1-onnx",
            InputAudioPath = extraction.Artifact.Path,
            OutputPath = Path.GetFullPath(diarizationOutputPath),
            Turns = result.Output,
            CompletedAt = DateTimeOffset.UtcNow,
        };
        var catalog = new SqliteSpeakerTurnCatalog(databasePath);
        await catalog.UpsertAsync(diarization, cancellationToken);

        var storedDiarization = await catalog.GetAsync(extraction.RunId, cancellationToken);
        var latestDiarization = await catalog.GetLatestBySourceAsync(extraction.Source.Id, cancellationToken);
        if (storedDiarization?.RunId != extraction.RunId ||
            latestDiarization?.RunId != extraction.RunId ||
            storedDiarization.Turns.Count != result.Output.Count ||
            !File.Exists(diarization.OutputPath))
        {
            Console.Error.WriteLine("ONNX diarization completed but its persisted result could not be verified.");
            return 1;
        }

        Console.WriteLine($"M4 ONNX diarization completed: {result.Output.Count} speaker turn(s)");
        Console.WriteLine($"Diarization result persisted: {diarization.OutputPath}");
        return 0;
    }

    static async Task<int> ExecuteOnnxSpeakerIdentificationSmokeAsync(
        string databasePath,
        string workspaceDirectory,
        string modelPathArgument,
        string? configurationPath,
        CancellationToken cancellationToken)
    {
        var fixturePath = Path.Combine(Path.GetFullPath(workspaceDirectory), "m5-fixture.wav");
        var extraction = await RunExtractionAsync(
            fixturePath,
            Path.Combine(workspaceDirectory, "audio"),
            databasePath,
            cancellationToken);
        if (extraction.Artifact is null)
        {
            Console.Error.WriteLine(extraction.Error ?? "Audio extraction failed.");
            return 1;
        }

        var turns = new[]
        {
            new SpeakerTurn
            {
                Id = "turn-0000",
                StartSeconds = 1,
                EndSeconds = 5,
                Speaker = "speaker-1",
            },
            new SpeakerTurn
            {
                Id = "turn-0001",
                StartSeconds = 7,
                EndSeconds = 11,
                Speaker = "speaker-1",
            },
        };
        var options = await VoiceFoundryHostOptions.LoadAsync(configurationPath, cancellationToken);
        return await ExecuteOnnxSpeakerIdentificationAsync(
            extraction,
            databasePath,
            Path.Combine(workspaceDirectory, "speaker-matches.json"),
            modelPathArgument,
            new[] { extraction.Artifact },
            turns,
            "speaker-1",
            options.SpeakerIdentificationThreshold,
            options.SpeakerIdentificationScoringMode,
            options.SpeakerIdentificationMinimumScoringDurationSeconds,
            configurationPath,
            cancellationToken);
    }

    static async Task<int> ExecuteOnnxSpeakerIdentificationAudioAsync(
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

        var extraction = await RunExtractionAsync(sourcePathArgument, outputDirectoryArgument, databasePath, cancellationToken);
        if (extraction.Artifact is null)
        {
            Console.Error.WriteLine(extraction.Error ?? "Audio extraction failed.");
            return 1;
        }

        var options = await VoiceFoundryHostOptions.LoadAsync(configurationPath, cancellationToken);

        return await ExecuteOnnxSpeakerIdentificationAsync(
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

    static async Task<int> ExecuteOnnxSpeakerIdentificationAsync(
        (SourceMedia Source, string RunId, AudioArtifact? Artifact, string? Error) extraction,
        string databasePath,
        string outputPath,
        string modelPathArgument,
        IReadOnlyList<AudioArtifact> enrollmentAudio,
        IReadOnlyList<SpeakerTurn> turns,
        string targetSpeaker,
        double threshold,
        string scoringMode,
        double minimumScoringDurationSeconds,
        string? configurationPath,
        CancellationToken cancellationToken)
    {
        if (extraction.Artifact is null)
            return 1;

        var result = await new EcapaOnnxSpeakerIdentificationWorker(
            new ConfiguredOnnxSessionFactory(LoadOnnxSessionPolicy(configurationPath))).RunAsync(new SpeakerIdentificationArguments
        {
            RunId = extraction.RunId,
            Source = extraction.Source,
            InputAudio = extraction.Artifact,
            SpeakerTurns = turns,
            EnrollmentAudio = enrollmentAudio,
            TargetSpeaker = targetSpeaker,
            OutputPath = outputPath,
            Backend = "speechbrain_onnx",
            Model = "spkrec-ecapa-voxceleb-onnx",
            ModelPath = Path.GetFullPath(modelPathArgument),
            Threshold = threshold,
            ScoringMode = scoringMode,
            MinimumScoringDurationSeconds = minimumScoringDurationSeconds,
        }, cancellationToken);
        if (!result.IsSuccessful || result.Output is null)
        {
            Console.Error.WriteLine(result.Message ?? "Speaker identification failed.");
            return 1;
        }

        var identification = new SpeakerIdentificationRecord
        {
            RunId = extraction.RunId,
            SourceId = extraction.Source.Id,
            Backend = "speechbrain_onnx",
            Model = "spkrec-ecapa-voxceleb-onnx",
            InputAudioPath = extraction.Artifact.Path,
            EnrollmentAudioPaths = enrollmentAudio.Select(audio => Path.GetFullPath(audio.Path)).ToArray(),
            TargetSpeaker = targetSpeaker,
            OutputPath = Path.GetFullPath(outputPath),
            Matches = result.Output,
            CompletedAt = DateTimeOffset.UtcNow,
        };
        var catalog = new SqliteSpeakerMatchCatalog(databasePath);
        await catalog.UpsertAsync(identification, cancellationToken);

        var storedIdentification = await catalog.GetAsync(extraction.RunId, cancellationToken);
        var latestIdentification = await catalog.GetLatestBySourceAsync(extraction.Source.Id, cancellationToken);
        if (storedIdentification?.RunId != extraction.RunId ||
            latestIdentification?.RunId != extraction.RunId ||
            storedIdentification.Matches.Count != result.Output.Count ||
            !File.Exists(identification.OutputPath))
        {
            Console.Error.WriteLine("Speaker identification completed but its persisted result could not be verified.");
            return 1;
        }

        var matched = result.Output.Count(match => match.IsMatch);
        Console.WriteLine($"M5 ECAPA ONNX identification completed: {matched}/{result.Output.Count} turn(s) matched at threshold {threshold:R} using {scoringMode}");
        Console.WriteLine($"Speaker-match result persisted: {identification.OutputPath}");
        return 0;
    }

    static async Task<int> ExecuteOnnxTranscriptionAsync(
        string sourcePathArgument,
        string outputDirectoryArgument,
        string databasePath,
        string modelDirectoryArgument,
        string outputPath,
        IReadOnlyList<SpeakerTurn> turns,
        string language,
        int maxTokens,
        string? configurationPath,
        CancellationToken cancellationToken)
    {
        var extraction = await RunExtractionAsync(sourcePathArgument, outputDirectoryArgument, databasePath, cancellationToken);
        if (extraction.Artifact is null)
        {
            Console.Error.WriteLine(extraction.Error ?? "Audio extraction failed.");
            return 1;
        }

        var sessionPolicy = OnnxSessionPolicy.CpuOnly;
        var batchSize = 4;
        if (!string.IsNullOrWhiteSpace(configurationPath))
        {
            var fullConfigurationPath = Path.GetFullPath(configurationPath);
            var configuration = new ConfigurationBuilder()
                .SetBasePath(Path.GetDirectoryName(fullConfigurationPath)!)
                .AddJsonFile(Path.GetFileName(fullConfigurationPath), optional: false)
                .Build();
            sessionPolicy = OnnxSessionPolicy.Parse(
                key => configuration[key],
                OnnxSessionProfiles.All);
            batchSize = ParseTranscriptionInteger(
                configuration["VoiceFoundry:Processing:Transcription:BatchSize"],
                4,
                1,
                16,
                "Transcription batch size");
            maxTokens = ParseTranscriptionInteger(
                configuration["VoiceFoundry:Processing:Transcription:MaxTokens"],
                maxTokens,
                1,
                int.MaxValue,
                "Transcription maximum tokens");
        }

        var result = await new WhisperOnnxTranscriptionWorker(new ConfiguredOnnxSessionFactory(sessionPolicy)).RunAsync(new TranscriptionArguments
        {
            RunId = extraction.RunId,
            Source = extraction.Source,
            InputAudio = extraction.Artifact,
            SpeakerTurns = turns,
            SpeakerMatches = Array.Empty<SpeakerMatch>(),
            OutputPath = outputPath,
            Backend = "whisper_onnx",
            Model = "whisper-large-v3-turbo",
            ModelPath = Path.GetFullPath(modelDirectoryArgument),
            Language = language,
            Device = sessionPolicy.Resolve(OnnxSessionProfiles.TranscriptionEncoder).ProviderName,
            ComputeType = "float32",
            AlignWords = false,
            BatchSize = batchSize,
            MaxTokens = maxTokens,
            CheckpointDirectory = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(outputPath))!, ".transcription-checkpoints"),
        }, cancellationToken);
        if (!result.IsSuccessful || result.Output is null)
        {
            Console.Error.WriteLine(result.Message ?? "Whisper ONNX transcription failed.");
            return 1;
        }

        var transcription = new TranscriptionRecord
        {
            RunId = extraction.RunId,
            SourceId = extraction.Source.Id,
            Backend = "whisper_onnx",
            Model = "whisper-large-v3-turbo",
            InputAudioPath = extraction.Artifact.Path,
            OutputPath = Path.GetFullPath(outputPath),
            Language = language,
            Segments = result.Output,
            CompletedAt = DateTimeOffset.UtcNow,
        };
        var catalog = new SqliteTranscriptCatalog(databasePath);
        await catalog.UpsertAsync(transcription, cancellationToken);
        var stored = await catalog.GetAsync(extraction.RunId, cancellationToken);
        var latest = await catalog.GetLatestBySourceAsync(extraction.Source.Id, cancellationToken);
        if (stored?.RunId != extraction.RunId || latest?.RunId != extraction.RunId ||
            stored.Segments.Count != result.Output.Count || !File.Exists(transcription.OutputPath))
        {
            Console.Error.WriteLine("Whisper ONNX transcription completed but its persisted result could not be verified.");
            return 1;
        }

        Console.WriteLine($"M6 Whisper ONNX transcription completed: {result.Output.Count} segment(s)");
        Console.WriteLine($"Transcription result persisted: {transcription.OutputPath}");
        return 0;
    }

    static int ParseTranscriptionInteger(string? value, int defaultValue, int minimum, int maximum, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
            return defaultValue;
        if (!int.TryParse(value, out var parsed) || parsed < minimum || parsed > maximum)
            throw new InvalidOperationException($"{name} must be between {minimum} and {maximum}.");
        return parsed;
    }

    static async Task<int> ExecuteWordAlignmentAsync(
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

    static async Task<int> ExecuteQualityRulesAsync(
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

    static async Task<int> ExecuteSeparationAsync(
        string sourcePathArgument,
        string outputDirectoryArgument,
        string databasePath,
        string modelPathArgument,
        bool requireOutput,
        string? configurationPath,
        CancellationToken cancellationToken)
    {
        var extraction = await RunExtractionAsync(sourcePathArgument, outputDirectoryArgument, databasePath, cancellationToken);
        if (extraction.Artifact is null)
        {
            Console.Error.WriteLine(extraction.Error ?? "Audio extraction failed.");
            return 1;
        }

        var options = await VoiceFoundryHostOptions.LoadAsync(configurationPath, cancellationToken);
        var modelPath = Path.GetFullPath(modelPathArgument);
        var separator = CreateSeparator(options, configurationPath);
        var result = await separator.RunAsync(new SeparateAudioArguments
        {
            RunId = extraction.RunId,
            Source = extraction.Source,
            InputAudio = extraction.Artifact,
            OutputDirectory = outputDirectoryArgument,
            Backend = options.SeparationBackend,
            Model = "htdemucs",
            ModelPath = options.SeparationBackend.Equals("python", StringComparison.OrdinalIgnoreCase)
                ? modelPathArgument
                : modelPath,
            Target = "vocals",
            Device = "cpu",
        }, cancellationToken);
        if (!result.IsSuccessful || result.Output is null)
        {
            Console.Error.WriteLine(result.Message ?? "Audio separation failed.");
            return 1;
        }

        var separation = new AudioSeparationRecord
        {
            RunId = extraction.RunId,
            SourceId = extraction.Source.Id,
            Backend = options.SeparationBackend,
            Model = "htdemucs",
            Target = "vocals",
            InputAudioPath = extraction.Artifact.Path,
            Output = result.Output,
            CompletedAt = DateTimeOffset.UtcNow,
        };
        var catalog = new SqliteAudioSeparationCatalog(databasePath);
        await catalog.UpsertAsync(separation, cancellationToken);

        var storedSeparation = await catalog.GetAsync(extraction.RunId, cancellationToken);
        var latestSeparation = await catalog.GetLatestBySourceAsync(extraction.Source.Id, separation.Target, cancellationToken);
        if (storedSeparation?.Output.Path != result.Output.Path ||
            latestSeparation?.RunId != extraction.RunId ||
            !File.Exists(result.Output.Path) ||
            (requireOutput && result.Output.Channels != 2))
        {
            Console.Error.WriteLine("Audio separation completed but its persisted result could not be verified.");
            return 1;
        }

        Console.WriteLine($"M2b separation passed: {result.Output.Path}");
        Console.WriteLine($"Separation result persisted: {extraction.RunId}");
        return 0;
    }

    static async Task<(SourceMedia Source, string RunId, AudioArtifact? Artifact, string? Error)> RunExtractionAsync(
        string sourcePathArgument,
        string outputDirectoryArgument,
        string databasePath,
        CancellationToken cancellationToken)
    {
        var sourcePath = Path.GetFullPath(sourcePathArgument);
        var source = new SourceMedia
        {
            Id = BuildStableSourceId(sourcePath),
            Path = sourcePath,
            FileName = Path.GetFileName(sourcePath),
        };
        var runId = Guid.NewGuid().ToString("N");
        var sourceCatalog = new SqliteSourceCatalog(databasePath);
        var extractionCatalog = new SqliteAudioExtractionCatalog(databasePath);
        await sourceCatalog.UpsertAsync(source, cancellationToken);

        var result = await new FFmpegAudioExtractor().RunAsync(new ExtractAudioArguments
        {
            RunId = runId,
            Source = source,
            OutputDirectory = outputDirectoryArgument,
        }, cancellationToken);

        if (!result.IsSuccessful || result.Output is null)
        {
            return (source, runId, null, result.Message ?? "Audio extraction failed.");
        }

        var extraction = new AudioExtractionRecord
        {
            RunId = runId,
            SourceId = source.Id,
            Artifact = result.Output,
            CompletedAt = DateTimeOffset.UtcNow,
        };
        await extractionCatalog.UpsertAsync(extraction, cancellationToken);

        var storedSource = await sourceCatalog.GetAsync(source.Id, cancellationToken);
        var storedExtraction = await extractionCatalog.GetAsync(runId, cancellationToken);
        var latestExtraction = await extractionCatalog.GetLatestBySourceAsync(source.Id, cancellationToken);
        if (storedSource?.Id != source.Id ||
            storedExtraction?.Artifact.Path != result.Output.Path ||
            latestExtraction?.RunId != runId)
        {
            return (source, runId, null, "Audio extraction completed but its catalog record could not be verified.");
        }

        return (source, runId, result.Output, null);
    }

    static IVocalSeparator CreateSeparator(
        VoiceFoundryHostOptions options,
        string? configurationPath)
    {
        if (string.Equals(options.SeparationBackend, "cyh_ort", StringComparison.OrdinalIgnoreCase))
            return new DemucsVocalSeparator();
        if (!string.Equals(options.SeparationBackend, "python", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException(
                $"Unsupported separation backend '{options.SeparationBackend}'. Expected 'cyh_ort' or 'python'.");

        var executablePath = ResolveConfiguredPath(options.DemucsPython.ExecutablePath, configurationPath, "Demucs.Python.exe");
        return new DemucsPythonVocalSeparator(
            executablePath,
            ResolveOptionalConfiguredPath(options.DemucsPython.WorkingDirectory, configurationPath),
            TimeSpan.FromSeconds(ValidateTimeout(options.DemucsPython.TimeoutSeconds, "Demucs Python")));
    }

    static IVadWorker CreateVadWorker(
        VoiceFoundryHostOptions options,
        string? configurationPath)
    {
        if (string.Equals(options.VadBackend, "energy", StringComparison.OrdinalIgnoreCase))
            return new EnergyVadWorker();
        if (!string.Equals(options.VadBackend, "silero_python", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException(
                $"Unsupported VAD backend '{options.VadBackend}'. Expected 'energy' or 'silero_python'.");

        var executablePath = ResolveConfiguredPath(options.SileroVadPython.ExecutablePath, configurationPath, "SileroVAD.Python.exe");
        return new SileroVadPythonWorker(
            executablePath,
            ResolveOptionalConfiguredPath(options.SileroVadPython.WorkingDirectory, configurationPath),
            TimeSpan.FromSeconds(ValidateTimeout(options.SileroVadPython.TimeoutSeconds, "Silero VAD Python")));
    }

    static OnnxSessionPolicy LoadOnnxSessionPolicy(string? configurationPath)
    {
        if (string.IsNullOrWhiteSpace(configurationPath))
            return OnnxSessionPolicy.CpuOnly;

        var fullConfigurationPath = Path.GetFullPath(configurationPath);
        var configuration = new ConfigurationBuilder()
            .SetBasePath(Path.GetDirectoryName(fullConfigurationPath)!)
            .AddJsonFile(Path.GetFileName(fullConfigurationPath), optional: false)
            .Build();
        return OnnxSessionPolicy.Parse(key => configuration[key], OnnxSessionProfiles.All);
    }

    static int ValidateTimeout(int seconds, string backendName)
    {
        if (seconds <= 0)
            throw new InvalidDataException($"{backendName} timeout must be positive.");
        return seconds;
    }

    static string ResolveConfiguredPath(string? configuredPath, string? configurationPath, string? fallback)
    {
        var value = string.IsNullOrWhiteSpace(configuredPath) ? fallback : configuredPath;
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidDataException("A packaged Python backend executable path is required in App configuration.");
        if (Path.IsPathRooted(value))
            return Path.GetFullPath(value);

        var baseDirectory = string.IsNullOrWhiteSpace(configurationPath)
            ? AppContext.BaseDirectory
            : Path.GetDirectoryName(Path.GetFullPath(configurationPath))!;
        return Path.GetFullPath(Path.Combine(baseDirectory, value));
    }

    static string? ResolveOptionalConfiguredPath(string? configuredPath, string? configurationPath)
    {
        if (string.IsNullOrWhiteSpace(configuredPath))
            return null;
        return ResolveConfiguredPath(configuredPath, configurationPath, fallback: null);
    }

    static string BuildStableSourceId(string sourcePath)
    {
        var normalizedPath = Path.GetFullPath(sourcePath).ToUpperInvariant();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalizedPath)));
        return $"source-{hash[..16].ToLowerInvariant()}";
    }

    static void WriteTestWave(string path, int durationSeconds = 1)
    {
        const int sampleRate = 44_100;
        const short channels = 1;
        const short bitsPerSample = 16;
        var sampleCount = checked(sampleRate * durationSeconds);
        const short blockAlign = channels * (bitsPerSample / 8);
        var dataSize = checked(sampleCount * blockAlign);

        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: false);
        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(36 + dataSize);
        writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
        writer.Write(16);
        writer.Write((short)1);
        writer.Write(channels);
        writer.Write(sampleRate);
        writer.Write(sampleRate * blockAlign);
        writer.Write(blockAlign);
        writer.Write(bitsPerSample);
        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write(dataSize);

        for (var sample = 0; sample < sampleCount; sample++)
        {
            var inTone = sample >= sampleCount / 4 && sample < sampleCount * 3 / 4;
            var amplitude = inTone
                ? Math.Sin(2 * Math.PI * 440 * sample / sampleRate) * short.MaxValue * 0.2
                : 0;
            writer.Write((short)amplitude);
        }
    }
}
