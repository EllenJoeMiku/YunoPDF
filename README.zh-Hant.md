# YunoPDF

[简体中文](README.md) ｜ **繁體中文** ｜ [English](README.en.md) ｜ [日本語](README.ja.md) ｜ [한국어](README.ko.md)

> Windows 觸控優先的 PDF 閱讀與手寫批註工具。
> Avalonia UI 11.3 · .NET 8 · SkiaSharp 2.88.9 · PDFium (BSD-3)
>
> 作者 **Arale** · 應用程式碼 MIT · 目前版本 **1.5.0**

<p align="center">
  <img src="docs/screenshots/03-main-ink.png" width="880" alt="主視窗：連續捲動 + 手寫批註" />
</p>

<p align="center">
  <img src="docs/screenshots/04b-eraser.png" width="300" alt="橡皮擦：五段粗細 + 滑動清除" />
  <img src="docs/screenshots/07-about.png" width="420" alt="關於：功能與開源元件" />
</p>

**已打包的可執行檔**：`dist\portable\YunoPDF.exe`（約 49 MB，單一自包含檔案，雙擊即可執行，無需安裝 .NET）

---

## 1. 功能一覽

YunoPDF 為 Windows 大尺寸觸控裝置（平板、二合一、觸控螢幕）設計，用滑鼠操作同樣流暢。

- **Word 式連續捲動** — 所有頁面由上而下排在同一片可捲動畫布上，帶慣性，不再一次翻一頁。
- **真正的手寫** — Catmull-Rom 平滑、逐點變寬，沒有鋸齒。
- **兩種筆各自獨立** — 水性筆（不透明）與螢光筆（半透明、正片疊底／疊加混合、可只高亮文字區域）。
- **橡皮擦** — 再點一次橡皮擦開啟面板：五段粗細，以及「滑到底清除本頁」的滑桿。
- **選取文字** — I 形游標工具：框選後自動複製到剪貼簿，選取範圍會保留；右鍵（或長按）可再次複製，未選取時右鍵會直接選取游標所在那一行。
- **批註不寫進原始 PDF** — 存在 PDF 旁的 `.yunoink` 附檔（JSON），並以來源雜湊校驗。
- **匯出帶筆跡的 PDF** — 另存新檔，筆跡以向量燒錄（不是截圖）。
- **工具列可停靠** — 預設貼底；拖到左右邊緣會自動改為垂直排列；可鎖定避免誤移。
- **常駐捲動指示條** — 右側與底部各一條可拖曳的滑桿，永不自動隱藏。
- **五種介面語言** — 简体中文／繁體中文／English／日本語／한국어。預設跟隨 Windows 顯示語言，可隨時在 **更多 → 語言** 切換。
- **效能模式** — 自動／完整／精簡。精簡會關閉陰影、限制光柵倍率與幀率，讓老機器依然順手。

## 2. 觸控手勢

| 手勢 | 動作 |
| --- | --- |
| 單指拖曳（閱讀模式） | 連續垂直捲動，帶慣性 |
| 單指（水性筆／螢光筆） | 書寫 |
| 單指（橡皮擦） | 擦除筆畫 |
| 單指（I 形游標） | 框選文字，鬆手複製 |
| 雙指捏合 | 縮放（0.25×–6×），以捏合中心為錨點 |
| 雙指拖曳 | 平移畫布 |
| 雙指／三指橫滑 | 上一頁／下一頁 |
| Ctrl + 滾輪、滾輪 | 縮放／捲動 |
| 手形工具 | 在批註模式下也強制單指平移 |

## 3. 架構

三層嚴格分離，引擎層不引用 UI，可獨立單元測試。

- **輸入層**（`Input/TouchGestureRecognizer.cs`）— 逐接觸點指標事件的狀態機（Idle / SingleTouch / Ink / Pan / Pinch / LongPress），負責手勢仲裁：批註模式下單指書寫，第二指落下即取消筆畫並轉為捏合／平移。
- **渲染層**（`Controls/PdfPageView.cs`、`Rendering/*`）— 自訂 `ICustomDrawOperation` 經 SkiaSharp 繪製。三層快取：PDF 頁面點陣（倍率量化、LRU、背景執行緒算繪）、烘焙墨跡層（每頁一張）、依筆畫修訂號命中的平滑 `SKPath`。
- **ViewModel 層**（`ViewModels/MainViewModel.cs`）— CommunityToolkit.Mvvm，掌管設定、目前工具、縮放、停靠狀態、本地化與狀態列文字。

### 頁面檢視：Word 式連續捲動

所有頁面排在同一套文件座標系（`TopMargin 12`、`PageGap 18`、`BottomMargin 28` DIP）。`DocumentSession` 負責螢幕 ↔ 文件 ↔ 頁面座標換算；`GetVisiblePageRange(buffer)` 決定要畫哪些頁，`TryScreenToPage` 決定新筆畫屬於哪一頁（**在按下瞬間鎖定**，不跟隨目前頁，否則筆畫滑過頁間隙會整整跳一行）。

### 筆跡平滑

`InkPathBuilder` 把取樣點轉成 Catmull-Rom 樣條並輸出三次貝茲（`c1 = p1 + (p2−p0)/6`、`c2 = p2 − (p3−p1)/6`）。水性筆以**描邊**方式繪製（圓頭圓角），而非填充變寬輪廓 — 填充輪廓在急轉處自相交，非零環繞規則會把自交區域挖空，看起來就是「空心」筆畫。

