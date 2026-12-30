# VoiceFoundry configuration

This document is the configuration reference for the durable pipeline used by
`VoiceFoundry.Web` and `VoiceFoundry.App --run-pipeline`. It also explains the
flat JSON contract shared by direct App stage commands and Workflow smoke commands.

## Choose the correct configuration contract

VoiceFoundry has two configuration shapes. They are intentionally separate.

| Use case | JSON shape | Example |
| --- | --- | --- |
| Web management host | Standard `appsettings.json`, environment-specific appsettings, and optional structured overlays | [`VoiceFoundry.Web/appsettings.json`](../VoiceFoundry.Web/appsettings.json), [`VoiceFoundry.Web/appsettings.Development.json`](../VoiceFoundry.Web/appsettings.Development.json), [`VoiceFoundry.Web/appsettings.local.json`](../VoiceFoundry.Web/appsettings.local.json) |
| `--run-pipeline` | Portable base plus an optional structured overlay below `VoiceFoundry` | [`voicefoundry.base.json`](../config/voicefoundry.base.json), [`quality.example.json`](../config/profiles/quality.example.json) |
| App stage commands such as `--vad-audio` and Workflow smoke commands such as `--diarize-smoke` | Flat `VoiceFoundryHostOptions` JSON | [`python-backends.json`](examples/python-backends.json), [`m3-diarization.json`](examples/m3-diarization.json) |

The durable hosts use reusable presets below `VoiceFoundry:Execution`. Direct
single-stage commands continue to accept the legacy `VoiceFoundry:Onnx` shape
during the configuration migration.

## Loading Web configuration

`VoiceFoundry.Web` uses the normal ASP.NET configuration convention.
`appsettings.json` contains the complete production profile and
`appsettings.<Environment>.json` replaces its environment-specific values for
the active environment.
Load an additional local or deployment overlay with `--voicefoundry-config`:

```powershell
dotnet run --project VoiceFoundry.Web\VoiceFoundry.Web.csproj -- `
  --voicefoundry-config D:\VoiceFoundryConfig\voicefoundry.local.json
```

The effective precedence, from lowest to highest, is:

1. `VoiceFoundry.Web/appsettings.json`.
2. `VoiceFoundry.Web/appsettings.<Environment>.json`, when present.
3. The JSON overlay passed through `--voicefoundry-config`, when supplied.
4. Environment variables.
5. Explicit command-line configuration keys.

Existing private profiles using `VoiceFoundry:Processing`, `VoiceFoundry:Onnx`,
and the former top-level storage keys remain readable during migration. Do not
mix legacy and structured keys in one overlay; new profiles should use the
structure documented below.

ASP.NET environment variables replace each `:` with `__`. For example:

```powershell
$env:VoiceFoundry__Pipeline__MaximumAutomaticStage = "Quality"
$env:VoiceFoundry__Pipeline__Stages__Transcription__Language = "ja"
$env:VoiceFoundry__Pipeline__Stages__SpeakerIdentification__EnrollmentAudioPaths__0 = "D:\VoiceFoundryAssets\enrollment\target-01.wav"
```

Use absolute paths for databases, output roots, models, packaged executables,
enrollment audio, and validation reports in shared host configuration. Relative
shared-host paths are resolved from the running application's base directory,
which changes between `dotnet run`, Visual Studio, test, and published output.

### Production profile

The default `appsettings.json` selects the complete pipeline through Quality,
requires Web authentication, and uses CPU as the formal execution baseline.
Its `D:\VoiceFoundry...` paths define the expected production layout. Provision
those model, enrollment, storage, and validation-report paths or override them
with environment variables or a private `--voicefoundry-config` overlay before
deployment. A successful host start does not prove that this profile is ready;
require `/health/ready` to return HTTP 200.

## Development profile

The complete Development appsettings profile preserves the local settings: it
uses project-local storage, disables authentication and separation, and stops
after deterministic single-speaker diarization:

```powershell
$env:ASPNETCORE_ENVIRONMENT = "Development"
dotnet run --project VoiceFoundry.Web\VoiceFoundry.Web.csproj
```

This profile is suitable for exercising upload, extraction, energy VAD, the
durable job queue, and management pages. `single_speaker` is a deterministic
development provider, not a real multi-speaker diarization model.

## Local all-properties profile

`appsettings.local.json` lists every supported structured Web setting so local
backend, model, execution-provider, stage, and quality experiments can be made
in one place. Its checked-in defaults remain model-free, keep authentication
off, use CPU, and write below `App_Data/local`. Empty model, executable,
enrollment, password, and validation-report values are intentional placeholders.
Do not put secrets in this file.

Use the dedicated launch profile:

```powershell
dotnet run --project VoiceFoundry.Web\VoiceFoundry.Web.csproj `
  --launch-profile VoiceFoundry.Web.Local
```

