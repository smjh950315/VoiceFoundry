(() => {
    "use strict";

    const queue = document.querySelector("[data-review-queue]");
    if (!queue) return;

    const rows = Array.from(document.querySelectorAll("[data-segment-row]"));
    const audio = queue.querySelector("[data-review-audio]");
    const currentSegment = queue.querySelector("[data-current-segment]");
    const currentInterval = queue.querySelector("[data-current-interval]");
    const queuePosition = queue.querySelector("[data-queue-position]");
    const saveState = queue.querySelector("[data-save-state]");
    const notes = queue.querySelector("[data-review-notes]");
    const autoAdvance = queue.querySelector("[data-auto-advance]");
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
    };

    const selectRow = (index, play = false) => {
        if (index < 0 || index >= rows.length) return;
        rows.forEach((row, rowIndex) => {
            row.classList.toggle("is-active", rowIndex === index);
            row.setAttribute("aria-selected", rowIndex === index ? "true" : "false");
        });
        currentIndex = index;
        const row = rows[index];
        currentSegment.textContent = row.dataset.segmentId || "Segment";
        const start = Number(row.dataset.startSeconds).toFixed(3);
        const end = Number(row.dataset.endSeconds).toFixed(3);
        currentInterval.textContent = `${start}–${end} seconds · ${row.dataset.sourceId}`;
        queuePosition.textContent = `${index + 1} / ${rows.length}`;
        notes.value = row.dataset.reviewNotes || "";
        if (audio.getAttribute("src") !== row.dataset.previewUrl) {
            audio.src = row.dataset.previewUrl;
            audio.load();
        }
        row.scrollIntoView({ block: "nearest" });
        if (play) audio.play().catch(() => {});
    };

    const move = (offset, play = false) => {
        if (rows.length === 0) return;
        const nextIndex = Math.min(rows.length - 1, Math.max(0, currentIndex + offset));
        selectRow(nextIndex, play);
    };

    const readError = async (response) => {
        try {
            const payload = await response.json();
            return payload.error || `Review update failed (${response.status}).`;
        } catch {
            return `Review update failed (${response.status}).`;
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
            if (!response.ok) throw new Error(await readError(response));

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
            saveState.textContent = "Saved";

            if (autoAdvance.checked && currentIndex === savedIndex && savedIndex < rows.length - 1) {
                selectRow(savedIndex + 1, false);
            }
        } catch (error) {
            saveState.textContent = error instanceof Error ? error.message : "Review update failed.";
        } finally {
            saving = false;
            row.classList.remove("is-saving");
            setButtonsDisabled(false);
        }
    };

    rows.forEach((row, index) => {
        row.querySelector("[data-listen]")?.addEventListener("click", (event) => {
            event.stopPropagation();
            selectRow(index, true);
        });
        row.addEventListener("click", (event) => {
            if (event.target instanceof Element && event.target.closest("a, button, input, textarea, select")) return;
            selectRow(index, false);
        });
    });

    actionButtons.forEach(button => button.addEventListener("click", () => saveReview(button.dataset.reviewAction)));
    queue.querySelector("[data-queue-previous]")?.addEventListener("click", () => move(-1));
    queue.querySelector("[data-queue-next]")?.addEventListener("click", () => move(1));

    document.addEventListener("keydown", (event) => {
        if (isTyping(event) || event.ctrlKey || event.metaKey || event.altKey) return;
        const key = event.key.toLowerCase();
        if (key === " ") {
            event.preventDefault();
            if (audio.paused) audio.play().catch(() => {}); else audio.pause();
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
