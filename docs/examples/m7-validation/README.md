# M7 validation package

This directory is the example layout for M7 evaluation. Copy it to a private
validation workspace and add authorized audio, enrollment audio, reference
labels, and completed processing runs.

The evaluator reads the manifest and profile, then compares the persisted
`vad.json`, `diarization.json`, `speaker-matches.json`, and
`transcription.json` files below each case's `runs/<case-id>/` directory.
Reference labels may declare explicit `excluded_intervals` for known unlabeled
regions such as opening and ending themes. The evaluator clips all predicted
stage intervals at those boundaries and omits the excluded time from scoring;
do not infer exclusions from arbitrary long pauses in dialogue.
Set `diarization.exclude_overlapping_speech` in a versioned profile when DER
should omit only the exact slices containing multiple simultaneous reference
speakers. Whole turns marked as overlapping are not discarded.
It writes `metrics.json` beside each run and `m7-report.json` plus
`m7-report.md` below `reports/`.

Run it from the repository root after the M1-M6 artifacts exist:

```powershell
dotnet run --project VoiceFoundry.App -- --m7-evaluate <validation-root>\manifest.json
```

Calibration cases may be used to select thresholds. Do not tune the profile
after inspecting a `locked-test` result. Make a new profile version when the
rules change.
