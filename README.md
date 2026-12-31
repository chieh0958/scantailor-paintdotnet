# ScanTailor Studio — Deskew, Quick Levels, Select Content (A4) & Dewarp for Paint.NET 5.2+

將 **[ScanTailor Advanced](https://github.com/4lex4/scantailor-advanced)** 最核心的三大掃描影像校正引擎與互動網格微調介面，結合掃描器等級的 **「一鍵快速糾偏＋色階」** 與 **色階預設管理介面**，完整整合為 **Paint.NET 5.2+ (`Paint.NET.Plugin.SDK` / `.NET 11`)** 單一 `.dll` 外掛，並全面採用 **Apple macOS Dark Studio** 設計語彙：

1. **一鍵快速自動糾偏＋色階 (`ScanTailor 快速糾偏＋色階`) — *New in v1.2.0***
   - 直接位於 Paint.NET **「效果 (Effects)」** 選單第一層，點一下**免開視窗**立即對當前頁面執行：
     1. **自動傾斜糾偏**：`SkewFinder` 偵測文字傾斜角 ＋ `RasterDeskewer` 次像素雙立方旋轉與紙張底色自動補邊。
     2. **套用預設色階**：自動讀取並套用您在「色階預設設定」中最後選取的色階類別（文字／圖文／照片／手動）。
   - **鍵盤快速鍵技巧**：執行過一次後，處理後續掃描頁只需按下 Paint.NET 內建的 **`Ctrl + F`**（重複上次效果），即可一鍵完成自動糾偏＋色階！

2. **掃描器色階預設設定 (`ScanTailor 色階預設設定...`) — *New in v1.2.0***
   - **比照 Paint.NET 原生「色階調整」四欄式配置**，全面套用 Apple Dark Studio 暗色質感介面：
     - **輸入圖表／輸出圖表**：垂直 `0 ~ 255` R / G / B 即時直方圖，調整參數時同步預覽輸出亮度分布與畫布效果。
     - **輸入／輸出漸層拉桿與色票**：支援輸入白點、輸入黑點、輸出白點、中間調 **Gamma (`0.10 ~ 10.00`)** 與輸出黑點（可拖曳雙向三角游標、輸入數值、或連點兩下色票自訂各通道顏色），並提供 **`紅 (R)` / `綠 (G)` / `藍 (B)`** 獨立通道勾選、**`自動`** 與 **`重設`**。
   - **內建掃描器四種預設類別（設定自動儲存於 `%APPDATA%\ScanTailorPdnEffect\levels-presets.json`）**：
     - **`文字`**：輸入黑點 `55`、輸入白點 `205`、`γ = 1.15`（漂白灰黃紙底與背透、加深字跡黑度且保留抗鋸齒邊緣）。
     - **`圖文`**：輸入黑點 `28`、輸入白點 `225`、`γ = 1.00`（淨化紙底與黑字，同時完整保留插圖／圖表中間調層次）。
     - **`照片`**：輸入黑點 `8`、輸入白點 `247`、`γ = 0.92`（柔和延伸動態範圍並微幅提亮暗部細節）。
     - **`手動`**：預設無調整 (`0 / 1.00 / 255`)，可自由儲存個人化色階。
   - **覆蓋保護與單獨還原**：修改「文字／圖文／照片」預設參數後切換類別或按下儲存時，會貼心詢問**是否儲存並覆蓋該預設值**；點擊 **「復原預設值」** 只會將**目前選取的單一類別**還原為原廠預設值，不影響其他已自訂的類別。亦提供 **「僅儲存預設」** 按鈕，可預先設定好快速色階而不修改當前畫布。

3. **平面傾斜自動糾偏 (`1. 傾斜糾偏 Deskew`)**
   - **核心演算法**：完整移植 `imageproc::SkewFinder`（Otsu 二值化 ＋ `deskew::Task::cleanup` 水平掃描黑邊／書脊陰影形態學濾除 ＋ 粗略 1° 線性搜尋與黃金分割次像素垂直錯切 `vShear` 投影方差最大化），自動偵測精確度達 `0.01°` 等級。
   - **互動網格介面（比照 `deskew::ImageView`）**：
     - 半透明藍色正交對齊網格（預設 `20 px`，可自訂間距）＋ 中心十字基準線。
     - 左右兩側 `±45°` 旋轉圓弧與**雙水滴球形控制點（Aqua-Sphere Handles）**，可直接拖曳即時旋轉頁面。
     - **`Auto` / `Manual`** 膠囊分段控制器、`0.01°` 步進角度數值框、雙向零點置中細軌滑桿與 `±0.10°` 微調按鈕。
     - 原生支援 ScanTailor 快捷鍵：**`Ctrl + 滾輪`**（旋轉 `0.10°`）、**`Ctrl + Shift + 滾輪`**（極細微旋轉 `0.05°`）、**`,` / `.` 鍵**（`±0.10°`）。

4. **內容選取與紙張邊界框 (`2. 內容選取 Select Content`)**
   - **`Page Box`（橘色頁面邊界框 `#FF9F0A`，比照 `select_content::PageFinder` & `PhysSizeCalc`）**：
     - **`Disable` / `Auto` / `Manual`** 三段膠囊切換。
     - **`Auto` 模式**：自動裁除掃描器外圍黑邊，並支援 **`微調紙張邊角 (Fine-tune Corners)`** 開關。
     - **`Manual` 模式 (`Options`)**：支援以 **`mm`（公釐）** 直接設定 `Width` 與 `Height`，並內建一鍵 **`A4 (210 × 297 mm)`** 預設按鈕與 **`↔ 轉橫向 (297 × 210 mm)`** 切換（自動讀取圖片 DPI，亦可手動指定參考 DPI）。
     - 支援三種頁面輸出模式：`清除框外雜訊 (1:1 原比例)`、`將頁面框置中至畫布 (1:1)`、`縮放頁面框以填滿畫布 (Fit)`。
   - **`Content Box`（藍色正文內容框 `#0A84FF`，比照 `select_content::ContentBoxFinder`）**：
     - **`Disable` / `Auto` / `Manual`** 三段膠囊切換。
     - **`Auto` 模式**：透過 Wolf 局部自適應二值化、`200×14` / `14×300` 形態學開運算與 8-連通重建自動濾除書脊黑影與頁緣雜點，精準框出正文範圍並清除框外污漬。
     - **互動操作**：拖曳四角與四邊圓角控制點調整大小、**`Shift + 左鍵拖曳`** 整體平移框、**左鍵雙擊**靠近文字處自動吸附最近邊緣、**滑鼠右鍵（或 `Del` / `Ins` 鍵）** 建立或移除內容框，畫布上即時浮現 `mm` 與 `A4` 膠囊尺寸標籤。

5. **書頁圓柱曲面自動展平 (`3. 曲面展平 Dewarping`)**
   - **核心演算法**：完整移植 `XSpline` 五次彈性曲線、`CylindricalSurfaceDewarper` 三維圓柱透視曲面單應性求解器（含弧長反推 `ArcLengthMapper`）、自動彎曲文字行／頁邊追蹤 `AutoDewarpTracer`，以及 **32 倍次像素面積映射 `RasterDewarper` (`INTERP_AREA_MAPPING`)**，展平後文字銳利不模糊。
   - **互動網格介面（比照 `output::DewarpingView`）**：
     - **`30 × 30` 藍色三維透視圓柱曲面網格** ＋ 左右頁緣半透明白色遮罩。
     - 上下兩條互動式 **`XSpline` 紅色控制點曲線**：拖曳內部紅點調整局部弧度；拖曳左右端點整體旋轉／縮放（按住 `Ctrl` 鎖定垂直、`Shift` 鎖定水平）；點擊青色預覽點新增控制點；按 **`D` 鍵** 或 **滑鼠右鍵** 刪除控制點。
     - 支援 **`Off` / `Auto` / `Manual` / `Marginal`** 四種模式與 **`Depth Perception`（深度感知 `0.1 ~ 3.0`）** 即時調整。

---

## 安裝方式 (Installation)

1. 前往本儲存庫的 **[Releases](../../releases)** 下載最新編譯好的 **`ScanTailorPdnEffect.dll`**（或解壓縮 `.zip` 取得 `ScanTailorPdnEffect.dll`）。
2. 將 `ScanTailorPdnEffect.dll` 複製到 Paint.NET 的 `Effects` 外掛資料夾：
   - **一般安裝版 (Classic Installer)**：
     ```text
     C:\Program Files\paint.net\Effects\
     ```
   - **Microsoft Store 版 / 攜帶版 (Store or Portable)**：
     ```text
     %USERPROFILE%\Documents\paint.net App Files\Effects\
     ```
3. 重新啟動 **Paint.NET (需 v5.2 或以上版本)**。
4. 開啟欲校正的掃描圖片，點選 **`效果 (Effects)`** 選單即可看到三個功能入口：
   - **`ScanTailor 快速糾偏＋色階`** — 一鍵自動糾偏並套用預設色階（之後可按 **`Ctrl + F`** 快速連刷每一頁）
   - **`ScanTailor 色階預設設定...`** — 預先設定「文字／圖文／照片／手動」色階參數
   - **`ScanTailor 自動糾偏・內容選取與曲面展平...`** — 完整三階段互動網格微調工作台

---

## 介面快捷鍵一覽

| 操作項目 | 快捷鍵 / 滑鼠操作 |
| :--- | :--- |
| **一鍵快速糾偏＋色階** | 點選一次 `效果 → ScanTailor 快速糾偏＋色階` 後，按 **`Ctrl + F`** 即可對新頁面一鍵執行 |
| **畫布縮放** | 滑鼠滾輪（以游標為中心縮放）、上方工具列 `−` / `+` / `100%` / `適合視窗` |
| **畫布平移** | 滑鼠中鍵拖曳、`空白鍵 (Space) + 左鍵拖曳`、或在空白背景處直接拖曳 |
| **Deskew 圓弧旋轉** | 左鍵拖曳左右藍色圓弧上的水滴球形控制點 |
| **Deskew 滾輪精細微調** | `Ctrl + 滾輪`（每次 `0.10°`） / `Ctrl + Shift + 滾輪`（每次 `0.05°`） |
| **Deskew 鍵盤微調** | `,` 鍵（逆時針 `-0.10°`） / `.` 鍵（順時針 `+0.10°`） |
| **Select Content 調整與平移** | 拖曳橘框 (`Page Box`) 或藍框 (`Content Box`) 四角／四邊縮放；按住 `Shift + 左鍵拖曳` 整體平移 |
| **Select Content 邊緣吸附** | 在內容框附近 **左鍵雙擊** 自動偵測局部黑字並吸附最近邊緣（`Ctrl` 鎖垂直邊、`Shift` 鎖水平邊） |
| **Select Content 建立／移除** | 滑鼠右鍵選單，或按 `Del` 移除內容框、`Ins` 建立內容框 |
| **Dewarp 新增／刪除控制點** | 點擊曲線上的青色圓點新增控制點；游標停在紅點上按 `D` 鍵或滑鼠右鍵刪除 |
| **Dewarp 端點軸向鎖定** | 拖曳曲線最左／最右端點時，按住 `Ctrl`（垂直平移）或 `Shift`（水平平移） |

---

## 自行編譯與執行測試 (Build from Source)

需求：`.NET 11 SDK`（在 Linux / macOS 上亦支援透過 `EnableWindowsTargeting=true` 直接交叉編譯出 Windows Paint.NET `.dll`）。

```bash
# 執行核心演算法自動化驗證測試（共 9 項：XSpline / SkewFinder / Dewarper / A4 PhysSizeCalc / SelectContent / Levels & Presets）
dotnet run --project tests/ScanTailor.Core.Tests/ScanTailor.Core.Tests.csproj -c Release

# 編譯單一獨立外掛檔 ScanTailorPdnEffect.dll
dotnet build src/ScanTailorPdnEffect/ScanTailorPdnEffect.csproj -c Release
```

---

## 授權條款 (License)

本專案演算法與互動設計移植並衍生自 [ScanTailor Advanced](https://github.com/4lex4/scantailor-advanced)（原作者 Joseph Artsimovich 與 4lex4），依循 **GNU General Public License v3.0 (GPLv3)** 釋出。

