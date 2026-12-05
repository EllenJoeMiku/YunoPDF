using Avalonia;
using SkiaSharp;
using YunoPDF.Ink;
using YunoPDF.Models;
using YunoPDF.Rendering;

namespace YunoPDF.Services;

/// <summary>
/// 一次打开的 PDF 会话（文档 + 笔迹 + 渲染缓存 + 视图变换）。
///
/// <para><b>视图模型：连续滚动（Word "页面视图"）</b></para>
/// 所有页面在"文档坐标系"里自上而下排成一列，页与页之间留 <see cref="PageGap"/> 的间隙：
/// <code>
///   docY = 0 ── TopMargin
///           ├── 第 0 页 (top0 .. top0+h0)
///           ├── 间隙 PageGap
///           ├── 第 1 页 (top1 .. top1+h1)
///           └── …
///   屏幕坐标 = 文档坐标 + Pan
/// </code>
/// 因此 <see cref="Pan"/> 的 Y 分量就是"滚动偏移"（负值表示内容向上滚出视口），
/// 与旧的单页语义（页面上边缘相对视口左上角）在数值上一致，但含义从"整页平移"
/// 变成了"整卷平移" —— 翻页不再是切换一张图，而是把某一页的顶边滚到视口顶边。
///
/// 职责边界：
///  • 持有 IPdfBackend / PageBitmapCache / InkDocument 三件套；
///  • 维护版面缓存（每页的文档坐标矩形，缩放变化时重建）；
///  • 屏幕坐标 ↔ (页索引, 页面 pt 坐标) 的双向换算；
///  • 维护撤销栈（按笔画，最多 200 步）；
///  • <b>不</b>知道任何 Avalonia 控件，方便单测与后续替换 UI。
/// </summary>
public sealed class DocumentSession : IDisposable
{
    /// <summary>页面坐标 → 屏幕坐标的最大/最小缩放（0.25 ~ 6.0，触屏上再大就没意义了）。</summary>
    public const float MinZoom = 0.25f;
    public const float MaxZoom = 6.0f;

    /// <summary>页与页之间的垂直间隙（DIP）。18 接近 Word 连续视图的观感。</summary>
    public const float PageGap = 18f;

    /// <summary>文档首行上方留白（DIP）。</summary>
    public const float TopMargin = 12f;

    /// <summary>文档末尾留白（DIP），保证最后一页能滚到视口中部。</summary>
    public const float BottomMargin = 28f;

    /// <summary>"适合宽度"时左右预留的边距（DIP），两侧各一半。</summary>
    public const float FitMargin = 16f;

    /// <summary>
    /// "适合宽度"的缩放上限。窗口很宽时若完全按宽度铺满，A4 会被放大到两倍以上，
    /// 一屏只看得见半页；1.25 让版面接近 Word 的默认观感（略大于 100%）。
    /// </summary>
    public const float FitZoomCap = 1.25f;

    private readonly Stack<UndoEntry> _undo = new();
    private readonly Stack<UndoEntry> _redo = new();
    private const int UndoLimit = 200;

    /// <summary>每页尺寸缓存（pt）。PDF 页面尺寸不会变，取一次就够。</summary>
    private SKSize[] _sizes = Array.Empty<SKSize>();

    /// <summary>每页在文档坐标系里的顶边（DIP），索引与页号一致。</summary>
    private float[] _pageTops = Array.Empty<float>();

    /// <summary>每页在文档坐标系里的左边（DIP）。页面宽度不同时按列居中。</summary>
    private float[] _pageLefts = Array.Empty<float>();

    private int _layoutPageCount = -1;
    private float _layoutZoom = -1f;
    private float _docWidth;
    private float _docHeight;
    private float _maxPageWidthPt;
    private Size _viewport;

    public DocumentSession(string path, byte[] pdfBytes, IPdfBackend backend, InkDocument ink, long cacheBudget)
    {
        FilePath = path;
        PdfBytes = pdfBytes;
        Backend = backend;
        Ink = ink;
        Cache = new PageBitmapCache(backend, cacheBudget);
        Renderer = new InkRenderer();
    }

    public string FilePath { get; }
    public byte[] PdfBytes { get; }
    public IPdfBackend Backend { get; }
    public InkDocument Ink { get; }
    public PageBitmapCache Cache { get; }
    public InkRenderer Renderer { get; }

