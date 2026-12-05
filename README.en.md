# YunoPDF

[简体中文](README.md) ｜ [繁體中文](README.zh-Hant.md) ｜ **English** ｜ [日本語](README.ja.md) ｜ [한국어](README.ko.md)

> A touch-first PDF reader and handwriting annotator for Windows.
> Avalonia UI 11.3 · .NET 8 · SkiaSharp 2.88.9 · PDFium (BSD-3)
>
> Author **Arale** · Application code MIT · Current version **1.5.0**

<p align="center">
  <img src="docs/screenshots/03-main-ink.png" width="880" alt="Main window: continuous scrolling with handwriting" />
</p>

<p align="center">
  <img src="docs/screenshots/04b-eraser.png" width="300" alt="Eraser: five sizes + slide-to-clear" />
  <img src="docs/screenshots/07-about.png" width="420" alt="About: features and open-source components" />
</p>

**Prebuilt executable**: `dist\portable\YunoPDF.exe` (about 49 MB, single self-contained file — double-click to run, no .NET installation required)

---

## 1. What it does

YunoPDF is built for large Windows touchscreens (tablets, 2-in-1s, touch monitors), and stays perfectly usable with a mouse.

- **Word-style continuous scrolling** — every page is stacked top to bottom in one scrollable canvas, with inertia. No "one page at a time" flipping.
- **Real handwriting** — Catmull-Rom smoothed strokes, per-point variable width, no jaggies.
- **Two separate brushes** — water-based pen (opaque) and highlighter (semi-transparent, multiply/overlay blending, optional "text-only" masking).
- **Eraser** — tap the eraser again to open a panel with five sizes, plus a slide-to-the-end "clear this page" track.
- **Text selection** — the I-beam tool: drag a box and the text inside is copied to the clipboard. The selection stays highlighted, and right-clicking (or press-and-hold) opens a Copy menu; with no selection, right-click selects the whole line under the pointer.
- **Annotations never touch the original PDF** — stored in a `.yunoink` sidecar file next to the PDF (JSON), verified by a source hash.
- **Export with ink** — writes a new PDF with annotations burned in as vectors (not a screenshot).
- **Dockable toolbar** — sticks to the bottom by default; drag it to the left or right edge and it re-lays out vertically. Lock it so it cannot be moved by accident.
- **Always-visible scroll indicator** — a draggable slider on the right edge and along the bottom, never auto-hidden.
- **Five UI languages** — 简体中文 / 繁體中文 / English / 日本語 / 한국어. Follows the Windows display language by default; change it any time under **More → Language**.
- **Performance modes** — Automatic / Full / Lite. Lite turns off drop shadows, caps raster scale and limits frame rate, which keeps old machines responsive.

## 2. Touch gestures

| Gesture | Action |
| --- | --- |
| One finger drag (read mode) | Continuous vertical scroll, with inertia |
| One finger (pen / highlighter) | Draw |
| One finger (eraser) | Erase strokes |
| One finger (I-beam) | Box-select text, copy on release |
| Right-click / press-and-hold | Re-copy the current selection, or select the whole line |
| Two-finger pinch | Zoom (0.25×–6×), anchored at the pinch centre |
| Two-finger drag | Pan the canvas |
| Two / three-finger horizontal swipe | Page forward / back |
| Ctrl + wheel, wheel | Zoom / scroll |
| Hand tool | Force one-finger panning even in annotation mode |

## 3. Architecture

Three layers, strictly separated — the engine layer has no UI references and is unit-testable on its own.

- **Input layer** (`Input/TouchGestureRecognizer.cs`) — a state machine over per-contact pointer events (Idle / SingleTouch / Ink / Pan / Pinch / LongPress). Handles gesture arbitration: in annotation mode one finger draws, a second finger cancels the stroke and turns the gesture into a pinch/pan.
- **Rendering layer** (`Controls/PdfPageView.cs`, `Rendering/*`) — custom `ICustomDrawOperation` drawing through SkiaSharp. Three caches: PDF page bitmaps (scale-quantised, LRU, rendered on background tasks), baked ink layers (one per page), and smoothed `SKPath` objects keyed by stroke revision.
- **ViewModel layer** (`ViewModels/MainViewModel.cs`) — MVVM with CommunityToolkit.Mvvm; owns settings, current tool, zoom, docking state, localisation and status text.

### Page view: Word-style continuous scrolling

Pages are laid out in one document coordinate space (`TopMargin 12`, `PageGap 18`, `BottomMargin 28` DIP). `DocumentSession` maps screen ↔ document ↔ page coordinates; `GetVisiblePageRange(buffer)` decides what to draw, and `TryScreenToPage` decides which page a new stroke belongs to (**locked at pointer-down** — not following the current page, otherwise a stroke that crosses the page gap jumps a whole row).

### Ink smoothing

