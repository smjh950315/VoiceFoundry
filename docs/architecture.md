# VoiceFoundry Architecture

## Purpose

VoiceFoundry is the .NET merge boundary for SoundExtractPipeline. Core owns the stable domain language and orchestration contracts. Infrastructure projects provide implementations for storage and external processing tools. `VoiceFoundry.App` and `VoiceFoundry.Web` compose those implementations through the shared Hosting layer for CLI and management-Web workflows.

The architecture is intentionally dependency-light. A worker may be implemented in C#, C++, or Python behind the typed Core contract; Core does not need to know which provider performs a stage.

## Project dependency rule

```mermaid
flowchart LR
    App[VoiceFoundry.App] --> Hosting[VoiceFoundry.Hosting]
    WorkflowValidation[VoiceFoundry.Validation.Workflow] --> Hosting
    WorkflowValidation --> M7[VoiceFoundry.Validation.M7]
    M7 --> Reports[VoiceFoundry.Validation.Reports]
    WorkflowValidation --> Reports
    Web[VoiceFoundry.Web] --> Hosting
    Web --> Reports
    Hosting --> Application[VoiceFoundry.Application]
    Hosting --> Core[VoiceFoundry.Core]
    Hosting --> Data[VoiceFoundry.Data]
    Hosting --> Processing[03 Processing provider projects]
    Processing --> Shared[VoiceFoundry.Processing.Shared]
    Processing --> Extraction[VoiceFoundry.Processing.Extraction.FFmpeg]
    Processing --> Vad[VoiceFoundry.Processing.Vad.*]
    Processing --> Separation[VoiceFoundry.Processing.Separation.*]
    Processing --> Diarization[VoiceFoundry.Processing.Diarization.*]
    Processing --> Identification[VoiceFoundry.Processing.SpeakerIdentification.*]
    Processing --> Transcription[VoiceFoundry.Processing.Transcription.*]
    Processing --> Alignment[VoiceFoundry.Processing.Alignment.*]
    Processing --> Quality[VoiceFoundry.Processing.Quality.*]
    Extraction --> DecoderFactory[IAudioDecoderFactory]
    Adapter[FFMpegAdaptor.Native] --> DecoderFactory
    Adapter --> Package[CyhFFmpeg.NET package]
    Separation --> OrtAdapter[VoiceFoundry.OrtAdapter]
    CyhBackend[Default CyhOrt implementation] --> OrtAdapter
    CyhBackend --> OrtPackage[CyhOrt.NET package]
    Diarization --> DevDiarization[Single-speaker development worker]
    Diarization --> CommunityDiarization[Community-1 ONNX diarization worker]
    CommunityDiarization --> OrtAdapter
    Identification --> EcapaIdentification[ECAPA ONNX identification worker]
    EcapaIdentification --> OrtAdapter
    Transcription --> WhisperTranscription[Whisper ONNX transcription worker]
    WhisperTranscription --> OrtAdapter
    Alignment --> ProportionalAlignment[Deterministic proportional timing worker]
    Quality --> RulesQuality[Rules-based quality worker]
    Vad --> PythonBackends[Packaged Python .exe backends]
    Separation --> PythonBackends
    PythonBackends --> DemucsPython[Demucs.Python]
    PythonBackends --> SileroPython[SileroVAD.Python]
    Application --> Core
    Data --> Core
    Processing --> Core
    M7 --> Core
```

