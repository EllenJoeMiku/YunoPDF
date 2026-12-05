# YunoPDF

[简体中文](README.md) ｜ [繁體中文](README.zh-Hant.md) ｜ [English](README.en.md) ｜ **日本語** ｜ [한국어](README.ko.md)

> Windows のタッチ操作を第一に考えた PDF リーダー＋手書き注釈ツール。
> Avalonia UI 11.3 · .NET 8 · SkiaSharp 2.88.9 · PDFium (BSD-3)
>
> 作者 **Arale** · アプリのコードは MIT · 現在のバージョン **1.5.0**

<p align="center">
  <img src="docs/screenshots/03-main-ink.png" width="880" alt="メイン画面：連続スクロール＋手書き" />
</p>

<p align="center">
  <img src="docs/screenshots/04b-eraser.png" width="300" alt="消しゴム：5 段階の太さ＋スライドで全消去" />
  <img src="docs/screenshots/07-about.png" width="420" alt="このアプリについて：機能とオープンソース" />
</p>

**ビルド済み実行ファイル**：`dist\portable\YunoPDF.exe`（約 49 MB、単一の自己完結ファイル。ダブルクリックで起動、.NET のインストール不要）

---

## 1. できること

YunoPDF は大画面の Windows タッチ端末（タブレット、2-in-1、タッチモニター）向けに作られており、マウスでも快適に使えます。

- **Word 風の連続スクロール** — 全ページを 1 枚のスクロール可能なキャンバスに上から下へ並べ、慣性つき。1 ページずつの「めくり」はありません。
- **本物の手書き** — Catmull-Rom による平滑化、点ごとの太さ変化、ギザギザなし。
- **2 種類のペンを独立** — 水性ペン（不透明）と蛍光ペン（半透明・乗算／オーバーレイ合成・文字領域だけに塗るモード付き）。
- **消しゴム** — 消しゴムをもう一度タップするとパネルが開き、5 段階の太さと「最後までスライドでこのページを消去」スライダーが使えます。
- **テキスト選択** — I ビームツール：ドラッグで囲むと中の文字がクリップボードにコピーされます。選択範囲は残り、右クリック（または長押し）で再コピーできます。未選択で右クリックすると、カーソルがある行を丸ごと選択します。
- **注釈は元の PDF を書き換えない** — PDF の隣に `.yunoink` サイドカー（JSON）で保存し、元ファイルのハッシュで照合します。
- **インク付き PDF の書き出し** — 注釈をベクターとして焼き込んだ新しい PDF を保存（スクリーンショットではありません）。
- **ドッキング可能なツールバー** — 既定は画面下。左右の端へドラッグすると縦並びに組み替わります。ロックすれば誤って動きません。
- **常時表示のスクロールバー** — 右端と下端にドラッグ可能なスライダー。自動で隠れません。
- **5 言語対応** — 简体中文／繁體中文／English／日本語／한국어。既定は Windows の表示言語に追従し、**その他 → 言語** でいつでも変更できます。
- **パフォーマンスモード** — 自動／フル／軽量。軽量では影を切り、ラスター倍率とフレームレートを制限して、古いマシンでも軽快に動きます。

## 2. タッチジェスチャー

| ジェスチャー | 動作 |
| --- | --- |
| 1 本指ドラッグ（閲覧モード） | 縦方向の連続スクロール（慣性つき）|
| 1 本指（水性ペン／蛍光ペン）| 描画 |
| 1 本指（消しゴム）| ストロークを消去 |
| 1 本指（I ビーム）| テキストを矩形選択し、離すとコピー |
| 2 本指ピンチ | ズーム（0.25×–6×）。ピンチ中心を基準 |
| 2 本指ドラッグ | キャンバスの移動 |
| 2／3 本指の横スワイプ | 次／前のページ |
| Ctrl＋ホイール、ホイール | ズーム／スクロール |
| 手のひらツール | 注釈モードでも 1 本指の移動を強制 |

## 3. アーキテクチャ

3 層を厳密に分離。エンジン層は UI を参照しないため単体テストできます。

- **入力層**（`Input/TouchGestureRecognizer.cs`）— 接触点ごとのポインターイベントを扱う状態機械（Idle / SingleTouch / Ink / Pan / Pinch / LongPress）。注釈モードでは 1 本指で描画し、2 本目が触れた瞬間にストロークを取り消してピンチ／移動へ切り替える、というジェスチャー仲裁を担当します。
- **描画層**（`Controls/PdfPageView.cs`、`Rendering/*`）— 独自の `ICustomDrawOperation` で SkiaSharp 描画。キャッシュは 3 層：PDF ページのビットマップ（倍率を量子化、LRU、バックグラウンドで生成）、焼き込んだインク層（ページごとに 1 枚）、ストロークの改訂番号で引く平滑化済み `SKPath`。
- **ViewModel 層**（`ViewModels/MainViewModel.cs`）— CommunityToolkit.Mvvm。設定・現在のツール・ズーム・ドッキング状態・ローカライズ・ステータス文字列を保持します。

### ページ表示：Word 風の連続スクロール

全ページを 1 つの文書座標系（`TopMargin 12`、`PageGap 18`、`BottomMargin 28` DIP）に配置します。`DocumentSession` が画面 ↔ 文書 ↔ ページの座標変換を担い、`GetVisiblePageRange(buffer)` が描く範囲を、`TryScreenToPage` が新しいストロークの所属ページを決めます（**押した瞬間に固定**。現在ページに追従させると、ページ間の隙間をまたいだときに 1 行分ずれてしまいます）。

### インクの平滑化

