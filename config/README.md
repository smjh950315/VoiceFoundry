# VoiceFoundry configuration profiles

`voicefoundry.base.json` is the portable configuration baseline loaded by the
App durable-pipeline command. `VoiceFoundry.Web` uses its standard
`appsettings.json` production profile and complete
`appsettings.Development.json` development profile instead.
`appsettings.local.json` exposes every supported structured Web property with
safe local defaults for interactive testing. Files in `profiles` are optional
overlays supplied with `--voicefoundry-config`.

- `community1.example.json` demonstrates Community-1 model paths and a reusable
  CPU execution profile.
- `quality.example.json` shows every machine-specific value required through
  Quality. Copy it outside source control before replacing example paths.

Git ignores `config/local/`. See [local assets](../docs/local-assets.md)
for the PowerShell root in `local/assets-root.txt` and the separate App and
Web overlay in `local/voicefoundry.assets.json`. Store passwords in
environment variables or a secret store.
