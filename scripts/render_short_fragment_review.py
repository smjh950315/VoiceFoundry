#!/usr/bin/env python3
"""Render an offline listening queue and proxy-only report from a frozen batch."""
import argparse
from collections import Counter
import hashlib
import html
import json
from pathlib import Path
import wave

from short_fragment_batch import POLICIES, file_record, read, validate_inputs, write


LABELS = {"same_cue_fragment": "同一句內的碎片", "cross_speaker": "參考標註含不同角色",
          "overlap": "可能重疊", "complete_short_candidate": "可能完整的短句", "uncertain": "待判斷"}
POLICY_NAMES = {"current_drop": "目前不整合", "rules_020": "保守規則 0.2 秒",
                "rules_100": "同視窗對照 1.0 秒", "smart_100": "Smart Turn＋1.0 秒",
                "rules_plus_smart": "保守規則＋Smart Turn 擴充"}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--directory", type=Path, required=True)
    args = parser.parse_args()
    root = args.directory.resolve()
    manifest, candidates, result = (read(root / name) for name in ("manifest.json", "candidates.json", "results.json"))
    if result["manifest_sha256"] != hashlib.sha256((root / "manifest.json").read_bytes()).hexdigest():
        raise ValueError("Result and manifest do not match.")
    predictions = {p["id"]: p for p in result["predictions"]}
    selected = []
    audio_paths = {c["case_id"]: c["paths"]["audio"] for c in manifest["cases"]}
    context_directory = root / "context-clips"
    context_directory.mkdir(exist_ok=True)
    for c in candidates:
        if c["selected_for_review"]:
            context_start = max(0, c["start_seconds"] - 6,
                                min([c["start_seconds"] - 1.5] + [cue["startSeconds"] - .25 for cue in c["reference_cues"]]))
            context_end = min(c["end_seconds"] + 6,
                              max([c["end_seconds"] + 1.5] + [cue["endSeconds"] + .25 for cue in c["reference_cues"]]))
            context_path = context_directory / (c["id"] + ".wav")
            with wave.open(audio_paths[c["case_id"]], "rb") as source:
                params = source.getparams()
                context_end = min(context_end, params.nframes / params.framerate)
                source.setpos(round(context_start * params.framerate))
                frames = source.readframes(round(context_end * params.framerate) - round(context_start * params.framerate))
            with wave.open(str(context_path), "wb") as target:
                target.setparams(params)
                target.writeframes(frames)
            selected.append(dict(c, prediction=predictions[c["id"]], category_label=LABELS[c["category"]],
                                 context_clip=dict(path="context-clips/" + context_path.name,
                                                   start_seconds=context_start, end_seconds=context_end)))
    selected.sort(key=lambda c: (not bool(c.get("user_reported_issue")), c["case_id"], c["start_seconds"]))
    payload = json.dumps(dict(samples=selected, manifest_sha256=result["manifest_sha256"],
                              policies=POLICY_NAMES), ensure_ascii=False).replace("<", "\\u003c")
    page = TEMPLATE.replace("__PAYLOAD__", payload).replace("__COUNT__", str(len(selected)))
    (root / "review.html").write_text(page, encoding="utf-8")
    metrics = result["proxy_metrics"]["m4_context"]["all_candidates"]
    lines = ["# 短片段整合：第一批離線試驗", "",
             "狀態：模型試驗完成；逐筆人工合併與裁切標註尚待覆核。尚未接入正式管線。", "",
             f"候選配對 {len(candidates)} 組；分層試聽樣本 {len(selected)} 組。僅使用 case-001／002 calibration。",
             "分類來自已固定的 M7 參考標註；同一字幕不等於一定要合併，字幕邊界也不等於實際字音邊界。", "",
             "## 固定設定", "",
             "- 模型：Smart Turn v3.2 CPU ONNX；CPUExecutionProvider，單執行緒。",
             f"- 模型 SHA-256：`{result['model_sha256']}`。",
             "- 機率門檻：官方預設 0.5，未做門檻搜尋。主要輸入最多 8 秒同 M4 標籤上下文；短片段單獨輸入另作敏感度比較。",
             "- 候選：至少一段短於 1 秒，間隔 -0.5～1 秒，跨度不超過 20 秒，排除既有 excluded_intervals。",
             "- 實際整合提案均要求相同 M4 標籤、非負間隔、沒有 M4 重疊或其他標籤侵入，兩段發聲區間合計至少 1 秒。",
             "- 配對獨立評估，不是遞迴整合後的最終資料集。参考標註完全不參與模型輸入與策略決策。", "",
             "## 依既有標註的初步比較（不是人工確認的準確率）", "",
             "| 策略 | 提議整合 | 同字幕碎片提議整合 | 跨角色疑慮 | 重疊疑慮 | 尚無明確初判 |",
             "|---|---:|---:|---:|---:|---:|"]
    for policy in POLICIES:
        m = metrics[policy]
        lines.append(f"| {POLICY_NAMES[policy]} | {m.get('merged_pairs',0)} | {m.get('proxy_positive_merged',0)} / {m.get('proxy_positive_pairs',0)} | {m.get('proxy_cross_speaker_merged',0)} | {m.get('proxy_overlap_merged',0)} | {m.get('proxy_uncertain_merged',0)} |")
    positive = [c for c in candidates if c["proxy_decision"] == "merge_candidate"]
    eligible_positive = sum(c["deployment_guards_pass"] for c in positive)
    lines += ["", f"同字幕碎片共 {len(positive)} 對，其中只有 {eligible_positive} 對通過 M4／重疊／合計長度的共同限制。其餘不能歸因為 Smart Turn 判斷失敗。",
              "共同限制只看部署時可取得的資料；跨角色與重疊疑慮欄則來自參考標註，兩者可能不一致。", ""]
    anchor = next(c for c in selected if c.get("user_reported_issue"))
    p = anchor["prediction"]
    lines += ["", "## 使用者指出的 case-001「まあいい」", "",
              f"- 原始兩段：44.787776–45.382003、45.993209–48.777589；間隔 {anchor['gap_seconds']:.6f} 秒。",
              f"- M4 上下文輸入的發言完成機率：{p['m4_context']['probability_complete']:.6f}；Smart Turn 策略提議整合。",
              f"- 短片段單獨輸入的完成機率：{p['left_only']['probability_complete']:.6f}；不提議整合。",
              f"- 上下文範圍：{anchor['windows']['m4_context'][0]:.6f}–{anchor['windows']['m4_context'][1]:.6f} 秒；参考角色為 {', '.join(anchor['context_reference_speakers'])}。",
              "- 上下文已混入不同角色，單段又不足 1 秒。因此不能宣稱模型已可靠救回此例，更不能用這一例調整門檻。", "",
              "## 成本與限制", "",
              f"- 實際計算 {result['timing']['unique_windows']} 個唯一輸入視窗；整個推論工作含音訊重採樣與試聽片段輸出 {result['timing']['total_seconds_including_audio_and_review_clips']:.2f} 秒。",
              f"- 單視窗前處理中位數 {result['timing']['feature_ms_median']:.2f} ms，ONNX 推論中位數 {result['timing']['inference_ms_median']:.2f} ms。此為本機、暖機後、單執行緒觀測，不代表完整管線省時。",
              f"- {result['verified_file_count']} 個來源／模型檔案在執行前後雜湊一致；未重跑 M1～M9，未改原始資料庫、字幕或正式設定。",
              "- 直接沿用模型輸出的完成機率；輸出張量雖命名 logits，官方介面視其為 sigmoid 機率，未再次套 sigmoid。",
              "- 參考標註採 evaluation/labels.json。case-002 的可編輯字幕草稿僅部分已標註，因此不作為評分真值。早期 001／002／003 診斷保留但不納入本報告；004 另修正微小浮點誤差被視為負間隔的問題（1 微秒容差），模型門檻未改。",
              "- 暫不通過自動整合驗收：仍存在跨角色／重疊疑慮，人工合併標註尚未完成。", "",
              "## 下一步", "",
              "先完成 review.html 的試聽標註。若確認疑慮主要源自 M4 說話者混淆，先比較官方 Community-1／修正說話者邊界，再決定是否接入 M4b；不以放宽 Smart Turn 或時間門檻補救。", "",
              "瀏覽器覆核進度暫存在 localStorage；完成後使用頁面的「匯出覆核結果」保存 JSON。未匯出的進度不屬於本批固定證據。", "",
              "產物：manifest.json、candidates.json、results.json、frozen-inputs.json、review.html、clips/。", ""]
    (root / "report.md").write_text("\n".join(lines), encoding="utf-8")
    validate_inputs(manifest)
    write(root / "review-assets.json", dict(renderer=file_record(__file__), files=[file_record(p) for p in context_directory.glob("*.wav")]))
    print(root / "report.md")
    print(root / "review.html")


