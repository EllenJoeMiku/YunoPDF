# YunoPDF

> Windows 触屏优先的 PDF 阅读 + 手写批注器。
> Avalonia UI 11.3 · .NET 8 · SkiaSharp 2.88.9 · PDFium（BSD-3）
>
> 作者 **Arale** · 应用代码 MIT · 当前版本 **1.0.3**

<p align="center">
  <img src="docs/screenshots/03-main-ink.png" width="880" alt="主界面：连续滚动 + 手写批注" />
</p>

<p align="center">
  <img src="docs/screenshots/04b-eraser.png" width="300" alt="橡皮：五级粗细 + 滑动清除" />
  <img src="docs/screenshots/07-about.png" width="420" alt="关于页：功能与开源组件" />
</p>

**已打包的可执行程序**：`dist\portable\YunoPDF.exe`（49.3 MB，单文件自包含，双击即用，无需安装 .NET）

---

## 1. 架构设计

三层职责严格分离，引擎层不引用 UI，可直接单测。

```
┌──────────────────────────────────────────────────────────────┐
│  View 层（Avalonia）                                          │
│  ├─ MainWindow / BrushSettingsWindow / PageJumpWindow / …      │
│  ├─ PdfPageView  ← 唯一接触 SKCanvas 的地方                    │
│  ├─ DockBarHost  ← 停靠状态机 + 长按拖动（触屏）                │
│  └─ ToolButton   ← 图标+文字，两段式点击（选中 / 再点弹参数）    │
├──────────────────────────────────────────────────────────────┤
│  ViewModel 层（MVVM，零 UI 依赖）                              │
│  ├─ MainViewModel   状态：工具 / 笔刷 / 停靠 / 主题 / 页码      │
│  └─ DocumentSession 会话：后端 + 缓存 + 墨迹 + 变换 + 撤销栈    │
├──────────────────────────────────────────────────────────────┤
│  引擎层（无 UI 依赖，可单测）                                   │
│  ├─ TouchGestureRecognizer   手势状态机（防误触仲裁）           │
│  ├─ InkPathBuilder           Catmull-Rom → 三次贝塞尔           │
│  ├─ InkRenderer              混合模式 / 文字遮罩 / 路径缓存      │
│  ├─ PageBitmapCache          PDF 内容层（档位量化 + LRU）        │
│  ├─ InkLayerCache            墨迹层（烘焙成离屏位图）            │
│  ├─ PdfiumBackend            PDFium 封装 + 矢量写回             │
│  └─ InkStore                 .yunoink JSON 序列化              │
└──────────────────────────────────────────────────────────────┘
```

### 1.1 手势处理层

`TouchGestureRecognizer` 是**纯逻辑**类（不引用任何 Avalonia 类型），用显式状态机处理多指冲突：

```
        Idle ──down──▶ SingleTouch ──移动──▶ Ink / Pan
          │                 │
          │           第二指落下
          │                 ▼
          └──────────▶ Pinch（双指平移+缩放）── 快速横滑 ──▶ PageSwipe
```

**冲突仲裁规则**（触屏阅读器最容易做砸的地方）：

| 场景 | 判定 | 理由 |
|---|---|---|
| 批注模式 + 单指 | 书写 | 落笔即成线 |
| 批注模式 + 第二指 180ms 内落下 | **撤回笔画**，转双指平移 | 掌侧先触屏、随后捏合缩放是最常见误触 |
| 批注模式 + 第二指晚于 180ms | 保留笔画，转双指平移 | 用户是写完后想移动画布 |
| 三指及以上 | 只导航，永不绘制 | 三指几乎不可能是书写意图 |
| 单指横滑 | 平移，**不翻页** | 阅读时手指常碰屏，轻扫翻页体验极差 |
| 双指 / 三指快速横滑 | 翻页 | 位移 ≥110 DIP **且** 速度 ≥0.7 DIP/ms 且 ≤420ms |
| 单指纵向拖动 | 连续滚动（Word 式页面视图） | 所有页面自上而下排列，跟手滚动 + 惯性 |
| 手形拖动模式（`InkTool.Hand`） | 单指拖动画布 | 与"阅读模式"区分：这是用户主动按下的模式，按钮高亮 + 状态栏提示 |

参数全部集中在 `GestureOptions`，每个值都带中文注释。

**笔刷工具是两段式点击**：第一次点选中工具，再点同一次弹出该工具的参数面板
（水性笔/荧光笔 → 颜色 + 粗细；橡皮 → 五级粗细 + 滑动清除本页）。

### 1.1.1 页面视图：Word 式连续滚动

