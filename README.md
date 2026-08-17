# VoiceFoundry

VoiceFoundry is the .NET merge version of SoundExtractPipeline. It defines the shared voice-processing data model, pipeline contracts, and dependency-free coordinator for turning source media into reviewed and exportable voice segments.

This repository is currently the foundation of the merge. The Core contracts and coordinator are implemented, along with the native FFmpeg audio-extraction worker; the remaining ML workers and full pipeline host are still separate implementation work.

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
  Sqlite/          SQLite-backed source, segment, and dataset catalogs

VoiceFoundry.Workers/
  Stage adapter project boundary (implementations planned)

FFmpegWrapper.Native/
  Native FFmpeg C ABI boundary

VoiceFoundry.App/
  Application composition root and data smoke host
```

`VoiceFoundry.Data`, `VoiceFoundry.Workers`, and `VoiceFoundry.App` reference Core. Core does not reference infrastructure or hosts. The only direct third-party package reference in the solution is `Microsoft.Data.Sqlite`, and it is declared only by `VoiceFoundry.Data`.

The native extraction smoke command is:

```powershell
dotnet run --project VoiceFoundry.App -- --extract-audio <source-media> <output-directory>
```

The native DLL and FFmpeg runtime DLLs must be built for x64 before running the command. The requested sample rate, channels, and PCM codec are passed to the native wrapper through `SetAudioFormat`.

## Build

Use the solution build with serialized project execution and an absolute project-local NuGet home:

```powershell
$taskDotnetHome = (Resolve-Path .dotnet).Path
$env:DOTNET_CLI_HOME = $taskDotnetHome
dotnet restore VoiceFoundry.sln --force --no-cache -m:1
dotnet build VoiceFoundry.sln --nologo -m:1 --no-restore
```

The solution targets .NET 8 and builds the Core, Data, Workers, native-boundary, and App projects.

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