`InkPathBuilder` はサンプル点を Catmull-Rom スプラインに変換し、3 次ベジェ（`c1 = p1 + (p2−p0)/6`、`c2 = p2 − (p3−p1)/6`）を出力します。水性ペンは**ストローク**（丸い線端・角）で描きます。太さ可変の輪郭を塗りつぶす方式だと、急カーブで自己交差し、非ゼロ巻き数規則がその領域をくり抜いて「中抜き」に見えるためです。

## 4. NuGet 依存関係

| パッケージ | バージョン | ライセンス |
| --- | --- | --- |
| Avalonia / Avalonia.Desktop / Avalonia.Themes.Fluent / Avalonia.Fonts.Inter | 11.3.23 | MIT |
| CommunityToolkit.Mvvm | 8.4.2 | MIT |
| PDFiumCore | 4688.0.0 | Apache-2.0 |
| SkiaSharp + SkiaSharp.NativeAssets.Win32 | 2.88.9 | MIT（同梱 Skia は BSD-3）|

MuPDF（AGPL-3.0／商用）や PdfSharp 6.x（AGPL）ではなく PDFium（BSD-3）を選んだのは、バイナリ配布全体を寛容なライセンスに保つためです。

## 5. ビルドと配布

リポジトリのルートは `src/`、`tools/`、この README があるフォルダです。

```powershell
# オフラインビルド用の環境変数（3 つともリポジトリ直下を指す）
$env:DOTNET_CLI_HOME="E:\YunoPDF\.dotnet-home"
$env:NUGET_PACKAGES="E:\YunoPDF\packages"
$env:APPDATA="E:\YunoPDF\.appdata"
$env:DOTNET_NOLOGO='1'

# ビルド
dotnet build src\YunoPDF\YunoPDF.csproj -c Release

# 一括パッケージング：スモークテスト → 単一ファイル exe → 軽量版 → セルフテスト → zip
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\build-dist.ps1

# GitHub 用のソース zip
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\pack-source.ps1
```

成果物は `dist\` に出力されます：

| 成果物 | 説明 |
| --- | --- |
| `portable\YunoPDF.exe` | 単一ファイル・自己完結。`LICENSE`、`LICENSE-PDFium.txt`、`THIRD-PARTY-NOTICES.txt` 同梱 |
| `framework\` | 軽量版。.NET 8 デスクトップランタイムが必要 |
| `YunoPDF-1.5.0-win-x64.zip` | ポータブル版の zip |
| `YunoPDF-1.5.0-source.zip` | GitHub 用ソース（ビルド生成物を含まない）|

## 6. テストツール

- `tools/SmokeTest` — エンジンのヘッドレス検査 12 項目（PDFium のオープン／ラスタライズ、テキスト矩形、スプラインの境界、JSON 往復、ベクター書き出し、元に戻す／やり直す／消去、スワイプ判定、DPI 量子化）。
- `tools/ClickTest` — ヘッドレスでのヒットテスト／操作の検証 34 項目（ツールバー、連続スクロールの幾何、ホイール、描画、手のひらツール、消しゴムパネル、ストロークの連続性）。
- `tools/StartupCheck` — 実際の Win32 バックエンドでウィンドウを開き、描画し、PNG を保存して終了。
- `tools/RealClick` — 本物の `WM_MOUSEMOVE`／`WM_LBUTTONDOWN` を投げてクリックを検証。
- `tools/ScaleProbe` — `SkCanvas` が既に DPI 倍率で拡大されているかを検証（実際そうなので `RenderScaling` を二重に掛けてはいけない）。
- `tools/inkcheck.py`、`zigzagcheck.py`、`highlightercheck.py`、`sinecheck.py` — スクリーンショットの数値検査（ストロークの連続性、中抜き、蛍光ペンのマスク）。

## 7. SmartScreen について

`YunoPDF.exe` はコード署名されていないため、Windows SmartScreen は「Windows によって PC が保護されました／不明な発行元」と表示します。これはプログラム内部から回避できるものではありません（評判と証明書の検査です）。対応策：

1. **OV／EV 証明書でコード署名する**（唯一の根本解決）。
2. **winget** や **Microsoft Store** で配布する（信頼が付随します）。
3. それまでの間は、ユーザーに *詳細情報 → 実行* を案内する。

実行ファイルは `asInvoker` を宣言し（管理者権限は要求しません）、`Company=Arale`／`FileVersion=1.5.0.0` を設定、PDB を同梱しないことで摩擦を最小化しています。

## 8. プロジェクト構成

```
src/YunoPDF/
  Controls/      PdfPageView（キャンバス）、ToolButton、DockBarHost、AppIcons
  Ink/           InkTypes、InkPathBuilder、InkStore（.yunoink サイドカー）
  Input/         TouchGestureRecognizer（状態機械＋慣性）
  Localization/  Loc、LocProxy、Strings（5 言語）
  Models/        AppSettings（%LOCALAPPDATA%\YunoPDF\settings.json）
  Rendering/     PdfiumBackend、PageBitmapCache、InkRenderer、InkLayerCache
  Services/      DocumentSession、PdfExportService、FileAssociation、PerfPolicy、SelfTest
  Styles/        Tokens、Controls、ToolButtonTheme、Themes
  ViewModels/    MainViewModel、AboutViewModel、AboutInfo
  Views/         MainWindow、BrushSettings、EraserSettings、PageJump、MoreMenu、Language、About
tools/           SmokeTest、ClickTest、StartupCheck、RealClick、ScaleProbe、site/*.py
site/            静的な紹介サイト（GitHub Pages にそのまま置けます）
```

## 9. ライセンス

アプリのコード：**MIT** — [LICENSE](LICENSE) を参照。
同梱コンポーネントとライセンス：[THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt) を参照。

Copyright © 2026 **Arale**
