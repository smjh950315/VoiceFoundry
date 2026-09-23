import assert from "node:assert/strict";
import test from "node:test";
import { createReviewPlaybackController } from "../wwwroot/js/m7-review-playback.mjs";

function harness() {
    const frames = new Map();
    let nextFrame = 1;
    const video = {
        currentTime: 0, paused: true,
        pause() { this.paused = true; },
        async play() { this.paused = false; },
    };
    const controller = createReviewPlaybackController(video,
        callback => { const id = nextFrame++; frames.set(id, callback); return id; },
        id => frames.delete(id));
    const advance = time => {
        video.currentTime = time;
        for (const [id, callback] of [...frames]) {
            frames.delete(id);
            callback();
        }
    };
    return { video, controller, frames, advance };
}

test("review playback starts and stops at the selected error bounds", async () => {
    const { video, controller, advance } = harness();
    await controller.play(10.125, 10.875);
    assert.equal(video.currentTime, 10.125);
    assert.equal(video.paused, false);
    advance(10.8);
    assert.equal(video.paused, false);
    advance(10.9);
    assert.equal(video.paused, true);
    assert.equal(video.currentTime, 10.875);
});

test("selecting another review interval replaces the old bound", async () => {
    const { video, controller, advance } = harness();
    await controller.play(10, 11);
    await controller.play(20, 21);
    assert.equal(video.currentTime, 20);
    advance(20.5);
    assert.equal(video.paused, false);
    advance(21.1);
    assert.equal(video.currentTime, 21);
    assert.equal(video.paused, true);
});

test("switching to subtitle playback cancels the review bound", async () => {
    const { video, controller, frames, advance } = harness();
    await controller.play(10, 11);
    controller.cancel();
    assert.equal(frames.size, 0);
    advance(12);
    controller.check();
    assert.equal(video.paused, false);
    assert.equal(video.currentTime, 12);
    await assert.rejects(controller.play(4, 4), RangeError);
});
