import { parseSubtitles, validateProject, formatTime } from "./subtitle-annotator-core.mjs?v=2";
import { coveringSpeakerChecks, createReviewQueue, filterReviewItems, isolatedSpeakerReviewWorklist, linkReviewItemsToCues, reviewCases, reviewDecisionOptions, reviewQueueCsv, sortReviewItems, speakerCheckCandidates, validateReviewQueue } from "./m7-review-core.mjs?v=7";
import { createReviewPlaybackController, reviewPlaybackWindow } from "./m7-review-playback.mjs?v=3";

const byId = id => document.getElementById(id);
const video = byId("annotation-video");
const videoInput = byId("annotation-video-file");
const annotationInput = byId("review-annotation-file");
const cueList = byId("annotation-cue-list");
const reviewFile = byId("annotation-review-file");
const reviewCase = byId("annotation-review-case");
const reviewStage = byId("annotation-review-stage");
const reviewSort = byId("annotation-review-sort");
const reviewPending = byId("annotation-review-pending");
const reviewShortThreshold = byId("annotation-review-short-threshold");
const reviewHideSpeakerCovered = byId("annotation-review-hide-speaker-covered");
const reviewPlaybackFocus = byId("annotation-review-playback-focus");
const reviewPlaybackLabel = byId("annotation-review-playback-label");
const reviewErrorMarker = byId("annotation-review-error-marker");
const reviewPlayhead = byId("annotation-review-playhead");
const reviewList = byId("annotation-review-list");
const reviewCsv = byId("annotation-review-export-csv");
const reviewJson = byId("annotation-review-export-json");
const reviewIsolation = byId("annotation-review-export-isolation");
const reviewPrev = byId("annotation-review-prev");
const reviewNext = byId("annotation-review-next");
const reviewPageLabel = byId("annotation-review-page");
const reviewSummary = byId("annotation-review-summary");
const focusType = byId("annotation-review-focus-type");
const focusInterval = byId("annotation-review-focus-interval");
const focusDetail = byId("annotation-review-focus-detail");
const focusCues = byId("annotation-review-focus-cues");
const focusChecks = byId("annotation-review-focus-speaker-checks");
const focusDecision = byId("annotation-review-focus-decision");
const focusNote = byId("annotation-review-focus-note");
const focusPlayExact = byId("annotation-review-play-exact");
const focusPlayContext = byId("annotation-review-play-context");
const focusPrevious = byId("annotation-review-focus-prev");
const focusNext = byId("annotation-review-focus-next");
const REVIEW_PAGE_SIZE = 50;
let project = null;
let videoUrl = null;
let reviewQueue = null;
let sourceReport = null;
let sourceReportSha256 = "";
let reviewDirty = false;
let reviewPage = 0;
let activeReviewId = null;
let activePlaybackWindow = null;
const reviewPlayback = createReviewPlaybackController(video);

function clearPlaybackFocus() {
    activePlaybackWindow = null;
    reviewPlaybackFocus.hidden = true;
}

function updatePlaybackFocus() {
    if (!activePlaybackWindow) return;
    const bounds = activePlaybackWindow;
    const duration = bounds.playbackEndSeconds - bounds.playbackStartSeconds;
    const percent = seconds => 100 * Math.max(0, Math.min(1, (seconds - bounds.playbackStartSeconds) / duration));
    reviewPlaybackLabel.textContent = `播放 ${formatTime(bounds.playbackStartSeconds)}–${formatTime(bounds.playbackEndSeconds)}；原始錯誤 ${formatTime(bounds.errorStartSeconds)}–${formatTime(bounds.errorEndSeconds)}（${(bounds.errorEndSeconds - bounds.errorStartSeconds).toFixed(3)} 秒）`;
    reviewErrorMarker.style.left = `${percent(bounds.errorStartSeconds)}%`;
    reviewErrorMarker.style.width = `${Math.max(0, percent(bounds.errorEndSeconds) - percent(bounds.errorStartSeconds))}%`;
    reviewPlayhead.style.left = `${percent(video.currentTime)}%`;
    reviewPlaybackFocus.hidden = false;
}

function reviewMessage(value, kind = "") {
    const target = byId("annotation-review-message");
    target.textContent = value;
    target.className = `annotation-review-message field-help ${kind}`;
}