Equivalently, set `$env:ASPNETCORE_ENVIRONMENT = "local"`. The lowercase
environment name intentionally matches the lowercase filename on
case-sensitive systems. The Local environment is for workstation testing only;
do not use it for deployment.

## Complete Quality profile for App or private overlays

The Web production appsettings already selects this pipeline. For
`VoiceFoundry.App --run-pipeline` or a private Web overlay, copy
[`quality.example.json`](../config/profiles/quality.example.json) to a private,
ignored location and replace every `D:\VoiceFoundry...` example path. The
complete automatic pipeline is:

```text
Extract -> [Separate] -> Vad -> Diarize -> SpeakerIdentification
        -> Transcribe -> Align -> Quality
```

`Separate` is included only when
`VoiceFoundry:Pipeline:Stages:Separation:Enabled` is `true`. Setting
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
and output arguments override `VoiceFoundry:Storage:DatabasePath` and
`VoiceFoundry:Storage:PipelineOutputPath` from JSON:

```powershell
dotnet run --project VoiceFoundry.App -- `
  --run-pipeline <source-media> <database-path> <pipeline-output-root> `
  D:\VoiceFoundryConfig\voicefoundry.quality.json
```

## Storage, upload, and access settings

| Key below `VoiceFoundry` | Default | Requirement and meaning |
| --- | --- | --- |
| `Storage:DatabasePath` | `App_Data/voicefoundry.db` beside the application output | SQLite catalog and durable job database. Use a stable, writable absolute path in deployment. |
| `Storage:UploadPath` | `App_Data/uploads` | Uploaded source-media root. The process creates it and needs read/write access. |
| `Web:MaxUploadBytes` | `2147483648` (2 GiB) | Positive maximum multipart upload size. Supported extensions are `.aac`, `.flac`, `.m4a`, `.mkv`, `.mp3`, `.mp4`, `.ogg`, `.wav`, and `.webm`. |
| `Storage:PipelineOutputPath` | `App_Data/pipeline` | Processing artifacts and default transcription checkpoints. Must be writable. |
| `Pipeline:MaximumAutomaticStage` | `Diarize` | One of `Extract`, `Separate`, `Vad`, `Diarize`, `SpeakerIdentification`, `Transcribe`, `Align`, or `Quality`. |
| `Storage:DatasetOutputPath` | `App_Data/datasets` | Authorized dataset packages. The directory or its parent must be writable. |
| `Validation:LatestM7ReportPath` | unset | Optional M7 JSON report shown by the Readiness and Validation pages. It does not make runtime readiness pass or fail. |
| `Web:RequireAuthentication` | `false` in Development and Local | Forces authentication in Development or Local when `true`. Other environments always require authentication. |
| `Web:AdminPassword` | unset | Required for an interactive production login. Supply it as the `VoiceFoundry__Web__AdminPassword` environment variable, never in committed JSON. |

Production example:

```powershell
$env:ASPNETCORE_ENVIRONMENT = "Production"
$env:ASPNETCORE_URLS = "http://127.0.0.1:8080"
$env:VoiceFoundry__Web__AdminPassword = "use-a-secret-from-the-deployment-secret-store"
dotnet run --project VoiceFoundry.Web\VoiceFoundry.Web.csproj -- `
  --voicefoundry-config D:\VoiceFoundryConfig\voicefoundry.quality.json
