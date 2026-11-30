# Short-fragment assembly: batch 1

The offline experiment is complete. The latest human review revises 11 decisions:
33 of 37 pair decisions are currently scored, with four pending. Exact acoustic
crop boundaries remain unreviewed (all optional start/end fields were left blank).
The evaluated policies still make incorrect merge proposals, so these results do
**not** approve automatic assembly in the production pipeline. No production worker,
configuration, database, or previous case result was changed, and M1–M9 were not rerun.

## Scope and evidence

- Cases: case-001 and case-002, calibration only.
- Baseline: `short-min1-20260924-001`, reusing its exact audio, M4 turns, and frozen
  `evaluation/labels.json`. Editable subtitle annotations are not evaluation truth.
- Final experiment: `.dotnet/representative-validation/calibration/experiments/short-fragment-batch1-20260924-004/`.
- Artifacts: `manifest.json`, `frozen-inputs.json`, `candidates.json`, `results.json`,
  `requirements.lock.txt`, `report.md`, `review.html`, `review-assets.json`,
  `clips/`, and `context-clips/`.
- Current human review: `human-review/20260924-a4ff22488211/` inside the final
  experiment; previous review `20260924-38eb5ec04965/` is retained as history.
  Each contains byte-preserved `source-review.json`, `assessment.json`, `report.md`,
  and `provenance.json`. The latest also has `revision.json`, `revision-report.md`,
  and `revision-provenance.json` covering changed decisions, notes, and Batch 2.
  Original experiment artifacts remain unchanged.
- 451 adjacent candidate pairs: 207 from case-001 and 244 from case-002.
- 37 deterministic, stratified review samples: 12 same-cue fragments, 8 potential
  cross-speaker pairs, 6 overlap cases, 5 potentially complete short utterances,
  and 6 uncertain cases. The user-reported case-001 cue 16 is always included.
- All 28 frozen source/model files matched their hashes before and after inference.

The categories are proxies derived from existing subtitle/speaker labels, **not**
new human-approved merge decisions. In particular, one subtitle can contain several
utterances, and subtitle boundaries are not precise acoustic boundaries. An isolated
complete short utterance is not automatically a negative merge example.

## Model and fixed procedure