画布不再"一次一页"，而是把整卷 PDF 按 `DocumentSession` 的文档坐标系纵向排开：

```
文档坐标 y=0 ─────────────────────────
  TopMargin 12
  ┌───────── 第 1 页 (743.75 × 1052.5 DIP @125%) ─────────┐
  └───────────────────────────────────────────────────────┘
  PageGap 18（页间隙，画背景色）
  ┌───────── 第 2 页 ─────────────────────────────────────┐
  ...
  BottomMargin 28
```

- `GetVisiblePageRange(bufferDip = 640)` 只返回"可见 + 上下各一页"，渲染层按范围循环绘制；
- 每页一张独立的 `InkLayerCache`（`Dictionary<int, InkLayerCache>`），相邻页同屏时互不抢占位图，超过 `MaxInkLayers = 8` 才裁最远的；
- 落笔归属页由 `TryScreenToPage(屏幕点, out 页索引, out 页内点)` 决定，**不跟随 `CurrentPage`**（滚动时 `CurrentPage` 会跳到视口中线所在的页）；
- "翻页"= 把目标页顶边滚到视口顶边（`GoToPage(index, animate: true)`，220ms `ease-out-cubic`），由 `StepScrollAnimation(deltaMs)` 逐帧推进，帧间隔用真实值 `Math.Clamp(now - last, 1, 64)`，60Hz / 120Hz 屏速度一致；
- 纵向惯性阻尼 `ScrollDamping = 4.5`（比横向 6.5 更"滑"，一次快滑能滑过一整屏）。

### 1.2 渲染层（三层缓存）

触屏 60fps 的预算是 16.7ms/帧。直接每帧重放所有贝塞尔路径会瞬间超预算，
所以拆成三层，稳定状态下每帧成本 ≈ **两次 drawImage + 一条路径**，与墨迹总量无关：

| 层 | 类 | 失效条件 | 成本 |
|---|---|---|---|
| ① PDF 内容 | `PageBitmapCache` | 缩放跨越量化档位（0.75 / 1 / 1.25 / 1.5 / 2 / 2.5 / 3 / 4 / 6） | 后台光栅化，512MB LRU |
| ② 已提交墨迹 | `InkLayerCache`（**每页一张**） | 该页笔迹变化 / 缩放档位 / 换文档 | 一次整页合成 |
| ③ 正在书写的笔画 | 直接绘制 | 每帧 | 一条路径 |

量化档位是关键：捏合缩放时不会每帧重新光栅化，而是复用最近档位并拉伸。

### 1.3 ViewModel 层

`MainViewModel` 只持有状态与命令，不引用任何控件类型；
`DocumentSession` 负责"文档 + 墨迹 + 变换 + 撤销栈"，同样不引用 UI。
二者都能在无 `Application` 的环境里构造，便于单元测试。

---

## 2. 关键技术实现

### 2.1 笔迹平滑：Catmull-Rom → 三次贝塞尔

对相邻四点 P0..P3，P1→P2 段转换为：

```
C1 = P1 + (P2 - P0) / 6 · tension
C2 = P2 - (P3 - P1) / 6 · tension        tension = 1.0
```

相比"直接连线"或"中点二次贝塞尔"，Catmull-Rom 曲线**经过每一个采样点**且切线连续（C¹），
拐角不会被削角，手感最接近真实笔迹。见 `Ink/InkPathBuilder.cs`。

### 2.2 荧光笔混合模式

```csharp
// Multiply：白纸不变、黑字变深、彩色文字保留色相 —— 与真实荧光笔的物理混色一致
BlendMode = stroke.BlendMode switch {
    "Overlay" => SKBlendMode.Overlay,
    "Screen"  => SKBlendMode.Screen,
    "Normal"  => SKBlendMode.SrcOver,
    _         => SKBlendMode.Multiply,
}
```

配合"仅文字下方"遮罩：用 `FPDFText_CountRects` 取文字行矩形，求并集后 `ClipPath`，
笔画就不会溢出到行间距里弄脏版面。

### 2.3 导出带笔迹的 PDF（矢量，非贴图）

`PdfiumBackend.ExportWithInk` 用 `fpdf_edit` 把每一笔写成真正的 PDF 路径对象：

- 水性笔 → `FPDFPageObjCreateNewPath` + `FPDFPathBezierTo` + `FPDFPathSetDrawMode(0, 1)`（只描边）
- 荧光笔 → 四边条带 + `FPDFPathSetDrawMode(2, 0)`（非零环绕填充）+ `Multiply` 混合

实测：4 页文档加 80 笔，文件只增大 **1750 字节**，在任何阅读器里缩放都清晰。

