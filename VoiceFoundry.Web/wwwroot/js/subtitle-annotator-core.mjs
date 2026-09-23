const MAX_CUES = 10000;

function parseTime(value) {
    const match = /^(?:(\d+):)?([0-5]?\d):([0-5]\d)[,.](\d{3})$/.exec(value.trim());
    if (!match) return null;
    return (Number(match[1] ?? 0) * 3600) + (Number(match[2]) * 60) + Number(match[3]) + Number(match[4]) / 1000;
}

export function parseSubtitles(source, filename) {
    if (typeof source !== "string" || !source.trim()) throw new Error("字幕檔是空的。");
    const normalized = source.replace(/^\uFEFF/, "").replace(/\r\n?/g, "\n");
    const isVtt = /(?:^|\n)WEBVTT(?:\s|$)/.test(normalized.slice(0, 100));
    const blocks = normalized.split(/\n[ \t]*\n+/);
    const cues = [];
    for (const [blockIndex, block] of blocks.entries()) {
        const lines = block.trim().split("\n");
        if (!lines[0] || (isVtt && /^(WEBVTT|NOTE|STYLE|REGION)(?:\s|$)/.test(lines[0]))) continue;
        const timeIndex = lines.findIndex(line => line.includes("-->"));
        if (timeIndex < 0) throw new Error(`字幕區塊 ${blockIndex + 1} 缺少時間範圍。`);
        const [startText, endAndSettings, ...extra] = lines[timeIndex].split("-->");
        const endText = endAndSettings?.trim().split(/\s+/)[0];
        const startSeconds = parseTime(startText ?? "");
        const endSeconds = parseTime(endText ?? "");
        if (extra.length || startSeconds === null || endSeconds === null || endSeconds <= startSeconds)
            throw new Error(`字幕區塊 ${blockIndex + 1} 的時間範圍無效。`);
        const cueText = lines.slice(timeIndex + 1).join("\n").trim();
        if (!cueText) throw new Error(`字幕區塊 ${blockIndex + 1} 沒有文字。`);
        if (cues.length >= MAX_CUES) throw new Error("字幕數量超過 10,000 筆上限。");
        cues.push({ id: cues.length + 1, startSeconds, endSeconds, text: cueText, speakerId: null, backgroundSpeakerUnclear: false });
    }
    if (!cues.length) throw new Error("找不到有效字幕。");
    return { schemaVersion: 1, videoFileName: "", subtitleFileName: filename, speakers: [], cues };
}

export function validateProject(value) {
    if (!value || value.schemaVersion !== 1 || !Array.isArray(value.speakers) || !Array.isArray(value.cues) || !value.cues.length || value.cues.length > MAX_CUES)
        throw new Error("標註檔版本或字幕資料無效。");
    if (typeof value.videoFileName !== "string" || typeof value.subtitleFileName !== "string")
        throw new Error("標註檔缺少檔名資訊。");
    const speakerIds = new Set();
    const names = new Set();
    if (value.speakers.length > 1000) throw new Error("角色數量超過上限。");
    const speakers = value.speakers.map(speaker => {
        if (!speaker || !Number.isSafeInteger(speaker.id) || speaker.id < 1 || typeof speaker.name !== "string" || !speaker.name.trim() || speaker.name.length > 80 || speakerIds.has(speaker.id) || names.has(speaker.name.trim().toLocaleLowerCase()))
            throw new Error("標註檔的角色資料無效或重複。");
        speakerIds.add(speaker.id);
        names.add(speaker.name.trim().toLocaleLowerCase());
        return { id: speaker.id, name: speaker.name.trim() };
    });
    const cueIds = new Set();
    const cues = value.cues.map(cue => {
        if (!cue || !Number.isSafeInteger(cue.id) || cue.id < 1 || cueIds.has(cue.id) ||
            !Number.isFinite(cue.startSeconds) || !Number.isFinite(cue.endSeconds) || cue.startSeconds < 0 || cue.endSeconds <= cue.startSeconds ||
            typeof cue.text !== "string" || !cue.text.trim() || (cue.speakerId !== null && !speakerIds.has(cue.speakerId)) ||
            (cue.backgroundSpeakerUnclear !== undefined && typeof cue.backgroundSpeakerUnclear !== "boolean"))
            throw new Error("標註檔的字幕時間、文字、角色對應或補充標記無效。");
        cueIds.add(cue.id);
        return { id: cue.id, startSeconds: cue.startSeconds, endSeconds: cue.endSeconds, text: cue.text, speakerId: cue.speakerId, backgroundSpeakerUnclear: cue.backgroundSpeakerUnclear ?? false };
    });
    return { schemaVersion: 1, videoFileName: value.videoFileName, subtitleFileName: value.subtitleFileName, speakers, cues };
}

export function isCueLabeled(cue) {
    return cue.speakerId !== null || cue.backgroundSpeakerUnclear;
}

export function formatTime(seconds) {
    const totalMilliseconds = Math.round(seconds * 1000);
    const hours = Math.floor(totalMilliseconds / 3600000);
    const minutes = Math.floor(totalMilliseconds / 60000) % 60;
    const wholeSeconds = Math.floor(totalMilliseconds / 1000) % 60;
    const milliseconds = totalMilliseconds % 1000;
    return `${String(hours).padStart(2, "0")}:${String(minutes).padStart(2, "0")}:${String(wholeSeconds).padStart(2, "0")}.${String(milliseconds).padStart(3, "0")}`;
}
