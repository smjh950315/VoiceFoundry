(() => {
    "use strict";

    const queue = document.querySelector("[data-review-queue]");
    if (!queue) return;

    let rows = Array.from(document.querySelectorAll("[data-segment-row]"));
    const audio = queue.querySelector("[data-review-audio]");
    const currentSegment = queue.querySelector("[data-current-segment]");
    const currentInterval = queue.querySelector("[data-current-interval]");
    const currentText = queue.querySelector("[data-current-text]");
    const currentSpeaker = queue.querySelector("[data-current-speaker]");
    const currentTargetSpeaker = queue.querySelector("[data-current-target-speaker]");
    const currentSpeakerMatch = queue.querySelector("[data-current-speaker-match]");
    const currentQuality = queue.querySelector("[data-current-quality]");
    const currentAuthorization = queue.querySelector("[data-current-authorization]");
    const currentGate = queue.querySelector("[data-current-gate]");
    const currentOrigin = queue.querySelector("[data-current-origin]");
    const currentManage = queue.querySelector("[data-current-manage]");
    const audioMessage = queue.querySelector("[data-audio-message]");
    const queuePosition = queue.querySelector("[data-queue-position]");
    const saveState = queue.querySelector("[data-save-state]");
    const notes = queue.querySelector("[data-review-notes]");
    const autoAdvance = queue.querySelector("[data-auto-advance]");
    const removeButton = queue.querySelector("[data-remove-segment]");
    const removeSameSource = queue.querySelector("[data-remove-same-source]");
    const segmentCount = document.querySelector("[data-segment-count]");
    const actionButtons = Array.from(queue.querySelectorAll("[data-review-action]"));
    const token = queue.querySelector("[data-review-token] input[name='__RequestVerificationToken']")?.value;
    let currentIndex = -1;
    let saving = false;

    const isTyping = (event) => {
        const target = event.target;
        return target instanceof HTMLElement &&
            (target.matches("input, textarea, select") || target.isContentEditable);
    };

    const statusClass = (status) => {
        if (status === "Approved") return "completed";
        if (status === "Pending") return "queued";
        return "failed";
    };

    const setButtonsDisabled = (disabled) => {
        actionButtons.forEach(button => button.disabled = disabled);
        if (removeButton) removeButton.disabled = disabled;
    };

    const showEmptyQueue = (hasMore = false) => {
        currentIndex = -1;
        rows.forEach(row => row.classList.remove("is-active"));
        currentSegment.textContent = hasMore ? "請選擇下一筆" : "本頁沒有其他片段";
        currentInterval.textContent = hasMore ? "可從佇列中自行選擇片段。" : "可調整篩選或前往下一頁。";
        queuePosition.textContent = `0 / ${rows.length}`;
        notes.value = "";
        currentText.textContent = "—";
        for (const element of [currentSpeaker, currentTargetSpeaker, currentSpeakerMatch, currentQuality, currentAuthorization, currentGate, currentOrigin])
            element.textContent = "—";
        currentManage.removeAttribute("href");
        audioMessage.textContent = "";
        audio.pause();
        audio.hidden = true;
        audio.removeAttribute("src");
        audio.load();
        setButtonsDisabled(true);
    };

    const selectRow = (index, play = false) => {
        if (index < 0 || index >= rows.length) return;
        rows.forEach((row, rowIndex) => {
            row.classList.toggle("is-active", rowIndex === index);
            row.setAttribute("aria-selected", rowIndex === index ? "true" : "false");
        });
        currentIndex = index;
        setButtonsDisabled(saving);
        const row = rows[index];
        currentSegment.textContent = row.dataset.segmentId || "片段";
        const start = Number(row.dataset.startSeconds).toFixed(3);
        const end = Number(row.dataset.endSeconds).toFixed(3);
        currentInterval.textContent = `${start}–${end} 秒 · 來源 ${row.dataset.sourceId}`;
        queuePosition.textContent = `${index + 1} / ${rows.length}`;
        notes.value = row.dataset.reviewNotes || "";
        currentText.textContent = row.dataset.text || "（沒有逐字稿）";
        currentSpeaker.textContent = row.dataset.speaker || "未標示";
        currentTargetSpeaker.textContent = row.dataset.targetSpeaker || "未標示";
        currentSpeakerMatch.textContent = row.dataset.speakerMatch === "True" ? "符合" : row.dataset.speakerMatch === "False" ? "不符合" : "待確認";
        currentQuality.textContent = row.dataset.qualityFlags
            ? `${row.dataset.quality}：${row.dataset.qualityFlags}` : row.dataset.quality || "待評估";
        currentAuthorization.textContent = row.dataset.authorization || "Pending";
        currentGate.textContent = row.dataset.gate || "—";
        currentOrigin.replaceChildren();
        if (row.dataset.originUrl) {
            const link = document.createElement("a");
            link.href = row.dataset.originUrl;
            link.className = "text-link mono";
            link.textContent = row.dataset.origin || "查看工作";
            currentOrigin.append(link);
        } else currentOrigin.textContent = row.dataset.origin || "沒有來源工作紀錄";
        currentManage.href = row.dataset.manageUrl;
        const hasAudio = row.dataset.hasAudio === "true";
        audio.hidden = !hasAudio;
        audioMessage.textContent = hasAudio ? "播放的是片段的精確起迄區間。" : "這段片段沒有可播放的音訊。";
        if (hasAudio && audio.getAttribute("src") !== row.dataset.previewUrl) {
            audio.src = row.dataset.previewUrl;
            audio.load();
        } else if (!hasAudio) {
            audio.pause();
            audio.removeAttribute("src");
            audio.load();
        }
        row.scrollIntoView({ block: "nearest" });
        if (play && hasAudio) audio.play().catch(() => {});
    };

    const move = (offset, play = false) => {
        if (rows.length === 0) return;
        const nextIndex = Math.min(rows.length - 1, Math.max(0, currentIndex + offset));
        selectRow(nextIndex, play);
    };

    const readError = async (response, operation) => {
        try {
            const payload = await response.json();
            return payload.error || `${operation} failed (${response.status}).`;
        } catch {
            return `${operation} failed (${response.status}).`;
        }
    };

    const saveReview = async (status) => {
        if (saving || currentIndex < 0 || !token) return;
        const savedIndex = currentIndex;
        const row = rows[currentIndex];
        saving = true;
        row.classList.add("is-saving");
        setButtonsDisabled(true);
        saveState.textContent = "Saving…";

        try {
            const body = new URLSearchParams({
                sourceId: row.dataset.sourceId || "",
                segmentId: row.dataset.segmentId || "",
                status,
                notes: notes.value,
            });
            const response = await fetch(queue.dataset.reviewUrl, {
                method: "POST",
                credentials: "same-origin",
                headers: {
                    "Content-Type": "application/x-www-form-urlencoded;charset=UTF-8",
                    "RequestVerificationToken": token,
                    "X-Requested-With": "XMLHttpRequest",
                },
                body,
            });
            if (!response.ok) throw new Error(await readError(response, "Review update"));

            const result = await response.json();
            row.dataset.reviewStatus = result.reviewStatus;
            row.dataset.reviewNotes = result.reviewNotes || "";
            const reviewBadge = row.querySelector("[data-review-status]");
            reviewBadge.textContent = result.reviewStatus;
            reviewBadge.classList.remove("completed", "queued", "failed");
            reviewBadge.classList.add(statusClass(result.reviewStatus));
            const gateBadge = row.querySelector("[data-enrollment-gate]");
            gateBadge.textContent = result.gateMessage;
            gateBadge.classList.remove("completed", "queued", "failed");
            gateBadge.classList.add(result.gateEligible ? "completed" : "queued");
            row.dataset.gate = result.gateMessage;
            currentGate.textContent = result.gateMessage;
            saveState.textContent = "已保存";

            if (queue.dataset.reviewFilter && queue.dataset.reviewFilter !== result.reviewStatus) {
                row.remove();
                rows = rows.filter(candidate => candidate !== row);
                if (segmentCount) {
                    const count = Math.max(0, Number(segmentCount.dataset.count || 0) - 1);
                    segmentCount.dataset.count = String(count);
                    segmentCount.textContent = `${count} 筆片段`;
                }
                if (rows.length && autoAdvance.checked) selectRow(Math.min(savedIndex, rows.length - 1), false);
                else if (rows.length) showEmptyQueue(true);
                else showEmptyQueue();
            } else if (autoAdvance.checked && currentIndex === savedIndex && savedIndex < rows.length - 1) {
                selectRow(savedIndex + 1, false);
            }
        } catch (error) {
            saveState.textContent = error instanceof Error ? error.message : "Review update failed.";
        } finally {
            saving = false;
            row.classList.remove("is-saving");
            setButtonsDisabled(currentIndex < 0);
        }
    };

    const removeSegment = async () => {
        if (saving || currentIndex < 0 || !token || !removeButton) return;
        const savedIndex = currentIndex;
        const row = rows[savedIndex];
        const sourceId = row.dataset.sourceId || "";
        const includeSource = removeSameSource?.checked === true;
        const confirmation = includeSource
            ? `Remove every segment from source '${sourceId}'? This cannot be undone.`
            : `Remove segment '${row.dataset.segmentId}'? This cannot be undone.`;
        if (!window.confirm(confirmation)) return;

        saving = true;
        audio.pause();
        row.classList.add("is-saving");
        setButtonsDisabled(true);
        saveState.textContent = "Removing…";

        try {
            const body = new URLSearchParams({
                sourceId,
                segmentId: row.dataset.segmentId || "",
                removeSameSource: includeSource.toString(),
            });
            const response = await fetch(queue.dataset.deleteUrl, {
                method: "POST",
                credentials: "same-origin",
                headers: {
                    "Content-Type": "application/x-www-form-urlencoded;charset=UTF-8",
                    "RequestVerificationToken": token,
                    "X-Requested-With": "XMLHttpRequest",
                },
                body,
            });
            if (!response.ok) throw new Error(await readError(response, "Segment removal"));

            const result = await response.json();
            const removedRows = includeSource
                ? rows.filter(candidate => candidate.dataset.sourceId === sourceId)
                : [row];
            const removedSet = new Set(removedRows);
            removedRows.forEach(candidate => candidate.remove());
            rows = rows.filter(candidate => !removedSet.has(candidate));

            if (segmentCount) {
                const nextCount = Math.max(0, Number(result.remainingCount || 0));
                segmentCount.dataset.count = nextCount.toString();
                segmentCount.textContent = `${nextCount} 筆片段`;
            }

            saveState.textContent = `已移除 ${result.removedCount} 筆`;
            if (rows.length > 0) {
                selectRow(Math.min(savedIndex, rows.length - 1), false);
            } else {
                showEmptyQueue();
            }
        } catch (error) {
            saveState.textContent = error instanceof Error ? error.message : "Segment removal failed.";
        } finally {
            saving = false;
            row.classList.remove("is-saving");
            if (rows.length > 0) setButtonsDisabled(false);
        }
    };

    rows.forEach(row => {
        row.querySelector("[data-listen]")?.addEventListener("click", (event) => {
            event.stopPropagation();
            selectRow(rows.indexOf(row), true);
        });
        row.addEventListener("click", (event) => {
            if (event.target instanceof Element && event.target.closest("a, button, input, textarea, select")) return;
            selectRow(rows.indexOf(row), false);
        });
    });

    actionButtons.forEach(button => button.addEventListener("click", () => saveReview(button.dataset.reviewAction)));
    removeButton?.addEventListener("click", removeSegment);
    queue.querySelector("[data-queue-previous]")?.addEventListener("click", () => move(-1));
    queue.querySelector("[data-queue-next]")?.addEventListener("click", () => move(1));

    document.addEventListener("keydown", (event) => {
        if (isTyping(event) || event.ctrlKey || event.metaKey || event.altKey) return;
        const key = event.key.toLowerCase();
        if (key === " ") {
            event.preventDefault();
            if (!audio.hidden) {
                if (audio.paused) audio.play().catch(() => {}); else audio.pause();
            }
        } else if (key === "a") {
            event.preventDefault();
            saveReview("Approved");
        } else if (key === "v") {
            event.preventDefault();
            saveReview("NeedsRevision");
        } else if (key === "r") {
            event.preventDefault();
            saveReview("Rejected");
        } else if (key === "j") {
            event.preventDefault();
            move(1);
        } else if (key === "k") {
            event.preventDefault();
            move(-1);
        }
    });

    const firstPending = rows.findIndex(row => row.dataset.reviewStatus === "Pending");
    selectRow(firstPending >= 0 ? firstPending : 0, false);
})();
