import { formatTime } from "./subtitle-annotator-core.mjs";

const MAX_ITEMS = 20000;
const BASE_DECISIONS = [
    ["pending", "未覆核"],
    ["annotation_confirmed", "標註正確／模型錯誤"],
    ["annotation_corrected", "已修正字幕標註"],
    ["exclude", "應排除評分"],
    ["uncertain", "仍不確定"],
];
const TRANSCRIPTION_EQUIVALENCE_DECISIONS = [
    ["reading_equivalent", "讀音與詞義相同／表記不同"],
    ["format_only", "僅標點／格式不同"],
    ["proper_noun_orthography", "作品專名表記差異"],
];
const CROSS_CUE_DECISION = ["cross_cue_boundary", "跨字幕合併／切段差異"];

export function reviewDecisionOptions(item) {
    if (item?.stage !== "transcription") return BASE_DECISIONS;
    const equivalence = item.type === "text_mismatch" ? TRANSCRIPTION_EQUIVALENCE_DECISIONS : [];
    return [BASE_DECISIONS[0], BASE_DECISIONS[1], CROSS_CUE_DECISION, ...equivalence, ...BASE_DECISIONS.slice(2)];
}

export function filterReviewItems(items, stage, pendingOnly) {
    return items.filter(item => (stage === "all" || item.stage === stage) &&
        (!pendingOnly || item.decision === "pending"));
}

function validInterval(start, end) {
    return Number.isFinite(start) && Number.isFinite(end) && start >= 0 && end > start;
}

function strings(value) {
    return Array.isArray(value) && value.length <= 100 && value.every(item => typeof item === "string" && item.length <= 200);
}

function normalizedText(value) {
    return (value ?? "").normalize("NFKC").replace(/\s+/gu, "");
}

export function reviewCases(report) {
    if (!report || report.schema_version !== 3 || !Array.isArray(report.cases) || !report.cases.length)
        throw new Error("請匯入含逐段覆核資料的 M7 schema-v3 報告。");
    const ids = new Set();
    return report.cases.map(item => {
        if (typeof item?.case_id !== "string" || !item.case_id.trim() || ids.has(item.case_id) ||
            !item.review || !Array.isArray(item.review.diarization?.error_segments))
            throw new Error("M7 報告缺少案例或分群錯誤區間。");
        ids.add(item.case_id);
        return { caseId: item.case_id, errorCount: item.review.diarization.error_segments.length };
    });
}

export function createReviewQueue(report, caseId, reportSha256 = "") {
    reviewCases(report);
    const sourceCase = report.cases.find(item => item.case_id === caseId);
    if (!sourceCase) throw new Error(`M7 報告沒有案例「${caseId}」。`);
    const items = [];
    const seen = new Set();
    const add = item => {
        if (!validInterval(item.startSeconds, item.endSeconds) || seen.has(item.id))
            throw new Error("M7 報告含無效或重複的錯誤時間點。");
        seen.add(item.id);
        items.push({ ...item, cueIds: [], decision: "pending", note: "" });
        if (items.length > MAX_ITEMS) throw new Error("錯誤時間點超過 20,000 筆上限。");
    };
    for (const segment of sourceCase.review.diarization.error_segments) {
        if (typeof segment?.id !== "string" || !segment.id || typeof segment.error_type !== "string" ||
            !strings(segment.reference_speakers) || !strings(segment.predicted_speakers) ||
            !strings(segment.mapped_predicted_speakers))
            throw new Error("M7 分群錯誤資料不完整。");
        add({
            id: `m4:${segment.id}`, stage: "diarization", type: segment.error_type,
            startSeconds: segment.start_seconds, endSeconds: segment.end_seconds,
            referenceSpeakers: segment.reference_speakers,
            predictedSpeakers: segment.predicted_speakers,
            mappedPredictedSpeakers: segment.mapped_predicted_speakers,
            referenceText: null, predictedText: null,
        });
    }
    const comparisons = sourceCase.review.transcription_comparisons ?? [];
    if (!Array.isArray(comparisons)) throw new Error("M7 文字覆核資料無效。");
    for (const comparison of comparisons) {
        if (typeof comparison?.id !== "string" || !comparison.id || typeof comparison.status !== "string" ||
            (comparison.reference_text != null && typeof comparison.reference_text !== "string") ||
            (comparison.predicted_text != null && typeof comparison.predicted_text !== "string"))
            throw new Error("M7 文字覆核資料不完整。");
        if (comparison.status === "matched" && normalizedText(comparison.reference_text) === normalizedText(comparison.predicted_text))
            continue;
        add({
            id: `m6:${comparison.id}`, stage: "transcription", type: comparison.status === "matched" ? "text_mismatch" : comparison.status,
            startSeconds: comparison.start_seconds, endSeconds: comparison.end_seconds,
            referenceSpeakers: comparison.reference_speaker ? [comparison.reference_speaker] : [],
            predictedSpeakers: comparison.predicted_speaker ? [comparison.predicted_speaker] : [],
            mappedPredictedSpeakers: [],
            referenceText: comparison.reference_text ?? null,
            predictedText: comparison.predicted_text ?? null,
        });
    }
    items.sort((a, b) => a.startSeconds - b.startSeconds || a.endSeconds - b.endSeconds || a.id.localeCompare(b.id));
    return {
        schemaVersion: 1, kind: "voicefoundry-m7-review-queue", caseId,
        validationSetId: String(report.validation_set_id ?? ""), sourceReportSha256: reportSha256,
        videoFileName: "", subtitleFileName: "", items,
    };
}

