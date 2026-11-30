# Implementation Status

This document is the implementation indicator for the .NET SoundExtractPipeline merge. It describes the current checkout, not the desired end state.

## Status meanings

- **Implemented**: source code exists in this repository and is covered by the current build boundary.
- **Contract only**: the stable Core interface or model exists, but no concrete adapter or persistence implementation is present.
- **Planned**: the capability is part of the merge scope but has no current implementation in this repository.

## Project status

| Capability | Status | Current evidence |
| --- | --- | --- |
| Shared source/audio/segment/dataset models | Implemented | `VoiceFoundry.Core/Models` |
| M1 extraction-run model and catalog contract | Implemented | `AudioExtractionRecord` and `IAudioExtractionCatalog` |
| M2 VAD result model and catalog contract | Implemented | `SpeechDetectionRecord` and `ISpeechIntervalCatalog` |
| M2b separation result model and catalog contract | Implemented | `AudioSeparationRecord` and `IAudioSeparationCatalog` |
| M3 diarization result model and catalog contract | Implemented | `SpeakerDiarizationRecord` and `ISpeakerTurnCatalog` |
| M5 speaker-identification result model and catalog contract | Implemented | `SpeakerIdentificationRecord` and `ISpeakerMatchCatalog` |
| M6 transcription result model and catalog contract | Implemented | `TranscriptionRecord` and `ITranscriptCatalog` |
| M7 persisted-artifact validation evaluator | Implemented; real-data quality validation pending | `VoiceFoundry.Validation.M7`, explicit full-diarization/target-extraction modes, label-scope checks, strict single-run artifact lineage and hashes, collar-aware speaker-time DER with one-to-one mapping, boundary-independent plus time-constrained CER, JSON/Markdown reports, M4 error decomposition, listenable transcript comparisons, and `--m7-evaluate` |
| M8 word-level alignment contract, catalog, and proportional provider | Implemented; acoustic alignment quality pending | `IWordAlignmentWorker`, `IWordAlignmentCatalog`, `SqliteWordAlignmentCatalog`, proportional provider, and deterministic fixture |
| M9 rules-based quality provider and catalog | Implemented; acoustic measurements and representative-data calibration pending | `RulesQualityWorker`, `IQualityAssessmentCatalog`, `SqliteQualityAssessmentCatalog`, persisted flags, and deterministic fixture |
| M14 workflow regression validation | Implemented | `VoiceFoundry.Validation.Workflow` and `scripts/Test-M14Workflow.ps1` cover M1-M9 orchestration, exact reruns, review/authorization/enrollment, export retry, failure, and cancellation |
| Typed worker contracts | Implemented | `VoiceFoundry.Core/Abstractions` |
| Canonical durable pipeline executor | Implemented through quality | `VoiceFoundry.Hosting/Pipeline/AvailablePipelineExecutor.cs` is the only coordinator used by App and Web; Core contains stage contracts and domain records but no competing orchestration implementation |
| Source catalog boundary | Implemented | `ISourceCatalog` and `SqliteSourceCatalog` |
| Segment catalog boundary | Implemented | `ISegmentCatalog` and `SqliteSegmentCatalog` |
| Dataset catalog boundary | Implemented | `IDatasetCatalog` and `SqliteDatasetCatalog` |
| Data persistence | Implemented through quality | SQLite-backed source, segment, dataset, extraction, separation, VAD, diarization, speaker-identification, transcription, alignment, and quality catalogs in `VoiceFoundry.Data/Sqlite`; stage records include exact upstream run IDs and provenance |
| Audio extraction adapter | Implemented | `VoiceFoundry.Processing.Extraction.FFmpeg.FFmpegAudioExtractor` uses the CyhFFmpeg.NET 1.1 continuous reader through `FFMpegAdaptor.Native`, streams bounded buffers to WAV without intermediate seeks, and derives duration from the final written sample count; x64 runtime assets come from `CyhFFmpeg.NET` |
| ONNX execution-provider selection | First production design implemented | Typed CPU/OpenVINO policy, CPU default, explicit OpenVINO CPU/GPU devices, per-model-role overrides, shared App/Web session factory, all six model roles covered by cached graph-contract readiness, Web M4 per-profile preflight and queue gating, and persisted provider provenance are implemented; optional OpenVINO deployment packaging remains separate work |
| Vocal separation adapter | M2b implemented; Python backend infrastructure added | `DemucsVocalSeparator` runs the HT-Demucs ONNX model through `VoiceFoundry.OrtAdapter`; `DemucsPythonVocalSeparator` launches the packaged `Demucs.Python.exe` when App configuration selects `python` |
| VAD adapter | M2 implemented; Python backend infrastructure added | `EnergyVadWorker` provides the explicit `energy` development backend; `SileroVadPythonWorker` launches the packaged `SileroVAD.Python.exe` when App configuration selects `silero_python` |
| Diarization adapter | M4 implemented; quality gate not yet met | `SingleSpeakerDiarizationWorker` provides the M3 development path; `CommunityOnnxDiarizationWorker` runs the explicit two-model Community-1 ONNX path with overlap-add reconstruction, full-window masked feature embeddings, and refined clusters. Matching both the official Hann-sinc resampling and Kaldi filter-bank contracts raised intermediate speaker-count parity to `1.0000`, matched all `1642/1642` selected tracks, raised mean embedding cosine from `0.8793` to `0.9790`, and reduced calibration DER from `0.3341` to `0.2788` at distance `0.60`. A calibration-only sweep reached `0.2501` at `0.565..0.5775`, still narrowly above the `0.25` gate; no runtime default was changed |
| Official Community-1 reference | Tooling and intermediate comparison completed | `Run-Community1Reference.ps1` invokes an explicitly selected local pyannote.audio 4.x environment and complete official pipeline in forced-offline mode, emits regular/exclusive VoiceFoundry speaker turns, and can capture segmentation/embedding diagnostics. Cache/replay tools compare the ONNX intermediates and run official AHC/VBx without rerunning inference. On the current calibration case the official pipeline reached DER `0.2798` with 7/11 speakers; official VBx applied to the earlier linear-resampled ONNX embeddings reached only `0.4210` with 5/11 speakers, so that experiment did not justify replacing the runtime clusterer. Gated model assets remain local deployment inputs and are not stored in Git |
| Transcription model A/B selection | Tooling implemented; representative comparison pending | M7 report schema v3 supplies boundary-independent and time-constrained CER; `Compare-M7TranscriptionReports.ps1` ranks calibration-only variants and requires identical upstream artifact hashes so locked-test data and pipeline drift cannot influence model selection |
| Speaker identification adapter | M5 implemented; quality gate not yet met | `EcapaOnnxSpeakerIdentificationWorker` runs the ordered two-input ECAPA ONNX contract and supports explicit per-turn or duration-filtered cluster-mean scoring; `Calibrate-M7SpeakerThreshold.ps1` performs calibration-only target-activity threshold sweeps without changing runtime defaults. The current representative turn-scored run has no threshold that meets both target-activity limits, so the new cluster mode still requires a coherent representative A/B run |
| Transcription/alignment adapter | M6 and M8 implemented; representative accuracy pending | `WhisperOnnxTranscriptionWorker` writes coarse turn-level transcript segments with corrected Slaney preprocessing, no-timestamp/EOS decoding, batched encoder/decoder calls, and cancellation-safe resumable checkpoints; `ProportionalWordAlignmentWorker` projects text units across those intervals and persists word timings without waveform inspection |
| Quality worker | M9 implemented; calibration pending | `RulesQualityWorker` applies duration, transcript, speaker-match, overlap, SNR-metadata, and word-timing rules; representative-data calibration and waveform-derived quality measurements remain pending |
| Manual review | Management workflow implemented | Separate segment catalog, exact-interval preview, audited review decisions, authorization decisions, and enrollment gating are implemented; the optional batch `IReviewWorker` remains a contract |
| Dataset export worker | M12 implemented | `WavDatasetExportWorker` enforces selection plus authorization/quality/review/speaker gates and creates atomic idempotent WAV packages with hashes and provenance |
| Application host | Durable M1-M9 execution implemented | `--run-pipeline` uses the same configured executor as Web; existing stage-specific commands remain available |
| Management Web Host | M13 implemented; default profile stops at M3 | Full processing/review/export management is present; stage-aware readiness checks database/output/provider/model configuration and returns 503 for incomplete required stages. Runtime readiness, cached ready/unavailable status for every selectable named M4 execution profile, the resolved default configuration, and optional representative M7 quality status are displayed separately; the Validation page plays exact M4/M6 review intervals and compares recognized/reference text from report schema v3 |
| Source-management workflow | M2 implemented | Source upload, hashing, registration, source details, and pipeline queue control are available. Community-1 jobs accept a preflighted named CPU/OpenVINO execution profile plus per-job threshold/speaker bounds, reject unavailable profiles before persistence, construct sessions from the immutable snapshot, and persist backend/model/provider/configuration provenance; broader browsing/editing UI is planned |
| Segment review workflow | M11 implemented | Server-side filtered/sorted/paged catalog, exact-interval WAV preview, review/authorization forms, and eligibility-gated enrollment selection |
| Dataset-management workflow | M12 implemented | Web and CLI export selected eligible segments, persist manifests in SQLite, and safely reuse identical requests |
| Solution project structure | Implemented | Core, Data, native boundaries, provider-specific projects, hosts, M7 and M14 validation executables, the M8 alignment provider, and the M9 quality provider are grouped under `01 Core`, `02 Infrastructure`, `03 Processing`, `04 Hosts`, and `05 Validation`; each processing stage has its own solution folder |

