using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using VoiceFoundry.OrtAdapter;
using VoiceFoundry.OrtAdapter.Implementation.Cyh;
using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;
using VoiceFoundry.Data.Sqlite;
using VoiceFoundry.Processing.Diarization.CommunityOnnx;
using VoiceFoundry.Processing.Diarization.SingleSpeaker;
using VoiceFoundry.Processing.Extraction.FFmpeg;
using VoiceFoundry.Processing.Separation.CyhOrt;
using VoiceFoundry.Processing.Separation.DemucsPython;
using VoiceFoundry.Processing.SpeakerIdentification.EcapaOnnx;
using VoiceFoundry.Processing.Transcription.WhisperOnnx;
using VoiceFoundry.Processing.Vad.Energy;
using VoiceFoundry.Processing.Vad.SileroPython;

namespace VoiceFoundry.Hosting.Stages;

public static class StageExecution
{
    public static async Task<int> ExecuteExtractionAsync(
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

    public static async Task<int> ExecuteVadAsync(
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

    public static async Task<int> ExecuteDiarizationAsync(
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

    public static async Task<int> ExecuteOnnxDiarizationAsync(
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
            CyhOrtSessionFactory.ForPolicy(LoadOnnxSessionPolicy(configurationPath)),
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

    public static async Task<int> ExecuteOnnxSpeakerIdentificationAsync(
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
            CyhOrtSessionFactory.ForPolicy(LoadOnnxSessionPolicy(configurationPath))).RunAsync(new SpeakerIdentificationArguments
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

    public static async Task<int> ExecuteOnnxTranscriptionAsync(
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

        var result = await new WhisperOnnxTranscriptionWorker(CyhOrtSessionFactory.ForPolicy(sessionPolicy)).RunAsync(new TranscriptionArguments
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

    private static int ParseTranscriptionInteger(string? value, int defaultValue, int minimum, int maximum, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
            return defaultValue;
        if (!int.TryParse(value, out var parsed) || parsed < minimum || parsed > maximum)
            throw new InvalidOperationException($"{name} must be between {minimum} and {maximum}.");
        return parsed;
    }

    public static async Task<int> ExecuteSeparationAsync(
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

    public static async Task<(SourceMedia Source, string RunId, AudioArtifact? Artifact, string? Error)> RunExtractionAsync(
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

    private static IVocalSeparator CreateSeparator(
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

    private static IVadWorker CreateVadWorker(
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

    private static OnnxSessionPolicy LoadOnnxSessionPolicy(string? configurationPath)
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

    private static int ValidateTimeout(int seconds, string backendName)
    {
        if (seconds <= 0)
            throw new InvalidDataException($"{backendName} timeout must be positive.");
        return seconds;
    }

    private static string ResolveConfiguredPath(string? configuredPath, string? configurationPath, string? fallback)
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

    private static string? ResolveOptionalConfiguredPath(string? configuredPath, string? configurationPath)
    {
        if (string.IsNullOrWhiteSpace(configuredPath))
            return null;
        return ResolveConfiguredPath(configuredPath, configurationPath, fallback: null);
    }

    private static string BuildStableSourceId(string sourcePath)
    {
        var normalizedPath = Path.GetFullPath(sourcePath).ToUpperInvariant();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalizedPath)));
        return $"source-{hash[..16].ToLowerInvariant()}";
    }
}
