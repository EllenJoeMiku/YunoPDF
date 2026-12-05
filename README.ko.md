# YunoPDF

[简体中文](README.md) ｜ [繁體中文](README.zh-Hant.md) ｜ [English](README.en.md) ｜ [日本語](README.ja.md) ｜ **한국어**

> Windows 터치 우선 PDF 리더 겸 손글씨 주석 도구.
> Avalonia UI 11.3 · .NET 8 · SkiaSharp 2.88.9 · PDFium (BSD-3)
>
> 제작 **Arale** · 앱 코드 MIT · 현재 버전 **1.5.0**

<p align="center">
  <img src="docs/screenshots/03-main-ink.png" width="880" alt="메인 창: 연속 스크롤 + 손글씨" />
</p>

<p align="center">
  <img src="docs/screenshots/04b-eraser.png" width="300" alt="지우개: 5단계 굵기 + 밀어서 전체 지우기" />
  <img src="docs/screenshots/07-about.png" width="420" alt="정보: 기능과 오픈소스 구성 요소" />
</p>

**빌드된 실행 파일**: `dist\portable\YunoPDF.exe` (약 49 MB, 단일 자체 포함 파일 — 더블클릭으로 실행, .NET 설치 불필요)

---

## 1. 주요 기능

YunoPDF 는 대형 Windows 터치 기기(태블릿, 2-in-1, 터치 모니터)를 위해 만들어졌고 마우스로도 그대로 쓸 수 있습니다.

- **Word 식 연속 스크롤** — 모든 페이지를 하나의 스크롤 캔버스에 위에서 아래로 쌓고 관성을 붙였습니다. 한 장씩 넘기는 방식이 아닙니다.
- **진짜 손글씨** — Catmull-Rom 평활화, 점마다 굵기 변화, 계단 현상 없음.
- **두 가지 펜 분리** — 수성펜(불투명)과 형광펜(반투명, 곱하기/오버레이 혼합, 텍스트 영역만 칠하기 옵션).
- **지우개** — 지우개를 다시 누르면 패널이 열려 5단계 굵기와 "끝까지 밀면 이 페이지 전체 지우기" 슬라이더를 쓸 수 있습니다.
- **텍스트 선택** — I 빔 도구: 드래그로 상자를 그리면 안의 글자가 클립보드로 복사됩니다. 선택 범위는 그대로 유지되며, 우클릭(또는 길게 누르기)으로 다시 복사할 수 있습니다. 선택이 없을 때 우클릭하면 커서가 있는 줄 전체를 선택합니다.
- **주석은 원본 PDF 를 건드리지 않음** — PDF 옆에 `.yunoink` 사이드카(JSON)로 저장하고 원본 해시로 검증합니다.
- **잉크 포함 PDF 내보내기** — 주석을 벡터로 구워 넣은 새 PDF 를 저장합니다(스크린샷 아님).
- **도킹 툴바** — 기본은 화면 아래. 좌우 가장자리로 끌면 세로 배치로 바뀝니다. 잠그면 실수로 움직이지 않습니다.
- **항상 보이는 스크롤 표시** — 오른쪽과 아래쪽에 끌 수 있는 슬라이더가 있으며 자동으로 숨지 않습니다.
- **5개 언어** — 简体中文 / 繁體中文 / English / 日本語 / 한국어. 기본은 Windows 표시 언어를 따르고 **더 보기 → 언어** 에서 언제든 바꿀 수 있습니다.
- **성능 모드** — 자동 / 전체 / 경량. 경량은 그림자를 끄고 래스터 배율과 프레임률을 제한해 오래된 PC 에서도 부드럽게 동작합니다.

## 2. 터치 제스처

| 제스처 | 동작 |
| --- | --- |
| 한 손가락 드래그(읽기 모드) | 세로 연속 스크롤(관성 포함) |
| 한 손가락(수성펜/형광펜) | 필기 |
| 한 손가락(지우개) | 획 지우기 |
| 한 손가락(I 빔) | 텍스트 상자 선택, 놓으면 복사 |
| 두 손가락 핀치 | 확대/축소(0.25×–6×), 핀치 중심 기준 |
| 두 손가락 드래그 | 캔버스 이동 |
| 두/세 손가락 가로 스와이프 | 다음/이전 페이지 |
| Ctrl + 휠, 휠 | 확대/축소, 스크롤 |
| 손바닥 도구 | 주석 모드에서도 한 손가락 이동 강제 |

