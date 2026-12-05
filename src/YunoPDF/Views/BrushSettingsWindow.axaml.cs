using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Path = Avalonia.Controls.Shapes.Path;
using Avalonia.Media.Immutable;
using YunoPDF.Models;
using YunoPDF.Services;
using YunoPDF.ViewModels;

namespace YunoPDF.Views;

/// <summary>
/// 笔刷参数弹层（"选中水性笔后再点一次水性笔"弹出）。
///
/// 交互设计：
///  • 顶部实时预览：在示例文字上直接画出当前参数的笔迹，所见即所得；
///  • 色板：8 个预设 + 自选（无第三方取色器，用 Avalonia 自带 ColorPicker 会拖入额外包，
///    这里用预设色板 + 系统取色按钮的折衷方案，保证零额外依赖）；
///  • 粗细：Slider 0.5–20pt，实时预览圆点大小；
///  • 荧光笔额外提供：不透明度、混合模式、仅文字下方开关。
/// </summary>
public partial class BrushSettingsWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly InkTool _tool;

    /// <summary>水性笔色板（高对比、印刷友好）。</summary>
    private static readonly uint[] PenPalette =
    {
        0xFF1E1E22, 0xFFE5484D, 0xFFF2994A, 0xFFF2C94C,
        0xFF27AE60, 0xFF1E88E5, 0xFF7B61FF, 0xFFD63384,
    };

    /// <summary>荧光笔色板（浅、高亮、正片叠底后仍可读）。</summary>
    private static readonly uint[] HighlighterPalette =
    {
        0xFFFFD54F, 0xFFFFF176, 0xFFA5D6A7, 0xFF80DEEA,
        0xFF90CAF9, 0xFFCE93D8, 0xFFFFAB91, 0xFFFFF59D,
    };

    public BrushSettingsWindow()
    {
        InitializeComponent();
        _vm = null!;
        _tool = InkTool.Pen;
    }

    public BrushSettingsWindow(MainViewModel vm, InkTool tool)
    {
        InitializeComponent();
        _vm = vm;
        _tool = tool;

        bool isHighlighter = tool == InkTool.Highlighter;

        TitleGlyph.Text = isHighlighter ? "\uE7E6" : "\uE76D";
        TitleText.Text = isHighlighter ? "荧光笔设置" : "水性笔设置";
        HighlighterSection.IsVisible = isHighlighter;

        BuildSwatches(isHighlighter ? HighlighterPalette : PenPalette);

        if (isHighlighter)
        {
            WidthSlider.Minimum = 4;
            WidthSlider.Maximum = 40;
            WidthSlider.Value = vm.HighlighterWidth;
            OpacitySlider.Value = vm.HighlighterOpacity;

            BlendMultiply.IsChecked = vm.HighlighterBlend == "Multiply";
            BlendOverlay.IsChecked = vm.HighlighterBlend == "Overlay";
            BlendNormal.IsChecked = vm.HighlighterBlend == "Normal";
            TextMaskCheck.IsChecked = vm.HighlighterTextMask;
        }
        else
        {
            WidthSlider.Value = vm.PenWidth;
        }

        WireEvents();
        UpdatePreview();
        PopupChrome.Attach(this);
    }

    private void WireEvents()
    {
        CloseButton.Click += (_, _) => Close();
        DoneButton.Click += (_, _) => Close();

        WidthSlider.PropertyChanged += (_, e) =>
        {
            if (e.Property != Slider.ValueProperty) return;
            if (_tool == InkTool.Highlighter) _vm.HighlighterWidth = WidthSlider.Value;
            else _vm.PenWidth = WidthSlider.Value;
            UpdatePreview();
        };

        OpacitySlider.PropertyChanged += (_, e) =>
        {
            if (e.Property != Slider.ValueProperty) return;
            _vm.HighlighterOpacity = OpacitySlider.Value;
            UpdatePreview();
        };

        WidthFine.Click += (_, _) => WidthSlider.Value = _tool == InkTool.Highlighter ? 6 : 0.5;
        WidthNormal.Click += (_, _) => WidthSlider.Value = _tool == InkTool.Highlighter ? 14 : 2;
        WidthBold.Click += (_, _) => WidthSlider.Value = _tool == InkTool.Highlighter ? 24 : 5;
        WidthHeavy.Click += (_, _) => WidthSlider.Value = _tool == InkTool.Highlighter ? 34 : 12;

        BlendMultiply.IsCheckedChanged += (_, _) => { if (BlendMultiply.IsChecked == true) { _vm.HighlighterBlend = "Multiply"; UpdatePreview(); } };
        BlendOverlay.IsCheckedChanged += (_, _) => { if (BlendOverlay.IsChecked == true) { _vm.HighlighterBlend = "Overlay"; UpdatePreview(); } };
        BlendNormal.IsCheckedChanged += (_, _) => { if (BlendNormal.IsChecked == true) { _vm.HighlighterBlend = "Normal"; UpdatePreview(); } };

        TextMaskCheck.IsCheckedChanged += (_, _) =>
        {
            _vm.HighlighterTextMask = TextMaskCheck.IsChecked == true;
            UpdatePreview();
        };
    }

    private void BuildSwatches(uint[] palette)
    {
        uint current = _tool == InkTool.Highlighter ? _vm.HighlighterColor : _vm.PenColor;

        foreach (var argb in palette)
        {
            var fill = new ImmutableSolidColorBrush(ColorUtil.ToColor(argb));
            var check = new TextBlock
            {
                Text = "\uE73E",
                FontFamily = (FontFamily)this.FindResource("IconFont")!,
                FontSize = 15,
                Foreground = new ImmutableSolidColorBrush(ColorUtil.ContrastForeground(argb)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsVisible = current == argb,
            };

            var button = new Button
            {
                Classes = { "swatch" },
                Background = fill,
                Content = check,
                Margin = new Thickness(0, 0, 6, 6),
                Tag = argb,
            };

            ToolTip.SetTip(button, ColorUtil.ToHex(argb));
            button.Click += (_, _) => SelectColor(argb, palette);
            SwatchPanel.Children.Add(button);
        }
    }

    private void SelectColor(uint argb, uint[] palette)
    {
        if (_tool == InkTool.Highlighter) _vm.HighlighterColor = argb;
        else _vm.PenColor = argb;

        // 刷新勾选状态
        foreach (var child in SwatchPanel.Children)
        {
            if (child is not Button b || b.Tag is not uint tag) continue;
            if (b.Content is TextBlock tb)
                tb.IsVisible = tag == argb;
        }

        UpdatePreview();
    }

    /// <summary>
    /// 实时预览：把示例文字当作"页面"，在 Canvas 上按当前笔参数画一道。
    /// 用 Canvas + Path（而非 Skia）是为了让弹层不依赖渲染线程，
    /// 视觉上与正文墨迹一致：同样的圆头、同样的透明度。
    /// </summary>
    private void UpdatePreview()
    {
        bool hl = _tool == InkTool.Highlighter;
        double width = hl ? _vm.HighlighterWidth : _vm.PenWidth;
        uint argb = hl ? _vm.HighlighterColor : _vm.PenColor;
        double opacity = hl ? _vm.HighlighterOpacity : 1.0;

        WidthLabel.Text = $"{width:0.#} pt";
        OpacityLabel.Text = $"{opacity * 100:0}%";

        PreviewCanvas.Children.Clear();

        var color = ColorUtil.ToColor(argb);
        var brush = new ImmutableSolidColorBrush(color, opacity);
        var line = new Path
        {
            Stroke = brush,
            StrokeThickness = Math.Max(width, 0.5),
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
            Opacity = hl ? 1.0 : 1.0,
            Data = Geometry.Parse("M 18,78 C 62,30 118,104 166,66 S 262,44 318,74"),
        };

        if (hl)
        {
            // 荧光笔正片叠底效果：Canvas 无混合模式，用"低透明度 + 高饱和"近似
            line.Opacity = 0.9;
        }

        PreviewCanvas.Children.Add(line);

        // 笔尖大小指示圆
        double diameter = Math.Clamp(width * 2.2, 8, 56);
        PreviewCanvas.Children.Add(new Ellipse
        {
            Width = diameter,
            Height = diameter,
            Stroke = new ImmutableSolidColorBrush(color, 0.9),
            StrokeThickness = 1.5,
            Fill = new ImmutableSolidColorBrush(color, 0.20),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
        });
    }
}