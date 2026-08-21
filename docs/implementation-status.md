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
| Typed worker contracts | Implemented | `VoiceFoundry.Core/Abstractions` |
| Sequential pipeline coordinator | Implemented | `VoiceFoundry.Core/Pipeline/VoiceFoundryPipeline.cs` |
| Source catalog boundary | Implemented | `ISourceCatalog` and `SqliteSourceCatalog` |
| Segment catalog boundary | Implemented | `ISegmentCatalog` and `SqliteSegmentCatalog` |
| Dataset catalog boundary | Implemented | `IDatasetCatalog` and `SqliteDatasetCatalog` |
| Data persistence | Implemented | SQLite-backed source, segment, dataset, extraction-result, separation-result, and VAD-result catalogs in `VoiceFoundry.Data/Sqlite` |
| Audio extraction adapter | Implemented | `VoiceFoundry.Workers.FFmpeg.FFmpegAudioExtractor` uses `FFMpegAdaptor.Native` to write decoded WAV output; x64 runtime assets come from `CyhFFmpeg.NET` |
| Vocal separation adapter | M2b implemented | `DemucsVocalSeparator` runs the HT-Demucs ONNX model through `CyhOrtAdapter.Native` and writes the selected stem as a WAV artifact |
| VAD adapter | M2 implemented | `EnergyVadWorker` provides the explicit `energy` development backend; Silero remains unimplemented |
| Diarization adapter | Contract only | `IDiarizationWorker`; no concrete adapter yet |
| Speaker identification adapter | Contract only | `ISpeakerIdentificationWorker`; no concrete adapter yet |
| Transcription/alignment adapter | Contract only | `ITranscriptionWorker`; no concrete adapter yet |
| Quality worker | Contract only | `IQualityWorker`; no concrete adapter yet |
| Manual review worker | Contract only | `IReviewWorker`; no concrete adapter yet |
| Dataset export worker | Contract only | `IExportWorker`; no concrete adapter yet |
| Application host | M2b implemented | `VoiceFoundry.App` registers sources, runs extraction, separation, and VAD, persists results, and exposes M1/M2/M2b commands |
| Source-management workflow | M2 implemented | Source registration is part of the extraction/VAD commands; broader browsing/editing UI is planned |
| Segment review workflow | Contract plus persistence | Core interface and SQLite catalog exist; user-facing workflow is planned |
| Dataset-management workflow | Contract plus persistence | Core interface and SQLite catalog exist; export/authorization host flow is planned |
| Solution project structure | Implemented | Core, Data, `FFMpegAdaptor.Native`, Workers, and App are grouped in solution folders |

## Pipeline-stage indicator

| SoundExtractPipeline stage | .NET merge representation | Current state |
| --- | --- | --- |
| Media/audio extraction | `IAudioExtractor` and `ExtractAudioArguments` | `CyhFFmpeg.NET` adapter configures sample rate, channels, and sample format through `SetAudioFormat` |
| Source separation | `IVocalSeparator`, `SeparateAudioArguments`, and `AudioSeparationRecord` | `DemucsVocalSeparator` uses the explicit `cyh_ort` backend, `htdemucs` model, and 44.1 kHz stereo ONNX tensor contract |
| Voice activity detection | `IVadWorker` and `VadArguments` | `EnergyVadWorker` reads normalized WAV audio, detects RMS-energy intervals, writes JSON, and persists `SpeechDetectionRecord` |
| Diarization | `IDiarizationWorker` and `DiarizationArguments` | Contract only |
| Target-speaker identification | `ISpeakerIdentificationWorker` and `SpeakerIdentificationArguments` | Contract only |
| Transcription and alignment | `ITranscriptionWorker` and `TranscriptionArguments` | Contract only |
| Quality filtering | `IQualityWorker` and `QualityArguments` | Contract only |
| Manual review | `IReviewWorker` and `ReviewDecision` | Contract only |
| Authorization-aware export | `IExportWorker`, `AuthorizationDecision`, and `ExportArguments` | Contract only |
| Source/segment/dataset cataloging | `ISourceCatalog`, `ISegmentCatalog`, `IDatasetCatalog`, `IAudioExtractionCatalog`, `IAudioSeparationCatalog`, `ISpeechIntervalCatalog` | SQLite persistence implemented; M1/M2/M2b paths verified |

## What is genuinely runnable today

The current repository can build the managed solution, persist source/segment/dataset/extraction/separation/VAD records through SQLite, and run the M1/M2 extraction-to-VAD path plus the M2b HT-Demucs separation path. M2b has been verified against the local `samples/demucs/htdemucs.onnx` model and produces a stereo 44.1 kHz WAV stem. The remaining pipeline stages and full application run flow are not included.

## Next implementation order

1. Add configuration and cancellation handling around the existing application composition boundary.
2. Add the diarization adapter and persist speaker turns as the next vertical slice.
3. Add speaker identification and transcription adapters behind their Core contracts.
4. Add review and authorization persistence before enabling dataset export in a host.

## Validation baseline

The current solution validation command is:

```powershell
$taskDotnetHome = (Resolve-Path .dotnet).Path
$env:DOTNET_CLI_HOME = $taskDotnetHome
dotnet restore VoiceFoundry.sln --force --no-cache -m:1
dotnet build VoiceFoundry.sln --nologo -m:1 --no-restore
```

Documentation must continue to distinguish a successful library build from a linked, configured, end-to-end processing run.
