using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using YunoPDF.ViewModels;
using YunoPDF.Views;

// 真实 Win32 后端 GUI 自检：创建窗口 → 跑若干帧 → 离屏渲染一张 → 自动退出。
// 结果写文件，避免 GUI 进程占住父进程 stdout 管道导致调用方挂起。
internal static class Program
{
    private static string LogPath = "";
    private static bool _inkDrawn;

    private static void Log(string s)
    {
        try { File.AppendAllText(LogPath, s + Environment.NewLine); } catch { }
    }

    [STAThread]
    public static int Main(string[] args)
    {
        LogPath = args.FirstOrDefault() ?? Path.Combine(AppContext.BaseDirectory, "startup.log");
        File.WriteAllText(LogPath, "");

        string pdf = args.Skip(1).FirstOrDefault() ?? "";
        Log("start=" + DateTimeOffset.Now.ToString("O"));

        try
        {
            AppBuilder.Configure<YunoPDF.App>()
                .UsePlatformDetect()
                .WithInterFont()
                .SetupWithLifetime(new ClassicDesktopStyleApplicationLifetime
                {
                    ShutdownMode = ShutdownMode.OnExplicitShutdown,
                });

            Log("avalonia ready");

            var vm = new MainViewModel(new YunoPDF.Models.AppSettings());
            var win = new MainWindow { DataContext = vm };
            win.Show();
            Log($"shown hwnd={win.TryGetPlatformHandle()?.Handle.ToString("X") ?? "null"}");

            var lifetime = (ClassicDesktopStyleApplicationLifetime)Application.Current!.ApplicationLifetime!;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            int ticks = 0;

            timer.Tick += (_, _) =>
            {
                ticks++;
                Log($"tick{ticks} scaling={win.RenderScaling:0.00} " +
                    $"client={win.ClientSize.Width:0}x{win.ClientSize.Height:0} " +
                    $"transparency={win.ActualTransparencyLevel}");

                if (ticks == 2 && !string.IsNullOrEmpty(pdf) && File.Exists(pdf))
                {
                    vm.OpenDocumentSync(pdf);
                    Log($"opened pages={vm.PageCount} status={vm.Status}");
                }

                // 笔迹与纸面对齐验证：在页面 pt 坐标的已知位置画一笔，
                // 记录它"应该出现在屏幕的哪里"，供外部脚本比对渲染结果。
                // 这条只有真实 DPI（1.5×）下才会暴露重复缩放问题。
                if (ticks == 3 && vm.Session is { } ink && !_inkDrawn)
                {
                    _inkDrawn = true;
                    ink.BeginStroke(YunoPDF.Models.InkTool.Pen, 0xFFE5484D, 12, 1.0, "Multiply", true, 0);
                    foreach (var (px, py) in new[] { (100f, 120f), (200f, 160f), (300f, 200f), (400f, 240f) })
                        ink.ExtendStroke(new SkiaSharp.SKPoint(px, py));
                    ink.CommitStroke();

                    var a = ink.PageToScreen(0, new SkiaSharp.SKPoint(100, 120));
                    var b = ink.PageToScreen(0, new SkiaSharp.SKPoint(400, 240));
                    Log($"ink-expect page(100,120)->screen({a.X:0.0},{a.Y:0.0}) page(400,240)->screen({b.X:0.0},{b.Y:0.0}) zoom={ink.Zoom:0.000} pan=({ink.Pan.X:0.0},{ink.Pan.Y:0.0})");

                    // 急转弯锯齿（回归用）：轮廓填充法在这种自相交处会被非零环绕规则挖空，
                    // 描边法不会。这段笔迹专门用来验证"空心"缺陷不再出现。
                    ink.BeginStroke(YunoPDF.Models.InkTool.Pen, 0xFF137A3F, 14, 1.0, "Multiply", true, 0);
                    foreach (var (px, py) in new[]
                             {
                                 (110f, 430f), (170f, 390f), (110f, 350f), (170f, 310f),
                                 (110f, 270f), (170f, 230f), (110f, 190f),
                             })
                        ink.ExtendStroke(new SkiaSharp.SKPoint(px, py));
                    ink.CommitStroke();
                    var c = ink.PageToScreen(0, new SkiaSharp.SKPoint(110, 430));
                    var d = ink.PageToScreen(0, new SkiaSharp.SKPoint(110, 190));
                    Log($"zigzag-expect page(110,430)->screen({c.X:0.0},{c.Y:0.0}) page(110,190)->screen({d.X:0.0},{d.Y:0.0})");

                    // 荧光笔（半透明 Multiply）：验证 mask 裁剪不会再吞掉整笔。
                    ink.BeginStroke(YunoPDF.Models.InkTool.Highlighter, 0xFFFFD54F, 18, 0.42, "Multiply", true, 0);
                    foreach (var (px, py) in new[] { (460f, 100f), (560f, 160f), (460f, 220f) })
                        ink.ExtendStroke(new SkiaSharp.SKPoint(px, py));
                    ink.CommitStroke();
                    var e = ink.PageToScreen(0, new SkiaSharp.SKPoint(460, 100));
                    Log($"highlighter-expect page(460,100)->screen({e.X:0.0},{e.Y:0.0})");
                }

                if (ticks < 4) return;

                timer.Stop();

                try
                {
                    // 关键：位图必须是"物理像素"尺寸 + 对应 DPI。
                    // 若用 ClientSize(DIP) 作为像素尺寸并固定 96 DPI，
                    // 渲染器仍按 RenderScaling(1.5) 缩放内容，画面只会画进左上 2/3，
                    // 右侧/下方被裁 —— 那会被误读成"页面偏右"。
                    double scaling = win.RenderScaling;
                    var size = new PixelSize(
                        Math.Max(1, (int)Math.Round(win.ClientSize.Width * scaling)),
                        Math.Max(1, (int)Math.Round(win.ClientSize.Height * scaling)));
                    var dpi = new Vector(96 * scaling, 96 * scaling);

                    using var rtb = new Avalonia.Media.Imaging.RenderTargetBitmap(size, dpi);
                    rtb.Render(win);

                    string shot = Path.Combine(Path.GetDirectoryName(LogPath)!, "gui-real.png");
                    rtb.Save(shot);
                    Log($"rendered {shot} {size} @{scaling:0.00}x");

                    // 连续滚动验证：滚到第 1 页 3/4 处，应当能同时看到"第 1 页尾部 + 页间隙 + 第 2 页头部"
                    if (vm.Session is { } s && s.PageCount > 1)
                    {
                        var r0 = s.GetPageRect(0);
                        s.SetScrollY(-(r0.Top + r0.Height * 0.72), win.ClientSize);
                        Log($"scrolled to y={s.Pan.Y:0}（第 1 页高 {r0.Height:0}，视口 {s.Viewport.Height:0}）");

                        using var rtb2 = new Avalonia.Media.Imaging.RenderTargetBitmap(size, dpi);
                        rtb2.Render(win);
                        string shot2 = Path.Combine(Path.GetDirectoryName(LogPath)!, "gui-scrolled.png");
                        rtb2.Save(shot2);
                        Log($"rendered {shot2}");
                    }
                }
                catch (Exception ex)
                {
                    Log("render failed: " + ex.Message);
                }

                Log("closing");
                win.Close();
                Dispatcher.UIThread.Post(() => lifetime.Shutdown(0), DispatcherPriority.Background);
            };

            timer.Start();
            int code = lifetime.Start(args);
            Log("exit=" + code);
            return code;
        }
        catch (Exception ex)
        {
            Log("FATAL: " + ex);
            return 1;
        }
    }
}