- `VoiceFoundry.Core` has no project dependency.
- `VoiceFoundry.Data` implements the Core catalog contracts. Its current concrete backend is SQLite. `Microsoft.Data.Sqlite.Core 8.0.8` is an ordinary external NuGet dependency of this boundary; a project-local NuGet directory, when configured, is only a cache.
- Each project under `03 Processing` is a provider-specific stage-adapter boundary. It implements one Core contract and owns the dependencies needed by that provider.
- `VoiceFoundry.Processing.Shared` contains only reusable processing helpers, such as WAV reading, filter banks, and the packaged-Python process boundary. It does not own a stage contract or select a provider.
- `FFMpegAdaptor.Native` is the managed native-library boundary. It owns the `CyhFFmpeg.NET` package reference and translates its provider-specific types into a small audio-decoder API.
- `CyhFFmpeg.NET` owns the low-level C ABI binding, SafeHandle lifetime, native segment copying, continuous audio-reader ownership, and x64 native runtime packaging. The host injects an `IAudioDecoderFactory` into `VoiceFoundry.Processing.Extraction.FFmpeg`. Each extraction owns its decoder and sequential reader. Full-track extraction streams one non-seeking decoder/resampler session to WAV and derives duration from the final written sample count; the legacy segment API remains limited to random-access preview and clipping.
- `VoiceFoundry.OrtAdapter` defines the managed model-session and tensor contracts, role-based provider policy, and readiness probe. Workers request the first model output so auxiliary decoder tensors stay in native memory.
- App and Web use `VoiceFoundry.OrtAdapter.Implementation.Cyh` by default. The configured factory resolves CPU or OpenVINO independently for each model role. `VoiceFoundry.OrtAdapter.Implementation.Microsoft` implements the same session contract. The offline model inspector uses the CyhOrt implementation to read native type names, including types outside the inference contract.
- `VoiceFoundry.Processing.Diarization.SingleSpeaker` contains the provider-neutral development implementation. It assigns one anonymous speaker to each VAD interval so the host and persistence flow can be verified before selecting a real diarization runtime.
- `VoiceFoundry.Processing.Diarization.CommunityOnnx` is the M4 ONNX adapter. It uses `VoiceFoundry.OrtAdapter` for the explicit Community-1 segmentation and embedding models, applies the official Hann-sinc resampling and Kaldi filter-bank preprocessing contracts, clusters normalized embeddings, and maps the result to Core speaker turns. It does not add an ONNX package reference of its own.
- `VoiceFoundry.Processing.SpeakerIdentification.EcapaOnnx` is the M5 speaker-identification adapter. It uses the same `VoiceFoundry.OrtAdapter` boundary and binds graph inputs by order rather than name: Float32 `[batch,frames,80]` features followed by Float32 `[batch]` relative lengths, producing a 192-value embedding. This supports both the documented losfen export (`feats`, `wav_lens`) and the M5-smoke-verified vedk00 export (`features`, `feature_lens`) without weakening the tensor contract. Explicit `turn` scoring preserves the original per-turn behavior, while opt-in `cluster_mean` scoring pools sufficiently long turn embeddings by diarization speaker and emits one calibrated cosine score for that cluster.
- `VoiceFoundry.Processing.Transcription.WhisperOnnx` is the M6 transcription adapter. It owns Whisper's 16 kHz/128-bin Slaney log-mel preprocessing, tokenizer metadata loading, no-timestamp greedy decoding against the non-merged encoder/decoder graphs, batched encoder/decoder execution, resumable content-addressed checkpoints, and coarse mapping of decoded text to diarized turn intervals. Audio is loaded/resampled once per invocation, while checkpoint identity includes every input that can change the decoded result. It uses `VoiceFoundry.OrtAdapter` and does not add another ONNX dependency.
- `VoiceFoundry.Processing.Alignment.Proportional` is the first M8 alignment adapter. It consumes completed M6 `TranscriptSegment` records, tokenizes their text, and projects contiguous `WordTiming` intervals across each existing segment interval. It validates interval bounds and persists the aligned JSON, but deliberately does not inspect audio samples; a waveform/model-backed acoustic aligner remains a later provider.
- `VoiceFoundry.Processing.Quality.Rules` is the first M9 quality adapter. It consumes merged `VoiceSegment` records and attaches deterministic `QualityAssessment` flags for duration, transcript, target-speaker match, overlap, optional SNR metadata, and word-timing rules. It does not claim an SNR measurement when the segment has no precomputed SNR metadata.
- `VoiceFoundry.Processing.Export.Wav` is the M12 dataset adapter. It accepts only explicitly selected segments that currently pass authorization, quality, review, and speaker-match gates; clips source-relative WAV intervals through the dependency-free shared audio boundary; and atomically publishes an immutable manifest/audio package with input, output, and configuration hashes.
- Community-1 model files are deployment inputs, not source dependencies. The host receives both paths explicitly and records the backend/model identity with the persisted diarization result.
- `VoiceFoundry.Hosting` owns shared catalog/application registration used by both `VoiceFoundry.App` and `VoiceFoundry.Web`; executable hosts remain responsible for their transport-specific entry points.
- `VoiceFoundry.Hosting.Pipeline.AvailablePipelineExecutor` is the canonical durable M1-M9 execution spine. It is used by both executable hosts, records exact upstream run IDs, persists stage provenance, supports stage-specific reruns, and stops at the configured automatic maximum. The shipped default is M3 so the application remains runnable without external model assets.
- `PipelineReadinessService` evaluates the effective host profile rather than a hard-coded maximum: database/output checks and only stages required through the configured automatic maximum affect readiness, while optional disabled and manual stages remain visible without making the default profile unhealthy.
- `VoiceFoundry.Validation.M7` is an evaluation boundary around persisted M1-M6 artifacts. It loads a versioned manifest, profile, and reference labels, computes stage metrics, and writes reports without invoking workers, mutating thresholds, or silently rerunning upstream stages.
- `scripts/Run-Community1Reference.ps1` is an offline research/reference boundary around an explicitly supplied official pyannote Community-1 checkout and Python environment. It produces comparable regular and exclusive speaker-turn JSON with artifact/runtime provenance and can capture segmentation/embedding diagnostics. Direct-App-only cache capture/replay plus hash-bound external cluster assignments support controlled intermediate experiments; they are not part of managed Web job snapshots and cannot silently replace the production ONNX provider.
- `VoiceFoundry.Validation.Workflow` owns the offline validation commands and the deterministic M14 regression suite. It obtains production workers through Hosting and overrides selected stages with fixture workers. Alignment, quality, and export checks exercise the registered providers. Numerical checks use Hosting to obtain intermediate provider results and compare them against reference values in Workflow.
- `VoiceFoundry.Application` owns management use cases and read models while depending only on Core contracts.
- `Demucs.Python` and `SileroVAD.Python` are Visual Studio Python projects. Their `build-exe.ps1` scripts package Python dependencies and entrypoints into standalone Windows executables; the corresponding processing provider projects launch those executables without importing Python packages.
- Core must not depend on a database provider, ML package, UI framework, process runner, or network client.

