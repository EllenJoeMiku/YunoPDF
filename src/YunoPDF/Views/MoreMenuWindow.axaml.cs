using Avalonia.Controls;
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

        UndoButton.IsEnabled = vm.Session?.CanUndo == true;
        ClearPageButton.IsEnabled = vm.Session is not null;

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

        UndoButton.Click += (_, _) =>
        {
            _vm.Session?.Undo();
            _vm.MarkInkDirty();
            Close();
        };

        ClearPageButton.Click += (_, _) =>
        {
            _vm.Session?.ClearPageInk();
            _vm.MarkInkDirty();
            _vm.SetStatusPublic("已清除本页批注（可撤销）");
            Close();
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
}