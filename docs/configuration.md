# VoiceFoundry configuration

This document is the configuration reference for the durable pipeline used by
`VoiceFoundry.Web` and `VoiceFoundry.App --run-pipeline`. It also explains the
smaller, flat JSON contract accepted by direct single-stage App commands.

## Choose the correct configuration contract

VoiceFoundry has two configuration shapes. They are intentionally separate.

| Use case | JSON shape | Example |
| --- | --- | --- |
| Web management host and `--run-pipeline` | Settings nested below a top-level `VoiceFoundry` object | [`voicefoundry-development.json`](examples/voicefoundry-development.json), [`voicefoundry-quality.example.json`](examples/voicefoundry-quality.example.json) |
| Direct single-stage App commands such as `--vad-audio` and `--diarize-smoke` | Flat `VoiceFoundryHostOptions` JSON | [`python-backends.json`](examples/python-backends.json), [`m3-diarization.json`](examples/m3-diarization.json) |

The ONNX provider section always uses the shared `VoiceFoundry:Onnx` shape.
Direct ONNX commands that accept a configuration path can read this section
from the same file while their model paths remain command-line arguments.

## Loading Web configuration

`VoiceFoundry.Web` loads its checked-in `appsettings.json` by default. Load a
complete local or deployment profile with `--voicefoundry-config`:

```powershell
dotnet run --project VoiceFoundry.Web\VoiceFoundry.Web.csproj -- `
  --voicefoundry-config D:\VoiceFoundryConfig\voicefoundry.local.json
```

The effective precedence, from lowest to highest, is:

1. `VoiceFoundry.Web/appsettings.json` and the ordinary ASP.NET defaults.
2. The JSON file passed through `--voicefoundry-config`.
3. Environment variables.
4. Explicit command-line configuration keys.

ASP.NET environment variables replace each `:` with `__`. For example:

```powershell
$env:VoiceFoundry__Pipeline__MaximumAutomaticStage = "Quality"
$env:VoiceFoundry__Processing__Transcription__Language = "ja"
$env:VoiceFoundry__Processing__SpeakerIdentification__EnrollmentAudioPaths__0 = "D:\VoiceFoundryAssets\enrollment\target-01.wav"
```

Use absolute paths for databases, output roots, models, packaged executables,
enrollment audio, and validation reports in shared host configuration. Relative
shared-host paths are resolved from the running application's base directory,
which changes between `dotnet run`, Visual Studio, test, and published output.

### Checked-in profile caveat

The current `VoiceFoundry.Web/appsettings.json` enables `cyh_ort` separation and
selects OpenVINO GPU for that role, but intentionally does not commit a
machine-specific HT-Demucs model path. To make that profile ready, either set
`VoiceFoundry:Processing:Separation:ModelPath` to the provisioned model or
override `VoiceFoundry:Processing:EnableSeparation` to `false`. The development
example below takes the second approach.

## Development profile

The development example is model-free and intentionally stops after
single-speaker diarization:

```powershell
dotnet run --project VoiceFoundry.Web\VoiceFoundry.Web.csproj -- `
  --voicefoundry-config docs\examples\voicefoundry-development.json
```

This profile is suitable for exercising upload, extraction, energy VAD, the
durable job queue, and management pages. `single_speaker` is a deterministic
development provider, not a real multi-speaker diarization model.

## Complete Quality profile

Copy [`voicefoundry-quality.example.json`](examples/voicefoundry-quality.example.json)
to a private, ignored location and replace every `D:\VoiceFoundry...` example
path. The complete automatic pipeline is:

```text
Extract -> [Separate] -> Vad -> Diarize -> SpeakerIdentification
        -> Transcribe -> Align -> Quality
```

`Separate` is included only when `EnableSeparation` is `true`. Setting
`MaximumAutomaticStage` to a later stage makes every preceding enabled stage a
readiness requirement. Do not raise it to `Quality` until every required model,
executable, enrollment file, provider, and output directory is available.

Run the Web host and require `/health/ready` to return HTTP 200:

