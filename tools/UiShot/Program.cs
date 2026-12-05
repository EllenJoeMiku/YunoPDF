using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SkiaSharp;

// Headless + Skia 离屏渲染，把各窗口截图成 PNG。
// 用途：没有显示器的环境下验证 UI 布局与视觉效果。
internal static class Program
{
    private static string OutDir = "";

    public static void Main(string[] args)
    {
        OutDir = args.Length > 0 ? args[0] : Path.Combine(AppContext.BaseDirectory, "shots");
        Directory.CreateDirectory(OutDir);

        string pdf = MakeSamplePdf();
        Console.WriteLine("sample: " + pdf);

        AppBuilder.Configure<YunoPDF.App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .WithInterFont()
            .SetupWithoutStarting();

        ShotMainEmpty();
        ShotMainWithDocument(pdf);
        ShotBrushPanel();
        ShotPageJump();
        ShotAbout();
        ShotMoreMenu();
        ShotLanguage();
        ShotPerformance();

        Console.WriteLine("done -> " + OutDir);
    }

    private static void Pump(int frames = 6)
    {
        for (int i = 0; i < frames; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }

        Dispatcher.UIThread.RunJobs();
    }

    private static void Capture(Window w, string name, int width, int height)
    {
        w.Width = width;
        w.Height = height;
        w.Show();
        Pump(10);

        using var frame = w.CaptureRenderedFrame();
        if (frame is null)
        {
            Console.WriteLine("!! null frame: " + name);
            w.Close();
            return;
        }

        frame.Save(Path.Combine(OutDir, name + ".png"));
        Console.WriteLine($"saved {name}: {frame.PixelSize.Width}x{frame.PixelSize.Height}");
        w.Close();
        Pump(2);
    }

    private static void ShotMainEmpty()
        => Capture(new YunoPDF.Views.MainWindow
        {
            DataContext = new YunoPDF.ViewModels.MainViewModel(new YunoPDF.Models.AppSettings()),
        }, "01-main-empty", 1280, 860);

    private static void ShotMainWithDocument(string pdf)
    {
        var vm = new YunoPDF.ViewModels.MainViewModel(new YunoPDF.Models.AppSettings());
        var win = new YunoPDF.Views.MainWindow { DataContext = vm };

        win.Show();
        Pump(4);

        vm.OpenDocumentSync(pdf);
        Pump(50);

        win.Width = 1280;
        win.Height = 860;
        Pump(40);

        Console.WriteLine("  pages=" + vm.PageCount + " status=" + vm.Status);

        using (var frame = win.CaptureRenderedFrame())
        {
            frame?.Save(Path.Combine(OutDir, "02-main-document.png"));
            Console.WriteLine("saved 02-main-document " + frame?.PixelSize);
        }

        var session = vm.Session;
        if (session is not null)
        {
            // 一条水性笔曲线 + 一道荧光笔高亮
            session.BeginStroke(YunoPDF.Models.InkTool.Pen, 0xFF1E88E5, 3.4, 1.0, "Multiply", true);
            for (int i = 0; i < 96; i++)
            {
                double t = i / 95.0;
                session.ExtendStroke(new SKPoint(
                    (float)(58 + t * 430),
                    (float)(196 + Math.Sin(t * Math.PI * 3.2) * 40 + t * 18)),
                    0.35f + (float)(t * 0.5));
            }
            session.CommitStroke();

            session.BeginStroke(YunoPDF.Models.InkTool.Highlighter, 0xFFFFD54F, 17, 0.42, "Multiply", false);
            for (int i = 0; i < 26; i++)
                session.ExtendStroke(new SKPoint((float)(64 + i * 15), 330f));
            session.CommitStroke();

            Pump(14);
            using var inkFrame = win.CaptureRenderedFrame();
            inkFrame?.Save(Path.Combine(OutDir, "03-main-ink.png"));
            Console.WriteLine("saved 03-main-ink " + inkFrame?.PixelSize);

            // 侧边停靠：验证竖条布局
            vm.DockEdge = YunoPDF.Models.DockEdge.Left;
            vm.IsDockLocked = false;
            Pump(24);
            using var leftFrame = win.CaptureRenderedFrame();
            leftFrame?.Save(Path.Combine(OutDir, "02b-dock-left.png"));
            Console.WriteLine("saved 02b-dock-left " + leftFrame?.PixelSize);

            DumpLayout(win);

            vm.DockEdge = YunoPDF.Models.DockEdge.Bottom;
            vm.IsDockLocked = true;
            Pump(10);
        }

        win.Close();
        Pump(2);
    }

    private static void DumpLayout(Visual root, int depth = 0)
    {
        foreach (var child in root.GetVisualChildren())
        {
            if (child is Control c && (!string.IsNullOrEmpty(c.Name) || c is YunoPDF.Controls.ToolButton))
            {
                var tl = c.TranslatePoint(new Point(0, 0), (Visual)root);
                var br = c.TranslatePoint(new Point(c.Bounds.Width, c.Bounds.Height), (Visual)root);

                string label = c.Name ?? c.GetType().Name;
                if (c is YunoPDF.Controls.ToolButton tb) label += $"[{tb.Caption}]";

                if (tl is { } a && br is { } b)
                {
                    Console.WriteLine(
                        $"LAYOUT {new string(' ', depth * 2)}{label,-22} " +
                        $"x={a.X,6:0} y={a.Y,5:0} w={b.X - a.X,5:0} h={b.Y - a.Y,4:0} vis={c.IsVisible}");
                }
            }

            DumpLayout(child, depth + 1);
        }
    }

