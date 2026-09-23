import assert from "node:assert/strict";
import test from "node:test";
import { createReviewQueue, filterReviewItems, linkReviewItemsToCues, reviewCases, reviewDecisionOptions, reviewQueueCsv, validateReviewQueue } from "../wwwroot/js/m7-review-core.mjs";

function report() {
    return {
        schema_version: 3, validation_set_id: "calibration-a", cases: [{
            case_id: "case-001", review: {
                diarization: { error_segments: [
                    { id: "diarization-00001", error_type: "speaker_confusion", start_seconds: 10.125123,
                        end_seconds: 10.875456, reference_speakers: ["target"],
                        predicted_speakers: ["speaker-2"], mapped_predicted_speakers: ["momo"] },
                    { id: "diarization-00002", error_type: "false_alarm", start_seconds: 20,
                        end_seconds: 20.5, reference_speakers: [],
                        predicted_speakers: ["speaker-3"], mapped_predicted_speakers: [] },
                ] },
                transcription_comparisons: [
                    { id: "reference-00001", status: "matched", start_seconds: 10, end_seconds: 11,
                        reference_text: "こんにちは", predicted_text: "こんにちは", reference_speaker: "target", predicted_speaker: "speaker-1" },
                    { id: "reference-00002", status: "matched", start_seconds: 11, end_seconds: 12,
                        reference_text: "元気？", predicted_text: "元気!", reference_speaker: "target", predicted_speaker: "speaker-1" },
                    { id: "reference-00003", status: "missing_prediction", start_seconds: 13, end_seconds: 14,
                        reference_text: "またね", predicted_text: null, reference_speaker: "momo", predicted_speaker: null },
                ],
            },
        }],
    };
}

test("M7 review queue preserves exact intervals and includes timed M4/M6 errors", () => {
    assert.deepEqual(reviewCases(report()), [{ caseId: "case-001", errorCount: 2 }]);
    const queue = createReviewQueue(report(), "case-001", "abc123");
    assert.equal(queue.items.length, 4);
    assert.deepEqual(queue.items.map(item => item.id), [
        "m4:diarization-00001", "m6:reference-00002", "m6:reference-00003", "m4:diarization-00002",
    ]);
    assert.equal(queue.items[0].startSeconds, 10.125123);
    assert.equal(queue.items[0].endSeconds, 10.875456);
    assert.deepEqual(queue.items[0].mappedPredictedSpeakers, ["momo"]);
    assert.equal(queue.items[1].type, "text_mismatch");
    assert.equal(queue.items[2].type, "missing_prediction");
    assert.equal(queue.sourceReportSha256, "abc123");
});

test("cue linking uses actual interval overlap and leaves gaps unmatched", () => {
    const queue = createReviewQueue(report(), "case-001");
    const linked = linkReviewItemsToCues(queue, [
        { id: 1, startSeconds: 9, endSeconds: 10.5 },
        { id: 2, startSeconds: 10.5, endSeconds: 11 },
        { id: 3, startSeconds: 20.5, endSeconds: 21 },
    ]);
    assert.deepEqual(linked.items[0].cueIds, [1, 2]);
    assert.deepEqual(linked.items.at(-1).cueIds, []);
    assert.deepEqual(queue.items[0].cueIds, []);
});

