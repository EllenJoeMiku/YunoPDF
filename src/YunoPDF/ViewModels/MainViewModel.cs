using Avalonia;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using YunoPDF.Ink;
using YunoPDF.Localization;
using YunoPDF.Models;
using YunoPDF.Rendering;
using YunoPDF.Services;

namespace YunoPDF.ViewModels;

/// <summary>
/// 主视图模型：文档状态、工具状态、停靠状态、页码与主题。
///
/// 只做"状态 + 命令"，触摸与绘制逻辑在 <c>PdfPageView</c> 里，
/// 保证 ViewModel 可脱离 UI 单元测试（不需要 Avalonia 运行时）。
/// </summary>
public sealed partial class MainViewModel : ObservableObject
{
    private readonly AppSettings _settings;
    private DocumentSession? _session;
    private DispatcherTimer? _autoSaveTimer;
    private bool _dirty;

    public MainViewModel(AppSettings settings)
    {
        _settings = settings;

        PenColor = settings.PenColor;
        PenWidth = settings.PenWidth;
        HighlighterColor = settings.HighlighterColor;
        HighlighterWidth = settings.HighlighterWidth;
        HighlighterOpacity = settings.HighlighterOpacity;
        HighlighterBlend = settings.HighlighterBlend;
        HighlighterTextMask = settings.HighlighterTextMask;
        EraserSize = settings.EraserSize;
        DockEdge = settings.DockEdge;
        IsDockLocked = settings.DockLocked;
        Theme = settings.Theme;
        IsNightUi = settings.IsDarkUi;
        Zoom = settings.Zoom;

        var palette = ReaderPalette.From(Theme);
        ReaderBackground = palette.Background;
        PageChrome = palette.PageChrome;
        IsNightMode = palette.IsDark;

        // 语言切换要连带刷新状态栏 / 工具提示 / 锁定文案这些"活的"字符串；
        // 纯 XAML 文案由 Loc.Proxy 的索引器绑定自行刷新。
        Loc.Changed += OnLanguageChanged;
        Loc.Set(settings.Language);
    }

    /// <summary>语言变化：通知所有派生文案重新取值。</summary>
    private void OnLanguageChanged()
    {
        OnPropertyChanged(nameof(ToolHint));
        OnPropertyChanged(nameof(DockLockCaption));
        OnPropertyChanged(nameof(LanguageName));
        OnPropertyChanged(nameof(PerformanceLabel));
        OnPropertyChanged(nameof(Status));
    }

    // ───────────── 文档 ─────────────

    public DocumentSession? Session
    {
        get => _session;
        private set
        {
            if (ReferenceEquals(_session, value)) return;

            _session?.Dispose();
            _session = value;

            OnPropertyChanged();
            OnPropertyChanged(nameof(HasDocument));
            OnPropertyChanged(nameof(PageCount));
            OnPropertyChanged(nameof(PageNumber));
            OnPropertyChanged(nameof(PageLabel));
            OnPropertyChanged(nameof(Title));
            OnPropertyChanged(nameof(WindowTitle));
            OnPropertyChanged(nameof(FileLabel));
            OnPropertyChanged(nameof(CanGoPrevious));
            OnPropertyChanged(nameof(CanGoNext));
            OnPropertyChanged(nameof(CanUndo));
            OnPropertyChanged(nameof(ScrollProgress));
        }
    }

    public bool HasDocument => _session is not null;

    public int PageCount => _session?.PageCount ?? 0;

    public string Title => _session?.Backend.GetTitle() is { Length: > 0 } t
        ? t
        : _session is null ? "YunoPDF" : Path.GetFileNameWithoutExtension(_session.FilePath);

    public string FileLabel => _session is null ? Loc.T("file.none") : Path.GetFileName(_session.FilePath);

    public string WindowTitle => _session is null ? "YunoPDF" : $"{Title} — YunoPDF";

    private int _pageNumber = 1;