## Pipeline-stage indicator

| SoundExtractPipeline stage | .NET merge representation | Current state |
| --- | --- | --- |
| Media/audio extraction | `IAudioExtractor` and `ExtractAudioArguments` | `CyhFFmpeg.NET` adapter configures sample rate, channels, and sample format through `SetAudioFormat` |
| Source separation | `IVocalSeparator`, `SeparateAudioArguments`, and `AudioSeparationRecord` | `DemucsVocalSeparator` uses the explicit `cyh_ort` backend; `DemucsPythonVocalSeparator` invokes the packaged executable selected by App configuration |
| Voice activity detection | `IVadWorker` and `VadArguments` | `EnergyVadWorker` reads normalized WAV audio; `SileroVadPythonWorker` invokes the packaged executable selected by App configuration; both write the same Core interval result |
| Diarization | `IDiarizationWorker`, `DiarizationArguments`, and `SpeakerDiarizationRecord` | M3 assigns `speaker-1` to VAD intervals; M4 runs Community-1 segmentation plus 256-value embedding ONNX models, clusters embeddings, labels overlap, writes JSON, and persists turns |
| Target-speaker identification | `ISpeakerIdentificationWorker`, `SpeakerIdentificationArguments`, and `SpeakerIdentificationRecord` | `EcapaOnnxSpeakerIdentificationWorker` computes enrollment and turn embeddings, compares cosine similarity against an explicit threshold, writes JSON matches, and persists the result |
| Transcription and alignment | `ITranscriptionWorker`, `IWordAlignmentWorker`, and typed arguments | M6 runs explicit Whisper ONNX preprocessing/greedy decoding and persists coarse turn-level text; M8 provides deterministic proportional word timings while acoustic alignment remains pending |
| Quality filtering | `IQualityWorker` and `QualityArguments` | The shared executor skips diarized turns below the dataset minimum (default 1 second) before M5/M6, preserves original turns and overlap evidence, and persists empty results when none remain. M9 `RulesQualityWorker` attaches deterministic acceptance flags and persists assessed segments; SNR is only evaluated when metadata is already present |
| Manual review | `ReviewDecision`, `AuthorizationDecision`, `EnrollmentDecision`, and `ISegmentManagementService` | Durable human decisions are implemented in the management workflow; enrollment requires all four gates and is cleared when a gate changes |
| Authorization-aware export | `WavDatasetExportWorker`, `DatasetExportService`, and `ExportedDataset` provenance | Atomic WAV package and JSON manifest implemented; bypassing authorization/review gates is rejected |
| Source/segment/dataset cataloging | Stage-specific catalog contracts through `IQualityAssessmentCatalog` | SQLite persistence implemented through M9; accepted/rejected quality-evaluated segments are materialized in the segment catalog |