    public int PageCount => Backend.PageCount;

    /// <summary>当前视口尺寸（DIP）。由视图层在尺寸变化时灌入，用于夹取滚动范围。</summary>
    public Size Viewport => _viewport;

    // ───────────── 视图变换 ─────────────

    /// <summary>缩放比例：1.0 = PDF 100%（1pt → 1 DIP）。</summary>
    public float Zoom { get; private set; } = 1f;

    /// <summary>整卷内容的偏移（DIP）：屏幕坐标 = 文档坐标 + Pan。</summary>
    public Vector Pan { get; private set; }

    /// <summary>当前页索引（0 基）。由滚动位置推导，不是"正在渲染的那一页"。</summary>
    public int CurrentPage { get; private set; }

    public event Action? ViewChanged;
    public event Action? PageChanged;

    private void RaiseViewChanged() => ViewChanged?.Invoke();

    /// <summary>文档总宽度（DIP）= 最宽页 × 缩放。</summary>
    public float DocumentWidth { get { EnsureLayout(); return _docWidth; } }

    /// <summary>文档总高度（DIP）= 所有页高 + 间隙 + 上下留白。</summary>
    public float DocumentHeight { get { EnsureLayout(); return _docHeight; } }

    /// <summary>可滚动的最大偏移（负值）。内容比视口矮时为 0。</summary>
    public double MaxScrollOffset
    {
        get
        {
            EnsureLayout();
            return Math.Min(0, _viewport.Height - _docHeight);
        }
    }

    // ───────────── 版面 ─────────────

    private float PageHeightAt(int index) => _sizes[index].Height * Zoom;
    private float PageWidthAt(int index) => _sizes[index].Width * Zoom;

    /// <summary>取页面尺寸（pt），带缓存，避免每次几何查询都进 PDFium。</summary>
    public SKSize GetPageSize(int index)
    {
        EnsureSizes();
        if (index < 0 || index >= _sizes.Length) return new SKSize(595, 842);
        return _sizes[index];
    }

    private void EnsureSizes()
    {
        int n = PageCount;
        if (_sizes.Length == n && _layoutPageCount == n) return;
        if (_sizes.Length != n)
        {
            _sizes = new SKSize[Math.Max(n, 0)];
            _layoutPageCount = -1;
        }

        for (int i = 0; i < n; i++) _sizes[i] = Backend.GetPageSize(i);
    }

    /// <summary>重建版面（页尺寸 / 缩放 / 页数任一变化时）。</summary>
    private void EnsureLayout()
    {
        int n = PageCount;
        EnsureSizes();

        if (_layoutPageCount == n && MathF.Abs(_layoutZoom - Zoom) < 0.0002f
            && _pageTops.Length == n)
            return;

        _pageTops = new float[n];
        _pageLefts = new float[n];

        float maxW = 0;
        for (int i = 0; i < n; i++) maxW = MathF.Max(maxW, _sizes[i].Width);
        _maxPageWidthPt = maxW;
        _docWidth = maxW * Zoom;

        float y = TopMargin;
        for (int i = 0; i < n; i++)
        {
            _pageLefts[i] = (_docWidth - _sizes[i].Width * Zoom) / 2f;
            _pageTops[i] = y;
            y += _sizes[i].Height * Zoom + PageGap;
        }

        _docHeight = n == 0 ? (float)_viewport.Height : y - PageGap + BottomMargin;
        _layoutPageCount = n;
        _layoutZoom = Zoom;
    }

    /// <summary>某页在文档坐标系里的矩形（DIP）。</summary>
    public SKRect GetPageRect(int index)
    {
        EnsureLayout();
        if (index < 0 || index >= _pageTops.Length) return SKRect.Empty;
        return new SKRect(_pageLefts[index], _pageTops[index],
            _pageLefts[index] + PageWidthAt(index), _pageTops[index] + PageHeightAt(index));
    }

    /// <summary>某页在屏幕上的矩形（DIP）。</summary>
    public SKRect GetPageScreenRect(int index)
    {
        var r = GetPageRect(index);
        return new SKRect(r.Left + (float)Pan.X, r.Top + (float)Pan.Y,
            r.Right + (float)Pan.X, r.Bottom + (float)Pan.Y);
    }

