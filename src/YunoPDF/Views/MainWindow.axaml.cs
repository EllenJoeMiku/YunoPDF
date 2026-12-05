using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using YunoPDF.Controls;
using YunoPDF.Models;
using YunoPDF.Services;
using YunoPDF.Localization;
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

    /// <summary>
    /// 程序化更新进度条时抑制 <c>ValueChanged</c> 回写。
    /// 否则"视图把进度推给 VM"会被当成"用户拖动指示条"，形成回环抖动。
    /// </summary>
    private bool _suppressBar;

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
            _vm.SyncScrollProgress(0);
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
                case nameof(MainViewModel.CanUndo):
                    UpdateToolVisuals();
                    break;
                case nameof(MainViewModel.ScrollProgress):
                    SyncBars(_vm.ScrollProgress);
                    break;
            }
        };

        // 工具栏停靠
        Dock.Docked += edge => _vm.DockEdge = edge;
        Dock.DragArming += (_, _) => _vm.SetStatusPublic(Loc.T("status.dockArming"));

        // 笔：图标按钮 + 下方文字；再次点击已选中项 → 弹出参数
        foreach (var button in PenButtons)
            button.Click += (_, _) => ToggleTool(InkTool.Pen);
        foreach (var button in HighlighterButtons)
            button.Click += (_, _) => ToggleTool(InkTool.Highlighter);
        foreach (var button in EraserButtons)
            button.Click += (_, _) => ToggleTool(InkTool.Eraser);
        foreach (var button in HandButtons)
            button.Click += (_, _) => ToggleTool(InkTool.Hand);
        foreach (var button in SelectButtons)
            button.Click += (_, _) => ToggleTool(InkTool.Select);
        foreach (var button in UndoButtons)
            button.Click += (_, _) => _vm.Undo();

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

        // 画布 → VM：滚动进度同步（指示条跟随）
        PageView.ScrollProgressChanged += progress => _vm.SyncScrollProgress(progress);

        // 画布 → VM：框选文字后复制到剪贴板
        PageView.TextSelected += text =>
            _vm.CopySelection(text, TopLevel.GetTopLevel(this)?.Clipboard);

        // 指示条 → 画布：拖动定位。
        // 绑定用 OneWay 把 VM 的进度写到 Value，同样会触发 ValueChanged；
        // 因此这里先比对"与 VM 现值是否一致"，一致就直接返回，避免回环抖动。
        void OnBarChanged(object? sender, Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e)
        {
            if (_suppressBar) return;
            if (Math.Abs(e.NewValue - _vm.ScrollProgress) < 0.002) return;

            _suppressBar = true;
            try { _vm.SeekScrollProgress(e.NewValue); }
            finally { _suppressBar = false; }
        }

        ScrollBarRight.ValueChanged += OnBarChanged;
        ScrollBarBottom.ValueChanged += OnBarChanged;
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
                ? Loc.T("status.backReadScroll")
                : Loc.T("status.backRead"));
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
    private ToolButton[] SelectButtons => new[] { SelectButton, SelectButtonV };
    private ToolButton[] UndoButtons => new[] { UndoButton, UndoButtonV };
    private ToolButton[] ExportButtons => new[] { ExportButton, ExportButtonV };
    private ToolButton[] MoreButtons => new[] { MoreButton, MoreButtonV };

    private void UpdateToolVisuals()
    {
        if (_vm is null) return;

        foreach (var b in PenButtons) b.IsActive = _vm.IsPenTool;
        foreach (var b in HighlighterButtons) b.IsActive = _vm.IsHighlighterTool;
        foreach (var b in EraserButtons) b.IsActive = _vm.IsEraserTool;
        foreach (var b in HandButtons) b.IsActive = _vm.IsHandTool;
        foreach (var b in SelectButtons) b.IsActive = _vm.IsSelectTool;

        // 撤销按钮的可用性随撤销栈变化
        foreach (var b in UndoButtons) b.IsEnabled = _vm.CanUndo;
    }

    /// <summary>把 VM 的滚动进度写回两根指示条（与用户拖动区分，避免回环）。</summary>
    private void SyncBars(double progress)
    {
        _suppressBar = true;
        try
        {
            ScrollBarRight.Value = progress;
            ScrollBarBottom.Value = progress;
        }
        finally
        {
            _suppressBar = false;
        }
    }

    private void ToggleDockLock()
    {
        if (_vm is null) return;

        _vm.IsDockLocked = !_vm.IsDockLocked;
        _vm.SetStatusPublic(_vm.IsDockLocked
            ? Loc.T("status.dockLocked")
            : Loc.T("status.dockUnlocked"));
    }

    private void ToggleMaximize()
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private async Task ShowBrushPanelAsync(InkTool tool)
    {
        if (_vm is null) return;

        // 已有参数弹层时先关掉，避免连点叠出好几层
        CloseBrushDialog();

        Window dialog;
        Control anchor;

        // 橡皮没有颜色，它要调的是"粗细"和"清除本页笔迹"，因此走专用弹层
        if (tool == InkTool.Eraser)
        {
            dialog = new EraserSettingsWindow(_vm);
            anchor = PickAnchor(EraserButton, EraserButtonV);
        }
        else if (tool == InkTool.Highlighter)
        {
            dialog = new BrushSettingsWindow(_vm, tool);
            anchor = PickAnchor(HighlighterButton, HighlighterButtonV);
        }
        else
        {
            dialog = new BrushSettingsWindow(_vm, tool);
            anchor = PickAnchor(PenButton, PenButtonV);
        }

        _brushDialog = dialog;
        dialog.Closed += (_, _) =>
        {
            if (ReferenceEquals(_brushDialog, dialog)) _brushDialog = null;
        };

        UpdateToolVisuals();

        // 用模态 ShowDialog 而不是非模态 Show：
        //  • 非模态分层窗口没有 z-order 保障，主窗口一旦重绘就可能盖住弹层（"点开了却被主页面遮住"）；
        //  • 模态窗口由 Win32 保证始终在 owner 之上，关闭时前台也会自动交还 owner；
        //  • 仍然保留"点四周留白即关闭"（PopupChrome）与"点叉 / 点完成关闭"两条路径。
        await ShowAnchoredAsync(dialog, anchor);
    }

    /// <summary>当前停靠布局下真正可见的那个按钮（水平栏 / 垂直栏各有一份）。</summary>
    private static Control PickAnchor(Control horizontal, Control vertical)
        => horizontal.IsEffectivelyVisible ? horizontal : vertical;

    private Window? _brushDialog;

    private void CloseBrushDialog()
    {
        if (_brushDialog is null) return;
        var prev = _brushDialog;
        _brushDialog = null;
        try { prev.Close(); } catch { /* 已关闭 */ }
    }

    /// <summary>
    /// 把弹层贴在某个控件旁边弹出（优先显示在按钮上方），并以模态方式等待关闭。
    /// 用模态 <c>ShowDialog</c>：非模态分层窗口没有 z-order 保障，主窗口重绘会把弹层盖住；
    /// 模态窗口由系统保证始终在 owner 之上，关闭时前台也会自动交还 owner。
    /// "点留白即关闭"由 <see cref="PopupChrome"/> 负责，"点叉 / 点完成"由弹层自己负责。
    /// </summary>
    private async Task ShowAnchoredAsync(Window dialog, Control anchor)
    {
        dialog.WindowStartupLocation = WindowStartupLocation.Manual;

        double scale = RenderScaling <= 0 ? 1.0 : RenderScaling;
        double wPx = double.IsNaN(dialog.Width) ? 420 * scale : dialog.Width * scale;
        double hPx = double.IsNaN(dialog.Height) ? 600 * scale : dialog.Height * scale;

        double x, y;
        if (anchor.TranslatePoint(new Point(0, 0), this) is { } topLeft)
        {
            // 客户区 DIP → 屏幕物理像素：窗口左上角 + 客户区偏移 × 缩放
            // （Window 上没有 PointToScreen，而且本窗口是 NoChrome + BorderOnly，客户区原点即窗口原点）
            double anchorPxX = Position.X + topLeft.X * scale;
            double anchorPxY = Position.Y + topLeft.Y * scale;
            double anchorWidthPx = anchor.Bounds.Width * scale;

            // 水平居中于按钮，垂直放到按钮上方（工具栏在底部，向上弹才不会被屏幕边缘裁掉）
            x = anchorPxX + anchorWidthPx / 2 - wPx / 2;
            y = anchorPxY - hPx - 10 * scale;
        }
        else
        {
            x = Position.X + (ClientSize.Width * scale - wPx) / 2;
            y = Position.Y + 80 * scale;
        }

        // 夹到当前屏幕工作区里，避免贴边时弹到屏幕外
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        if (screen is not null)
        {
            var wa = screen.WorkingArea;
            double minX = wa.X + 8, maxX = wa.Right - wPx - 8;
            double minY = wa.Y + 8, maxY = wa.Bottom - hPx - 8;
            x = Math.Clamp(x, minX, Math.Max(minX, maxX));
            y = Math.Clamp(y, minY, Math.Max(minY, maxY));
        }

        dialog.Position = new PixelPoint((int)Math.Round(x), (int)Math.Round(y));

        // 点弹窗窗口之外的空白处（包括被模态禁用的主窗口）会让弹窗失活 → 收起。
        // 但刚 Show 的那几百毫秒里，Win32 可能因为焦点交接先把弹窗短暂置为失活，
        // 若不加冷却就会出现"点开就立刻自己关掉"（用户看到的就是"有时候点不开"）。
        long shownAt = Environment.TickCount64;
        dialog.Deactivated += (_, _) =>
        {
            if (Environment.TickCount64 - shownAt < 500) return;
            try { dialog.Close(); } catch { /* 已关闭 */ }
        };

        try
        {
            await dialog.ShowDialog(this);
        }
        catch
        {
            // 极端情况下（owner 已销毁）退化成非模态，避免异常冒泡打断交互
            if (dialog.IsVisible) dialog.Close();
        }

        // 弹层关掉之后必须把主窗口拉回前台。
        // 无边框 + 分层窗口在 Win32 上不会像普通对话框那样把激活权自动交还给 owner：
        // 弹窗 HWND 被销毁时前台会被系统交给"下一个候选窗口"，候选里常常是浏览器 / 启动器 / 桌面，
        // 用户看到的就是"YunoPDF 被盖住了"。所以这里统一走 WindowFocus.Force。
        Dispatcher.UIThread.Post(() => WindowFocus.Force(this), DispatcherPriority.Input);
        return;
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
            _vm?.SetStatusPublic(Loc.T("status.openFirst"));
            return;
        }

        _vm.FlushInk();
        _vm.SetStatusPublic(Loc.T("status.exporting"));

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

        _vm.SetStatusPublic(Loc.F("status.theme", _vm.ThemeName));
        PageView.ReloadPage();
    }

    /// <summary>供"更多"菜单调用：打开文件选择器。</summary>
    public async Task OpenFileFromMenuAsync()
    {
        if (_vm is null) return;

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Loc.T("picker.openTitle"),
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType(Loc.T("picker.pdfType"))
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