## What is genuinely runnable today

The current repository builds the managed solution and has one durable executor shared by the CLI and Web hosts for extraction, optional separation, VAD, diarization, target-speaker identification, transcription, proportional alignment, and rules-based quality evaluation. Every persisted stage records its exact input run and backend/model/configuration/input/output provenance; ONNX-backed stages additionally record each resolved model-role/provider/device selection. CPU is the deployment default, while explicit per-role OpenVINO CPU/GPU overrides use the same factory in App, Web, workers, and readiness. M8 and M9 have first-class SQLite catalogs, and quality-evaluated segments are persisted for downstream review. The default no-model Web profile still stops at M3. A configured full run through M9 requires the selected separation/diarization models when enabled, an ECAPA model plus enrollment audio and target speaker, and a Whisper model directory.

The isolated provider evidence remains: M2b produced a stereo 44.1 kHz WAV stem with the local HT-Demucs model; M3 passed with `single_speaker`; M4-M6 loaded their supplied models and persisted synthetic-fixture output; M7 passed matching artifacts and rejected corrupted speaker-match data; M8 proved contiguous projected word timings and invalid-interval rejection; M9 proved rule flags and invalid-interval rejection. M14 also exercises the full durable M1-M9 orchestration path, exact reruns, human gates, export, failure, cancellation, process-restart recovery of orphaned running jobs, and required-provider readiness gating with deterministic workers. ONNX readiness validates HT-Demucs, Community-1 segmentation and embedding, ECAPA, and Whisper encoder and decoder graph contracts through each role's configured execution provider instead of relying on file presence alone. These synthetic checks do not establish representative speech, speaker, transcription, acoustic-alignment, or quality-threshold accuracy. A real configured M1-M9 run is still required once authorized representative models and enrollment assets are supplied.