    private static void ShotBrushPanel()
    {
        var vm = new YunoPDF.ViewModels.MainViewModel(new YunoPDF.Models.AppSettings());
        Capture(new YunoPDF.Views.BrushSettingsWindow(vm, YunoPDF.Models.InkTool.Pen), "04-brush-pen", 420, 660);
        Capture(new YunoPDF.Views.BrushSettingsWindow(vm, YunoPDF.Models.InkTool.Highlighter), "05-brush-highlighter", 420, 720);
        Capture(new YunoPDF.Views.EraserSettingsWindow(vm), "04b-eraser", 400, 470);
    }

    private static void ShotPageJump()
        => Capture(new YunoPDF.Views.PageJumpWindow(
            new YunoPDF.ViewModels.MainViewModel(new YunoPDF.Models.AppSettings())), "06-page-jump", 360, 560);

    private static void ShotAbout() => Capture(new YunoPDF.Views.AboutWindow(), "07-about", 880, 720);

    private static void ShotLanguage()
        => Capture(new YunoPDF.Views.LanguageWindow(
            new YunoPDF.ViewModels.MainViewModel(new YunoPDF.Models.AppSettings())), "09-language", 360, 480);

    private static void ShotPerformance()
        => Capture(new YunoPDF.Views.PerformanceWindow(
            new YunoPDF.ViewModels.MainViewModel(new YunoPDF.Models.AppSettings())), "10-performance", 380, 470);

    private static void ShotMoreMenu()
    {
        var vm = new YunoPDF.ViewModels.MainViewModel(new YunoPDF.Models.AppSettings());
        var owner = new YunoPDF.Views.MainWindow { DataContext = vm };
        owner.Show();
        Pump(2);

        Capture(new YunoPDF.Views.MoreMenuWindow(vm, owner), "08-more", 320, 450);

        owner.Close();
        Pump(2);
    }

    /// <summary>生成带中文正文的 8 页样例 PDF。</summary>
    private static string MakeSamplePdf()
    {
        string path = Path.Combine(OutDir, "sample.pdf");
        if (File.Exists(path)) return path;

        var typeface = SKTypeface.FromFamilyName("Microsoft YaHei")
                       ?? SKTypeface.FromFamilyName("SimSun")
                       ?? SKTypeface.Default;

        string[] pages =
        {
            "第一章 · 触屏阅读的基本姿势",
            "双指捏合缩放时以两指中心为锚点；拇指与食指之间的距离决定缩放倍率，松手后画布停在当前倍率。",
            "单指左右滑动是平移而不是翻页 —— 阅读时手指经常会碰到屏幕，把轻扫当翻页会误翻到不想要的页面。",
            "翻页需要双指或三指快速横滑：位移超过 110 DIP 且速度足够快才触发，慢速拖动只当作平移。",
            "批注模式下第二根手指落下会立刻撤回刚刚画出的笔画并切换为平移，用来吸收掌侧先触屏的误触。",
            "荧光笔使用正片叠底混合，压住黑色文字时仍然可读；配合仅文字下方遮罩，笔画不会溢出到行间距。",
            "所有笔迹与 PDF 原文分开存放，关闭文档时自动写入同名 .yunoink 文件，可以单独备份与同步。",
            "需要分享时用「另存为带笔迹的 PDF」把笔迹写成真正的 PDF 矢量路径，对方用任何阅读器都能看到。",
        };

        using var doc = SKDocument.CreatePdf(path);
        foreach (string text in pages)
        {
            var canvas = doc.BeginPage(595, 842);
            canvas.Clear(SKColors.White);
            DrawPage(canvas, text, typeface);
            doc.EndPage();
        }

        doc.Close();
        return path;
    }

    private static void DrawPage(SKCanvas canvas, string text, SKTypeface typeface)
    {
        using var titlePaint = new SKPaint { Color = new SKColor(0x1B, 0x1B, 0x1F), IsAntialias = true };
        using var bodyPaint = new SKPaint { Color = new SKColor(0x33, 0x33, 0x3A), IsAntialias = true };
        using var titleFont = new SKFont(typeface, 22);
        using var bodyFont = new SKFont(typeface, 14);

        bool isTitle = text.StartsWith("第", StringComparison.Ordinal);
        canvas.DrawText(text, 60, 108, isTitle ? titleFont : bodyFont, isTitle ? titlePaint : bodyPaint);

        // 正文用灰条模拟，避免每页都重复同一句话（同时便于验证荧光笔遮罩）
        using var rule = new SKPaint { Color = new SKColor(0x00, 0x00, 0x00, 0x10), IsAntialias = true };
        float y = isTitle ? 156 : 140;
        var rnd = new Random(text.Length);

        while (y < 770)
        {
            float w = 60 + (float)rnd.NextDouble() * 330;
            canvas.DrawRoundRect(new SKRect(60, y, 60 + w, y + 6), 3, 3, rule);
            y += 25;
        }
    }
}