## Core ownership

### Domain models

The following records are shared by workers, orchestration, catalogs, and future application layers:

| Area | Core types |
| --- | --- |
| Input and audio | `SourceMedia`, `AudioArtifact` |
| Speech analysis | `SpeechInterval`, `SpeechDetectionRecord`, `SpeakerTurn`, `SpeakerMatch`, `SpeakerIdentificationRecord` |
| Transcript | `TranscriptSegment`, `WordTiming` |
| Dataset segment | `VoiceSegment`, `QualityAssessment`, `ReviewDecision`, `AuthorizationDecision` |
| Run results | `WorkerResult<T>`, `PipelineStageResult`, `PipelineRunResult`, `AudioExtractionRecord`, `AudioSeparationRecord`, `SpeakerDiarizationRecord`, `ExportedDataset` |
| Configuration | `WorkerArguments` and the typed stage argument records |

These are domain records, not database entities. A storage implementation may map them to its own persistence schema.

### Contracts

Every interface has its own `.cs` file under `VoiceFoundry.Core/Abstractions`.

- Worker contracts isolate each processing stage.
- `ISourceCatalog`, `ISegmentCatalog`, `IDatasetCatalog`, `IAudioExtractionCatalog`, `IAudioSeparationCatalog`, `ISpeechIntervalCatalog`, `ISpeakerTurnCatalog`, `ISpeakerMatchCatalog`, and `ITranscriptCatalog` are Core-owned data-management ports because the pipeline and application flow need them independently of storage technology.

Core deliberately does not own a pipeline coordinator. The sole executable
orchestrator is Hosting's `AvailablePipelineExecutor`; this keeps durable
catalog writes, exact upstream run IDs, stage reruns, configuration, and
provider scopes in one composition layer instead of maintaining a second
dependency-free execution path.

## Pipeline data flow

```mermaid
flowchart TD
    Request[SourceMedia + Hosting profile] --> Extract[IAudioExtractor]
    Extract --> Separation{Separation enabled?}
    Separation -->|yes| Separate[IVocalSeparator]
    Separation -->|no| VAD[IVadWorker]
    Separate --> VAD
    VAD --> Diarize[IDiarizationWorker]
    Diarize --> Identify[ISpeakerIdentificationWorker]
    Identify --> Transcribe[ITranscriptionWorker]
    Transcribe --> Align[IWordAlignmentWorker]
    Align --> Merge[Coordinator merges transcript and speaker data]
    Merge --> Quality[IQualityWorker]
    Quality --> Result[Persisted PipelineRunResult]
    Result --> Management[Application review and authorization]
    Management --> ExportWorker[IExportWorker]
```

`AvailablePipelineExecutor` supplies each persisted output to the next stage's
typed arguments, records its exact `InputRunId`, and stops at the configured
automatic maximum. Review, authorization, enrollment selection, and export are
separate Application workflows over persisted segments; they are not hidden
optional branches inside the processing coordinator.

## Data-management flow

The Core catalog ports are intentionally small:

