# VoiceFoundry

VoiceFoundry is the .NET merge version of SoundExtractPipeline. It defines the shared voice-processing data model and provider-neutral stage contracts, with one Hosting-owned durable executor for turning source media into reviewed and exportable voice segments.

The M1-M9 processing and validation slices plus the M11-M14 management slices are implemented: durable processing through rules-based quality, human review and authorization, enrollment selection, idempotent WAV dataset export, configuration-aware readiness, and deterministic workflow regression validation are runnable through shared application services. M8's proportional backend is a timestamp fallback and M9 evaluates supplied segment metadata; representative-audio accuracy, acoustic alignment, and waveform-derived quality remain validation/provider work.

## Current pipeline

The system supports this flow:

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
    -> persisted segment management
    -> manual review and authorization
    -> selected dataset export
```

Each processing stage is represented by a typed worker contract in
`VoiceFoundry.Core`. Hosting's `AvailablePipelineExecutor` is the sole
coordinator: it records status, diagnostics, timestamps, exact upstream run IDs,
and persisted artifacts. Review, authorization, enrollment, and export remain
explicit Application workflows over those persisted results.

## Project layout

```text
VoiceFoundry.Core/
  Models/          Shared pipeline and dataset records
  Abstractions/    Worker, catalog, and provider-readiness interfaces

VoiceFoundry.Data/
  Sqlite/          SQLite-backed source, segment, dataset, and M1-M9 stage catalogs

VoiceFoundry.Hosting/
  Pipeline/        Canonical durable executor, job manager, and readiness service

FFMpegAdaptor.Native/
  NativeAudioDecoder.cs  Managed boundary around CyhFFmpeg.NET

VoiceFoundry.OrtAdapter/
  Shared ONNX tensor, session, and execution-profile contracts
VoiceFoundry.OrtAdapter.Implementation.Cyh/
  Default worker backend using CyhOrt.NET
VoiceFoundry.OrtAdapter.Implementation.Microsoft/
  Microsoft.ML.OnnxRuntime backend

03 Processing/
  Shared/                         Shared WAV, filter-bank, and process helpers
  M01 Extraction/                 One project per extraction provider
  M02 Vad/                        Energy and Silero Python providers
  M02b Separation/                HT-Demucs CyhOrt and Python providers
  M03-M04 Diarization/            Single-speaker and Community-1 ONNX providers
  M05 Speaker Identification/     ECAPA ONNX provider
  M06 Transcription/              Whisper ONNX provider
  M08 Alignment/                  Proportional word-timing provider
  M09 Quality/                    Rules-based quality provider
  M12 Export/                     WAV dataset export provider

The provider projects are named after their stage and provider, for example
`VoiceFoundry.Processing.Vad.Energy` and
`VoiceFoundry.Processing.Vad.SileroPython`. They reference Core contracts and
only the infrastructure or shared processing projects they require.

Demucs.Python/
  Visual Studio Python project and PyInstaller script for the packaged Demucs
  executable.

SileroVAD.Python/
  Visual Studio Python project and PyInstaller script for the packaged Silero
  VAD executable.

VoiceFoundry.App/
  CLI for pipeline execution, individual stages, and dataset export

VoiceFoundry.Validation.Workflow/
  Offline smoke commands, model inspection, M7 evaluation, and M14 workflow regression

VoiceFoundry.Validation.Reports/
  M7 report types shared by the evaluator and the read-only Web report viewer

VoiceFoundry.Validation.M7/
  Versioned manifest/profile/label evaluator for persisted M1-M6 artifacts