function resetReview() {
    reviewQueue = null;
    sourceReport = null;
    sourceReportSha256 = "";
    reviewDirty = false;
    reviewPage = 0;
    activeReviewId = null;
    reviewPlayback.cancel();
    clearPlaybackFocus();
    reviewCase.replaceChildren(new Option("尚未載入報告", ""));
    reviewCase.disabled = true;
    reviewStage.value = "all";
    reviewSort.value = "time";
    reviewPending.checked = false;
    reviewShortThreshold.value = "0.1";
    reviewHideSpeakerCovered.checked = true;
    renderReview();
    reviewMessage("尚未載入 M7 報告。");
}

function reviewType(item) {
    const names = {
        missed_speech: "漏掉語音", false_alarm: "誤判語音", speaker_confusion: "說話者混淆",
        text_mismatch: "文字不同", missing_prediction: "缺少辨識文字", unexpected_prediction: "多出辨識文字",
    };
    return `${item.stage === "diarization" ? "M4" : "M6"} · ${names[item.type] ?? item.type}`;
}

function reviewFilterOptions() {
    const value = reviewShortThreshold.value.trim() === "" ? NaN : Number(reviewShortThreshold.value);
    return {
        minimumM4DurationSeconds: Number.isFinite(value) ? Math.max(0, Math.min(1, value)) : 0.1,
        hideSpeakerCovered: reviewHideSpeakerCovered.checked,
        speakerChecks: reviewQueue?.speakerChecks ?? [],
    };
}

function visibleReviewItems(items) {
    return sortReviewItems(filterReviewItems(items, reviewStage.value, reviewPending.checked, reviewFilterOptions()), reviewSort.value);
}

function filteredReviewItems() {
    return visibleReviewItems(reviewQueue?.items ?? []);
}

function activeReviewItem() {
    return reviewQueue?.items.find(item => item.id === activeReviewId) ?? null;
}

function focusReviewItem(item) {
    activeReviewId = item.id;
    const index = filteredReviewItems().findIndex(candidate => candidate.id === item.id);
    if (index >= 0) reviewPage = Math.floor(index / REVIEW_PAGE_SIZE);
    renderReview();
    if (video.src) {
        try {
            const mediaDuration = Number.isFinite(video.duration) && video.duration > 0 ? video.duration : Infinity;
            reviewPlaybackWindow(item.startSeconds, item.endSeconds, 0, mediaDuration);
            reviewPlayback.seek(item.startSeconds);
            clearPlaybackFocus();
        } catch (error) {
            reviewMessage(error.message, "error");
        }
    }
    if (window.matchMedia("(max-width: 900px)").matches)
        byId("annotation-review-focus").scrollIntoView({ block: "start", behavior: "smooth" });
}