    /// <summary>当前页码（1 基，UI 双向绑定）。</summary>
    public int PageNumber
    {
        get => _pageNumber;
        set
        {
            int clamped = Math.Clamp(value, 1, Math.Max(1, PageCount));
            if (clamped == _pageNumber) return;

            _pageNumber = clamped;
            OnPropertyChanged();
            OnPropertyChanged(nameof(PageLabel));
            OnPropertyChanged(nameof(CanGoPrevious));
            OnPropertyChanged(nameof(CanGoNext));

            // 连续滚动视图里"翻页"= 平滑滚到该页顶边（animate 由会话登记、由画布逐帧推进）
            _session?.GoToPage(clamped - 1, animate: true);
        }
    }

    public string PageLabel => $"{_pageNumber} / {Math.Max(1, PageCount)}";

    public bool CanGoPrevious => _pageNumber > 1;
    public bool CanGoNext => _pageNumber < PageCount;

    /// <summary>文档就绪（View 层据此绑定画布）。</summary>
    public event Action? DocumentOpened;

    /// <summary>打开本地 PDF（命令行参数 / 文件选择器）。</summary>
    public async void OpenDocumentFromPath(string path)
    {
        try
        {
            PublishStatus(Loc.T("status.opening"));
            var bytes = await File.ReadAllBytesAsync(path).ConfigureAwait(false);

            var backend = await Task.Run(() => (IPdfBackend)new PdfiumBackend(bytes)).ConfigureAwait(false);
            var ink = InkStore.Load(path, bytes);

            var session = new DocumentSession(path, bytes, backend, ink, cacheBudget: YunoPDF.Services.PerfPolicy.PageCacheBudgetBytes);
            session.PageChanged += () =>
            {
                _pageNumber = session.CurrentPage + 1;
                OnPropertyChanged(nameof(PageNumber));
                OnPropertyChanged(nameof(PageLabel));
                OnPropertyChanged(nameof(CanGoPrevious));
                OnPropertyChanged(nameof(CanGoNext));
            };

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                Session = session;
                _pageNumber = 1;
                OnPropertyChanged(nameof(PageNumber));
                OnPropertyChanged(nameof(PageLabel));

                _settings.LastDocumentPath = path;
                AppSettingsStore.Save(_settings);

                if (ink.IsMismatched)
                    PublishStatus(Loc.T("status.mismatch"));
                else
                    PublishStatus(Loc.F("status.opened", Path.GetFileName(path), session.PageCount));

                DocumentOpened?.Invoke();
            });
        }
        catch (Exception ex)
        {
            await Dispatcher.UIThread.InvokeAsync(() => PublishStatus(Loc.F("status.openFailed", ex.Message)));
        }
    }

    /// <summary>
    /// 同步打开（命令行启动、单元测试、无调度器环境）。
    /// 与异步版本共用同一套装配逻辑，避免两份代码路径行为不一致。
    /// </summary>
    public void OpenDocumentSync(string path)
    {
        try
        {
            PublishStatus(Loc.T("status.opening"));

            byte[] bytes = File.ReadAllBytes(path);
            var backend = new PdfiumBackend(bytes);
            var ink = InkStore.Load(path, bytes);

            var session = new DocumentSession(path, bytes, backend, ink, cacheBudget: YunoPDF.Services.PerfPolicy.PageCacheBudgetBytes);
            session.PageChanged += () =>
            {
                _pageNumber = session.CurrentPage + 1;
                OnPropertyChanged(nameof(PageNumber));
                OnPropertyChanged(nameof(PageLabel));
                OnPropertyChanged(nameof(CanGoPrevious));
                OnPropertyChanged(nameof(CanGoNext));
            };

            Session = session;
            _pageNumber = 1;
            OnPropertyChanged(nameof(PageNumber));
            OnPropertyChanged(nameof(PageLabel));

            _settings.LastDocumentPath = path;
            AppSettingsStore.Save(_settings);

            PublishStatus(ink.IsMismatched
                ? Loc.T("status.mismatch")
                : Loc.F("status.opened", Path.GetFileName(path), session.PageCount));

            DocumentOpened?.Invoke();
        }
        catch (Exception ex)
        {
            PublishStatus(Loc.F("status.openFailed", ex.Message));
        }
    }

    // ───────────── 缩放 ─────────────

    private double _zoom = 1.0;

    public double Zoom
    {
        get => _zoom;
        private set
        {
            if (Math.Abs(value - _zoom) < 0.0005) return;
            _zoom = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ZoomLabel));
        }
    }

    public string ZoomLabel => $"{Math.Round(_zoom * 100)}%";

    public void SyncZoom(float zoom) => Zoom = zoom;

    // ───────────── 工具 ─────────────

    private InkTool _currentTool = InkTool.None;

    public InkTool CurrentTool
    {
        get => _currentTool;
        set
        {
            if (_currentTool == value) return;

            _currentTool = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsPenTool));
            OnPropertyChanged(nameof(IsHighlighterTool));
            OnPropertyChanged(nameof(IsEraserTool));
            OnPropertyChanged(nameof(IsHandTool));
            OnPropertyChanged(nameof(IsSelectTool));
            OnPropertyChanged(nameof(IsAnnotationMode));
            OnPropertyChanged(nameof(ToolHint));
        }
    }

    public bool IsPenTool => _currentTool == InkTool.Pen;
    public bool IsHighlighterTool => _currentTool == InkTool.Highlighter;
    public bool IsEraserTool => _currentTool == InkTool.Eraser;
    public bool IsHandTool => _currentTool == InkTool.Hand;
    public bool IsSelectTool => _currentTool == InkTool.Select;

    /// <summary>批注模式 = 任一绘制工具被选中（手形拖动、选择文本都不属于批注）。</summary>
    public bool IsAnnotationMode => _currentTool is InkTool.Pen or InkTool.Highlighter or InkTool.Eraser;

    public string ToolHint => _currentTool switch
    {
        InkTool.Pen => Loc.T("hint.pen"),
        InkTool.Highlighter => Loc.T("hint.highlighter"),
        InkTool.Eraser => Loc.T("hint.eraser"),
        InkTool.Hand => Loc.T("hint.hand"),
        InkTool.Select => Loc.T("hint.select"),
        _ => Loc.T("hint.read"),
    };

    public void SelectReadMode() => CurrentTool = InkTool.None;

    private uint _penColor = 0xFF1E88E5;
    public uint PenColor
    {
        get => _penColor;
        set { if (SetProperty(ref _penColor, value)) SaveLater(); }
    }

    private double _penWidth = 2.0;
    public double PenWidth
    {
        get => _penWidth;
        set
        {
            if (!SetProperty(ref _penWidth, Math.Clamp(value, 0.5, 20))) return;
            OnPropertyChanged(nameof(PenWidthLabel));
            SaveLater();
        }
    }

    public string PenWidthLabel => $"{PenWidth:0.#} pt";

    private uint _highlighterColor = 0xFFFFD54F;
    public uint HighlighterColor
    {
        get => _highlighterColor;
        set { if (SetProperty(ref _highlighterColor, value)) SaveLater(); }
    }

    private double _highlighterWidth = 14.0;
    public double HighlighterWidth
    {
        get => _highlighterWidth;
        set
        {
            if (!SetProperty(ref _highlighterWidth, Math.Clamp(value, 4, 40))) return;
            OnPropertyChanged(nameof(HighlighterWidthLabel));
            SaveLater();
        }
    }

    public string HighlighterWidthLabel => $"{HighlighterWidth:0.#} pt";

    private double _highlighterOpacity = 0.42;
    public double HighlighterOpacity
    {
        get => _highlighterOpacity;
        set
        {
            if (!SetProperty(ref _highlighterOpacity, Math.Clamp(value, 0.1, 1.0))) return;
            OnPropertyChanged(nameof(HighlighterOpacityLabel));
            SaveLater();
        }
    }

    public string HighlighterOpacityLabel => $"{HighlighterOpacity * 100:0}%";

    private string _highlighterBlend = "Multiply";
    public string HighlighterBlend
    {
        get => _highlighterBlend;
        set { if (SetProperty(ref _highlighterBlend, value)) SaveLater(); }
    }

    private bool _highlighterTextMask = true;
    public bool HighlighterTextMask
    {
        get => _highlighterTextMask;
        set { if (SetProperty(ref _highlighterTextMask, value)) SaveLater(); }
    }

    private double _eraserSize = 16;
    public double EraserSize
    {
        get => _eraserSize;
        set
        {
            if (!SetProperty(ref _eraserSize, Math.Clamp(value, 6, 60))) return;
            OnPropertyChanged(nameof(EraserSizeLabel));
            SaveLater();
        }
    }

    public string EraserSizeLabel => $"{EraserSize:0} DIP";

    // ───────────── 停靠 ─────────────

    private DockEdge _dockEdge = DockEdge.Bottom;
    public DockEdge DockEdge
    {
        get => _dockEdge;
        set
        {
            if (!SetProperty(ref _dockEdge, value)) return;
            OnPropertyChanged(nameof(IsDockBottom));
            OnPropertyChanged(nameof(IsDockLeft));
            OnPropertyChanged(nameof(IsDockRight));
            OnPropertyChanged(nameof(IsDockVertical));
            OnPropertyChanged(nameof(DockMargin));
            OnPropertyChanged(nameof(ReaderPadding));
            OnPropertyChanged(nameof(ScrollBarRightMargin));
            OnPropertyChanged(nameof(ScrollBarBottomMargin));
            OnPropertyChanged(nameof(DockHAlign));
            OnPropertyChanged(nameof(DockVAlign));
            SaveLater();
        }
    }

    /// <summary>
    /// 停靠条的边距：底部停靠时贴底居中，侧边停靠时贴边居中。
    /// 用 Margin 而不是 Alignment 组合，是因为 Margin 能同时表达"离边距离"和"居中留白"，
    /// 一处属性即可驱动整套布局，VM 可单测。
    /// </summary>
    public Thickness DockMargin => _dockEdge switch
    {
        DockEdge.Left => new Thickness(14, 0, 0, 0),
        DockEdge.Right => new Thickness(0, 0, 14, 0),
        _ => new Thickness(0, 0, 0, 18),
    };

    /// <summary>
    /// 右侧竖向进度条的边距：工具栏停底部时下端抬到工具栏之上，
    /// 停右侧时整条左移到工具条左边，避免滑块压在按钮上。
    /// </summary>
    public Thickness ScrollBarRightMargin => _dockEdge switch
    {
        DockEdge.Right => new Thickness(0, 0, 128, 16),
        DockEdge.Left => new Thickness(0, 0, 0, 16),
        _ => new Thickness(0, 0, 0, 112),
    };

    /// <summary>
    /// 底部横向进度条的边距：工具栏停底部时抬到工具栏之上；
    /// 停侧边时贴底但让开那一侧的工具条。
    /// </summary>
    public Thickness ScrollBarBottomMargin => _dockEdge switch
    {
        DockEdge.Left => new Thickness(124, 0, 34, 16),
        DockEdge.Right => new Thickness(34, 0, 124, 16),
        _ => new Thickness(0, 0, 34, 112),
    };

    /// <summary>
    /// 阅读区为了让开停靠条而留的内边距。
    /// 底部 112（工具条 76 + 外边距 + 页码芯片空间）；侧边 118。
    /// </summary>
    public Thickness ReaderPadding => _dockEdge switch
    {
        DockEdge.Left => new Thickness(118, 0, 0, 0),
        DockEdge.Right => new Thickness(0, 0, 118, 0),
        // 底部停靠：右侧让出常驻进度条（30 + 8），下方让出进度条 + 工具条（76 + 页码芯片）
        _ => new Thickness(0, 0, 38, 150),
    };

    /// <summary>
    /// 停靠条的水平对齐：侧边停靠时贴左 / 贴右（此时宽度由内容决定，形成竖条）；
    /// 底部停靠时横向拉伸（形成横条）。
    /// </summary>
    public Avalonia.Layout.HorizontalAlignment DockHAlign => _dockEdge switch
    {
        DockEdge.Left => Avalonia.Layout.HorizontalAlignment.Left,
        DockEdge.Right => Avalonia.Layout.HorizontalAlignment.Right,
        _ => Avalonia.Layout.HorizontalAlignment.Stretch,
    };

    /// <summary>
    /// 停靠条的垂直对齐：底部停靠时贴底；侧边停靠时纵向拉伸（竖条贯穿可用高度）。
    /// </summary>
    public Avalonia.Layout.VerticalAlignment DockVAlign => _dockEdge == DockEdge.Bottom
        ? Avalonia.Layout.VerticalAlignment.Bottom
        : Avalonia.Layout.VerticalAlignment.Stretch;

    public bool IsDockBottom => _dockEdge == DockEdge.Bottom;
    public bool IsDockLeft => _dockEdge == DockEdge.Left;
    public bool IsDockRight => _dockEdge == DockEdge.Right;
    public bool IsDockVertical => _dockEdge != DockEdge.Bottom;

    private bool _isDockLocked = true;
    public bool IsDockLocked
    {
        get => _isDockLocked;
        set
        {
            if (!SetProperty(ref _isDockLocked, value)) return;
            OnPropertyChanged(nameof(DockLockGlyph));
            OnPropertyChanged(nameof(DockLockCaption));
            SaveLater();
        }
    }

    /// <summary>Segoe 图标：E72E = 锁，E785 = 解锁。</summary>
    public string DockLockGlyph => _isDockLocked ? "\uE72E" : "\uE785";
    public string DockLockCaption => Loc.T(_isDockLocked ? "lock.locked" : "lock.unlocked");

    // ───────────── 语言 / 性能 ─────────────

    /// <summary>当前语言（可能是 Auto）。设置它会立即切换界面语言并持久化。</summary>
    public AppLanguage Language
    {
        get => Loc.Requested;
        set
        {
            if (Loc.Requested == value) return;

            Loc.Set(value);
            _settings.Language = value;
            AppSettingsStore.Save(_settings);

            OnPropertyChanged();
            OnPropertyChanged(nameof(LanguageName));
            Status = Loc.F("status.langSwitched", Loc.NameOf(value));
        }
    }

    /// <summary>语言在选择器 / 更多菜单里的显示名。</summary>
    public string LanguageName => Loc.NameOf(Loc.Requested);

    /// <summary>是否显示右侧 / 底部的常驻阅读进度条。</summary>
    public bool ShowScrollBars
    {
        get => _settings.ShowScrollBars;
        set
        {
            if (_settings.ShowScrollBars == value) return;

            _settings.ShowScrollBars = value;
            AppSettingsStore.Save(_settings);
            OnPropertyChanged();
        }
    }

    /// <summary>性能档位；选择后立即生效（无需重启）。</summary>
    public PerfProfile Performance
    {
        get => PerfPolicy.Requested;
        set
        {
            if (PerfPolicy.Requested == value) return;

            PerfPolicy.Apply(value);
            _settings.PerfProfile = value;
            AppSettingsStore.Save(_settings);

            OnPropertyChanged();
            OnPropertyChanged(nameof(PerformanceLabel));
            OnPropertyChanged(nameof(PerformanceDetail));
            Session?.NotifyPerformanceChanged();
        }
    }

    /// <summary>性能档位显示名（Auto 会括注实际判定结果）。</summary>
    public string PerformanceLabel => PerfPolicy.Requested switch
    {
        PerfProfile.Full => Loc.T("perf.full"),
        PerfProfile.Lite => Loc.T("perf.lite"),
        _ => Loc.T("perf.auto"),
    };

    /// <summary>Auto 时的判定依据，例如"4 核 / 3.9 GB"。</summary>
    public string PerformanceDetail => PerfPolicy.Requested == PerfProfile.Auto
        ? Loc.F("perf.autoHint", PerfPolicy.Effective == PerfProfile.Lite ? Loc.T("perf.lite") : Loc.T("perf.full"))
          + (PerfPolicy.AutoReason.Length > 0 ? $" · {PerfPolicy.AutoReason}" : string.Empty)
        : string.Empty;

    // ───────────── 主题 ─────────────

    private ReaderTheme _theme = ReaderTheme.Paper;
    public ReaderTheme Theme
    {
        get => _theme;
        set
        {
            if (!SetProperty(ref _theme, value)) return;

            var palette = ReaderPalette.From(value);
            ReaderBackground = palette.Background;
            PageChrome = palette.PageChrome;
            IsNightMode = palette.IsDark;

            OnPropertyChanged(nameof(ThemeName));
            OnPropertyChanged(nameof(IsPaperTheme));
            OnPropertyChanged(nameof(IsSepiaTheme));
            OnPropertyChanged(nameof(IsGreenTheme));
            OnPropertyChanged(nameof(IsNightTheme));
            SaveLater();
        }
    }

    /// <summary>当前阅读背景的名称（随界面语言切换）。</summary>
    public string ThemeName => _theme switch
    {
        ReaderTheme.Sepia => Loc.T("theme.sepia"),
        ReaderTheme.Green => Loc.T("theme.green"),
        ReaderTheme.Night => Loc.T("theme.night"),
        _ => Loc.T("theme.paper"),
    };
    public bool IsPaperTheme => _theme == ReaderTheme.Paper;
    public bool IsSepiaTheme => _theme == ReaderTheme.Sepia;
    public bool IsGreenTheme => _theme == ReaderTheme.Green;
    public bool IsNightTheme => _theme == ReaderTheme.Night;

    private Color _readerBackground = ReaderPalette.Paper.Background;
    public Color ReaderBackground
    {
        get => _readerBackground;
        private set => SetProperty(ref _readerBackground, value);
    }

    private Color _pageChrome = Colors.White;
    public Color PageChrome
    {
        get => _pageChrome;
        private set => SetProperty(ref _pageChrome, value);
    }

    private bool _isNightMode;
    public bool IsNightMode
    {
        get => _isNightMode;
        private set => SetProperty(ref _isNightMode, value);
    }

    private bool _isNightUi;
    public bool IsNightUi
    {
        get => _isNightUi;
        set
        {
            if (!SetProperty(ref _isNightUi, value)) return;
            if (Application.Current is { } app)
            {
                app.RequestedThemeVariant = value
                    ? Avalonia.Styling.ThemeVariant.Dark
                    : Avalonia.Styling.ThemeVariant.Light;
            }

            SaveLater();
        }
    }

    // ───────────── 状态栏 ─────────────

    private string? _statusOverride;

    public string Status
    {
        get => _statusOverride ?? Loc.T("status.ready");
        private set
        {
            _statusOverride = value;
            OnPropertyChanged();
        }
    }

    private void PublishStatus(string text) => Status = text;

    /// <summary>供 View 层写状态栏（ViewModel 的 setter 是私有的）。</summary>
    public void SetStatusPublic(string text) => Status = text;

    // ───────────── 撤销 ─────────────

    /// <summary>撤销栈是否有内容（工具栏撤销按钮的可用状态）。</summary>
    public bool CanUndo => _session?.CanUndo == true;

    /// <summary>撤销上一笔，并立刻把改动排进自动保存。</summary>
    public void Undo()
    {
        if (_session is null) return;

        if (!_session.CanUndo)
        {
            PublishStatus(Loc.T("status.undoEmpty"));
            return;
        }

        _session.Undo();
        MarkInkDirty();
        PublishStatus(Loc.T("status.undone"));
        OnPropertyChanged(nameof(CanUndo));
    }

    /// <summary>选中文字后复制到剪贴板（选择工具松手时调用）。</summary>
    public async void CopySelection(string text, Avalonia.Input.Platform.IClipboard? clipboard)
    {
        if (string.IsNullOrEmpty(text))
        {
            PublishStatus(Loc.T("status.nothingSelected"));
            return;
        }

        try
        {
            if (clipboard is not null)
                await clipboard.SetTextAsync(text);
        }
        catch
        {
            // 剪贴板被别的进程占用时静默失败，仍给出提示
        }

        PublishStatus(Loc.F("status.copied", text.Length));
    }

    /// <summary>滚动进度（0..1），右侧与底部指示条绑定。</summary>
    public double ScrollProgress => _scrollProgress;

    /// <summary>由画布在视口/滚动变化时回调，刷新进度条位置。</summary>
    public void SyncScrollProgress(double progress)
    {
        double clamped = Math.Clamp(progress, 0, 1);
        if (Math.Abs(clamped - _scrollProgress) < 0.0002) return;

        _scrollProgress = clamped;
        OnPropertyChanged(nameof(ScrollProgress));
        OnPropertyChanged(nameof(ScrollPercentLabel));
    }

    private double _scrollProgress;

    /// <summary>进度条上的百分比文字。</summary>
    public string ScrollPercentLabel => $"{Math.Round(ScrollProgress * 100)}%";

    /// <summary>拖动进度条：跳转到文档的对应位置（0..1）。</summary>
    public void SeekScrollProgress(double progress)
    {
        _session?.SeekProgress(progress);
    }

    /// <summary>设置变化（语言/性能）后让会话重建缓存。</summary>
    public void NotifyPerformanceChanged()
    {
        Session?.NotifyPerformanceChanged();
    }

    private void SaveLater()
    {
        _settings.PenColor = PenColor;
        _settings.PenWidth = PenWidth;
        _settings.HighlighterColor = HighlighterColor;
        _settings.HighlighterWidth = HighlighterWidth;
        _settings.HighlighterOpacity = HighlighterOpacity;
        _settings.HighlighterBlend = HighlighterBlend;
        _settings.HighlighterTextMask = HighlighterTextMask;
        _settings.EraserSize = EraserSize;
        _settings.DockEdge = DockEdge;
        _settings.DockLocked = IsDockLocked;
        _settings.Theme = Theme;
        _settings.IsDarkUi = IsNightUi;
        _settings.Zoom = Zoom;
        AppSettingsStore.Save(_settings);
    }

    // ───────────── 批注持久化 ─────────────

    /// <summary>一笔完成后调用：标记脏并启动 1.2 秒防抖自动保存。</summary>
    public void MarkInkDirty()
    {
        if (_session is null) return;
        _dirty = true;

        _autoSaveTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
        _autoSaveTimer.Tick -= OnAutoSaveTick;
        _autoSaveTimer.Tick += OnAutoSaveTick;
        _autoSaveTimer.Stop();
        _autoSaveTimer.Start();
    }

    private void OnAutoSaveTick(object? sender, EventArgs e)
    {
        _autoSaveTimer?.Stop();
        FlushInk();
    }

    /// <summary>立即写盘（切换文档 / 退出 / 手动保存时调用）。</summary>
    public async void FlushInk()
    {
        if (!_dirty || _session is null) return;
        _dirty = false;

        var session = _session;
        session.Ink.Touch();
        await InkStore.SaveAsync(session.FilePath, session.Ink).ConfigureAwait(false);
    }

    public void OnWindowOpened()
    {
        PublishStatus(Loc.T("status.readyHint"));

        _ = Task.Run(() =>
        {
            // 文件关联注册（幂等）；失败不打扰用户，只在状态栏提示
            bool ok = FileAssociation.Register(includePdf: true);
            if (!ok)
                Dispatcher.UIThread.Post(() => PublishStatus("文件关联注册失败（可能被安全软件拦截），不影响使用"));
        });
    }

    public void Dispose()
    {
        _autoSaveTimer?.Stop();
        _autoSaveTimer = null;
        FlushInk();
        _session?.Dispose();
    }
}