using Avalonia;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using YunoPDF.Ink;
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
        }
    }

    public bool HasDocument => _session is not null;

    public int PageCount => _session?.PageCount ?? 0;

    public string Title => _session?.Backend.GetTitle() is { Length: > 0 } t
        ? t
        : _session is null ? "YunoPDF" : Path.GetFileNameWithoutExtension(_session.FilePath);

    public string FileLabel => _session is null ? "尚未打开文档" : Path.GetFileName(_session.FilePath);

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
            PublishStatus("正在打开…");
            var bytes = await File.ReadAllBytesAsync(path).ConfigureAwait(false);

            var backend = await Task.Run(() => (IPdfBackend)new PdfiumBackend(bytes)).ConfigureAwait(false);
            var ink = InkStore.Load(path, bytes);

            var session = new DocumentSession(path, bytes, backend, ink, cacheBudget: 512L * 1024 * 1024);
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
                    PublishStatus("批注文件与当前 PDF 不匹配（可能替换过文件），已按页码载入，请留意");
                else
                    PublishStatus($"已打开 {Path.GetFileName(path)}，共 {session.PageCount} 页");

                DocumentOpened?.Invoke();
            });
        }
        catch (Exception ex)
        {
            await Dispatcher.UIThread.InvokeAsync(() => PublishStatus($"打开失败：{ex.Message}"));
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
            PublishStatus("正在打开…");

            byte[] bytes = File.ReadAllBytes(path);
            var backend = new PdfiumBackend(bytes);
            var ink = InkStore.Load(path, bytes);

            var session = new DocumentSession(path, bytes, backend, ink, cacheBudget: 512L * 1024 * 1024);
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
                ? "批注文件与当前 PDF 不匹配（可能替换过文件），已按页码载入，请留意"
                : $"已打开 {Path.GetFileName(path)}，共 {session.PageCount} 页");

            DocumentOpened?.Invoke();
        }
        catch (Exception ex)
        {
            PublishStatus($"打开失败：{ex.Message}");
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
            OnPropertyChanged(nameof(IsAnnotationMode));
            OnPropertyChanged(nameof(ToolHint));
        }
    }

    public bool IsPenTool => _currentTool == InkTool.Pen;
    public bool IsHighlighterTool => _currentTool == InkTool.Highlighter;
    public bool IsEraserTool => _currentTool == InkTool.Eraser;
    public bool IsHandTool => _currentTool == InkTool.Hand;

    /// <summary>批注模式 = 任一绘制工具被选中（手形拖动不属于批注）。</summary>
    public bool IsAnnotationMode => _currentTool is InkTool.Pen or InkTool.Highlighter or InkTool.Eraser;

    public string ToolHint => _currentTool switch
    {
        InkTool.Pen => "水性笔：单指书写 · 双指平移",
        InkTool.Highlighter => "荧光笔：单指涂抹 · 双指平移",
        InkTool.Eraser => "橡皮：划过即可擦除笔画",
        InkTool.Hand => "拖动模式：单指拖动画布 · 双指缩放",
        _ => "阅读模式：单指上下滚动 · 双指缩放 · 多指横滑翻页",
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
    /// 阅读区为了让开停靠条而留的内边距。
    /// 底部 112（工具条 76 + 外边距 + 页码芯片空间）；侧边 118。
    /// </summary>
    public Thickness ReaderPadding => _dockEdge switch
    {
        DockEdge.Left => new Thickness(118, 0, 0, 0),
        DockEdge.Right => new Thickness(0, 0, 118, 0),
        _ => new Thickness(0, 0, 0, 112),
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
    public string DockLockCaption => _isDockLocked ? "已锁定" : "可拖动";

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

    public string ThemeName => ReaderPalette.From(_theme).Name;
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

    private string _status = "就绪";
    public string Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    private void PublishStatus(string text) => Status = text;

    /// <summary>供 View 层写状态栏（ViewModel 的 setter 是私有的）。</summary>
    public void SetStatusPublic(string text) => Status = text;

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
        PublishStatus("准备就绪 · 工具栏默认锁定在底部");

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