```

`/health/live` and `/health/ready` remain anonymous. All catalog and management
pages require the management cookie outside Development and Local.

## ONNX execution providers

Execution providers are declared once below `VoiceFoundry:Execution:Presets`.
`DefaultPreset` selects the fallback and `Roles` maps any of the six independent
model roles to a preset:

- `Separation`
- `DiarizationSegmentation`
- `DiarizationEmbedding`
- `SpeakerIdentification`
- `TranscriptionEncoder`
- `TranscriptionDecoder`

Each preset object accepts:

| Key | Allowed values | Rule |
| --- | --- | --- |
| `Provider` | `cpu`, `openvino` | Omitted defaults to `cpu`. |
| `Device` | `CPU`, `GPU` | Required for `openvino`; invalid for `cpu`. |

Omitted roles use `DefaultPreset`. There is no provider fallback. A requested unavailable provider or device makes
the affected stage unavailable. CPU is the portable baseline. A common hybrid
profile puts the Whisper encoder on OpenVINO GPU and keeps its token-by-token
decoder on CPU. See [`onnx-execution-providers.json`](examples/onnx-execution-providers.json).

## Pipeline stage settings

Every durable-pipeline provider now lives below
`VoiceFoundry:Pipeline:Stages:<StageName>`. This keeps backend selection beside
its backend-specific settings and prevents top-level `Processing` switches from
drifting away from their stage objects.

### Separation

| Key below `VoiceFoundry:Pipeline:Stages` | Default | Requirement and meaning |
| --- | --- | --- |
| `Separation:Enabled` | `true` in the portable base | Enables the optional stage between extraction and VAD. |
| `Separation:Backend` | `cyh_ort` | `cyh_ort` or `python`. |
| `Separation:ModelPath` | unset | Required by `cyh_ort`; path to the compatible HT-Demucs ONNX file. |
| `Separation:Python:ExecutablePath` | unset | Required by `python`; path to packaged `Demucs.Python.exe`. |
| `Separation:Python:WorkingDirectory` | unset | Optional working directory for the Python executable. |
| `Separation:Python:TimeoutSeconds` | `7200` | Positive Python process timeout. |
| `Separation:Target` | `vocals` | Stem written by the separator. |

Provision `models/separation/htdemucs/htdemucs.onnx` under the
[asset root](local-assets.md). Set the absolute file path in the host overlay.
The PowerShell asset root only affects script defaults.

### VAD

| Key below `VoiceFoundry:Pipeline:Stages` | Default | Requirement and meaning |
| --- | --- | --- |
| `Vad:Backend` | `energy` | `energy` or `silero_python`. |
| `Vad:SampleRate` | `44100` for Energy; `16000` for Silero when omitted | Positive processing sample rate. |
| `Vad:Energy:Threshold` | `0.02` | Number from `0` through `1`; calibrate on representative audio. |
| `Vad:SileroPython:ExecutablePath` | unset | Required for `silero_python`; path to packaged `SileroVAD.Python.exe`. |
| `Vad:SileroPython:WorkingDirectory` | unset | Optional process working directory. |
| `Vad:SileroPython:TimeoutSeconds` | `1800` | Positive process timeout. |

Backend selection is explicit. The host never selects Silero merely because
Python packages or an executable happen to be installed.

### Diarization

| Key below `VoiceFoundry:Pipeline:Stages` | Default | Requirement and meaning |
| --- | --- | --- |
| `Diarization:Backend` | `single_speaker` | `single_speaker` or `community1_onnx`. |
| `Diarization:SegmentationModelPath` | unset | Required for `community1_onnx`. |
| `Diarization:EmbeddingModelPath` | unset | Required for `community1_onnx`. |
| `Diarization:EmbeddingDistanceThreshold` | `0.7046` | Must be greater than `0` and less than `2`; calibrate rather than assuming the default fits every domain. |
| `Diarization:SpeakerCount:Expected` | `1` for `single_speaker`, otherwise unset | Optional positive review expectation. A mismatch is non-fatal. |
| `Diarization:SpeakerCount:Minimum` | `1` for `single_speaker`, otherwise unset | Optional positive review expectation. |
| `Diarization:SpeakerCount:Maximum` | `1` for `single_speaker`, otherwise unset | Optional positive review expectation. |

Keep `MinimumSpeakerCount <= ExpectedSpeakerCount <= MaximumSpeakerCount` when
all three are supplied. These values guide review; detected results are
preserved when the expectation is not met.

### Named M4 execution profiles

`Diarization:DefaultExecutionProfile` selects the default Web profile. Its default
value, `deployment`, is a built-in reserved profile derived from the two global
execution-role mappings. Additional allowlisted choices go under
`Diarization:ExecutionProfiles:<id>`.

An ID may contain ASCII letters, digits, `-`, and `_`, up to 64 characters.
Set `Preset` for both model roles or map `Roles:Segmentation` and
`Roles:Embedding` independently to IDs declared in `Execution:Presets`.
`DisplayName` is optional.
Every named profile is preflighted and unavailable choices are disabled in the
Web UI; the selected default profile determines M4 readiness.

## Speaker-identification settings

All settings below `VoiceFoundry:Pipeline:Stages:SpeakerIdentification` are required
when the automatic profile advances beyond diarization:

| Key | Default | Requirement and meaning |
| --- | --- | --- |
| `ModelPath` | unset | Compatible two-input SpeechBrain-style ECAPA ONNX file. |
| `EnrollmentAudioPaths` | empty | One or more authorized enrollment WAV files. |
| `TargetSpeaker` | unset | Stable label assigned to the enrolled target. |
| `Threshold` | `0.25` | Cosine-similarity threshold from `-1` through `1`; calibrate on representative data. |
| `ScoringMode` | `turn` | `turn` preserves independent turn scoring; `cluster_mean` pools eligible embeddings by diarization speaker before applying one score to the whole cluster. |
| `MinimumScoringDurationSeconds` | `1.0` | Positive minimum turn duration used for `cluster_mean` pooling. If a cluster has no eligible turn, all its turns are used rather than dropping the cluster. |

The worker requires Float32 inputs shaped `[batch,frames,80]` and `[batch]`
plus a 192-value embedding output. File presence alone does not prove model
compatibility; readiness validates the graph contract.

## Transcription settings

| Key below `VoiceFoundry:Pipeline:Stages:Transcription` | Default | Requirement and meaning |
| --- | --- | --- |
| `ModelPath` | unset | Whisper model directory containing `onnx/encoder_model.onnx`, `onnx/decoder_model.onnx`, `vocab.json`, and `generation_config.json`. |
| `Language` | `en` | Whisper language code, for example `ja` or `en`. |
| `BatchSize` | `4` | Positive value; the current worker accepts `1..16`. |
| `MaxTokens` | `128` | Positive maximum generated tokens per turn. |
| `CheckpointDirectory` | `<Storage.PipelineOutputPath>/.checkpoints/transcription` | Optional durable checkpoint root used to resume compatible interrupted work. |

## Alignment and quality settings

| Key below `VoiceFoundry:Pipeline:Stages` | Default | Requirement and meaning |
| --- | --- | --- |
| `Alignment:Backend` | `proportional` | Current implemented alignment backend. It is deterministic timing distribution, not acoustic alignment. |
| `Quality:MinimumDurationSeconds` | `1.0` | Finite, non-negative dataset minimum, also used to skip short diarized turns before speaker identification and transcription. Turns exactly at the minimum are retained; `0` disables duration filtering. |
| `Quality:MaximumDurationSeconds` | `20.0` | Non-negative maximum accepted duration; keep it at least the minimum. |
| `Quality:MinimumSnrDb` | unset | Optional SNR threshold. If input has no SNR metadata, the result is `snr_unavailable`; the rules do not invent a measurement. |
| `Quality:RequireTranscript` | `true` | Reject segments without a transcript. |
| `Quality:RejectOverlap` | `true` | Reject overlapping-speaker segments. |
| `Quality:RequireSpeakerMatch` | `true` | Require a positive target-speaker match. |

The shared Web/durable-App executor applies this minimum after diarization, before
M5 speaker identification and M6 transcription, including individual stage reruns.
Both stages record the threshold in their configuration provenance and report
`duration_below_minimum` with skipped-turn counts and summed duration in the job
diagnostics. Original VAD and diarization artifacts remain complete for inspection
and evaluation; short turns produce no matches, transcripts, or new dataset
segments. Overlap with a discarded short turn still disqualifies retained audio
when `RejectOverlap` is enabled.

When no turns remain, both model workers are bypassed and valid empty artifacts
are persisted so alignment, quality, and continuation complete with zero segments.
This avoids the standalone transcription worker's empty-list/full-audio fallback.
The minimum is independent of `SpeakerIdentification:MinimumScoringDurationSeconds`,
which only controls cluster embedding pooling. Direct single-stage model commands
continue to process their supplied inputs without this executor policy. Existing
catalog entries and exported datasets are not retroactively removed. M7 reference
labels are not changed by this filter; evaluate retained duration and extraction
recall alongside quality when choosing a threshold.

## Direct stage and smoke command configuration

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
| `SpeakerIdentificationScoringMode` | `turn` | Direct M5 command scoring: `turn` or `cluster_mean`. Managed pipeline configuration uses the nested stage key below. |
| `SpeakerIdentificationMinimumScoringDurationSeconds` | `1.0` | Minimum turn duration included in direct M5 cluster pooling. Managed pipeline configuration uses the nested stage key below. |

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