坐标转换：应用内"原点左上、y 向下"，PDF 用户空间"原点左下、y 向上"，
所以 `y' = pageHeight - y`，X 不变。

### 2.4 触屏调优（Windows 专有 API）

`Services/TouchTuning.cs` 在窗口句柄创建后调用，**逐窗口**关掉系统触摸反馈：

| API | 作用 |
|---|---|
| `SetWindowFeedbackSetting(FEEDBACK_TOUCH_CONTACTVISUALIZATION)` | 关掉触点小白点 / 拖尾 |
| `SetWindowFeedbackSetting(FEEDBACK_TOUCH_PRESSANDHOLD)` | 关掉"按住出右键"圆环 |
| `SetWindowFeedbackSetting(FEEDBACK_TOUCH_TAP / DOUBLETAP)` | 关掉点击涟漪 |
| `SetProp("MicrosoftTabletPenServiceProperty", …)` | 禁用轻扫(flick)、惯性滚动、笔杆键反馈 |

这些只影响本应用窗口，不改用户系统偏好。

### 2.5 两个"指针捕获"陷阱（v1.0.1 修复）

两个真实缺陷都源于 Avalonia 的指针捕获语义，症状不同、成因同类：

| 缺陷 | 症状 | 成因 | 修法 |
|---|---|---|---|
| 工具栏全部按钮点不动 | 水性笔 / 荧光笔 / 橡皮 / 翻页按钮按下后毫无反应 | `DockBarHost.OnReleasedTunnel` 无条件 `e.Pointer.Capture(null)`；Tunnel 阶段**父级先于子级**执行，于是按钮在 Press 时捕获的指针被父级提前抢走，`PointerCaptureLost` 清掉 `_isPressed`，随后的 Release 不再构成 Click | 记 `_captured` 标志，只释放自己捕获的指针；释放前 `ReferenceEquals(e.Pointer.Captured, this)` |
| 笔画一松手就消失 | 能画出来，抬手瞬间线条被擦掉 | `PdfPageView.OnPointerReleased` 先 `Capture(null)` 再 `PointerUp`；`Capture(null)` 同步触发 `PointerCaptureLost` → `Cancel()` 把本笔当误触回滚 | 调整顺序：先 `PointerUp`（提交笔画），再释放捕获 |

还有一个连带的命中测试缺陷：`PageDrawOp.HitTest(Point) => false` 让自定义绘制层整体对指针透明，`InputHitTest` 落到外层的 `Border` 上，画布根本收不到指针事件（滚轮滚动也因此失效）。正确写法是 `HitTest(Point p) => Bounds.Contains(p)`。

**教训**：Tunnel 阶段父级先于子级；任何"无条件 `Capture(null)`"都会静默剥夺子控件的点击，且不会报错。

### 2.6 三类"坐标/方向"缺陷（v1.0.2 修复）

| 缺陷 | 症状 | 成因 | 修法 |
|---|---|---|---|
| DPI 重复缩放 | 高分屏（150%）上页面偏右、被裁切；**且笔迹落点与指位有偏差** | Avalonia 交给 `ICustomDrawOperation` 的 `SkCanvas` **已经预置了 RenderScaling 矩阵**（144 DPI 屏上 `canvas.TotalMatrix.ScaleX == 1.5`，绘制坐标本来就是 DIP）。代码里再 `canvas.Scale(scaling)` 等于放大 1.5 倍 | `PageDrawOp.Render` 里删掉 `canvas.Scale(scaling)`。高位图（PDF 光栅、墨迹层）仍各自按 `_s.Scaling` 生成，与画布矩阵无关 |
| 惯性方向丢失 | 手指向上拖、松手后画面自己滑回第一页 | `InertiaAnimator.Start` 用 `MathF.Abs(velocity)` 算总位移，`Step` 返回 `before - remaining` 恒为正 → 无论往上还是往下甩，内容都只朝一个方向滑 | 记 `_sign`，`Step` 返回 `_sign * (before - _remaining)` |
| 荧光笔偶发"写不出来" | 荧光笔划过某些位置整笔消失（水性笔正常） | `TextMask` 开启时用文字行矩形做 `ClipPath`；当笔画与该页文字行完全不相交（写在页边、行间距、图片区）时，整笔被裁成空白 | `DrawLayer` 增加 `IntersectsAny(path, textRects)` 前置判定：不相交就不裁剪。宁可高亮溢出，也不能吞笔 |

