import { parseSubtitles, validateProject, formatTime, isCueLabeled } from "./subtitle-annotator-core.mjs?v=2";
import { coveringSpeakerChecks, createReviewQueue, filterReviewItems, isolatedSpeakerReviewWorklist, linkReviewItemsToCues, reviewCases, reviewDecisionOptions, reviewQueueCsv, sortReviewItems, speakerCheckCandidates, validateReviewQueue } from "./m7-review-core.mjs?v=7";
import { createReviewPlaybackController, reviewPlaybackWindow } from "./m7-review-playback.mjs?v=2";

const byId = id => document.getElementById(id);
const video = byId("annotation-video");
const videoInput = byId("annotation-video-file");
const subtitleInput = byId("annotation-subtitle-file");
const projectInput = byId("annotation-project-file");
const cueList = byId("annotation-cue-list");
const speakerList = byId("annotation-speaker-list");
const currentSpeakerSelect = byId("annotation-current-speaker");
const currentBackgroundUnclear = byId("annotation-current-background-unclear");
const hideLabeled = byId("annotation-hide-labeled");
const exportButton = byId("annotation-export");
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
const REVIEW_PAGE_SIZE = 50;
let project = null;
let videoUrl = null;
let dirty = false;
let activeCueId = null;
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

function message(value, kind = "") {
    const target = byId("annotation-message");
    target.textContent = value;
    target.className = `annotation-message ${kind}`;
}

function confirmReplacement() {
    return (!dirty && !reviewDirty) || window.confirm("目前標註或覆核決定尚未匯出。確定要替換嗎？");
}

function updateProgress() {
    const count = project?.cues.length ?? 0;
    const assigned = project?.cues.filter(isCueLabeled).length ?? 0;
    byId("annotation-progress").textContent = count
        ? `已標註 ${assigned} / ${count} 句${hideLabeled.checked ? `，列表顯示 ${count - assigned} 句` : ""}`
        : "尚未載入字幕。";
    hideLabeled.disabled = !count;
    const emptyRow = byId("annotation-filter-empty");
    if (emptyRow) emptyRow.hidden = !hideLabeled.checked || assigned < count;
    exportButton.disabled = !count;
}

function renderSpeakers() {
    speakerList.replaceChildren();
    if (!project?.speakers.length) {
        const empty = document.createElement("li");
        empty.className = "field-help";
        empty.textContent = "尚未新增角色。";
        speakerList.append(empty);
        return;
    }
    for (const speaker of project.speakers) {
        const item = document.createElement("li");
        const name = document.createElement("span");
        name.textContent = speaker.name;
        const remove = document.createElement("button");
        remove.type = "button";
        remove.className = "annotation-speaker-delete";
        remove.textContent = "刪除";
        remove.setAttribute("aria-label", `刪除角色 ${speaker.name}`);
        remove.addEventListener("click", () => deleteSpeaker(speaker));
        item.append(name, remove);
        speakerList.append(item);
    }
}

function deleteSpeaker(speaker) {
    const assigned = project.cues.filter(cue => cue.speakerId === speaker.id).length;
    if (assigned && !window.confirm(`角色「${speaker.name}」已指派給 ${assigned} 句。刪除後會清除這些角色指派，補充標記會保留。確定刪除？`)) return;
    for (const cue of project.cues) {
        if (cue.speakerId === speaker.id) cue.speakerId = null;
    }
    project.speakers = project.speakers.filter(item => item.id !== speaker.id);
    dirty = true;
    renderSpeakers();
    renderCues();
    message(`已刪除角色：${speaker.name}${assigned ? `；已清除 ${assigned} 句的角色指派。` : "。"}`, "success");
}

function addSpeakerOptions(select, chosenId) {
    select.replaceChildren(new Option("未標註", ""));
    for (const speaker of project.speakers) select.add(new Option(speaker.name, String(speaker.id)));
    select.value = chosenId === null ? "" : String(chosenId);
}