## 3. 아키텍처

세 계층을 엄격히 분리합니다. 엔진 계층은 UI 를 참조하지 않아 단독으로 단위 테스트할 수 있습니다.

- **입력 계층** (`Input/TouchGestureRecognizer.cs`) — 접점별 포인터 이벤트를 다루는 상태 기계(Idle / SingleTouch / Ink / Pan / Pinch / LongPress). 주석 모드에서 한 손가락은 그리고, 두 번째 손가락이 닿는 순간 획을 취소하고 핀치/이동으로 전환하는 제스처 중재를 담당합니다.
- **렌더링 계층** (`Controls/PdfPageView.cs`, `Rendering/*`) — 사용자 정의 `ICustomDrawOperation` 으로 SkiaSharp 렌더링. 캐시 3계층: PDF 페이지 비트맵(배율 양자화, LRU, 백그라운드 렌더), 구워 넣은 잉크 레이어(페이지당 1장), 획 개정 번호로 조회하는 평활화된 `SKPath`.
- **ViewModel 계층** (`ViewModels/MainViewModel.cs`) — CommunityToolkit.Mvvm. 설정, 현재 도구, 확대/축소, 도킹 상태, 지역화, 상태 문자열을 담당합니다.

### 페이지 보기: Word 식 연속 스크롤

모든 페이지를 하나의 문서 좌표계(`TopMargin 12`, `PageGap 18`, `BottomMargin 28` DIP)에 배치합니다. `DocumentSession` 이 화면 ↔ 문서 ↔ 페이지 좌표를 변환하고, `GetVisiblePageRange(buffer)` 가 그릴 범위를, `TryScreenToPage` 가 새 획의 소속 페이지를 결정합니다(**누르는 순간 고정** — 현재 페이지를 따라가면 페이지 사이 틈을 지날 때 한 줄씩 튀게 됩니다).

### 잉크 평활화

`InkPathBuilder` 는 샘플 점을 Catmull-Rom 스플라인으로 바꿔 3차 베지어(`c1 = p1 + (p2−p0)/6`, `c2 = p2 − (p3−p1)/6`)를 만듭니다. 수성펜은 **스트로크**(둥근 끝/모서리)로 그립니다. 굵기가 변하는 윤곽을 채우는 방식은 급커브에서 자기 교차가 생기고 비영(非零) 감기 규칙이 그 영역을 파내 "속이 빈" 획처럼 보이기 때문입니다.

## 4. NuGet 의존성

| 패키지 | 버전 | 라이선스 |
| --- | --- | --- |
| Avalonia / Avalonia.Desktop / Avalonia.Themes.Fluent / Avalonia.Fonts.Inter | 11.3.23 | MIT |
| CommunityToolkit.Mvvm | 8.4.2 | MIT |
| PDFiumCore | 4688.0.0 | Apache-2.0 |
| SkiaSharp + SkiaSharp.NativeAssets.Win32 | 2.88.9 | MIT(내장 Skia: BSD-3) |

MuPDF(AGPL-3.0/상용)나 PdfSharp 6.x(AGPL) 대신 PDFium(BSD-3)을 고른 이유는 바이너리 배포 전체를 관대한 라이선스로 유지하기 위해서입니다.

## 5. 빌드와 배포

저장소 루트는 `src/`, `tools/`, 이 README 가 있는 폴더입니다.

```powershell
# 오프라인 빌드용 환경 변수(세 개 모두 저장소 루트를 가리킴)
$env:DOTNET_CLI_HOME="E:\YunoPDF\.dotnet-home"
$env:NUGET_PACKAGES="E:\YunoPDF\packages"
$env:APPDATA="E:\YunoPDF\.appdata"
$env:DOTNET_NOLOGO='1'

# 빌드
dotnet build src\YunoPDF\YunoPDF.csproj -c Release

# 원샷 패키징: 스모크 테스트 → 단일 파일 exe → 경량판 → 자체 점검 → zip
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\build-dist.ps1

# GitHub 용 소스 zip
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\pack-source.ps1
```

