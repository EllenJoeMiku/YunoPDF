using Avalonia.VisualTree;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using YunoPDF.Models;

namespace YunoPDF.Controls;

/// <summary>
/// 工具栏停靠宿主（触屏状态机 + 长按拖动）。
///
/// <para><b>为什么需要这个控件</b></para>
/// 停靠条参与主窗口布局：底部停靠时阅读区下边距 = 工具栏高度；
/// 侧边停靠时左右边距 = 工具栏宽度。这类"布局参与"用 Grid + Margin 表达最稳，
/// 拖动过程的跟手则用 RenderTransform（不触发重排，纯合成层动画）。
///
/// <para><b>状态机</b></para>
/// <code>
///  Locked ──(点锁定按钮)──▶ Free
///  Free   ──长按 720ms────▶ Dragging ──松手──▶ 吸附到最近边缘
///  Free   ──(点锁定按钮)──▶ Locked
/// </code>
///
/// <para><b>吸附判定</b></para>
/// 左右各 16% 宽度为侧边吸附区，其余为底部。中间区域大是有意的：
/// 触屏拖动容易偏，过窄的中间区会让用户"想放底部却吸到侧边"。
/// </summary>
public class DockBarHost : ContentControl
{
    /// <summary>当前停靠边（双向绑定）。</summary>
    public static readonly StyledProperty<DockEdge> EdgeProperty =
        AvaloniaProperty.Register<DockBarHost, DockEdge>(nameof(Edge), DockEdge.Bottom,
            defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    /// <summary>是否锁定（双向绑定）。</summary>
    public static readonly StyledProperty<bool> IsLockedProperty =
        AvaloniaProperty.Register<DockBarHost, bool>(nameof(IsLocked), true,
            defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    /// <summary>垂直排列（Edge = Left/Right 时为 true；由 Edge 推导，只读）。</summary>
    public static readonly DirectProperty<DockBarHost, bool> IsVerticalProperty =
        AvaloniaProperty.RegisterDirect<DockBarHost, bool>(nameof(IsVertical), o => o.IsVertical);

    /// <summary>拖动中（XAML 据此切换半透明 + 放大）。</summary>
    public static readonly DirectProperty<DockBarHost, bool> IsDraggingProperty =
        AvaloniaProperty.RegisterDirect<DockBarHost, bool>(nameof(IsDragging), o => o.IsDragging);

    /// <summary>拖动中的高亮落点。</summary>
    public static readonly DirectProperty<DockBarHost, DockEdge> PreviewEdgeProperty =
        AvaloniaProperty.RegisterDirect<DockBarHost, DockEdge>(nameof(PreviewEdge), o => o.PreviewEdge);

    /// <summary>长按触发（自由态的可拖动提示）。</summary>
    public static readonly RoutedEvent<RoutedEventArgs> DragArmingEvent =
        RoutedEvent.Register<DockBarHost, RoutedEventArgs>("DragArming", RoutingStrategies.Bubble);

    private bool _isVertical;
    private bool _isDragging;
    private DockEdge _previewEdge = DockEdge.Bottom;

    private Point _pressPoint;
    private DispatcherTimer? _longPressTimer;
    private bool _armed;
    private bool _suppressClick;

    /// <summary>
    /// 本控件是否自己捕获了指针。
    ///
    /// <para><b>为什么必须记这个标志</b></para>
    /// 停靠宿主是工具栏按钮的父级，而 Tunnel 阶段的事件是"父级先拿到"。
    /// 如果无条件执行 <c>e.Pointer.Capture(null)</c>，按钮（它在 Press 时捕获了指针）
    /// 会先收到 PointerCaptureLost，把自己的 _isPressed 状态清掉，
    /// 于是后续的 PointerReleased 不再算作一次有效点击 —— 表现为
    /// "工具栏里所有按钮都点不动"。所以只在确实由我们捕获时才释放。
    /// </summary>
    private bool _captured;

    public DockEdge Edge
    {
        get => GetValue(EdgeProperty);
        set => SetValue(EdgeProperty, value);
    }

    public bool IsLocked
    {
        get => GetValue(IsLockedProperty);
        set => SetValue(IsLockedProperty, value);
    }

    public bool IsVertical
    {
        get => _isVertical;
        private set => SetAndRaise(IsVerticalProperty, ref _isVertical, value);
    }

    public bool IsDragging
    {
        get => _isDragging;
        private set => SetAndRaise(IsDraggingProperty, ref _isDragging, value);
    }

    public DockEdge PreviewEdge
    {
        get => _previewEdge;
        private set => SetAndRaise(PreviewEdgeProperty, ref _previewEdge, value);
    }

    /// <summary>吸附完成：UI 已换边，供 ViewModel 持久化。</summary>
    public event Action<DockEdge>? Docked;

    public event EventHandler? DragArming;

    /// <summary>长按判定时长：720ms 是触屏上"明确意图"与"不误触"的常用平衡点。</summary>
    private const int LongPressMs = 720;

    /// <summary>侧边吸附区占屏幕宽度的比例（左右各 16%）。</summary>
    private const double EdgeZoneRatio = 0.16;

    static DockBarHost()
    {
        EdgeProperty.Changed.AddClassHandler<DockBarHost>((c, e) =>
            c.IsVertical = e.GetNewValue<DockEdge>() != DockEdge.Bottom);
    }

    public DockBarHost()
    {
        AddHandler(PointerPressedEvent, OnPressedTunnel, RoutingStrategies.Tunnel);
        AddHandler(PointerMovedEvent, OnMovedTunnel, RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, OnReleasedTunnel, RoutingStrategies.Tunnel);
        AddHandler(PointerCaptureLostEvent, OnCaptureLost, RoutingStrategies.Tunnel);
    }

    private void OnPressedTunnel(object? sender, PointerPressedEventArgs e)
    {
        _suppressClick = false;
        if (IsLocked) return;
        if (e.GetCurrentPoint(this).Properties.IsRightButtonPressed) return;

        // 只从"空白处"起拖：按在按钮上应正常点击按钮
        if (IsOnInteractive(e.Source as Visual)) return;

        _pressPoint = e.GetPosition(this);
        _armed = false;
        _captured = true;
        e.Pointer.Capture(this);

        _longPressTimer ??= new DispatcherTimer();
        _longPressTimer.Interval = TimeSpan.FromMilliseconds(LongPressMs);
        _longPressTimer.Tick -= OnLongPress;
        _longPressTimer.Tick += OnLongPress;
        _longPressTimer.Stop();
        _longPressTimer.Start();
    }

    private void OnLongPress(object? sender, EventArgs e)
    {
        _longPressTimer?.Stop();
        if (IsLocked) return;

        _armed = true;
        IsDragging = true;

        // 拖动反馈：轻微放大 + 半透明，让用户知道"抓住了"
        RenderTransform = new ScaleTransform(1.04, 1.04);
        RenderTransformOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative);
        Opacity = 0.94;

        DragArming?.Invoke(this, EventArgs.Empty);
        RaiseEvent(new RoutedEventArgs(DragArmingEvent));
    }

    private void OnMovedTunnel(object? sender, PointerEventArgs e)
    {
        if (!_armed) return;

        var pos = e.GetPosition(this);
        var delta = pos - _pressPoint;
        RenderTransform = new TranslateTransform(delta.X, delta.Y);

        PreviewEdge = ComputeTargetEdge(e.GetPosition(TopLevel.GetTopLevel(this) ?? (Visual)this));
    }

    private void OnReleasedTunnel(object? sender, PointerReleasedEventArgs e)
    {
        _longPressTimer?.Stop();

        // 只有我们自己捕获的指针才需要释放：否则会把按在按钮上的那根指针一并抢掉，
        // 按钮收不到完整的 press/release 组合，Click 就不会触发。
        if (_captured)
        {
            _captured = false;
            if (ReferenceEquals(e.Pointer.Captured, this))
                e.Pointer.Capture(null);
        }

        if (!_armed)
        {
            _suppressClick = false;
            return;
        }

        _armed = false;
        _suppressClick = true;
        IsDragging = false;
        Opacity = 1.0;
        RenderTransform = null;

        var edge = PreviewEdge;
        if (edge != Edge)
        {
            Edge = edge;
            Docked?.Invoke(edge);
        }
    }

    private void OnCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        _longPressTimer?.Stop();
        _captured = false;
        if (!_armed) return;

        _armed = false;
        IsDragging = false;
        Opacity = 1.0;
        RenderTransform = null;
    }

