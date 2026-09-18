# VoiceFoundry configuration profiles

`voicefoundry.base.json` is the portable configuration baseline loaded by Web
and the App durable-pipeline command. Files in `profiles` are overlays: they contain only values
that differ from the baseline and are supplied with `--voicefoundry-config`.

- `development.json` disables model-backed separation and stops after the
  deterministic single-speaker development stage.
- `community1.example.json` demonstrates Community-1 model paths and a reusable
  CPU execution profile.
- `quality.example.json` shows every machine-specific value required through
  Quality. Copy it outside source control before replacing example paths.

Machine-local overlays may be stored under `config/local`; that directory is
ignored by Git. Passwords should remain in environment variables or a secret
store rather than JSON.