**教训**：自定义绘制里的"坐标单位"必须实测确认，不能假设。"看起来是布局偏了"和"看起来笔迹飘了"
都可能是同一个 DPI 矩阵问题。本次用 `tools/ScaleProbe` 孤立复现（DIP 矩形 100,100→300,200
在 144 DPI 位图上实际落在 150,150→450,300，比例 1.5）才定位到根因。

笔画进行中的坐标换算也必须锁定"笔画所属页"：`ScreenToPage(pageIndex, dip)` 重载，
否则笔尖滑过页间隙时会切到邻页坐标系，落点整体跳一截。

### 2.7 笔迹断续与空心（v1.0.3 修复）

v1.0.2 之后仍有用户反馈"写字断断续续""水性笔是空心的"。三处独立缺陷叠加：

| 缺陷 | 症状 | 成因 | 修法 |
|---|---|---|---|
| 路径缓存只按对象引用命中 | 一整笔只画出开头一小段，其余是断点 | `InkRenderer._pathCache` 是 `ConcurrentDictionary<InkStroke, SKPath>`。书写中的笔画每帧都在 `AddPoint` 变长，但缓存命中的永远是**第一次构建时只有一两个点**的短路径 | `InkStroke.Revision` 每次加点自增；缓存条目换成 `PathEntry { SKPath, Revision }`，只有修订号一致才复用，否则重建。旧路径入 `_retired` 队列延迟释放（渲染线程可能仍持有，立即 `Dispose` 会崩） |
| 用填充画变宽轮廓 | 笔迹边缘有色、中轴发白，急转弯处像被挖掉 | 水性笔 `SKPaintStyle.Fill` 填充 `BuildRibbon` 的变宽轮廓。轮廓在急转弯/自重叠处自相交，SKPath 默认**非零环绕规则**把自交区域挖空 | 改 `SKPaintStyle.Stroke`：`StrokeWidth = WidthPt`、`StrokeCap/Join = Round`。描边法没有自相交问题；单点笔画单独用 `Fill`（中心线单点是个圆，描边会得到空心圆环） |
| 中间点顺序被写死 | 快速划动时坐标来回跳，看起来像断续 | `OnPointerMoved` 里 `for (i = count - 1; i >= 0; i--)` 假定 `GetIntermediatePoints` 返回"新→旧"。后端一旦给出"旧→新"，相邻两帧就会反向跳变 | 按"离上一次已知位置更近的一端"判定起点方向，自适应两种顺序 |

**教训**：缓存键必须包含"会变的量"。`InkStroke` 是可变的（点数随书写增长），
用它做字典键只能表达"同一支笔"，不能表达"同一版本的路径"。
另外，一轮 `inkcheck.py` 的坐标假设错了（漏掉标题栏 44 DIP 偏移）导致假失败 ——
**测量脚本本身也需要被验证**：先确认探针颜色像素能找到，再谈缺口率。

---

## 3. NuGet 依赖清单

| 包 | 版本 | 用途 | 许可 |
|---|---|---|---|
| `Avalonia` | 11.3.23 | UI 框架 | MIT |
| `Avalonia.Desktop` | 11.3.23 | 桌面后端 | MIT |
| `Avalonia.Themes.Fluent` | 11.3.23 | Fluent 主题 | MIT |
| `Avalonia.Fonts.Inter` | 11.3.23 | 内置字体 | 字体 OFL-1.1 |
| `Avalonia.Diagnostics` | 11.3.23（仅 Debug） | DevTools | MIT |
| `CommunityToolkit.Mvvm` | 8.4.2 | ObservableObject | MIT |
| `PDFiumCore` | 4688.0.0 | PDFium 绑定 + 原生库 | Apache-2.0 / 内嵌 PDFium BSD-3 |
| `SkiaSharp` | 2.88.9 | 2D 图形 | MIT / 内嵌 Skia BSD-3 |
| `SkiaSharp.NativeAssets.Win32` | 2.88.9 | Skia 原生库 | 同上 |
| `Microsoft.NET.ILLink.Tasks` | 8.0.25（仅发布） | 单文件裁剪 | MIT |

> **版本约束**：Avalonia.Skia 11.3.x 内部依赖 **SkiaSharp 2.88.9**。
> 不要升级到 SkiaSharp 3.x —— 会与 Avalonia 的渲染后端产生 ABI 冲突
> （`Avalonia.Controls.Skia` 11.3.0 就是因此不可用的例子）。
> 本项目直接用 `ICustomDrawOperation` + `ISkiaSharpApiLeaseFeature` 拿 SKCanvas，
> 不依赖任何第三方 Skia 控件包。

### 为什么不选其它 PDF 引擎

