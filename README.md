# ScanTailor Studio — Deskew, Select Content (A4) & Dewarp for Paint.NET 5.2+

將 **[ScanTailor Advanced](https://github.com/4lex4/scantailor-advanced)** 最核心的三大掃描影像校正引擎與互動網格微調介面，完整移植為 **Paint.NET 5.2+ (`Paint.NET.Plugin.SDK` / `.NET 11`)** 單一 `.dll` 外掛，並採用 **Apple macOS Dark Studio** 設計語彙打造直覺流暢的屬性面板與膠囊控制介面：

1. **平面傾斜自動糾偏 (`1. 傾斜糾偏 Deskew`)**
   - **核心演算法**：完整移植 `imageproc::SkewFinder`（Otsu 二值化 ＋ `deskew::Task::cleanup` 水平掃描黑邊／書脊陰影形態學濾除 ＋ 粗略 1° 線性搜尋與黃金分割次像素垂直錯切 `vShear` 投影方差最大化），自動偵測精確度達 `0.01°` 等級。
   - **互動網格介面（比照 `deskew::ImageView`）**：
     - 半透明藍色正交對齊網格（預設 `20 px`，可自訂間距）＋ 中心十字基準線。
     - 左右兩側 `±45°` 旋轉圓弧與**雙水滴球形控制點（Aqua-Sphere Handles）**，可直接拖曳即時旋轉頁面。
     - **`Auto` / `Manual`** 膠囊分段控制器、`0.01°` 步進角度數值框、雙向零點置中細軌滑桿與 `±0.10°` 微調按鈕。
     - 原生支援 ScanTailor 快捷鍵：**`Ctrl + 滾輪`**（旋轉 `0.10°`）、**`Ctrl + Shift + 滾輪`**（極細微旋轉 `0.05°`）、**`,` / `.` 鍵**（`±0.10°`）。

2. **內容選取與紙張邊界框 (`2. 內容選取 Select Content`) — *New in v1.1.0***
   - **`Page Box`（橘色頁面邊界框 `#FF9F0A`，比照 `select_content::PageFinder` & `PhysSizeCalc`）**：
     - **`Disable` / `Auto` / `Manual`** 三段膠囊切換。
     - **`Auto` 模式**：自動裁除掃描器外圍黑邊，並支援 **`微調紙張邊角 (Fine-tune Corners)`** 開關。
     - **`Manual` 模式 (`Options`)**：支援以 **`mm`（公釐）** 直接設定 `Width` 與 `Height`，並內建一鍵 **`A4 (210 × 297 mm)`** 預設按鈕與 **`↔ 轉橫向 (297 × 210 mm)`** 切換（自動讀取圖片 DPI，亦可手動指定參考 DPI）。
     - 支援三種頁面輸出模式：`清除框外雜訊 (1:1 原比例)`、`將頁面框置中至畫布 (1:1)`、`縮放頁面框以填滿畫布 (Fit)`。
   - **`Content Box`（藍色正文內容框 `#0A84FF`，比照 `select_content::ContentBoxFinder`）**：
     - **`Disable` / `Auto` / `Manual`** 三段膠囊切換。
     - **`Auto` 模式**：透過 Wolf 局部自適應二值化、`200×14` / `14×300` 形態學開運算與 8-連通重建自動濾除書脊黑影與頁緣雜點，精準框出正文範圍並清除框外污漬。
     - **互動操作**：拖曳四角與四邊圓角控制點調整大小、**`Shift + 左鍵拖曳`** 整體平移框、**左鍵雙擊**靠近文字處自動吸附最近邊緣、**滑鼠右鍵（或 `Del` / `Ins` 鍵）** 建立或移除內容框，畫布上即時浮現 `mm` 與 `A4` 膠囊尺寸標籤。

3. **書頁圓柱曲面自動展平 (`3. 曲面展平 Dewarping`)**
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
4. 開啟欲校正的掃描圖片，點選選單：
   **`效果 (Effects)` → `ScanTailor 自動糾偏・內容選取與曲面展平`**（直接位於「效果」選單第一層）。

---

## 介面快捷鍵一覽

| 操作項目 | 快捷鍵 / 滑鼠操作 |
| :--- | :--- |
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
# 執行核心演算法自動化驗證測試（共 7 項：XSpline / SkewFinder / Dewarper / A4 PhysSizeCalc / SelectContentFinder）
dotnet run --project tests/ScanTailor.Core.Tests/ScanTailor.Core.Tests.csproj -c Release

# 編譯單一獨立外掛檔 ScanTailorPdnEffect.dll
dotnet build src/ScanTailorPdnEffect/ScanTailorPdnEffect.csproj -c Release
```

---

## 授權條款 (License)

本專案演算法與互動設計移植並衍生自 [ScanTailor Advanced](https://github.com/4lex4/scantailor-advanced)（原作者 Joseph Artsimovich 與 4lex4），依循 **GNU General Public License v3.0 (GPLv3)** 釋出。