```powershell
dotnet run --project VoiceFoundry.Web\VoiceFoundry.Web.csproj -- `
  --voicefoundry-config D:\VoiceFoundryConfig\voicefoundry.quality.json

Invoke-RestMethod http://localhost:61660/health/ready
```

The same profile can drive the CLI durable executor. Its positional database
and output arguments override `VoiceFoundry:DatabasePath` and
`VoiceFoundry:Pipeline:OutputPath` from JSON:

```powershell
dotnet run --project VoiceFoundry.App -- `
  --run-pipeline <source-media> <database-path> <pipeline-output-root> `
  D:\VoiceFoundryConfig\voicefoundry.quality.json
```

## Storage, upload, and access settings

| Key below `VoiceFoundry` | Default | Requirement and meaning |
| --- | --- | --- |
| `DatabasePath` | `App_Data/voicefoundry.db` beside the application output | SQLite catalog and durable job database. Use a stable, writable absolute path in deployment. |
| `UploadPath` | `App_Data/uploads` | Uploaded source-media root. The process creates it and needs read/write access. |
| `MaxUploadBytes` | `2147483648` (2 GiB) | Positive maximum multipart upload size. Supported extensions are `.aac`, `.flac`, `.m4a`, `.mkv`, `.mp3`, `.mp4`, `.ogg`, `.wav`, and `.webm`. |
| `Pipeline:OutputPath` | `App_Data/pipeline` | Processing artifacts and default transcription checkpoints. Must be writable. |
| `Pipeline:MaximumAutomaticStage` | `Diarize` | One of `Extract`, `Separate`, `Vad`, `Diarize`, `SpeakerIdentification`, `Transcribe`, `Align`, or `Quality`. |
| `Export:OutputPath` | `App_Data/datasets` | Authorized dataset packages. The directory or its parent must be writable. |
| `Validation:LatestM7ReportPath` | unset | Optional M7 JSON report shown by the Readiness and Validation pages. It does not make runtime readiness pass or fail. |
| `RequireAuthentication` | `false` in Development | Forces authentication in Development when `true`. Non-Development environments always require authentication. |
| `AdminPassword` | unset | Required for an interactive production login. Supply it as the `VoiceFoundry__AdminPassword` environment variable, never in committed JSON. |

Production example:

```powershell
$env:ASPNETCORE_ENVIRONMENT = "Production"
$env:ASPNETCORE_URLS = "http://127.0.0.1:8080"
$env:VoiceFoundry__AdminPassword = "use-a-secret-from-the-deployment-secret-store"
dotnet run --project VoiceFoundry.Web\VoiceFoundry.Web.csproj -- `
  --voicefoundry-config D:\VoiceFoundryConfig\voicefoundry.quality.json
```

`/health/live` and `/health/ready` remain anonymous. All catalog and management
pages require the management cookie outside Development.

## ONNX execution providers

The default is CPU. Override any of the six independent model roles below
`VoiceFoundry:Onnx:Profiles`:

- `Separation`
- `DiarizationSegmentation`
- `DiarizationEmbedding`
- `SpeakerIdentification`
- `TranscriptionEncoder`
- `TranscriptionDecoder`

Each provider object accepts:

| Key | Allowed values | Rule |
| --- | --- | --- |
| `Provider` | `cpu`, `openvino` | Omitted defaults to `cpu`. |
| `Device` | `CPU`, `GPU` | Required for `openvino`; invalid for `cpu`. |

There is no provider fallback. A requested unavailable provider or device makes
the affected stage unavailable. CPU is the portable baseline. A common hybrid
profile puts the Whisper encoder on OpenVINO GPU and keeps its token-by-token
decoder on CPU. See [`onnx-execution-providers.json`](examples/onnx-execution-providers.json).

## Separation settings