| 引擎 | 许可 | 结论 |
|---|---|---|
| **PDFium** | BSD-3 | ✅ 采用：渲染与 Chrome 一致，且有 `fpdf_edit` 矢量编辑 |
| MuPDF | AGPL-3.0 / 商业 | ❌ AGPL 传染闭源应用 |
| PdfPig | Apache-2.0 | ❌ 擅长文本抽取，不做高保真渲染 |
| PDF.js | Apache-2.0 | ❌ 原生桌面需宿主 WebView |
| PdfSharp 6.x | AGPL-3.0 / 商业 | ❌ 已不是 MIT |
| Docnet.Core | MIT | ⚠️ 可用，但 API 太薄，缺矢量编辑 |

---

## 4. 触屏优化 Checklist

### 输入
- [x] 触摸热区 ≥ 44×44 DIP（工具按钮 60×58，页码芯片 92×46，数字键 56×56）
- [x] 所有按压有即时反馈（`scale(0.94)` + 背景色变化，80ms 过渡）
- [x] 关闭系统触点白点与按住圆环（`SetWindowFeedbackSetting`）
- [x] 禁用 flick / 惯性滚动，手势全部自管（`MicrosoftTabletPenServiceProperty`）
- [x] 触控笔压感映射笔尖粗细（`PointerPointProperties.Pressure`，0..1）
- [x] 第二指 180ms 内落下自动撤回笔画（防掌侧误触）
- [x] 长按 720ms 才允许拖动工具栏（自由态），避免误移
- [x] 禁用右键菜单（`ContextMenu` 不挂载，长按不会弹系统菜单）

### 渲染
- [x] 位图按 `RenderScaling` 生成，避免 150% 屏上发虚
- [x] 缩放中 `Medium`、放大时 `High` 滤波质量切换
- [x] 三层缓存（PDF 层 / 墨迹层 / 活动笔画），稳定帧成本与墨迹量无关
- [x] 缩放档位量化，捏合过程中不重复光栅化
- [x] 大页面 8192px 上限保护，防 OOM
- [x] 墨迹层 6144px 上限，4K + 6× 缩放也不会爆显存

### 惯性
- [x] 一阶惯性：`x(t) = x0 + v0·(1 - e^(-k·t))/k`，滚动 `k = 4.5`（更滑）、横向平移 `k = 6.5`
- [x] 连续滚动下"翻页"= 220ms `ease-out-cubic` 平滑滚到目标页顶边（不再是整页滑出）
- [x] 速度低通滤波（0.55 / 0.45），避免抖动导致惯性方向跳变
- [x] 帧间隔取真实值（clamp 1–64 ms），60Hz / 120Hz 屏手感一致

### 布局
- [x] 工具栏停靠底部 / 左 / 右，侧边时自动转竖排（`DockHAlign` / `DockVAlign` / `Margin` 绑定驱动）
- [x] 阅读区按停靠边自动让位（底部 112 DIP / 侧边 118 DIP）
- [x] 左下 / 右下角页码胶囊套在与阅读区同一 `ReaderPadding` 的容器里，不会被停靠条压住
- [x] 最小窗口 760×560，低于此尺寸不保证工具栏可用

### 系统集成
- [x] 单实例 + 命名管道转发（双击关联文件不会开多个窗口）
- [x] 文件关联注册到 `HKCU\Software\Classes`，不硬抢 UserChoice
- [x] `SetCurrentProcessExplicitAppUserModelID` 保证任务栏图标分组
- [x] 拖放打开（鼠标 / 触控板场景）

---
## 5. 构建与发布

### 5.1 直接运行（开发）

```powershell
dotnet run --project src/YunoPDF/YunoPDF.csproj
```

首次运行会在 `%LOCALAPPDATA%\YunoPDF\` 写入 `settings.json`；
批注存为同名 `.pdf.yunoink` 文件（与 PDF 并排）。

### 5.2 一键打包出 exe

```powershell
powershell -ExecutionPolicy Bypass -File tools\build-dist.ps1

