# M7 validation package

This directory is the example layout for M7 evaluation. Copy it to a private
validation workspace and add authorized audio, enrollment audio, reference
labels, and completed processing runs.

The evaluator reads the manifest and profile, then compares the persisted
`vad.json`, `diarization.json`, `speaker-matches.json`, and
`transcription.json` files below each case's `runs/<case-id>/` directory.
It writes `metrics.json` beside each run and `m7-report.json` plus
`m7-report.md` below `reports/`.

Run it from the repository root after the M1-M6 artifacts exist:

```powershell
dotnet run --project VoiceFoundry.App -- --m7-evaluate <validation-root>\manifest.json
```

Calibration cases may be used to select thresholds. Do not tune the profile
after inspecting a `locked-test` result. Make a new profile version when the
rules change.