```

`VoiceFoundry.Data`, the provider projects under `03 Processing`, and
`VoiceFoundry.App` reference Core. Core does not reference infrastructure or
hosts. `Microsoft.Data.Sqlite` is declared by `VoiceFoundry.Data`; its
`Microsoft.Data.Sqlite.Core 8.0.8` dependency is restored from the configured
external NuGet source. `.dotnet/nuget-packages` is only an ignored project-local
cache when `NUGET_PACKAGES` is set;
`CyhFFmpeg.NET` is declared only by `FFMpegAdaptor.Native`; the ONNX workers use
`VoiceFoundry.OrtAdapter.Implementation.Cyh` with `CyhOrt.NET` 2.0.0 and its
matching ABI 2 native runtime. The offline model inspector reads native metadata through the same CyhOrt backend.
The `CyhOrt.NET` source checkout is
used for API inspection only and is not referenced by this solution.

ONNX execution-provider selection is explicit configuration. Reusable CPU and OpenVINO presets live under `VoiceFoundry:Execution:Presets`; `Execution:Roles` maps separation, both diarization model roles, speaker identification, and the Whisper encoder/decoder independently to those presets. Web-managed M4 jobs may additionally select an allowlisted named profile from `VoiceFoundry:Pipeline:Stages:Diarization:ExecutionProfiles`. The host never silently selects or falls back to another provider. See [`docs/examples/onnx-execution-providers.json`](docs/examples/onnx-execution-providers.json). Persisted ONNX stage provenance includes the resolved role/provider/device selections.

The M1 extraction command is:

```powershell
dotnet run --project VoiceFoundry.App --runtime win-x64 -- --extract-audio <source-media> <output-directory> <database-path>
```

For a self-contained M1 runtime probe, use:

```powershell
dotnet run --project VoiceFoundry.Validation.Workflow -- --extract-smoke .dotnet\smoke\m1.sqlite .dotnet\smoke\m1-workspace
```

For the M2 extraction-to-VAD probe, use:

```powershell
dotnet run --project VoiceFoundry.Validation.Workflow -- --vad-smoke .dotnet\smoke\m2.sqlite .dotnet\smoke\m2-workspace
```

`CyhFFmpeg.NET` supplies the managed binding and x64 native runtime assets. Run or publish the application for `win-x64` so the package's native assets are selected. The requested sample rate, channels, and PCM codec are passed through the `FFMpegAdaptor.Native` boundary.

M2's `energy` backend is an explicit dependency-free development backend that reads normalized PCM/IEEE-float WAV data. `SileroVadPythonWorker` provides the `silero_python` backend by launching the packaged `SileroVAD.Python.exe`; no installed package is selected implicitly.

M2b's `cyh_ort` backend runs the local HT-Demucs ONNX model through `VoiceFoundry.OrtAdapter`. It currently requires the model's 44.1 kHz stereo contract and writes the selected stem as a WAV artifact. The model path is explicit; it is never discovered from installed packages or selected implicitly.

`DemucsPythonVocalSeparator` provides the `python` backend by launching `Demucs.Python.exe`. Build the Python executable in its project directory after installing that project's `requirements.txt` into the chosen Python environment:

```powershell
python -m venv Demucs.Python\.venv
& Demucs.Python\.venv\Scripts\python.exe -m pip install -r Demucs.Python\requirements.txt
& Demucs.Python\build-exe.ps1 -Python (Resolve-Path Demucs.Python\.venv\Scripts\python.exe).Path
python -m venv SileroVAD.Python\.venv
& SileroVAD.Python\.venv\Scripts\python.exe -m pip install -r SileroVAD.Python\requirements.txt
& SileroVAD.Python\build-exe.ps1 -Python (Resolve-Path SileroVAD.Python\.venv\Scripts\python.exe).Path
```

Select the executable paths and backends in App JSON configuration. The ready-to-copy example is [`docs/examples/python-backends.json`](docs/examples/python-backends.json); paths are resolved relative to that configuration file. Both Python projects use command-line arguments and return one JSON result on stdout, so the Workers project does not require Python or third-party Python packages at runtime.

To run M2b against the prepared model:

```powershell
dotnet run --project VoiceFoundry.App --runtime win-x64 -- --separate-audio <source-media> <output-directory> <database-path> <model-path>
```

For a deterministic local model probe:

```powershell
dotnet run --project VoiceFoundry.Validation.Workflow --runtime win-x64 -- --separate-smoke <database-path> <workspace-directory> <model-path>
```

The smoke runner looks for `models/separation/htdemucs/htdemucs.onnx` under the [configured asset root](docs/local-assets.md). See the [local model guide](models/README.md) for download and layout details.

M3 provides a dependency-free one-speaker development backend. It validates the diarization contract, writes speaker turns as JSON, and persists the result in SQLite:

```powershell
dotnet run --project VoiceFoundry.Validation.Workflow -- --diarize-smoke <database-path> <workspace-directory> [config-path]
```

The optional JSON configuration selects the diarization backend/model and speaker-count expectations. For Community-1, a mismatch is recorded as a non-fatal review diagnostic and processing continues with the detected speakers. `single_speaker` is intentionally not a real diarization model.

M4 adds an explicit `community1_onnx` backend for the two-model Community-1 ONNX conversion: `segmentation-community-1.onnx` detects powerset speaker activity and `embedding_model.onnx` produces 256-value speaker embeddings. The adapter converts source audio with the official width-6, 0.99-rolloff Hann-sinc resampling contract, runs overlapping 10-second segmentation windows at a one-second stride, computes each window's full 80-bin Kaldi-compatible filter bank once, selects non-overlapping speaker frames with the segmentation mask, sends the resulting dynamic-length features to the embedding model, clusters the normalized embeddings, and reconstructs one frame-level global timeline using the averaged active-speaker count before it emits overlap labels. Community-1 segmentation owns M4 speech activity; upstream M2 VAD intervals remain persisted pipeline evidence but do not hard-trim M4 output, matching the official pipeline boundary and avoiding irreversible missed speech. The adapter also owns audio normalization, JSON output, and the existing SQLite persistence path. Model files are never discovered implicitly:

```powershell
dotnet run --project VoiceFoundry.App --runtime win-x64 -- --diarize-onnx-audio <source-media> <output-directory> <database-path> <segmentation-model-path> <embedding-model-path>
```

For a deterministic model-contract and persistence probe:

```powershell
dotnet run --project VoiceFoundry.Validation.Workflow --runtime win-x64 -- --diarize-onnx-smoke <database-path> <workspace-directory> <segmentation-model-path> <embedding-model-path>
```

The smoke command uses a synthetic tone, so a successful exit proves model loading, segmentation inference, result serialization, and catalog persistence—not embedding quality or diarization accuracy. Representative speech evaluation with known speaker intervals is still required before treating M4 as quality-validated. The ONNX artifacts are external model assets and should be stored through the repository's model-artifact policy, not ordinary source history.

M5 adds `speechbrain_onnx` speaker identification for compatible SpeechBrain
ECAPA ONNX exports. The documented source is the
[losfen ECAPA ONNX model](https://huggingface.co/losfen/spkrec-ecapa-voxceleb-onnx),
and
[vedk00/ecapa-voxceleb-speaker-embedding-onnx](https://huggingface.co/vedk00/ecapa-voxceleb-speaker-embedding-onnx)
is an M5-smoke-verified alternative. The adapter binds inputs by order rather
than name: a Float32 `[batch,frames,80]` feature tensor followed by a Float32
`[batch]` relative-length tensor, with a 192-value Float32 embedding output. It
computes 16 kHz 80-bin mean-normalized Fbanks, averages normalized enrollment
embeddings, and compares each diarized turn by cosine similarity. The threshold
is explicit and the model path is required:

```powershell
dotnet run --project VoiceFoundry.App --runtime win-x64 -- --identify-onnx-audio <source-media> <output-directory> <database-path> <model-path> <enrollment-audio-wav> <speaker-turns-json> <target-speaker> [config-path]
```

For a deterministic model and persistence probe:

```powershell
dotnet run --project VoiceFoundry.Validation.Workflow --runtime win-x64 -- --identify-onnx-smoke <database-path> <workspace-directory> <model-path>
```

The losfen repository provides `preprocess_config.json` with 16 kHz audio,
400-sample windows, 160-sample hops, 80 mel bins, and sentence-level mean
normalization. The vedk00 package declares the same preprocessing family; only
its `model/ecapa-speaker-v1.onnx` file is needed because VoiceFoundry computes
the filter-bank features itself. That file, SHA-256
`F46380BBAEDDB929FB3A10AB63A4B1877A50E3D1E5FDD55A1B618D5651D3F64E`,
passed the M5 embedding, match, and persistence smoke. The smoke uses the same
synthetic tone for enrollment and target audio, so it validates integration,
not speaker-recognition quality. Representative enrollment/target speech and
threshold calibration remain required. See [the local model guide](models/README.md)
for download locations and the complete compatibility contract.

For direct calibration commands, `SpeakerIdentificationThreshold` in the optional host configuration controls the M5 cosine-similarity decision and must be between `-1` and `1`; `VadThreshold` and `DiarizationEmbeddingDistanceThreshold` similarly control the manual VAD and Community-1 paths. Managed App/Web runs use the corresponding `VoiceFoundry:Pipeline:Stages` settings. These inference thresholds are deliberately separate from the M7 profile's acceptance limits, so calibration can recommend a value without hard-coding it as every user's policy.

M6 adds `whisper_onnx` transcription with the local `whisper-large-v3-turbo` bundle. The adapter uses the bundle's 128-bin, 16 kHz preprocessing metadata, the non-merged `encoder_model.onnx` and `decoder_model.onnx` graphs, the supplied vocabulary/generation JSON, and explicit greedy decoding. A model directory is required; no model is discovered implicitly:

```powershell
dotnet run --project VoiceFoundry.App --runtime win-x64 -- --transcribe-onnx-audio <source-media> <output-directory> <database-path> <model-directory> <speaker-turns-json> [language]
```

For a deterministic model-graph and persistence probe:

```powershell
dotnet run --project VoiceFoundry.Validation.Workflow --runtime win-x64 -- --transcribe-onnx-smoke <database-path> <workspace-directory> <model-directory>
```

M6 returns one coarse transcript segment per supplied speaker turn and persists `TranscriptionRecord`. It loads and resamples the input once, uses the model's Slaney-normalized 128-bin feature contract, and batches encoder and greedy-decoder calls through the models' dynamic batch dimensions. `VoiceFoundry:Pipeline:Stages:Transcription:BatchSize` defaults to `4` and is bounded to `1..16` by the worker. Partial segments are written atomically to a content-addressed checkpoint under the pipeline output root and are reused after cancellation or process interruption only when the audio, turn list, model files, language, token limit, preprocessing/decoder version, and selected encoder/decoder providers still match. A completed final output removes its checkpoint.

For a manually interruptible M6 run, use `scripts/Run-M6Transcription.ps1` with an audio file and the corresponding speaker-turn JSON array. Its default `Hybrid` profile places the encoder on OpenVINO GPU and leaves the token-by-token decoder on CPU. The script writes `m6-run-config.json` and `m6-run-state.json` beside the output, and the checkpoint itself records `completedTurnCount`, `totalTurnCount`, and `updatedAt`. Press Ctrl+C to stop safely, then run the same command again with the same output directory to resume. Use `-StatusOnly` from another invocation to inspect saved progress without starting inference.

```powershell
.\scripts\Run-M6Transcription.ps1 `
  -AudioPath <audio.wav> `
  -SpeakerTurnsPath <diarization.json> `
  -OutputDirectory .\.dotnet\manual-m6
```

