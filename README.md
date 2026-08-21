# VoiceFoundry

VoiceFoundry is the .NET merge version of SoundExtractPipeline. It defines the shared voice-processing data model, pipeline contracts, and dependency-free coordinator for turning source media into reviewed and exportable voice segments.

The M1 and M2 vertical slices are implemented: source registration, native FFmpeg audio extraction, energy-based voice activity detection, and durable result persistence are runnable through the application host. The remaining ML workers and full pipeline host are still separate implementation work.

## Current pipeline

The coordinator supports this flow:

```text
source media
    -> audio extraction
    -> optional vocal separation
    -> voice activity detection
    -> diarization
    -> target-speaker identification
    -> transcription and alignment
    -> segment merge
    -> quality evaluation
    -> optional manual review
    -> optional dataset export
```

Each stage is represented by a typed worker contract in `VoiceFoundry.Core`. A stage returns a structured result, and the coordinator records status, diagnostics, and timestamps for every executed or skipped stage.

## Project layout

```text
VoiceFoundry.Core/
  Models/          Shared pipeline and dataset records
  Abstractions/    Worker, catalog, and pipeline interfaces
  Pipeline/        Dependency-free sequential coordinator

VoiceFoundry.Data/
  Sqlite/          SQLite-backed source, segment, dataset, and extraction catalogs

FFMpegAdaptor.Native/
  NativeAudioDecoder.cs  Managed boundary around CyhFFmpeg.NET

VoiceFoundry.Workers/
  Stage adapters, including FFmpeg extraction and the energy VAD worker

VoiceFoundry.App/
  Application composition root and data smoke host
```

`VoiceFoundry.Data`, `VoiceFoundry.Workers`, and `VoiceFoundry.App` reference Core. Core does not reference infrastructure or hosts. `Microsoft.Data.Sqlite` is declared by `VoiceFoundry.Data`; `CyhFFmpeg.NET` is declared only by `FFMpegAdaptor.Native`, which is consumed by `VoiceFoundry.Workers`.

The M1 extraction command is:

```powershell
dotnet run --project VoiceFoundry.App --runtime win-x64 -- --extract-audio <source-media> <output-directory> <database-path>
```

For a self-contained M1 runtime probe, use:

```powershell
dotnet run --project VoiceFoundry.App -- --extract-smoke .dotnet\smoke\m1.sqlite .dotnet\smoke\m1-workspace
```

For the M2 extraction-to-VAD probe, use:

```powershell
dotnet run --project VoiceFoundry.App -- --vad-smoke .dotnet\smoke\m2.sqlite .dotnet\smoke\m2-workspace
```

`CyhFFmpeg.NET` supplies the managed binding and x64 native runtime assets. Run or publish the application for `win-x64` so the package's native assets are selected. The requested sample rate, channels, and PCM codec are passed through the `FFMpegAdaptor.Native` boundary.

M2's `energy` backend is an explicit dependency-free development backend that reads normalized PCM/IEEE-float WAV data. The `silero` backend remains unimplemented until a pinned executable/model configuration is added; no installed package is selected implicitly.

## Build

Use the solution build with serialized project execution and an absolute project-local NuGet home:

```powershell
$taskDotnetHome = (Resolve-Path .dotnet).Path
$env:DOTNET_CLI_HOME = $taskDotnetHome
dotnet restore VoiceFoundry.sln --force --no-cache -m:1
dotnet build VoiceFoundry.sln --nologo -m:1 --no-restore
```

The solution targets .NET 8 and builds the Core, Data, `FFMpegAdaptor.Native`, Workers, and App projects. The companion C++ wrapper sources remain under `FFmpegWrapper.Native`; the managed solution consumes their packaged `CyhFFmpeg.NET` API through the adapter project.

To verify the SQLite data-management path:

```powershell
$taskDotnetHome = (Resolve-Path .dotnet).Path
$env:DOTNET_CLI_HOME = $taskDotnetHome
dotnet run --project VoiceFoundry.App --no-restore -- --data-smoke .dotnet\smoke\catalog.sqlite
```

## Documentation

- [Architecture](docs/architecture.md) describes ownership, dependencies, data flow, and extension boundaries.
- [Implementation status](docs/implementation-status.md) distinguishes implemented contracts from planned adapters and application features.

## Relationship to SoundExtractPipeline

The merge keeps the original pipeline scope: extraction, separation, VAD, diarization, speaker identification, transcription/alignment, quality filtering, review, authorization-aware dataset preparation, cataloging, and export. This repository should only claim a capability when the corresponding .NET implementation or adapter exists; the status document is the source of truth for that distinction.