`InkPathBuilder` converts the sample points into a Catmull-Rom spline and emits cubic Béziers (`c1 = p1 + (p2−p0)/6`, `c2 = p2 − (p3−p1)/6`). The pen is drawn as a **stroked** round-cap path (not a filled variable-width outline — a filled outline self-intersects on sharp turns and the non-zero winding rule punches holes in it, which shows up as "hollow" strokes).

## 4. NuGet dependencies

| Package | Version | License |
| --- | --- | --- |
| Avalonia / Avalonia.Desktop / Avalonia.Themes.Fluent / Avalonia.Fonts.Inter | 11.3.23 | MIT |
| CommunityToolkit.Mvvm | 8.4.2 | MIT |
| PDFiumCore | 4688.0.0 | Apache-2.0 |
| SkiaSharp + SkiaSharp.NativeAssets.Win32 | 2.88.9 | MIT (bundled Skia: BSD-3) |

We use PDFium (BSD-3) rather than MuPDF (AGPL-3.0 / commercial) or PdfSharp 6.x (AGPL) so the whole binary distribution stays permissively licensed.

## 5. Build and publish

The repository root is expected to be the folder containing `src/`, `tools/` and this README.

```powershell
# Environment for an offline build (three variables point at the repo root)
$env:DOTNET_CLI_HOME="E:\YunoPDF\.dotnet-home"
$env:NUGET_PACKAGES="E:\YunoPDF\packages"
$env:APPDATA="E:\YunoPDF\.appdata"
$env:DOTNET_NOLOGO='1'

# Debug build
dotnet build src\YunoPDF\YunoPDF.csproj -c Release

# One-shot packaging: smoke tests → single-file exe → framework-dependent → self-test → zip
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\build-dist.ps1

# Source zip for GitHub releases
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\pack-source.ps1
```

Outputs land in `dist\`:

| Artifact | Notes |
| --- | --- |
| `portable\YunoPDF.exe` | Single file, self-contained, with `LICENSE`, `LICENSE-PDFium.txt`, `THIRD-PARTY-NOTICES.txt` |
| `framework\` | Smaller build, requires the .NET 8 desktop runtime |
| `YunoPDF-1.5.0-win-x64.zip` | Zipped portable build |
| `YunoPDF-1.5.0-source.zip` | Source tree for GitHub (excluding build artefacts) |

## 6. Testing tools

- `tools/SmokeTest` — 12 headless checks over the engine (PDFium open/rasterise, text rects, spline bounds, JSON round-trip, vector export, undo/redo/erase, slide detection, DPI quantisation).
- `tools/ClickTest` — 34 headless hit-test/interaction assertions: toolbar buttons, continuous scroll geometry, wheel scrolling, ink drawing, hand tool, eraser panel, stroke continuity.
- `tools/StartupCheck` — real Win32 backend: opens a window, renders, saves a PNG, exits.
- `tools/RealClick` — posts real `WM_MOUSEMOVE`/`WM_LBUTTONDOWN` messages to verify clicks work on a real backend.
- `tools/ScaleProbe` — proves whether `SkCanvas` is already DPI-scaled (it is; never multiply by `RenderScaling` twice).
- `tools/inkcheck.py`, `zigzagcheck.py`, `highlightercheck.py`, `sinecheck.py` — numeric screenshot checks for stroke continuity / hollow strokes / highlighter masking.

## 7. About SmartScreen

`YunoPDF.exe` is not code-signed, so Windows SmartScreen shows "Windows protected your PC" from an unknown publisher. This cannot be bypassed from inside the program — it is a reputation/certificate check. Options:

1. **Code-sign the exe** with an OV/EV certificate (the only real fix).
2. Distribute via **winget** or the **Microsoft Store**, which carry their own trust.
3. Until then, tell users: *More info → Run anyway*.

The binary declares `asInvoker` (never asks for admin), sets `Company=Arale` / `FileVersion=1.5.0.0`, and ships no PDB, which keeps the friction as low as possible.

## 8. Project structure

```
src/YunoPDF/
  Controls/      PdfPageView (canvas), ToolButton, DockBarHost, AppIcons
  Ink/           InkTypes, InkPathBuilder, InkStore (.yunoink sidecar)
  Input/         TouchGestureRecognizer (state machine + inertia)
  Localization/  Loc, LocProxy, Strings (5 languages)
  Models/        AppSettings (settings.json in %LOCALAPPDATA%\YunoPDF)
  Rendering/     PdfiumBackend, PageBitmapCache, InkRenderer, InkLayerCache
  Services/      DocumentSession, PdfExportService, FileAssociation, PerfPolicy, SelfTest
  Styles/        Tokens, Controls, ToolButtonTheme, Themes
  ViewModels/    MainViewModel, AboutViewModel, AboutInfo
  Views/         MainWindow, BrushSettings, EraserSettings, PageJump, MoreMenu, Language, About
tools/           SmokeTest, ClickTest, StartupCheck, RealClick, ScaleProbe, site/*.py
site/            Static intro website (GitHub Pages ready)
```

## 9. License

Application code: **MIT** — see [LICENSE](LICENSE).
Bundled components and their licenses: see [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).

Copyright © 2026 **Arale**
