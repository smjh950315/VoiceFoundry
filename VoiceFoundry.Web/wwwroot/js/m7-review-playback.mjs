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

    return { play, check, cancel };
}
