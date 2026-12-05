using Avalonia.Controls;
using YunoPDF.Localization;
using YunoPDF.Models;
using YunoPDF.Services;
using YunoPDF.ViewModels;

namespace YunoPDF.Views;

/// <summary>
/// "更多"菜单。用独立窗口而不是 Popup/Flyout：
/// Win32 上 Popup 在触屏点击时偶发"第一次点击被吞"，独立窗口行为更可预期。
/// </summary>
public partial class MoreMenuWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly MainWindow _owner;

    public MoreMenuWindow()
    {
        InitializeComponent();
        _vm = null!;
        _owner = null!;
    }

    public MoreMenuWindow(MainViewModel vm, MainWindow owner)
    {
        InitializeComponent();
        _vm = vm;
        _owner = owner;

        ClearPageButton.IsEnabled = vm.Session is not null;
        RefreshSummary();

        CloseButton.Click += (_, _) => Close();
        PopupChrome.Attach(this);

        SavePdfButton.Click += async (_, _) =>
        {
            Close();
            if (_vm.Session is null) return;
            _vm.FlushInk();
            var result = await PdfExportService.SaveWithPickerAsync(_vm.Session, _owner.StorageProvider);
            _vm.SetStatusPublic(result.Message);
        };

        OpenButton.Click += async (_, _) =>
        {
            Close();
            await _owner.OpenFileFromMenuAsync();
        };

        ClearPageButton.Click += (_, _) =>
        {
            _vm.Session?.ClearPageInk();
            _vm.MarkInkDirty();
            _vm.SetStatusPublic(Loc.T("status.cleared"));
            Close();
        };

        LanguageButton.Click += async (_, _) =>
        {
            var picker = new LanguageWindow(_vm);
            await picker.ShowDialog(this);
            RefreshSummary();
        };

        PerformanceButton.Click += async (_, _) =>
        {
            // 打开独立弹层，让用户直接挑档位（三档循环在触屏上不直观）
            var picker = new PerformanceWindow(_vm);
            await picker.ShowDialog(this);
            RefreshSummary();
        };

        AboutButton.Click += async (_, _) =>
        {
            Close();
            var about = new AboutWindow();
            await about.ShowDialog(_owner);
        };

        DefaultAppButton.Click += (_, _) =>
        {
            FileAssociation.Register(includePdf: true);
            FileAssociation.OpenDefaultAppsSettings();
            Close();
        };
    }

    /// <summary>刷新两个入口的副标题：当前语言名 / 当前性能档位。</summary>
    private void RefreshSummary()
    {
        if (_vm is null) return;
        LanguageValue.Text = _vm.LanguageName;
        PerformanceValue.Text = _vm.PerformanceDetail;
    }
}
