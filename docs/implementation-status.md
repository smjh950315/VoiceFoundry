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
| M7 persisted-artifact validation evaluator | Implemented; real-data quality validation pending | `VoiceFoundry.Validation.M7`, versioned manifest/profile/label format, JSON/Markdown reports, and `--m7-evaluate` |
| M8 word-level alignment contract and proportional provider | Implemented; acoustic alignment quality pending | `IWordAlignmentWorker`, `ProportionalWordAlignmentWorker`, `--align-words`, and deterministic fixture |
| M9 rules-based quality provider | Implemented; acoustic measurements and representative-data calibration pending | `RulesQualityWorker`, `--quality-rules`, persisted `QualityAssessment` flags, and deterministic fixture |
| Typed worker contracts | Implemented | `VoiceFoundry.Core/Abstractions` |
| Sequential pipeline coordinator | Implemented | `VoiceFoundry.Core/Pipeline/VoiceFoundryPipeline.cs` |
| Source catalog boundary | Implemented | `ISourceCatalog` and `SqliteSourceCatalog` |
| Segment catalog boundary | Implemented | `ISegmentCatalog` and `SqliteSegmentCatalog` |
| Dataset catalog boundary | Implemented | `IDatasetCatalog` and `SqliteDatasetCatalog` |
| Data persistence | Implemented | SQLite-backed source, segment, dataset, extraction-result, separation-result, VAD-result, diarization-result, speaker-identification-result, and transcription-result catalogs in `VoiceFoundry.Data/Sqlite` |
| Audio extraction adapter | Implemented | `VoiceFoundry.Processing.Extraction.FFmpeg.FFmpegAudioExtractor` uses `FFMpegAdaptor.Native` to write decoded WAV output; x64 runtime assets come from `CyhFFmpeg.NET` |
| Vocal separation adapter | M2b implemented; Python backend infrastructure added | `DemucsVocalSeparator` runs the HT-Demucs ONNX model through `CyhOrtAdapter.Native`; `DemucsPythonVocalSeparator` launches the packaged `Demucs.Python.exe` when App configuration selects `python` |
| VAD adapter | M2 implemented; Python backend infrastructure added | `EnergyVadWorker` provides the explicit `energy` development backend; `SileroVadPythonWorker` launches the packaged `SileroVAD.Python.exe` when App configuration selects `silero_python` |
| Diarization adapter | M4 implemented; quality validation pending | `SingleSpeakerDiarizationWorker` provides the M3 development path; `CommunityOnnxDiarizationWorker` runs the explicit two-model Community-1 ONNX path, while representative speech A/B validation remains pending |
| Speaker identification adapter | M5 implemented; quality validation pending | `EcapaOnnxSpeakerIdentificationWorker` runs the explicit two-input ECAPA ONNX embedding model and compares turns with enrollment audio |
| Transcription/alignment adapter | M6 and M8 implemented; acoustic alignment quality pending | `WhisperOnnxTranscriptionWorker` writes coarse turn-level transcript segments; `ProportionalWordAlignmentWorker` projects text units across those intervals and persists word timings without waveform inspection |
| Quality worker | M9 implemented; calibration pending | `RulesQualityWorker` applies duration, transcript, speaker-match, overlap, SNR-metadata, and word-timing rules; representative-data calibration and waveform-derived quality measurements remain pending |
| Manual review worker | Contract only | `IReviewWorker`; no concrete adapter yet |
| Dataset export worker | Contract only | `IExportWorker`; no concrete adapter yet |
| Application host | M9 implemented; backend selection added | `VoiceFoundry.App` supports cancellation, optional JSON host configuration, `cyh_ort`/`python` separation selection, `energy`/`silero_python` VAD selection, extraction/VAD/separation/M3 diarization/M4 ONNX diarization/M5 ECAPA identification/M6 Whisper transcription/M8 word-alignment/M9 quality-rule paths, and result persistence |
| Management Web Host | M0/M2 implemented; development profile | `VoiceFoundry.Web` provides the dashboard, source upload/catalog, durable pipeline queue, progress/cancellation controls, per-stage reruns based on persisted upstream results, dataset catalog, health/readiness endpoints, shared catalog composition, and production cookie-authentication boundary; the Web profile runs extraction, energy VAD, and development single-speaker diarization |
| Source-management workflow | M2 implemented | Source upload, hashing, registration, source details, and pipeline queue control are available; broader browsing/editing UI is planned |
| Segment review workflow | Contract plus persistence | Core interface and SQLite catalog exist; user-facing workflow is planned |
| Dataset-management workflow | Contract plus persistence | Core interface and SQLite catalog exist; export/authorization host flow is planned |
| Solution project structure | Implemented | Core, Data, native boundaries, provider-specific projects, hosts, the M7 validation library, the M8 alignment provider, and the M9 quality provider are grouped under `01 Core`, `02 Infrastructure`, `03 Processing`, `04 Hosts`, and `05 Validation`; each processing stage has its own solution folder |

## Pipeline-stage indicator

