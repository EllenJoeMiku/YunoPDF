using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using YunoPDF.Controls;
using YunoPDF.Models;
using YunoPDF.Services;
using YunoPDF.ViewModels;
using YunoPDF.Views;

namespace YunoPDF.Views;

/// <summary>
/// 主窗口：把控件上的原始输入翻译成 ViewModel 的动作。
///
/// <para><b>分层原则</b></para>
/// 这里只做事件接线，不写业务；弹层（笔刷设置 / 数字键盘 / 更多 / 关于）由这里统一打开，
/// 因为它们是独立的 Window 而不是 Popup —— 触屏上 Popup 在 Win32 偶发焦点问题，
/// 独立窗口行为更可预期，也更容易做圆角与阴影。
///
/// <para><b>注意</b></para>
/// 接线必须等到 <see cref="DataContext"/> 就绪：
/// <c>new MainWindow { DataContext = vm }</c> 的对象初始化器在构造函数之后执行，
/// 因此在构造函数里读 <c>DataContext</c> 会拿到 null。这里统一在
/// <see cref="OnDataContextChanged"/> 里完成一次性接线。
/// </summary>
public partial class MainWindow : Window
{
    private MainViewModel? _vm;
    private bool _wired;

    public MainWindow()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (_wired || DataContext is not MainViewModel vm) return;

        _vm = vm;
        _wired = true;

        Subscribe();
        WireTitleBar();
        WireDragDrop();