## 4. NuGet 相依

| 套件 | 版本 | 授權 |
| --- | --- | --- |
| Avalonia / Avalonia.Desktop / Avalonia.Themes.Fluent / Avalonia.Fonts.Inter | 11.3.23 | MIT |
| CommunityToolkit.Mvvm | 8.4.2 | MIT |
| PDFiumCore | 4688.0.0 | Apache-2.0 |
| SkiaSharp + SkiaSharp.NativeAssets.Win32 | 2.88.9 | MIT（內嵌 Skia：BSD-3）|

選用 PDFium（BSD-3）而非 MuPDF（AGPL-3.0／商業）或 PdfSharp 6.x（AGPL），是為了讓整個二進位發佈維持寬鬆授權。

## 5. 建置與發佈

請把倉庫根目錄設為含 `src/`、`tools/` 與本 README 的資料夾。

```powershell
# 離線建置環境（三個變數都指向倉庫根目錄）
$env:DOTNET_CLI_HOME="E:\YunoPDF\.dotnet-home"
$env:NUGET_PACKAGES="E:\YunoPDF\packages"
$env:APPDATA="E:\YunoPDF\.appdata"
$env:DOTNET_NOLOGO='1'

# 建置
dotnet build src\YunoPDF\YunoPDF.csproj -c Release

# 一鍵打包：冒煙測試 → 單檔 exe → 輕量版 → 自檢 → zip
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\build-dist.ps1

# 產生 GitHub 用的原始碼 zip
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\pack-source.ps1
```

產物位於 `dist\`：

| 產物 | 說明 |
| --- | --- |
| `portable\YunoPDF.exe` | 單檔自包含，附 `LICENSE`、`LICENSE-PDFium.txt`、`THIRD-PARTY-NOTICES.txt` |
| `framework\` | 較小，需 .NET 8 桌面執行階段 |
| `YunoPDF-1.5.0-win-x64.zip` | 可攜版壓縮檔 |
| `YunoPDF-1.5.0-source.zip` | 給 GitHub 的原始碼（不含建置產物）|

## 6. 測試工具

- `tools/SmokeTest` — 12 項無介面引擎檢查（PDFium 開啟／光柵化、文字矩形、樣條包圍盒、JSON 往返、向量匯出、復原／重做／擦除、滑動判定、DPI 量化）。
- `tools/ClickTest` — 34 項無介面命中測試／互動斷言：工具列按鈕、連續捲動幾何、滾輪、作畫、手形工具、橡皮面板、筆跡連貫。
- `tools/StartupCheck` — 真實 Win32 後端：開窗、算繪、存 PNG、結束。
- `tools/RealClick` — 投遞真實 `WM_MOUSEMOVE`／`WM_LBUTTONDOWN` 驗證點擊。
- `tools/ScaleProbe` — 驗證 `SkCanvas` 是否已被 DPI 預縮放（是；不可再乘一次 `RenderScaling`）。
- `tools/inkcheck.py`、`zigzagcheck.py`、`highlightercheck.py`、`sinecheck.py` — 截圖數值檢查：筆跡連續、空心筆畫、螢光筆遮罩。

## 7. 關於 SmartScreen

`YunoPDF.exe` 沒有程式碼簽章，Windows SmartScreen 會顯示「Windows 已保護您的電腦／未知發行者」。這無法從程式內部繞過（那是信譽與憑證檢查）。可行做法：

1. **用 OV／EV 憑證簽章**（唯一正解）。
2. 透過 **winget** 或 **Microsoft Store** 發佈，自帶信任。
3. 過渡期告知使用者：*更多資訊 → 仍要執行*。

執行檔宣告 `asInvoker`（永不要求管理員權限）、`Company=Arale`、`FileVersion=1.5.0.0`，且不附 PDB，把摩擦降到最低。

## 8. 專案結構

```
src/YunoPDF/
  Controls/      PdfPageView（畫布）、ToolButton、DockBarHost、AppIcons
  Ink/           InkTypes、InkPathBuilder、InkStore（.yunoink 附檔）
  Input/         TouchGestureRecognizer（狀態機 + 慣性）
  Localization/  Loc、LocProxy、Strings（五種語言）
  Models/        AppSettings（%LOCALAPPDATA%\YunoPDF\settings.json）
  Rendering/     PdfiumBackend、PageBitmapCache、InkRenderer、InkLayerCache
  Services/      DocumentSession、PdfExportService、FileAssociation、PerfPolicy、SelfTest
  Styles/        Tokens、Controls、ToolButtonTheme、Themes
  ViewModels/    MainViewModel、AboutViewModel、AboutInfo
  Views/         MainWindow、BrushSettings、EraserSettings、PageJump、MoreMenu、Language、About
tools/           SmokeTest、ClickTest、StartupCheck、RealClick、ScaleProbe、site/*.py
site/            靜態介紹網站（可直接放 GitHub Pages）
```

## 9. 授權

應用程式碼：**MIT** — 見 [LICENSE](LICENSE)。
內建元件與其授權：見 [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt)。

Copyright © 2026 **Arale**
