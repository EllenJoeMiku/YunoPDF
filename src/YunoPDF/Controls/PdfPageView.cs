using Vector2 = System.Numerics.Vector2;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;
using YunoPDF.Ink;
using YunoPDF.Input;
using YunoPDF.Models;
using YunoPDF.Rendering;
using YunoPDF.Services;

namespace YunoPDF.Controls;

/// <summary>
/// PDF 画布：Word 式「页面视图」——所有页面自上而下连续排列，一起滚动。
///
/// <para><b>为什么不用 ScrollViewer + Image</b></para>
/// 触屏要"跟手"平移 / 捏合缩放，ScrollViewer 的惯性曲线与手势仲裁不可控；
/// 墨迹必须与页面同一坐标系绘制，否则缩放后笔迹会漂移；
/// 只有拿到 SKCanvas 才能用 Skia 的混合模式画荧光笔。
///
/// <para><b>渲染管线（分层缓存）</b></para>
/// <code>
/// 每帧（只画"可见页 + 上下各一页"）：
///   ① PDF 内容层  PageBitmapCache（按缩放档位量化、后台光栅化、512MB LRU）
///   ② 墨迹层      InkLayerCache（每页一张离屏位图，只在缩放档/笔迹变化时重建）
///   ③ 活动笔画    直接叠加绘制（落笔即见，不进缓存）
/// </code>
/// 稳定状态下每帧成本 ≈ 可见页数 × 两次 drawImage + 一条路径，与墨迹总量无关。
/// </summary>
public class PdfPageView : Control
{
    /// <summary>
    /// 滚动惯性阻尼（每秒衰减到 e^-k）。4.5 比翻页的 6.5 更"滑"：
    /// 连续滚动下用户期待一次快滑能滑过一整屏，阻尼太大会显得很粘。
    /// </summary>
    private const float ScrollDamping = 4.5f;

    /// <summary>可见页范围两侧的预取余量（DIP）。一屏高度通常 ≈ 900，取 1.5 屏足够把下一页提前光栅化。</summary>
    private const float PrefetchBuffer = 640f;

    /// <summary>墨迹层最多保留几页（超出后释放最远的），防止整卷滚动时内存线性上涨。</summary>
    private const int MaxInkLayers = 8;

    private readonly InertiaAnimator _scrollInertiaX = new();
    private readonly InertiaAnimator _scrollInertiaY = new();
    private readonly Dictionary<int, IReadOnlyList<SKRect>> _textRectsCache = new();

    /// <summary>每页一张墨迹层（连续滚动下相邻页同时可见，不能共用一张位图）。</summary>
    private readonly Dictionary<int, InkLayerCache> _inkLayers = new();

    /// <summary>保护 <see cref="_inkLayers"/>：UI 线程建快照、渲染线程 Ensure/裁剪，必须串行。</summary>
    private readonly object _layerLock = new();

    private TouchGestureRecognizer? _recognizer;
    private DocumentSession? _session;

    private double _lastPointerX, _lastPointerY;
    private double _lastMoveMs;
    private Vector2 _pointerVelocity;   // DIP / ms
    private bool _userZoomed;
    private bool _attached;
    private bool _frameScheduled;
    private double _lastFrameMs;

    /// <summary>笔尖指示圈的位置（屏幕 DIP）。触屏没有系统光标，必须自绘。</summary>
    private Point? _cursor;

    public PdfPageView()
    {
        ClipToBounds = true;
        Focusable = true;
    }

    #region 依赖属性

    public static readonly StyledProperty<bool> AnnotationModeProperty =
        AvaloniaProperty.Register<PdfPageView, bool>(nameof(AnnotationMode));

    public static readonly StyledProperty<InkTool> CurrentToolProperty =
        AvaloniaProperty.Register<PdfPageView, InkTool>(nameof(CurrentTool));

    public static readonly StyledProperty<uint> PenColorProperty =
        AvaloniaProperty.Register<PdfPageView, uint>(nameof(PenColor), 0xFF1E88E5);

    public static readonly StyledProperty<double> PenWidthProperty =
        AvaloniaProperty.Register<PdfPageView, double>(nameof(PenWidth), 2.0);

    public static readonly StyledProperty<uint> HighlighterColorProperty =
        AvaloniaProperty.Register<PdfPageView, uint>(nameof(HighlighterColor), 0xFFFFD54F);

    public static readonly StyledProperty<double> HighlighterWidthProperty =
        AvaloniaProperty.Register<PdfPageView, double>(nameof(HighlighterWidth), 14.0);

    public static readonly StyledProperty<double> HighlighterOpacityProperty =
        AvaloniaProperty.Register<PdfPageView, double>(nameof(HighlighterOpacity), 0.42);

