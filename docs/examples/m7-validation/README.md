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
In full-diarization review data, `speaker_count_matches` compares only the
number of distinct identities. Also inspect `matched_speaker_count`,
`unmatched_reference_speakers`, and `unmatched_predicted_speakers` under
`review.diarization`: equal counts can still conceal missed speakers and
spurious predicted identities. These review fields do not change the gate.
An identity counts as matched when its one-to-one mapping has positive scored
overlap; inspect `speaker_mappings[].overlap_seconds` and DER to judge how much
of that speaker was actually recovered.

Run it from the repository root after the M1-M6 artifacts exist:

```powershell
dotnet run --project VoiceFoundry.App -- --m7-evaluate <validation-root>\manifest.json
```

Calibration cases may be used to select thresholds. Do not tune the profile
after inspecting a `locked-test` result. Make a new profile version when the
rules change.

For local review, import a schema-v3 M7 report into the subtitle annotator
after opening the matching video/subtitle annotation. It can export exact M4
diarization error intervals and timed M6 transcript differences as CSV or a
resumable review JSON. The same files can be created without opening the Web
page:

```powershell
node scripts/Export-M7ReviewQueue.mjs <m7-report.json> <case-id> <private-output-directory> [annotation.json]
```

The CLI export records the source report SHA-256; the browser records it when
Web Crypto is available. It is review evidence, not a new
label set: edit and export annotations separately, then regenerate M7 labels
and reports through the controlled calibration workflow. Do not use locked-test
reports for iterative label/model tuning.

For matched M6 text differences, the reviewer may classify a confirmed
same-reading, same-meaning orthographic difference (`reading_equivalent`) or
punctuation/formatting-only difference (`format_only`). These decisions require
listening and context; a same-sounding word with the wrong meaning is still a
transcription error. They are not inferred from text normalization. M4 errors
and missing/unexpected M6 predictions keep
the existing decisions. Review JSON/CSV preserves the selected decision, while
the original reference/prediction and M7 CER remain unchanged.
