using System.Security.Cryptography;
using System.Text;
using VoiceFoundry.Core.Models;
using VoiceFoundry.Data.Sqlite;
using VoiceFoundry.Workers.FFmpeg;
using VoiceFoundry.Workers.Separation;
using VoiceFoundry.Workers.Vad;

if (args.Length == 4 && string.Equals(args[0], "--extract-audio", StringComparison.OrdinalIgnoreCase))
{
    return await ExecuteExtractionAsync(args[1], args[2], args[3]);
}

if (args.Length == 3 && string.Equals(args[0], "--extract-smoke", StringComparison.OrdinalIgnoreCase))
{
    var workspaceDirectory = Path.GetFullPath(args[2]);
    Directory.CreateDirectory(workspaceDirectory);
    var fixturePath = Path.Combine(workspaceDirectory, "m1-fixture.wav");
    WriteTestWave(fixturePath);
    return await ExecuteExtractionAsync(fixturePath, Path.Combine(workspaceDirectory, "audio"), args[1]);
}

if (args.Length == 5 && string.Equals(args[0], "--vad-audio", StringComparison.OrdinalIgnoreCase))
{
    return await ExecuteVadAsync(args[1], args[2], args[3], args[4], requireSpeech: false);
}

if (args.Length == 3 && string.Equals(args[0], "--vad-smoke", StringComparison.OrdinalIgnoreCase))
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
        requireSpeech: true);
}

if (args.Length == 5 && string.Equals(args[0], "--separate-audio", StringComparison.OrdinalIgnoreCase))
{
    return await ExecuteSeparationAsync(args[1], args[2], args[3], args[4], requireOutput: false);
}

if (args.Length == 4 && string.Equals(args[0], "--separate-smoke", StringComparison.OrdinalIgnoreCase))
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
        requireOutput: true);
}

if (args.Length == 2 && string.Equals(args[0], "--data-smoke", StringComparison.OrdinalIgnoreCase))
{
    var databasePath = args[1];
    var source = new SourceMedia
    {
        Id = "smoke-source",
        Path = "smoke.wav",
        FileName = "smoke.wav",
    };
    var sourceCatalog = new SqliteSourceCatalog(databasePath);
    await sourceCatalog.UpsertAsync(source);
    var storedSource = await sourceCatalog.GetAsync(source.Id);

    var segment = new VoiceSegment
    {
        Id = "smoke-segment",
        SourceId = source.Id,
        StartSeconds = 0,
        EndSeconds = 1.5,
        Text = "smoke",
    };
    var segmentCatalog = new SqliteSegmentCatalog(databasePath);
    await segmentCatalog.UpsertAsync(segment);
    var storedSegments = await segmentCatalog.ListBySourceAsync(source.Id);

    var dataset = new ExportedDataset
    {
        ManifestPath = "smoke-manifest.json",
        RecordCount = 1,
    };
    var datasetCatalog = new SqliteDatasetCatalog(databasePath);
    await datasetCatalog.UpsertAsync(dataset);
    var storedDataset = await datasetCatalog.GetAsync(dataset.ManifestPath);

    if (storedSource?.Id != source.Id || storedSegments.Count != 1 || storedDataset?.ManifestPath != dataset.ManifestPath)
    {
        Console.Error.WriteLine("Data smoke failed.");
        return 1;
    }

    Console.WriteLine("Data smoke passed: source, segment, and dataset catalogs persisted successfully.");
    return 0;
}

Console.WriteLine("VoiceFoundry host commands:");
Console.WriteLine("  --extract-audio <sourcePath> <outputDirectory> <databasePath>");
Console.WriteLine("  --extract-smoke <databasePath> <workspaceDirectory>");
Console.WriteLine("  --vad-audio <sourcePath> <outputDirectory> <databasePath> <vadOutputPath>");
Console.WriteLine("  --vad-smoke <databasePath> <workspaceDirectory>");
Console.WriteLine("  --separate-audio <sourcePath> <outputDirectory> <databasePath> <modelPath>");
Console.WriteLine("  --separate-smoke <databasePath> <workspaceDirectory> <modelPath>");
Console.WriteLine("  --data-smoke <databasePath>");
return 0;