function renderFocusedReview(item, filtered) {
    focusType.textContent = item ? reviewType(item) : "選擇錯誤";
    focusInterval.textContent = item
        ? `${formatTime(item.startSeconds)}–${formatTime(item.endSeconds)} · ${(item.endSeconds - item.startSeconds).toFixed(3)} 秒 · ${item.id}`
        : "目前篩選沒有可選的錯誤。";
    focusDetail.replaceChildren();
    if (item) {
        const evidence = item.stage === "diarization"
            ? [["驗證說話者", item.referenceSpeakers.join(" + ") || "無"],
                ["辨識說話者", item.predictedSpeakers.join(" + ") || "無"],
                ["對應說話者", item.mappedPredictedSpeakers.join(" + ") || "無"]]
            : [["驗證文字", item.referenceText ?? "（無）"], ["辨識文字", item.predictedText ?? "（無）"]];
        for (const [label, value] of evidence) {
            const row = document.createElement("p");
            const heading = document.createElement("strong");
            heading.textContent = `${label}：`;
            row.append(heading, document.createTextNode(value));
            focusDetail.append(row);
        }
    } else focusDetail.textContent = "—";

    focusCues.replaceChildren();
    if (item?.cueIds.length) {
        focusCues.append("對照字幕：");
        for (const cueId of item.cueIds) {
            const button = document.createElement("button");
            button.type = "button";
            button.className = "annotation-cue-review";
            button.textContent = `#${cueId}`;
            button.addEventListener("click", () => focusCue(cueId, true));
            focusCues.append(button, " ");
        }
    } else if (item) focusCues.textContent = "沒有對照字幕；仍可按時間覆核。";

    focusChecks.replaceChildren();
    if (item && reviewQueue) {
        const candidates = speakerCheckCandidates(item, reviewQueue.speakerChecks);
        if (candidates.length) focusChecks.append("M6 全段說話者確認：只有整段單人才能篩選涵蓋的 M4 混淆；多人重疊須另行覆核音軌。");
        for (const check of candidates) {
            const row = document.createElement("div");
            row.className = "annotation-review-speaker-check";
            const label = document.createElement("span");
            label.textContent = `${check.id} · ${formatTime(check.startSeconds)}–${formatTime(check.endSeconds)} · ${check.speaker}`;
            const play = document.createElement("button");
            play.type = "button";
            play.textContent = "播放 M6 全段";
            play.disabled = !video.src;
            play.addEventListener("click", () => selectReviewItem(item, 0, check));
            const decision = document.createElement("select");
            decision.setAttribute("aria-label", `${check.id} 說話者確認`);
            decision.add(new Option("未確認", "pending"));
            decision.add(new Option(`全段只有 ${check.speaker}`, "confirmed_single"));
            decision.add(new Option("多人重疊／需個別音軌覆核", "overlap_needs_isolation"));
            decision.add(new Option("非單人／角色不符", "not_confirmed"));
            decision.value = check.decision;
            decision.addEventListener("change", () => { check.decision = decision.value; reviewDirty = true; renderReview(); });
            const note = document.createElement("input");
            note.type = "text";
            note.maxLength = 1000;
            note.value = check.note ?? "";
            note.placeholder = "重疊者與各自結束時間";
            note.setAttribute("aria-label", `${check.id} 說話者備註`);
            note.addEventListener("input", () => { check.note = note.value; reviewDirty = true; });
            row.append(label, play, decision, note);
            focusChecks.append(row);
        }
    }

    focusDecision.replaceChildren(...(item ? reviewDecisionOptions(item) : [["pending", "未覆核"]])
        .map(([value, label]) => new Option(label, value)));
    focusDecision.value = item?.decision ?? "pending";
    focusDecision.disabled = !item;
    focusNote.value = item?.note ?? "";
    focusNote.disabled = !item;
    focusNote.placeholder = item?.decision === "cross_cue_boundary"
        ? "請記下相鄰字幕與 M6 片段"
        : item?.decision === "proper_noun_orthography"
            ? "請記下正確的作品專名表記"
            : "覆核備註（可選）";
    focusPlayExact.disabled = !item || !video.src;
    focusPlayContext.disabled = !item || !video.src || item.stage !== "diarization";
    const index = filtered.findIndex(candidate => candidate.id === item?.id);
    focusPrevious.disabled = index <= 0;
    focusNext.disabled = index < 0 || index + 1 >= filtered.length;
}