    /// <summary>当前页尺寸（pt）。</summary>
    public SKSize CurrentPageSize => GetPageSize(CurrentPage);

    /// <summary>当前页在页面坐标系下的整页矩形（用于整页失效）。</summary>
    public SKRect GetCurrentPageBounds()
    {
        var size = CurrentPageSize;
        return new SKRect(0, 0, size.Width, size.Height);
    }

    /// <summary>
    /// 需要绘制的页面范围（含上下各一页的预取余量）。
    /// 连续滚动时一屏可能同时出现两三页，渲染层必须按范围循环。
    /// </summary>
    public (int First, int Last) GetVisiblePageRange(float bufferDip = 320f)
    {
        EnsureLayout();
        int n = PageCount;
        if (n == 0) return (0, -1);

        // 视口在文档中的可见区间（含预取余量）
        float visibleTop = (float)(-Pan.Y) - bufferDip;
        float visibleBottom = (float)(-Pan.Y + _viewport.Height) + bufferDip;

        int first = 0;
        while (first < n - 1 && _pageTops[first] + PageHeightAt(first) < visibleTop) first++;

        int last = first;
        while (last < n - 1 && _pageTops[last] < visibleBottom) last++;

        return (first, Math.Max(first, last));
    }

    /// <summary>把文档 Y 坐标换算成页索引（落在间隙里时取较近的一页）。</summary>
    private int PageIndexAtDocumentY(float docY)
    {
        int n = _pageTops.Length;
        if (n == 0) return 0;
        if (docY <= _pageTops[0]) return 0;

        int lo = 0, hi = n - 1;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (_pageTops[mid] <= docY) lo = mid;
            else hi = mid - 1;
        }

        // lo 是最后一个顶边 <= docY 的页；若已越过该页底部，看是否更靠近下一页
        float bottom = _pageTops[lo] + PageHeightAt(lo);
        if (docY > bottom && lo + 1 < n)
        {
            float gapMid = (bottom + _pageTops[lo + 1]) / 2f;
            if (docY > gapMid) return lo + 1;
        }

