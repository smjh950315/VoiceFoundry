# VoiceFoundry Architecture

## Purpose

VoiceFoundry is the .NET merge boundary for SoundExtractPipeline. Core owns the stable domain language and orchestration contracts. Infrastructure projects provide implementations for storage and external processing tools. An application host will compose those implementations and expose a CLI, service, or GUI later.

The architecture is intentionally dependency-light. A worker may be implemented in C#, C++, or Python behind the typed Core contract; Core does not need to know which provider performs a stage.

## Project dependency rule

```mermaid
flowchart LR
    Host[VoiceFoundry.App] --> Core[VoiceFoundry.Core]
    Host --> Data[VoiceFoundry.Data]
    Host --> Workers[VoiceFoundry.Workers]
    Data --> Core
    Workers --> Core
    Workers --> Ffmpeg[CyhFFmpeg.NET package]
```

- `VoiceFoundry.Core` has no project dependency.
- `VoiceFoundry.Data` implements the Core catalog contracts. Its current concrete backend is SQLite.
- `VoiceFoundry.Workers` is the stage-adapter project boundary for `IAudioExtractor`, `IVadWorker`, `ITranscriptionWorker`, and the other stage interfaces.
- `CyhFFmpeg.NET` owns the low-level C ABI binding, SafeHandle lifetime, native segment copying, and x64 native runtime packaging. `VoiceFoundry.Workers` consumes its public managed API through `FFmpegAudioExtractor`.
- `VoiceFoundry.App` is the composition root. It will create workers, catalogs, and `VoiceFoundryPipeline`.
- Core must not depend on a database provider, ML package, UI framework, process runner, or network client.

## Core ownership

### Domain models

The following records are shared by workers, orchestration, catalogs, and future application layers:

| Area | Core types |
| --- | --- |
| Input and audio | `SourceMedia`, `AudioArtifact` |
| Speech analysis | `SpeechInterval`, `SpeakerTurn`, `SpeakerMatch` |
| Transcript | `TranscriptSegment`, `WordTiming` |
| Dataset segment | `VoiceSegment`, `QualityAssessment`, `ReviewDecision`, `AuthorizationDecision` |
| Run results | `WorkerResult<T>`, `PipelineStageResult`, `PipelineRunResult`, `ExportedDataset` |
| Configuration | `WorkerArguments` and the typed stage argument records |

These are domain records, not database entities. A storage implementation may map them to its own persistence schema.

### Contracts

Every interface has its own `.cs` file under `VoiceFoundry.Core/Abstractions`.

- Worker contracts isolate each processing stage.
- `IVoiceFoundryPipeline` is the orchestration entry point.
- `ISourceCatalog`, `ISegmentCatalog`, and `IDatasetCatalog` are Core-owned data-management ports because the pipeline and application flow need them independently of storage technology.

## Pipeline data flow

```mermaid
flowchart TD
    Request[PipelineRunRequest] --> Extract[IAudioExtractor]
    Extract --> Separation{Separation enabled?}
    Separation -->|yes| Separate[IVocalSeparator]
    Separation -->|no| VAD[IVadWorker]
    Separate --> VAD
    VAD --> Diarize[IDiarizationWorker]
    Diarize --> Identify[ISpeakerIdentificationWorker]
    Identify --> Transcribe[ITranscriptionWorker]
    Transcribe --> Merge[Coordinator merges transcript and speaker data]
    Merge --> Quality[IQualityWorker]
    Quality --> Review{Review enabled?}
    Review -->|yes| ReviewWorker[IReviewWorker]
    Review -->|no| Export{Export enabled?}
    ReviewWorker --> Export
    Export -->|yes| ExportWorker[IExportWorker]
    Export -->|no| Result[PipelineRunResult]
    ExportWorker --> Result
```

`VoiceFoundryPipeline` supplies the outputs of one stage to the next stage's typed arguments. It stops with a failed or blocked result when a required stage cannot produce a successful output. Disabled optional stages are recorded as skipped rather than silently omitted.

## Data-management flow

The Core catalog ports are intentionally small:

- `ISourceCatalog` registers and retrieves stable source metadata.
- `ISegmentCatalog` stores extracted segments and their review/authorization state.
- `IDatasetCatalog` records exported manifest metadata.

The current `VoiceFoundry.Data` project provides SQLite implementations and keeps database-specific types behind the Core interfaces. Future file or server backends can be added beside `Sqlite` without moving persistence concerns into Core.

## External worker boundary

The stage interfaces allow adapters to wrap external processes or managed libraries. A future process adapter should translate provider arguments into a stable command/input format and translate provider output into Core records. Provider-specific options belong in stage argument records or adapter configuration, not in the coordinator.

## Composition example

The application host will compose the pipeline approximately as follows:

```csharp
var pipeline = new VoiceFoundryPipeline(
    extractor,
    separator,
    vad,
    diarization,
    speakerIdentification,
    transcription,
    quality,
    review,
    export);

var result = await pipeline.RunAsync(request, cancellationToken);
```

Catalog implementations are composed beside the pipeline and are available to source-management, review, and dataset-management workflows. They are not hard-coded into Core.

The current host exposes `--data-smoke <database-path>` to verify source, segment, and dataset catalog persistence without requiring worker adapters.

## Design constraints

1. Keep Core independent of infrastructure and vendor packages.
2. Keep one public interface per source file.
3. Preserve explicit stage status and diagnostics in run results.
4. Keep source, segment, review, authorization, and dataset records stable across worker implementations.
5. Keep third-party package references in the project that owns the boundary; `VoiceFoundry.Data` owns SQLite and `VoiceFoundry.Workers` owns the FFmpeg package.
6. Mark a capability as implemented only after its adapter or persistence path is present and validated.