function syncCueControls(cue) {
    const row = cueList.querySelector(`tr[data-cue-id="${cue.id}"]`);
    if (row) {
        row.querySelector("select").value = cue.speakerId === null ? "" : String(cue.speakerId);
        row.querySelector('input[type="checkbox"]').checked = cue.backgroundSpeakerUnclear;
        row.hidden = hideLabeled.checked && isCueLabeled(cue);
    }
    if (activeCueId === cue.id) {
        currentSpeakerSelect.value = cue.speakerId === null ? "" : String(cue.speakerId);
        currentBackgroundUnclear.checked = cue.backgroundSpeakerUnclear;
    }
    updateProgress();
}

function setSpeaker(cue, speakerId) {
    cue.speakerId = speakerId;
    dirty = true;
    syncCueControls(cue);
}

function setBackgroundUnclear(cue, checked) {
    cue.backgroundSpeakerUnclear = checked;
    dirty = true;
    syncCueControls(cue);
}

function playOrPauseCue(cue) {
    if (!video.src) { message("請先選擇影片。", "error"); return; }
    reviewPlayback.cancel();
    clearPlaybackFocus();
    if (!video.paused && cue.startSeconds <= video.currentTime && video.currentTime < cue.endSeconds) {
        video.pause();
        return;
    }
    video.currentTime = cue.startSeconds;
    void video.play().catch(() => {});
}

