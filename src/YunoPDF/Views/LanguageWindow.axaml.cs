using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Controls.Shapes;
using YunoPDF.Localization;
using YunoPDF.ViewModels;

namespace YunoPDF.Views;

/// <summary>
/// 语言选择弹层。第一行是"跟随系统"，其余是五门具体语言。
/// 选中即生效（不要求再点确定），并立即写入 settings.json。
/// </summary>
public partial class LanguageWindow : Window
{
    private readonly MainViewModel _vm;

    public LanguageWindow()
    {
        InitializeComponent();
        _vm = null!;
    }

    public LanguageWindow(MainViewModel vm)
    {
        InitializeComponent();
        _vm = vm;

        BuildOptions();

        CloseButton.Click += (_, _) => Close();
        DoneButton.Click += (_, _) => Close();
        PopupChrome.Attach(this);
    }

    private void BuildOptions()
    {
        LanguagePanel.Children.Clear();

        AddOption(AppLanguage.System, Loc.NameOf(AppLanguage.System), secondary: true);
        AddOption(AppLanguage.ZhHans, Loc.NameOf(AppLanguage.ZhHans));
        AddOption(AppLanguage.ZhHant, Loc.NameOf(AppLanguage.ZhHant));
        AddOption(AppLanguage.English, Loc.NameOf(AppLanguage.English));
        AddOption(AppLanguage.Japanese, Loc.NameOf(AppLanguage.Japanese));
        AddOption(AppLanguage.Korean, Loc.NameOf(AppLanguage.Korean));
    }

    private void AddOption(AppLanguage language, string label, bool secondary = false)
    {
        bool active = Loc.Requested == language;

        var text = new TextBlock
        {
            Text = label,
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (active)
        {
            text.Foreground = ResBrush("AccentBrush", Brushes.DodgerBlue);
            text.FontWeight = FontWeight.SemiBold;
        }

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
            Children = { text, check },
        };
        Grid.SetColumn(check, 1);

        var button = new Button
        {
            Classes = { "key" },
            Content = row,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            MinHeight = 52,
            Padding = new Thickness(16, 8),
            CornerRadius = new CornerRadius(12),
            Opacity = secondary && !active ? 0.85 : 1.0,
        };
        if (active)
        {
            button.Classes.Add("primary");
        }

        button.Click += (_, _) =>
        {
            _vm.Language = language;
            BuildOptions();
        };

        if (secondary)
        {
            // 加一条分隔，把"跟随系统"和具体语言区分开
            LanguagePanel.Children.Add(new Rectangle
            {
                Height = 1,
                Margin = new Thickness(6, 4),
                Fill = ResBrush("DividerBrush", Brushes.Gray),
                Opacity = 0.5,
            });
        }

        LanguagePanel.Children.Add(button);
    }

    /// <summary>
    /// 取主题画刷。<c>FindResource</c> 在键缺失时返回 <c>Avalonia.UnsetValueType</c>，
    /// 直接强转 <see cref="IBrush"/> 会抛 InvalidCastException（无头截图环境下就踩过），
    /// 所以这里统一判类型后再兜底。
    /// </summary>
    private IBrush ResBrush(string key, IBrush fallback)
        => this.FindResource(key) as IBrush ?? fallback;

    /// <summary>取字体资源，同样要防 UnsetValue。</summary>
    private FontFamily ResFont(string key)
        => this.FindResource(key) as FontFamily ?? FontFamily.Default;
}
