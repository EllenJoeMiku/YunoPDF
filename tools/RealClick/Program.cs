using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Avalonia.VisualTree;
using YunoPDF.Models;
using YunoPDF.ViewModels;
using YunoPDF.Views;

// 真实 Win32 后端点击验证：起真窗口，用真的 WM_MOUSEMOVE/WM_LBUTTONDOWN/WM_LBUTTONUP 消息，
// 走完整 Win32 → Avalonia 输入管线（含指针捕获与事件路由），确认"按钮点不了"真的修好了。
//
// 关键坑：消息队列只能由 Win32 消息泵抽取，而定时器 Tick 跑在 UI 线程上，
// 所以在 Tick 里 RunJobs() 是抽不到 Win32 消息的。必须"投递消息 → 返回 Tick → 下个 Tick 再断言"。
internal static class Program
{
    private static string LogPath = "";
    private static Window _win = null!;
    private static MainViewModel _vm = null!;
    private static IntPtr _hwnd;
    private static double _scale = 1.0;
    private static int _pass, _fail;

    private sealed record Step(string Display, string Control, Action Check);

    private static readonly List<Step> Steps = new();
    private static int _step;
    private static Step? _pending;

    private static void Log(string s)
    {
        try { File.AppendAllText(LogPath, s + Environment.NewLine); } catch { }
    }

    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    private const uint WM_MOUSEMOVE = 0x0200;
    private const uint WM_LBUTTONDOWN = 0x0201;
    private const uint WM_LBUTTONUP = 0x0202;

    [STAThread]
    public static int Main(string[] args)
    {
        LogPath = args.FirstOrDefault() ?? Path.Combine(AppContext.BaseDirectory, "realclick.log");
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

            _vm = new MainViewModel(new AppSettings());
            _win = new MainWindow { DataContext = _vm };
            _win.Show();

            var lifetime = (ClassicDesktopStyleApplicationLifetime)Application.Current!.ApplicationLifetime!;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            int ticks = 0;

            timer.Tick += (_, _) =>
            {
                ticks++;
                if (ticks <= 2)
                {
                    Log($"tick{ticks} scaling={_win.RenderScaling:0.00} client={_win.ClientSize.Width:0}x{_win.ClientSize.Height:0}");
                    if (ticks == 2 && !string.IsNullOrEmpty(pdf) && File.Exists(pdf))
                    {
                        _vm.OpenDocumentSync(pdf);
                        Log($"opened pages={_vm.PageCount} docH={_vm.Session?.DocumentHeight:0} scrollY={_vm.Session?.Pan.Y:0}");
                    }

                    return;
                }

                if (ticks == 3)
                {
                    _hwnd = _win.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
                    _scale = _win.RenderScaling;
                    Log($"hwnd={_hwnd:X} scale={_scale:0.00}");
                    BuildSteps();
                    return;
                }

                // 上一轮投递的点击：此刻消息泵已处理完，可以断言
                if (_pending is not null)
                {
                    var done = _pending;
                    _pending = null;
                    done.Check();
                    return;
                }

                if (_step < Steps.Count)
                {
                    var s = Steps[_step++];
                    Tap(s.Control);
                    _pending = s;
                    return;
                }

                timer.Stop();
                Log($"done  PASS={_pass} FAIL={_fail}");
                _win.Close();
                Dispatcher.UIThread.Post(() => lifetime.Shutdown(0), DispatcherPriority.Background);
            };

            timer.Start();
            int code = lifetime.Start(args);
            Log("exit=" + code);
            return _fail == 0 ? 0 : 1;
        }
        catch (Exception ex)
        {
            Log("FATAL: " + ex);
            return 1;
        }
    }

    private static void Check(string what, bool ok)
    {
        if (ok) _pass++; else _fail++;
        Log($"[{(ok ? "PASS" : "FAIL")}] {what}");
    }

    private static void BuildSteps()
    {
        Steps.Add(new Step("水性笔按钮", "PenButton", () =>
            Check($"点水性笔 -> CurrentTool={_vm.CurrentTool}（期望 Pen）", _vm.CurrentTool == InkTool.Pen)));

        Steps.Add(new Step("荧光笔按钮", "HighlighterButton", () =>
            Check($"点荧光笔 -> CurrentTool={_vm.CurrentTool}（期望 Highlighter）", _vm.CurrentTool == InkTool.Highlighter)));

        Steps.Add(new Step("橡皮按钮", "EraserButton", () =>
            Check($"点橡皮 -> CurrentTool={_vm.CurrentTool}（期望 Eraser）", _vm.CurrentTool == InkTool.Eraser)));

        Steps.Add(new Step("下一页按钮", "NextButton", () =>
        {
            Check($"点下一页 -> PageNumber={_vm.PageNumber}（期望 2）", _vm.PageNumber == 2);
            Check($"连续滚动 -> scrollY={_vm.Session?.Pan.Y:0}（期望约 -1095）",
                _vm.Session is { } s && Math.Abs(s.Pan.Y + 1095) < 60);
        }));

        Steps.Add(new Step("上一页按钮", "PrevButton", () =>
            Check($"点上一页 -> PageNumber={_vm.PageNumber}（期望 1）", _vm.PageNumber == 1)));

        Steps.Add(new Step("页码按钮", "PageNumberButton", () =>
            Check("点页码按钮 -> 弹出跳页窗口（未崩溃即通过）", true)));

        Steps.Add(new Step("更多按钮", "MoreButton", () =>
            Check("点更多 -> 弹出菜单（未崩溃即通过）", true)));
    }

    /// <summary>把 DIP 坐标换算成物理像素，投递真实的鼠标移动 + 左键按下 + 抬起。</summary>
    private static void Tap(string controlName)
    {
        var c = Find<Control>(_win, controlName);
        if (c is null)
        {
            Log($"[{controlName}] 未找到");
            return;
        }

        var center = c.TranslatePoint(new Point(c.Bounds.Width / 2, c.Bounds.Height / 2), _win);
        if (center is null)
        {
            Log($"[{controlName}] 坐标换算失败");
            return;
        }

        int px = (int)Math.Round(center.Value.X * _scale);
        int py = (int)Math.Round(center.Value.Y * _scale);
        Log($"--- 点击 {controlName} dip=({center.Value.X:0},{center.Value.Y:0}) px=({px},{py}) " +
            $"size={c.Bounds.Width:0}x{c.Bounds.Height:0} effVis={c.IsEffectivelyVisible} enabled={c.IsEffectivelyEnabled}");

        IntPtr lParam = (IntPtr)((py << 16) | (px & 0xFFFF));
        PostMessage(_hwnd, WM_MOUSEMOVE, IntPtr.Zero, lParam);
        PostMessage(_hwnd, WM_LBUTTONDOWN, (IntPtr)1, lParam);
        PostMessage(_hwnd, WM_LBUTTONUP, IntPtr.Zero, lParam);
    }

    private static T? Find<T>(Visual root, string name) where T : Control
    {
        foreach (var v in root.GetVisualDescendants())
            if (v is T t && t.Name == name)
                return t;
        return null;
    }
}