function renderCues() {
    cueList.replaceChildren();
    if (!project) {
        const row = cueList.insertRow();
        const cell = row.insertCell();
        cell.colSpan = 5;
        cell.className = "empty-state";
        cell.textContent = "請先匯入字幕。";
        return;
    }
    const fragment = document.createDocumentFragment();
    const reviewByCue = new Map();
    for (const item of reviewQueue?.items ?? []) {
        for (const cueId of item.cueIds) {
            if (!reviewByCue.has(cueId)) reviewByCue.set(cueId, []);
            reviewByCue.get(cueId).push(item);
        }
    }
    for (const cue of project.cues) {
        const row = document.createElement("tr");
        row.dataset.cueId = String(cue.id);
        row.hidden = hideLabeled.checked && isCueLabeled(cue);
        const timeCell = row.insertCell();
        const seek = document.createElement("button");
        seek.type = "button";
        seek.className = "annotation-time";
        seek.textContent = `${formatTime(cue.startSeconds)}–${formatTime(cue.endSeconds)}`;
        seek.title = "跳到這句字幕；播放中再點擊可暫停";
        seek.addEventListener("click", () => playOrPauseCue(cue));
        timeCell.append(seek);
        const textCell = row.insertCell();
        const cueButton = document.createElement("button");
        cueButton.type = "button";
        cueButton.className = "annotation-cue-text";
        cueButton.textContent = cue.text;
        cueButton.title = "播放這句字幕；播放中再點擊可暫停";
        cueButton.addEventListener("click", () => playOrPauseCue(cue));
        textCell.append(cueButton);
        const speakerCell = row.insertCell();
        const select = document.createElement("select");
        select.setAttribute("aria-label", `${formatTime(cue.startSeconds)} 的角色`);
        addSpeakerOptions(select, cue.speakerId);
        select.addEventListener("change", () => {
            setSpeaker(cue, select.value ? Number(select.value) : null);
        });
        speakerCell.append(select);
        const flagCell = row.insertCell();
        const flag = document.createElement("input");
        flag.type = "checkbox";
        flag.checked = cue.backgroundSpeakerUnclear;
        flag.setAttribute("aria-label", `${formatTime(cue.startSeconds)}：遠處／背景語音，說話者難辨`);
        flag.addEventListener("change", () => setBackgroundUnclear(cue, flag.checked));
        flagCell.append(flag);
        const reviewCell = row.insertCell();
        const linked = reviewByCue.get(cue.id) ?? [];
        if (linked.length) {
            const reviewButton = document.createElement("button");
            reviewButton.type = "button";
            reviewButton.className = "annotation-cue-review";
            reviewButton.textContent = `${linked.length} 處`;
            reviewButton.setAttribute("aria-label", `字幕 ${cue.id} 有 ${linked.length} 處 M7 錯誤，跳到第一處`);
            reviewButton.addEventListener("click", () => {
                const matching = visibleReviewItems(linked)[0];
                if (matching) selectReviewItem(matching);
                else reviewMessage("此字幕沒有符合目前篩選條件的覆核片段。", "error");
            });
            reviewCell.append(reviewButton);
        } else reviewCell.textContent = "—";
        fragment.append(row);
    }
    const emptyRow = document.createElement("tr");
    emptyRow.id = "annotation-filter-empty";
    emptyRow.hidden = true;
    const emptyCell = emptyRow.insertCell();
    emptyCell.colSpan = 5;
    emptyCell.className = "empty-state";
    emptyCell.textContent = "所有字幕都已標註；取消勾選即可顯示全部字幕。";
    fragment.append(emptyRow);
    cueList.append(fragment);
    activeCueId = null;
    addSpeakerOptions(currentSpeakerSelect, null);
    updateProgress();
    updateCurrentCue();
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

function renderReview() {
    reviewList.replaceChildren();
    const items = reviewQueue?.items ?? [];
    const filtered = filteredReviewItems();
    const pages = Math.ceil(filtered.length / REVIEW_PAGE_SIZE);
    reviewPage = Math.min(reviewPage, Math.max(0, pages - 1));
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
    if (!reviewQueue) return;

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
    reviewMessage(`案例 ${reviewQueue.caseId}：M4 ${m4} 處、M6 ${m6} 處；已覆核 ${reviewed} / ${items.length}。目前顯示 ${filtered.length} 處；短 M4 ${shortHidden} 處${options.hideSpeakerCovered ? `、M6 人工確認涵蓋 ${coveredHidden} 處` : ""}可由篩選顯示。${reviewQueue.speakerChecks.length ? "" : "此清單無完整 M6 說話者候選；需匯入 M7 報告才能建立。"}`);
    if (!filtered.length) {
        const empty = document.createElement("p");
        empty.className = "field-help";
        empty.textContent = "此篩選條件沒有錯誤時間點。";
        reviewList.append(empty);
        return;
    }
    const fragment = document.createDocumentFragment();
    for (const item of filtered.slice(reviewPage * REVIEW_PAGE_SIZE, (reviewPage + 1) * REVIEW_PAGE_SIZE)) {
        const card = document.createElement("article");
        card.className = `annotation-review-item${item.id === activeReviewId ? " active" : ""}`;
        card.dataset.reviewId = item.id;
        const main = document.createElement("div");
        main.className = "annotation-review-item-main";
        const seek = document.createElement("button");
        seek.type = "button";
        seek.textContent = `${formatTime(item.startSeconds)}–${formatTime(item.endSeconds)}`;
        seek.title = "只播放此錯誤的起訖時間";
        seek.addEventListener("click", () => selectReviewItem(item));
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
    hideLabeled.checked = false;
    for (const row of cueList.querySelectorAll("tr[data-cue-id]")) row.hidden = false;
    cueList.querySelector("tr.review-focus")?.classList.remove("review-focus");
    const row = cueList.querySelector(`tr[data-cue-id="${cueId}"]`);
    row?.classList.add("review-focus");
    if (scroll) row?.scrollIntoView({ behavior: "smooth", block: "center" });
    updateProgress();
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
    const expected = project?.videoFileName?.replace(/\.[^.]+$/u, "");
    if (expected && expected.toLocaleLowerCase() !== caseId.toLocaleLowerCase() &&
        !window.confirm(`M7 案例「${caseId}」與標註影片「${project.videoFileName}」不符。確定兩者時間軸相同並繼續？`)) return false;
    if (videoFileName && project?.videoFileName && videoFileName !== project.videoFileName &&
        !window.confirm(`覆核清單記錄影片「${videoFileName}」，目前為「${project.videoFileName}」。確定繼續？`)) return false;
    return true;
}

function installReviewQueue(queue) {
    reviewPlayback.cancel();
    clearPlaybackFocus();
    reviewQueue = linkReviewItemsToCues(queue, project.cues);
    reviewQueue.videoFileName = project.videoFileName;
    reviewQueue.subtitleFileName = project.subtitleFileName;
    reviewDirty = false;
    reviewPage = 0;
    activeReviewId = null;
    reviewStage.value = "all";
    reviewSort.value = "time";
    reviewPending.checked = false;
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

hideLabeled.addEventListener("change", () => {
    const cuesById = new Map(project.cues.map(cue => [cue.id, cue]));
    for (const row of cueList.querySelectorAll("tr[data-cue-id]")) {
        const cue = cuesById.get(Number(row.dataset.cueId));
        row.hidden = hideLabeled.checked && isCueLabeled(cue);
    }
    updateProgress();
});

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

reviewCase.addEventListener("change", () => {
    if (!sourceReport || !project) return;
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
    if (!project) { reviewMessage("請先載入字幕或標註 JSON。", "error"); reviewFile.value = ""; return; }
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
            const videoStem = project.videoFileName.replace(/\.[^.]+$/u, "");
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
    reviewMessage("覆核 JSON 已開始下載；請另行匯出修改後的字幕標註 JSON。", "success");
});

reviewIsolation.addEventListener("click", () => {
    if (!reviewQueue) return;
    const worklist = isolatedSpeakerReviewWorklist(reviewQueue);
    if (!worklist.intervals.length) return;
    downloadText(`${reviewFileStem()}.isolated-speaker-review.json`,
        JSON.stringify(worklist, null, 2) + "\n", "application/json;charset=utf-8");
    reviewMessage(`已匯出 ${worklist.intervals.length} 段重疊說話工作單；尚未產生個別說話者音軌或完成覆核。`, "success");
});

function updateCurrentCue() {
    reviewPlayback.check();
    updatePlaybackFocus();
    const time = video.currentTime;
    const current = project?.cues.find(cue => cue.startSeconds <= time && time < cue.endSeconds);
    byId("annotation-current-cue-text").textContent = current?.text ?? "目前時間沒有字幕。";
    currentSpeakerSelect.disabled = !current;
    currentBackgroundUnclear.disabled = !current;
    currentBackgroundUnclear.checked = current?.backgroundSpeakerUnclear ?? false;
    if (!current) currentSpeakerSelect.value = "";
    if (activeCueId === (current?.id ?? null)) return;
    cueList.querySelector("tr.active")?.classList.remove("active");
    activeCueId = current?.id ?? null;
    if (current) {
        cueList.querySelector(`tr[data-cue-id="${current.id}"]`)?.classList.add("active");
        addSpeakerOptions(currentSpeakerSelect, current.speakerId);
    }
}

currentSpeakerSelect.addEventListener("change", () => {
    const cue = project?.cues.find(item => item.id === activeCueId);
    if (cue) setSpeaker(cue, currentSpeakerSelect.value ? Number(currentSpeakerSelect.value) : null);
});

currentBackgroundUnclear.addEventListener("change", () => {
    const cue = project?.cues.find(item => item.id === activeCueId);
    if (cue) setBackgroundUnclear(cue, currentBackgroundUnclear.checked);
});

video.addEventListener("timeupdate", updateCurrentCue);
video.addEventListener("seeked", updateCurrentCue);
video.addEventListener("play", () => reviewPlayback.check());
video.addEventListener("error", () => message("瀏覽器無法播放這個影片格式。請改用 MP4 或 WebM。", "error"));

videoInput.addEventListener("change", () => {
    const file = videoInput.files?.[0];
    if (!file) return;
    if (reviewQueue && file.name.replace(/\.[^.]+$/u, "").toLocaleLowerCase() !== reviewQueue.caseId.toLocaleLowerCase() &&
        !window.confirm(`影片「${file.name}」與覆核案例「${reviewQueue.caseId}」不同。確定兩者時間軸相同？`)) {
        videoInput.value = "";
        return;
    }
    reviewPlayback.cancel();
    clearPlaybackFocus();
    if (videoUrl) URL.revokeObjectURL(videoUrl);
    videoUrl = URL.createObjectURL(file);
    video.src = videoUrl;
    byId("annotation-video-name").textContent = file.name;
    if (project) {
        if (project.videoFileName && project.videoFileName !== file.name)
            message(`影片檔名與標註檔記錄的「${project.videoFileName}」不同，請確認時間軸相同。`, "error");
        else message(`已載入影片：${file.name}`, "success");
        project.videoFileName = file.name;
        dirty = true;
        if (reviewQueue && reviewQueue.videoFileName !== file.name) {
            reviewQueue.videoFileName = file.name;
            reviewDirty = true;
        }
    } else message(`已載入影片：${file.name}`, "success");
});

async function readSmallText(file) {
    if (file.size > 10 * 1024 * 1024) throw new Error("檔案超過 10 MB 上限。");
    return file.text();
}

subtitleInput.addEventListener("change", async () => {
    const file = subtitleInput.files?.[0];
    if (!file) return;
    if (!confirmReplacement()) { subtitleInput.value = ""; return; }
    try {
        if (!/\.(srt|vtt)$/i.test(file.name)) throw new Error("請選擇 SRT 或 VTT 字幕檔。");
        const next = parseSubtitles(await readSmallText(file), file.name);
        next.videoFileName = videoInput.files?.[0]?.name ?? project?.videoFileName ?? "";
        resetReview();
        project = next;
        dirty = true;
        activeCueId = null;
        renderSpeakers();
        renderCues();
        message(`已載入 ${project.cues.length} 句字幕。`, "success");
    } catch (error) { message(error.message, "error"); }
    subtitleInput.value = "";
});

projectInput.addEventListener("change", async () => {
    const file = projectInput.files?.[0];
    if (!file) return;
    if (!confirmReplacement()) { projectInput.value = ""; return; }
    try {
        const next = validateProject(JSON.parse(await readSmallText(file)));
        resetReview();
        project = next;
        dirty = false;
        activeCueId = null;
        renderSpeakers();
        renderCues();
        if (videoInput.files?.[0] && videoInput.files[0].name !== project.videoFileName)
            message(`標註檔預期影片「${project.videoFileName}」，目前影片不同。請確認時間軸相同。`, "error");
        else message(`已載入 ${project.cues.length} 句標註${video.src ? "，可以繼續播放影片。" : "；需要播放時請選擇影片。"}`, "success");
    } catch (error) { message(error instanceof SyntaxError ? "JSON 格式無效。" : error.message, "error"); }
    projectInput.value = "";
});

byId("annotation-add-speaker").addEventListener("submit", event => {
    event.preventDefault();
    if (!project) { message("請先匯入字幕。", "error"); return; }
    const input = byId("annotation-speaker-name");
    const name = input.value.trim();
    if (!name) return;
    if (project.speakers.some(speaker => speaker.name.toLocaleLowerCase() === name.toLocaleLowerCase())) {
        message("已有同名角色。", "error"); return;
    }
    if (project.speakers.length >= 1000) { message("角色數量超過上限。", "error"); return; }
    const id = Math.max(0, ...project.speakers.map(speaker => speaker.id)) + 1;
    project.speakers.push({ id, name });
    dirty = true;
    input.value = "";
    renderSpeakers();
    for (const select of cueList.querySelectorAll("select"))
        select.add(new Option(name, String(id)));
    currentSpeakerSelect.add(new Option(name, String(id)));
    message(`已新增角色：${name}`, "success");
});

exportButton.addEventListener("click", () => {
    if (!project) return;
    const blob = new Blob([JSON.stringify(project, null, 2) + "\n"], { type: "application/json;charset=utf-8" });
    const url = URL.createObjectURL(blob);
    const link = document.createElement("a");
    const stem = (project.subtitleFileName || "subtitles").replace(/\.[^.]+$/, "").replace(/[^\w\u4e00-\u9fff.-]+/g, "_");
    link.href = url;
    link.download = `${stem}.annotations.json`;
    document.body.append(link);
    link.click();
    link.remove();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
    dirty = false;
    message("標註 JSON 已開始下載。", "success");
});

window.addEventListener("beforeunload", event => {
    if (!dirty && !reviewDirty) return;
    event.preventDefault();
    event.returnValue = "";
});

renderSpeakers();
resetReview();
