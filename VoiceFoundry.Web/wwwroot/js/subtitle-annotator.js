import { parseSubtitles, validateProject, formatTime } from "./subtitle-annotator-core.mjs";

const byId = id => document.getElementById(id);
const video = byId("annotation-video");
const videoInput = byId("annotation-video-file");
const subtitleInput = byId("annotation-subtitle-file");
const projectInput = byId("annotation-project-file");
const cueList = byId("annotation-cue-list");
const speakerList = byId("annotation-speaker-list");
const currentSpeakerSelect = byId("annotation-current-speaker");
const exportButton = byId("annotation-export");
let project = null;
let videoUrl = null;
let dirty = false;
let activeCueId = null;

function message(value, kind = "") {
    const target = byId("annotation-message");
    target.textContent = value;
    target.className = `annotation-message ${kind}`;
}

function confirmReplacement() {
    return !dirty || window.confirm("目前標註尚未匯出。確定要替換嗎？");
}

function updateProgress() {
    const count = project?.cues.length ?? 0;
    const assigned = project?.cues.filter(cue => cue.speakerId !== null).length ?? 0;
    byId("annotation-progress").textContent = count ? `已標註 ${assigned} / ${count} 句` : "尚未載入字幕。";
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
        item.textContent = speaker.name;
        speakerList.append(item);
    }
}

function addSpeakerOptions(select, chosenId) {
    select.replaceChildren(new Option("未標註", ""));
    for (const speaker of project.speakers) select.add(new Option(speaker.name, String(speaker.id)));
    select.value = chosenId === null ? "" : String(chosenId);
}

function setSpeaker(cue, speakerId) {
    cue.speakerId = speakerId;
    dirty = true;
    const value = speakerId === null ? "" : String(speakerId);
    const row = cueList.querySelector(`tr[data-cue-id="${cue.id}"]`);
    if (row) row.querySelector("select").value = value;
    if (activeCueId === cue.id) currentSpeakerSelect.value = value;
    updateProgress();
}

function playOrPauseCue(cue) {
    if (!video.src) { message("請先選擇影片。", "error"); return; }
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
        cell.colSpan = 3;
        cell.className = "empty-state";
        cell.textContent = "請先匯入字幕。";
        return;
    }
    const fragment = document.createDocumentFragment();
    for (const cue of project.cues) {
        const row = document.createElement("tr");
        row.dataset.cueId = String(cue.id);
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
        fragment.append(row);
    }
    cueList.append(fragment);
    updateProgress();
    updateCurrentCue();
}

function updateCurrentCue() {
    const time = video.currentTime;
    const current = project?.cues.find(cue => cue.startSeconds <= time && time < cue.endSeconds);
    byId("annotation-current-cue-text").textContent = current?.text ?? "目前時間沒有字幕。";
    currentSpeakerSelect.disabled = !current;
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

video.addEventListener("timeupdate", updateCurrentCue);
video.addEventListener("seeked", updateCurrentCue);
video.addEventListener("error", () => message("瀏覽器無法播放這個影片格式。請改用 MP4 或 WebM。", "error"));

videoInput.addEventListener("change", () => {
    const file = videoInput.files?.[0];
    if (!file) return;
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
    if (!dirty) return;
    event.preventDefault();
    event.returnValue = "";
});

renderSpeakers();
