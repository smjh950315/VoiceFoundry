# Local assets

Keep private inputs outside source control. Use one asset root per environment
and run the commands below from the repository root in PowerShell 7.

| Path relative to the asset root | Contents |
| --- | --- |
| `models/` | Complete [model bundles](../models/README.md), including tokenizers, configuration and ONNX external data |
| `samples/` | Test media, subtitles and experimental speaker models |
| `representative-validation/` | Archived calibration inputs, enrollment, labels, runs, review clips and reports |
| `profiles/` | Private profiles with relocated paths for current use |
| `working/` | New experiments and generated caches |
| `migration/` | Private file inventories, SHA-256 manifests and verification evidence |

## Select the asset root

For a session override, set the absolute path to the directory **containing**
`models`. Replace this example with a directory accessible to the process.

```powershell
$env:VOICEFOUNDRY_ASSETS_ROOT = 'D:\VoiceFoundryAssets'
$assets = & .\scripts\Get-VoiceFoundryAssetRoot.ps1
Get-Item -LiteralPath (Join-Path $assets 'models\transcription\whisper-large-v3-turbo\onnx\encoder_model.onnx_data')
```

For a persistent workspace default, put the absolute root on one line in
`config/local/assets-root.txt` (UTF-8, without quotes). The directory is
Git-ignored. A mapped drive may only be visible to the account and session
that mounted it. Check access under the account running VoiceFoundry.

`Test-VoiceFoundry.ps1`, `Run-M6Transcription.ps1` and
`Replay-Community1Clustering.ps1` select model paths in this order.

1. An explicit model argument to the script.
2. The process environment variable `VOICEFOUNDRY_ASSETS_ROOT`.
3. The workspace file `config/local/assets-root.txt`.
4. The repository root when neither override is configured.

An invalid or inaccessible configured root stops default resolution. Check the
mount and overrides before diagnosing missing model files. Explicit input media,
Python environments, M7 manifests and output directories remain separate.

## Configure App and Web

Both hosts read absolute paths from a private JSON overlay. Changing the
PowerShell root leaves those paths unchanged. Use an existing
`config/local/voicefoundry.assets.json` or adapt the
[quality profile](../config/profiles/quality.example.json) in that ignored
directory. Set the model and enrollment paths, speaker target, providers and
automatic stage. Review any storage, checkpoint, authentication and validation
settings in the example before use. See [configuration](configuration.md).

```powershell
$assets = & .\scripts\Get-VoiceFoundryAssetRoot.ps1
$profile = (Resolve-Path -LiteralPath '.\config\local\voicefoundry.assets.json').Path
$job = Join-Path ([IO.Path]::GetTempPath()) "VoiceFoundry-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Path $job | Out-Null
dotnet run --project VoiceFoundry.App -- --run-pipeline `
  (Join-Path $assets 'samples\case-002.mkv') "$job\catalog.sqlite" "$job\pipeline" $profile
```

Use an authorized input that exists in your store. For Web, pass
`--voicefoundry-config` as shown in the [Web guide](management-web.md).
Asset selection does not relocate the Web database, uploads or job outputs.
For a readiness test, set all four `VoiceFoundry:Storage` paths to a fresh
test directory and use an isolated build. Check `/health/ready` for the
selected providers. Model loading and representative quality are separate checks.

## Preserve validation evidence

Treat the archived tree as read-only. Historical profiles, frozen protocols,
SQLite rows and provenance can contain earlier absolute paths. Use relocated
profiles for new runs. Supply explicit paths to Python tools and create fresh
protocols for new experiments. Keep the internal layout of every model bundle,
especially Whisper's ONNX graph and external weights.

For [M7](representative-validation-handoff.md), work from a separate copy of the
manifest and the run artifacts it selects. Point the profile, audio, labels and
enrollment at the verified inputs. Keep relative paths intact or resolve them
against the original manifest directory. The evaluator writes `metrics.json`
inside each run even if you specify a separate report path.

## Verify or restore a migrated store

Check the private migration record for the trusted SHA-256 of
`migration/source-sha256.json`. Each entry maps a repository-relative
`source` to an asset-root-relative `target`, plus its byte count and SHA-256.
For example, to verify one model against the trusted manifest after checking
the manifest digest, run the following from the repository.

```powershell
$assets = & .\scripts\Get-VoiceFoundryAssetRoot.ps1
$manifest = Join-Path $assets 'migration\source-sha256.json'
$entries = Get-Content -LiteralPath $manifest -Raw | ConvertFrom-Json
$model = 'models/separation/htdemucs/htdemucs.onnx'
$entry = @($entries | Where-Object target -eq $model)
if ($entry.Count -ne 1) { throw 'Expected a single model entry.' }
$file = Get-Item -LiteralPath (Join-Path $assets $model)
if ($file.Length -ne $entry[0].bytes -or
    (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash -ne $entry[0].sha256) {
    throw 'Asset verification failed.'
}
```

To restore, stop writers and use a long-path-aware tool. Verify each selected
target before copying it back to its recorded source. Restrict paths to the
three original asset trees, skip existing files and stop on conflicts. The
validation tree maps back to `.dotnet/representative-validation/`. Recheck
all restored hashes and sizes, then update the root and private host paths.
Retain the external copy until the restored workflows pass. An inventory
cannot recover lost bytes, so keep an independent backup of irreplaceable inputs.