## Remaining validation order

1. Replace the remaining greedy cosine clustering with the official PLDA transform and VBx behavior, then rerun the retained M4 comparison.
2. Add at least one independent representative case before changing the deployment-wide embedding-distance default; `0.60` currently wins the masked-feature calibration case over `0.50` but is not locked-test evidence.
3. Run coherent M5 calibration A/B cases for `turn` and `cluster_mean`, including the intended enrollment set, then sweep the speaker threshold without changing runtime defaults prematurely.
4. Produce schema-v3 M7 reports for each M6 model/configuration candidate, select with `Compare-M7TranscriptionReports.ps1`, and freeze that choice before looking at locked-test metrics.
5. Run the selected shared executor configuration through M9 on locked-test cases and preserve the report and artifact hashes. Add target-speaker VAD only if the failure decomposition shows that post-diarization target extraction still cannot meet the activity gates.
6. Replace or complement proportional timing with an acoustic aligner, then calibrate quality rules or waveform-derived measurements against representative audio.

The required private inputs, run order, retained evidence, and claim boundary are specified in [`representative-validation-handoff.md`](representative-validation-handoff.md).

## Validation baseline

The current solution validation command is:

```powershell
$taskDotnetHome = (Resolve-Path .dotnet).Path
$env:DOTNET_CLI_HOME = $taskDotnetHome
dotnet restore VoiceFoundry.sln --force --no-cache -m:1
dotnet build VoiceFoundry.sln --nologo -m:1 --no-restore
```

Documentation must continue to distinguish a successful library build from a linked, configured, end-to-end processing run.