- `ISourceCatalog` registers and retrieves stable source metadata.
- `ISegmentCatalog` stores extracted segments and their review/authorization state.
- `IDatasetCatalog` records exported manifest metadata.
- `IAudioExtractionCatalog` stores the artifact and completion metadata for a successful extraction run.
- `IAudioSeparationCatalog` stores the selected stem artifact and completion metadata for a successful source-separation run.
- `ISpeechIntervalCatalog` stores the intervals and output artifact for a completed VAD run.
- `ISpeakerTurnCatalog` stores labeled speaker turns and the diarization output artifact for a completed diarization run.
- `ISpeakerMatchCatalog` stores enrollment metadata, target-speaker identity, match scores, and the identification output artifact for a completed speaker-identification run.
- `ITranscriptCatalog` stores model identity, language, coarse transcript segments, and the transcription output artifact for a completed transcription run.

The current `VoiceFoundry.Data` project provides SQLite implementations and keeps database-specific types behind the Core interfaces. The App registers a source before extraction, persists the completed artifact through `SqliteAudioExtractionCatalog`, persists separation output through `SqliteAudioSeparationCatalog`, persists VAD output through `SqliteSpeechIntervalCatalog`, persists speaker turns through `SqliteSpeakerTurnCatalog`, persists speaker matches through `SqliteSpeakerMatchCatalog`, then persists transcription output through `SqliteTranscriptCatalog`. Future file or server backends can be added beside `Sqlite` without moving persistence concerns into Core.

## External worker boundary

The stage interfaces allow adapters to wrap external processes or managed libraries. M2 provides `EnergyVadWorker` as an explicit development backend over normalized WAV audio, and `SileroVadPythonWorker` invokes `SileroVAD.Python.exe` when App configuration selects `silero_python`. M2b provides `DemucsVocalSeparator`, which uses the shared `IOrtSession` contract to run the HT-Demucs ONNX model, and `DemucsPythonVocalSeparator`, which invokes `Demucs.Python.exe` when App configuration selects `python`. Both Python workers exchange command-line arguments and a JSON result, capture process diagnostics, enforce a timeout, and preserve the same Core artifact/interval contracts. M3 provides `SingleSpeakerDiarizationWorker` as a dependency-free contract and persistence probe. M4 provides `CommunityOnnxDiarizationWorker`, which runs overlapping 10-second segmentation windows at a one-second stride, uses the Community-1 segmentation output rather than upstream M2 VAD as its speech-activity boundary, computes one full-window filter bank, selects clean speaker frames with a nearest-neighbor segmentation mask, feeds dynamic-length features to the embedding graph, greedily establishes clusters, refines their normalized centroids, and reconstructs a frame-level global timeline from the overlapping windows and their averaged active-speaker counts. M5 provides `EcapaOnnxSpeakerIdentificationWorker`, which computes mean-normalized 80-bin Fbanks for enrollment and diarized turns, invokes the two-input ECAPA model, and maps cosine similarity to `SpeakerMatch` records. M6 provides `WhisperOnnxTranscriptionWorker`, which consumes the local large-v3-turbo metadata and non-merged encoder/decoder graphs and writes coarse turn-level transcript segments. M4/M5/M6 are integration implementations; their synthetic fixtures do not establish speech-quality accuracy, threshold calibration, or transcription accuracy. Provider-specific options belong in stage argument records or adapter configuration, not in the coordinator.

## Composition example

The managed CLI and Web pipelines use the same Hosting registration to select
workers from the resolved configuration. Web also registers its ONNX readiness
probes, per-job diarization factory, and execution-profile readiness service
before adding management services.

```csharp
var settings = ResolvedVoiceFoundryConfiguration.Resolve(configuration);
services.AddVoiceFoundryPipelineProviders(settings.Pipeline);
services.AddVoiceFoundryManagement(settings);

var executor = serviceProvider.GetRequiredService<AvailablePipelineExecutor>();
var result = await executor.ExecuteAsync(
    source,
    runId,
    reportStageAsync,
    cancellationToken);
```

`AddVoiceFoundryManagement` composes the catalog-backed executor and management
services. Concrete processing providers remain host-selected implementations of
the Core worker contracts. Management jobs capture the resolved M4 backend,
model paths, named execution profile, embedding-distance threshold, speaker-count
bounds, and execution-provider roles with a configuration hash. The executor consumes that snapshot
for M4, and child/rerun jobs inherit it, so later host-setting changes do not
silently rewrite the diarization policy recorded for an existing job.