    /// <summary>拖动结束后的一次性点击抑制（避免松手瞬间误触按钮）。</summary>
    public bool ConsumeClickSuppression()
    {
        bool v = _suppressClick;
        _suppressClick = false;
        return v;
    }

    /// <summary>落点 → 吸附边：先判左右（主动移动意图），再判底部。</summary>
    private DockEdge ComputeTargetEdge(Point? point)
    {
        if (point is not { } p) return Edge;

        double width = TopLevel.GetTopLevel(this)?.ClientSize.Width ?? 0;
        if (width <= 0) return Edge;

        if (p.X <= width * EdgeZoneRatio) return DockEdge.Left;
        if (p.X >= width * (1 - EdgeZoneRatio)) return DockEdge.Right;
        return DockEdge.Bottom;
    }

    private static bool IsOnInteractive(Visual? visual)
    {
        var cur = visual;
        while (cur is not null)
        {
            if (cur is Button or ToggleButton or Slider or TextBox) return true;
            cur = cur.GetVisualParent();
        }

        return false;
    }
}

/// <summary>垂直工具栏的容器：侧边停靠时把水平排列转为竖排。
/// 用作类型锚点（XAML 里按 Orientation 绑定即可，无需自定义逻辑）。</summary>
public class DockBarStack : StackPanel
{
    public static readonly StyledProperty<bool> VerticalModeProperty =
        AvaloniaProperty.Register<DockBarStack, bool>(nameof(VerticalMode));

    public bool VerticalMode
    {
        get => GetValue(VerticalModeProperty);
        set => SetValue(VerticalModeProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == VerticalModeProperty)
            Orientation = change.GetNewValue<bool>()
                ? Avalonia.Layout.Orientation.Vertical
                : Avalonia.Layout.Orientation.Horizontal;
    }
}