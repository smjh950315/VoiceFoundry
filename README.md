# VoiceFoundry

VoiceFoundry is the .NET merge version of SoundExtractPipeline. It defines the shared voice-processing data model, pipeline contracts, and dependency-free coordinator for turning source media into reviewed and exportable voice segments.

This repository is currently the foundation of the merge. The Core contracts and coordinator are implemented, while concrete media/ML workers, persistence, and application hosts are still separate implementation work.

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
  Concrete source, segment, and dataset storage implementations (planned)
```

`VoiceFoundry.Data` references Core. Core does not reference Data, so storage can later be implemented with files, SQLite, or another backend without changing the pipeline contracts.

## Build

Use the solution build with serialized project execution in this Windows checkout:

```powershell
$env:DOTNET_CLI_HOME = '.dotnet'
dotnet build VoiceFoundry.sln --nologo -m:1
```

The solution targets .NET 8 and currently builds the Core library and the Data infrastructure shell.

## Documentation

- [Architecture](docs/architecture.md) describes ownership, dependencies, data flow, and extension boundaries.
- [Implementation status](docs/implementation-status.md) distinguishes implemented contracts from planned adapters and application features.

## Relationship to SoundExtractPipeline

The merge keeps the original pipeline scope: extraction, separation, VAD, diarization, speaker identification, transcription/alignment, quality filtering, review, authorization-aware dataset preparation, cataloging, and export. This repository should only claim a capability when the corresponding .NET implementation or adapter exists; the status document is the source of truth for that distinction.
