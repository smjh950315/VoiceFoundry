# Short-fragment assembly: batch 2

This batch diagnoses M4 fragmentation and constructs continuous multi-turn
candidates offline. Production workers, configuration, databases, and the Batch 1
inputs are unchanged. Human approval of a pair is never inherited by a larger
group. Exact crop boundaries and whole-group suitability require new review.

Execution completed on 2026-09-24: both official references finished, six fixed
candidate configurations were compared, and 14 listening ranges covering 15 focus
pairs were generated. All 14 new group decisions are initially pending. The later
Batch 1 review revision has been rescored separately; it is **not** a Batch 2
whole-group review. The original page still contains the historical pair labels.

## Current interpretation after revised Batch 1 review

The revised review exported at 2026-09-24 12:29:01 UTC has source SHA-256
`a4ff22488211383e3e227c1a26313d8f62b8eeac7006597241f99ddeeb4ca9b5`.
Derived results are in `review-revisions/20260924-a4ff22488211/` inside this batch.
The original protocol, 478 candidate records, references, results, review samples,
and browser page are preserved. No model or candidate generation was rerun.

| Backend / maximum gap | Groups | Positive pairs covered / 16 | Negative pairs covered / 17 | Blocked positives covered / 9 | Pending pairs covered / 4 |
|---|---:|---:|---:|---:|---:|
| Current M4 / 0.2 s | 24 | 2 | 1 | 0 | 0 |
| Current M4 / 1.0 s | 104 | 6 | 7 | 0 | 0 |
| Official regular / 0.2 s | 50 | 6 | 2 | 4 | 1 |
| Official regular / 1.0 s | 125 | 10 | 8 | 4 | 2 |
| Official exclusive with regular overlap veto / 0.2 s | 50 | 6 | 2 | 4 | 1 |
| Official exclusive with regular overlap veto / 1.0 s | 125 | 10 | 8 | 4 | 2 |

All four pending pairs are excluded from the positive/negative denominators,
including pairs previously labelled merge. No setting jointly covers any of the
three reject_mixed labels; those labels are not proof of the acoustic cause.
These counts measure pair enclosure only, not whole-group precision or training
suitability. Missing words and a following speaker can remain inside a merge-labelled
example. Existing candidate spans and the fixed 80%-per-turn mapping are unchanged.

The four blocked positives now covered by official output are case-001 turns
0305–0306 and 0424–0425, and case-002 turns 0018–0019 and 0193–0194. The count is
still four but membership changed: case-002 turns 0310–0311 are now pending with a
note to exclude a sigh, while 0018–0019 are newly positive but explicitly incomplete.
Do not describe these as four approved training rescues.

Case-002 turns 0319–0321 still map to an official model span below one second.
The revised notes say the ending `たっけ` was cut off. This does **not** establish
that the complete utterance is below one second; inspect a wider source range.

Applying the original focus rule to the revised labels adds four pair IDs. Three
lack a range in the existing listening queue:

- case-001 turns 0136–0137, approximately 400.255–401.205 s.
- case-002 turns 0018–0019, approximately 65.059–65.365 s.
- case-002 turns 0301–0302, approximately 889.745–892.003 s.

The fourth, case-002 turns 0422–0423, lies in existing sample
`case-002-group-13c7710338b5`; its revised negative label must be used there.
These times are existing raw pair ranges, not approved cuts. A future refreshed
listening queue must include the three missing ranges and revised notes while
preserving any existing group-review progress. The old page was not overwritten
or treated as a current complete sample. Case-001 turns 0100–0101 and 0142–0143,
and case-002 turns 0099–0100 and 0310–0311 leave the original focus rule; historical
samples remain available for diagnosis rather than silently being deleted.

The next review should establish complete speech and speaker boundaries before
M5/M6 reruns on any repaired cuts. The revision comparison verified 41 distinct
input hashes and reproduced all six original scores before applying new labels.
The detailed Chinese comparison and original notes are in the latest Batch 1
`human-review/20260924-a4ff22488211/revision-report.md`.

## Scope and frozen evidence

- Calibration only: case-001 and case-002.
- Baseline: `short-min1-20260924-001` inherited audio and raw M4 turns.
- Parent experiment: `short-fragment-batch1-20260924-004` and human review
  `20260924-38eb5ec04965` (37 decisions).