The decoder prompt explicitly selects no-timestamp transcription. Permanent and first-step-only suppression lists remain distinct, so EOS is permitted after the first generated token instead of every turn being forced to `MaxTokens`. M6 deliberately leaves `Words` empty: word-level timestamp alignment requires a separate alignment model/algorithm and is not inferred from the coarse turn interval. The smoke fixture validates preprocessing, tokenizer loading, encoder/decoder invocation, JSON output, and SQLite persistence; it does not validate speech recognition quality. Keep the large Whisper files under the model-artifact policy rather than ordinary source history.

M7 evaluates completed M1-M6 runs against user-provided reference labels. It does not rerun processing or change thresholds. Each manifest case explicitly selects `full_diarization` or `target_extraction`, while each label file declares `full_speakers` or `target_speaker` scope. Full-diarization mode scores ordinary VAD and all speakers; target-extraction mode instead scores target-speaker activity from diarization plus speaker-match artifacts, so other speakers are not incorrectly counted as VAD false alarms. The manifest also separates calibration cases from locked-test cases and points to each case's persisted JSON/audio/database artifacts:

```powershell
dotnet run --project VoiceFoundry.Validation.Workflow -- --m7-evaluate <validation-root>\manifest.json [report-path]
```

The evaluator writes a machine-readable report, a Markdown summary, and per-case `metrics.json` files. It checks persistence, strict single-run artifact lineage, VAD speech-timeline precision/recall, collar-aware diarization error rate and speaker count, target-speaker precision/recall, and both boundary-independent and time-constrained transcript CER. Report schema version 3 hashes every evaluated artifact and preserves M4 missed-speech, false-alarm, and speaker-confusion intervals, one-to-one speaker mappings, and aggregated matched/unmatched recognized/reference transcript intervals. Configure `VoiceFoundry:Validation:LatestM7ReportPath` and open the Web host's Validation page to listen to the exact intervals and compare the two text sources. The ready-to-copy structure and snake_case examples are in [`docs/examples/m7-validation`](docs/examples/m7-validation). Use [`scripts/Test-M7Validation.ps1`](scripts/Test-M7Validation.ps1) for a synthetic evaluator-only pass/fail probe; add `-NoBuild` only after building the App. The fixture does not claim model quality.

