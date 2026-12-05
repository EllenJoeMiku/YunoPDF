using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Controls.Shapes;
using YunoPDF.Localization;
using YunoPDF.Models;
using YunoPDF.Services;
using YunoPDF.ViewModels;

namespace YunoPDF.Views;

/// <summary>
/// 性能档位弹层。三档：自动（按硬件判定）/ 完整效果 / 流畅优先。
/// 选中即生效（不要求重启）并写入 settings.json。
/// </summary>
public partial class PerformanceWindow : Window
{
    private readonly MainViewModel _vm;

    public PerformanceWindow()
    {
        InitializeComponent();
        _vm = null!;
    }

    public PerformanceWindow(MainViewModel vm)
    {
        InitializeComponent();
        _vm = vm;

        BuildOptions();
        RefreshStatus();

        Loc.Changed += OnLanguageChanged;
        CloseButton.Click += (_, _) => Close();
        DoneButton.Click += (_, _) => Close();
        PopupChrome.Attach(this);
    }

    private void OnLanguageChanged()
    {
        BuildOptions();
        RefreshStatus();
    }

    private void BuildOptions()
    {
        ProfilePanel.Children.Clear();

        AddOption(PerfProfile.Auto, Loc.T("perf.auto"), Loc.T("perf.autoDesc"));
        AddOption(PerfProfile.Full, Loc.T("perf.full"), Loc.T("perf.fullDesc"));
        AddOption(PerfProfile.Lite, Loc.T("perf.lite"), Loc.T("perf.liteDesc"));
    }

    private void AddOption(PerfProfile profile, string label, string description)
    {
        bool active = PerfPolicy.Requested == profile;

        var title = new TextBlock
        {
            Text = label,
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (active)
        {
            title.Foreground = ResBrush("AccentBrush", Brushes.DodgerBlue);
            title.FontWeight = FontWeight.SemiBold;
        }

        var desc = new TextBlock
        {
            Text = description,
            FontSize = 11.5,
            Opacity = 0.58,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 0),
        };

        var check = new TextBlock
        {
            Text = "\uE73E",
            FontFamily = ResFont("IconFont"),
            FontSize = 13,
            Opacity = 0.9,
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = active,
        };

        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Children = { new StackPanel { Spacing = 0, Children = { title, desc } }, check },
        };
        Grid.SetColumn(check, 1);

        var button = new Button
        {
            Classes = { "key" },
            Content = row,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            MinHeight = 56,
            Padding = new Thickness(16, 10),
            CornerRadius = new CornerRadius(12),
        };
        if (active) button.Classes.Add("primary");

        button.Click += (_, _) =>
        {
            _vm.Performance = profile;
            BuildOptions();
            RefreshStatus();
        };

        ProfilePanel.Children.Add(button);
    }

    /// <summary>底部两行小字：硬件探测结果 + 当前实际生效的档位。</summary>
    private void RefreshStatus()
    {
        string effective = PerfPolicy.Effective == PerfProfile.Lite ? Loc.T("perf.lite") : Loc.T("perf.full");
        string hw = PerfPolicy.AutoReason;

        HardwareText.Text = hw.Length > 0
            ? Loc.F("perf.detected", hw)
            : Loc.T("perf.detecting");

        EffectiveText.Text = Loc.F("perf.effective", effective);
    }

    private IBrush ResBrush(string key, IBrush fallback)
        => this.FindResource(key) as IBrush ?? fallback;

    private FontFamily ResFont(string key)
        => this.FindResource(key) as FontFamily ?? FontFamily.Default;
}