        return lo;
    }

    // ───────────── 坐标换算 ─────────────

    /// <summary>屏幕坐标 → (页索引, 页面 pt 坐标)。落在页面外也会给出最近的页。</summary>
    public bool TryScreenToPage(Point dip, out int pageIndex, out SKPoint pagePoint)
    {
        EnsureLayout();
        if (_pageTops.Length == 0)
        {
            pageIndex = 0;
            pagePoint = default;
            return false;
        }

        float docX = (float)dip.X - (float)Pan.X;
        float docY = (float)dip.Y - (float)Pan.Y;
        int idx = PageIndexAtDocumentY(docY);

        pageIndex = idx;
        pagePoint = new SKPoint(
            (float)((docX - _pageLefts[idx]) / Zoom),
            (float)((docY - _pageTops[idx]) / Zoom));
        return docX >= _pageLefts[idx] && docX <= _pageLefts[idx] + PageWidthAt(idx)
               && docY >= _pageTops[idx] && docY <= _pageTops[idx] + PageHeightAt(idx);
    }

    /// <summary>兼容旧签名：只取"某点所在页"的页面坐标。</summary>
    public SKPoint ScreenToPage(Point dip)
    {
        TryScreenToPage(dip, out _, out var p);
        return p;
    }

    /// <summary>
    /// 屏幕坐标 → 指定页的页面坐标（不按"点现在落在哪一页"重新判定）。
    /// 笔画进行中必须用这个：一旦笔尖滑过页间隙或另一页，用 <see cref="ScreenToPage"/>
    /// 会把后续点换算到邻页的坐标系里，落点会整体跳一截（表现为笔迹与手指错位）。
    /// </summary>
    public SKPoint ScreenToPage(int pageIndex, Point dip)
    {
        EnsureLayout();
        if (pageIndex < 0 || pageIndex >= _pageTops.Length) return default;

        return new SKPoint(
            (float)(((float)dip.X - (float)Pan.X - _pageLefts[pageIndex]) / Zoom),
            (float)(((float)dip.Y - (float)Pan.Y - _pageTops[pageIndex]) / Zoom));
    }

    /// <summary>某页的页面坐标 → 屏幕坐标。</summary>
    public SKPoint PageToScreen(int pageIndex, SKPoint pagePoint)
    {
        var rect = GetPageRect(pageIndex);
        return new SKPoint(
            (float)(rect.Left + pagePoint.X * Zoom + Pan.X),
            (float)(rect.Top + pagePoint.Y * Zoom + Pan.Y));
    }

    /// <summary>视口尺寸变化（视图层在 OnSizeChanged 里调用）。</summary>
    public void SetViewport(Size viewport)
    {
        _viewport = viewport;
        ClampPan(viewport);
        RaiseViewChanged();
    }

    public void SetZoom(float zoom, Point? focusDip = null, Size? viewport = null)
    {
        if (viewport is { } vp0 && vp0.Width > 0) _viewport = vp0;

        float clamped = Math.Clamp(zoom, MinZoom, MaxZoom);
        if (MathF.Abs(clamped - Zoom) < 0.0005f)
        {
            ClampPan(viewport);
            return;
        }

        // 焦点锚定：缩放前后，焦点下的那个页面点必须停留在同一屏幕位置
        int anchorPage = CurrentPage;
        SKPoint anchorPt = default;
        bool hasAnchor = false;
        if (focusDip is { } focus && TryScreenToPage(focus, out int pi, out var pp))
        {
            anchorPage = pi;
            anchorPt = pp;
            hasAnchor = true;
        }

        Zoom = clamped;
        EnsureLayout();

        if (hasAnchor && focusDip is { } f)
        {
            var rect = GetPageRect(anchorPage);
            Pan = new Vector(
                f.X - (rect.Left + anchorPt.X * Zoom),
                f.Y - (rect.Top + anchorPt.Y * Zoom));
        }

        ClampPan(viewport);
        UpdateCurrentPage();
        Renderer.Invalidate();
        RaiseViewChanged();
    }

    public void PanBy(Vector delta, Size viewport)
    {
        if (viewport.Width > 0) _viewport = viewport;
        Pan += delta;
        ClampPan(viewport);
        UpdateCurrentPage();
        RaiseViewChanged();
    }

    /// <summary>直接设置滚动 Y（翻页动画用；X 保持不动）。</summary>
    public void SetScrollY(double y, Size viewport)
    {
        if (viewport.Width > 0) _viewport = viewport;
        Pan = new Vector(Pan.X, y);
        ClampPan(viewport);
        UpdateCurrentPage();
        RaiseViewChanged();
    }

    /// <summary>某页顶边对应的滚动偏移（负值），用于"翻到第 N 页"。</summary>
    public double GetScrollYForPage(int index)
    {
        EnsureLayout();
        if (_pageTops.Length == 0) return 0;
        index = Math.Clamp(index, 0, _pageTops.Length - 1);
        return -_pageTops[index];
    }

    /// <summary>
    /// 整卷阅读进度（0 = 顶部，1 = 底部）。
    ///
    /// <para>分母用"可滚动距离"而不是文档总高，否则最后一屏永远到不了 100%，
    /// 用户会觉得进度条卡住了。文档比视口还短时直接返回 0。</para>
    /// </summary>
    public double ScrollProgress
    {
        get
        {
            if (_docHeight <= _viewport.Height || _viewport.Height <= 0) return 0;

            double scrollable = _docHeight - _viewport.Height;
            // Pan.Y ∈ [视口高 - 文档高, 0]，换算成"已经滚过的距离"
            double scrolled = -Pan.Y;
            return Math.Clamp(scrolled / scrollable, 0, 1);
        }
    }

    /// <summary>把进度条拖到某个百分比：换算成 Pan.Y 并立刻对齐（不做动画，手指就是实时预览）。</summary>
    public void SeekProgress(double progress)
    {
        EnsureLayout();
        if (_docHeight <= _viewport.Height || _viewport.Height <= 0) return;

        double scrollable = _docHeight - _viewport.Height;
        double targetY = -Math.Clamp(progress, 0, 1) * scrollable;

        IsScrollAnimating = false;
        Pan = new Vector(Pan.X, targetY);
        ClampPan(_viewport.Width > 0 ? _viewport : null);
        UpdateCurrentPage();
        RaiseViewChanged();
    }

    /// <summary>
    /// 性能档位变了：让页位图缓存按新倍率上限重算，并通知视图重绘。
    /// 缓存的旧位图不清空 —— 它们还有效，只是不再新增更高倍率的版本。
    /// </summary>
    public void NotifyPerformanceChanged()
    {
        Renderer.Invalidate();
        RaiseViewChanged();
    }

    /// <summary>把当前页完整适配到视口宽度（Word 里叫"页宽"）。</summary>
    public void FitToViewport(Size viewport)
    {
        _viewport = viewport;
        if (viewport.Width <= 16 || viewport.Height <= 16 || PageCount == 0) return;

        EnsureLayout();
        if (_maxPageWidthPt <= 1f) return;

        float fit = (float)(viewport.Width - FitMargin * 2) / _maxPageWidthPt;
        Zoom = Math.Clamp(MathF.Min(fit, FitZoomCap), MinZoom, MaxZoom);
        EnsureLayout();

        // 让当前页顶边贴住视口顶边（首次打开时 CurrentPage = 0）
        Pan = new Vector(Pan.X, -_pageTops[Math.Clamp(CurrentPage, 0, PageCount - 1)]);
        ClampPan(viewport);
        Renderer.Invalidate();
        RaiseViewChanged();
    }

    /// <summary>限制平移：内容比视口窄/矮时居中（横向）或顶对齐（纵向）。</summary>
    private void ClampPan(Size? viewport)
    {
        if (viewport is not { } vp || vp.Width <= 0) vp = _viewport;
        if (vp.Width <= 0 || _pageTops.Length == 0) return;

        EnsureLayout();

        double x = _docWidth <= vp.Width
            ? (vp.Width - _docWidth) / 2
            : Math.Clamp(Pan.X, vp.Width - _docWidth, 0);

        double y = _docHeight <= vp.Height
            ? 0
            : Math.Clamp(Pan.Y, vp.Height - _docHeight, 0);

        Pan = new Vector(x, y);
    }

    /// <summary>按视口中线推导当前页（滚动时页码要跟着变）。</summary>
    private void UpdateCurrentPage()
    {
        if (PageCount == 0 || _pageTops.Length == 0) return;
        if (_viewport.Height <= 0) return;

        float docY = (float)(_viewport.Height * 0.5 - Pan.Y);
        int idx = PageIndexAtDocumentY(docY);
        if (idx == CurrentPage) return;

        CurrentPage = idx;
        PageChanged?.Invoke();
    }

    /// <summary>翻到指定页：把该页顶边滚到视口顶边。</summary>
    /// <param name="index">目标页（0 基）。</param>
    /// <param name="animate">
    /// true 时只登记目标位置，由视图层逐帧调用 <see cref="StepScrollAnimation"/> 插值过去。
    /// 这样"翻页"在连续滚动视图里表现为一段平滑滚动，而不是硬切。
    /// </param>
    public void GoToPage(int index, bool animate = false)
    {
        EnsureLayout();
        int n = PageCount;
        if (n == 0) return;

        index = Math.Clamp(index, 0, n - 1);

        bool changed = index != CurrentPage;
        CurrentPage = index;
        if (changed) PageChanged?.Invoke();

        double target = -_pageTops[index];
        if (animate && _viewport.Height > 0)
        {
            _animFromY = Pan.Y;
            _animToY = target;
            _animElapsedMs = 0;
            IsScrollAnimating = true;
        }
        else
        {
            IsScrollAnimating = false;
            Pan = new Vector(Pan.X, target);
            ClampPan(_viewport.Width > 0 ? _viewport : null);
        }

        RaiseViewChanged();
    }

    // ───────────── 滚动动画（由视图层的帧循环驱动） ─────────────

    private double _animFromY;
    private double _animToY;
    private double _animElapsedMs;

    /// <summary>翻页滚动动画的时长（毫秒）。220ms 足够"跟得上"，又不会让人觉得在等。</summary>
    public const double PageScrollDurationMs = 220;

    /// <summary>是否正在播放翻页滚动动画。</summary>
    public bool IsScrollAnimating { get; private set; }

    /// <summary>推进翻页滚动动画；返回 true 表示还在动。</summary>
    public bool StepScrollAnimation(double deltaMs)
    {
        if (!IsScrollAnimating) return false;

        _animElapsedMs += Math.Max(deltaMs, 1);
        float t = (float)Math.Clamp(_animElapsedMs / PageScrollDurationMs, 0, 1);

        // 三次缓出：起步快、收尾缓，接近 Windows 滚动的手感
        float eased = 1f - MathF.Pow(1f - t, 3f);
        double y = _animFromY + (_animToY - _animFromY) * eased;

        Pan = new Vector(Pan.X, y);
        ClampPan(_viewport.Width > 0 ? _viewport : null);
        UpdateCurrentPage();
        RaiseViewChanged();

        if (t >= 1f)
        {
            IsScrollAnimating = false;
            Pan = new Vector(Pan.X, _animToY);
            ClampPan(_viewport.Width > 0 ? _viewport : null);
            UpdateCurrentPage();
            RaiseViewChanged();
            return false;
        }

        return true;
    }

    /// <summary>取消进行中的滚动动画（用户重新触摸时调用）。</summary>
    public void CancelScrollAnimation() => IsScrollAnimating = false;

    /// <summary>下一页（对齐到下一屏，而不是一行）。</summary>
    public void ScrollByScreen(double direction)
    {
        if (_viewport.Height <= 0) return;
        SetScrollY(Pan.Y - _viewport.Height * 0.9 * direction, _viewport);
    }

    // ───────────── 笔迹编辑 ─────────────

    /// <summary>正在书写的临时笔画（不进入撤销栈，抬笔时才提交）。</summary>
    public InkStroke? ActiveStroke { get; private set; }

    /// <summary>正在书写的笔画归属的页（连续滚动下笔迹必须落到落笔那一页）。</summary>
    public int ActivePageIndex { get; private set; }

    public InkStroke BeginStroke(InkTool tool, uint color, double widthPt, double opacity, string blend,
        bool textMask, int pageIndex = -1)
    {
        ActivePageIndex = pageIndex >= 0 ? Math.Clamp(pageIndex, 0, Math.Max(0, PageCount - 1)) : CurrentPage;

        ActiveStroke = new InkStroke
        {
            Tool = tool == InkTool.Highlighter ? InkToolKind.Highlighter : InkToolKind.Pen,
            Color = color,
            WidthPt = (float)widthPt,
            Opacity = (float)opacity,
            BlendMode = blend,
            TextMask = textMask,
        };

        // 这里刻意【不】调用 Renderer.Invalidate()：
        // 墨迹层（InkLayerCache）用 Version 作为失效键，而落笔并没有改变"已提交笔画"，
        // 却会让整页墨迹位图白重建一次 —— 老设备上每落一次笔就卡一下。
        // 正在书写的那一笔本来就绕开缓存、直接叠画（见 PdfPageView.DrawInk），
        // 所以只要触发重绘就够了。
        RaiseViewChanged();
        return ActiveStroke;
    }

    public void ExtendStroke(SKPoint pagePoint, float pressure = 0.5f)
        => ActiveStroke?.AddPoint(new InkPoint(pagePoint.X, pagePoint.Y, pressure));

    /// <summary>提交当前笔画；返回 false 表示笔画被丢弃（例如空笔）。</summary>
    public bool CommitStroke()
    {
        if (ActiveStroke is null) return false;
        var stroke = ActiveStroke;
        int pageIndex = ActivePageIndex;
        ActiveStroke = null;

        if (stroke.Points.Count == 0) return false;

        // 定稿：此后点数不再变化，渲染器可以放心长期缓存它的路径
        stroke.Sealed = true;

        Ink.Page(pageIndex).Strokes.Add(stroke);
        PushUndo(new UndoEntry(UndoKind.Add, pageIndex, stroke));
        Renderer.Invalidate();
        RaiseViewChanged();
        return true;
    }

    /// <summary>第二指介入：撤回正在书写的笔画（防误触）。</summary>
    public void CancelStroke()
    {
        if (ActiveStroke is null) return;

        // 撤回的笔画不会进文档，顺手把它的路径缓存丢掉，避免书写过程中
        // 反复重建的中间版本堆积在缓存里
        Renderer.DropCache(ActiveStroke);
        ActiveStroke = null;
        // 同 BeginStroke：已提交笔画没变，不必让墨迹层失效重建
        RaiseViewChanged();
    }

    /// <summary>橡皮擦：擦掉指定页上与页面点相交的笔画，返回擦除数量。</summary>
    public int EraseAt(int pageIndex, SKPoint pagePoint, double radiusPt)
    {
        if (PageCount == 0) return 0;
        pageIndex = Math.Clamp(pageIndex, 0, PageCount - 1);

        var page = Ink.Page(pageIndex);
        var removed = new List<InkStroke>();
        for (int i = page.Strokes.Count - 1; i >= 0; i--)
        {
            if (!InkPathBuilder.HitTest(page.Strokes[i], pagePoint, (float)radiusPt)) continue;
            removed.Add(page.Strokes[i]);
            page.Strokes.RemoveAt(i);
        }

        if (removed.Count == 0) return 0;

        PushUndo(new UndoEntry(UndoKind.Erase, pageIndex, null, removed));
        Renderer.Invalidate();
        RaiseViewChanged();
        return removed.Count;
    }

    /// <summary>兼容旧签名：擦当前页。</summary>
    public int EraseAt(SKPoint pagePoint, double radiusPt) => EraseAt(CurrentPage, pagePoint, radiusPt);

    public string GetCurrentPageText()
        => Backend.GetPageText(CurrentPage);

    /// <summary>
    /// 取某页矩形框内的文字（页面坐标 pt，原点左上），供"选择文本"工具使用。
    /// 这里刻意不做任何排版美化：复制出去的文字应与 PDF 里一致。
    /// </summary>
    public string GetTextInPageRect(int pageIndex, SKRect pageRect)
        => Backend.GetTextInRect(pageIndex, pageRect);

    // ───────────── 撤销 / 重做 ─────────────

    private enum UndoKind { Add, Erase }

    private sealed record UndoEntry(UndoKind Kind, int PageIndex, InkStroke? Stroke, List<InkStroke>? Removed = null);

    private void PushUndo(UndoEntry entry)
    {
        _undo.Push(entry);
        _redo.Clear();
        while (_undo.Count > UndoLimit)
        {
            // 简单限额：超出后丢弃最旧项（用数组重建，避免 Stack 无法弹出底部）
            var keep = _undo.ToArray().Take(UndoLimit).ToArray();
            _undo.Clear();
            for (int i = keep.Length - 1; i >= 0; i--) _undo.Push(keep[i]);
        }
    }

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    public void Undo()
    {
        if (!_undo.TryPop(out var entry)) return;
        var page = Ink.Page(entry.PageIndex);

        switch (entry.Kind)
        {
            case UndoKind.Add when entry.Stroke is not null:
                page.Strokes.Remove(entry.Stroke);
                break;
            case UndoKind.Erase when entry.Removed is not null:
                // 按原顺序插回（Removed 是倒序收集的）
                for (int i = entry.Removed.Count - 1; i >= 0; i--) page.Strokes.Add(entry.Removed[i]);
                break;
        }

        _redo.Push(entry);
        Renderer.Invalidate();
        RaiseViewChanged();
    }

    public void Redo()
    {
        if (!_redo.TryPop(out var entry)) return;
        var page = Ink.Page(entry.PageIndex);

        switch (entry.Kind)
        {
            case UndoKind.Add when entry.Stroke is not null:
                page.Strokes.Add(entry.Stroke);
                break;
            case UndoKind.Erase when entry.Removed is not null:
                foreach (var s in entry.Removed) page.Strokes.Remove(s);
                break;
        }

        _undo.Push(entry);
        Renderer.Invalidate();
        RaiseViewChanged();
    }

    public void ClearPageInk()
    {
        var page = Ink.Page(CurrentPage);
        if (page.Strokes.Count == 0) return;
        var removed = page.Strokes.ToList();
        page.Strokes.Clear();
        PushUndo(new UndoEntry(UndoKind.Erase, CurrentPage, null, removed));
        Renderer.ClearCache();
    }

    public void Dispose()
    {
        Cache.Dispose();
        Backend.Dispose();
        Renderer.ClearCache();
    }
}
