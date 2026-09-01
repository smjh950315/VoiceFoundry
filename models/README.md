# Local model store

This directory is the project-local location for manually downloaded model
artifacts. Its contents are ignored by Git except for this README and the
`.gitkeep` files that preserve the directory structure.

Expected layout:

```text
models/
  separation/htdemucs/
    htdemucs.onnx
  diarization/community-1/
    segmentation-community-1.onnx
    embedding_model.onnx
  speaker-identification/ecapa/
    embedding_model.onnx
  transcription/whisper-large-v3-turbo/
    generation_config.json
    vocab.json
    onnx/
      encoder_model.onnx
      encoder_model.onnx_data
      decoder_model.onnx
```

## Model repositories

Download only the listed files; cloning the complete repositories is not
required.

| Purpose | Repository | Required files | Destination |
| --- | --- | --- | --- |
| Source separation | [StemSplitio/htdemucs-onnx](https://huggingface.co/StemSplitio/htdemucs-onnx/tree/main) | `htdemucs.onnx` | `models/separation/htdemucs/` |
| Speaker diarization | [altunenes/speaker-diarization-community-1-onnx](https://huggingface.co/altunenes/speaker-diarization-community-1-onnx/tree/main) | `segmentation-community-1.onnx`<br>`embedding_model.onnx` | `models/diarization/community-1/` |
| Speaker identification | [losfen/spkrec-ecapa-voxceleb-onnx](https://huggingface.co/losfen/spkrec-ecapa-voxceleb-onnx/tree/main) | `embedding_model.onnx` | `models/speaker-identification/ecapa/` |
| Transcription | [onnx-community/whisper-large-v3-turbo](https://huggingface.co/onnx-community/whisper-large-v3-turbo/tree/main) | Root: `generation_config.json`, `vocab.json`<br>[`onnx/`](https://huggingface.co/onnx-community/whisper-large-v3-turbo/tree/main/onnx): `encoder_model.onnx`, `encoder_model.onnx_data`, `decoder_model.onnx` | `models/transcription/whisper-large-v3-turbo/`, preserving the `onnx/` subdirectory |

Use explicit absolute paths to these artifacts in private VoiceFoundry
configuration. Do not commit model files, enrollment audio, access tokens, or
machine-specific configuration.

The ECAPA adapter requires a two-input ONNX graph with ordered `feats` and
`wav_lens` float inputs. After downloading a candidate model, validate it with:

```powershell
.\scripts\Test-VoiceFoundry.ps1 -Milestone M5 -NoBuild -M5ModelPath <model-path>
```

File presence alone is not proof that an ONNX graph is compatible or that its
quality is acceptable. Record the source revision and SHA-256 separately and
complete the corresponding smoke and representative-data validation before
using a model in a production profile.