function renderReview() {
    reviewList.replaceChildren();
    const items = reviewQueue?.items ?? [];
    const filtered = filteredReviewItems();
    const pages = Math.ceil(filtered.length / REVIEW_PAGE_SIZE);
    reviewPage = Math.min(reviewPage, Math.max(0, pages - 1));
    const pageItems = filtered.slice(reviewPage * REVIEW_PAGE_SIZE, (reviewPage + 1) * REVIEW_PAGE_SIZE);
    if (!pageItems.some(item => item.id === activeReviewId))
        activeReviewId = (pageItems.find(item => item.decision === "pending") ?? pageItems[0])?.id ?? null;
    renderFocusedReview(pageItems.find(item => item.id === activeReviewId) ?? null, filtered);
    reviewPageLabel.textContent = pages ? `${reviewPage + 1} / ${pages}` : "0 / 0";
    reviewPrev.disabled = !reviewQueue || reviewPage === 0;
    reviewNext.disabled = !reviewQueue || reviewPage + 1 >= pages;
    reviewStage.disabled = !reviewQueue;
    reviewSort.disabled = !reviewQueue;
    reviewPending.disabled = !reviewQueue;
    reviewShortThreshold.disabled = !reviewQueue;
    reviewHideSpeakerCovered.disabled = !reviewQueue || !reviewQueue.speakerChecks.length;
    reviewCsv.disabled = !reviewQueue;
    reviewJson.disabled = !reviewQueue;
    reviewIsolation.disabled = !reviewQueue || !reviewQueue.speakerChecks.some(check => check.decision === "overlap_needs_isolation");
    if (!reviewQueue) { reviewSummary.textContent = "尚未載入案例。"; return; }

    const reviewed = items.filter(item => item.decision !== "pending").length;
    const m4 = items.filter(item => item.stage === "diarization").length;
    const m6 = items.length - m4;
    const base = filterReviewItems(items, reviewStage.value, reviewPending.checked);
    const options = reviewFilterOptions();
    const shortHidden = base.filter(item => item.stage === "diarization" &&
        item.endSeconds - item.startSeconds < options.minimumM4DurationSeconds).length;
    const coveredHidden = base.filter(item => item.stage === "diarization" &&
        item.endSeconds - item.startSeconds >= options.minimumM4DurationSeconds &&
        coveringSpeakerChecks(item, options.speakerChecks).length > 0).length;
    reviewSummary.textContent = `案例 ${reviewQueue.caseId}：M4 ${m4} 筆、M6 ${m6} 筆；已覆核 ${reviewed} / ${items.length}。顯示 ${filtered.length} 筆；短 M4 隱藏 ${shortHidden} 筆${options.hideSpeakerCovered ? `、M6 確認涵蓋 ${coveredHidden} 筆` : ""}。${reviewQueue.speakerChecks.length ? "" : "此清單沒有完整 M6 說話者候選；需匯入 M7 報告。"}`;
    if (!filtered.length) {
        const empty = document.createElement("p");
        empty.className = "field-help";
        empty.textContent = "此篩選條件沒有錯誤時間點。";
        reviewList.append(empty);
        return;
    }
    const fragment = document.createDocumentFragment();
    for (const item of pageItems) {
        const card = document.createElement("article");
        card.className = `annotation-review-item${item.id === activeReviewId ? " active" : ""}`;
        card.dataset.reviewId = item.id;
        card.addEventListener("click", event => {
            if (event.target.closest("button, input, select, textarea, a")) return;
            focusReviewItem(item);
        });
        const main = document.createElement("div");
        main.className = "annotation-review-item-main";
        const seek = document.createElement("button");
        seek.type = "button";
        seek.textContent = `${formatTime(item.startSeconds)}–${formatTime(item.endSeconds)}`;
        seek.title = "定位影片到此錯誤起點，並查看證據與決定";
        seek.addEventListener("click", () => focusReviewItem(item));
        const kind = document.createElement("span");
        kind.className = "annotation-review-kind";
        kind.textContent = reviewType(item);
        const duration = document.createElement("span");
        duration.className = "annotation-review-duration";
        duration.textContent = `${(item.endSeconds - item.startSeconds).toFixed(3)} 秒`;
        main.append(seek, kind, duration);
        if (item.stage === "diarization") {
            const context = document.createElement("button");
            context.type = "button";
            context.textContent = "播放前後文";
            context.title = "播放原錯誤前後各 1.5 秒；不改變錯誤區間";
            context.setAttribute("aria-label", `${item.id} 播放前後文`);
            context.disabled = !video.src;
            context.addEventListener("click", () => selectReviewItem(item, 1.5));
            main.append(context);
        }
        const detail = document.createElement("div");
        detail.className = "annotation-review-item-detail";
        detail.textContent = item.stage === "diarization"
            ? `驗證：${item.referenceSpeakers.join(" + ") || "無"} ｜辨識：${item.predictedSpeakers.join(" + ") || "無"}${item.mappedPredictedSpeakers.length ? `（對應 ${item.mappedPredictedSpeakers.join(" + ")}）` : ""}`
            : `驗證：${item.referenceText ?? "（無）"} ｜辨識：${item.predictedText ?? "（無）"}`;
        const cues = document.createElement("div");
        cues.className = "annotation-review-item-cues";
        if (item.cueIds.length) {
            cues.append("對應字幕：");
            for (const cueId of item.cueIds) {
                const link = document.createElement("button");
                link.type = "button";
                link.className = "annotation-cue-review";
                link.textContent = `#${cueId}`;
                link.addEventListener("click", () => focusCue(cueId, true));
                cues.append(link, " ");
            }
        } else cues.textContent = "無對應字幕；仍可按時間播放覆核。";
        const candidates = speakerCheckCandidates(item, reviewQueue.speakerChecks);
        const checks = document.createElement("div");
        checks.className = "annotation-review-speaker-checks";
        if (candidates.length) {
            checks.append("M6 全段說話者確認（僅『全段單人』可篩選 M4；有重疊時不可只憑未重疊的尾段確認）：");
            for (const check of candidates) {
                const row = document.createElement("div");
                row.className = "annotation-review-speaker-check";
                const label = document.createElement("span");
                label.textContent = `${check.id} · ${formatTime(check.startSeconds)}–${formatTime(check.endSeconds)} · 參考角色 ${check.speaker}`;
                const play = document.createElement("button");
                play.type = "button";
                play.textContent = "播放 M6 全段";
                play.setAttribute("aria-label", `播放 ${check.id} 全段以確認單一說話者`);
                play.addEventListener("click", () => selectReviewItem(item, 0, check));
                const decision = document.createElement("select");
                decision.setAttribute("aria-label", `${check.id} 是否人工確認全段只有 ${check.speaker}`);
                decision.add(new Option("未確認", "pending"));
                decision.add(new Option(`已人工確認：全段只有 ${check.speaker}`, "confirmed_single"));
                decision.add(new Option("多人重疊／需個別音軌覆核", "overlap_needs_isolation"));
                decision.add(new Option("非單人／角色不符", "not_confirmed"));
                decision.value = check.decision;
                decision.addEventListener("change", () => {
                    check.decision = decision.value;
                    reviewDirty = true;
                    renderReview();
                });
                const note = document.createElement("input");
                note.type = "text";
                note.maxLength = 1000;
                note.value = check.note ?? "";
                note.placeholder = "重疊者、各自結束時間；隔離音軌另行覆核";
                note.setAttribute("aria-label", `${check.id} 說話者確認備註`);
                note.addEventListener("input", () => { check.note = note.value; reviewDirty = true; });
                row.append(label, play, decision, note);
                checks.append(row);
            }
        }
        const edit = document.createElement("div");
        edit.className = "annotation-review-item-edit";
        const decision = document.createElement("select");
        decision.setAttribute("aria-label", `${item.id} 的覆核結果`);
        for (const [value, label] of reviewDecisionOptions(item)) decision.add(new Option(label, value));
        decision.value = item.decision;
        decision.addEventListener("change", () => {
            item.decision = decision.value;
            reviewDirty = true;
            renderReview();
        });
        const note = document.createElement("input");
        note.type = "text";
        note.maxLength = 1000;
        note.value = item.note;
        note.placeholder = item.decision === "cross_cue_boundary"
            ? "請記下相鄰字幕編號與對應 M6 片段"
            : item.decision === "proper_noun_orthography"
                ? "請記下作品專名的正確表記與辨識結果"
                : item.decision === "uncertain" && item.stage === "diarization"
                    ? "例如：片段過短／句中停頓，前後文仍無法辨別"
                : "覆核備註（可選）";
        note.setAttribute("aria-label", `${item.id} 的覆核備註`);
        note.addEventListener("input", () => { item.note = note.value; reviewDirty = true; });
        edit.append(decision, note);
        card.append(main, detail, cues);
        if (candidates.length) card.append(checks);
        card.append(edit);
        fragment.append(card);
    }
    reviewList.append(fragment);
}