        PageView.Attach(vm.Session);
    }

    // ───────────────────────────── 接线 ─────────────────────────────

    private void Subscribe()
    {
        if (_vm is null) return;

        // 画布 → ViewModel
        PageView.InkCommitted += () => _vm.MarkInkDirty();

        PageView.PageSwipeRequested += dir =>
        {
            if (dir == Input.SwipeDirection.Next) NextPage();
            else PreviousPage();
        };

        PageView.ZoomChanged += () => _vm.SyncZoom(PageView.Zoom);

        _vm.DocumentOpened += () =>
        {
            PageView.Attach(_vm.Session);
            PageView.FitPage();
            UpdateToolVisuals();
        };

        _vm.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(MainViewModel.IsDockLocked):
                    LockButton.Classes.Set("unlocked", !_vm.IsDockLocked);
                    break;
                case nameof(MainViewModel.HasDocument):
                    PageView.Attach(_vm.Session);
                    break;
            }
        };

        // 工具栏停靠
        Dock.Docked += edge => _vm.DockEdge = edge;
        Dock.DragArming += (_, _) => _vm.SetStatusPublic("拖动到屏幕左 / 右边缘即可吸附");

        // 笔：图标按钮 + 下方文字；再次点击已选中项 → 弹出参数
        foreach (var button in PenButtons)
            button.Click += (_, _) => ToggleTool(InkTool.Pen);
        foreach (var button in HighlighterButtons)
            button.Click += (_, _) => ToggleTool(InkTool.Highlighter);
        foreach (var button in EraserButtons)
            button.Click += (_, _) => ToggleTool(InkTool.Eraser);
        foreach (var button in HandButtons)
            button.Click += (_, _) => ToggleTool(InkTool.Hand);

        foreach (var button in PenButtons)
            button.Repeated += async (_, _) => await ShowBrushPanelAsync(InkTool.Pen);
        foreach (var button in HighlighterButtons)
            button.Repeated += async (_, _) => await ShowBrushPanelAsync(InkTool.Highlighter);
        foreach (var button in EraserButtons)
            button.Repeated += async (_, _) => await ShowBrushPanelAsync(InkTool.Eraser);

        foreach (var button in ExportButtons)
            button.Click += async (_, _) => await ExportAsync();
        foreach (var button in MoreButtons)
            button.Click += async (_, _) => await ShowMoreMenuAsync();

        // 页码
        PrevButton.Click += (_, _) => PreviousPage();
        NextButton.Click += (_, _) => NextPage();
        PageNumberButton.Click += async (_, _) => await ShowPageJumpAsync();
        CornerLeft.Click += async (_, _) => await ShowPageJumpAsync();
        CornerRight.Click += async (_, _) => await ShowPageJumpAsync();

        // 导出 / 更多 / 锁定 / 主题 / 打开
        LockButton.Click += (_, _) => ToggleDockLock();
        ThemeButton.Click += (_, _) => CycleTheme();
        OpenButton.Click += async (_, _) => await OpenFileFromMenuAsync();

        // 标题栏
        MinimizeButton.Click += (_, _) => WindowState = WindowState.Minimized;
        MaximizeButton.Click += (_, _) => ToggleMaximize();
        CloseButton.Click += (_, _) => Close();

        // 文件关联的第二实例转发
        SingleInstance.ActivationReceived += files =>
        {
            var first = files.FirstOrDefault();
            if (first is not null) _vm.OpenDocumentFromPath(first);
            Activate();
        };
    }

    private void ToggleTool(InkTool tool)
    {
        if (_vm is null) return;

        bool wasSame = tool switch
        {
            InkTool.Pen => _vm.IsPenTool,
            InkTool.Highlighter => _vm.IsHighlighterTool,
            InkTool.Eraser => _vm.IsEraserTool,
            InkTool.Hand => _vm.IsHandTool,
            _ => false,
        };

        if (wasSame)
        {
            // 再次点击已激活的笔刷 → 只弹出该笔刷的参数弹层，不取消选中。
            // 用户体验上"我想调一下颜色/粗细"占了绝大多数，如果顺手退回阅读模式，
            // 关掉弹窗还得再点一次按钮才能继续写，非常打断书写节奏。
            if (tool is InkTool.Pen or InkTool.Highlighter)
            {
                UpdateToolVisuals();
                return;
            }

            // 橡皮 / 手形没有"参数弹层 stays open"的诉求，仍然回到阅读模式
            _vm.SelectReadMode();
            _vm.SetStatusPublic(tool == InkTool.Hand
                ? "已回到阅读模式（单指上下滚动）"
                : "已回到阅读模式");
        }
        else
        {
            _vm.CurrentTool = tool;
            _vm.SetStatusPublic(_vm.ToolHint);
            PageView.PrefetchText(_vm.PageNumber - 1);
        }

        UpdateToolVisuals();
    }

    private ToolButton[] PenButtons => new[] { PenButton, PenButtonV };
    private ToolButton[] HighlighterButtons => new[] { HighlighterButton, HighlighterButtonV };
    private ToolButton[] EraserButtons => new[] { EraserButton, EraserButtonV };
    private ToolButton[] HandButtons => new[] { HandButton, HandButtonV };
    private ToolButton[] ExportButtons => new[] { ExportButton, ExportButtonV };
    private ToolButton[] MoreButtons => new[] { MoreButton, MoreButtonV };

    private void UpdateToolVisuals()
    {
        if (_vm is null) return;

        foreach (var b in PenButtons) b.IsActive = _vm.IsPenTool;
        foreach (var b in HighlighterButtons) b.IsActive = _vm.IsHighlighterTool;
        foreach (var b in EraserButtons) b.IsActive = _vm.IsEraserTool;
        foreach (var b in HandButtons) b.IsActive = _vm.IsHandTool;
    }

    private void ToggleDockLock()
    {
        if (_vm is null) return;

        _vm.IsDockLocked = !_vm.IsDockLocked;
        _vm.SetStatusPublic(_vm.IsDockLocked
            ? "工具栏已锁定，阅读时不会误移"
            : "工具栏已解锁：长按空白处可拖到屏幕边缘");
    }

    private void ToggleMaximize()
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private async Task ShowBrushPanelAsync(InkTool tool)
    {
        if (_vm is null) return;

        // 橡皮没有颜色，它要调的是"粗细"和"清除本页笔迹"，因此走专用弹层
        if (tool == InkTool.Eraser)
        {
            var eraser = new EraserSettingsWindow(_vm);
            await eraser.ShowDialog(this);
            UpdateToolVisuals();
            return;
        }

        var dialog = new BrushSettingsWindow(_vm, tool);
        await dialog.ShowDialog(this);
        UpdateToolVisuals();
    }

    private async Task ShowPageJumpAsync()
    {
        if (_vm?.Session is null) return;

        var dialog = new PageJumpWindow(_vm);
        await dialog.ShowDialog(this);
        PageView.PrefetchText(_vm.PageNumber - 1);
        PageView.Focus();
    }

    private async Task ExportAsync()
    {
        if (_vm?.Session is null)
        {
            _vm?.SetStatusPublic("请先打开一份 PDF");
            return;
        }

        _vm.FlushInk();
        _vm.SetStatusPublic("正在导出带笔迹的 PDF…");

        var result = await PdfExportService.SaveWithPickerAsync(_vm.Session, StorageProvider);
        _vm.SetStatusPublic(result.Message);
    }

    private async Task ShowMoreMenuAsync()
    {
        if (_vm is null) return;

        var menu = new MoreMenuWindow(_vm, this);
        await menu.ShowDialog(this);
        UpdateToolVisuals();
    }

    private void CycleTheme()
    {
        if (_vm is null) return;

        _vm.Theme = _vm.Theme switch
        {
            ReaderTheme.Paper => ReaderTheme.Sepia,
            ReaderTheme.Sepia => ReaderTheme.Green,
            ReaderTheme.Green => ReaderTheme.Night,
            _ => ReaderTheme.Paper,
        };

        _vm.SetStatusPublic($"阅读背景：{_vm.ThemeName}");
        PageView.ReloadPage();
    }

    /// <summary>供"更多"菜单调用：打开文件选择器。</summary>
    public async Task OpenFileFromMenuAsync()
    {
        if (_vm is null) return;

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "打开 PDF",
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("PDF 文档")
                {
                    Patterns = new[] { "*.pdf" },
                    MimeTypes = new[] { "application/pdf" },
                },
            },
        });

        string? path = files.FirstOrDefault()?.Path.LocalPath;
        if (!string.IsNullOrEmpty(path))
            _vm.OpenDocumentFromPath(path);
    }

    // ───────────────────────────── 页码 ─────────────────────────────

    private void NextPage()
    {
        if (_vm is null || !_vm.CanGoNext) return;

        _vm.PageNumber++;
        PageView.PrefetchText(_vm.PageNumber - 1);
    }

    private void PreviousPage()
    {
        if (_vm is null || !_vm.CanGoPrevious) return;

        _vm.PageNumber--;
        PageView.PrefetchText(_vm.PageNumber - 1);
    }

    // ───────────────────────────── 标题栏 ─────────────────────────────

    /// <summary>
    /// 拖放打开：把 .pdf 拖到窗口任意位置即可（鼠标 / 触控板场景；
    /// 纯触屏没有拖放概念，用文件关联或"打开"按钮）。
    /// </summary>
    private void WireDragDrop()
    {
        // Avalonia 11.3 起 DragEventArgs.Data 已过时，推荐 DataTransfer；
        // 但 IDataTransfer 目前只暴露 Formats/Items，取文件路径仍要走 Data
        // （用 #pragma 局部抑制，避免整个文件被警告淹没）。
        AddHandler(DragDrop.DragEnterEvent, (_, e) =>
        {
            DropHint.IsVisible = HasPdfPayload(e);
            e.Handled = true;
        });

        AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            e.DragEffects = HasPdfPayload(e) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        });

        AddHandler(DragDrop.DragLeaveEvent, (_, _) => DropHint.IsVisible = false);

        AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            DropHint.IsVisible = false;

            string? path = GetDroppedPdfPath(e);
            if (path is not null)
                _vm?.OpenDocumentFromPath(path);

            e.Handled = true;
        });
    }