- The archived experiment is under `representative-validation/calibration/experiments/short-fragment-batch2-20260924-001/` in the [asset store](local-assets.md).
- `protocol.json` records the original inputs, model files, reference runner,
  execution settings, candidate limits, and review focus. Its hash was recorded in
  `protocol.freeze.json` before the reference runs completed.
- The prior case-001 official reference used a different WAV hash. PCM comparison
  also found sample differences, not just a different header. This batch therefore
  reruns both official references with the exact respective baseline WAV files.
- Both cases use the same local Community-1 model/configuration tree and no
  speaker-count constraint. The explicit project-local pyannote environment uses
  CPU execution, offline model loading, and OMP/MKL thread limits of four.
- No Smart Turn, M5 speaker identification, M6 transcription, M8 alignment, or
  full M7 evaluation is rerun. These are M4/candidate diagnostics, not DER/CER or
  end-to-end acceptance results.

## Candidate construction

The fixed comparison has six configurations: current M4, official regular, and
official exclusive, each with maximum gaps of 0.2 and 1.0 seconds. Exclusive always
uses actual regular overlap intervals as hard barriers; it cannot erase overlap
by assigning a single speaker to simultaneous speech.

1. Partition each model's turns at actual overlap and exclusion boundaries.
2. Keep intervals with exactly one active model label. Merge touching intervals
   with the same label, then extend sequentially across the configured gap while
   retaining that label and a maximum 20-second span.
3. Apply the one-second minimum **after assembly**, using speech duration rather
   than the span including pauses. Never bridge an overlap or excluded interval.
4. Retain groups that cover at least 80% of an original local M4 short turn.
   An official group can consist of one already-continuous official turn while
   covering several fragmented local turns.
5. Read audio directly from the continuous original source range. Do not splice
   separate waveform pieces or remove natural pauses.

Subtitle/speaker references and human decisions are attached only after candidate
generation. They do not determine candidate boundaries, labels, or thresholds.
Exclusions are the explicit authorized scoring/candidate scope, not model tuning.
The conservative greedy span limit can split a long run; it is not a sentence
boundary estimator. No claim is made that it finds every possible valid group.

Regular overlap is determined from simultaneous differently labeled turns, rather
than rejecting every second of a long turn whose `overlap` flag is true somewhere.
This retains safe portions around the detected overlap while preserving the
overlap itself as a hard barrier. It is an offline behavior being evaluated here,
not a change to the production overlap policy.

## Historical comparison using the first Batch 1 export

The following table and original listening selection document the frozen run,
not the current review. Use the revised interpretation above for current claims.

| Backend / maximum gap | Candidate groups | Positive pairs covered / 15 | Negative pairs covered / 22 | Previously blocked positives covered / 10 |
|---|---:|---:|---:|---:|
| Current M4 / 0.2 s | 24 | 1 | 2 | 0 |
| Current M4 / 1.0 s | 104 | 4 | 9 | 0 |
| Official regular / 0.2 s | 50 | 4 | 5 | 3 |
| Official regular / 1.0 s | 125 | 8 | 12 | 4 |
| Official exclusive with regular overlap veto / 0.2 s | 50 | 4 | 5 | 3 |
| Official exclusive with regular overlap veto / 1.0 s | 125 | 8 | 12 | 4 |

The two explicit mixed/overlap negatives are not jointly covered by any policy.
The other negative pairs remain real separation constraints: the official backend
recovers some fragmentation while still producing groups that are too broad.
No tested combination qualifies for production assembly.

The four previously blocked positives covered by the official 1-second policy are
case-001 turns 0305–0306 and 0424–0425, and case-002 turns 0193–0194 and 0310–0311.
The two pairs around case-002 turns 0319–0321 become a single official label but
the resulting model span remains below one second; label repair alone does not
make it eligible under the current duration requirement. Revised notes now report
truncated speech, so the original whole-utterance interpretation is withdrawn.

The Chinese `report.md` and machine-readable `results.json` in the output directory
contain the executed counts and per-pair diagnosis. A candidate "covers a pair"
when its continuous time range covers at least 80% of **each** original turn.
This allows for small differences in model boundaries; it is not a precise crop
approval or proof that the model recognized all speech inside the range.

- Covering one of the 15 positive pairs indicates recovery potential.
- Covering one of the 22 negative pairs violates an existing separation decision.
- Neither measure is whole-group precision. A candidate can contain an approved
  pair and still add an unreviewed speaker or extra utterance outside that pair.