# 其它架构 / 跳过测试
powershell -ExecutionPolicy Bypass -File tools\build-dist.ps1 -Runtime win-arm64
powershell -ExecutionPolicy Bypass -File tools\build-dist.ps1 -SkipTests
```

脚本依次：跑核心测试 → 发布单文件自包含 exe → 发布轻量版 → 跑发布版自检 → 打 zip。

### 5.3 产物

| 路径 | 形态 | 大小 | 说明 |
|---|---|---|---|
| `dist\portable\YunoPDF.exe` | **单文件自包含** | **49.3 MB** | 内置 .NET 8 运行时，拷到任何 Win10 1809+ x64 机器双击即用，**无需安装 .NET** |
| `dist\framework\` | 目录 + 依赖运行时 | 33 MB | 需目标机已装 .NET 8 Desktop Runtime；启动更快、内存略低 |
| `dist\YunoPDF-1.0.3-win-x64.zip` | 便携包 | 44.0 MB | exe + 三份许可文件（`LICENSE` / `LICENSE-PDFium.txt` / `THIRD-PARTY-NOTICES.txt`），可直接分发 |
| `dist\YunoPDF-1.0.3-source.zip` | **开源源码包** | ~3.1 MB | 上传 GitHub Release 用：完整源码 + 文档 + `docs/screenshots/`（12 张），不含构建产物与离线包缓存 |

单文件版首次启动会解压原生库（`pdfium.dll`、`libSkiaSharp.dll`）到临时目录，
约 1–2 秒；之后由系统缓存，启动接近普通 exe。

> 源码包可以直接解压后 `dotnet run --project src/YunoPDF/YunoPDF.csproj` 运行，
> 但它**不包含** `local-nuget/`、`packages/`、`.appdata/`（那是本机离线构建用的缓存）。
> 在能访问 nuget.org 的机器上不需要它们；若也要离线构建，见 §5.9。

### 5.4 手动发布命令（不用脚本时）

```powershell
dotnet publish src/YunoPDF/YunoPDF.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true -p:DebugType=none `
  -o dist/portable
```

关键参数：

- `IncludeNativeLibrariesForSelfExtract` —— 把 `pdfium.dll` / `libSkiaSharp.dll` 也塞进 exe，
  运行时自动释放（否则 exe 旁必须散放原生库，就不是"单文件"了）；
- `EnableCompressionInSingleFile` —— 压缩内嵌程序集，体积从 ~110MB 降到 49MB；
- `DebugType=none` —— 不生成 pdb，避免把源码路径带进分发物。

### 5.5 发布后自检

exe 内置自检，不弹界面，跑完写日志并返回退出码（CI 可用）：

```powershell
.\dist\portable\YunoPDF.exe --selftest
echo $LASTEXITCODE      # 0 = 通过
```

检查项覆盖单文件发布最容易出问题的环节：原生库解压、PDFium 初始化、中文光栅化、
Skia PNG 编码、内嵌资源（图标 / 许可）读取、设置读写、文件关联注册。

本机实测输出（150% DPI）：

```
[PASS] 分发形态  —  单文件自包含 exe（49 MB，内置 .NET 运行时）
[PASS] PDFium 原生库  —  已加载，页数=1
[PASS] 页面光栅化（含中文）  —  非白采样=70
[PASS] SkiaSharp 原生库（PNG 编码）  —  输出 657 字节
[PASS] 内嵌资源（许可文本）  —  6453 字节
[SKIP] 文件关联注册  —  当前环境无权限（注册表访问被拒）
结果：全部通过 ✓（2 项因环境权限跳过）
```

`SKIP` 表示当前环境没有 HKCU 写权限（沙箱、只读配置、安全软件拦截），
不是程序缺陷；正常桌面上这两项会变成 `PASS`。

### 5.6 分发合规