| SoundExtractPipeline stage | .NET merge representation | Current state |
| --- | --- | --- |
| Media/audio extraction | `IAudioExtractor` and `ExtractAudioArguments` | `CyhFFmpeg.NET` adapter configures sample rate, channels, and sample format through `SetAudioFormat` |
| Source separation | `IVocalSeparator`, `SeparateAudioArguments`, and `AudioSeparationRecord` | `DemucsVocalSeparator` uses the explicit `cyh_ort` backend; `DemucsPythonVocalSeparator` invokes the packaged executable selected by App configuration |
| Voice activity detection | `IVadWorker` and `VadArguments` | `EnergyVadWorker` reads normalized WAV audio; `SileroVadPythonWorker` invokes the packaged executable selected by App configuration; both write the same Core interval result |
| Diarization | `IDiarizationWorker`, `DiarizationArguments`, and `SpeakerDiarizationRecord` | M3 assigns `speaker-1` to VAD intervals; M4 runs Community-1 segmentation plus 256-value embedding ONNX models, clusters embeddings, labels overlap, writes JSON, and persists turns |
| Target-speaker identification | `ISpeakerIdentificationWorker`, `SpeakerIdentificationArguments`, and `SpeakerIdentificationRecord` | `EcapaOnnxSpeakerIdentificationWorker` computes enrollment and turn embeddings, compares cosine similarity against an explicit threshold, writes JSON matches, and persists the result |
| Transcription and alignment | `ITranscriptionWorker`, `IWordAlignmentWorker`, and typed arguments | M6 runs explicit Whisper ONNX preprocessing/greedy decoding and persists coarse turn-level text; M8 provides deterministic proportional word timings while acoustic alignment remains pending |
| Quality filtering | `IQualityWorker` and `QualityArguments` | M9 `RulesQualityWorker` attaches deterministic acceptance flags and persists assessed segments; SNR is only evaluated when metadata is already present |
| Manual review | `IReviewWorker` and `ReviewDecision` | Contract only |
| Authorization-aware export | `IExportWorker`, `AuthorizationDecision`, and `ExportArguments` | Contract only |
| Source/segment/dataset cataloging | `ISourceCatalog`, `ISegmentCatalog`, `IDatasetCatalog`, `IAudioExtractionCatalog`, `IAudioSeparationCatalog`, `ISpeechIntervalCatalog`, `ISpeakerTurnCatalog`, `ISpeakerMatchCatalog`, `ITranscriptCatalog` | SQLite persistence implemented; M1/M2/M2b/M3/M4/M5/M6 paths verified |

## What is genuinely runnable today

The current repository can build the managed solution, persist source/segment/dataset/extraction/separation/VAD/diarization/identification/transcription records through SQLite, and run the M1/M2 extraction-to-VAD path, the M2b HT-Demucs separation path, the provider-neutral M3 path, the M4 Community-1 ONNX path, the M5 ECAPA ONNX identification path, the M6 Whisper ONNX transcription path, the M8 proportional word-alignment path, and the M9 rules-based quality path. M2b has been verified against the local `samples/demucs/htdemucs.onnx` model and produces a stereo 44.1 kHz WAV stem. M3 has been verified with the `single_speaker` development backend. M4 has been verified with the two local ONNX model files for model loading, inference, JSON output, and SQLite persistence; its synthetic tone fixture produces zero turns, so representative speech quality and speaker-count accuracy are not yet verified. M5 has been verified with the selected two-input ECAPA model, a synthetic enrollment/turn comparison, JSON output, and SQLite persistence; representative-speaker quality and threshold calibration are not yet verified. M6 has been verified with the supplied Whisper encoder/decoder bundle, tokenizer metadata, synthetic-tone inference, JSON output, and SQLite persistence; the fixture output is not evidence of speech-recognition quality. M7 has been verified with a synthetic evaluator fixture that passes matching artifacts and fails a corrupted speaker-match artifact; real representative audio, labels, and model-quality thresholds are still pending. M8 has a deterministic fixture that proves contiguous word timing persistence and rejects transcript intervals outside the audio duration; it does not prove acoustic alignment quality. M9 has a deterministic fixture that proves accepted/rejected rule flags and rejects intervals outside the input audio; it does not establish calibrated thresholds or waveform-derived SNR. The remaining pipeline stages are not included.

## Next implementation order

1. Assemble authorized representative audio, enrollment recordings, and reference labels in the M7 package layout.
2. Run calibration cases, review metric failures, and create a locked profile version without using locked-test results for tuning.
3. Run the locked-test cases and preserve the report as the M4-M6 quality-validation baseline.
4. Replace or complement M8 proportional timing with a waveform/model-backed acoustic aligner and validate it on representative speech.
5. Calibrate M9 rules and add waveform-derived quality measurements where the required signal analysis is available.
6. Add review and authorization persistence before enabling dataset export in a host.

## Validation baseline

The current solution validation command is:

```powershell
$taskDotnetHome = (Resolve-Path .dotnet).Path
$env:DOTNET_CLI_HOME = $taskDotnetHome
dotnet restore VoiceFoundry.sln --force --no-cache -m:1
dotnet build VoiceFoundry.sln --nologo -m:1 --no-restore
```

Documentation must continue to distinguish a successful library build from a linked, configured, end-to-end processing run.
