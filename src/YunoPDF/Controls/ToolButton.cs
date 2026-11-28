using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace YunoPDF.Controls;

/// <summary>
/// 工具栏按钮：图标在上、文字说明在下（"水性笔 / 荧光笔 / 橡皮"字样的实现）。
///
/// 为什么自定义：
///  • "点图标 → 切换工具"、"再点一次同一工具 → 弹出该工具的参数弹层"，
///    这个两段式交互需要按钮自己能区分"第一次点"与"重复点"，因此把 <see cref="Repeated"/> 事件挂在控件上；
///  • 触屏没有可靠的 hover，<see cref="ToolButton"/> 用 <see cref="IsActive"/> 表达选中态；
///  • 统一 44×44 最小热区与按压反馈。
/// </summary>
public class ToolButton : Button
{
    public static readonly StyledProperty<string> GlyphProperty =
        AvaloniaProperty.Register<ToolButton, string>(nameof(Glyph), string.Empty);

    public static readonly StyledProperty<string> CaptionProperty =
        AvaloniaProperty.Register<ToolButton, string>(nameof(Caption), string.Empty);

    /// <summary>
    /// 矢量图标（可选）。给"手掌"这类字体里没有合适字形的按钮用。
    /// 与 <see cref="Glyph"/> 二选一：填了这个就不再画字体图标。
    /// </summary>
    public static readonly StyledProperty<Geometry?> IconDataProperty =
        AvaloniaProperty.Register<ToolButton, Geometry?>(nameof(IconData));

    public static readonly StyledProperty<bool> IsActiveProperty =
        AvaloniaProperty.Register<ToolButton, bool>(nameof(IsActive));

    /// <summary>同一按钮在"已是当前工具"时再次被点击。</summary>
    public event EventHandler? Repeated;

    static ToolButton()
    {
        IsActiveProperty.Changed.AddClassHandler<ToolButton>((b, e) =>
            b.PseudoClasses.Set(":active", e.GetNewValue<bool>()));
        AffectsMeasure<ToolButton>(GlyphProperty, CaptionProperty, IconDataProperty);
    }

    public ToolButton()
    {
        AddHandler(PointerPressedEvent, OnPreviewPressed, RoutingStrategies.Tunnel);
    }

    public string Glyph
    {
        get => GetValue(GlyphProperty);
        set => SetValue(GlyphProperty, value);
    }

    /// <summary>矢量图标路径数据（24×24 坐标系，按等比缩放绘制）。</summary>
    public Geometry? IconData
    {
        get => GetValue(IconDataProperty);
        set => SetValue(IconDataProperty, value);
    }

    /// <summary>图标下方的功能文字。</summary>
    public string Caption
    {
        get => GetValue(CaptionProperty);
        set => SetValue(CaptionProperty, value);
    }

    public bool IsActive
    {
        get => GetValue(IsActiveProperty);
        set => SetValue(IsActiveProperty, value);
    }

    private bool _pressedWhenActive;

    private void OnPreviewPressed(object? sender, PointerPressedEventArgs e)
    {
        // 记录"按下时是否已选中"，在 Click 时判断这是不是一次"重复点击"
        _pressedWhenActive = IsActive;
    }

    protected override void OnClick()
    {
        base.OnClick();
        if (_pressedWhenActive)
            Repeated?.Invoke(this, EventArgs.Empty);
    }
}