exe 内部已嵌入 `THIRD-PARTY-NOTICES.txt` 与 `LICENSE`，首次运行时释放到
`%LOCALAPPDATA%\YunoPDF\`；「关于」页有两个按钮可直接打开。

这样即使只分发一个 exe，也满足 BSD-3 / MIT / OFL 对"随二进制提供版权声明与免责声明"的要求。

**目录分发包（zip / `dist\portable\`）额外带三份文件**：

| 文件 | 内容 | 为什么必须有 |
|---|---|---|
| `LICENSE` | 应用代码的 MIT 许可（Copyright © 2026 Arale） | MIT 要求副本随附 |
| `LICENSE-PDFium.txt` | PDFium 自身的 BSD-3 许可原文（13144 字节） | BSD-3 要求二进制分发时随附原文 |
| `THIRD-PARTY-NOTICES.txt` | 全部 11 个组件的署名与免责声明 | 一次覆盖 Avalonia / SkiaSharp / HarfBuzz / Inter 等 |

> 踩过的坑：PDFiumCore 包在 `runtimes\win-x64\native\LICENSE` 带了一份 PDFium 许可，
> 单文件发布会把它提升到输出根目录，正好占住 `LICENSE` 这个名字，
> 导致我们的 MIT 许可在便携包里凭空消失（用户打开 `LICENSE` 看到的是 PDFium 的 BSD-3）。
> 现在由 `YunoPDF.csproj` 里的 `NormalizePublishLicenses` 目标在 `AfterTargets="Publish"`
> 阶段做归一化：PDFium 那份改名为 `LICENSE-PDFium.txt` 保留（BSD-3 不允许直接删），
> 再把仓库根的 MIT `LICENSE` 与 `THIRD-PARTY-NOTICES.txt` 复制回发布目录。

### 5.7 SmartScreen 拦截：能做什么、不能做什么

先说结论：**未签名的 exe 无法真正"绕过" SmartScreen**。它判定的是 Authenticode 签名 +
下载信誉（"未知发布者"警告），不是 exe 里的版本资源。任何声称"改注册表就能跳过"的做法
都只能骗过本机，换台机器照样拦，还可能被杀软标记。

本版做了能做的部分：

| 措施 | 效果 |
|---|---|
| `app.manifest` 显式 `asInvoker` | 不会弹 UAC 提权框（那个框比 SmartScreen 更劝退），只写 `%LOCALAPPDATA%` 与 `HKCU` |
| `Company` / `Authors` / `Copyright` 填 **Arale** | 文件属性→详细信息里发布者显示 Arale，不再是空白；签名验证失败时显示的名字也不再是"未知" |
| `FileVersion` / `Product` / `Description` | 文件属性完整，便于用户核对版本 |
| 单文件 + 无 PDB | 不带源码路径等内部信息 |

彻底消除提示只有两条路：

1. **代码签名证书**（OV 约 ¥1000/年，EV 约 ¥3000/年）。EV 证书有即时信誉，签名后
   SmartScreen 立刻放行；OV 需要累积下载量才能"转正"。这是唯一正解。
2. **通过 Microsoft Store / winget 分发**。winget 的 `YunoPDF` manifest 走完审核后，
   用户用 `winget install` 安装不会触发 SmartScreen（下载源是 Microsoft 的 CDN）。

过渡期可以给用户一句说明（放 README / Release 页）：

> 首次运行如遇"Windows 已保护你的电脑"，点「更多信息」→「仍要运行」即可。
> 这是因为本程序尚未购买代码签名证书，不代表程序有害；源码完全公开，可自行编译核对。

### 5.8 未做的两件事（刻意）

- **没有代码签名**：见 §5.7。
- **没有安装包**：现在是绿色便携版（拷贝即用）。若需要开始菜单项、卸载程序、开机自启，
  建议用 [Velopack](https://velopack.io/)（MIT）或 WiX（MS-RL），它们都能直接吃这个单文件 exe。

### 5.9 开源发布：生成 GitHub 用的源码包

```powershell
powershell -ExecutionPolicy Bypass -File tools\pack-source.ps1
# → dist\YunoPDF-1.0.3-source.zip
```

脚本会按白名单收集源码、`tools/`、`README.md`、`LICENSE`、`THIRD-PARTY-NOTICES.txt`、
`.gitignore`、`nuget.config`，**排除** `bin/ obj/ dist/ packages/ local-nuget/ .appdata/
.dotnet-home/ shots/` 与设计稿源图。

离线机器上想从源码构建，还需两步（普通联网机器跳过）：

```powershell
# 1) 把依赖包塞进 local-nuget/（在此前的联网机器上抓过一次即可）
# 2) 用离线配置还原
$env:DOTNET_CLI_HOME="$PWD\.dotnet-home"; $env:NUGET_PACKAGES="$PWD\packages"; $env:APPDATA="$PWD\.appdata"
dotnet build src\YunoPDF\YunoPDF.csproj -c Release
```

### 5.10 开发者工具

```bash
# 核心逻辑冒烟测试（12 项，无需显示器）
dotnet run --project tools/SmokeTest/SmokeTest.csproj

# Headless 渲染截图（验证 UI 布局）
dotnet run --project tools/UiShot/UiShot.csproj -- ./shots

# 真实 Win32 后端 GUI 自检（起窗口 → 渲染 → 退出，结果写日志）
dotnet run --project tools/StartupCheck/StartupCheck.csproj -- ./shots/gui.log ./shots/sample.pdf

# 命中测试 + 指针交互回归（34 项：按钮点击 / 连续滚动 / 滚轮 / 作画 / 手形拖动 / 橡皮弹层 / 笔迹连贯）
dotnet run --project tools/ClickTest/ClickTest.csproj -- ./shots/click

# DPI 缩放矩阵探针（确认 SkCanvas 是否已被 RenderScaling 预缩放）
dotnet run --project tools/ScaleProbe/ScaleProbe.csproj

# 真实 Win32 后端点击验证（PostMessage 投递真鼠标消息）
dotnet run --project tools/RealClick/RealClick.csproj -- ./shots/realclick.log ./shots/sample.pdf

