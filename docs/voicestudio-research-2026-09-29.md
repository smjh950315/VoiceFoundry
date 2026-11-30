# VoiceStudio 研究與 VoiceFoundry 對照

研究日期：2026-09-29。VoiceStudio 原始碼固定在 [`eef0e2304be21c9bfd08cfca0254918522105b06`](https://github.com/debpalash/VoiceStudio/commit/eef0e2304be21c9bfd08cfca0254918522105b06)；VoiceFoundry 對照 checkout 為 `a99857f654d6520af3a771762c43194be506eaa5`。本次閱讀公開原始碼、文件、Release、CI 與近期 issue，並核對本地介面及實作；沒有安裝 VoiceStudio、下載模型或執行推論。

## 結論

VoiceStudio 是完整的本地語音製作應用，主軸是聲音複製、TTS、聲音設計、影片配音、聽寫及有聲書。對 VoiceFoundry 最有價值的部分是聲學時間對齊、模型執行狀態、獨立程序隔離，以及從可靠的說話者片段挑選複製參考音訊的工作流。它適合作為外部比較工具或資料集的下游使用者；現有證據不足以判定其說話者分離或日文轉錄優於本案。產品範圍見 [README][readme] 與 [引擎目錄][engines]。

目前最新正式版為 **v0.5.6，2026-09-23 發布**，提供 Windows x64 `.exe`、macOS DMG、Linux AppImage/deb。Electron 已是唯一維護中的桌面介面；v0.5.3 是最後一個 Tauri 版本。舊 Tauri 的 MSI、WebView2 或 `tauri:desktop-prod` 指令不能當成現行安裝步驟。來源：[Release][release]、[Electron 文件][electron]。

## 實際架構

| 邊界 | 實作 | 研究重點 |
| --- | --- | --- |
| 桌面與 Web UI | Electron、React、TypeScript、Tailwind、TanStack、wavesurfer.js | 同一套介面覆蓋聲音庫、編輯、播放、模型及工作流程 |
| 應用後端 | Python FastAPI，SQLite 與模型服務 | UI 使用相對 `/api`；桌面主程序代理到本地後端 |
| 模型介面 | `TTSBackend`、`ASRBackend` 與引擎登錄 | 引擎描述可用性、能力及裝置相容性；ASR 回傳共同字典格式 |
| 獨立引擎 | `SubprocessBackend`、個別 Python 環境 | 長度前綴 JSON 經 stdin/stdout 傳輸，處理程序生命週期及逾時 |
| 原生模型 | audio.cpp server/CLI、GGUF | 透過本地 HTTP 或程序參數呼叫，不要求模型直接載入主後端 |
| 原生聽寫控制 | Rust desktop bridge | 麥克風控制、焦點保存、剪貼簿及文字插入；ASR 留在 Python |
| 對外整合 | HTTP、WebSocket、MCP、JSON-RPC | 音訊資料與桌面控制分開，提供無 UI 的使用方式 |

桌面 supervisor 可附接既有後端或啟動已準備好的 Python 環境，處理崩潰重啟及關閉。其 UI 能顯示引擎路由與載入後的實際執行證據，這比只顯示「電腦有 GPU」更有參考價值。來源：[Electron][electron]、[模型介面][tts-source]、[ASR 介面][asr-source]、[程序隔離][subprocess-source]、[執行證據][evidence-source]、[語音服務][speech]。

核心模型與路由仍集中在大型 Python 模組：此快照的 `tts_backend.py` 約 4,061 行、`asr_backend.py` 約 4,049 行、`model_manager.py` 約 3,817 行。這表示直接移植整套服務會連帶引入大量狀態、依賴與產品邏輯。VoiceFoundry 已有分階段的型別介面，借鑑時宜維持既有邊界。上述行數由本次讀取的快照計算；本地邊界見 [架構](architecture.md)。

## 與資料集處理最相關的實作

### 轉錄與聲學對齊

WhisperX 是 CUDA／一般 CPU 主機的預設 ASR 選項，使用 faster-whisper／CTranslate2 轉錄，再呼叫 wav2vec2 forced alignment。`load_align_model` 依語言與裝置快取模型；`forced_align` 是可獨立使用的服務，不必綁定同一個轉錄引擎。對齊模型不可用或對齊失敗時會保留原始結果。來源：[WhisperX 引擎說明][whisperx-guide]、[實作第 546–630 行及第 1014–1074 行][asr-source]。

這與 VoiceFoundry 的 M8 有直接關聯：目前 [`ProportionalWordAlignmentWorker`](../VoiceFoundry.Processing.Alignment.Proportional/ProportionalWordAlignmentWorker.cs) 明確不讀取波形，只把文字投影到既有片段區間。可新增實作 [`IWordAlignmentWorker`](../VoiceFoundry.Core/Abstractions/IWordAlignmentWorker.cs) 的聲學對齊 provider，保留比例對齊作為明確標示的 fallback。是否成功對齊、語言模型、執行裝置與失敗原因都應寫入輸出；文件宣稱的毫秒精度不能直接視為本案日文素材的實測結果。

README 的 **646 種語言主要指 OmniVoice TTS 模型目錄**。它不代表所有 ASR、forced aligner、TTS 引擎都支援 646 種語言，也不代表所有語言的品質相同。來源：[語言目錄][languages]、[OmniVoice 模型卡][omnivoice-card]。

### 說話者分離與降級

預設為 `pyannote/speaker-diarization-3.1`，搭配 segmentation-3.0 及 WeSpeaker embedding。工作執行時只解析已安裝的本地模型；HF 授權／token 是安裝 gated 模型時的條件。Python 依賴將 `pyannote-audio` 限制在 3.x，以配合既有 WhisperX 相容性。來源：[本地模型解析][diar-local]、[載入程序][model-source]、[pyproject.toml][pyproject]。

分離結果會與 ASR 字詞時間結合，跨說話者的文字片段可再分割。若 pyannote 將兩人對話合成一人，另有根據 ASR 片語邊界重新取 embedding、做兩群階層分群的修復分支；這不是官方 Community-1 的 PLDA／VBx 替代實作。來源：[dub_core 第 1056–1165、1936–1973 行][dub-core]。

模型缺失或失敗時，流程可使用 ASR 引擎內建的 speaker turns，否則降級成**靜音間隔 heuristic**。有指定人數時，heuristic 可以循環分配標籤，並非辨識聲音。它記錄 `labels_source`、發出警告，而且拒絕從 heuristic 標籤自動建立聲音 clone。這個「不可靠標籤不能成為參考聲音」的限制值得保留；VoiceFoundry 的正式 DER／目標身分驗收不能把 heuristic 當成成功的模型分離。來源：[分離功能][diar-guide]、[dub_core 第 1753–2009 行][dub-core]、[clone guard][speaker-clone]。

VoiceFoundry 當前 M4 是 Community-1 ONNX 加自訂 cosine clustering；其官方比較程序已存在於 [`Run-Community1Reference.ps1`](../scripts/Run-Community1Reference.ps1)。若目的是改善 M4，應先延續官方 Community-1 對照與 PLDA／VBx 工作，再把 VoiceStudio 作為額外產品流程參考。現況核對：[implementation-status.md](implementation-status.md)。

### audio.cpp／Sortformer

可選的原生 Sortformer v1 使用 Q8 GGUF，正規化成 16 kHz 單聲道，驗證輸出 sample 邊界，提供逾時、取消及程序追蹤。**最多四位說話者、錄音最多 120 秒，不能強制精確人數**；長錄音目前要求改用 pyannote。文件提及的 v2.1 streaming 原生能力尚不等於 VoiceStudio 已提供可下載的完整長錄音模型流程。來源：[功能限制][diar-guide]、[原生介面][diar-native]。

這套原生介面在 v0.5.6 已存在，並非只在 main：本次核對的 release tree 中，其程式與上述快照相同。文件記錄 RTX 4090／Vulkan 的 60 秒素材處理與取消 smoke，但未提供與 VoiceFoundry 相同素材／標註的 DER 比較，不能據此判定品質勝出。

### 參考音訊與訊號檢查

`speaker_clone.py` 從已分離的人聲與 speaker segments 建立參考 WAV，目標是每位說話者 5–15 秒、理想 8 秒；個別可用 slice 至少 1.5 秒，接近不同說話者邊界的候選會降低優先度。這些是該工作流的挑選規則，適合拿來設計 VoiceFoundry 輸出給 TTS 的參考樣本，不能直接改成本案訓練資料的一律排除門檻。來源：[speaker_clone.py][speaker-clone]。

main 的音訊檢查掃描靜音、相對音量變化、clipping、空音訊及非法 sample，最多兩小時／100 個警告。它不計算聲音相似度、自然度或模型辨識品質。較新的 `audio-quality.md` 記錄 Windows RTX 4090 的 114 個有效 WAV 與短文字 ASR 回讀，但明確不足以排名多語言／不同聲音的感知品質。此文件不在 v0.5.6，不能把較新的驗證直接算成正式版的驗證。來源：[訊號檢查][audio-quality-source]、[音訊品質文件][audio-quality]。

## Windows 硬體與授權

| 路徑 | 本次確認的支援邊界 |
| --- | --- |
| 標準 Python 安裝 | Windows/Linux x64 的 torch 預設選 CUDA 12.8 套件；WhisperX 加速主要是 NVIDIA CUDA |
| Apple Silicon | TTS 可用 MPS／MLX，ASR 可選 MLX；CTranslate2 本身不提供 Metal 路徑 |
| AMD／Intel Windows | 不應假設預設 Python 模型全部使用 GPU；程式有 XPU／可選 DirectML 探測，但 pyannote 明確把它們送往 CPU |
| audio.cpp 原生引擎 | Windows 有 CPU、Vulkan、CUDA 預編譯；Vulkan 是 AMD／Intel 顯示卡值得實測的候選路徑，依已安裝 binary 的 device list 決定 |
| VoiceFoundry | 當前 provider 是 CPU／OpenVINO；移植 Python 模型不會自動保留既有 OpenVINO GPU 執行方式 |

Windows 安裝文件仍保留舊 Tauri 內容及「僅 NVIDIA」概述，必須和目前引擎文件、實作一起閱讀。來源：[Python 套件來源][pyproject]、[WhisperX][whisperx-guide]、[裝置解析及 pyannote 載入][model-source]、[audio.cpp 平台矩陣][audio-cpp]、本地 [`OnnxExecutionProviderOptions`](../VoiceFoundry.OrtAdapter/OnnxExecutionProviderOptions.cs)。

授權必須拆成應用、模型程式、權重及其他資產：

- VoiceStudio 應用為 **AGPL-3.0-only**；作者提供另行洽詢的商業授權。複製應用程式碼進產品時須評估相應授權義務。
- 上游 OmniVoice 程式為 **Apache-2.0**，但預訓練權重的模型卡標示 **CC-BY-NC**。應用的商業授權不會代替第三方權重授權。
- audio.cpp 程式為 Apache-2.0；Breeze-TTS-2 權重是研究／非商用，Sortformer v1 的模型亦有非商用限制。

來源：[VoiceStudio 授權說明][license]、[OmniVoice 上游模型卡][omnivoice-card]、[Breeze 引擎說明][audio-cpp]、[Sortformer 說明][diar-guide]。這裡記錄來源條款，不把「開源」推論成所有模型都可商用。

## 成熟度與驗證證據

此 main commit 的 CI、Docker、Security workflow 均顯示成功。CI 有 backend 測試、Electron renderer workflow smoke，以及 Windows／兩種 macOS 的 smoke matrix；模型互動多以離線／stub 契約檢查處理。這可支持維護及包裝有投入，不能代替代表性語音品質評估。來源：[該次 CI][ci-run]、[workflow][ci-source]。

公開 `benchmarks.md` 的標準化「引擎／硬體／warm RTF／VRAM」表仍沒有已驗證資料列；其他文件存在局部量測，不能說整個專案完全沒有實測。與本案最相關的日文 CER、重疊對話 DER、目標說話者精確率／召回率，本次沒有取得可直接比較的資料集結果。來源：[benchmarks][benchmarks]、[音訊品質試驗][audio-quality]。

近期 open issues 同時有舊 Tauri 及現行 Electron 回報。現行例子包含 v0.5.6 原生 backend access violation，以及 Web 串流預覽兩端截短／底噪，但同一份保存的 WAV 正常。這些是使用者回報，不能視為本機重現或推估故障率；也顯示驗證時應分開測串流預覽、保存音檔及模型程序。來源：[issue #2382](https://github.com/debpalash/VoiceStudio/issues/2382)、[issue #2399](https://github.com/debpalash/VoiceStudio/issues/2399)。

## 對 VoiceFoundry 的建議次序

| 次序 | 建議 | 驗證與整合邊界 |
| --- | --- | --- |
| 1 | 以獨立環境建立 WhisperX 轉錄／聲學對齊參考 | 使用本案相同音訊、語言與標註；分開比較 CER 與邊界誤差，保留模型、套件、設定及來源雜湊 |
| 2 | 為 M8 新增聲學 aligner provider | 經 `IWordAlignmentWorker` 接入；成功對齊與 fallback 必須可分辨；日文模型及重疊片段需實測 |
| 3 | 借鑑模型目錄及程序隔離 | 展示已安裝、可載入、實際 provider/device、精度、fallback 原因；模型狀態與品質驗收維持分開 |
| 4 | 將 audio.cpp Sortformer 當額外 M4 候選 | 先用不超過 120 秒、至多四人的受控片段；只接受模型結果，不讓 heuristic 混入正式 DER |
| 5 | 將 VoiceFoundry 的已覆核／授權輸出用作 TTS 參考 | 保留原始 speaker、文字、風格／不確定性與來源；建立 clean reference，而不是用生成語音證明原標籤正確 |

不建議直接替換 VoiceFoundry 的 canonical executor、人工覆核與授權匯出流程。這些已有型別契約、durable catalog、exact run lineage 及 M7 驗證，應由新的 provider 接入。正式品質選擇仍須經一致的 calibration run 與獨立 locked test；本次研究沒有產生新的品質通過證據。現有邊界：[架構](architecture.md)、[實作狀態](implementation-status.md)、[驗證交接](representative-validation-handoff.md)。

[readme]: https://github.com/debpalash/VoiceStudio/blob/eef0e2304be21c9bfd08cfca0254918522105b06/README.md
[release]: https://github.com/debpalash/VoiceStudio/releases/tag/v0.5.6
[electron]: https://github.com/debpalash/VoiceStudio/blob/eef0e2304be21c9bfd08cfca0254918522105b06/electron/README.md
[engines]: https://github.com/debpalash/VoiceStudio/blob/eef0e2304be21c9bfd08cfca0254918522105b06/docs/engines/README.md
[tts-source]: https://github.com/debpalash/VoiceStudio/blob/eef0e2304be21c9bfd08cfca0254918522105b06/backend/services/tts_backend.py
[asr-source]: https://github.com/debpalash/VoiceStudio/blob/eef0e2304be21c9bfd08cfca0254918522105b06/backend/services/asr_backend.py
[subprocess-source]: https://github.com/debpalash/VoiceStudio/blob/eef0e2304be21c9bfd08cfca0254918522105b06/backend/services/subprocess_backend.py
[evidence-source]: https://github.com/debpalash/VoiceStudio/blob/eef0e2304be21c9bfd08cfca0254918522105b06/backend/services/engine_evidence.py
[speech]: https://github.com/debpalash/VoiceStudio/blob/eef0e2304be21c9bfd08cfca0254918522105b06/docs/speech-platform.md
[whisperx-guide]: https://github.com/debpalash/VoiceStudio/blob/eef0e2304be21c9bfd08cfca0254918522105b06/docs/engines/whisperx.md
[languages]: https://github.com/debpalash/VoiceStudio/blob/eef0e2304be21c9bfd08cfca0254918522105b06/docs/languages.md
[omnivoice-card]: https://huggingface.co/k2-fsa/OmniVoice
[diar-local]: https://github.com/debpalash/VoiceStudio/blob/eef0e2304be21c9bfd08cfca0254918522105b06/backend/services/diarization_local.py
[model-source]: https://github.com/debpalash/VoiceStudio/blob/eef0e2304be21c9bfd08cfca0254918522105b06/backend/services/model_manager.py
[pyproject]: https://github.com/debpalash/VoiceStudio/blob/eef0e2304be21c9bfd08cfca0254918522105b06/pyproject.toml
[dub-core]: https://github.com/debpalash/VoiceStudio/blob/eef0e2304be21c9bfd08cfca0254918522105b06/backend/api/routers/dub_core.py
[diar-guide]: https://github.com/debpalash/VoiceStudio/blob/eef0e2304be21c9bfd08cfca0254918522105b06/docs/features/diarization.md
[speaker-clone]: https://github.com/debpalash/VoiceStudio/blob/eef0e2304be21c9bfd08cfca0254918522105b06/backend/services/speaker_clone.py
[diar-native]: https://github.com/debpalash/VoiceStudio/blob/eef0e2304be21c9bfd08cfca0254918522105b06/backend/services/diarization_native.py
[audio-quality-source]: https://github.com/debpalash/VoiceStudio/blob/eef0e2304be21c9bfd08cfca0254918522105b06/backend/services/audio_quality.py
[audio-quality]: https://github.com/debpalash/VoiceStudio/blob/eef0e2304be21c9bfd08cfca0254918522105b06/docs/audio-quality.md
[audio-cpp]: https://github.com/debpalash/VoiceStudio/blob/eef0e2304be21c9bfd08cfca0254918522105b06/docs/engines/audio-cpp.md
[license]: https://github.com/debpalash/VoiceStudio/blob/eef0e2304be21c9bfd08cfca0254918522105b06/LICENSE-NOTICE.md
[ci-run]: https://github.com/debpalash/VoiceStudio/actions/runs/36505679969
[ci-source]: https://github.com/debpalash/VoiceStudio/blob/eef0e2304be21c9bfd08cfca0254918522105b06/.github/workflows/ci.yml
[benchmarks]: https://github.com/debpalash/VoiceStudio/blob/eef0e2304be21c9bfd08cfca0254918522105b06/docs/benchmarks.md