`VoiceFoundry.App` is the pipeline execution CLI. `ExecutionCommands` handles `--run-pipeline <source-path> <database-path> <output-root> [configuration-path]`, the individual stage commands, and `--export-dataset`. The pipeline command uses the durable executor shared with Web. `VoiceFoundry.Validation.Workflow` handles smoke fixtures, `--inspect-onnx`, and `--m7-evaluate <manifest-path> [report-path]`. Both executables resolve `StageExecution` through `AddVoiceFoundryStandaloneStages`, which uses the same decoder and ONNX factory registrations as the managed pipeline. Web queued diarization and its readiness check apply the saved role settings to the registered ONNX factory through `WithPolicy`. Run Workflow without arguments (or with a workspace path) for the M14 regression suite. Use `--help` on either executable for its commands.

Web uses the shared report contracts to display saved evidence for review. The M7 evaluator writes a report from completed artifacts and a validation manifest. During readiness checks, `M7ReportSummaryReader` reads the configured report and summarizes its diarization metrics. The readiness response presents that summary alongside the runtime provider checks. A missing, invalid, or failed M7 report is advisory.

## Design constraints

1. Keep Core independent of infrastructure and vendor packages.
2. Keep one public interface per source file.
3. Preserve explicit stage status and diagnostics in run results.
4. Keep source, segment, review, authorization, and dataset records stable across worker implementations.
5. Keep third-party package references in the project that owns the boundary; `VoiceFoundry.Data` owns SQLite, `FFMpegAdaptor.Native` owns the FFmpeg package, and each ONNX backend owns its runtime package. M3 adds no package, and M4/M5 reuse the existing ONNX adapter boundary.
6. Mark a capability as implemented only after its adapter or persistence path is present and validated.

## Python backend deployment

The App configuration selects the implementation; it never probes installed Python packages. Direct stage commands retain their flat `SeparationBackend` and `VadBackend` keys. Durable App/Web runs use `VoiceFoundry:Pipeline:Stages:<Stage>:Backend` and register exactly one worker for each selected stage. Python executable paths may be absolute or relative to the JSON configuration file. Samples are provided in `docs/examples/python-backends.json` and `config/voicefoundry.base.json`.

The Python projects expose a stable process contract: input files and options are command-line arguments, successful output is one JSON value on stdout, and diagnostics/errors are sent to stderr with a non-zero exit code. This keeps Python runtime packaging outside Core and allows a future Python backend to implement the same stage contract without adding a .NET package dependency.

## ONNX execution-provider deployment

`VoiceFoundry:Execution:DefaultPreset` selects the deployment-wide ONNX execution preset. `Execution:Roles` may map `Separation`, `DiarizationSegmentation`, `DiarizationEmbedding`, `SpeakerIdentification`, `TranscriptionEncoder`, and `TranscriptionDecoder` independently to reusable objects under `Execution:Presets`. The supported values are `cpu`, or `openvino` with an explicit `Device` of `CPU` or `GPU`. Missing role mappings use the default preset. Unknown presets or provider/device combinations fail during host composition; there is no implicit provider or device fallback.

Deployment-scoped ONNX workers receive the shared `IOnnxSessionFactory`. Readiness uses that factory to create and validate HT-Demucs, both Community-1 graphs, ECAPA, and both Whisper graphs with their resolved model-role profiles. Probe results are cached by model length, modification time, provider, and device. For Web-managed M4 jobs, `VoiceFoundry:Pipeline:Stages:Diarization:ExecutionProfiles` defines an allowlist of named profiles. Each references one common execution preset or maps `Segmentation` and `Embedding` to separate presets; the reserved `deployment` profile reflects the shared role policy. `DefaultExecutionProfile` selects the default. Web keeps a Community-1 readiness probe for each exact model/provider/device tuple, creates and validates both sessions, exposes every profile's status, and rejects an unavailable selected profile before creating a durable job; only the default profile contributes to overall M4 readiness. The job snapshot stores the chosen profile ID and both resolved role settings, and Web creates a dedicated Community-1 session factory from the snapshot. Persisted ONNX stage provenance includes every resolved model-role/provider/device selection, and those selections participate in the configuration hash. The current CyhOrt wrapper establishes which provider-specific session factory was invoked; it does not expose per-node graph placement, so provenance does not claim that every graph node ran on the requested device.

[`docs/examples/onnx-execution-providers.json`](examples/onnx-execution-providers.json) shows an illustrative mixed deployment plus selectable M4 CPU/OpenVINO profiles. Provider choices in that example are configuration examples, not performance recommendations, hardware-availability claims, or model-compatibility claims.
