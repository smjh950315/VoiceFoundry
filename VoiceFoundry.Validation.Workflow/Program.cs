using System.Text;
using System.Text.Json;
using VoiceFoundry.OrtAdapter;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Data.Sqlite;
using VoiceFoundry.Application.Management;
using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;
using VoiceFoundry.Data.Sqlite;
using VoiceFoundry.Hosting;
using VoiceFoundry.Hosting.Configuration;
using VoiceFoundry.Hosting.Pipeline;
using VoiceFoundry.Hosting.Stages;

namespace VoiceFoundry.Validation.Workflow;

internal static partial class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args.Length == 0 || (args.Length == 1 && !args[0].StartsWith("-", StringComparison.Ordinal)))
            return await RunWorkflowAsync(args.FirstOrDefault());

        await using var services = new ServiceCollection()
            .AddVoiceFoundryStandaloneStages()
            .AddScoped<OfflineValidationCommands>()
            .BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<OfflineValidationCommands>().RunAsync(args);
    }

    private static async Task<int> RunWorkflowAsync(string? workspace)
    {
        try
        {
            VerifyOnnxSessionPolicy();
            VerifyPipelineProviderRegistration();
            VerifySharedAudioResampling();
            VerifyBandlimitedAudioResampling();
            VerifyKaldiFilterBankParity();
            VerifyMaskedEmbeddingFeatures();
            VerifySpeakerCountAdvisory();
            var root = Path.Combine(Path.GetFullPath(workspace ?? Path.Combine(".dotnet", "m14-workflow")), $"run-{Guid.NewGuid():N}");
            Directory.CreateDirectory(root);
            await VerifyDatabaseSchemaVersionAsync(root);
            await VerifySourceRemovalAsync(root);
            var assets = CreateAssets(root);
            await VerifyStandaloneBackendOverridesAsync(root, assets);
            await VerifyReadinessProbeGatingAsync(root, assets);
            await VerifyDiarizationProfileQueueGatingAsync(root, assets);
            await VerifySuccessfulPipelineAndRerunsAsync(root, assets);
            await VerifyShortSegmentFilteringAsync(root, assets);
            await VerifyFailureAsync(root, assets);
            await VerifyCancellationAsync(root, assets);
            await VerifyJobStartupCancellationAsync(root, assets, cancellationWins: true);
            await VerifyJobStartupCancellationAsync(root, assets, cancellationWins: false);
            await VerifyInterruptedJobRecoveryAsync(root, assets);
            Console.WriteLine($"M14 workflow validation passed: {root}");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"M14 workflow validation failed: {exception}");
            return 1;
        }
    }

    private static void VerifyOnnxSessionPolicy()
    {
        var cpuPolicy = OnnxSessionPolicy.Parse(_ => null, OnnxSessionProfiles.All);
        Assert(
            cpuPolicy.Resolve(OnnxSessionProfiles.Separation).Provider == OnnxExecutionProviderKind.Cpu,
            "The default ONNX execution provider is not CPU.");

        var settings = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["VoiceFoundry:Onnx:Default:Provider"] = "openvino",
            ["VoiceFoundry:Onnx:Default:Device"] = "gpu",
            ["VoiceFoundry:Onnx:Profiles:SpeakerIdentification:Provider"] = "cpu",
            ["VoiceFoundry:Processing:Diarization:ExecutionProfile"] = "mixed-gpu",
            ["VoiceFoundry:Processing:Diarization:ExecutionProfiles:mixed-gpu:DisplayName"] = "Mixed GPU",
            ["VoiceFoundry:Processing:Diarization:ExecutionProfiles:mixed-gpu:Provider"] = "openvino",
            ["VoiceFoundry:Processing:Diarization:ExecutionProfiles:mixed-gpu:Device"] = "gpu",
            ["VoiceFoundry:Processing:Diarization:ExecutionProfiles:mixed-gpu:Embedding:Provider"] = "cpu",
        };
        var mixedPolicy = OnnxSessionPolicy.Parse(
            key => settings.GetValueOrDefault(key),
            OnnxSessionProfiles.All);
        var separation = mixedPolicy.Resolve(OnnxSessionProfiles.Separation);
        var speakerIdentification = mixedPolicy.Resolve(OnnxSessionProfiles.SpeakerIdentification);
        Assert(
            separation.Provider == OnnxExecutionProviderKind.OpenVino && separation.Device == "GPU",
            "The default OpenVINO GPU profile was not normalized or inherited.");
        Assert(
            speakerIdentification.Provider == OnnxExecutionProviderKind.Cpu && speakerIdentification.Device is null,
            "The per-role CPU override was not resolved.");

        var profile = new VoiceFoundryPipelineOptions(Path.GetFullPath(Path.Combine(".dotnet", "m14-profile")))
        {
            DiarizationBackend = "community1_onnx",
            DiarizationSegmentationModelPath = Path.GetFullPath("segmentation.onnx"),
            DiarizationEmbeddingModelPath = Path.GetFullPath("embedding.onnx"),
            OnnxSessionPolicy = mixedPolicy,
        };
        var executionProfiles = DiarizationExecutionProfileCatalog.Create(
            new ConfigurationBuilder().AddInMemoryCollection(settings).Build(),
            mixedPolicy);
        var snapshotFactory = new PipelineJobDiarizationConfigurationFactory(profile, executionProfiles);
        var snapshot = snapshotFactory.Create(new PipelineJobDiarizationOptions
        {
            EmbeddingDistanceThreshold = 0.5,
            ExpectedSpeakerCount = 11,
            MinimumSpeakerCount = 1,
            MaximumSpeakerCount = 20,
        });
        Assert(
            snapshot.ConfigurationHash.Length == 64 &&
            snapshot.ExecutionProfileId == "mixed-gpu" &&
            snapshot.ExecutionProviders is
            [
                { Role: OnnxSessionProfiles.DiarizationSegmentation, Provider: "openvino", Device: "GPU" },
                { Role: OnnxSessionProfiles.DiarizationEmbedding, Provider: "cpu", Device: null },
            ],
            "The M4 job snapshot did not capture the resolved execution-provider roles.");
        var deploymentSnapshot = snapshotFactory.Create(new PipelineJobDiarizationOptions
        {
            ExecutionProfileId = DiarizationExecutionProfileCatalog.DeploymentProfileId,
            EmbeddingDistanceThreshold = 0.5,
            ExpectedSpeakerCount = 11,
            MinimumSpeakerCount = 1,
            MaximumSpeakerCount = 20,
        });
        Assert(
            deploymentSnapshot.ExecutionProviders.All(provider => provider is { Provider: "openvino", Device: "GPU" }) &&
            deploymentSnapshot.ConfigurationHash != snapshot.ConfigurationHash,
            "Selecting another named M4 execution profile did not change the immutable snapshot.");

        var structuredSettings = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["VoiceFoundry:Storage:DatabasePath"] = Path.GetFullPath(Path.Combine(".dotnet", "structured-config", "voicefoundry.db")),
            ["VoiceFoundry:Storage:UploadPath"] = Path.GetFullPath(Path.Combine(".dotnet", "structured-config", "uploads")),
            ["VoiceFoundry:Storage:PipelineOutputPath"] = Path.GetFullPath(Path.Combine(".dotnet", "structured-config", "pipeline")),
            ["VoiceFoundry:Storage:DatasetOutputPath"] = Path.GetFullPath(Path.Combine(".dotnet", "structured-config", "datasets")),
            ["VoiceFoundry:Execution:DefaultPreset"] = "cpu",
            ["VoiceFoundry:Execution:Presets:cpu:Provider"] = "cpu",
            ["VoiceFoundry:Execution:Presets:gpu:Provider"] = "openvino",
            ["VoiceFoundry:Execution:Presets:gpu:Device"] = "gpu",
            ["VoiceFoundry:Execution:Roles:TranscriptionEncoder"] = "gpu",
            ["VoiceFoundry:Pipeline:Stages:Diarization:DefaultExecutionProfile"] = "mixed",
            ["VoiceFoundry:Pipeline:Stages:Diarization:ExecutionProfiles:mixed:DisplayName"] = "Mixed",
            ["VoiceFoundry:Pipeline:Stages:Diarization:ExecutionProfiles:mixed:Roles:Segmentation"] = "gpu",
            ["VoiceFoundry:Pipeline:Stages:Diarization:ExecutionProfiles:mixed:Roles:Embedding"] = "cpu",
        };
        var resolved = ResolvedVoiceFoundryConfiguration.Resolve(
            new ConfigurationBuilder().AddInMemoryCollection(structuredSettings).Build());
        Assert(
            resolved.OnnxSessionPolicy.Resolve(OnnxSessionProfiles.TranscriptionEncoder) is
                { Provider: OnnxExecutionProviderKind.OpenVino, Device: "GPU" } &&
            resolved.OnnxSessionPolicy.Resolve(OnnxSessionProfiles.TranscriptionDecoder).Provider == OnnxExecutionProviderKind.Cpu &&
            resolved.DiarizationProfiles.DefaultProfile.ExecutionProviders is
            [
                { Role: OnnxSessionProfiles.DiarizationSegmentation, Provider: "openvino", Device: "GPU" },
                { Role: OnnxSessionProfiles.DiarizationEmbedding, Provider: "cpu", Device: null },
            ],
            "The structured execution presets were not shared by role policy and M4 profiles.");

        structuredSettings["VoiceFoundry:Pipeline:Stages:Separation:Enabled"] = "true";
        structuredSettings["VoiceFoundry:Processing:EnableSeparation"] = "false";
        structuredSettings["VoiceFoundry:Onnx:Default:Provider"] = "cpu";
        var legacyOverlay = ResolvedVoiceFoundryConfiguration.Resolve(
            new ConfigurationBuilder().AddInMemoryCollection(structuredSettings).Build());
        Assert(
            !legacyOverlay.Pipeline.EnableSeparation &&
            legacyOverlay.OnnxSessionPolicy.Resolve(OnnxSessionProfiles.TranscriptionEncoder).Provider == OnnxExecutionProviderKind.Cpu,
            "Legacy overlay keys did not override the structured portable baseline during migration.");
        try
        {
            _ = snapshotFactory.Create(new PipelineJobDiarizationOptions
            {
                ExecutionProfileId = "not-allowlisted",
                EmbeddingDistanceThreshold = 0.5,
            });
            throw new InvalidOperationException("An M4 execution profile outside the configured allowlist was accepted.");
        }
        catch (ArgumentException)
        {
        }

        try
        {
            _ = OnnxExecutionProviderOptions.Parse("cpu", "GPU", "invalid-test");
        }
        catch (InvalidOperationException)
        {
            return;
        }

        throw new InvalidOperationException("An invalid CPU device setting was accepted.");
    }

    private static void VerifySharedAudioResampling()
    {
        const int sourceRate = 44_100;
        const int targetRate = 16_000;
        const int seconds = 10;
        var source = new float[sourceRate * seconds];
        for (var index = 0; index < source.Length; index++)
            source[index] = index / (float)source.Length;

        var resampled = ProviderDiagnostics.ResampleLinear(source, sourceRate, targetRate);
        Assert(resampled.Length == targetRate * seconds, "Long-audio resampling produced an incorrect sample count.");
        Assert(Math.Abs(resampled[^1] - source[^1]) < 0.001, "Long-audio resampling did not preserve the end of the waveform.");
    }

    private static void VerifyKaldiFilterBankParity()
    {
        var samples = new float[160_000];
        for (var index = 0; index < samples.Length; index++)
        {
            samples[index] = (float)(
                0.2 * Math.Sin(2 * Math.PI * 440 * index / 16_000.0) +
                0.05 * Math.Cos(2 * Math.PI * 997 * index / 16_000.0) +
                0.00001 * (index % 101));
        }

        var features = ProviderDiagnostics.ComputeKaldiFilterBank(samples, 998);
        var probes = new (int Frame, int Mel, double Expected)[]
        {
            (0, 0, -2.893674850463867),
            (0, 10, -2.9457597732543945),
            (1, 79, -0.2016582489013672),
            (123, 45, -1.3505420684814453),
            (439, 9, -2.2222771644592285),
            (700, 20, 0.3560018539428711),
            (997, 0, 0.6567831039428711),
            (997, 79, -0.7543306350708008),
        };
        foreach (var probe in probes)
        {
            var actual = features[probe.Frame * 80 + probe.Mel];
            Assert(
                Math.Abs(actual - probe.Expected) <= 0.0003,
                $"Kaldi fbank parity failed at frame {probe.Frame}, mel {probe.Mel}: expected {probe.Expected:R}, got {actual:R}.");
        }

        var sumOfSquares = features.Sum(value => (double)value * value);
        Assert(
            Math.Abs(sumOfSquares - 45_875.95447070862) <= 0.1,
            $"Kaldi fbank parity energy drifted: {sumOfSquares:R}.");
    }

    private static void VerifyBandlimitedAudioResampling()
    {
        var samples = new float[44_100];
        for (var index = 0; index < samples.Length; index++)
        {
            samples[index] = (float)(
                0.2 * Math.Sin(2 * Math.PI * 440 * index / 44_100.0) +
                0.05 * Math.Cos(2 * Math.PI * 997 * index / 44_100.0) +
                0.00001 * (index % 101));
        }

        var resampled = ProviderDiagnostics.ResampleSincHann(samples, 44_100, 16_000);
        Assert(resampled.Length == 16_000, "Bandlimited resampling returned the wrong sample count.");
        var probes = new (int Index, double Expected)[]
        {
            (0, 0.03722172975540161),
            (1, 0.08390869945287704),
            (2, 0.10182380676269531),
            (10, 0.16210217773914337),
            (123, 0.10939890146255493),
            (7_999, -0.0802999883890152),
            (15_998, -0.0335371233522892),
            (15_999, 0.01648538187146187),
        };
        foreach (var probe in probes)
        {
            Assert(
                Math.Abs(resampled[probe.Index] - probe.Expected) <= 2e-6,
                $"Bandlimited resampling parity failed at sample {probe.Index}: expected {probe.Expected:R}, got {resampled[probe.Index]:R}.");
        }

        var sumOfSquares = resampled.Sum(value => (double)value * value);
        Assert(
            Math.Abs(sumOfSquares - 340.0929751540689) <= 0.002,
            $"Bandlimited resampling energy drifted: {sumOfSquares:R}.");
    }

    private static void VerifySpeakerCountAdvisory()
    {
        var turns = new[]
        {
            new SpeakerTurn { Id = "turn-1", StartSeconds = 0, EndSeconds = 1, Speaker = "speaker-1" },
            new SpeakerTurn { Id = "turn-2", StartSeconds = 1, EndSeconds = 2, Speaker = "speaker-2" },
        };
        var arguments = new DiarizationArguments
        {
            RunId = "speaker-count-advisory",
            Source = new SourceMedia { Id = "source", Path = "source.wav" },
            InputAudio = new AudioArtifact { Path = "input.wav" },
            SpeechIntervals = Array.Empty<SpeechInterval>(),
            OutputPath = "diarization.json",
            ExpectedSpeakerCount = 1,
            MinimumSpeakerCount = 1,
            MaximumSpeakerCount = 1,
        };

        var diagnostics = ProviderDiagnostics.AssessSpeakerCount(turns, arguments);
        Assert(
            diagnostics is [{ Code: "speaker_count_outside_expectation", IsError: false }] &&
            diagnostics[0].Message.Contains("Processing continued", StringComparison.Ordinal),
            "A speaker-count mismatch was not reported as a non-fatal advisory.");

        var matchingDiagnostics = ProviderDiagnostics.AssessSpeakerCount(
            turns,
            arguments with { ExpectedSpeakerCount = 2, MaximumSpeakerCount = 2 });
        Assert(matchingDiagnostics.Count == 0, "A matching speaker count produced an advisory.");
    }

    private static void VerifyMaskedEmbeddingFeatures()
    {
        var features = new float[4 * 80];
        for (var frame = 0; frame < 4; frame++)
        {
            for (var mel = 0; mel < 80; mel++)
                features[frame * 80 + mel] = frame;
        }

        var selected = ProviderDiagnostics.SelectMaskedFeatureFrames(
            features,
            featureFrameCount: 4,
            activity: new[] { true, false });

        Assert(selected.Length == 2 * 80, "Masked embedding feature selection returned the wrong frame count.");
        Assert(
            selected.Take(80).All(value => value == 0f) && selected.Skip(80).All(value => value == 1f),
            "Masked embedding feature selection did not use nearest-neighbor activity expansion.");
    }

    private static async Task VerifyDatabaseSchemaVersionAsync(string root)
    {
        var currentPath = Path.Combine(root, "schema-current.sqlite");
        var currentCatalog = new SqliteSourceCatalog(currentPath);
        await currentCatalog.UpsertAsync(new SourceMedia
        {
            Id = "schema-source",
            Path = Path.Combine(root, "schema-source.wav"),
            FileName = "schema-source.wav",
        });
        await using (var connection = new SqliteConnection($"Data Source={currentPath}"))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA user_version;";
            Assert(Convert.ToInt32(await command.ExecuteScalarAsync()) == 3, "A newly initialized catalog did not persist schema version 3.");
        }

        var legacyPath = Path.Combine(root, "schema-legacy.sqlite");
        await using (var connection = new SqliteConnection($"Data Source={legacyPath}"))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE segments (
                    source_id TEXT NOT NULL,
                    segment_id TEXT NOT NULL,
                    payload_json TEXT NOT NULL,
                    PRIMARY KEY (source_id, segment_id)
                );
                CREATE TABLE quality_runs (
                    run_id TEXT NOT NULL PRIMARY KEY,
                    source_id TEXT NOT NULL,
                    input_run_id TEXT NOT NULL,
                    completed_at TEXT NOT NULL,
                    payload_json TEXT NOT NULL
                );
                INSERT INTO segments(source_id, segment_id, payload_json)
                VALUES ('legacy-source', 'legacy-segment', '{"id":"legacy-segment","sourceId":"legacy-source","startSeconds":0.0,"endSeconds":1.0}');
                INSERT INTO quality_runs(run_id, source_id, input_run_id, completed_at, payload_json)
                VALUES ('legacy-job', 'legacy-source', 'legacy-input', '2026-09-17T00:00:00.0000000Z', '{"segments":[{"id":"legacy-segment"}]}');
                PRAGMA user_version = 1;
                """;
            await command.ExecuteNonQueryAsync();
        }
        var migratedSegments = await new SqliteSegmentCatalog(legacyPath).QueryAsync(new SegmentQuery
        {
            JobId = "LEGACY-JOB",
            Limit = 50,
        });
        Assert(
            migratedSegments.TotalCount == 1 && migratedSegments.Items.Single().PipelineRunId == "legacy-job",
            "Schema version 2 did not backfill existing segment job provenance from Quality records.");

        var futurePath = Path.Combine(root, "schema-future.sqlite");
        await using (var connection = new SqliteConnection($"Data Source={futurePath}"))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA user_version = 4;";
            await command.ExecuteNonQueryAsync();
        }

        var futureCatalog = new SqliteSourceCatalog(futurePath);
        await ExpectAsync<InvalidDataException>(
            () => futureCatalog.UpsertAsync(new SourceMedia
            {
                Id = "future-source",
                Path = Path.Combine(root, "future-source.wav"),
                FileName = "future-source.wav",
            }),
            "A database from a newer schema version was not rejected.");
    }

    private static async Task VerifySourceRemovalAsync(string root)
    {
        var databasePath = Path.Combine(root, "source-removal.sqlite");
        const string sourceId = "source-removal";
        var source = new SourceMedia
        {
            Id = sourceId,
            Path = Path.Combine(root, "source-removal.wav"),
            FileName = "source-removal.wav",
        };
        var sourceCatalog = new SqliteSourceCatalog(databasePath);
        var segmentCatalog = new SqliteSegmentCatalog(databasePath);
        await sourceCatalog.UpsertAsync(source);
        await segmentCatalog.UpsertAsync(new VoiceSegment
        {
            Id = "source-removal-segment",
            SourceId = sourceId,
            PipelineRunId = "source-removal-job",
            StartSeconds = 0,
            EndSeconds = 1,
        });

        await using (var connection = new SqliteConnection($"Data Source={databasePath}"))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO audio_extractions(run_id, source_id, completed_at, payload_json)
                VALUES ('source-removal-extract', $source_id, $completed_at, '{}');
                INSERT INTO vad_runs(run_id, source_id, completed_at, payload_json)
                VALUES ('source-removal-vad', $source_id, $completed_at, '{}');
                INSERT INTO audio_separations(run_id, source_id, target, completed_at, payload_json)
                VALUES ('source-removal-separate', $source_id, 'vocals', $completed_at, '{}');
                INSERT INTO diarization_runs(run_id, source_id, completed_at, payload_json)
                VALUES ('source-removal-diarize', $source_id, $completed_at, '{}');
                INSERT INTO speaker_identification_runs(run_id, source_id, completed_at, payload_json)
                VALUES ('source-removal-identify', $source_id, $completed_at, '{}');
                INSERT INTO transcription_runs(run_id, source_id, completed_at, payload_json)
                VALUES ('source-removal-transcribe', $source_id, $completed_at, '{}');
                INSERT INTO alignment_runs(run_id, source_id, input_run_id, completed_at, payload_json)
                VALUES ('source-removal-align', $source_id, 'source-removal-transcribe', $completed_at, '{}');
                INSERT INTO quality_runs(run_id, source_id, input_run_id, completed_at, payload_json)
                VALUES ('source-removal-quality', $source_id, 'source-removal-align', $completed_at, '{}');
                INSERT INTO pipeline_jobs(job_id, source_id, status, queued_at, updated_at, payload_json)
                VALUES ('source-removal-job', $source_id, 'Completed', $completed_at, $completed_at, '{}');
                """;
            command.Parameters.AddWithValue("$source_id", sourceId);
            command.Parameters.AddWithValue("$completed_at", DateTimeOffset.UtcNow.UtcDateTime.ToString("O"));
            await command.ExecuteNonQueryAsync();
        }

        var sourceOnlyResult = await sourceCatalog.DeleteAsync(sourceId, removeRelatedData: false);
        Assert(
            sourceOnlyResult is { SourceRemoved: true, RemovedSegmentCount: 0, RemovedMetadataCount: 0 } &&
            await segmentCatalog.GetAsync(sourceId, "source-removal-segment") is not null &&
            await CountRelatedSourceRowsAsync(databasePath, sourceId) == 10,
            "Source-only removal did not retain related segments and processing metadata.");

        await sourceCatalog.UpsertAsync(source);
        await SetJobStatusAsync(databasePath, "source-removal-job", PipelineJobStatus.Queued);
        await ExpectAsync<InvalidOperationException>(
            () => sourceCatalog.DeleteAsync(sourceId, removeRelatedData: true),
            "Source removal was not blocked while a related job was active.");
        Assert(await sourceCatalog.GetAsync(sourceId) is not null, "Blocked source removal changed the source catalog.");

        await SetJobStatusAsync(databasePath, "source-removal-job", PipelineJobStatus.Completed);
        var cascadingResult = await sourceCatalog.DeleteAsync(sourceId, removeRelatedData: true);
        Assert(
            cascadingResult is { SourceRemoved: true, RemovedSegmentCount: 1, RemovedMetadataCount: 9 } &&
            await CountRelatedSourceRowsAsync(databasePath, sourceId) == 0,
            "Cascading source removal did not remove all related segments and processing metadata.");
    }

    private static async Task<int> CountRelatedSourceRowsAsync(string databasePath, string sourceId)
    {
        await using var connection = new SqliteConnection($"Data Source={databasePath}");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT
                (SELECT COUNT(*) FROM segments WHERE source_id = $source_id) +
                (SELECT COUNT(*) FROM audio_extractions WHERE source_id = $source_id) +
                (SELECT COUNT(*) FROM vad_runs WHERE source_id = $source_id) +
                (SELECT COUNT(*) FROM audio_separations WHERE source_id = $source_id) +
                (SELECT COUNT(*) FROM diarization_runs WHERE source_id = $source_id) +
                (SELECT COUNT(*) FROM speaker_identification_runs WHERE source_id = $source_id) +
                (SELECT COUNT(*) FROM transcription_runs WHERE source_id = $source_id) +
                (SELECT COUNT(*) FROM alignment_runs WHERE source_id = $source_id) +
                (SELECT COUNT(*) FROM quality_runs WHERE source_id = $source_id) +
                (SELECT COUNT(*) FROM pipeline_jobs WHERE source_id = $source_id);
            """;
        command.Parameters.AddWithValue("$source_id", sourceId);
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }

    private static async Task SetJobStatusAsync(
        string databasePath,
        string jobId,
        PipelineJobStatus status)
    {
        await using var connection = new SqliteConnection($"Data Source={databasePath}");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE pipeline_jobs SET status = $status WHERE job_id = $job_id;";
        command.Parameters.AddWithValue("$status", status.ToString());
        command.Parameters.AddWithValue("$job_id", jobId);
        Assert(await command.ExecuteNonQueryAsync() == 1, "Source-removal validation job status was not updated.");
    }

    private static async Task VerifySuccessfulPipelineAndRerunsAsync(string root, FixtureAssets assets)
    {
        await using var services = BuildServices(Path.Combine(root, "success.sqlite"), Path.Combine(root, "success-output"), assets);
        var source = new SourceMedia { Id = "source-success", Path = assets.AudioPath, FileName = "fixture.wav" };
        await services.GetRequiredService<ISourceCatalog>().UpsertAsync(source);
        var jobService = services.GetRequiredService<IPipelineJobService>();
        var queued = await jobService.QueueAsync(source.Id, new PipelineJobDiarizationOptions
        {
            EmbeddingDistanceThreshold = 0.55,
            ExpectedSpeakerCount = null,
            MinimumSpeakerCount = 1,
            MaximumSpeakerCount = 12,
        });
        var persistedJob = await services.GetRequiredService<IPipelineJobCatalog>().GetAsync(queued.JobId);
        Assert(
            persistedJob?.DiarizationConfiguration is { EmbeddingDistanceThreshold: 0.55, MinimumSpeakerCount: 1, MaximumSpeakerCount: 12 } persistedConfiguration &&
            persistedConfiguration.ConfigurationHash.Length == 64,
            "The queued job did not persist its immutable M4 configuration snapshot.");
        await jobService.CancelAsync(queued.JobId);
        var executor = services.GetRequiredService<AvailablePipelineExecutor>();
        var result = await executor.ExecuteAsync(source, "full-run", _ => Task.CompletedTask, CancellationToken.None);
        Assert(result.Status == WorkerStatus.Completed, "Full pipeline did not complete.");
        foreach (var stage in new[] { PipelineStage.Extract, PipelineStage.Vad, PipelineStage.Diarize, PipelineStage.SpeakerIdentification, PipelineStage.Transcribe, PipelineStage.Align, PipelineStage.Quality })
            Assert(result.Stages.Single(item => item.Stage == stage).Status == WorkerStatus.Completed, $"{stage} did not complete.");
        Assert(result.Segments.Count == 1 && result.Segments[0].Quality?.Accepted == true, "Quality output was not materialized.");

        var defaultDiarization = await services.GetRequiredService<ISpeakerTurnCatalog>().GetAsync("full-run");
        var overrideSource = source with { Id = "source-override" };
        await services.GetRequiredService<ISourceCatalog>().UpsertAsync(overrideSource);
        var diarizationConfiguration = services.GetRequiredService<PipelineJobDiarizationConfigurationFactory>().Create(
            new PipelineJobDiarizationOptions
            {
                EmbeddingDistanceThreshold = 0.5,
                ExpectedSpeakerCount = null,
                MinimumSpeakerCount = 1,
                MaximumSpeakerCount = 12,
            });
        var overrideResult = await executor.ExecuteAsync(
            overrideSource,
            "override-run",
            _ => Task.CompletedTask,
            diarizationConfiguration,
            CancellationToken.None);
        Assert(overrideResult.Status == WorkerStatus.Completed, "The job-level M4 configuration did not complete.");
        var overrideDiarization = await services.GetRequiredService<ISpeakerTurnCatalog>().GetAsync("override-run");
        Assert(
            overrideDiarization?.Provenance is { } overrideProvenance &&
            defaultDiarization?.Provenance is { } defaultProvenance &&
            overrideProvenance.ConfigurationHash != defaultProvenance.ConfigurationHash,
            "The job-level M4 override did not change persisted diarization provenance.");

        var advisorySource = source with { Id = "source-advisory" };
        await services.GetRequiredService<ISourceCatalog>().UpsertAsync(advisorySource);
        var advisoryConfiguration = services.GetRequiredService<PipelineJobDiarizationConfigurationFactory>().Create(
            new PipelineJobDiarizationOptions
            {
                EmbeddingDistanceThreshold = 0.42,
                ExpectedSpeakerCount = 2,
                MinimumSpeakerCount = 1,
                MaximumSpeakerCount = 3,
            });
        var advisoryResult = await executor.ExecuteAsync(
            advisorySource,
            "speaker-count-advisory-run",
            _ => Task.CompletedTask,
            advisoryConfiguration,
            CancellationToken.None);
        var advisoryStage = advisoryResult.Stages.Single(stage => stage.Stage == PipelineStage.Diarize);
        Assert(
            advisoryResult.Status == WorkerStatus.Completed &&
            advisoryResult.Stages.Single(stage => stage.Stage == PipelineStage.Quality).Status == WorkerStatus.Completed &&
            advisoryStage.Diagnostics is [{ Code: "speaker_count_outside_expectation", IsError: false }],
            "A speaker-count advisory stopped the pipeline or was not preserved in the stage result.");

        var alignmentRerun = await executor.ExecuteStageAsync(source, "alignment-rerun", PipelineStage.Align, "full-run", _ => Task.CompletedTask, CancellationToken.None);
        Assert(alignmentRerun.Stages.Single(stage => stage.Stage == PipelineStage.Align).Status == WorkerStatus.Completed, "Alignment rerun failed.");
        var qualityRerun = await executor.ExecuteStageAsync(source, "quality-rerun", PipelineStage.Quality, "alignment-rerun", _ => Task.CompletedTask, CancellationToken.None);
        Assert(qualityRerun.Segments.Single().Quality?.Accepted == true, "Quality rerun failed.");
        var alignmentRecord = await services.GetRequiredService<IWordAlignmentCatalog>().GetAsync("alignment-rerun");
        var qualityRecord = await services.GetRequiredService<IQualityAssessmentCatalog>().GetAsync("quality-rerun");
        var speakerRecord = await services.GetRequiredService<ISpeakerMatchCatalog>().GetAsync("full-run");
        var transcriptRecord = await services.GetRequiredService<ITranscriptCatalog>().GetAsync("full-run");
        Assert(alignmentRecord?.InputRunId == "full-run", "Alignment rerun lost its exact transcription input.");
        Assert(qualityRecord?.InputRunId == "alignment-rerun", "Quality rerun lost its exact alignment input.");
        Assert(
            speakerRecord?.Provenance?.ExecutionProviders is [{ Provider: "cpu", Role: OnnxSessionProfiles.SpeakerIdentification }],
            "Speaker-identification provenance did not persist its resolved ONNX execution provider.");
        Assert(
            transcriptRecord?.Provenance?.ExecutionProviders.Count == 2 &&
            transcriptRecord.Provenance.ExecutionProviders.All(provider => provider.Provider == "cpu"),
            "Transcription provenance did not persist both resolved ONNX execution providers.");

        var management = services.GetRequiredService<ISegmentManagementService>();
        var segment = qualityRerun.Segments.Single();
        Assert(segment.PipelineRunId == "quality-rerun", "Materialized segment lost its originating pipeline run/job ID.");
        var jobFilteredSegments = await management.QueryAsync(new SegmentQuery
        {
            JobId = "QUALITY-RER",
            Limit = 50,
        });
        Assert(
            jobFilteredSegments.TotalCount == 1 && jobFilteredSegments.Items.Single().Id == segment.Id,
            "Segment job-ID filtering did not match the originating run case-insensitively.");
        Assert(SegmentGateEvaluator.Evaluate(segment).Code == "authorization_pending", "Initial human gate order changed.");
        await management.SetAuthorizationAsync(segment.SourceId, segment.Id, AuthorizationStatus.Authorized, "m14", "authorized");
        var authorized = await management.GetAsync(segment.SourceId, segment.Id) ?? throw new InvalidOperationException("Managed segment disappeared.");
        Assert(SegmentGateEvaluator.Evaluate(authorized).Code == "review_pending", "Review gate was not reported after authorization.");
        await management.SetReviewAsync(segment.SourceId, segment.Id, ReviewStatus.Approved, "m14", "approved");
        var selected = await management.SetEnrollmentAsync(segment.SourceId, segment.Id, true, "m14", "selected");
        Assert(selected.Enrollment.Selected && SegmentGateEvaluator.Evaluate(selected).Eligible, "Eligible enrollment selection failed.");

        await executor.ExecuteStageAsync(source, "reviewed-quality-rerun", PipelineStage.Quality, "alignment-rerun", _ => Task.CompletedTask);
        var refreshed = await management.GetAsync(segment.SourceId, segment.Id);
        Assert(refreshed?.PipelineRunId == "reviewed-quality-rerun" &&
            refreshed.Review == selected.Review && refreshed.Authorization == selected.Authorization &&
            refreshed.Enrollment == selected.Enrollment,
            "Rerunning quality on the same reviewed segment lost its human decisions or run provenance.");
        await VerifyQualityPersistenceAsync(root, qualityRecord!);

        await using var exportScope = services.CreateAsyncScope();
        var export = exportScope.ServiceProvider.GetRequiredService<IDatasetExportService>();
        var exportRoot = Path.Combine(root, "datasets");
        var first = await export.ExportSelectedAsync("workflow", exportRoot, "m14");
        var second = await export.ExportSelectedAsync("workflow", exportRoot, "m14-retry");
        Assert(first.DatasetId == second.DatasetId && first.ManifestHash == second.ManifestHash, "Dataset retry was not idempotent.");
        Assert(first.RecordCount == 1 && first.AudioPaths.Count == 1 && File.Exists(first.AudioPaths[0]), "Dataset artifacts are incomplete.");

        var rejected = await management.SetAuthorizationAsync(segment.SourceId, segment.Id, AuthorizationStatus.Rejected, "m14", "rejected");
        Assert(!rejected.Enrollment.Selected, "Changing an eligibility gate did not clear enrollment.");
        await ExpectAsync<InvalidOperationException>(() => export.ExportSelectedAsync("blocked", exportRoot, "m14"), "Ineligible export was not blocked.");

        var segmentCatalog = services.GetRequiredService<ISegmentCatalog>();
        var individuallyRemoved = segment with { Id = $"{segment.Id}-individual-remove" };
        await segmentCatalog.UpsertAsync(individuallyRemoved);
        var individualRemovalCount = await management.DeleteAsync(
            individuallyRemoved.SourceId,
            individuallyRemoved.Id,
            removeSameSource: false);
        Assert(
            individualRemovalCount == 1 &&
            await management.GetAsync(individuallyRemoved.SourceId, individuallyRemoved.Id) is null &&
            await management.GetAsync(segment.SourceId, segment.Id) is not null,
            "Individual segment removal deleted the wrong scope.");

        var sourcePeer = segment with { Id = $"{segment.Id}-source-remove" };
        await segmentCatalog.UpsertAsync(sourcePeer);
        var sourceRemovalCount = await management.DeleteAsync(
            sourcePeer.SourceId,
            sourcePeer.Id,
            removeSameSource: true);
        Assert(
            sourceRemovalCount == 2 && (await segmentCatalog.ListBySourceAsync(segment.SourceId)).Count == 0,
            "Same-source segment removal did not delete the complete source group.");
    }

    private static async Task VerifyReadinessProbeGatingAsync(string root, FixtureAssets assets)
    {
        var m7ReportPath = Path.Combine(root, "m7-report.json");
        const string m7Report = """
            {
              "validation_set_id": "m14-representative-fixture",
              "evaluated_at": "2026-09-15T12:00:00+08:00",
              "cases": [
                {
                  "stages": {
                    "diarization": {
                      "passed": true,
                      "metrics": [
                        { "name": "diarization_error_rate", "value": 0.10, "limit": 0.20, "passed": true }
                      ]
                    }
                  }
                },
                {
                  "stages": {
                    "diarization": {
                      "passed": false,
                      "metrics": [
                        { "name": "diarization_error_rate", "value": 0.51, "limit": 0.25, "passed": false },
                        { "name": "speaker_count_matches", "value": null, "limit": null, "passed": true }
                      ]
                    }
                  }
                }
              ]
            }
            """;
        var readyProbes = new IPipelineStageReadinessProbe[]
        {
            new FixtureReadinessProbe(PipelineStage.SpeakerIdentification, true, "ECAPA fixture ready."),
            new FixtureReadinessProbe(PipelineStage.Transcribe, true, "Whisper fixture ready."),
        };
        await using (var services = BuildServices(
            Path.Combine(root, "readiness-ready.sqlite"),
            Path.Combine(root, "readiness-ready-output"),
            assets,
            readinessProbes: readyProbes,
            m7ReportPath: m7ReportPath))
        {
            var readiness = services.GetRequiredService<IPipelineReadinessService>();
            var missing = await readiness.GetAsync();
            Assert(missing.Ready && missing.DiarizationValidation.State == "missing", "A missing M7 report should be advisory.");
            await File.WriteAllTextAsync(m7ReportPath, "{");
            var invalid = await readiness.GetAsync();
            Assert(invalid.Ready && invalid.DiarizationValidation.State == "invalid", "Malformed M7 JSON should be reported without blocking execution.");
            await File.WriteAllTextAsync(m7ReportPath, m7Report);
            var report = await readiness.GetAsync();
            Assert(report.Ready, "Ready provider probes did not satisfy the configured full pipeline profile.");
            Assert(
                report.DiarizationValidation is { State: "failed", Passed: false, SpeakerCountMatches: true,
                    DiarizationErrorRate: 0.51, DiarizationErrorRateLimit: 0.20, ValidationSetId: "m14-representative-fixture" },
                "Readiness did not expose the configured representative M7 diarization result separately from runtime readiness.");
        }

        var failingProbes = new IPipelineStageReadinessProbe[]
        {
            new FixtureReadinessProbe(PipelineStage.SpeakerIdentification, true, "ECAPA fixture ready."),
            new FixtureReadinessProbe(PipelineStage.Transcribe, false, "Whisper decoder contract failed."),
        };
        await using (var services = BuildServices(
            Path.Combine(root, "readiness-failed.sqlite"),
            Path.Combine(root, "readiness-failed-output"),
            assets,
            readinessProbes: failingProbes))
        {
            var report = await services.GetRequiredService<IPipelineReadinessService>().GetAsync();
            var transcription = report.Stages.Single(stage => stage.Stage == PipelineStage.Transcribe);
            Assert(report.DiarizationValidation.State == "not_configured", "An unconfigured M7 report should be identified separately.");
            Assert(!report.Ready && !transcription.Ready, "A failed required ONNX provider probe did not fail readiness.");
            Assert(
                transcription.Message.Contains("Whisper decoder contract failed", StringComparison.Ordinal),
                "Readiness did not preserve the failing provider probe diagnostic.");
        }
    }

    private static async Task VerifyFailureAsync(string root, FixtureAssets assets)
    {
        await using var services = BuildServices(Path.Combine(root, "failure.sqlite"), Path.Combine(root, "failure-output"), assets, failQuality: true);
        var source = new SourceMedia { Id = "source-failure", Path = assets.AudioPath, FileName = "fixture.wav" };
        await ExpectAsync<InvalidOperationException>(
            () => services.GetRequiredService<AvailablePipelineExecutor>().ExecuteAsync(source, "failure-run", _ => Task.CompletedTask, CancellationToken.None),
            "A failed quality worker did not fail the pipeline.");
        Assert(await services.GetRequiredService<IQualityAssessmentCatalog>().GetAsync("failure-run") is null, "Failed quality output was persisted.");
    }

    private static async Task VerifyDiarizationProfileQueueGatingAsync(string root, FixtureAssets assets)
    {
        await using var services = BuildServices(
            Path.Combine(root, "profile-gating.sqlite"),
            Path.Combine(root, "profile-gating-output"),
            assets,
            diarizationBackend: "community1_onnx",
            rejectDiarizationProfile: true);
        var source = new SourceMedia { Id = "source-profile-gating", Path = assets.AudioPath, FileName = "fixture.wav" };
        await services.GetRequiredService<ISourceCatalog>().UpsertAsync(source);

        await ExpectAsync<InvalidOperationException>(
            () => services.GetRequiredService<IPipelineJobService>().QueueAsync(source.Id),
            "A Community-1 job was queued even though its selected execution profile failed preflight.");
        Assert(
            (await services.GetRequiredService<IPipelineJobCatalog>().ListAsync()).Count == 0,
            "A rejected M4 execution profile still created a durable job record.");
    }

    private static async Task VerifyCancellationAsync(string root, FixtureAssets assets)
    {
        await using var services = BuildServices(Path.Combine(root, "cancellation.sqlite"), Path.Combine(root, "cancellation-output"), assets, blockVad: true);
        var source = new SourceMedia { Id = "source-cancel", Path = assets.AudioPath, FileName = "fixture.wav" };
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
        await ExpectAsync<OperationCanceledException>(
            () => services.GetRequiredService<AvailablePipelineExecutor>().ExecuteAsync(source, "cancel-run", _ => Task.CompletedTask, cancellation.Token),
            "Pipeline cancellation was not propagated.");
        Assert(await services.GetRequiredService<ISpeechIntervalCatalog>().GetAsync("cancel-run") is null, "Cancelled VAD output was persisted.");
    }

    private static async Task VerifyInterruptedJobRecoveryAsync(string root, FixtureAssets assets)
    {
        await using var services = BuildServices(
            Path.Combine(root, "recovery.sqlite"),
            Path.Combine(root, "recovery-output"),
            assets);
        var catalog = services.GetRequiredService<IPipelineJobCatalog>();
        var interruptedJob = new PipelineJobRecord
        {
            JobId = "interrupted-job",
            SourceId = "source-from-previous-process",
            Profile = AvailablePipelineExecutor.Profile,
            Status = PipelineJobStatus.Running,
            QueuedAt = DateTimeOffset.UtcNow.AddMinutes(-2),
            StartedAt = DateTimeOffset.UtcNow.AddMinutes(-1),
            UpdatedAt = DateTimeOffset.UtcNow.AddMinutes(-1),
            CurrentStage = PipelineStage.Transcribe,
            Message = "Running Transcribe.",
        };
        await catalog.UpsertAsync(interruptedJob);

        var manager = services.GetRequiredService<PipelineJobManager>();
        await manager.StartAsync(CancellationToken.None);
        PipelineJobRecord? recovered = null;
        try
        {
            for (var attempt = 0; attempt < 100; attempt++)
            {
                recovered = await catalog.GetAsync(interruptedJob.JobId);
                if (recovered?.Status == PipelineJobStatus.Failed)
                    break;
                await Task.Delay(20);
            }
        }
        finally
        {
            await manager.StopAsync(CancellationToken.None);
        }

        var recoveredJob = recovered ?? throw new InvalidOperationException("The orphaned running job disappeared during recovery.");
        Assert(recoveredJob.Status == PipelineJobStatus.Failed, "An orphaned running job was not marked failed after restart.");
        Assert(recoveredJob.FinishedAt is not null && recoveredJob.CurrentStage is null, "Recovered job lifecycle fields are incomplete.");
        Assert(recoveredJob.Message?.Contains("interrupted", StringComparison.OrdinalIgnoreCase) == true, "Recovered job does not explain the interruption.");

        var segmentCatalog = services.GetRequiredService<ISegmentCatalog>();
        var retainedSegment = new VoiceSegment
        {
            Id = "retained-segment",
            SourceId = interruptedJob.SourceId,
            PipelineRunId = interruptedJob.JobId,
            StartSeconds = 0,
            EndSeconds = 1,
        };
        await segmentCatalog.UpsertAsync(retainedSegment);
        var historyOnlyResult = await manager.DeleteAsync(interruptedJob.JobId, removeRelatedSegments: false);
        Assert(
            historyOnlyResult is { JobRemoved: true, RemovedSegmentCount: 0 } &&
            await segmentCatalog.GetAsync(retainedSegment.SourceId, retainedSegment.Id) is not null,
            "History-only job removal did not retain its related segment.");

        var cascadingJob = recoveredJob with
        {
            JobId = "cascade-job",
            Status = PipelineJobStatus.Failed,
            UpdatedAt = DateTimeOffset.UtcNow,
        };
        await catalog.UpsertAsync(cascadingJob);
        var cascadingSegment = retainedSegment with { Id = "cascade-segment", PipelineRunId = cascadingJob.JobId };
        var unrelatedSegment = retainedSegment with
        {
            Id = "unrelated-segment",
            PipelineRunId = $"{cascadingJob.JobId}-suffix",
        };
        await segmentCatalog.UpsertAsync(cascadingSegment);
        await segmentCatalog.UpsertAsync(unrelatedSegment);
        var exactMatches = await segmentCatalog.QueryAsync(new SegmentQuery
        {
            JobId = cascadingJob.JobId,
            ExactJobId = true,
            Limit = 1,
        });
        Assert(
            exactMatches.TotalCount == 1 && exactMatches.Items.Single().Id == cascadingSegment.Id,
            "Exact job segment lookup included a partial job-ID match.");
        var cascadingResult = await manager.DeleteAsync(cascadingJob.JobId, removeRelatedSegments: true);
        Assert(
            cascadingResult is { JobRemoved: true, RemovedSegmentCount: 1 } &&
            await segmentCatalog.GetAsync(cascadingSegment.SourceId, cascadingSegment.Id) is null &&
            await segmentCatalog.GetAsync(unrelatedSegment.SourceId, unrelatedSegment.Id) is not null,
            "Job removal did not delete exactly its directly related segments.");
    }

    private static ServiceProvider BuildServices(
        string databasePath,
        string outputRoot,
        FixtureAssets assets,
        bool failQuality = false,
        bool blockVad = false,
        IReadOnlyList<IPipelineStageReadinessProbe>? readinessProbes = null,
        string? m7ReportPath = null,
        string diarizationBackend = "single_speaker",
        bool rejectDiarizationProfile = false,
        ShortSegmentFixture? shortSegments = null,
        string? minimumDurationSeconds = null)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["VoiceFoundry:DatabasePath"] = databasePath,
            ["VoiceFoundry:Pipeline:OutputPath"] = outputRoot,
            ["VoiceFoundry:Pipeline:MaximumAutomaticStage"] = "Quality",
            ["VoiceFoundry:Processing:VadBackend"] = "energy",
            ["VoiceFoundry:Processing:DiarizationBackend"] = diarizationBackend,
            ["VoiceFoundry:Processing:Diarization:SegmentationModelPath"] = assets.ModelPath,
            ["VoiceFoundry:Processing:Diarization:EmbeddingModelPath"] = assets.ModelPath,
            ["VoiceFoundry:Processing:Diarization:EmbeddingDistanceThreshold"] = "0.42",
            ["VoiceFoundry:Processing:SpeakerIdentification:ModelPath"] = assets.ModelPath,
            ["VoiceFoundry:Processing:SpeakerIdentification:EnrollmentAudioPaths:0"] = assets.AudioPath,
            ["VoiceFoundry:Processing:SpeakerIdentification:TargetSpeaker"] = "target",
            ["VoiceFoundry:Processing:Transcription:ModelPath"] = assets.WhisperDirectory,
            ["VoiceFoundry:Processing:Alignment:Backend"] = "proportional",
            ["VoiceFoundry:Processing:Quality:RequireSpeakerMatch"] = "true",
            ["VoiceFoundry:Pipeline:Stages:Quality:MinimumDurationSeconds"] = minimumDurationSeconds,
            ["VoiceFoundry:Export:OutputPath"] = Path.Combine(outputRoot, "datasets"),
            ["VoiceFoundry:Validation:LatestM7ReportPath"] = m7ReportPath,
        }).Build();
        var settings = ResolvedVoiceFoundryConfiguration.Resolve(configuration);
        var collection = new ServiceCollection();
        collection.AddVoiceFoundryPipelineProviders(settings.Pipeline);
        collection.AddScoped<IAudioExtractor, FixtureExtractor>();
        collection.AddScoped<IVadWorker>(_ => blockVad ? new BlockingVadWorker() : new FixtureVadWorker());
        collection.AddScoped<IDiarizationWorker>(_ => new FixtureDiarizationWorker(shortSegments?.Turns));
        collection.AddScoped<ISpeakerIdentificationWorker>(_ =>
        {
            if (shortSegments is not null) shortSegments.IdentificationResolutions++;
            return new FixtureSpeakerIdentificationWorker(shortSegments);
        });
        collection.AddScoped<ITranscriptionWorker>(_ =>
        {
            if (shortSegments is not null) shortSegments.TranscriptionResolutions++;
            return new FixtureTranscriptionWorker(shortSegments);
        });
        if (failQuality) collection.AddScoped<IQualityWorker, FailingQualityWorker>();
        foreach (var probe in readinessProbes ?? Array.Empty<IPipelineStageReadinessProbe>())
            collection.AddSingleton<IPipelineStageReadinessProbe>(probe);
        collection.AddSingleton<IDiarizationExecutionProfileReadinessService>(
            new FixtureDiarizationExecutionProfileReadinessService(!rejectDiarizationProfile));
        collection.AddVoiceFoundryManagement(settings);
        return collection.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    private static FixtureAssets CreateAssets(string root)
    {
        var audioPath = Path.Combine(root, "fixture.wav");
        WriteWave(audioPath, 2);
        var modelPath = Path.Combine(root, "ecapa.onnx");
        File.WriteAllText(modelPath, "fixture");
        var whisper = Path.Combine(root, "whisper");
        Directory.CreateDirectory(Path.Combine(whisper, "onnx"));
        foreach (var path in new[] { Path.Combine(whisper, "onnx", "encoder_model.onnx"), Path.Combine(whisper, "onnx", "decoder_model.onnx"), Path.Combine(whisper, "vocab.json"), Path.Combine(whisper, "generation_config.json") })
            File.WriteAllText(path, "fixture");
        return new FixtureAssets(audioPath, modelPath, whisper);
    }

    private static async Task WriteJsonAsync<T>(string path, T value, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(value), cancellationToken);
    }

    private static void WriteWave(string path, int seconds)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        const int sampleRate = 44_100;
        var samples = sampleRate * seconds;
        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: false);
        writer.Write("RIFF"u8); writer.Write(36 + samples * 2); writer.Write("WAVEfmt "u8); writer.Write(16); writer.Write((short)1); writer.Write((short)1);
        writer.Write(sampleRate); writer.Write(sampleRate * 2); writer.Write((short)2); writer.Write((short)16); writer.Write("data"u8); writer.Write(samples * 2);
        for (var index = 0; index < samples; index++) writer.Write((short)(Math.Sin(2 * Math.PI * 220 * index / sampleRate) * short.MaxValue * 0.2));
    }

    private static async Task ExpectAsync<T>(Func<Task> action, string message) where T : Exception
    {
        try { await action(); }
        catch (T) { return; }
        throw new InvalidOperationException(message);
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed record FixtureAssets(string AudioPath, string ModelPath, string WhisperDirectory);

    private sealed class FixtureDiarizationExecutionProfileReadinessService(bool ready) : IDiarizationExecutionProfileReadinessService
    {
        public Task<DiarizationExecutionProfileReadiness> CheckAsync(
            PipelineJobDiarizationConfiguration configuration,
            CancellationToken cancellationToken = default) => Task.FromResult(new DiarizationExecutionProfileReadiness
            {
                Id = configuration.ExecutionProfileId ?? "deployment",
                DisplayName = "Fixture profile",
                IsDefault = true,
                Ready = ready,
                Message = ready ? "Fixture M4 sessions are ready." : "Fixture M4 session creation failed.",
                ExecutionProviders = configuration.ExecutionProviders,
                CheckedAt = DateTimeOffset.UtcNow,
            });

        public async Task<IReadOnlyList<DiarizationExecutionProfileReadiness>> CheckAllAsync(
            CancellationToken cancellationToken = default) =>
            [await CheckAsync(new PipelineJobDiarizationConfiguration
            {
                Backend = "community1_onnx",
                ExecutionProfileId = "deployment",
                ConfigurationHash = "fixture",
            }, cancellationToken)];
    }

    private sealed class FixtureExtractor : IAudioExtractor
    {
        public string Name => "fixture.extract";
        public PipelineStage Stage => PipelineStage.Extract;
        public async Task<WorkerResult<AudioArtifact>> RunAsync(ExtractAudioArguments arguments, CancellationToken cancellationToken = default)
        {
            Directory.CreateDirectory(arguments.OutputDirectory);
            var path = Path.Combine(arguments.OutputDirectory, "audio.wav");
            File.Copy(arguments.Source.Path, path, overwrite: true);
            await Task.CompletedTask;
            return WorkerResult<AudioArtifact>.Completed(new AudioArtifact { Path = path, SampleRate = 44_100, Channels = 1, Duration = TimeSpan.FromSeconds(2) });
        }
    }

    private sealed class FixtureVadWorker : IVadWorker
    {
        public string Name => "fixture.vad";
        public PipelineStage Stage => PipelineStage.Vad;
        public async Task<WorkerResult<IReadOnlyList<SpeechInterval>>> RunAsync(VadArguments arguments, CancellationToken cancellationToken = default)
        {
            IReadOnlyList<SpeechInterval> output = new[] { new SpeechInterval { Id = "speech-1", StartSeconds = 0.25, EndSeconds = 1.75, SpeechProbability = 1 } };
            await WriteJsonAsync(arguments.OutputPath, output, cancellationToken);
            return WorkerResult<IReadOnlyList<SpeechInterval>>.Completed(output);
        }
    }

    private sealed class BlockingVadWorker : IVadWorker
    {
        public string Name => "fixture.blocking-vad";
        public PipelineStage Stage => PipelineStage.Vad;
        public async Task<WorkerResult<IReadOnlyList<SpeechInterval>>> RunAsync(VadArguments arguments, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return WorkerResult<IReadOnlyList<SpeechInterval>>.Completed(Array.Empty<SpeechInterval>());
        }
    }

    private sealed class FixtureDiarizationWorker(IReadOnlyList<SpeakerTurn>? turns = null) : IDiarizationWorker
    {
        public string Name => "fixture.diarization";
        public PipelineStage Stage => PipelineStage.Diarize;
        public async Task<WorkerResult<IReadOnlyList<SpeakerTurn>>> RunAsync(DiarizationArguments arguments, CancellationToken cancellationToken = default)
        {
            var expectedThreshold = arguments.Source.Id == "source-override" ? 0.5 : 0.42;
            Assert(Math.Abs(arguments.EmbeddingDistanceThreshold - expectedThreshold) < 0.000001, "Diarization embedding-distance threshold was not propagated.");
            IReadOnlyList<SpeakerTurn> output = turns ?? new[] { new SpeakerTurn { Id = "segment-1", StartSeconds = 0.25, EndSeconds = 1.75, Speaker = "speaker-1", Confidence = 1 } };
            await WriteJsonAsync(arguments.OutputPath, output, cancellationToken);
            return new WorkerResult<IReadOnlyList<SpeakerTurn>>
            {
                Status = WorkerStatus.Completed,
                Output = output,
                Diagnostics = ProviderDiagnostics.AssessSpeakerCount(output, arguments),
            };
        }
    }

    private sealed class FixtureSpeakerIdentificationWorker(ShortSegmentFixture? shortSegments = null) : ISpeakerIdentificationWorker
    {
        public string Name => "fixture.identification";
        public PipelineStage Stage => PipelineStage.SpeakerIdentification;
        public async Task<WorkerResult<IReadOnlyList<SpeakerMatch>>> RunAsync(SpeakerIdentificationArguments arguments, CancellationToken cancellationToken = default)
        {
            shortSegments?.IdentificationCalls.Add(arguments);
            IReadOnlyList<SpeakerMatch> output = arguments.SpeakerTurns.Select(turn => new SpeakerMatch
            {
                SegmentId = turn.Id, TargetSpeaker = arguments.TargetSpeaker, IsMatch = true, Confidence = 1,
            }).ToArray();
            await WriteJsonAsync(arguments.OutputPath, output, cancellationToken);
            return WorkerResult<IReadOnlyList<SpeakerMatch>>.Completed(output);
        }
    }

    private sealed class FixtureTranscriptionWorker(ShortSegmentFixture? shortSegments = null) : ITranscriptionWorker
    {
        public string Name => "fixture.transcription";
        public PipelineStage Stage => PipelineStage.Transcribe;
        public async Task<WorkerResult<IReadOnlyList<TranscriptSegment>>> RunAsync(TranscriptionArguments arguments, CancellationToken cancellationToken = default)
        {
            shortSegments?.TranscriptionCalls.Add(arguments);
            IReadOnlyList<TranscriptSegment> output = arguments.SpeakerTurns.Select(turn => new TranscriptSegment
            {
                Id = turn.Id, StartSeconds = turn.StartSeconds, EndSeconds = turn.EndSeconds, Text = "hello workflow",
            }).ToArray();
            await WriteJsonAsync(arguments.OutputPath, output, cancellationToken);
            return WorkerResult<IReadOnlyList<TranscriptSegment>>.Completed(output);
        }
    }

    private sealed class FailingQualityWorker : IQualityWorker
    {
        public string Name => "fixture.failing-quality";
        public PipelineStage Stage => PipelineStage.Quality;
        public Task<WorkerResult<IReadOnlyList<VoiceSegment>>> RunAsync(QualityArguments arguments, CancellationToken cancellationToken = default) =>
            Task.FromResult(WorkerResult<IReadOnlyList<VoiceSegment>>.Failed("Intentional M14 quality failure.", "M14Failure"));
    }

    private sealed class FixtureReadinessProbe(
        PipelineStage stage,
        bool ready,
        string message) : IPipelineStageReadinessProbe
    {
        public PipelineStage Stage { get; } = stage;

        public ValueTask<PipelineStageReadinessProbeResult> CheckAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(new PipelineStageReadinessProbeResult(ready, message));
        }
    }
}