| Key below `VoiceFoundry:Processing` | Default | Requirement and meaning |
| --- | --- | --- |
| `EnableSeparation` | `false` | Enables the optional stage between extraction and VAD. |
| `SeparationBackend` | `cyh_ort` | `cyh_ort` or `python`. |
| `Separation:ModelPath` | unset | Required by `cyh_ort`; path to the compatible HT-Demucs ONNX file. |
| `Separation:ExecutablePath` | unset | Required by `python`; path to packaged `Demucs.Python.exe`. |
| `Separation:WorkingDirectory` | unset | Optional working directory for the Python executable. |
| `Separation:TimeoutSeconds` | `7200` | Positive Python process timeout. |
| `Separation:Target` | `vocals` | Stem written by the separator. |

The checked-in model location is
`models/separation/htdemucs/htdemucs.onnx`, but model binaries are ignored by
Git and must be provisioned separately.

## VAD settings

| Key below `VoiceFoundry:Processing` | Default | Requirement and meaning |
| --- | --- | --- |
| `VadBackend` | `energy` | `energy` or `silero_python`. |
| `VadSampleRate` | `44100` for Energy; `16000` for Silero when omitted | Positive processing sample rate. |
| `VadThreshold` | `0.02` | Number from `0` through `1`; calibrate on representative audio. |
| `SileroVadPython:ExecutablePath` | unset | Required for `silero_python`; path to packaged `SileroVAD.Python.exe`. |
| `SileroVadPython:WorkingDirectory` | unset | Optional process working directory. |
| `SileroVadPython:TimeoutSeconds` | `1800` | Positive process timeout. |

Backend selection is explicit. The host never selects Silero merely because
Python packages or an executable happen to be installed.

## Diarization settings

| Key below `VoiceFoundry:Processing` | Default | Requirement and meaning |
| --- | --- | --- |
| `DiarizationBackend` | `single_speaker` | `single_speaker` or `community1_onnx`. |
| `Diarization:SegmentationModelPath` | unset | Required for `community1_onnx`. |
| `Diarization:EmbeddingModelPath` | unset | Required for `community1_onnx`. |
| `Diarization:EmbeddingDistanceThreshold` | `0.7046` | Must be greater than `0` and less than `2`; calibrate rather than assuming the default fits every domain. |
| `Diarization:ExpectedSpeakerCount` | `1` for `single_speaker`, otherwise unset | Optional positive review expectation. A mismatch is non-fatal. |
| `Diarization:MinimumSpeakerCount` | `1` for `single_speaker`, otherwise unset | Optional positive review expectation. |
| `Diarization:MaximumSpeakerCount` | `1` for `single_speaker`, otherwise unset | Optional positive review expectation. |

Keep `MinimumSpeakerCount <= ExpectedSpeakerCount <= MaximumSpeakerCount` when
all three are supplied. These values guide review; detected results are
preserved when the expectation is not met.

### Named M4 execution profiles

`Diarization:ExecutionProfile` selects the default Web profile. Its default
value, `deployment`, is a built-in reserved profile derived from the two global
ONNX diarization roles. Additional allowlisted choices go under
`Diarization:ExecutionProfiles:<id>`.

An ID may contain ASCII letters, digits, `-`, and `_`, up to 64 characters.
Configure either a common `Provider`/`Device` or both nested
`Segmentation` and `Embedding` provider objects. `DisplayName` is optional.
Every named profile is preflighted and unavailable choices are disabled in the
Web UI; the selected default profile determines M4 readiness.

## Speaker-identification settings

All settings below `VoiceFoundry:Processing:SpeakerIdentification` are required
when the automatic profile advances beyond diarization:

| Key | Default | Requirement and meaning |
| --- | --- | --- |
| `ModelPath` | unset | Compatible two-input SpeechBrain-style ECAPA ONNX file. |
| `EnrollmentAudioPaths` | empty | One or more authorized enrollment WAV files. |
| `TargetSpeaker` | unset | Stable label assigned to the enrolled target. |
| `Threshold` | `0.25` | Cosine-similarity threshold from `-1` through `1`; calibrate on representative data. |

The worker requires Float32 inputs shaped `[batch,frames,80]` and `[batch]`
plus a 192-value embedding output. File presence alone does not prove model
compatibility; readiness validates the graph contract.

## Transcription settings

