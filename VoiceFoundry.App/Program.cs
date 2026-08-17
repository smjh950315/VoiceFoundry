using VoiceFoundry.Core.Models;
using VoiceFoundry.Data.Sqlite;
using VoiceFoundry.Workers.FFmpeg;

if (args.Length == 3 && string.Equals(args[0], "--extract-audio", StringComparison.OrdinalIgnoreCase))
{
    var sourcePath = Path.GetFullPath(args[1]);
    var source = new SourceMedia
    {
        Id = $"source-{Guid.NewGuid():N}",
        Path = sourcePath,
        FileName = Path.GetFileName(sourcePath),
    };

    var extractor = new FFmpegAudioExtractor();
    var result = await extractor.RunAsync(new ExtractAudioArguments
    {
        RunId = Guid.NewGuid().ToString("N"),
        Source = source,
        OutputDirectory = args[2],
    });

    if (!result.IsSuccessful || result.Output is null)
    {
        Console.Error.WriteLine(result.Message ?? "Audio extraction failed.");
        return 1;
    }

    Console.WriteLine($"Audio extraction passed: {result.Output.Path}");
    return 0;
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

Console.WriteLine("VoiceFoundry host: configure worker adapters and catalogs before running the pipeline.");
return 0;
