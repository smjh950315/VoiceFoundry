# Representative Validation Handoff

The planned repository implementation through M14 is complete, but deterministic fixtures cannot establish model accuracy. Do not describe the pipeline as representative-data validated until the following procedure has completed with authorized data and the retained reports pass the project-approved thresholds.

## Required private inputs

For a migrated store, follow the [asset layout and evidence preservation steps](local-assets.md#preserve-validation-evidence) before evaluating archived runs.

- Representative source audio covering expected speakers, languages, noise, overlap, duration, and recording conditions.
- Separate target-speaker enrollment recordings that are authorized for this use.
- Time-aligned reference speech intervals, speaker labels, target-speaker labels, and transcripts for M7.
- A calibration set and a locked test set with no shared source or speaker leakage.
- Explicit Community-1 segmentation and embedding ONNX paths when `community1_onnx` is selected.
- An explicit compatible ECAPA ONNX model path, target-speaker name, and
  enrollment paths. Use the verified sources and tensor contract in the
  [local model guide](../models/README.md).
- A Whisper model directory containing `onnx/encoder_model.onnx`, `onnx/decoder_model.onnx`, `vocab.json`, and `generation_config.json`.
- An explicit separation model or packaged executable only when separation is enabled.

Keep raw audio, enrollment recordings, labels, and model files outside source control. Record their immutable hashes in the private validation evidence.

## Configure and prove readiness

Create a private JSON overlay using the production paths and set `VoiceFoundry:Pipeline:MaximumAutomaticStage` to `Quality`. Configure selected backends under `VoiceFoundry:Pipeline:Stages`, including these keys where applicable:

- `Diarization:Backend`, `Diarization:SegmentationModelPath`, `Diarization:EmbeddingModelPath`, and `Diarization:EmbeddingDistanceThreshold`
- `SpeakerIdentification:ModelPath`, `SpeakerIdentification:EnrollmentAudioPaths`, `SpeakerIdentification:TargetSpeaker`, and `SpeakerIdentification:Threshold`
- `Transcription:ModelPath`, `Transcription:Language`, and `Transcription:MaxTokens`
- `Alignment:Backend` and the `Quality` rule settings

Apply the same values through the Web host's supported ASP.NET configuration sources and require `/health/ready` to return HTTP 200 with every stage through Quality marked ready. A passing M14 fixture is useful regression evidence, but it is not a substitute for this configuration check.

## Execute and evaluate

Run every representative source through the shared durable executor:

```powershell
dotnet run --project VoiceFoundry.App -- --run-pipeline <source-path> <database-path> <output-root> <private-configuration.json>
```

Build an M7 package from the persisted M1-M6 artifacts and reference labels, following `docs/examples/m7-validation`. First evaluate calibration cases and adjust thresholds only from those results:

```powershell
dotnet run --project VoiceFoundry.Validation.Workflow -- --m7-evaluate <calibration-root>\manifest.json <calibration-report.json>
```

Freeze the configuration and profile, then run the locked test once without tuning against its outcome:

```powershell
dotnet run --project VoiceFoundry.Validation.Workflow -- --m7-evaluate <locked-test-root>\manifest.json <locked-test-report.json>
```

## Evidence to retain

- Source, enrollment, model, configuration, profile, and label hashes.
- Pipeline database plus M1-M9 output artifacts and exact run lineage.
- Calibration and locked-test JSON/Markdown M7 reports.
- Counts and reasons for M9 acceptance/rejection, review, authorization, enrollment, and export.
- A manually reviewed sample of exact stored intervals and exported WAV clips.
- Tool version, commit hash, operator, timestamps, and any approved deviations.

## Acceptance boundary

The existing proportional M8 provider does not prove acoustic word alignment, and M9 does not derive SNR when no SNR metadata exists. Therefore the current implementation can pass orchestration, persistence, gate, and export acceptance while acoustic alignment and waveform-quality acceptance remain open. Close those claims only after adding a model-backed acoustic provider or waveform measurements and evaluating them against representative labels.