# 发布版 exe 启动验证（进程存活 + 窗口可见 + 无 crash.log）
python tools/launchcheck.py

# 渲染结果数值验证：笔迹连续率 / 中轴实心率（防"断续""空心"回归）
python tools/inkcheck.py shots/gui-real.png

# 急转弯锯齿实心度（防"变宽轮廓填充被挖空"回归）
python tools/zigzagcheck.py shots/gui-real.png

# 荧光笔文字遮罩命中率（防"整笔被裁空"回归）
python tools/highlightercheck.py shots/gui-real.png

# 正弦曲线笔迹的列覆盖连续性（UiShot 截图，防"断线"回归）
python tools/sinecheck.py shots/03-main-ink.png
```

---

## 6. 项目结构

```
src/YunoPDF/
├─ App.axaml(.cs)              应用入口、窗口状态恢复、全局异常兜底
├─ Program.cs                  单实例、文件关联、自检开关、Avalonia 启动
├─ Models/AppSettings.cs       设置持久化、枚举
├─ Ink/
│  ├─ InkTypes.cs              笔画 / 页面 / 文档模型（ARGB、pt 坐标）
│  ├─ InkPathBuilder.cs        Catmull-Rom、变宽轮廓、文字遮罩、命中测试
│  └─ InkStore.cs              .yunoink JSON 读写 + 内容哈希校验
├─ Input/TouchGestureRecognizer.cs   手势状态机 + 惯性动画
├─ Rendering/
│  ├─ IPdfBackend.cs           后端抽象
│  ├─ PdfiumBackend.cs         PDFium 封装 + 矢量导出
│  ├─ PageBitmapCache.cs       PDF 内容层缓存
│  ├─ InkRenderer.cs           混合模式渲染 + 路径缓存
│  └─ InkLayerCache.cs         墨迹层离屏位图
├─ Services/
│  ├─ DocumentSession.cs       会话（文档坐标系 / 连续滚动 / 撤销 / 擦除）
│  ├─ PdfExportService.cs      另存为带笔迹 PDF
│  ├─ FileAssociation.cs       HKCU 注册 + 内嵌资源释放
│  ├─ SingleInstance.cs        Mutex + 命名管道
│  ├─ SelfTest.cs              --selftest 自检
│  ├─ TouchTuning.cs           Windows 触摸反馈抑制
│  └─ ColorUtil.cs             ARGB/Color 转换、护眼配色
├─ Controls/
│  ├─ PdfPageView.cs           画布（多页连续滚动 + 指针 + SKCanvas 渲染）
│  ├─ DockBarHost.cs           停靠状态机 + 长按拖动
│  ├─ ToolButton.cs            图标+文字按钮，两段式点击
│  └─ AppIcons.cs              内置矢量图标（手掌等字体里没有合适字形的）
├─ ViewModels/                 MainViewModel / AboutViewModel / AboutInfo
├─ Views/                      MainWindow / BrushSettings / EraserSettings / PageJump / MoreMenu / About
├─ Styles/                     Tokens（含暗色）/ Controls / ToolButtonTheme
├─ Converters/                 Color↔Brush 等
├─ Resources/                  内嵌许可文本（单文件发布时释放）
└─ Assets/                     AppIcon.ico/.png、PdfDocument.ico/.png

tools/
├─ build-dist.ps1              一键打包（测试 → 发布 → 自检 → zip）
├─ pack-source.ps1             生成 GitHub 开源源码包
├─ SmokeTest/                  12 项核心逻辑测试
├─ ClickTest/                  34 项命中测试 + 指针交互回归
├─ RealClick/                  真实 Win32 后端点击验证
├─ ScaleProbe/                 DPI 缩放矩阵探针
├─ UiShot/                     Headless 截图
├─ StartupCheck/               真实后端 GUI 自检 + 笔迹对齐探针
├─ pagecenter.py               截图量页面是否居中
├─ pagegaps.py                 截图量页间隙（证明连续滚动）
├─ inkcheck.py                 笔迹连续率 / 中轴实心率
├─ zigzagcheck.py              急转弯锯齿实心度
├─ highlightercheck.py         荧光笔文字遮罩命中率
├─ sinecheck.py                正弦笔迹列覆盖连续性
└─ launchcheck.py              发布版 exe 启动验证
```

---

## 7. 许可

应用代码 MIT，Copyright © 2026 **Arale**（见 `LICENSE`）。
第三方组件许可见 `THIRD-PARTY-NOTICES.txt`。
两者都已内嵌进 exe，「关于」页可一键打开。
