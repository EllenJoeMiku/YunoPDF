using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using YunoPDF.Services;
using YunoPDF.ViewModels;

namespace YunoPDF.Views;

/// <summary>
/// 橡皮设置弹层（"选中橡皮后再点一次橡皮"弹出）。
///
/// 两块内容：
///  • 五级粗细：触屏上拖 Slider 找手感很费劲，做成五档预设，点一下即切换，热区 56px；
///  • 清除本页：一根"滑动以清除该页笔迹"的滑块，必须拖到最右端（值 = 100）才触发，
///    刻意的长行程 + 需要拖到底，是为了避免手滑误删整页批注。
/// </summary>
public partial class EraserSettingsWindow : Window
{
    private readonly MainViewModel _vm;

    /// <summary>五档橡皮直径（DIP）。6–60 是 EraserSize 的合法区间。</summary>
    private static readonly double[] Levels = { 8, 14, 22, 32, 48 };

    /// <summary>拖到末端才算"确认清除"，低于该值一律不触发。</summary>
    private const double ClearThreshold = 98;

    private bool _cleared;

    public EraserSettingsWindow()
    {
        InitializeComponent();
        _vm = null!;
    }

    public EraserSettingsWindow(MainViewModel vm)
    {
        InitializeComponent();
        _vm = vm;

        BuildLevels();
        WireEvents();
        UpdatePreview();
        PopupChrome.Attach(this);
    }

    private void BuildLevels()
    {
        for (int i = 0; i < Levels.Length; i++)
        {
            double size = Levels[i];

            // 用一个圆点直观表示该档的直径，下面附档位序号
            var dot = new Ellipse
            {
                Width = Math.Clamp(size * 0.55, 6, 26),
                Height = Math.Clamp(size * 0.55, 6, 26),
                Stroke = new ImmutableSolidColorBrush(Color.FromArgb(200, 90, 90, 100)),
                StrokeThickness = 1.4,
                HorizontalAlignment = HorizontalAlignment.Center,
            };

            var stack = new StackPanel
            {
                Spacing = 4,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    dot,
                    new TextBlock
                    {
                        Text = (i + 1).ToString(),
                        FontSize = 11.5,
                        Opacity = 0.6,
                        HorizontalAlignment = HorizontalAlignment.Center,
                    },
                },
            };

            var button = new Button
            {
                Classes = { "key" },
                Content = stack,
                Margin = new Thickness(2, 0),
                MinHeight = 56,
                Tag = size,
            };

            ToolTip.SetTip(button, $"{size:0} DIP");
            button.Click += (_, _) =>
            {
                _vm.EraserSize = size;
                UpdatePreview();
            };

            LevelPanel.Children.Add(button);
        }
    }

    private void WireEvents()
    {
        CloseButton.Click += (_, _) => Close();
        DoneButton.Click += (_, _) => Close();

        ClearSlider.PropertyChanged += (_, e) =>
        {
            if (e.Property != Slider.ValueProperty) return;

            // 实时给出"还差多少"的反馈，让用户知道要拖到底
            double v = ClearSlider.Value;
            if (_cleared) return;

            if (v < ClearThreshold)
            {
                ClearHint.Text = v <= 1
                    ? "滑动以清除该页笔迹"
                    : $"继续拖到底… {v:0}%";
                ClearHint.Opacity = v <= 1 ? 0.55 : 0.85;
                return;
            }

            // 拖到底：清除当前页所有笔迹（可撤销）
            _cleared = true;
            _vm.Session?.ClearPageInk();
            _vm.MarkInkDirty();
            _vm.SetStatusPublic("已清除本页笔迹（可撤销）");

            ClearHint.Text = "已清除本页笔迹";
            ClearHint.Opacity = 1.0;

            // 弹到 100 后立刻复位，避免用户下次打开弹层时滑块还停在末端
            ClearSlider.Value = 0;
            _cleared = false;
        };
    }

    /// <summary>预览：画一圈虚线示出当前橡皮直径，触屏上没有光标，必须靠它判断手感。</summary>
    private void UpdatePreview()
    {
        double size = _vm.EraserSize;
        SizeLabel.Text = $"{size:0} DIP";

        PreviewCanvas.Children.Clear();

        double d = Math.Clamp(size * 2.0, 16, 96);
        var ring = new Ellipse
        {
            Width = d,
            Height = d,
            Stroke = new ImmutableSolidColorBrush(Color.FromArgb(190, 120, 120, 132)),
            StrokeThickness = 1.6,
            StrokeDashArray = new AvaloniaList<double> { 3, 3 },
            Fill = new ImmutableSolidColorBrush(Color.FromArgb(26, 120, 120, 132)),
        };

        Canvas.SetLeft(ring, (420 - 40 - d) / 2);
        Canvas.SetTop(ring, (128 - d) / 2);
        PreviewCanvas.Children.Add(ring);

        // 高亮当前档位对应的按钮
        foreach (var child in LevelPanel.Children)
        {
            if (child is not Button b || b.Tag is not double tag) continue;
            b.Classes.Set("primary", Math.Abs(tag - size) < 0.5);
        }
    }
}