#pragma warning disable CS0618 // DragEventArgs.Data 已过时但仍是从拖放数据取文件路径的唯一途径
    private static bool HasPdfPayload(DragEventArgs e)
        => GetDroppedPdfPath(e) is not null;

    private static string? GetDroppedPdfPath(DragEventArgs e)
        => e.Data.GetFiles()?
            .Select(f => f.Path.LocalPath)
            .FirstOrDefault(p => p.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase));
#pragma warning restore CS0618

    private void WireTitleBar()
    {
        // 自绘标题栏：拖动空白区移动窗口，双击最大化 / 还原
        TitleBar.PointerPressed += (_, e) =>
        {
            var point = e.GetCurrentPoint(this);
            if (point.Properties.IsRightButtonPressed) return;
            if (FindAncestor<Button>(e.Source as Visual) is not null) return;

            if (e.ClickCount == 2)
            {
                ToggleMaximize();
                return;
            }

            try { BeginMoveDrag(e); }
            catch { /* 某些平台不支持自定义拖动 */ }
        };
    }

    private static T? FindAncestor<T>(Visual? visual) where T : Visual
    {
        var current = visual;
        while (current is not null)
        {
            if (current is T match) return match;
            current = current.GetVisualParent();
        }

        return null;
    }

    // ───────────────────────────── 生命周期 ─────────────────────────────

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);

        // 关掉系统触点的白点 / 按住圆环，并把轻扫手势交给我们自己处理
        TouchTuning.Apply(this);

        if (_vm is null) return;

        _vm.OnWindowOpened();
        PageView.Attach(_vm.Session);

        if (_vm.Session is not null)
        {
            PageView.FitPage();
            UpdateToolVisuals();
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _vm?.FlushInk();
        _vm?.Dispose();
        base.OnClosed(e);
    }
}