[Smart Turn v3.2](https://github.com/pipecat-ai/smart-turn) is an end-of-turn
classifier, not a speaker verifier or a dataset assembly model. Official inference
and preprocessing references were retained with their BSD-2-Clause license in the
local model directory. The runner uses ONNX Runtime directly; it does not execute
the downloaded example scripts or download any models during inference.

- Model repository: `pipecat-ai/smart-turn-v3`.
- Revision: `f766f81d3cfdf7737ac64aad813d91bbfd56bf93`.
- File: `smart-turn-v3.2-cpu.onnx`, 8,679,182 bytes.
- SHA-256: `2bb026316b14a660486a75b1733cd3fbab8c2fd0314dc9af7be49f8cca967e4f`.
- Reference-code revision: `4786657e242dfe77dd138699ac564ee074a2a543`.
- CPUExecutionProvider; sequential execution; one intra-op and one inter-op thread.
- Input: mono 16 kHz PCM, soxr HQ resampling, last 8 seconds or left-zero-padding,
  official WhisperFeatureExtractor settings including `do_normalize=True`.
- Model tensor: Float32 `[batch,80,800]`; output `[batch,1]` is already a completion
  probability despite being named `logits`. Do not apply another sigmoid.
- Fixed completion threshold: 0.5, matching the official sample. No threshold sweep.
- Two input profiles: accumulated contiguous same-M4-label context, and the left
  turn alone. The latter is a sensitivity probe; very short inputs are outside the
  model's recommended usage.
- Endpoint crop includes at most 0.2 seconds of the following gap and never goes
  beyond the next M4 start for non-overlapping pairs. Reference labels never affect
  inference crops or policy decisions.

Candidate selection admits gaps from -0.5 to 1 second, spans up to 20 seconds, and
at least one raw turn shorter than 1 second. Existing excluded intervals are omitted.
Every merge policy requires a matching M4 label, no M4 overlap/other-label intrusion,
a nonnegative gap (1 microsecond floating-point tolerance), and at least 1 second
of combined turn duration. Pairs are evaluated independently, not recursively
assembled into a final dataset.

## Original proxy results (before human review)

Results below use the accumulated-M4-context input profile. These historical risk
counts come from reference annotations; the later human decisions below take
precedence for the 37 reviewed pairs. The other candidates remain unreviewed.

| Policy | Proposed pairs | Same-cue positives | Cross-speaker concerns | Overlap concerns | Uncertain proposals |
|---|---:|---:|---:|---:|---:|
| Conservative rules, gap <=0.2 s | 23 | 8 | 8 | 0 | 7 |
| Matched-window rules, gap <=1 s | 156 | 29 | 60 | 6 | 61 |
| Smart Turn + same guards, gap <=1 s | 60 | 13 | 21 | 2 | 24 |
| Conservative rules OR Smart Turn expansion | 71 | 16 | 25 | 2 | 28 |

Of 108 same-cue positive proxies, only 29 pass the shared M4/overlap/duration guards.
The remaining 79 must not be counted as classifier failures. The classifier reduces
proposals relative to the 1-second matched control, but also drops positive proxies.
Compared with the 0.2-second conservative baseline, expanding with the classifier
does not meet the no-added-cross-speaker-risk criterion.

For case-001 cue 16, the completion probability is **0.044269 with M4 context**
versus **0.704021 for the isolated short turn**. The first input contains both momo
and target according to the reference. Human review subsequently approved this
pair for merging. The context-dependent disagreement remains, and neither precise
audio boundaries nor an actual training-data rescue has been validated.

600 unique inference windows took 19.40 seconds including audio preparation and
short review-clip generation on this machine. Median feature preparation was
7.16 ms/window and median warm ONNX inference was 22.48 ms/window. This is not a
measurement of total M5/M6 savings. Wider context clips were generated separately.

## Current human review: revised export

The user re-exported the **Batch 1 offline review** at 2026-09-24 12:29:01 UTC.
Source SHA-256: `a4ff22488211383e3e227c1a26313d8f62b8eeac7006597241f99ddeeb4ca9b5`.
The manifest and exact 37 IDs match; 11 decisions changed, 24 rows have a changed
decision or note, and 22 rows now contain notes. Timestamp-only edits do not count.

| Case | Merge | Keep separate | Reject mixed | Pending |
|---|---:|---:|---:|---:|
| case-001 | 9 | 7 | 1 | 2 |
| case-002 | 7 | 7 | 2 | 2 |
| Total | 16 | 14 | 3 | 4 |

Pending rows replace their previous decisions; they never inherit old labels or
count as negatives. Scores use 16 positive and 17 negative pairs. Saved predictions
and thresholds remain unchanged. Agreement here concerns pair labels, not the
completeness or cleanliness of training crops.

| Policy, accumulated M4 context | Agreements on merge | Disagreements on merge | Missed positive pairs | Precision | Recall |
|---|---:|---:|---:|---:|---:|
| Current no-assembly baseline | 0 | 0 | 16 | N/A | 0.0% |
| Conservative rules, gap <=0.2 s | 2 | 1 | 14 | 66.7% | 12.5% |
| Matched-window rules, gap <=1 s | 7 | 8 | 9 | 46.7% | 43.8% |
| Smart Turn + same guards | 4 | 2 | 12 | 66.7% | 25.0% |
| Conservative rules OR Smart Turn | 5 | 3 | 11 | 62.5% | 31.2% |

Nine positive pairs fail the shared guards; eight have combined speech below one
second and eight have different M4 labels (reasons overlap). Smart Turn finds four
of the seven eligible positives. Both Smart Turn false positives and the approved
`まあいい` pair remain unchanged. The left-only profile finds three positives and
two negatives, for 60% precision and 18.75% recall.

Notes qualify the labels and direct the next work:

- Case-002 turns 0018–0019 remain incomplete even after joining. Several other
  merge positives explicitly report missing words at the crop boundary.
- Case-002 turns 0301–0302 are marked merge but contain the next speaker at the
  tail. Keep the raw pair label for scoring; the existing crop is not approved.
- Case-002 turns 0310–0311 are pending, with an explicit note to exclude a sigh.
  Remove them from recovery claims. Preserve that note without inventing an exact
  production exclusion interval or changing the exported decision.
- Case-001 turns 0168–0169 and 0313–0314 report absent reference text; check the
  audio/text correspondence before using those words for alignment.
- Case-002 turns 0422–0423 are marked reject_mixed but the note says too short.
  Treat them as a negative pair without inferring a confirmed acoustic cause.

These are interpretations of the supplied notes, not new listening verification.
No acoustic boundaries were provided. Fix sentence completeness and speaker edges
before treating any assembled candidate as training material. Batch 2 saved groups
were rescored against this revision; its original queue contains historical labels
and lacks three newly relevant listening ranges (see Batch 2 documentation).

The import rechecked all 28 registered source/model files. The revision comparison
verified 41 distinct file hashes and reproduced all six original Batch 2 scores
before scoring the new labels. No inference, candidate generation, or case rerun
was necessary. Old review exports and browser progress were preserved.

## Historical human review: first export

The following results describe only the superseded first export. Use the revised
export above for current conclusions; frozen Batch 2 originally used this version.

The user exported the review on 2026-09-24 at 09:28:04 UTC. Its manifest hash and
exact sample ID set match the registered 37 samples; there are no duplicate,
missing, unknown, pending, or uncertain decisions. Source JSON SHA-256:
`38eb5ec04965fc66de2afca8e2c2f4c91244a5347e3a80b65732ffd0b59cb60e`.
All 28 original source/model file hashes were rechecked during import.

| Case | Merge | Keep separate | Different speakers / overlap: do not merge |
|---|---:|---:|---:|
| case-001 | 8 | 10 | 1 |
| case-002 | 7 | 10 | 1 |
| Total | 15 | 20 | 2 |

Saved policy decisions were rescored without rerunning inference or adjusting any
threshold. Both negative decisions count as false positives if a policy proposes
merging them, but `keep_separate` is not an explicit new cross-speaker label.

| Policy, accumulated M4 context | Correct merges | Incorrect merges | Missed mergeable pairs | Precision | Recall |
|---|---:|---:|---:|---:|---:|
| Current no-assembly baseline | 0 | 0 | 15 | N/A | 0.0% |
| Conservative rules, gap <=0.2 s | 1 | 2 | 14 | 33.3% | 6.7% |
| Matched-window rules, gap <=1 s | 5 | 10 | 10 | 33.3% | 33.3% |
| Smart Turn + same guards | 4 | 2 | 11 | 66.7% | 26.7% |
| Conservative rules OR Smart Turn | 4 | 4 | 11 | 50.0% | 26.7% |

These are stratified calibration-sample results, not population error estimates
for all 451 candidates or held-out acceptance. Pairs sharing a raw turn are not
independent utterances and must not be counted as unique rescued clips.

Ten of the 15 positive pairs fail the shared guards. All ten have less than one
second of combined turn duration; nine also have different M4 speaker labels.
Some are only pieces of a larger continuous utterance. These ten are candidate
construction/guard limitations, not classifier false negatives. Of the five
eligible positives, Smart Turn finds four and misses case-001 turns 0094–0095
(completion probability 0.868822). Human approval there also illustrates why a
complete utterance does not necessarily require splitting a training sample.

Smart Turn's two incorrect proposals are case-001 turns 0019–0020
(55.671–57.674 s) and 0121–0122 (370.730–372.003 s). Both were marked
`keep_separate`; original references flag overlap and cross-speaker concerns,
respectively. The two explicit `reject_mixed` examples are blocked by every
tested policy. The OR policy adds two errors without adding a correct merge over
Smart Turn alone in this sample.

Using only the left turn yields three correct and two incorrect Smart Turn
proposals (60.0% precision, 20.0% recall); it loses the approved `まあいい` pair.
The model is therefore useful as an auxiliary completion signal, but the tested
combination does not qualify as an automatic assembly decision.

## Reproduction

Use a project-local Python environment. The exact resolved packages are in the
experiment's `requirements.lock.txt`; no global installation is required. Model
files must be supplied explicitly in the local model directory. Runtime inference
sets Hugging Face and Transformers to offline mode.

```powershell
python -X utf8 scripts/short_fragment_batch.py prepare `
  --calibration-root .dotnet/representative-validation/calibration `
  --baseline-run short-min1-20260924-001 `
  --model-directory models/turn-detection/smart-turn-v3.2 `
  --output .dotnet/representative-validation/calibration/experiments/NEW-RUN

& .dotnet/short-fragment-batch1/.venv/Scripts/python.exe -X utf8 `
  scripts/short_fragment_batch.py run `
  --output .dotnet/representative-validation/calibration/experiments/NEW-RUN

python -X utf8 scripts/render_short_fragment_review.py `
  --directory .dotnet/representative-validation/calibration/experiments/NEW-RUN

python -X utf8 scripts/evaluate_short_fragment_review.py `
  --directory .dotnet/representative-validation/calibration/experiments/NEW-RUN `
  --review PATH-TO-EXPORTED-REVIEW.json `
  --output .dotnet/representative-validation/calibration/experiments/NEW-RUN/human-review/NEW-REVIEW

python -X utf8 -m unittest discover -s scripts -p 'test_short_fragment*.py'
```

Preparation refuses to overwrite an experiment; inference refuses to overwrite
results and checks the frozen manifest and input hashes. Reproduction needs the
private calibration assets; these and downloaded weights remain ignored by Git.
Earlier experiment directories 001–003 are diagnostic artifacts, not additional
validation runs. The final reference source and numerical gap tolerance were fixed
in 004; no model threshold was tuned from their outputs.

## Review workflow and next gate

Open `review.html` through a loopback HTTP server. Each card includes the two raw
segments, their continuous source crop, a wider context player, optional boundary
fields, and a merge/separate/uncertain decision. Model suggestions are collapsed
by default. Progress is stored in that browser's localStorage. Export produces
visible JSON plus a download link; save that JSON to make the review durable.
The importer validates the schema, manifest, exact sample IDs, saved predictions,
and optional boundary values before writing a new result directory. It preserves
the source bytes and hashes every scoring input/output. Pending/uncertain rows are
excluded from binary metrics, and existing output directories cannot be overwritten.
Notes are inert data. Pair decisions do not modify reference speaker annotations.

Ten experiment/review tests passed. The original five cover reference-label isolation, no next-turn
lookahead, intervening-speaker rejection, exclusion preservation, numerical gap
tolerance, and simultaneous-speaker preservation (some share a test). The five
review tests cover exact batch/sample identity, optional boundaries, decision
validation, human-label scoring with unresolved rows excluded, and importing
without changing source bytes or frozen predictions. Browser
checks verified rendering, audio playback, filtering, progress update/reset, and
visible JSON export when the initial 37-sample page was pending. The first export
filled all decisions; the later revision leaves four pending, as described above.

Next, diagnose M4 speaker-boundary fragmentation and continuous candidates spanning
more than two raw turns. Compare speaker consistency before considering production
M4b; do not simply relax speaker guards or the one-second training-duration rule.
Keep Smart Turn as an auxiliary signal in that investigation, not the sole merge
gate. The current pair decisions do not authorize recursive group assembly.

Exact crop-boundary review is still required before these examples become training
cuts. A later batch can separately assess M8 acoustic alignment; neither Qwen3
ForcedAligner nor LiveKit was added here. No automatic M4b, model rerun, or threshold
change was performed in response to the review upload.

The subsequent [Batch 2](short-fragment-batch2.md) now contains fresh same-audio
official M4 comparisons, continuous multi-turn candidates, and a new whole-group
listening queue. Its original artifacts retain the first export's labels; the
separate revision assessment uses the latest Batch 1 decisions and notes.