function focusCue(cueId, scroll) {
    cueList.querySelector("tr.review-focus")?.classList.remove("review-focus");
    const row = cueList.querySelector(`tr[data-cue-id="${cueId}"]`);
    if (!row) { reviewMessage("尚未載入對應字幕標註；仍可按時間播放覆核片段。", "error"); return; }
    row.classList.add("review-focus");
    if (scroll) row.scrollIntoView({ behavior: "smooth", block: "center" });
}

function selectReviewItem(item, contextSeconds = 0, speakerCheck = null) {
    activeReviewId = item.id;
    const visibleIndex = filteredReviewItems().findIndex(candidate => candidate.id === item.id);
    if (visibleIndex >= 0) reviewPage = Math.floor(visibleIndex / REVIEW_PAGE_SIZE);
    renderReview();
    cueList.querySelector("tr.review-focus")?.classList.remove("review-focus");
    if (!video.src) { clearPlaybackFocus(); reviewMessage("已選取錯誤；請載入對應影片以播放此片段。", "error"); return; }
    try {
        const mediaDuration = Number.isFinite(video.duration) && video.duration > 0 ? video.duration : Infinity;
        const bounds = speakerCheck
            ? { ...reviewPlaybackWindow(speakerCheck.startSeconds, speakerCheck.endSeconds, 0, mediaDuration),
                errorStartSeconds: item.startSeconds, errorEndSeconds: item.endSeconds }
            : reviewPlaybackWindow(item.startSeconds, item.endSeconds, contextSeconds, mediaDuration);
        activePlaybackWindow = bounds;
        updatePlaybackFocus();
        void reviewPlayback.play(bounds.playbackStartSeconds, bounds.playbackEndSeconds)
            .catch(() => {
                if (activePlaybackWindow !== bounds) return;
                clearPlaybackFocus();
                reviewMessage("無法播放此覆核片段；請確認瀏覽器支援影片格式。", "error");
            });
    } catch (error) {
        clearPlaybackFocus();
        reviewMessage(error.message, "error");
    }
}