    public static readonly StyledProperty<string> HighlighterBlendProperty =
        AvaloniaProperty.Register<PdfPageView, string>(nameof(HighlighterBlend), "Multiply");

    public static readonly StyledProperty<bool> HighlighterTextMaskProperty =
        AvaloniaProperty.Register<PdfPageView, bool>(nameof(HighlighterTextMask), true);

    public static readonly StyledProperty<double> EraserSizeProperty =
        AvaloniaProperty.Register<PdfPageView, double>(nameof(EraserSize), 16.0);

    public static readonly StyledProperty<Color> ReaderBackgroundProperty =
        AvaloniaProperty.Register<PdfPageView, Color>(nameof(ReaderBackground), Color.FromRgb(0xEF, 0xF1, 0xF4));

    public static readonly StyledProperty<Color> PageChromeProperty =
        AvaloniaProperty.Register<PdfPageView, Color>(nameof(PageChrome), Colors.White);

    public static readonly StyledProperty<bool> IsNightModeProperty =
        AvaloniaProperty.Register<PdfPageView, bool>(nameof(IsNightMode));

    public static readonly StyledProperty<int> PageNumberProperty =
        AvaloniaProperty.Register<PdfPageView, int>(nameof(PageNumber), 1,
            defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    public static readonly StyledProperty<int> PageCountProperty =
        AvaloniaProperty.Register<PdfPageView, int>(nameof(PageCount), 0);

    /// <summary>是否处于批注模式（决定单指是书写还是平移）。</summary>
    public bool AnnotationMode { get => GetValue(AnnotationModeProperty); set => SetValue(AnnotationModeProperty, value); }

    public InkTool CurrentTool { get => GetValue(CurrentToolProperty); set => SetValue(CurrentToolProperty, value); }

    public uint PenColor { get => GetValue(PenColorProperty); set => SetValue(PenColorProperty, value); }

    public double PenWidth { get => GetValue(PenWidthProperty); set => SetValue(PenWidthProperty, value); }

    public uint HighlighterColor { get => GetValue(HighlighterColorProperty); set => SetValue(HighlighterColorProperty, value); }

    public double HighlighterWidth { get => GetValue(HighlighterWidthProperty); set => SetValue(HighlighterWidthProperty, value); }

    public double HighlighterOpacity { get => GetValue(HighlighterOpacityProperty); set => SetValue(HighlighterOpacityProperty, value); }

    public string HighlighterBlend { get => GetValue(HighlighterBlendProperty); set => SetValue(HighlighterBlendProperty, value); }

    public bool HighlighterTextMask { get => GetValue(HighlighterTextMaskProperty); set => SetValue(HighlighterTextMaskProperty, value); }

    public double EraserSize { get => GetValue(EraserSizeProperty); set => SetValue(EraserSizeProperty, value); }

    public Color ReaderBackground { get => GetValue(ReaderBackgroundProperty); set => SetValue(ReaderBackgroundProperty, value); }

    public Color PageChrome { get => GetValue(PageChromeProperty); set => SetValue(PageChromeProperty, value); }

    public bool IsNightMode { get => GetValue(IsNightModeProperty); set => SetValue(IsNightModeProperty, value); }

    /// <summary>当前页码（1 基），与 ViewModel 双向同步。</summary>
    public int PageNumber { get => GetValue(PageNumberProperty); set => SetValue(PageNumberProperty, value); }

    public int PageCount { get => GetValue(PageCountProperty); set => SetValue(PageCountProperty, value); }

    #endregion

    #region 对外事件

    /// <summary>多指横滑请求翻页（由 View 层执行真正的换页）。</summary>
    public event Action<SwipeDirection>? PageSwipeRequested;

    /// <summary>一笔写完并提交（触发自动保存）。</summary>
    public event Action? InkCommitted;

    /// <summary>点击页面空白处。</summary>
    public event Action<Vector2>? TapAt;

    public event Action? LongPressed;

    public event Action? ZoomChanged;

    #endregion

    #region 绑定会话

    /// <summary>绑定会话；切换文档时调用。</summary>
    public void Attach(DocumentSession? session)
    {
        if (ReferenceEquals(_session, session)) return;

        if (_session != null)
        {
            _session.ViewChanged -= OnViewChanged;
            _session.PageChanged -= OnPageChanged;
            _session.Cache.PageReady -= OnPageReady;
            _session.Renderer.VersionChanged -= OnInkChanged;
        }

        _session = session;

        // 换文档：旧墨迹层全部作废
        lock (_layerLock)
        {
            foreach (var layer in _inkLayers.Values) layer.Dispose();
            _inkLayers.Clear();
        }

        _textRectsCache.Clear();
        _scrollInertiaX.Stop();
        _scrollInertiaY.Stop();

        if (_session != null)
        {
            _session.ViewChanged += OnViewChanged;
            _session.PageChanged += OnPageChanged;
            _session.Cache.PageReady += OnPageReady;
            _session.Renderer.VersionChanged += OnInkChanged;

            _recognizer ??= CreateRecognizer();
            _recognizer.AnnotationMode = AnnotationMode;

            PageCount = _session.PageCount;
            PageNumber = _session.CurrentPage + 1;

            if (_attached && Bounds.Width > 8)
                _session.FitToViewport(Bounds.Size);

            EnsureVisibleText();
        }
        else
        {
            PageCount = 0;
        }

        InvalidateVisual();
        ScheduleFrame();
    }

    private void OnViewChanged()
    {
        InvalidateVisual();
        ScheduleFrame();
    }

    private void OnPageChanged()
    {
        if (_session is null) return;

        PageNumber = _session.CurrentPage + 1;
        EnsureVisibleText();
        InvalidateVisual();
    }

    private void OnPageReady(int pageIndex)
    {
        if (_session is null) return;

        // 只有落在当前可见范围内的页才值得重绘
        var (first, last) = _session.GetVisiblePageRange(PrefetchBuffer);
        if (pageIndex >= first && pageIndex <= last) InvalidateVisual();
    }

    private void OnInkChanged()
    {
        InvalidateVisual();
    }

    #endregion

    #region 手势接线

    private TouchGestureRecognizer CreateRecognizer()
    {
        var r = new TouchGestureRecognizer();

        r.InkStart += p => WithSession(s =>
        {
            if (CurrentTool == InkTool.Eraser) return;

            // 落笔点决定"这一笔属于哪一页"：连续滚动下笔画必须留在落笔那页，
            // 不能跟随 CurrentPage（滚动时 CurrentPage 会跳到视口中线所在页）。
            s.TryScreenToPage(new Point(p.X, p.Y), out int pageIndex, out var pagePoint);

            bool highlighter = CurrentTool == InkTool.Highlighter;
            s.BeginStroke(CurrentTool,
                highlighter ? HighlighterColor : PenColor,
                highlighter ? HighlighterWidth : PenWidth,
                highlighter ? HighlighterOpacity : 1.0,
                HighlighterBlend, HighlighterTextMask, pageIndex);

            EnsureTextRects(pageIndex);
            s.ExtendStroke(pagePoint);
            InvalidateVisual();
        });

        r.InkMove += p => WithSession(s =>
        {
            _cursor = new Point(p.X, p.Y);

            if (CurrentTool == InkTool.Eraser)
            {
                s.TryScreenToPage(new Point(p.X, p.Y), out int pi, out var pp);
                // 橡皮半径：屏幕 DIP → 页面 pt，保证不同缩放下手感一致
                if (s.EraseAt(pi, pp, EraserSize / 2 / s.Zoom) > 0) InkCommitted?.Invoke();
                InvalidateVisual();
                return;
            }

            // 用"这一笔所属页"（ActivePageIndex）而不是"当前手指压在哪一页"来换算坐标。
            // 手指滑过页间隙时，后者会切到邻页坐标系，笔迹会突然跳一截。
            s.ExtendStroke(s.ScreenToPage(s.ActivePageIndex, new Point(p.X, p.Y)));
            InvalidateVisual();
        });

        r.InkEnd += _ => WithSession(s =>
        {
            if (CurrentTool == InkTool.Eraser) return;

            if (s.CommitStroke())
            {
                InvalidateVisual();
                InkCommitted?.Invoke();
            }
        });

        r.InkCancelled += () => WithSession(s =>
        {
            s.CancelStroke();
            InvalidateVisual();
        });

        r.PanStart += () =>
        {
            _scrollInertiaX.Stop();
            _scrollInertiaY.Stop();
            _session?.CancelScrollAnimation();
            ScheduleFrame();
        };

        r.PanDelta += delta => WithSession(s =>
        {
            s.PanBy(new Vector(delta.X, delta.Y), Bounds.Size);
            InvalidateVisual();
        });

        r.Zoom += (scale, focus) => WithSession(s =>
        {
            _userZoomed = true;
            s.SetZoom(s.Zoom * scale, new Point(focus.X, focus.Y), Bounds.Size);
            InvalidateVisual();
            ZoomChanged?.Invoke();
        });

        r.PanEnd += () =>
        {
            // 双轴惯性：连续滚动里纵向才是主方向，横向用于宽页面平移
            if (MathF.Abs(_pointerVelocity.X) > 0.02f) _scrollInertiaX.Start(_pointerVelocity.X, ScrollDamping);
            if (MathF.Abs(_pointerVelocity.Y) > 0.02f) _scrollInertiaY.Start(_pointerVelocity.Y, ScrollDamping);
            if (_scrollInertiaX.IsActive || _scrollInertiaY.IsActive) ScheduleFrame();
        };

        r.PageSwipe += (dir, _) => PageSwipeRequested?.Invoke(dir);
        r.Tap += p => TapAt?.Invoke(p);
        r.LongPress += (_, _) => LongPressed?.Invoke();

        return r;
    }

    private void WithSession(Action<DocumentSession> action)
    {
        if (_session is null) return;
        action(_session);
    }

    #endregion

    #region 指针

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_session is null) return;