When M1-M5 and M6 were executed separately, use `scripts/Prepare-M7Case.ps1` to assemble an immutable provisional case directory before evaluation. The script requires explicit artifact paths, rejects an existing output run ID, validates the diarization/transcription count and timestamps, verifies every copied file with SHA-256, updates the selected manifest case, and preserves the previous manifest. Its `assembly.json` records that the bundle is mixed-source calibration evidence rather than proof of one durable end-to-end run.

Use `scripts/Calibrate-M7VadThreshold.ps1` to compare explicit Energy or Silero-Python VAD thresholds against one calibration case. Each candidate gets its own artifacts and M7 report, and the summary recommends a passing or highest-F1 candidate without editing runtime defaults. Treat that recommendation as calibration evidence only: an application may expose a per-user value later, but each submitted job must snapshot the resolved threshold so reruns and provenance remain reproducible.

Use `scripts/Calibrate-M7SpeakerThreshold.ps1` to sweep the persisted ECAPA confidence values for one `calibration` case. It compares the union of selected diarization turns with the reference target-speaker timeline, reports target-activity precision/recall/F1, rejects `locked-test` cases, requires diarization and speaker-match artifacts from the same run directory, and never edits runtime defaults. If no threshold passes both target-activity limits, treat the result as evidence that clustering/enrollment/scoring must improve rather than forcing a threshold.

