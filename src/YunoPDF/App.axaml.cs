using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using YunoPDF.Models;
using YunoPDF.Services;
using YunoPDF.ViewModels;
using YunoPDF.Views;

namespace YunoPDF;

public partial class App : Application
{
    /// <summary>启动参数中携带的 PDF 路径（双击关联文件时由 Program.Main 填入）。</summary>
    public static string[] StartupDocuments { get; set; } = Array.Empty<string>();

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        // 全局异常兜底：触屏设备上崩溃最难排查，至少把信息存下来
        AppDomain.CurrentDomain.UnhandledException += (_, e) => CrashLog.Write(e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => CrashLog.Write(e.Exception);

        try
        {
            Bootstrap();
        }
        catch (Exception ex)
        {
            // 启动阶段崩溃：写日志 + 弹一个最小提示，而不是静默消失
            CrashLog.Write(ex);
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void Bootstrap()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            return;

        AppSettings settings = AppSettingsStore.Load();

        // 语言：设置里默认 Auto（跟随 Windows 显示语言）。必须在建窗口之前定下来，
        // 否则首帧会先用中文渲染再被刷新，看起来像闪一下。
        Localization.Loc.Set(settings.Language);

        // 性能档位：Auto 时按核心数/内存判一次，老设备静默降级；必须在建 session 之前，
        // 因为页位图缓存与墨迹层上限都读它的静态开关。
        PerfPolicy.Apply(settings.PerfProfile);

        // 恢复上次窗口尺寸（不恢复最大化：小屏平板上容易出问题）
        var vm = new MainViewModel(settings);
        var window = new MainWindow
        {
            DataContext = vm,
            Width = Math.Max(760, settings.WindowWidth),
            Height = Math.Max(560, settings.WindowHeight),
        };

        desktop.MainWindow = window;
        desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;

        // 文件关联：命令行带 .pdf 就直接打开；否则恢复上次文档
        string? first = StartupDocuments.FirstOrDefault();
        if (!string.IsNullOrEmpty(first))
        {
            vm.OpenDocumentFromPath(first);
        }
        else if (settings.RestoreLastDocument
                 && !string.IsNullOrEmpty(settings.LastDocumentPath)
                 && File.Exists(settings.LastDocumentPath))
        {
            vm.OpenDocumentFromPath(settings.LastDocumentPath);
        }

        // 第二实例转发过来的打开请求
        SingleInstance.ActivationReceived += files =>
        {
            string? path = files.FirstOrDefault(File.Exists);
            if (path is null) return;

            if (window.WindowState == WindowState.Minimized)
                window.WindowState = WindowState.Normal;

            window.Activate();
            vm.OpenDocumentFromPath(path);
        };

        window.Closed += (_, _) => SaveWindowState(settings, window);
    }

    /// <summary>关闭时保存窗口尺寸与当前文档，下次启动恢复。</summary>
    private static void SaveWindowState(AppSettings settings, Window window)
    {
        if (window.WindowState == WindowState.Normal)
        {
            settings.WindowWidth = window.Width;
            settings.WindowHeight = window.Height;
        }

        settings.WindowMaximized = window.WindowState == WindowState.Maximized;
        AppSettingsStore.Save(settings);
    }
}

/// <summary>把未处理异常写到 <c>%LOCALAPPDATA%\YunoPDF\crash.log</c>，方便用户反馈。</summary>
internal static class CrashLog
{
    public static void Write(Exception? ex)
    {
        if (ex == null) return;

        try
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "YunoPDF");
            Directory.CreateDirectory(dir);

            File.AppendAllText(Path.Combine(dir, "crash.log"),
                $"[{DateTimeOffset.Now:O}] {Environment.ProcessPath}{Environment.NewLine}{ex}{Environment.NewLine}{Environment.NewLine}");
        }
        catch
        {
            // 日志写入失败不能再次抛异常
        }
    }
}