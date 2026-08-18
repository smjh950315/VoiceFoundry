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
| Typed worker contracts | Implemented | `VoiceFoundry.Core/Abstractions` |
| Sequential pipeline coordinator | Implemented | `VoiceFoundry.Core/Pipeline/VoiceFoundryPipeline.cs` |
| Source catalog boundary | Contract only | `ISourceCatalog` in Core |
| Segment catalog boundary | Contract only | `ISegmentCatalog` in Core |
| Dataset catalog boundary | Contract only | `IDatasetCatalog` in Core |
| Data persistence | Implemented | SQLite-backed source, segment, and dataset catalogs in `VoiceFoundry.Data/Sqlite` |
| Audio extraction adapter | Implemented | `VoiceFoundry.Workers.FFmpeg.FFmpegAudioExtractor` uses the `CyhFFmpeg.NET` managed API and writes decoded WAV output; x64 runtime assets come from the package |
| Vocal separation adapter | Contract only | `IVocalSeparator`; no concrete adapter yet |
| VAD adapter | Contract only | `IVadWorker`; no concrete adapter yet |
| Diarization adapter | Contract only | `IDiarizationWorker`; no concrete adapter yet |
| Speaker identification adapter | Contract only | `ISpeakerIdentificationWorker`; no concrete adapter yet |
| Transcription/alignment adapter | Contract only | `ITranscriptionWorker`; no concrete adapter yet |
| Quality worker | Contract only | `IQualityWorker`; no concrete adapter yet |
| Manual review worker | Contract only | `IReviewWorker`; no concrete adapter yet |
| Dataset export worker | Contract only | `IExportWorker`; no concrete adapter yet |
| Application host | Scaffold implemented | `VoiceFoundry.App` provides composition boundary and `--data-smoke` |
| Source-management workflow | Contract plus persistence | Core interface and SQLite catalog exist; user-facing workflow is planned |
| Segment review workflow | Contract plus persistence | Core interface and SQLite catalog exist; user-facing workflow is planned |
| Dataset-management workflow | Contract plus persistence | Core interface and SQLite catalog exist; export/authorization host flow is planned |
| Solution project structure | Implemented | Core, Data, Workers, and App projects are grouped in solution folders; FFmpeg is consumed as a NuGet package |

## Pipeline-stage indicator

| SoundExtractPipeline stage | .NET merge representation | Current state |
| --- | --- | --- |
| Media/audio extraction | `IAudioExtractor` and `ExtractAudioArguments` | `CyhFFmpeg.NET` adapter configures sample rate, channels, and sample format through `SetAudioFormat` |
| Source separation | `IVocalSeparator` and `SeparateAudioArguments` | Contract only |
| Voice activity detection | `IVadWorker` and `VadArguments` | Contract only |
| Diarization | `IDiarizationWorker` and `DiarizationArguments` | Contract only |
| Target-speaker identification | `ISpeakerIdentificationWorker` and `SpeakerIdentificationArguments` | Contract only |
| Transcription and alignment | `ITranscriptionWorker` and `TranscriptionArguments` | Contract only |
| Quality filtering | `IQualityWorker` and `QualityArguments` | Contract only |
| Manual review | `IReviewWorker` and `ReviewDecision` | Contract only |
| Authorization-aware export | `IExportWorker`, `AuthorizationDecision`, and `ExportArguments` | Contract only |
| Source/segment/dataset cataloging | `ISourceCatalog`, `ISegmentCatalog`, `IDatasetCatalog` | Contract only |

## What is genuinely runnable today

The current repository can build the managed solution, persist source/segment/dataset records through SQLite, and run the audio extraction command when it is run or published for `win-x64` so the `CyhFFmpeg.NET` native assets are beside the application. The remaining pipeline stages and full application run flow are not included.

## Next implementation order

1. Add configuration and cancellation handling around the existing application composition boundary.
2. Add the remaining external-worker adapters and validate their model boundaries.
3. Add review and authorization persistence before enabling dataset export in a host.
4. Add the remaining worker adapters and end-to-end fixtures.

## Validation baseline

The current solution validation command is:

```powershell
$taskDotnetHome = (Resolve-Path .dotnet).Path
$env:DOTNET_CLI_HOME = $taskDotnetHome
dotnet restore VoiceFoundry.sln --force --no-cache -m:1
dotnet build VoiceFoundry.sln --nologo -m:1 --no-restore
```

Documentation must continue to distinguish a successful library build from a linked, configured, end-to-end processing run.