TEMPLATE = r'''<!doctype html>
<html lang="zh-Hant"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>短片段整合 · 第一批覆核</title>
<style>
:root{color-scheme:light;font-family:"Microsoft JhengHei",system-ui,sans-serif;color:#20313c;background:#f2f5f6;font-size:15px}
*{box-sizing:border-box}body{margin:0}main{max-width:1040px;margin:auto;padding:30px 24px 70px}header{padding:20px 0 12px}h1{font-size:30px;margin:6px 0 14px}h2{font-size:19px;margin:0}.eyebrow{font-size:12px;letter-spacing:2px;color:#52717b;font-weight:700}.muted{color:#627580;line-height:1.7}.notice{background:#fff2d5;border-left:4px solid #c98a20;padding:12px 16px;margin:18px 0;line-height:1.7}.toolbar{display:flex;gap:12px;align-items:center;flex-wrap:wrap;background:#fff;padding:15px;border:1px solid #d9e1e5;border-radius:12px;margin:20px 0}.toolbar label{display:flex;align-items:center;gap:8px}button,select,input{font:inherit}button,select{border:1px solid #b7c9cf;border-radius:7px;padding:8px 12px;background:white;color:#24464f}button{cursor:pointer}button:hover{background:#e8f2f2}button.primary{background:#186664;color:white;border-color:#186664}button.primary:hover{background:#104d4c}#progress{margin-left:auto;font-weight:600}.card{border:1px solid #d4e0e3;border-radius:14px;background:white;padding:22px;margin:16px 0;box-shadow:0 3px 12px #23394306}.card.anchor{border-top:4px solid #258381}.top{display:flex;justify-content:space-between;gap:15px;align-items:center}.pill{font-size:12px;border-radius:20px;padding:5px 10px;background:#edf4f4;color:#31615f}.meta{font-size:13px;margin:10px 0;color:#647882}.subtitle{font-size:17px;line-height:1.8;background:#f6f8f9;padding:12px;border-radius:8px;white-space:pre-wrap}.timeline{height:40px;position:relative;margin:18px 0 10px;background:#edf0f2;border-radius:5px;overflow:hidden}.bar{position:absolute;top:0;height:100%;display:flex;align-items:center;justify-content:center;font-size:12px;overflow:hidden;white-space:nowrap;min-width:2px}.left{background:#b9d9d4}.right{background:#bad5ee}.playhead{position:absolute;top:0;height:100%;width:2px;background:#a93728;pointer-events:none}.play{display:flex;align-items:center;gap:10px;flex-wrap:wrap}audio{height:38px;width:min(430px,100%)}.review{border-top:1px solid #e5ecee;margin-top:18px;padding-top:16px;display:flex;gap:12px;align-items:center;flex-wrap:wrap}.review label{font-size:13px}.review input{width:105px;border:1px solid #bdcbd0;padding:8px;border-radius:6px}.review input.notes{flex:1;min-width:200px}.error{color:#a72828;min-height:18px;font-size:13px;margin-top:6px}details{margin-top:12px;color:#536c77;font-size:13px;line-height:1.8}summary{cursor:pointer}.details-grid{display:grid;grid-template-columns:1fr 1fr;gap:12px;margin-top:8px}.hidden{display:none}.small{font-size:12px}#empty{text-align:center;padding:40px;color:#6c7c85}a{color:#166b70}@media(max-width:650px){main{padding:18px 12px}h1{font-size:25px}.card{padding:16px}.details-grid{grid-template-columns:1fr}#progress{margin-left:0}}
</style>
<main><header><div class="eyebrow">VOICEFOUNDRY · BATCH 01</div><h1>把完整發言找回來</h1><p class="muted">共 __COUNT__ 組試聽樣本。先聽兩段及中間停頓，再判斷能否作為同一份訓練素材。<br>這是離線覆核頁，選擇不會更動原始音訊、標註或正式處理結果。</p></header>
<div class="notice">這批分類是依既有字幕與說話者標註推導，尚未逐筆確認。請特別留意換人、重疊與截字；模型建議預設收起，避免影響你的判斷。</div>
<div class="toolbar"><label>案例 <select id="case"><option value="">全部</option><option>case-001</option><option>case-002</option></select></label><label>進度 <select id="status"><option value="">全部</option><option value="pending">尚未覆核</option><option value="done">已填寫</option></select></label><button id="export" class="primary">匯出覆核結果</button><span id="progress"></span></div>
<p class="muted small">進度暫存在此瀏覽器；完成後請匯出 JSON 保存。起訖時間為原始音訊的秒數，可先留白，表示尚未確認精確裁切。</p><section id="export-panel" class="card hidden"><h2>覆核結果已產生</h2><p class="muted">可下載 JSON；若瀏覽器不支援下載，點入下方內容，全選後複製保存。</p><p><a id="download-review" download="short-fragment-batch1-human-review.json">下載覆核 JSON</a></p><textarea id="export-data" aria-label="覆核結果 JSON" readonly rows="10" style="width:100%;font:12px monospace;padding:12px;border:1px solid #bdcbd0;border-radius:8px"></textarea></section><div id="list"></div><div id="empty" class="hidden">目前篩選沒有樣本。</div><footer class="muted small">原始停頓保留。模型只判斷發言是否結束，不證明兩段屬於同一角色。</footer></main>
<script>
const DATA=__PAYLOAD__;
const storageKey='voicefoundry-short-fragment-review:'+DATA.manifest_sha256;
let answers={};try{answers=JSON.parse(localStorage.getItem(storageKey)||'{}')}catch{}
const esc=s=>String(s??'').replace(/[&<>"']/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
const ts=s=>`${Math.floor(s/60).toString().padStart(2,'0')}:${(s%60).toFixed(3).padStart(6,'0')}`;
function progress(){document.querySelector('#progress').textContent=`${DATA.samples.filter(c=>answers[c.id]?.decision&&answers[c.id].decision!=='pending').length} / ${DATA.samples.length} 已填寫`}
function save(id,card){const decision=card.querySelector('.decision').value;const a=card.querySelector('.start').value,b=card.querySelector('.end').value;const error=card.querySelector('.error');error.textContent='';if((a===''&&b!=='')||(a!==''&&b==='')||(a!==''&&(!Number.isFinite(+a)||!Number.isFinite(+b)||+a>=+b||+a<0))){error.textContent='請填入有效的起訖時間，或兩欄都留白。';return false}answers[id]={decision,start_seconds:a===''?null:+a,end_seconds:b===''?null:+b,notes:card.querySelector('.notes').value,updated_at:new Date().toISOString()};try{localStorage.setItem(storageKey,JSON.stringify(answers))}catch{error.textContent='瀏覽器無法保存進度，請立即匯出。'}progress();return true}
function render(){const container=document.querySelector('#list');document.querySelectorAll('audio').forEach(a=>a.pause());container.innerHTML='';let count=0;for(const c of DATA.samples){const done=answers[c.id]?.decision&&answers[c.id].decision!=='pending';if(document.querySelector('#case').value&&document.querySelector('#case').value!==c.case_id)continue;if(document.querySelector('#status').value==='pending'&&done||document.querySelector('#status').value==='done'&&!done)continue;count++;const p=c.prediction,a=p.review_clip.start_seconds,b=p.review_clip.end_seconds,span=b-a;const card=document.createElement('article');card.className='card'+(c.user_reported_issue?' anchor':'');const cues=[...new Map(c.reference_cues.map(x=>[x.id,x])).values()];const val=answers[c.id]||{};card.innerHTML=`<div class="top"><h2>${esc(c.case_id)} · ${ts(c.start_seconds)}–${ts(c.end_seconds)}</h2>${c.user_reported_issue?'<span class="pill">你指出的「まあいい」</span>':''}</div><div class="meta">前段 ${(c.parts[0].endSeconds-c.parts[0].startSeconds).toFixed(3)} 秒 · 間隔 ${c.gap_seconds.toFixed(3)} 秒 · 後段 ${(c.parts[1].endSeconds-c.parts[1].startSeconds).toFixed(3)} 秒</div><div class="subtitle">${cues.map(x=>`${esc(x.referenceSpeakers?.join(' / ')||'未標示')}：${esc(x.text.replaceAll('\\u3000','　'))}`).join('<br>')||'此處沒有可對照的字幕'}</div><div class="timeline">${c.parts.map((t,i)=>`<div class="bar ${i?'right':'left'}" style="left:${100*(t.startSeconds-a)/span}%;width:${100*(t.endSeconds-t.startSeconds)/span}%">${i?'後段':'前段'}</div>`).join('')}<div class="playhead"></div></div><div class="play"><audio controls preload="none" src="${esc(p.review_clip.path)}"></audio><button class="play-left">只聽前段</button><button class="play-right">只聽後段</button></div><div class="review"><label>判斷 <select class="decision"><option value="pending">尚未覆核</option><option value="merge">可以合併</option><option value="keep_separate">維持分開</option><option value="reject_mixed">不同角色／重疊，不合併</option><option value="uncertain">不確定，需要再查</option></select></label><label>起點 <input class="start" type="number" min="0" step="0.001" placeholder="秒" value="${esc(val.start_seconds??'')}"></label><label>終點 <input class="end" type="number" min="0" step="0.001" placeholder="秒" value="${esc(val.end_seconds??'')}"></label><input class="notes" aria-label="覆核備註" placeholder="備註（選填）" value="${esc(val.notes||'')}"></div><div class="error" role="status"></div><details><summary>查看模型與抽樣資訊</summary><div class="details-grid"><div>抽樣初判：${esc(c.category_label)}<br>M4 標籤：${esc(c.parts.map(t=>t.speaker).join(' → '))}<br>參考角色：${esc(c.reference_speakers.join(' / '))}</div><div>完成機率（M4 上下文）：${(p.m4_context.probability_complete*100).toFixed(1)}%<br>完成機率（前段單獨）：${(p.left_only.probability_complete*100).toFixed(1)}%<br>上下文參考角色：${esc(c.context_reference_speakers.join(' / '))}</div></div><div>保守規則：${p.m4_context.policies.rules_020?'提議合併':'不合併'}；Smart Turn：${p.m4_context.policies.smart_100?'提議合併':'不合併'}。完成機率不是同角色機率，也不是合併正確率。</div><div class="small">${esc(c.id)}</div></details>`;
container.append(card);card.querySelector('.decision').value=val.decision||'pending';card.querySelectorAll('.review input,.review select').forEach(el=>el.addEventListener('change',()=>save(c.id,card)));const audio=card.querySelector('audio');let stopAt=null;audio.addEventListener('play',()=>document.querySelectorAll('audio').forEach(other=>{if(other!==audio)other.pause()}));audio.addEventListener('timeupdate',()=>{card.querySelector('.playhead').style.left=`${100*audio.currentTime/span}%`;if(stopAt!==null&&audio.currentTime>=stopAt){audio.pause();stopAt=null}});audio.addEventListener('ended',()=>stopAt=null);function playPart(t){stopAt=t.endSeconds-a;audio.currentTime=Math.max(0,t.startSeconds-a);audio.play().catch(e=>{card.querySelector('.error').textContent='無法播放：'+e.message})}card.querySelector('.play-left').onclick=()=>playPart(c.parts[0]);card.querySelector('.play-right').onclick=()=>playPart(c.parts[1]);}
document.querySelector('#empty').classList.toggle('hidden',count>0);progress()}
const renderCards=render;
render=()=>{renderCards();document.querySelectorAll('#list .card').forEach(card=>{const id=card.querySelector('details .small').textContent;const sample=DATA.samples.find(c=>c.id===id);const details=document.createElement('details');details.innerHTML=`<summary>聽前後文（${ts(sample.context_clip.start_seconds)}–${ts(sample.context_clip.end_seconds)}）</summary><p class="small">這段包含額外上下文，時間條上的前後兩段仍是本題要判斷的範圍。</p><audio controls preload="none" src="${esc(sample.context_clip.path)}"></audio>`;card.querySelector('.play').after(details);details.querySelector('audio').addEventListener('play',()=>document.querySelectorAll('audio').forEach(other=>{if(other!==details.querySelector('audio'))other.pause()}));})};
document.querySelector('#case').onchange=render;document.querySelector('#status').onchange=render;
let lastExportUrl=null;
document.querySelector('#export').onclick=()=>{if(document.querySelectorAll('.error').length&&[...document.querySelectorAll('.error')].some(e=>e.textContent)){alert('請先修正頁面上的起訖時間錯誤。');return}const payload={schema_version:1,manifest_sha256:DATA.manifest_sha256,exported_at:new Date().toISOString(),reviews:DATA.samples.map(c=>({id:c.id,...(answers[c.id]||{decision:'pending',start_seconds:null,end_seconds:null,notes:''})}))};const text=JSON.stringify(payload,null,2);document.querySelector('#export-data').value=text;if(lastExportUrl)URL.revokeObjectURL(lastExportUrl);lastExportUrl=URL.createObjectURL(new Blob([text],{type:'application/json'}));document.querySelector('#download-review').href=lastExportUrl;document.querySelector('#export-panel').classList.remove('hidden');document.querySelector('#export-panel').scrollIntoView({block:'start'});};
render();
</script></html>'''


if __name__ == "__main__":
    main()
