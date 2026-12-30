# Local model store

Download model artifacts to `models/` under the
[configured asset root](../docs/local-assets.md). The PowerShell tools use the
repository root when no override is set. Git tracks only this guide and the
`.gitkeep` files in the repository's model directory.

Keep this layout relative to the asset root.

```text
models/
  separation/htdemucs/
    htdemucs.onnx
  diarization/community-1/
    segmentation-community-1.onnx
    embedding_model.onnx
  speaker-identification/ecapa/
    embedding_model.onnx
    preprocess_config.json
    ecapa-speaker-v1.onnx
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
| Speaker identification (documented export) | [losfen/spkrec-ecapa-voxceleb-onnx](https://huggingface.co/losfen/spkrec-ecapa-voxceleb-onnx/tree/main) | `embedding_model.onnx` | `models/speaker-identification/ecapa/` |
| Speaker identification (M5-verified alternative) | [vedk00/ecapa-voxceleb-speaker-embedding-onnx](https://huggingface.co/vedk00/ecapa-voxceleb-speaker-embedding-onnx/tree/main) | `model/ecapa-speaker-v1.onnx` | `models/speaker-identification/ecapa/ecapa-speaker-v1.onnx` |
| Transcription | [onnx-community/whisper-large-v3-turbo](https://huggingface.co/onnx-community/whisper-large-v3-turbo/tree/main) | Root: `generation_config.json`, `vocab.json`<br>[`onnx/`](https://huggingface.co/onnx-community/whisper-large-v3-turbo/tree/main/onnx): `encoder_model.onnx`, `encoder_model.onnx_data`, `decoder_model.onnx` | `models/transcription/whisper-large-v3-turbo/`, preserving the `onnx/` subdirectory |

Use explicit absolute paths to these artifacts in private VoiceFoundry
configuration. Do not commit model files, enrollment audio, access tokens, or
machine-specific configuration.

## ECAPA compatibility

The ECAPA adapter binds graph inputs by order, not by name. A compatible graph
must expose:

1. A Float32 `[batch,frames,80]` feature tensor.
2. A Float32 `[batch]` relative-length tensor.
3. A Float32 embedding output whose final dimension is 192.

The verified vedk00 graph names these tensors `features`, `feature_lens`, and
`embedding`. Its SHA-256 is
`F46380BBAEDDB929FB3A10AB63A4B1877A50E3D1E5FDD55A1B618D5651D3F64E`.
It passed VoiceFoundry's ONNX metadata inspection and the complete M5 synthetic
embedding, speaker-match, and persistence smoke. The package's separate
`fbank-80x201-f32.bin` is not required because VoiceFoundry computes its own
SpeechBrain-compatible filter-bank features.

The losfen and vedk00 files are alternative exports and may coexist in this
directory. Select the intended file through the explicit model-path setting;
do not overwrite one export with the other. `preprocess_config.json` documents
the losfen preprocessing contract but is not loaded by the current worker.

After downloading any candidate model, validate it with:

```powershell
.\scripts\Test-VoiceFoundry.ps1 -Milestone M5 -NoBuild -M5ModelPath <model-path>
```

File presence alone is not proof that an ONNX graph is compatible or that its
quality is acceptable. Record the source revision and SHA-256 separately and
complete the corresponding smoke and representative-data validation before
using a model in a production profile.
