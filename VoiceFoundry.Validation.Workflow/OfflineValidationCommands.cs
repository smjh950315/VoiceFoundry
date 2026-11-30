using System.Text;
using VoiceFoundry.OrtAdapter;
using VoiceFoundry.OrtAdapter.Implementation.Cyh;
using CyhOrt;
using Microsoft.Extensions.DependencyInjection;
using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Hosting;
using VoiceFoundry.Hosting.Stages;
using VoiceFoundry.Application.Management;
using VoiceFoundry.Core.Models;
using VoiceFoundry.Data.Sqlite;
using VoiceFoundry.Validation.M7;

namespace VoiceFoundry.Validation.Workflow;

internal static class OfflineValidationCommands
{
    internal static async Task<int> RunAsync(string[] args)
    {
        using var shutdown = new CancellationTokenSource();
        void Cancel(object? sender, ConsoleCancelEventArgs eventArgs)
        {
            eventArgs.Cancel = true;
            shutdown.Cancel();
        }

        Console.CancelKeyPress += Cancel;
        try
        {
            var result = await TryRunAsync(args, shutdown.Token);
            if (result.HasValue)
                return result.Value;

            Console.WriteLine("VoiceFoundry offline validation commands:");
            Console.WriteLine("  [workspaceDirectory]  Run the M14 workflow regression suite.");
            Console.WriteLine("  --extract-smoke <databasePath> <workspaceDirectory>");
            Console.WriteLine("  --vad-smoke <databasePath> <workspaceDirectory> [configPath]");
            Console.WriteLine("  --separate-smoke <databasePath> <workspaceDirectory> <modelPath> [configPath]");
            Console.WriteLine("  --diarize-smoke <databasePath> <workspaceDirectory> [configPath]");
            Console.WriteLine("  --diarize-onnx-smoke <databasePath> <workspaceDirectory> <segmentationModelPath> <embeddingModelPath> [configPath]");
            Console.WriteLine("  --identify-onnx-smoke <databasePath> <workspaceDirectory> <modelPath> [configPath]");
            Console.WriteLine("  --transcribe-onnx-smoke <databasePath> <workspaceDirectory> <modelDirectory>");
            Console.WriteLine("  --inspect-onnx <modelPath> [cpu|openvino] [CPU|GPU]");
            Console.WriteLine("  --data-smoke <databasePath>");
            Console.WriteLine("  --m7-evaluate <manifestPath> [reportPath]");
            Console.WriteLine("  --export-smoke <databasePath> <workspaceDirectory>");
            if (args is ["--help"] or ["-h"])
                return 0;
            Console.Error.WriteLine("Unknown validation command or invalid arguments.");
            return 2;
        }
        catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
        {
            Console.Error.WriteLine("VoiceFoundry operation cancelled.");
            return 130;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception.Message);
            return 1;
        }
        finally
        {
            Console.CancelKeyPress -= Cancel;
        }
    }

    private static async Task<int?> TryRunAsync(string[] args, CancellationToken cancellationToken)
    {
        switch (args.Length)
        {
            case 3 when args[0].Equals("--extract-smoke", StringComparison.OrdinalIgnoreCase):
            {
                var workspaceDirectory = Path.GetFullPath(args[2]);
                var fixturePath = CreateSmokeWave(workspaceDirectory, "m1-fixture.wav");
                return await StageExecution.ExecuteExtractionAsync(fixturePath, Path.Combine(workspaceDirectory, "audio"), args[1], cancellationToken);
            }
            case 3 or 4 when args[0].Equals("--vad-smoke", StringComparison.OrdinalIgnoreCase):
            {
                var workspaceDirectory = Path.GetFullPath(args[2]);
                var fixturePath = CreateSmokeWave(workspaceDirectory, "m2-fixture.wav");
                return await StageExecution.ExecuteVadAsync(
                    fixturePath,
                    Path.Combine(workspaceDirectory, "audio"),
                    args[1],
                    Path.Combine(workspaceDirectory, "vad.json"),
                    requireSpeech: true,
                    args.Length == 4 ? args[3] : null,
                    cancellationToken);
            }
            case 4 or 5 when args[0].Equals("--separate-smoke", StringComparison.OrdinalIgnoreCase):
            {
                var workspaceDirectory = Path.GetFullPath(args[2]);
                var fixturePath = CreateSmokeWave(workspaceDirectory, "m2b-fixture.wav");
                return await StageExecution.ExecuteSeparationAsync(
                    fixturePath,
                    Path.Combine(workspaceDirectory, "audio"),
                    args[1],
                    args[3],
                    requireOutput: true,
                    args.Length == 5 ? args[4] : null,
                    cancellationToken);
            }
            case 3 or 4 when args[0].Equals("--diarize-smoke", StringComparison.OrdinalIgnoreCase):
            {
                var workspaceDirectory = Path.GetFullPath(args[2]);
                var fixturePath = CreateSmokeWave(workspaceDirectory, "m3-fixture.wav");
                return await StageExecution.ExecuteDiarizationAsync(
                    fixturePath,
                    Path.Combine(workspaceDirectory, "audio"),
                    args[1],
                    Path.Combine(workspaceDirectory, "diarization.json"),
                    args.Length == 4 ? args[3] : null,
                    cancellationToken);
            }
            case 5 or 6 when args[0].Equals("--diarize-onnx-smoke", StringComparison.OrdinalIgnoreCase):
            {
                var workspaceDirectory = Path.GetFullPath(args[2]);
                var fixturePath = CreateSmokeWave(workspaceDirectory, "m4-fixture.wav", durationSeconds: 12);
                return await StageExecution.ExecuteOnnxDiarizationAsync(
                    fixturePath,
                    Path.Combine(workspaceDirectory, "audio"),
                    args[1],
                    Path.Combine(workspaceDirectory, "diarization.json"),
                    args[3],
                    args[4],
                    args.Length == 6 ? args[5] : null,
                    cancellationToken);
            }
            case 4 or 5 when args[0].Equals("--identify-onnx-smoke", StringComparison.OrdinalIgnoreCase):
                return await ExecuteOnnxSpeakerIdentificationSmokeAsync(
                    args[1],
                    Path.GetFullPath(args[2]),
                    args[3],
                    args.Length == 5 ? args[4] : null,
                    cancellationToken);
            case >= 2 and <= 4 when args[0].Equals("--inspect-onnx", StringComparison.OrdinalIgnoreCase):
                return InspectOnnx(args);
            case 4 when args[0].Equals("--transcribe-onnx-smoke", StringComparison.OrdinalIgnoreCase):
            {
                var workspaceDirectory = Path.GetFullPath(args[2]);
                var fixturePath = CreateSmokeWave(workspaceDirectory, "m6-fixture.wav", durationSeconds: 12);
                return await StageExecution.ExecuteOnnxTranscriptionAsync(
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
            case 2 when args[0].Equals("--data-smoke", StringComparison.OrdinalIgnoreCase):
                return await ExecuteDataSmokeAsync(args[1], cancellationToken);
            case 2 or 3 when args[0].Equals("--m7-evaluate", StringComparison.OrdinalIgnoreCase):
                return await ExecuteM7EvaluationAsync(args[1], args.Length == 3 ? args[2] : null, cancellationToken);
            case 3 when args[0].Equals("--export-smoke", StringComparison.OrdinalIgnoreCase):
                return await ExecuteDatasetExportSmokeAsync(args[1], args[2], cancellationToken);
            default:
                return null;
        }
    }

    private static int InspectOnnx(string[] args)
    {
        var executionProvider = args.Length == 2
            ? OnnxExecutionProviderOptions.Cpu
            : OnnxExecutionProviderOptions.Parse(
                args[2],
                args.Length == 4 ? args[3] : null,
                "--inspect-onnx");
        var (inputs, outputs) = new CyhOrtSessionFactory(executionProvider.Device).Inspect(args[1]);
        if (inputs.Count == 0 || outputs.Count == 0)
            throw new InvalidDataException("The ONNX model has no tensor inputs or outputs.");
        Console.WriteLine($"Model: {Path.GetFullPath(args[1])}");
        Console.WriteLine($"Execution provider: {executionProvider.ProviderName}" +
            (executionProvider.Device is null ? string.Empty : $"/{executionProvider.Device}"));
        WriteModelValues("Inputs:", inputs);
        WriteModelValues("Outputs:", outputs);
        return 0;
    }

    private static void WriteModelValues(string heading, IReadOnlyList<CyhOrtValueInfo> values)
    {
        Console.WriteLine(heading);
        foreach (var value in values)
        {
            var elementType = value.ElementType switch
            {
                CyhOrtTensorElementType.Float => "Float32",
                CyhOrtTensorElementType.Int64 => "Int64",
                CyhOrtTensorElementType.Bool => "Bool",
                _ => "Undefined",
            };
            var shape = value.Shape.Select(d => !d.IsSymbolic && d.Length > 0 ? d.Length : -1);
            Console.WriteLine($"  {value.Name}: {elementType} [{string.Join(',', shape)}] {value.TypeName}");
        }
    }

    private static async Task<int> ExecuteDataSmokeAsync(string databasePath, CancellationToken cancellationToken)
    {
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

    private static string CreateSmokeWave(string workspaceDirectory, string fileName, int durationSeconds = 1)
    {
        Directory.CreateDirectory(workspaceDirectory);
        var path = Path.Combine(workspaceDirectory, fileName);
        WriteTestWave(path, durationSeconds);
        return path;
    }

    private static async Task<int> ExecuteM7EvaluationAsync(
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

    private static async Task<int> ExecuteOnnxSpeakerIdentificationSmokeAsync(
        string databasePath,
        string workspaceDirectory,
        string modelPathArgument,
        string? configurationPath,
        CancellationToken cancellationToken)
    {
        var fixturePath = CreateSmokeWave(workspaceDirectory, "m5-fixture.wav", durationSeconds: 12);
        var extraction = await StageExecution.RunExtractionAsync(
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
        return await StageExecution.ExecuteOnnxSpeakerIdentificationAsync(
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

    private static async Task<int> ExecuteDatasetExportSmokeAsync(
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
        await using var providers = new ServiceCollection()
            .AddVoiceFoundryPipelineProviders(new VoiceFoundryPipelineOptions(workspace))
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await using var scope = providers.CreateAsyncScope();
        var worker = scope.ServiceProvider.GetRequiredService<IExportWorker>();
        var service = new DatasetExportService(segmentCatalog, sourceCatalog, datasetCatalog, worker);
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

    private static void WriteTestWave(string path, int durationSeconds = 1)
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