Use `scripts/Run-Community1Reference.ps1` to generate an official pyannote Community-1 comparison for M4 quality work. This is an explicit offline reference boundary, not a runtime backend: provide a Python 3.10+ executable with `pyannote.audio` 4.x, a complete local checkout of the gated official pipeline containing `config.yaml`, the input audio, and an output directory. The runner forces Hugging Face and Transformers offline modes, disables optional pyannote metrics, refuses the project's converted-ONNX-only directory, records audio and pipeline hashes plus package/device provenance, and emits VoiceFoundry-compatible regular and exclusive diarization JSON. It never downloads assets or changes the production M4 selection.

```powershell
.\scripts\Run-Community1Reference.ps1 `
  -PythonExecutablePath D:\portable\pyannote\python.exe `
  -PipelineDirectory D:\models\pyannote-speaker-diarization-community-1 `
  -AudioPath D:\cases\meeting.wav `
  -OutputDirectory D:\cases\meeting-community1-reference `
  -Device cpu `
  -TrustPipelineCheckpoints
```

`-TrustPipelineCheckpoints` opts this one process into legacy pickle-backed loading for the explicitly supplied local pipeline, which current PyTorch requires for the official Community-1 checkpoints. Use it only for assets obtained from the trusted official repository. The reference runner loads audio into a waveform with `soundfile`, avoiding a deployment dependency on TorchCodec-compatible full-shared FFmpeg DLLs, and records both choices in provenance.

For intermediate M4 research, add `-DiagnosticsPath <file.npz>` to the official reference command and configure the direct App command with `DiarizationWriteEmbeddingCachePath`. The resulting files can be compared with `scripts/Compare-Community1Intermediates.ps1`; `DiarizationReplayEmbeddingCachePath` then replays the exact cached segmentation/embedding boundary without ONNX inference. `scripts/Replay-Community1Clustering.ps1` applies the official AHC/VBx implementation to that cache and writes a cache-hash-bound assignment file that the direct App command can consume through `DiarizationClusterAssignmentsPath`. Capture and replay are mutually exclusive, assignments require an explicit replay cache, and these diagnostic settings are deliberately excluded from managed App/Web job snapshots. They are research controls, not an alternate production backend.

After producing schema-v3 M7 reports for two or more transcription variants, use `scripts/Compare-M7TranscriptionReports.ps1` for model/configuration selection. It compares only `calibration` cases, requires the validation set/profile and all non-transcription artifact hashes to match, ranks time-constrained CER before boundary-independent CER and empty-transcript rate, and records that locked-test cases were not used for selection. Run the selected variant once on the locked-test split only after the choice is frozen.

