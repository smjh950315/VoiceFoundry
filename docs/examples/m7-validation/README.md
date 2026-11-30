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
dotnet run --project VoiceFoundry.Validation.Workflow -- --m7-evaluate <validation-root>\manifest.json
```

Calibration cases may be used to select thresholds. Do not tune the profile
after inspecting a `locked-test` result. Make a new profile version when the
rules change.

For local review, open the separate **M7 覆核** page and import a schema-v3 M7
report or a previously exported review JSON. A matching video is needed for
playback; subtitle or annotation JSON is optional, read-only context. It can export exact M4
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

For very short M4 errors, use **播放前後文** to hear 1.5 seconds before and after
the exact error. The player bar highlights the original interval; the expanded
playback window and duration sorting are review aids only and do not change
the interval in JSON/CSV or DER. If the speaker or speech/non-speech boundary
remains impossible to judge, choose the M4-only `uncertain_short` decision and
optionally explain in the note rather than excluding all short intervals.
The queue initially hides M4 errors shorter than 0.1 seconds; set the threshold
to zero to reveal them. For a containing M6 reference segment shown on a
speaker-confusion card, listen to its full interval before confirming that only
its named speaker talks throughout. A confirmed check hides only fully
contained M4 speaker-confusion errors with the same reference speaker when the
M6-coverage filter is enabled. It never hides missed speech or false alarms,
and it never changes their decisions or DER. The confirmation is saved in the
review JSON; legacy v1 review JSON can still be imported but cannot supply
confirmation candidates omitted from its original export.

A mixed-speaker M6 interval must not be confirmed merely because its tail
has only one remaining speaker. Mark such an interval as
`overlap_needs_isolation`, note each speaker's end time, and export the
isolated-speaker review worklist for a separate audio-track workflow. The
M7 review tool does not generate or review isolated per-speaker tracks.

For any M6 text difference, including a missing or unexpected prediction, the
reviewer may mark `cross_cue_boundary` when the words are actually present in
an adjacent ASR/subtitle segment but their boundaries differ. Note the related
subtitle cue IDs and M6 item IDs; a genuinely missing or invented word is not
just a boundary difference. For matched M6 text differences, the reviewer may
also mark a confirmed same-reading, same-meaning orthographic difference
(`reading_equivalent`), punctuation/formatting-only difference (`format_only`),
or work-specific proper-noun spelling difference (`proper_noun_orthography`).
For the latter, confirm the same spoken entity and reading, and note the
canonical spelling and recognized form. A same-sounding word with a different
meaning or entity remains a transcription error. These categories require
listening and context; they are not inferred from text normalization. M4 errors
retain the existing decisions. Review JSON/CSV preserves the selected decision
and note, while the original reference/prediction and M7 CER remain unchanged.