function requireMatchingCase(caseId, videoFileName = "") {
    const selectedVideoName = videoInput.files?.[0]?.name ?? "";
    const expectedName = selectedVideoName || project?.videoFileName || "";
    const expectedStem = expectedName.replace(/\.[^.]+$/u, "");
    if (expectedStem && expectedStem.toLocaleLowerCase() !== caseId.toLocaleLowerCase() &&
        !window.confirm(`M7 案例「${caseId}」與影片「${expectedName}」不同。確定兩者時間軸相同並繼續？`)) return false;
    if (videoFileName && selectedVideoName && videoFileName !== selectedVideoName &&
        !window.confirm(`覆核清單記錄影片「${videoFileName}」，目前為「${selectedVideoName}」。確定繼續？`)) return false;
    return true;
}

function installReviewQueue(queue) {
    reviewPlayback.cancel();
    clearPlaybackFocus();
    reviewQueue = project ? linkReviewItemsToCues(queue, project.cues) : queue;
    if (videoInput.files?.[0]) reviewQueue.videoFileName = videoInput.files[0].name;
    if (project) reviewQueue.subtitleFileName = project.subtitleFileName;
    reviewDirty = false;
    reviewPage = 0;
    activeReviewId = null;
    reviewStage.value = "all";
    reviewSort.value = "time";
    reviewPending.checked = reviewQueue.items.some(item => item.decision === "pending");
    reviewShortThreshold.value = "0.1";
    reviewHideSpeakerCovered.checked = true;
    renderCues();
    renderReview();
}

function downloadText(fileName, value, mimeType) {
    const url = URL.createObjectURL(new Blob([value], { type: mimeType }));
    const link = document.createElement("a");
    link.href = url;
    link.download = fileName;
    document.body.append(link);
    link.click();
    link.remove();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
}

function reviewFileStem() {
    return (reviewQueue?.caseId ?? "case").replace(/[^a-z0-9._-]+/giu, "-").replace(/^[-.]+|[-.]+$/gu, "") || "case";
}

reviewStage.addEventListener("change", () => { reviewPage = 0; renderReview(); });
reviewSort.addEventListener("change", () => { reviewPage = 0; renderReview(); });
reviewPending.addEventListener("change", () => { reviewPage = 0; renderReview(); });
reviewShortThreshold.addEventListener("change", () => {
    reviewShortThreshold.value = String(reviewFilterOptions().minimumM4DurationSeconds);
    reviewPage = 0;
    renderReview();
});
reviewHideSpeakerCovered.addEventListener("change", () => { reviewPage = 0; renderReview(); });
reviewPrev.addEventListener("click", () => { if (reviewPage > 0) { reviewPage--; renderReview(); } });
reviewNext.addEventListener("click", () => { reviewPage++; renderReview(); });

function moveReviewFocus(offset) {
    const items = filteredReviewItems();
    const index = items.findIndex(item => item.id === activeReviewId);
    const next = items[index + offset];
    if (next) focusReviewItem(next);
}

focusPrevious.addEventListener("click", () => moveReviewFocus(-1));
focusNext.addEventListener("click", () => moveReviewFocus(1));
focusPlayExact.addEventListener("click", () => {
    const item = activeReviewItem();
    if (item) selectReviewItem(item);
});
focusPlayContext.addEventListener("click", () => {
    const item = activeReviewItem();
    if (item?.stage === "diarization") selectReviewItem(item, 1.5);
});
focusDecision.addEventListener("change", () => {
    const item = activeReviewItem();
    if (!item) return;
    item.decision = focusDecision.value;
    reviewDirty = true;
    renderReview();
});
focusNote.addEventListener("input", () => {
    const item = activeReviewItem();
    if (!item) return;
    item.note = focusNote.value;
    reviewDirty = true;
});

reviewCase.addEventListener("change", () => {
    if (!sourceReport) return;
    const caseId = reviewCase.value;
    if ((reviewDirty && !window.confirm("目前覆核決定尚未匯出。確定要切換案例？")) || !requireMatchingCase(caseId)) {
        reviewCase.value = reviewQueue?.caseId ?? "";
        return;
    }
    try { installReviewQueue(createReviewQueue(sourceReport, caseId, sourceReportSha256)); }
    catch (error) { reviewMessage(error.message, "error"); }
});

