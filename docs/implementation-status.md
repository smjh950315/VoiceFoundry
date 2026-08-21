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
| Typed worker contracts | Implemented | `VoiceFoundry.Core/Abstractions` |
| Sequential pipeline coordinator | Implemented | `VoiceFoundry.Core/Pipeline/VoiceFoundryPipeline.cs` |
| Source catalog boundary | Implemented | `ISourceCatalog` and `SqliteSourceCatalog` |
| Segment catalog boundary | Implemented | `ISegmentCatalog` and `SqliteSegmentCatalog` |
| Dataset catalog boundary | Implemented | `IDatasetCatalog` and `SqliteDatasetCatalog` |
| Data persistence | Implemented | SQLite-backed source, segment, dataset, extraction-result, and VAD-result catalogs in `VoiceFoundry.Data/Sqlite` |
| Audio extraction adapter | Implemented | `VoiceFoundry.Workers.FFmpeg.FFmpegAudioExtractor` uses `FFMpegAdaptor.Native` to write decoded WAV output; x64 runtime assets come from `CyhFFmpeg.NET` |
| Vocal separation adapter | Contract only | `IVocalSeparator`; no concrete adapter yet |
| VAD adapter | M2 implemented | `EnergyVadWorker` provides the explicit `energy` development backend; Silero remains unimplemented |
| Diarization adapter | Contract only | `IDiarizationWorker`; no concrete adapter yet |
| Speaker identification adapter | Contract only | `ISpeakerIdentificationWorker`; no concrete adapter yet |
| Transcription/alignment adapter | Contract only | `ITranscriptionWorker`; no concrete adapter yet |
| Quality worker | Contract only | `IQualityWorker`; no concrete adapter yet |
| Manual review worker | Contract only | `IReviewWorker`; no concrete adapter yet |
| Dataset export worker | Contract only | `IExportWorker`; no concrete adapter yet |
| Application host | M2 implemented | `VoiceFoundry.App` registers sources, runs extraction and VAD, persists both results, and exposes M1/M2 smoke commands |
| Source-management workflow | M2 implemented | Source registration is part of the extraction/VAD commands; broader browsing/editing UI is planned |
| Segment review workflow | Contract plus persistence | Core interface and SQLite catalog exist; user-facing workflow is planned |
| Dataset-management workflow | Contract plus persistence | Core interface and SQLite catalog exist; export/authorization host flow is planned |
| Solution project structure | Implemented | Core, Data, `FFMpegAdaptor.Native`, Workers, and App are grouped in solution folders |

## Pipeline-stage indicator

| SoundExtractPipeline stage | .NET merge representation | Current state |
| --- | --- | --- |
| Media/audio extraction | `IAudioExtractor` and `ExtractAudioArguments` | `CyhFFmpeg.NET` adapter configures sample rate, channels, and sample format through `SetAudioFormat` |
| Source separation | `IVocalSeparator` and `SeparateAudioArguments` | Contract only |
| Voice activity detection | `IVadWorker` and `VadArguments` | `EnergyVadWorker` reads normalized WAV audio, detects RMS-energy intervals, writes JSON, and persists `SpeechDetectionRecord` |
| Diarization | `IDiarizationWorker` and `DiarizationArguments` | Contract only |
| Target-speaker identification | `ISpeakerIdentificationWorker` and `SpeakerIdentificationArguments` | Contract only |
| Transcription and alignment | `ITranscriptionWorker` and `TranscriptionArguments` | Contract only |
| Quality filtering | `IQualityWorker` and `QualityArguments` | Contract only |
| Manual review | `IReviewWorker` and `ReviewDecision` | Contract only |
| Authorization-aware export | `IExportWorker`, `AuthorizationDecision`, and `ExportArguments` | Contract only |
| Source/segment/dataset cataloging | `ISourceCatalog`, `ISegmentCatalog`, `IDatasetCatalog`, `IAudioExtractionCatalog`, `ISpeechIntervalCatalog` | SQLite persistence implemented; M1/M2 extraction paths verified |

## What is genuinely runnable today

The current repository can build the managed solution, persist source/segment/dataset/extraction/VAD records through SQLite, and run the M1/M2 extraction-to-VAD path against a generated silence-tone-silence WAV fixture. The remaining pipeline stages and full application run flow are not included.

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