export function linkReviewItemsToCues(queue, cues) {
    if (!Array.isArray(cues)) throw new Error("請先載入字幕或標註檔。");
    return { ...queue, items: queue.items.map(item => ({
        ...item,
        cueIds: cues.filter(cue => Math.min(item.endSeconds, cue.endSeconds) > Math.max(item.startSeconds, cue.startSeconds))
            .map(cue => cue.id),
    })) };
}

export function validateReviewQueue(value) {
    if (!value || value.kind !== "voicefoundry-m7-review-queue" || value.schemaVersion !== 1 ||
        typeof value.caseId !== "string" || !value.caseId.trim() || value.caseId.length > 200 ||
        (value.sourceReportSha256 && !/^[0-9a-f]{64}$/iu.test(value.sourceReportSha256)) ||
        !Array.isArray(value.items) || value.items.length > MAX_ITEMS)
        throw new Error("覆核清單版本或內容無效。");
    const seen = new Set();
    const items = value.items.map(item => {
        if (typeof item?.id !== "string" || !item.id || seen.has(item.id) ||
            !["diarization", "transcription"].includes(item.stage) || typeof item.type !== "string" || !item.type || item.type.length > 100 ||
            !validInterval(item.startSeconds, item.endSeconds) || !strings(item.referenceSpeakers) ||
            !strings(item.predictedSpeakers) || !strings(item.mappedPredictedSpeakers) ||
            !Array.isArray(item.cueIds) || item.cueIds.some(id => !Number.isSafeInteger(id) || id < 1) ||
            !reviewDecisionOptions(item).some(([decision]) => decision === item.decision) ||
            typeof item.note !== "string" || item.note.length > 1000 ||
            (item.referenceText != null && typeof item.referenceText !== "string") ||
            (item.predictedText != null && typeof item.predictedText !== "string"))
            throw new Error("覆核清單含無效的時間、狀態或說話者資料。");
        seen.add(item.id);
        return { ...item, cueIds: [...item.cueIds] };
    });
    return {
        schemaVersion: 1, kind: value.kind, caseId: value.caseId,
        validationSetId: String(value.validationSetId ?? ""),
        sourceReportSha256: String(value.sourceReportSha256 ?? ""),
        videoFileName: String(value.videoFileName ?? ""),
        subtitleFileName: String(value.subtitleFileName ?? ""), items,
    };
}

function csvCell(value) {
    const raw = String(value ?? "");
    const text = /^[\s]*[=+\-@]/u.test(raw) ? `'${raw}` : raw;
    return /[",\r\n]/u.test(text) ? `"${text.replaceAll('"', '""')}"` : text;
}

export function reviewQueueCsv(queue) {
    const header = ["case_id", "source_report_sha256", "error_id", "stage", "type", "start_seconds", "end_seconds", "start_time", "end_time",
        "cue_ids", "reference_speakers", "predicted_speakers", "mapped_predicted_speakers",
        "reference_text", "predicted_text", "decision", "note"];
    const rows = queue.items.map(item => [queue.caseId, queue.sourceReportSha256, item.id, item.stage, item.type,
        item.startSeconds, item.endSeconds, formatTime(item.startSeconds), formatTime(item.endSeconds),
        item.cueIds.join("|"), item.referenceSpeakers.join("|"),
        item.predictedSpeakers.join("|"), item.mappedPredictedSpeakers.join("|"), item.referenceText,
        item.predictedText, item.decision, item.note]);
    return `\uFEFF${[header, ...rows].map(row => row.map(csvCell).join(",")).join("\r\n")}\r\n`;
}