        var pt = e.GetCurrentPoint(this);

        // 右键 / 笔杆键：留给上层弹上下文菜单，本控件不参与
        if (pt.Properties.IsRightButtonPressed) return;

        e.Pointer.Capture(this);
        e.Handled = true;

        _session.CancelScrollAnimation();
        _scrollInertiaX.Stop();
        _scrollInertiaY.Stop();

        _lastPointerX = pt.Position.X;
        _lastPointerY = pt.Position.Y;
        _lastMoveMs = Now();
        _pointerVelocity = Vector2.Zero;
        _cursor = pt.Position;

        _recognizer?.PointerDown(pt.Pointer.Id, (float)pt.Position.X, (float)pt.Position.Y,
            pt.Pointer.Type == PointerType.Pen, Now());

        ScheduleFrame();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_session is null) return;

        var pt = e.GetCurrentPoint(this);
        int pointerId = pt.Pointer.Id;

        // 中间点：120Hz 触摸一帧会合并多个采样点，全部喂给识别器可显著提高笔迹平滑度。
        //
        // 顺序不能想当然：不同后端给出的中间点可能是"旧→新"也可能是"新→旧"。
        // 一旦顺序反了，识别器就会收到来回跳动的坐标，画出来是一条条断开的短划。
        // 这里用"离上一次已知位置更近的一端"作为起点来判定，与后端实现解耦。
        var intermediate = e.GetIntermediatePoints(this);
        if (intermediate is { Count: > 1 })
        {
            int first = 0, last = intermediate.Count - 1;
            double dFirst = Distance(intermediate[first].Position, _lastPointerX, _lastPointerY);
            double dLast = Distance(intermediate[last].Position, _lastPointerX, _lastPointerY);
            bool oldestFirst = dFirst <= dLast;

            for (int k = 0; k < intermediate.Count; k++)
            {
                int i = oldestFirst ? k : intermediate.Count - 1 - k;
                _recognizer?.PointerMove(pointerId, (float)intermediate[i].Position.X,
                    (float)intermediate[i].Position.Y, Now());
            }
        }
        else
        {
            _recognizer?.PointerMove(pointerId, (float)pt.Position.X, (float)pt.Position.Y, Now());
        }

        // 速度采样（DIP/ms，指数低通）：惯性起点必须用"最近几毫秒"的速度，
        // 否则最后一次抖动会把甩动方向带偏。
        double now = Now();
        double dt = Math.Max(now - _lastMoveMs, 1.0);
        var vx = (float)((pt.Position.X - _lastPointerX) / dt);
        var vy = (float)((pt.Position.Y - _lastPointerY) / dt);
        _pointerVelocity = new Vector2(
            _pointerVelocity.X * 0.55f + vx * 0.45f,
            _pointerVelocity.Y * 0.55f + vy * 0.45f);

        _lastPointerX = pt.Position.X;
        _lastPointerY = pt.Position.Y;
        _lastMoveMs = now;
        _cursor = pt.Position;

        ScheduleFrame();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_session is null) return;

        // 顺序很重要：必须先把"抬起"喂给识别器，再释放指针捕获。
        // 反过来（先 Capture(null)）会同步触发 PointerCaptureLost -> Cancel()，
        // 把刚画完的笔画当误触回滚掉，表现为"能画但一松手就消失"。
        _recognizer?.PointerUp(e.Pointer.Id, Now());
        if (ReferenceEquals(e.Pointer.Captured, this)) e.Pointer.Capture(null);
        e.Handled = true;
        ScheduleFrame();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        // 捕获丢失（失焦 / 系统手势抢占）：回滚进行中的笔画，避免留下半截线
        _recognizer?.Cancel();
        InvalidateVisual();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (_session is null) return;

        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            _userZoomed = true;
            _session.SetZoom((float)(_session.Zoom * Math.Pow(1.12, e.Delta.Y)),
                e.GetPosition(this), Bounds.Size);
            ZoomChanged?.Invoke();
        }
        else
        {
            // 触控板两指滚动：一次滚轮 notch 约 64 DIP，与系统一致
            _session.PanBy(new Vector(-e.Delta.X * 64, -e.Delta.Y * 64), Bounds.Size);
        }

        InvalidateVisual();
        e.Handled = true;
    }

    private static double Now() => Environment.TickCount64;

    private static double Distance(Point p, double x, double y)
    {
        double dx = p.X - x, dy = p.Y - y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    #endregion

    #region 帧循环

    private void ScheduleFrame()
    {
        if (_frameScheduled) return;
        _frameScheduled = true;

        var top = TopLevel.GetTopLevel(this);
        if (top is null)
        {
            _frameScheduled = false;
            return;
        }

        top.RequestAnimationFrame(_ =>
        {
            _frameScheduled = false;
            OnFrame();
            if (NeedsAnimation) ScheduleFrame();
        });
    }

    private bool NeedsAnimation =>
        _scrollInertiaX.IsActive || _scrollInertiaY.IsActive
        || (_session?.IsScrollAnimating ?? false)
        || _session?.ActiveStroke != null;

    private void OnFrame()
    {
        _recognizer?.Tick(Now());

        var s = _session;
        if (s is null) return;

        // 用真实帧间隔推进动画：60Hz / 120Hz 屏、掉帧时速度都保持一致
        double now = Now();
        double deltaMs = Math.Clamp(now - _lastFrameMs, 1.0, 64.0);
        _lastFrameMs = now;

        bool moved = false;

        if (s.IsScrollAnimating && s.StepScrollAnimation(deltaMs)) moved = true;

        if (_scrollInertiaX.IsActive || _scrollInertiaY.IsActive)
        {
            float dx = _scrollInertiaX.IsActive ? _scrollInertiaX.Step(deltaMs / 1000.0) : 0;
            float dy = _scrollInertiaY.IsActive ? _scrollInertiaY.Step(deltaMs / 1000.0) : 0;
            if (MathF.Abs(dx) > 0.01f || MathF.Abs(dy) > 0.01f)
            {
                s.PanBy(new Vector(dx, dy), Bounds.Size);
                moved = true;
            }
        }

        if (moved) InvalidateVisual();
    }

    #endregion

    #region 视图命令

    public float Zoom => _session?.Zoom ?? 1f;

    public void ZoomIn() => ChangeZoom(1.2f);

    public void ZoomOut() => ChangeZoom(1 / 1.2f);

    private void ChangeZoom(float factor)
    {
        if (_session is null) return;

        _userZoomed = true;
        _session.SetZoom(_session.Zoom * factor, new Point(Bounds.Width / 2, Bounds.Height / 2), Bounds.Size);
        InvalidateVisual();
        ZoomChanged?.Invoke();
    }

    /// <summary>适合页宽（Word 里叫"页宽"）。连续滚动下按宽度适配才不会被裁掉两侧。</summary>
    public void FitPage()
    {
        if (_session is null) return;

        _userZoomed = false;
        _session.FitToViewport(Bounds.Size);
        InvalidateVisual();
        ZoomChanged?.Invoke();
    }

    /// <summary>滚到指定页（供翻页按钮 / 多指横滑调用）。</summary>
    public void ScrollToPage(int pageIndex, bool animate = true)
    {
        if (_session is null) return;
        _session.GoToPage(pageIndex, animate);
        if (animate) ScheduleFrame();
        InvalidateVisual();
    }

    /// <summary>强制重绘（主题切换等）。</summary>
    public void ReloadPage()
    {
        lock (_layerLock)
        {
            foreach (var layer in _inkLayers.Values) layer.Invalidate();
        }

        InvalidateVisual();
    }

    public void PrefetchText(int pageIndex) => EnsureTextRects(pageIndex);

    #endregion

    #region 生命周期

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;

        if (_session != null)
        {
            _session.SetViewport(Bounds.Size);
            _session.FitToViewport(Bounds.Size);
            EnsureVisibleText();
        }

        ScheduleFrame();
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (_session is null) return;

        _session.SetViewport(Bounds.Size);
        if (!_userZoomed) _session.FitToViewport(Bounds.Size);

        EnsureVisibleText();
        InvalidateVisual();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == AnnotationModeProperty && _recognizer != null)
            _recognizer.AnnotationMode = change.GetNewValue<bool>();

        if (change.Property == PageNumberProperty && _session != null)
        {
            // 页码输入 / 上一页 / 下一页：平滑滚到该页顶边。
            // ViewModel 的 setter 已经发起过滚动（同一帧内 CurrentPage 已同步），
            // 这里只在"视图与会话不一致"时补一次，避免重复启动动画。
            int target = change.GetNewValue<int>() - 1;
            if (target != _session.CurrentPage)
                _session.GoToPage(target, animate: true);

            ScheduleFrame();
            InvalidateVisual();
        }

        if (change.Property == ReaderBackgroundProperty
            || change.Property == PageChromeProperty
            || change.Property == IsNightModeProperty
            || change.Property == CurrentToolProperty
            || change.Property == EraserSizeProperty)
        {
            InvalidateVisual();
        }

        if (change.Property == HighlighterTextMaskProperty || change.Property == HighlighterBlendProperty)
        {
            lock (_layerLock)
            {
                foreach (var layer in _inkLayers.Values) layer.Invalidate();
            }

            InvalidateVisual();
        }
    }

    /// <summary>为可见页（含预取余量）准备文字行矩形。</summary>
    private void EnsureVisibleText()
    {
        if (_session is null) return;
        var (first, last) = _session.GetVisiblePageRange(PrefetchBuffer);
        for (int i = first; i <= last; i++) EnsureTextRects(i);
    }

    /// <summary>后台预取文字行矩形（荧光笔"仅文字下方"遮罩用），不阻塞首帧。</summary>
    private void EnsureTextRects(int pageIndex)
    {
        if (pageIndex < 0) return;
        if (_textRectsCache.ContainsKey(pageIndex)) return;
        _textRectsCache[pageIndex] = Array.Empty<SKRect>();

        var backend = _session?.Backend;
        if (backend is null) return;

        int captured = pageIndex;
        _ = Task.Run(() =>
        {
            try
            {
                var rects = backend.GetTextLineRects(captured);
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    _textRectsCache[captured] = rects;
                    InvalidateVisual();
                });
            }
            catch
            {
                // 无文字层：保持空集合
            }
        });
    }

    #endregion

    #region 渲染

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (_session is null) return;

        context.Custom(new PageDrawOp(new Rect(Bounds.Size), BuildSnapshot()));
    }

    private PageSnapshot BuildSnapshot()
    {
        var s = _session!;
        float scaling = (float)(TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0);

        var (first, last) = s.GetVisiblePageRange(PrefetchBuffer);
        var pages = new List<PageDrawInfo>(Math.Max(1, last - first + 1));

        lock (_layerLock)
        {
            for (int i = first; i <= last; i++)
            {
                if (!_inkLayers.TryGetValue(i, out var layer))
                {
                    layer = new InkLayerCache();
                    _inkLayers[i] = layer;
                }

                var pageInk = s.Ink.Page(i);
                pages.Add(new PageDrawInfo(
                    Index: i,
                    ScreenRect: s.GetPageScreenRect(i),
                    SizePt: s.GetPageSize(i),
                    Strokes: pageInk.Strokes,
                    TextRects: _textRectsCache.TryGetValue(i, out var tr) ? tr : Array.Empty<SKRect>(),
                    Layer: layer));
            }
        }

        // 裁剪：只保留"可见范围 ± 2 页"的墨迹层，整卷滚动时内存不会线性上涨
        PruneLayers(first - 2, last + 2);

        return new PageSnapshot(
            Session: s,
            Zoom: s.Zoom,
            Pan: s.Pan,
            Scaling: scaling,
            Pages: pages,
            ActivePageIndex: s.ActivePageIndex,
            ActiveStroke: s.ActiveStroke,
            Background: ReaderBackground,
            PageColor: PageChrome,
            Night: IsNightMode,
            Tool: CurrentTool,
            EraserRadius: EraserSize / 2,
            PenColor: PenColor,
            PenWidth: PenWidth,
            HighlighterColor: HighlighterColor,
            HighlighterWidth: HighlighterWidth,
            Cursor: _cursor);
    }

    /// <summary>
    /// 释放离可见范围太远的墨迹层。
    /// 被裁剪的层即使渲染线程仍在用，也只是白建一次位图（SKBitmap 有终结器兜底），不会崩。
    /// </summary>
    private void PruneLayers(int keepFrom, int keepTo)
    {
        List<(int Index, InkLayerCache Layer)>? dead = null;

        lock (_layerLock)
        {
            if (_inkLayers.Count <= MaxInkLayers) return;

            foreach (var kv in _inkLayers)
            {
                if (kv.Key >= keepFrom && kv.Key <= keepTo) continue;
                (dead ??= new()).Add((kv.Key, kv.Value));
                if (_inkLayers.Count - (dead.Count) <= MaxInkLayers) break;
            }

            if (dead is null) return;
            foreach (var (index, _) in dead) _inkLayers.Remove(index);
        }

        foreach (var (_, layer) in dead) layer.Dispose();
    }

    /// <summary>一页的绘制信息（屏幕矩形 + 该页墨迹）。</summary>
    private sealed record PageDrawInfo(
        int Index,
        SKRect ScreenRect,
        SKSize SizePt,
        IReadOnlyList<InkStroke> Strokes,
        IReadOnlyList<SKRect> TextRects,
        InkLayerCache Layer);

    /// <summary>一帧所需的全部只读状态（不含可变控件状态，可安全跨线程读）。</summary>
    private sealed record PageSnapshot(
        DocumentSession Session,
        float Zoom,
        Vector Pan,
        float Scaling,
        IReadOnlyList<PageDrawInfo> Pages,
        int ActivePageIndex,
        InkStroke? ActiveStroke,
        Color Background,
        Color PageColor,
        bool Night,
        InkTool Tool,
        double EraserRadius,
        uint PenColor,
        double PenWidth,
        uint HighlighterColor,
        double HighlighterWidth,
        Point? Cursor);

    /// <summary>
    /// 自定义绘制指令：在渲染线程拿到 SKCanvas 直接画。
    /// </summary>
    private sealed class PageDrawOp : ICustomDrawOperation
    {
        private static SKColorFilter? _nightFilter;

        private readonly PageSnapshot _s;
        private readonly int _hash;

        public PageDrawOp(Rect bounds, PageSnapshot snapshot)
        {
            _s = snapshot;
            Bounds = bounds;

            int h = HashCode.Combine(snapshot.Zoom, snapshot.Pan, snapshot.Pages.Count,
                snapshot.ActiveStroke?.Points.Count ?? -1, snapshot.Background, snapshot.PageColor, snapshot.Night);

            foreach (var p in snapshot.Pages)
            {
                h = HashCode.Combine(h, p.Index, p.Strokes.Count, p.ScreenRect.Top, p.ScreenRect.Left);
            }

            h = HashCode.Combine(h, snapshot.Cursor, snapshot.Tool);
            _hash = h;
        }

        public Rect Bounds { get; }

        public bool HitTest(Point p) => Bounds.Contains(p);

        public bool Equals(ICustomDrawOperation? other)
            => other is PageDrawOp o && o._hash == _hash && o.Bounds == Bounds;

        public void Dispose()
        {
        }

        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature(typeof(ISkiaSharpApiLeaseFeature)) is not ISkiaSharpApiLeaseFeature feature)
                return;

            using var lease = feature.Lease();
            var canvas = lease.SkCanvas;

            // 【关键】不要在这里再乘一次 RenderScaling。
            // Avalonia 交给 ICustomDrawOperation 的 SkCanvas 已经预置了 DPI 矩阵
            // （实测 144 DPI 屏上 canvas.TotalMatrix.ScaleX == 1.5），绘制坐标本来就是 DIP。
            // 早期版本额外调了 canvas.Scale(scaling)，于是纸面与墨迹被放大 1.5 倍，
            // 而指针坐标仍是 DIP —— 表现为"页面偏右被裁切"和"笔迹与落笔点有偏差"。
            // 需要高分辨率位图的地方（PDF 光栅位图、墨迹层）各自按 _s.Scaling 生成，与此无关。
            canvas.Save();

            float w = (float)Bounds.Width;
            float h = (float)Bounds.Height;

            // ① 阅读背景（护眼配色）——连续滚动时页面之间露出的就是它
            using (var bg = new SKPaint { Color = ToSk(_s.Background) })
                canvas.DrawRect(new SKRect(0, 0, w, h), bg);

            // ② 逐页绘制：可见页 + 预取页，页外部分由 ClipRect 裁掉
            foreach (var page in _s.Pages)
            {
                var rect = page.ScreenRect;
                if (rect.Bottom < -4 || rect.Top > h + 4) continue;
                if (rect.Width < 2 || rect.Height < 2) continue;

                DrawPaper(canvas, rect);
                DrawContent(canvas, page, rect);
                DrawInk(canvas, page, rect);
            }

            // ③ 笔尖大小指示圈（触屏没有系统光标，必须自绘反馈）
            DrawToolCursor(canvas, w, h);

            canvas.Restore();
        }

        /// <summary>纸张：投影 + 纸面。让每页"浮"在背景上，连续滚动时有明确分页感。</summary>
        private void DrawPaper(SKCanvas canvas, SKRect rect)
        {
            using (var shadow = new SKPaint
                   {
                       Color = new SKColor(0, 0, 0, 34),
                       IsAntialias = true,
                       ImageFilter = SKImageFilter.CreateBlur(9f, 9f),
                   })
            {
                canvas.DrawRoundRect(
                    new SKRect(rect.Left + 2, rect.Top + 5, rect.Right + 2, rect.Bottom + 6),
                    3, 3, shadow);
            }

            using var paper = new SKPaint { Color = ToSk(_s.PageColor), IsAntialias = true };
            canvas.DrawRect(rect, paper);
        }

        private void DrawContent(SKCanvas canvas, PageDrawInfo page, SKRect rect)
        {
            float q = PageBitmapCache.QuantizeScale(_s.Zoom * Math.Max(_s.Scaling, 0.5f));
            var cache = _s.Session.Cache;
            var bitmap = cache.TryGet(page.Index, q) ?? cache.TryGetClosest(page.Index, q);

            canvas.Save();
            canvas.ClipRect(rect);

            if (bitmap is not { IsEmpty: false })
            {
                DrawSkeleton(canvas, rect);
                canvas.Restore();
                return;
            }

            using var img = SKImage.FromBitmap(bitmap);
            using var paint = new SKPaint
            {
                IsAntialias = true,
                // 缩小时用高质量（文字不糊），放大时用中等（避免过度锐化产生振铃）
                FilterQuality = _s.Zoom < 1f ? SKFilterQuality.High : SKFilterQuality.Medium,
            };

            if (_s.Night) paint.ColorFilter = NightFilter;

            canvas.DrawImage(img, rect, paint);
            canvas.Restore();
        }

        private void DrawInk(SKCanvas canvas, PageDrawInfo page, SKRect rect)
        {
            var renderer = _s.Session.Renderer;

            canvas.Save();
            canvas.ClipRect(rect);

            // ④ 已提交笔画：烘焙成离屏位图（每页一张），只在必要时重建
            var key = new LayerKey(
                page.Index,
                _s.Zoom,
                renderer.Version,
                page.TextRects.Count,
                page.Strokes.Count);

            page.Layer.Ensure(key, page.SizePt, page.Strokes, page.TextRects, renderer, Math.Max(_s.Scaling, 0.5f));

            if (page.Layer.Layer is { } layer)
            {
                using var layerImage = SKImage.FromBitmap(layer);
                canvas.DrawImage(layerImage, rect, new SKPaint { FilterQuality = SKFilterQuality.Medium });
            }

            // ⑤ 正在书写的那一笔：直接画在它所属的页上，保证"落笔即见"
            if (_s.ActiveStroke is { } active && _s.ActivePageIndex == page.Index)
            {
                canvas.Save();
                canvas.Translate(rect.Left, rect.Top);
                canvas.Scale(_s.Zoom);
                renderer.Draw(canvas, new[] { active }, page.TextRects);
                canvas.Restore();
            }

            canvas.Restore();
        }

        /// <summary>跟随手指的笔尖尺寸尺（比固定在角落更符合"我在写哪里"的直觉）。</summary>
        private void DrawToolCursor(SKCanvas canvas, float w, float h)
        {
            if (_s.Tool is not (InkTool.Pen or InkTool.Highlighter or InkTool.Eraser)) return;

            double size = _s.Tool switch
            {
                InkTool.Eraser => _s.EraserRadius * 2,
                InkTool.Highlighter => _s.HighlighterWidth,
                _ => _s.PenWidth,
            };

            float diameter = (float)Math.Clamp(size * _s.Zoom, 3, 60);
            if (diameter < 4) return;

            var color = _s.Tool == InkTool.Eraser
                ? new SKColor(120, 120, 128)
                : ToSk(ColorUtil.ToColor(_s.Tool == InkTool.Highlighter ? _s.HighlighterColor : _s.PenColor));

            var center = _s.Cursor is { } c
                ? new SKPoint((float)c.X, (float)c.Y)
                : new SKPoint(w * 0.5f, h * 0.5f);

            using var fill = new SKPaint { Color = color.WithAlpha(38), IsAntialias = true };
            using var ring = new SKPaint
            {
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 1.4f,
                Color = color.WithAlpha(190),
                IsAntialias = true,
            };

            canvas.DrawCircle(center, diameter / 2 + 1.5f, fill);
            canvas.DrawCircle(center, diameter / 2 + 1.5f, ring);
        }

        /// <summary>夜间模式：反相 + 保留少量亮度，把白纸变深灰、黑字变浅灰。</summary>
        private static SKColorFilter NightFilter => _nightFilter ??= SKColorFilter.CreateColorMatrix(new[]
        {
            -0.70f, 0, 0, 0, 0.90f,
            0, -0.70f, 0, 0, 0.90f,
            0, 0, -0.70f, 0, 0.90f,
            0, 0, 0, 1, 0,
        });

        private static SKColor ToSk(Color c) => new(c.R, c.G, c.B, c.A);

        /// <summary>位图未就绪时的骨架占位：几行灰条，比转圈动画更不打扰阅读。</summary>
        private static void DrawSkeleton(SKCanvas canvas, SKRect rect)
        {
            using var paint = new SKPaint { Color = new SKColor(0, 0, 0, 12), IsAntialias = true };

            float y = rect.Top + 70;
            float left = rect.Left + 58;
            float right = rect.Right - 58;
            if (right <= left) return;

            var rnd = new Random(7);

            while (y < rect.Bottom - 70)
            {
                float width = left + (right - left) * (float)(0.5 + rnd.NextDouble() * 0.5);
                canvas.DrawRoundRect(new SKRect(left, y, width, y + 7), 3.5f, 3.5f, paint);
                y += 24;
            }
        }
    }

    #endregion
}