reviewFile.addEventListener("change", async () => {
    const file = reviewFile.files?.[0];
    if (!file) return;
    if (reviewDirty && !window.confirm("目前覆核決定尚未匯出。確定要替換？")) { reviewFile.value = ""; return; }
    try {
        if (file.size > 10 * 1024 * 1024) throw new Error("檔案超過 10 MB 上限。");
        const bytes = await file.arrayBuffer();
        const source = new TextDecoder().decode(bytes);
        const value = JSON.parse(source);
        if (value?.kind === "voicefoundry-m7-review-queue") {
            const queue = validateReviewQueue(value);
            if (!requireMatchingCase(queue.caseId, queue.videoFileName)) return;
            sourceReport = null;
            sourceReportSha256 = queue.sourceReportSha256;
            reviewCase.replaceChildren(new Option(queue.caseId, queue.caseId));
            reviewCase.disabled = true;
            installReviewQueue(queue);
        } else {
            const cases = reviewCases(value);
            const videoStem = (videoInput.files?.[0]?.name ?? project?.videoFileName ?? "").replace(/\.[^.]+$/u, "");
            const caseId = cases.find(item => item.caseId.toLocaleLowerCase() === videoStem.toLocaleLowerCase())?.caseId ?? cases[0].caseId;
            if (!requireMatchingCase(caseId)) return;
            const hash = globalThis.crypto?.subtle
                ? Array.from(new Uint8Array(await globalThis.crypto.subtle.digest("SHA-256", bytes))).map(byte => byte.toString(16).padStart(2, "0")).join("")
                : "";
            const queue = createReviewQueue(value, caseId, hash);
            sourceReport = value;
            sourceReportSha256 = hash;
            reviewCase.replaceChildren(...cases.map(item => new Option(`${item.caseId}（M4 ${item.errorCount} 處）`, item.caseId)));
            reviewCase.value = caseId;
            reviewCase.disabled = cases.length < 2;
            installReviewQueue(queue);
        }
    } catch (error) {
        reviewMessage(error instanceof SyntaxError ? "JSON 格式無效。" : error.message, "error");
    } finally { reviewFile.value = ""; }
});

reviewCsv.addEventListener("click", () => {
    if (!reviewQueue) return;
    downloadText(`${reviewFileStem()}.m7-errors.csv`, reviewQueueCsv(reviewQueue), "text/csv;charset=utf-8");
    reviewMessage(`已匯出 ${reviewQueue.items.length} 處原始起迄時間與覆核狀態。`, "success");
});

reviewJson.addEventListener("click", () => {
    if (!reviewQueue) return;
    downloadText(`${reviewFileStem()}.m7-review.json`, JSON.stringify(reviewQueue, null, 2) + "\n", "application/json;charset=utf-8");
    reviewDirty = false;
    reviewMessage("覆核 JSON 已開始下載。字幕標註若有修改，請回到字幕標註工具另行匯出。", "success");
});

reviewIsolation.addEventListener("click", () => {
    if (!reviewQueue) return;
    const worklist = isolatedSpeakerReviewWorklist(reviewQueue);
    if (!worklist.intervals.length) return;
    downloadText(`${reviewFileStem()}.isolated-speaker-review.json`,
        JSON.stringify(worklist, null, 2) + "\n", "application/json;charset=utf-8");
    reviewMessage(`已匯出 ${worklist.intervals.length} 段重疊說話工作單；尚未產生個別說話者音軌或完成覆核。`, "success");
});

function renderCues() {
    cueList.replaceChildren();
    if (!project) {
        const row = cueList.insertRow();
        const cell = row.insertCell();
        cell.colSpan = 3;
        cell.className = "empty-state";
        cell.textContent = "可選擇字幕或標註 JSON，以顯示對應文字；不影響錯誤時間覆核。";
        return;
    }
    const speakers = new Map(project.speakers.map(speaker => [speaker.id, speaker.name]));
    const fragment = document.createDocumentFragment();
    for (const cue of project.cues) {
        const row = document.createElement("tr");
        row.dataset.cueId = String(cue.id);
        const timeCell = row.insertCell();
        const play = document.createElement("button");
        play.type = "button";
        play.className = "annotation-time";
        play.textContent = `${formatTime(cue.startSeconds)}–${formatTime(cue.endSeconds)}`;
        play.addEventListener("click", () => {
            if (!video.src) { reviewMessage("請先選擇影片。", "error"); return; }
            activeReviewId = null;
            clearPlaybackFocus();
            renderReview();
            void reviewPlayback.play(cue.startSeconds, cue.endSeconds)
                .catch(() => reviewMessage("無法播放字幕片段；請確認影片格式。", "error"));
        });
        timeCell.append(play);
        row.insertCell().textContent = cue.text;
        row.insertCell().textContent = speakers.get(cue.speakerId) ??
            (cue.backgroundSpeakerUnclear ? "背景／難辨" : "未標註");
        fragment.append(row);
    }
    cueList.append(fragment);
}