test("exported review state round trips and CSV retains precise times", () => {
    const queue = createReviewQueue(report(), "case-001", "a".repeat(64));
    queue.items[0].decision = "annotation_corrected";
    queue.items[0].note = '標註已修正, "桃"';
    queue.items[0].cueIds = [1, 2];
    assert.deepEqual(validateReviewQueue(JSON.parse(JSON.stringify(queue))), queue);
    const csv = reviewQueueCsv(queue);
    assert.match(csv, /10\.125123,10\.875456,00:00:10\.125,00:00:10\.875,1\|2/);
    assert.match(csv, /"標註已修正, ""桃"""/);
    queue.items[0].note = "=HYPERLINK(\"https://example.invalid\")";
    assert.match(reviewQueueCsv(queue), /'\=HYPERLINK/);
});

test("same-reading and format-only decisions apply only to matched M6 text differences", () => {
    const queue = createReviewQueue(report(), "case-001", "a".repeat(64));
    const m4 = queue.items.find(item => item.stage === "diarization");
    const mismatch = queue.items.find(item => item.type === "text_mismatch");
    const missing = queue.items.find(item => item.type === "missing_prediction");
    const options = item => reviewDecisionOptions(item).map(([value]) => value);
    assert.equal(options(m4).includes("reading_equivalent"), false);
    assert.equal(options(missing).includes("format_only"), false);
    assert.equal(options(mismatch).includes("reading_equivalent"), true);
    assert.equal(options(mismatch).includes("format_only"), true);

    mismatch.decision = "reading_equivalent";
    assert.equal(validateReviewQueue(JSON.parse(JSON.stringify(queue))).items.find(item => item.id === mismatch.id).decision,
        "reading_equivalent");
    assert.match(reviewQueueCsv(queue), /reading_equivalent/);
    mismatch.decision = "format_only";
    assert.equal(validateReviewQueue(JSON.parse(JSON.stringify(queue))).items.find(item => item.id === mismatch.id).decision,
        "format_only");
    assert.match(reviewQueueCsv(queue), /format_only/);

    mismatch.decision = "pending";
    m4.decision = "reading_equivalent";
    assert.throws(() => validateReviewQueue(queue), /無效/);
    m4.decision = "pending";
    missing.decision = "format_only";
    assert.throws(() => validateReviewQueue(queue), /無效/);
});

test("cross-cue and proper-noun markers round trip without changing M7 evidence", () => {
    const queue = createReviewQueue(report(), "case-001", "b".repeat(64));
    const m4 = queue.items.find(item => item.stage === "diarization");
    const mismatch = queue.items.find(item => item.type === "text_mismatch");
    const missing = queue.items.find(item => item.type === "missing_prediction");
    const unexpected = { ...missing, id: "m6:prediction-00001", type: "unexpected_prediction" };
    queue.items.push(unexpected);
    const options = item => reviewDecisionOptions(item).map(([value]) => value);
    assert.equal(options(m4).includes("cross_cue_boundary"), false);
    assert.equal(options(missing).includes("cross_cue_boundary"), true);
    assert.equal(options(unexpected).includes("cross_cue_boundary"), true);
    assert.equal(options(missing).includes("proper_noun_orthography"), false);
    assert.equal(options(mismatch).includes("proper_noun_orthography"), true);

    missing.decision = "cross_cue_boundary";
    missing.note = "字幕 #10/#11；另見 m6:reference-00002";
    mismatch.decision = "proper_noun_orthography";
    mismatch.note = "正確表記：詠春拳；辨識：平春圏";
    const restored = validateReviewQueue(JSON.parse(JSON.stringify(queue)));
    assert.deepEqual(restored, queue);
    assert.equal(restored.items.find(item => item.id === missing.id).referenceText, "またね");
    assert.equal(restored.items.find(item => item.id === mismatch.id).predictedText, "元気!");
    const csv = reviewQueueCsv(restored);
    assert.match(csv, /cross_cue_boundary/);
    assert.match(csv, /proper_noun_orthography/);
    assert.match(csv, /正確表記：詠春拳/);

    m4.decision = "cross_cue_boundary";
    assert.throws(() => validateReviewQueue(queue), /無效/);
    m4.decision = "pending";
    missing.decision = "proper_noun_orthography";
    assert.throws(() => validateReviewQueue(queue), /無效/);
});

test("pending and stage filters preserve the selected review interval's visible order", () => {
    const queue = createReviewQueue(report(), "case-001");
    queue.items[0].decision = "annotation_confirmed";
    const pending = filterReviewItems(queue.items, "all", true);
    assert.deepEqual(pending.map(item => item.id), [
        "m6:reference-00002", "m6:reference-00003", "m4:diarization-00002",
    ]);
    assert.equal(pending.findIndex(item => item.id === "m6:reference-00003"), 1);
    assert.deepEqual(filterReviewItems(queue.items, "transcription", true).map(item => item.id), [
        "m6:reference-00002", "m6:reference-00003",
    ]);
    assert.equal(filterReviewItems(queue.items, "transcription", true).some(item => item.id === queue.items[0].id), false);
});

test("invalid report and review queue intervals fail closed", () => {
    const badReport = report();
    badReport.cases[0].review.diarization.error_segments[0].end_seconds = 10;
    assert.throws(() => createReviewQueue(badReport, "case-001"), /無效或重複/);
    assert.throws(() => createReviewQueue(report(), "case-002"), /沒有案例/);
    const badQueue = createReviewQueue(report(), "case-001");
    badQueue.items[0].decision = "unsafe";
    assert.throws(() => validateReviewQueue(badQueue), /無效/);
});