- Pairs may share raw turns. Candidate configurations also overlap. Do not add
  these counts together as unique rescued utterances or training seconds.
- Speaker IDs belong to each backend independently; `speaker-1` in two different
  outputs does not imply the same person.

## Original listening queue

The focus is all ten previously guard-blocked positive pairs, the `まあいい`
anchor, both Smart Turn false positives, and both `reject_mixed` controls. Identical
listening ranges are deduplicated while retaining every source pair ID.

When possible the page presents a whole candidate, preferring regular output and
the smaller gap. Otherwise it presents a local continuous island for diagnosing
label changes or short duration, or the original pair if no safe extension exists.
Label-conflict islands are **listening diagnostics**, never automatically eligible
training candidates. Their selection uses the known Batch 1 review focus and is
not a blind validation sample.

Each card includes the continuous crop, two seconds of surrounding context on each
side (bounded by the source), optional corrected start/end times, and a new group
decision: usable single speaker, needs splitting, mixed/overlap, too short, or
uncertain. Old pair decisions and model timelines are collapsed by default.
Context is for listening only and is not an exported training range.

The browser stores progress under a key containing the exact sample-file hash.
Export uses `review_kind: multi_fragment_group_v1`, includes protocol/sample
hashes, and preserves null boundaries. It flushes visible edits before exporting
and hides stale exports after a further edit. Notes are text only. The JSON must
be saved and returned to make the review durable; the page does not write to the
production database.

## Reproduction

Use a new empty experiment directory and copy the frozen `protocol.json` and
`protocol.freeze.json` there. These records refer to the exact private input files
and local model assets; do not edit their contents to substitute another dataset.
Use a new protocol and batch identifier for different inputs or settings.

```powershell
$assets = & .\scripts\Get-VoiceFoundryAssetRoot.ps1
$batch2Output = 'ABSOLUTE-PATH-TO-NEW-EXPERIMENT'
$env:OMP_NUM_THREADS = '4'
$env:MKL_NUM_THREADS = '4'
foreach ($caseId in @('case-001', 'case-002')) {
    & .dotnet/pyannote-community1/.venv/Scripts/python.exe -X utf8 `
      scripts/community1_reference.py `
      --pipeline-directory "$assets/models/pyannote-speaker-diarization-community-1" `
      --audio "$assets/representative-validation/calibration/runs/$caseId/short-min1-20260924-001/inherited/audio.wav" `
      --output-directory "$batch2Output/references/$caseId" `
      --device cpu --trust-pipeline-checkpoints
    if ($LASTEXITCODE -ne 0) { throw "Reference failed: $caseId" }
}
python -X utf8 scripts/short_fragment_groups.py --directory $batch2Output
python -X utf8 scripts/render_short_fragment_groups.py --directory $batch2Output
python -X utf8 -m unittest discover -s scripts -p 'test_short_fragment*.py'
```

The trusted-checkpoint option is used only for the existing explicitly selected
official local weights. Model downloads and automatic backend selection are not
part of this workflow. Reference outputs and analysis results refuse overwrites.
The renderer may refresh its derived HTML/report and corresponding asset hashes.

## Validation and next gate

The contract suite covers assembly before duration filtering, speech duration
excluding silence, label changes, exclusions within long turns, regular overlap
veto on exclusive output, pair-versus-group approval, and gap/span bounds, plus
the Batch 1 inference/review contracts. Data checks must also verify exact source
hashes, reference model-tree equality, continuous WAV frame counts, and coverage of
the full intended review focus.

Validation completed: all 17 contract tests passed; 62 file hashes were checked;
all 478 candidate records across the six configurations obey duration, span,
speaker, overlap, and exclusion constraints; all 28 review WAVs match the exact
original PCM frame ranges. The 14 unique listening ranges cover all 15 focus pairs.
Browser checks verified playback, persistence, invalid boundary feedback, case
filtering, notes preservation, and JSON export of all 14 pending records even with
only one case visible. Native accessibility activation of an audio control crashed
one test tab; playback was subsequently verified using the player's keyboard control.

The next gate is whole-group listening and acoustic crop review. Production M4b
remains disabled until those decisions and independent fixed-policy validation
support it. This batch alone does not justify loosening speaker guards, changing
Smart Turn thresholds, or replacing the production M4 backend.
