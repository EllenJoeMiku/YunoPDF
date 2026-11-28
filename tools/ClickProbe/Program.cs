using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

// 诊断：追踪一次点击在窗口上的完整路由，找出 Click 为何不触发。
internal static class Program
{
    public static int Main(string[] args)
    {
        AppBuilder.Configure<YunoPDF.App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .WithInterFont()
            .SetupWithoutStarting();

        string outDir = args.Length > 0 ? args[0] : ".";
        Directory.CreateDirectory(outDir);

        var vm = new YunoPDF.ViewModels.MainViewModel(new YunoPDF.Models.AppSettings());
        var win = new YunoPDF.Views.MainWindow { DataContext = vm };
        win.Width = 1280;
        win.Height = 860;
        win.Show();
        Pump(10);

        string pdf = MakeSamplePdf(outDir);
        vm.OpenDocumentSync(pdf);
        Pump(40);

        var pen = Find<YunoPDF.Controls.ToolButton>(win, "PenButton")
                  ?? throw new InvalidOperationException("PenButton not found");
        var next = Find<Button>(win, "NextButton")!;
        var theme = Find<Button>(win, "ThemeButton")!;

        // ── 路由追踪 ────────────────────────────────────────────────
        void Trace(string tag, Interactive target)
        {
            target.AddHandler(InputElement.PointerPressedEvent,
                (_, e) => Console.WriteLine($"  {tag} Tunnel Press  src={Name(e.Source as Visual)} handled={e.Handled}"),
                RoutingStrategies.Tunnel, handledEventsToo: true);
            target.AddHandler(InputElement.PointerPressedEvent,
                (_, e) => Console.WriteLine($"  {tag} Bubble Press  src={Name(e.Source as Visual)} handled={e.Handled}"),
                RoutingStrategies.Bubble, handledEventsToo: true);
            target.AddHandler(InputElement.PointerReleasedEvent,
                (_, e) => Console.WriteLine($"  {tag} Tunnel Release handled={e.Handled}"),
                RoutingStrategies.Tunnel, handledEventsToo: true);
            target.AddHandler(InputElement.PointerReleasedEvent,
                (_, e) => Console.WriteLine($"  {tag} Bubble Release handled={e.Handled}"),
                RoutingStrategies.Bubble, handledEventsToo: true);
        }

        Trace("WIN", win);

        int penClicks = 0, nextClicks = 0, themeClicks = 0;
        pen.Click += (_, _) => { penClicks++; Console.WriteLine("  >>> PenButton.Click"); };
        next.Click += (_, _) => { nextClicks++; Console.WriteLine("  >>> NextButton.Click"); };
        theme.Click += (_, _) => { themeClicks++; Console.WriteLine("  >>> ThemeButton.Click"); };

        Console.WriteLine("=== 点 PenButton ===");
        Tap(win, Center(pen, win));

        Console.WriteLine("=== 点 ThemeButton（标题栏里的普通按钮） ===");
        Tap(win, Center(theme, win));

        // 直接用 RaiseEvent 绕开命中测试，验证事件处理链本身是通的
        Console.WriteLine("=== RaiseEvent 直接触发 PenButton.Click ===");
        pen.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump(3);

        Console.WriteLine($"clicks: pen={penClicks} next={nextClicks} theme={themeClicks}");
        Console.WriteLine($"vm.CurrentTool={vm.CurrentTool}  theme={vm.Theme}");

        return 0;
    }

    private static string MakeSamplePdf(string dir)
    {
        string path = Path.Combine(dir, "probe.pdf");
        if (File.Exists(path)) return path;

        var tf = SkiaSharp.SKTypeface.FromFamilyName("Microsoft YaHei") ?? SkiaSharp.SKTypeface.Default;
        using var doc = SkiaSharp.SKDocument.CreatePdf(path);
        for (int i = 0; i < 6; i++)
        {
            var c = doc.BeginPage(595, 842);
            c.Clear(SkiaSharp.SKColors.White);
            using var paint = new SkiaSharp.SKPaint { Color = SkiaSharp.SKColors.Black, IsAntialias = true };
            using var font = new SkiaSharp.SKFont(tf, 22);
            c.DrawText($"第 {i + 1} 页", 60, 110, font, paint);
            doc.EndPage();
        }

        doc.Close();
        return path;
    }

    private static void Tap(Window win, Point p)
    {
        Console.WriteLine($"  point=({p.X:0},{p.Y:0}) hit={Name(win.InputHitTest(p) as Visual)}");
        win.MouseDown(p, MouseButton.Left);
        Pump(2);
        win.MouseUp(p, MouseButton.Left);
        Pump(3);
    }

    private static string Name(Visual? v)
        => v switch
        {
            null => "null",
            Control c => string.IsNullOrEmpty(c.Name) ? c.GetType().Name : $"{c.GetType().Name}#{c.Name}",
            _ => v.GetType().Name,
        };

    private static T? Find<T>(Visual root, string name) where T : Control
    {
        foreach (var v in root.GetVisualDescendants())
            if (v is T t && t.Name == name)
                return t;
        return null;
    }

    private static Point Center(Control c, Window win)
        => c.TranslatePoint(new Point(c.Bounds.Width / 2, c.Bounds.Height / 2), win) ?? default;

    private static void Pump(int frames = 5)
    {
        for (int i = 0; i < frames; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }

        Dispatcher.UIThread.RunJobs();
    }
}