M8 adds a separate word-level timestamp boundary over completed M6 transcript segments. The proportional backend tokenizes each segment and assigns contiguous timing across its existing coarse interval, then persists the aligned JSON without changing the M6 transcript record:

```powershell
dotnet run --project VoiceFoundry.App -- --align-words <audio-path> <transcription-json> <output-path>
```

This backend validates audio and transcript intervals but does not inspect the waveform, so it is useful for establishing the contract and downstream data shape—not for measuring acoustic alignment accuracy. Use [`scripts/Test-M8Alignment.ps1`](scripts/Test-M8Alignment.ps1) for the deterministic contract and validation-error probe.

M9 adds deterministic rules-based quality evaluation over merged `VoiceSegment` records. It checks duration bounds, transcript presence, target-speaker match, segment overlap, optional SNR metadata, and word-timing validity, then persists `QualityAssessment` flags:

```powershell
dotnet run --project VoiceFoundry.App -- --quality-rules <audio-path> <segments-json> <output-path>
```

The rules provider does not invent acoustic measurements: when a minimum SNR is requested but no SNR is present, it reports `snr_unavailable`. Use [`scripts/Test-M9QualityRules.ps1`](scripts/Test-M9QualityRules.ps1) for accepted/rejected segments and invalid-interval coverage.

For a durable configured run, use the same executor as the management Web host:

```powershell
dotnet run --project VoiceFoundry.App -- --run-pipeline <source-path> <database-path> <output-root> [configuration-path]
```

The default configuration stops automatically after M3. Raising `VoiceFoundry:Pipeline:MaximumAutomaticStage` enables later configured stages; M5-M9 require explicit ECAPA model, enrollment audio, target-speaker, and Whisper model settings. Each stage record stores its exact upstream run ID and backend/model/configuration/input/output provenance.

M11 adds the durable human-decision boundary. The management host exposes a separate segment catalog with server-side filtering, allowlisted sorting, paging, exact-interval WAV preview, audited review and authorization decisions, and enrollment selection. Enrollment eligibility is evaluated from the current persisted segment and requires authorization, accepted quality, approved review, and a target-speaker match; changing a gate clears an existing enrollment selection.

M12 adds authorized dataset export. The `wav.dataset` provider exports only explicitly selected segments that still pass all four gates, clips only their stored intervals, writes per-artifact and manifest hashes, records run/requester/configuration/input provenance, uses an atomic staging directory, and reuses an existing byte-identical package on retry. Run the focused probe in VoiceFoundry.Validation.Workflow with `--export-smoke <database-path> <workspace-directory>`, or export current catalog selections with `--export-dataset <database-path> <output-root> <dataset-name>`.

M13 makes Web readiness configuration-aware. `/health/live` reports only process liveness; `/health/ready` verifies the database, output roots, every provider required through `MaximumAutomaticStage`, and the configured model/executable/enrollment files. For ONNX stages it also creates sessions through the selected CPU/OpenVINO profile and validates the HT-Demucs, Community-1 segmentation/embedding, ECAPA, and Whisper encoder/decoder graph contracts. Every selectable Web M4 profile is preflighted with its exact two role/provider/device settings and shown as ready or unavailable; the default profile alone determines M4 stage readiness. Session checks are cached by model length/modification time/provider/device. The `/Readiness` page displays required, optional, and manual stages separately, so an intentionally minimal M3 profile stays ready while an incomplete or EP-incompatible later profile returns HTTP 503 with the exact failing stage and model role. It separately displays the resolved M4 backend, threshold, speaker bounds, provider/device roles, and an optional representative M7 report; M7 failure does not masquerade as a runtime-readiness failure. Configure `VoiceFoundry:Validation:LatestM7ReportPath` with a completed report when that status should be exposed.

When the Web host is configured for `community1_onnx`, the source-details page lets the operator choose an allowlisted, preflighted M4 execution profile and override the embedding-distance threshold and optional speaker-count expectations for the next queued job. Speaker-count expectations are advisory: mismatches remain visible in the completed stage diagnostics but do not terminate the pipeline. Unavailable execution profiles are disabled, and the queue repeats the selected-profile check before writing a durable job. Backend, model paths, profile ID, resolved execution providers, values, and a configuration hash are persisted as an immutable job snapshot and shown on job details. Stage reruns and next-stage jobs inherit the parent snapshot. Web composition creates Community-1 sessions from that snapshot at execution time, so a CPU or OpenVINO choice changes the actual sessions rather than only their label. Missing providers/devices fail explicitly; there is no fallback.