| Key below `VoiceFoundry:Processing:Transcription` | Default | Requirement and meaning |
| --- | --- | --- |
| `ModelPath` | unset | Whisper model directory containing `onnx/encoder_model.onnx`, `onnx/decoder_model.onnx`, `vocab.json`, and `generation_config.json`. |
| `Language` | `en` | Whisper language code, for example `ja` or `en`. |
| `BatchSize` | `4` | Positive value; the current worker accepts `1..16`. |
| `MaxTokens` | `128` | Positive maximum generated tokens per turn. |
| `CheckpointDirectory` | `<Pipeline.OutputPath>/.checkpoints/transcription` | Optional durable checkpoint root used to resume compatible interrupted work. |

## Alignment and quality settings

| Key below `VoiceFoundry:Processing` | Default | Requirement and meaning |
| --- | --- | --- |
| `Alignment:Backend` | `proportional` | Current implemented alignment backend. It is deterministic timing distribution, not acoustic alignment. |
| `Quality:MinimumDurationSeconds` | `0.5` | Non-negative minimum accepted segment duration. |
| `Quality:MaximumDurationSeconds` | `20.0` | Non-negative maximum accepted duration; keep it at least the minimum. |
| `Quality:MinimumSnrDb` | unset | Optional SNR threshold. If input has no SNR metadata, the result is `snr_unavailable`; the rules do not invent a measurement. |
| `Quality:RequireTranscript` | `true` | Reject segments without a transcript. |
| `Quality:RejectOverlap` | `true` | Reject overlapping-speaker segments. |
| `Quality:RequireSpeakerMatch` | `true` | Require a positive target-speaker match. |

## Direct single-stage App configuration

Commands such as `--vad-audio`, `--vad-smoke`, `--diarize-smoke`, and
`--separate-audio` use a flat JSON object for provider-specific tuning:

| Flat key | Default | Meaning |
| --- | --- | --- |
| `SeparationBackend` | `cyh_ort` | `cyh_ort` or `python`. |
| `VadBackend` | `energy` | `energy` or `silero_python`. |
| `VadThreshold` | `0.05` | Direct-command VAD threshold from `0` through `1`. |
| `VadMinimumSpeechDurationMilliseconds` | `250` | Non-negative duration. |
| `VadMinimumSilenceDurationMilliseconds` | `150` | Non-negative duration. |
| `DemucsPython` | empty object | `ExecutablePath`, optional `WorkingDirectory`, and positive `TimeoutSeconds`. |
| `SileroVadPython` | empty object | `ExecutablePath`, optional `WorkingDirectory`, and positive `TimeoutSeconds`. |
| `DiarizationBackend` | `single_speaker` | Direct-command diarization provider. |
| `DiarizationModel` | `development.single_speaker` | Provenance model label for the direct command. |
| `DiarizationEmbeddingDistanceThreshold` | `0.7046` | Value greater than `0` and less than `2`. |
| `ExpectedSpeakerCount` | `1` | Optional positive count. |
| `MinimumSpeakerCount` | `1` | Optional positive count. |
| `MaximumSpeakerCount` | `1` | Optional positive count. |
| `SpeakerIdentificationThreshold` | `0.25` | Value from `-1` through `1`. |

Relative packaged-Python paths in this flat configuration are resolved from the
configuration file's directory. This differs from shared-host path handling;
absolute paths remain the least ambiguous choice.

## Validation checklist

Before processing real data:

1. Keep machine-specific JSON, model files, enrollment audio, and passwords out
   of source control.
2. Confirm every external file exists and the service account can read it.
3. Confirm database, upload, pipeline, checkpoint, and export roots are writable.
4. Open `/Readiness` or require `/health/ready` to return HTTP 200 for the exact
   profile being deployed.
5. Treat successful readiness and smoke tests as runtime evidence only. Use M7
   calibration and an independent locked test before claiming speech quality.
6. Retain model, enrollment, source, configuration, and label hashes with the
   resulting database and stage artifacts.

Model download locations and the ECAPA tensor contract are documented in
[`../models/README.md`](../models/README.md). The representative-data procedure
is documented in
[`representative-validation-handoff.md`](representative-validation-handoff.md).