static async Task<int> ExecuteExtractionAsync(
    string sourcePathArgument,
    string outputDirectoryArgument,
    string databasePath)
{
    var execution = await RunExtractionAsync(sourcePathArgument, outputDirectoryArgument, databasePath);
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
    bool requireSpeech)
{
    var extraction = await RunExtractionAsync(sourcePathArgument, outputDirectoryArgument, databasePath);
    if (extraction.Artifact is null)
    {
        Console.Error.WriteLine(extraction.Error ?? "Audio extraction failed.");
        return 1;
    }

    var result = await new EnergyVadWorker().RunAsync(new VadArguments
    {
        RunId = extraction.RunId,
        Source = extraction.Source,
        InputAudio = extraction.Artifact,
        OutputPath = vadOutputPath,
        Backend = "energy",
        SampleRate = extraction.Artifact.SampleRate,
        Threshold = 0.05,
        MinSpeechDurationMilliseconds = 250,
        MinSilenceDurationMilliseconds = 150,
    });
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
    await catalog.UpsertAsync(detection);

    var storedDetection = await catalog.GetAsync(extraction.RunId);
    var latestDetection = await catalog.GetLatestBySourceAsync(extraction.Source.Id);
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

static async Task<int> ExecuteSeparationAsync(
    string sourcePathArgument,
    string outputDirectoryArgument,
    string databasePath,
    string modelPathArgument,
    bool requireOutput)
{
    var extraction = await RunExtractionAsync(sourcePathArgument, outputDirectoryArgument, databasePath);
    if (extraction.Artifact is null)
    {
        Console.Error.WriteLine(extraction.Error ?? "Audio extraction failed.");
        return 1;
    }

    var modelPath = Path.GetFullPath(modelPathArgument);
    var result = await new DemucsVocalSeparator().RunAsync(new SeparateAudioArguments
    {
        RunId = extraction.RunId,
        Source = extraction.Source,
        InputAudio = extraction.Artifact,
        OutputDirectory = outputDirectoryArgument,
        Backend = "cyh_ort",
        Model = "htdemucs",
        ModelPath = modelPath,
        Target = "vocals",
        Device = "cpu",
    });
    if (!result.IsSuccessful || result.Output is null)
    {
        Console.Error.WriteLine(result.Message ?? "Audio separation failed.");
        return 1;
    }

    var separation = new AudioSeparationRecord
    {
        RunId = extraction.RunId,
        SourceId = extraction.Source.Id,
        Backend = "cyh_ort",
        Model = "htdemucs",
        Target = "vocals",
        InputAudioPath = extraction.Artifact.Path,
        Output = result.Output,
        CompletedAt = DateTimeOffset.UtcNow,
    };
    var catalog = new SqliteAudioSeparationCatalog(databasePath);
    await catalog.UpsertAsync(separation);

    var storedSeparation = await catalog.GetAsync(extraction.RunId);
    var latestSeparation = await catalog.GetLatestBySourceAsync(extraction.Source.Id, separation.Target);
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
    string databasePath)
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
    await sourceCatalog.UpsertAsync(source);

    var result = await new FFmpegAudioExtractor().RunAsync(new ExtractAudioArguments
    {
        RunId = runId,
        Source = source,
        OutputDirectory = outputDirectoryArgument,
    });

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
    await extractionCatalog.UpsertAsync(extraction);

    var storedSource = await sourceCatalog.GetAsync(source.Id);
    var storedExtraction = await extractionCatalog.GetAsync(runId);
    var latestExtraction = await extractionCatalog.GetLatestBySourceAsync(source.Id);
    if (storedSource?.Id != source.Id ||
        storedExtraction?.Artifact.Path != result.Output.Path ||
        latestExtraction?.RunId != runId)
    {
        return (source, runId, null, "Audio extraction completed but its catalog record could not be verified.");
    }

    return (source, runId, result.Output, null);
}

static string BuildStableSourceId(string sourcePath)
{
    var normalizedPath = Path.GetFullPath(sourcePath).ToUpperInvariant();
    var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalizedPath)));
    return $"source-{hash[..16].ToLowerInvariant()}";
}

static void WriteTestWave(string path)
{
    const int sampleRate = 44_100;
    const short channels = 1;
    const short bitsPerSample = 16;
    const int sampleCount = sampleRate;
    const short blockAlign = channels * (bitsPerSample / 8);
    const int dataSize = sampleCount * blockAlign;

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
        var inTone = sample >= sampleRate / 4 && sample < sampleRate * 3 / 4;
        var amplitude = inTone
            ? Math.Sin(2 * Math.PI * 440 * sample / sampleRate) * short.MaxValue * 0.2
            : 0;
        writer.Write((short)amplitude);
    }
}