M14 adds a deterministic workflow regression executable. It runs the durable M1-M9 executor with fixture workers, verifies exact-stage rerun lineage, exercises review/authorization/enrollment gates and idempotent export, and checks failure and cancellation do not persist partial stage output. Run it with [`scripts/Test-M14Workflow.ps1`](scripts/Test-M14Workflow.ps1). This repository-level probe validates orchestration and persistence behavior; it does not replace representative-audio model evaluation.

## Build

Use the solution build with serialized project execution and an absolute project-local NuGet home:

```powershell
$taskDotnetHome = (Resolve-Path .dotnet).Path
$env:DOTNET_CLI_HOME = $taskDotnetHome
dotnet restore VoiceFoundry.sln --force --no-cache -m:1
dotnet build VoiceFoundry.sln --nologo -m:1 --no-restore
```

The solution targets .NET 8. The `dotnet` CLI uses the latest installed SDK unless a parent directory specifies an SDK policy in `global.json`. CI installs a .NET 10 SDK. The solution builds the Core, Data, `FFMpegAdaptor.Native`, Workers, App, Web, and validation projects. The companion C++ wrapper sources remain under `FFmpegWrapper.Native`; the managed solution consumes their packaged `CyhFFmpeg.NET` API through the adapter project.

To verify the SQLite data-management path:

```powershell
$taskDotnetHome = (Resolve-Path .dotnet).Path
$env:DOTNET_CLI_HOME = $taskDotnetHome
dotnet run --project VoiceFoundry.Validation.Workflow --no-restore -- --data-smoke .dotnet\smoke\catalog.sqlite
```

To run the milestone smoke tests, use the project-local PowerShell runner. It
builds the solution once, then runs M0 through M6 (including M2b) in order:

```powershell
.\scripts\Test-VoiceFoundry.ps1 -Restore
```

Run one milestone without rebuilding, for example:

```powershell
.\scripts\Test-VoiceFoundry.ps1 -Milestone M4 -NoBuild
```

The runner uses `models/` under the [asset root](docs/local-assets.md).
Set `VOICEFOUNDRY_ASSETS_ROOT` or use `config/local/assets-root.txt` for
external storage. Without either setting it uses the repository root. Any model path can
be overridden explicitly with `-M2bModelPath`, `-M4SegmentationModelPath`,
`-M4EmbeddingModelPath`, `-M5ModelPath`, or `-M6ModelDirectory`. Verified ECAPA
sources and hashes are listed in [the local model guide](models/README.md):

```powershell
.\scripts\Test-VoiceFoundry.ps1 -Milestone M5 -NoBuild -M5ModelPath <two-input-ecapa-model.onnx>
```

The scripts write databases, JSON results, and generated audio below
`.dotnet\milestones`. M2b and M4-M6 require the model files already
present under `models`; these smoke tests prove loading, inference, output,
and persistence, not representative speech quality. M7 is intentionally
separate because its audio, labels, and completed run artifacts are supplied
by the user; invoke it explicitly with `-Milestone M7 -M7ManifestPath <manifest>`.
M8 and M9 are included in `All` and run their deterministic alignment and quality fixtures.
The model-free M0-M3 checks, M7-M9 semantic fixtures, M14 durable-workflow
regression, and full solution build also run in `.github/workflows/validation.yml`.

## Documentation

- [Configuration reference](docs/configuration.md) lists every Web/durable-pipeline setting, precedence and path rules, backend/provider choices, production secrets, readiness checks, and copyable development and complete-Quality examples.
- [Architecture](docs/architecture.md) describes ownership, dependencies, data flow, and extension boundaries.
- [Implementation status](docs/implementation-status.md) distinguishes implemented contracts from planned adapters and application features.
- [Representative validation handoff](docs/representative-validation-handoff.md) lists the external assets, commands, evidence, and acceptance boundary for the remaining real-data work.

## Relationship to SoundExtractPipeline

The merge keeps the original pipeline scope: extraction, separation, VAD, diarization, speaker identification, transcription/alignment, quality filtering, review, authorization-aware dataset preparation, cataloging, and export. This repository should only claim a capability when the corresponding .NET implementation or adapter exists; the status document is the source of truth for that distinction.