산출물은 `dist\` 에 생성됩니다:

| 산출물 | 설명 |
| --- | --- |
| `portable\YunoPDF.exe` | 단일 파일 자체 포함. `LICENSE`, `LICENSE-PDFium.txt`, `THIRD-PARTY-NOTICES.txt` 동봉 |
| `framework\` | 경량판. .NET 8 데스크톱 런타임 필요 |
| `YunoPDF-1.5.0-win-x64.zip` | 포터블 빌드 zip |
| `YunoPDF-1.5.0-source.zip` | GitHub 용 소스(빌드 산출물 제외) |

## 6. 테스트 도구

- `tools/SmokeTest` — 엔진 헤드리스 검사 12 항목(PDFium 열기/래스터화, 텍스트 사각형, 스플라인 경계, JSON 왕복, 벡터 내보내기, 실행 취소/재실행/지우기, 스와이프 판정, DPI 양자화).
- `tools/ClickTest` — 헤드리스 히트 테스트/상호작용 검증 34 항목(툴바, 연속 스크롤 기하, 휠, 필기, 손바닥 도구, 지우개 패널, 획 연속성).
- `tools/StartupCheck` — 실제 Win32 백엔드로 창을 열고 렌더링해 PNG 로 저장한 뒤 종료.
- `tools/RealClick` — 실제 `WM_MOUSEMOVE`/`WM_LBUTTONDOWN` 을 보내 클릭을 검증.
- `tools/ScaleProbe` — `SkCanvas` 가 이미 DPI 배율로 확대되었는지 검증(실제로 그러므로 `RenderScaling` 을 두 번 곱하면 안 됩니다).
- `tools/inkcheck.py`, `zigzagcheck.py`, `highlightercheck.py`, `sinecheck.py` — 스크린샷 수치 검사(획 연속성, 속 빈 획, 형광펜 마스크).

## 7. SmartScreen 안내

`YunoPDF.exe` 는 코드 서명이 없어 Windows SmartScreen 이 "Windows 가 PC 를 보호했습니다/알 수 없는 게시자" 를 표시합니다. 이는 프로그램 내부에서 우회할 수 없습니다(평판·인증서 검사입니다). 대응:

1. **OV/EV 인증서로 코드 서명**(유일한 근본 해결).
2. **winget** 이나 **Microsoft Store** 로 배포(자체 신뢰가 따릅니다).
3. 그 전까지는 사용자에게 *추가 정보 → 실행* 을 안내.

실행 파일은 `asInvoker` 를 선언하고(관리자 권한 요청 없음) `Company=Arale`/`FileVersion=1.5.0.0` 을 설정하며 PDB 를 동봉하지 않아 마찰을 최소화합니다.

## 8. 프로젝트 구조

```
src/YunoPDF/
  Controls/      PdfPageView(캔버스), ToolButton, DockBarHost, AppIcons
  Ink/           InkTypes, InkPathBuilder, InkStore(.yunoink 사이드카)
  Input/         TouchGestureRecognizer(상태 기계 + 관성)
  Localization/  Loc, LocProxy, Strings(5개 언어)
  Models/        AppSettings(%LOCALAPPDATA%\YunoPDF\settings.json)
  Rendering/     PdfiumBackend, PageBitmapCache, InkRenderer, InkLayerCache
  Services/      DocumentSession, PdfExportService, FileAssociation, PerfPolicy, SelfTest
  Styles/        Tokens, Controls, ToolButtonTheme, Themes
  ViewModels/    MainViewModel, AboutViewModel, AboutInfo
  Views/         MainWindow, BrushSettings, EraserSettings, PageJump, MoreMenu, Language, About
tools/           SmokeTest, ClickTest, StartupCheck, RealClick, ScaleProbe, site/*.py
site/            정적 소개 사이트(GitHub Pages 에 그대로 올릴 수 있음)
```

## 9. 라이선스

앱 코드: **MIT** — [LICENSE](LICENSE) 참고.
내장 구성 요소와 라이선스: [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt) 참고.

Copyright © 2026 **Arale**
