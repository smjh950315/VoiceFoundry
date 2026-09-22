# VoiceFoundry configuration profiles

`voicefoundry.base.json` is the portable configuration baseline loaded by the
App durable-pipeline command. `VoiceFoundry.Web` uses its standard
`appsettings.json` production profile and complete
`appsettings.Development.json` local profile instead. Files in `profiles` are
optional overlays supplied with `--voicefoundry-config`.

- `community1.example.json` demonstrates Community-1 model paths and a reusable
  CPU execution profile.
- `quality.example.json` shows every machine-specific value required through
  Quality. Copy it outside source control before replacing example paths.

Machine-local overlays may be stored under `config/local`; that directory is
ignored by Git. Passwords should remain in environment variables or a secret
store rather than JSON.
