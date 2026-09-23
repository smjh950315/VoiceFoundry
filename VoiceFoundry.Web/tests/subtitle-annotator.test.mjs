import assert from "node:assert/strict";
import test from "node:test";
import { parseSubtitles, validateProject, formatTime, isCueLabeled } from "../wwwroot/js/subtitle-annotator-core.mjs";

test("SRT preserves multiline text and millisecond timing", () => {
    const project = parseSubtitles("\uFEFF1\r\n00:00:01,250 --> 00:00:02,500\r\n第一行\r\n第二行\r\n\r\n2\r\n00:00:03,000 --> 00:00:04,000\r\n結束", "dialog.srt");
    assert.equal(project.cues.length, 2);
    assert.deepEqual(project.cues[0], { id: 1, startSeconds: 1.25, endSeconds: 2.5, text: "第一行\n第二行", speakerId: null, backgroundSpeakerUnclear: false });
    assert.equal(formatTime(project.cues[0].startSeconds), "00:00:01.250");
});

test("WebVTT accepts cue identifiers and settings", () => {
    const project = parseSubtitles("WEBVTT\n\nNOTE ignored\n\nopening\n00:01.000 --> 00:02.500 align:start\nHello <b>world</b>", "dialog.vtt");
    assert.equal(project.cues[0].text, "Hello <b>world</b>");
    assert.equal(project.cues[0].startSeconds, 1);
});

test("malformed timestamps and empty subtitles are rejected", () => {
    assert.throws(() => parseSubtitles("1\n00:00:02,000 --> 00:00:01,000\nBackwards", "bad.srt"), /時間範圍無效/);
    assert.throws(() => parseSubtitles(" \n", "empty.srt"), /空的/);
});

test("annotated JSON round trips and rejects unknown speakers", () => {
    const project = parseSubtitles("1\n00:00:00,000 --> 00:00:01,000\nHello", "a.srt");
    project.videoFileName = "movie.mp4";
    project.speakers.push({ id: 1, name: "旁白" });
    project.cues[0].speakerId = 1;
    assert.deepEqual(validateProject(JSON.parse(JSON.stringify(project))), project);
    project.cues[0].speakerId = 2;
    assert.throws(() => validateProject(project), /角色對應或補充標記無效/);
});

test("optional background speaker mark labels a cue and preserves older JSON", () => {
    const project = parseSubtitles("1\n00:00:00,000 --> 00:00:01,000\n遠處的聲音", "a.srt");
    assert.equal(isCueLabeled(project.cues[0]), false);
    project.cues[0].backgroundSpeakerUnclear = true;
    assert.equal(isCueLabeled(project.cues[0]), true);
    assert.deepEqual(validateProject(JSON.parse(JSON.stringify(project))), project);

    const oldProject = structuredClone(project);
    delete oldProject.cues[0].backgroundSpeakerUnclear;
    assert.equal(validateProject(oldProject).cues[0].backgroundSpeakerUnclear, false);
    oldProject.cues[0].backgroundSpeakerUnclear = "true";
    assert.throws(() => validateProject(oldProject), /補充標記無效/);
});
