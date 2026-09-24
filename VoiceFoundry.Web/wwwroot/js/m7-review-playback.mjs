export function reviewPlaybackWindow(startSeconds, endSeconds, contextSeconds = 0, mediaDuration = Infinity) {
    if (!Number.isFinite(startSeconds) || !Number.isFinite(endSeconds) || startSeconds < 0 || endSeconds <= startSeconds ||
        !Number.isFinite(contextSeconds) || contextSeconds < 0 ||
        (mediaDuration !== Infinity && (!Number.isFinite(mediaDuration) || mediaDuration <= 0)))
        throw new RangeError("覆核片段的起訖時間無效。");
    const playbackStartSeconds = Math.max(0, startSeconds - contextSeconds);
    const playbackEndSeconds = Math.min(mediaDuration, endSeconds + contextSeconds);
    if (playbackEndSeconds <= playbackStartSeconds || mediaDuration + 0.001 < endSeconds)
        throw new RangeError("覆核片段超出影片長度。");
    return { playbackStartSeconds, playbackEndSeconds, errorStartSeconds: startSeconds, errorEndSeconds: endSeconds };
}

export function createReviewPlaybackController(video, requestFrame = callback => requestAnimationFrame(callback),
    cancelFrame = handle => cancelAnimationFrame(handle)) {
    let range = null;
    let frame = null;
    let generation = 0;

    function cancel() {
        generation++;
        range = null;
        if (frame !== null) cancelFrame(frame);
        frame = null;
    }

    function check() {
        if (!range) return;
        if (video.currentTime >= range.endSeconds) {
            const endSeconds = range.endSeconds;
            cancel();
            video.pause();
            video.currentTime = endSeconds;
            return;
        }
        if (!video.paused && frame === null) {
            frame = requestFrame(() => {
                frame = null;
                check();
            });
        }
    }

    function seek(startSeconds) {
        if (!Number.isFinite(startSeconds) || startSeconds < 0)
            throw new RangeError("覆核片段的起始時間無效。");
        cancel();
        video.pause();
        video.currentTime = startSeconds;
    }

    async function play(startSeconds, endSeconds) {
        if (!Number.isFinite(startSeconds) || !Number.isFinite(endSeconds) || startSeconds < 0 || endSeconds <= startSeconds)
            throw new RangeError("覆核片段的起訖時間無效。");
        cancel();
        video.pause();
        range = { startSeconds, endSeconds };
        const currentGeneration = generation;
        video.currentTime = startSeconds;
        try {
            await video.play();
        } catch (error) {
            if (generation === currentGeneration) cancel();
            throw error;
        }
        if (generation === currentGeneration) check();
    }

    return { play, seek, check, cancel };
}