videoInput.addEventListener("change", () => {
    const file = videoInput.files?.[0];
    if (!file) return;
    if (reviewQueue?.videoFileName && reviewQueue.videoFileName !== file.name &&
        !window.confirm(`覆核清單記錄影片「${reviewQueue.videoFileName}」，目前選擇「${file.name}」。確定時間軸相同？`)) {
        videoInput.value = "";
        return;
    }
    if (reviewQueue && file.name.replace(/\.[^.]+$/u, "").toLocaleLowerCase() !== reviewQueue.caseId.toLocaleLowerCase() &&
        !window.confirm(`影片「${file.name}」與案例「${reviewQueue.caseId}」名稱不同。確定時間軸相同？`)) {
        videoInput.value = "";
        return;
    }
    reviewPlayback.cancel();
    clearPlaybackFocus();
    if (videoUrl) URL.revokeObjectURL(videoUrl);
    videoUrl = URL.createObjectURL(file);
    video.src = videoUrl;
    byId("annotation-video-name").textContent = file.name;
    renderReview();
    if (reviewQueue && reviewQueue.videoFileName !== file.name) {
        reviewQueue.videoFileName = file.name;
        reviewDirty = true;
    }
    reviewMessage(`已載入影片：${file.name}`, "success");
});

annotationInput.addEventListener("change", async () => {
    const file = annotationInput.files?.[0];
    if (!file) return;
    try {
        if (file.size > 10 * 1024 * 1024) throw new Error("檔案超過 10 MB 上限。");
        const next = /\.(srt|vtt)$/iu.test(file.name)
            ? parseSubtitles(await file.text(), file.name)
            : validateProject(JSON.parse(await file.text()));
        const selectedVideoName = videoInput.files?.[0]?.name;
        if (selectedVideoName && next.videoFileName && selectedVideoName !== next.videoFileName &&
            !window.confirm(`標註檔記錄影片「${next.videoFileName}」，目前為「${selectedVideoName}」。確定時間軸相同？`)) return;
        if (reviewQueue && next.videoFileName &&
            next.videoFileName.replace(/\.[^.]+$/u, "").toLocaleLowerCase() !== reviewQueue.caseId.toLocaleLowerCase() &&
            !window.confirm(`標註檔記錄影片「${next.videoFileName}」與案例「${reviewQueue.caseId}」不同。確定時間軸相同？`)) return;
        project = next;
        if (reviewQueue) {
            reviewQueue = linkReviewItemsToCues(reviewQueue, project.cues);
            reviewQueue.subtitleFileName = project.subtitleFileName;
            reviewDirty = true;
        }
        renderCues();
        renderReview();
        reviewMessage(`已載入 ${project.cues.length} 句參考字幕；不會修改標註檔。`, "success");
    } catch (error) {
        reviewMessage(error instanceof SyntaxError ? "JSON 格式無效。" : error.message, "error");
    } finally { annotationInput.value = ""; }
});

video.addEventListener("timeupdate", () => { reviewPlayback.check(); updatePlaybackFocus(); });
video.addEventListener("seeked", () => { reviewPlayback.check(); updatePlaybackFocus(); });
video.addEventListener("play", () => reviewPlayback.check());
video.addEventListener("error", () => reviewMessage("瀏覽器無法播放這個影片格式。請改用 MP4 或 WebM。", "error"));

document.addEventListener("keydown", event => {
    const target = event.target;
    if (target instanceof HTMLElement && (target.matches("input, textarea, select, button") || target.isContentEditable)) return;
    if (event.ctrlKey || event.altKey || event.metaKey || !reviewQueue) return;
    const key = event.key.toLowerCase();
    if (key === "j") { event.preventDefault(); moveReviewFocus(1); }
    else if (key === "k") { event.preventDefault(); moveReviewFocus(-1); }
    else if (key === " " && video.src) {
        event.preventDefault();
        if (video.paused) video.play().catch(() => {});
        else video.pause();
    }
});

window.addEventListener("beforeunload", event => {
    if (!reviewDirty) return;
    event.preventDefault();
    event.returnValue = "";
});

renderCues();
resetReview();
