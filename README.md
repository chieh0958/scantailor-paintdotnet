# ScanTailor Deskew & Dewarp for Paint.NET 5.2+

將 **[ScanTailor Advanced](https://github.com/4lex4/scantailor-advanced)** 最核心的兩大掃描影像校正引擎與互動網格微調介面，完整移植為 **Paint.NET 5.2+ (`Paint.NET.Plugin.SDK` / `.NET 11`)** 單一 `.dll` 外掛：

1. **平面傾斜自動糾偏 (`1. 傾斜糾偏 Deskew`)**
   - **核心演算法**：完整移植 `imageproc::SkewFinder`（Otsu 二值化 ＋ `deskew::Task::cleanup` 水平掃描黑邊／書脊陰影形態學濾除 ＋ 粗略 1° 線性搜尋與黃金分割次像素垂直錯切 `vShear` 投影方差最大化），自動偵測精確度達 `0.01°` 等級。
   - **網格與微調介面（1:1 比照 `deskew::ImageView` & `deskew::OptionsWidget`）**：
     - 半透明藍色正交對齊網格（預設 `20 px`，可自訂間距）＋ 中心十字基準線。
     - 左右兩側 `±45°` 藍色旋轉圓弧 `(  )` 與**雙藍色水滴球形控制點（Aqua-Sphere Handles）**，可直接拖曳即時旋轉頁面。
     - **`Auto` / `Manual`** 模式切換、`0.01°` 步進角度數值框、滑桿與 `±0.10°` 微調按鈕。
     - 原汁原味支援 ScanTailor 快捷鍵：**`Ctrl + 滾輪`**（旋轉 `0.10°`）、**`Ctrl + Shift + 滾輪`**（極細微旋轉 `0.05°`）、**`,` / `.` 鍵**（`±0.10°`）。

2. **書頁圓柱曲面自動展平 (`2. 曲面展平 Dewarping`)**
   - **核心演算法**：完整移植 `XSpline` 五次彈性曲線、`CylindricalSurfaceDewarper` 三維圓柱透視曲面單應性求解器（含弧長反推 `ArcLengthMapper`）、自動彎曲文字行／頁邊追蹤 `AutoDewarpTracer`（Wolf 局部自適應二值化 ＋ 彎曲文字行峰值追蹤 ＋ RANSAC 最佳上下基準線配對），以及 **32 倍次像素面積映射 `RasterDewarper` (`INTERP_AREA_MAPPING`)**，展平後文字銳利不模糊。
   - **網格與微調介面（1:1 比照 `output::DewarpingView`）**：
     - **`30 × 30` 藍色三維透視圓柱曲面網格**（隨控制點拖曳與深度感知即時變形）＋ 左右頁緣半透明白色遮罩。
     - 上下兩條互動式 **`XSpline` 紅色控制點曲線**：
       - **拖曳內部紅點**：自由調整書頁局部彎曲弧度。
       - **拖曳左右端點**：以對側端點為軸心整體旋轉與縮放曲線；按住 **`Ctrl`** 鎖定垂直平移、按住 **`Shift`** 鎖定水平平移（完整還原 `InteractiveXSpline`）。
       - **新增控制點**：游標靠近曲線時自動浮現 **青色預覽點 (`#00FFFF`)**，左鍵點擊立即插入新控制點並直接拖曳。
       - **刪除控制點**：游標停在內部紅點上按 **`D` 鍵** 或 **滑鼠右鍵** 即可刪除。
     - 支援 **`Off` / `Auto`（自動文字行） / `Manual`（手動網格） / `Marginal`（頁邊追蹤）** 四種模式與 **`Depth Perception`（深度感知 `0.1 ~ 3.0`，預設 `2.0`）** 即時調整。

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
   **`效果 (Effects)` → `扭曲 (Distort)` → `ScanTailor 自動糾偏與曲面展平 (Deskew & Dewarp)`**。

---

## 介面快捷鍵一覽

| 操作項目 | 快捷鍵 / 滑鼠操作 |
| :--- | :--- |
| **畫布縮放** | 滑鼠滾輪（以游標為中心縮放）、上方工具列 `−` / `+` / `100%` / `適合視窗` |
| **畫布平移** | 滑鼠中鍵拖曳、`空白鍵 (Space) + 左鍵拖曳`、或在空白背景處直接拖曳 |
| **Deskew 圓弧旋轉** | 左鍵拖曳左右藍色圓弧上的水滴球形控制點 |
| **Deskew 滾輪精細微調** | `Ctrl + 滾輪`（每次 `0.10°`） / `Ctrl + Shift + 滾輪`（每次 `0.05°`） |
| **Deskew 鍵盤微調** | `,` 鍵（逆時針 `-0.10°`） / `.` 鍵（順時針 `+0.10°`） |
| **Dewarp 新增控制點** | 游標靠近上下藍色基準曲線出現青色圓點時，點擊滑鼠左鍵 |
| **Dewarp 刪除控制點** | 游標移至內部紅色控制點上，按 `D` 鍵或點擊滑鼠右鍵 |
| **Dewarp 端點軸向鎖定** | 拖曳曲線最左／最右端點時，按住 `Ctrl`（垂直平移）或 `Shift`（水平平移） |

---

## 自行編譯與執行測試 (Build from Source)

需求：`.NET 11 SDK`（在 Linux / macOS 上亦支援透過 `EnableWindowsTargeting=true` 直接交叉編譯出 Windows Paint.NET `.dll`）。

```bash
# 執行核心演算法自動化驗證測試（SkewFinder / XSpline / CylindricalSurfaceDewarper / AutoDewarpTracer）
dotnet run --project tests/ScanTailor.Core.Tests/ScanTailor.Core.Tests.csproj -c Release

# 編譯單一獨立外掛檔 ScanTailorPdnEffect.dll
dotnet build src/ScanTailorPdnEffect/ScanTailorPdnEffect.csproj -c Release
```

編譯產物位於：`src/ScanTailorPdnEffect/bin/Release/net11.0-windows/ScanTailorPdnEffect.dll`。

---

## 授權條款 (License)

本專案演算法與互動設計移植並衍生自 [ScanTailor Advanced](https://github.com/4lex4/scantailor-advanced)（原作者 Joseph Artsimovich 與 4lex4），依循 **GNU General Public License v3.0 (GPLv3)** 釋出。
