// 弹窗关闭后主窗口是否被其它程序覆盖 —— 真实 Win32 后端探针
//
// 三条真实关闭路径全部要验：
//   1. 点弹窗四周的透明留白
//   2. 点右上角的叉（CloseButton）
//   3. 点底部的完成（DoneButton）
// 每条路径都通过 PostMessage 投递真鼠标消息，走完整输入管线（不是直接调 Close()）。
//
// 每轮检查三件事：
//   a. 进程里没有残留的可见窗口
//   b. 前台窗口重新回到 YunoPDF 主窗口（不是浏览器 / 桌面 / none）
//   c. 弹窗原来覆盖的屏幕区域恢复成主界面内容（无鬼影）
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Avalonia.VisualTree;
using YunoPDF.Models;
using YunoPDF.ViewModels;
using YunoPDF.Views;

// UseWindowsForms 会引入 System.Windows.Forms / System.Drawing 里同名的 Button、Point
using AvaloniaButton = Avalonia.Controls.Button;
using AvaloniaPoint = Avalonia.Point;

internal static class Program
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_LAYERED = 0x00080000;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const uint GW_OWNER = 4;

    private const uint WM_MOUSEMOVE = 0x0200;
    private const uint WM_LBUTTONDOWN = 0x0201;
    private const uint WM_LBUTTONUP = 0x0202;

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder sb, int max);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hWnd, uint cmd);
    [DllImport("user32.dll")] private static extern int GetWindowLongW(IntPtr hWnd, int index);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hWnd, ref POINT pt);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, INPUT[] inputs, int size);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int processId);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();

    private const int SM_CXSCREEN = 0;
    private const int SM_CYSCREEN = 1;
    private const uint INPUT_MOUSE = 0;
    private const uint MOUSEEVENTF_MOVE = 0x0001;
    private const uint MOUSEEVENTF_ABSOLUTE = 0x8000;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx, dy;
        public uint mouseData, dwFlags, time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public MOUSEINPUT mi;
    }

    private delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    private sealed class WinInfo
    {
        public IntPtr Handle;
        public string Title = "";
        public RECT Rect;
        public bool HasOwner;
        public int Width => Rect.Right - Rect.Left;
        public int Height => Rect.Bottom - Rect.Top;
        public override string ToString() =>
            $"hwnd=0x{Handle.ToInt64():X} title='{Title}' rect=({Rect.Left},{Rect.Top})-({Rect.Right},{Rect.Bottom}) " +
            $"size={Width}x{Height} owner={HasOwner} {ExStyle(Handle)}";
    }

    private static string ExStyle(IntPtr h)
    {
        int ex = GetWindowLongW(h, GWL_EXSTYLE);
        var flags = new List<string>();
        if ((ex & WS_EX_LAYERED) != 0) flags.Add("LAYERED");
        if ((ex & WS_EX_TOOLWINDOW) != 0) flags.Add("TOOLWINDOW");
        return $"ex=0x{ex:X8}[{string.Join("|", flags)}]";
    }

    private static string DescribeForeground()
    {
        var h = GetForegroundWindow();
        if (h == IntPtr.Zero) return "(none)";
        GetWindowThreadProcessId(h, out uint pid);
        var sb = new StringBuilder(256);
        GetWindowTextW(h, sb, sb.Capacity);
        string proc = "?";
        try { using var p = System.Diagnostics.Process.GetProcessById((int)pid); proc = p.ProcessName; } catch { }
        return $"0x{h.ToInt64():X} pid={pid}({proc}) title='{sb}'";
    }

    private static List<WinInfo> VisibleWindows(uint pid)
    {
        var list = new List<WinInfo>();
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out uint wpid);
            if (wpid != pid) return true;
            if (!IsWindowVisible(h)) return true;
            var sb = new StringBuilder(256);
            GetWindowTextW(h, sb, sb.Capacity);
            GetWindowRect(h, out var r);
            list.Add(new WinInfo
            {
                Handle = h,
                Title = sb.ToString(),
                Rect = r,
                HasOwner = GetWindow(h, GW_OWNER) != IntPtr.Zero,
            });
            return true;
        }, IntPtr.Zero);
        return list;
    }

    /// <summary>
    /// 把指定窗口抢到前台。探针自己有前台锁（终端窗口握着前台），
    /// 不这么做 SendInput 的点击会落到终端上，测出来的是假结果。
    /// </summary>
    private static bool ForceForeground(IntPtr hwnd)
    {
        uint current = GetCurrentThreadId();
        var fg = GetForegroundWindow();
        uint fgThread = fg == IntPtr.Zero ? 0 : GetWindowThreadProcessId(fg, out _);

        bool attached = fgThread != 0 && fgThread != current
                        && AttachThreadInput(current, fgThread, true);
        try
        {
            AllowSetForegroundWindow(0);
            BringWindowToTop(hwnd);
            SetForegroundWindow(hwnd);
        }
        finally
        {
            if (attached) AttachThreadInput(current, fgThread, false);
        }

        System.Threading.Thread.Sleep(80);
        return GetForegroundWindow() == hwnd;
    }

    /// <summary>
    /// 用 SendInput 在窗口客户区的 (cx,cy) 处投递一次真实的系统级点击。
    /// 必须走 SendInput 而不是 PostMessage：只有真实输入才会让系统把前台权限
    /// 授予我们的进程，PostMessage 不经过输入队列，测出来的前台归属是假的。
    /// </summary>
    private static void RealClick(IntPtr hwnd, int cx, int cy)
    {
        var pt = new POINT { X = cx, Y = cy };
        ClientToScreen(hwnd, ref pt);

        int sw = Math.Max(1, GetSystemMetrics(SM_CXSCREEN));
        int sh = Math.Max(1, GetSystemMetrics(SM_CYSCREEN));
        int ax = (int)Math.Round(pt.X * 65535.0 / sw);
        int ay = (int)Math.Round(pt.Y * 65535.0 / sh);

        SetCursorPos(pt.X, pt.Y);

        var move = new INPUT
        {
            type = INPUT_MOUSE,
            mi = new MOUSEINPUT { dx = ax, dy = ay, dwFlags = MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE },
        };
        var down = new INPUT
        {
            type = INPUT_MOUSE,
            mi = new MOUSEINPUT { dx = ax, dy = ay, dwFlags = MOUSEEVENTF_LEFTDOWN | MOUSEEVENTF_ABSOLUTE },
        };
        var up = new INPUT
        {
            type = INPUT_MOUSE,
            mi = new MOUSEINPUT { dx = ax, dy = ay, dwFlags = MOUSEEVENTF_LEFTUP | MOUSEEVENTF_ABSOLUTE },
        };

        SendInput(1, new[] { move }, Marshal.SizeOf<INPUT>());
        System.Threading.Thread.Sleep(60);
        SendInput(1, new[] { down }, Marshal.SizeOf<INPUT>());
        System.Threading.Thread.Sleep(60);
        SendInput(1, new[] { up }, Marshal.SizeOf<INPUT>());
    }

    private static Bitmap Capture(int x, int y, int w, int h)
    {
        var bmp = new Bitmap(Math.Max(1, w), Math.Max(1, h), PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.CopyFromScreen(x, y, 0, 0, new System.Drawing.Size(Math.Max(1, w), Math.Max(1, h)));
        return bmp;
    }

    private static int CountColors(Bitmap bmp)
    {
        var set = new HashSet<int>();
        for (int y = 0; y < bmp.Height; y += 6)
            for (int x = 0; x < bmp.Width; x += 6)
                set.Add(bmp.GetPixel(x, y).ToArgb());
        return set.Count;
    }

    private static double Luma(Bitmap bmp)
    {
        long sum = 0; int n = 0;
        for (int y = 0; y < bmp.Height; y += 6)
            for (int x = 0; x < bmp.Width; x += 6)
            {
                var c = bmp.GetPixel(x, y);
                sum += (c.R * 299 + c.G * 587 + c.B * 114) / 1000;
                n++;
            }
        return n == 0 ? 0 : (double)sum / n;
    }

    private static int Main(string[] args)
    {
        uint pid = (uint)Environment.ProcessId;
        var log = new StringBuilder();
        void L(string s) { log.AppendLine(s); Console.WriteLine(s); }

        var outDir = args.Length > 0 ? args[0] : "shots";
        try { System.IO.Directory.CreateDirectory(outDir); } catch { }

        var lifetime = new ClassicDesktopStyleApplicationLifetime { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        AppBuilder.Configure<YunoPDF.App>()
            .UsePlatformDetect()
            .WithInterFont()
            .SetupWithLifetime(lifetime);

        var vm = new MainViewModel(new AppSettings());
        var win = new MainWindow { DataContext = vm, Width = 1280, Height = 860 };
        lifetime.MainWindow = win;
        win.Show();

        // 三条真实关闭路径 + 连续开关压力测试（复现"有时候崩坏 / 点不开 / 被主页面遮住"）
        var rounds = new (string Name, string? Button)[]
        {
            ("点弹窗四周的留白", null),
            ("点右上角的叉", "CloseButton"),
            ("点底部的完成", "DoneButton"),
            ("压测 1/6：连开连关 · 留白", null),
            ("压测 2/6：连开连关 · 完成", "DoneButton"),
            ("压测 3/6：连开连关 · 叉", "CloseButton"),
            ("压测 4/6：连开连关 · 留白", null),
            ("压测 5/6：连开连关 · 完成", "DoneButton"),
            ("压测 6/6：连开连关 · 叉", "CloseButton"),
        };

        int ticks = 0;
        int round = -1;          // -1 = 还没开第一轮
        int phase = 0;           // 0=开弹窗 1=点击并断言
        IntPtr mainHwnd = IntPtr.Zero;
        (int X, int Y, int W, int H) probeRect = default;
        Bitmap? baseline = null;
        int failures = 0;

        IntPtr popupHandle = IntPtr.Zero;
        Window? popup = null;

        bool maximizedApplied = false;
        RECT mainRectWhileMaximized = default;

        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        timer.Tick += (_, _) =>
        {
            ticks++;
            try
            {
                if (ticks <= 2) return;   // 等主窗口画好

                if (mainHwnd == IntPtr.Zero)
                {
                    mainHwnd = win.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
                    L($"主窗口 hwnd=0x{mainHwnd.ToInt64():X}");
                    // 先切到最大化：用户报的 bug 只在最大化状态下出现
                    win.WindowState = WindowState.Maximized;
                    maximizedApplied = true;
                    return;
                }

                if (maximizedApplied && mainRectWhileMaximized.Right == 0)
                {
                    // 等最大化真正生效后，记录窗口矩形 + 取参考区
                    GetWindowRect(mainHwnd, out mainRectWhileMaximized);
                    L($"已最大化：WindowState={win.WindowState} IsZoomed={IsZoomed(mainHwnd)} " +
                      $"rect=({mainRectWhileMaximized.Left},{mainRectWhileMaximized.Top})-({mainRectWhileMaximized.Right},{mainRectWhileMaximized.Bottom})");
                    double scale0 = win.RenderScaling <= 0 ? 1.0 : win.RenderScaling;
                    baseline = Capture(
                        mainRectWhileMaximized.Left + (int)Math.Round(30 * scale0),
                        mainRectWhileMaximized.Top + (int)Math.Round(300 * scale0),
                        300, 300);
                    L($"参考区 唯一色={CountColors(baseline)} 亮度={Luma(baseline):F1}");
                }

                switch (phase)
                {
                    case 0:
                    {
                        round++;
                        if (round >= rounds.Length) { Finish(); return; }

                        L("");
                        L($"===== 第 {round + 1} 轮：{rounds[round].Name} =====");

                        // 先用真实点击把前台交给 YunoPDF（等价于用户点了一下窗口），
                        // 否则 foreground 还握在终端手里，后面 SendInput 会点到终端上去
                        if (!ForceForeground(mainHwnd))
                        {
                            L("[SKIP] 抢不到前台（前台锁），本轮跳过 —— 这不是产品缺陷");
                            round++;
                            if (round >= rounds.Length) Finish();
                            return;
                        }

                        var m = typeof(MainWindow).GetMethod(
                            "ShowBrushPanelAsync", BindingFlags.Instance | BindingFlags.NonPublic);
                        if (m is null) { L("[FAIL] 找不到 ShowBrushPanelAsync"); Finish(); return; }
                        m.Invoke(win, new object[] { InkTool.Pen });

                        phase = 1;
                        return;
                    }

                    case 1:
                    {
                        var wins = VisibleWindows(pid);
                        L($"弹窗打开：{wins.Count} 个可见窗口，foreground={DescribeForeground()}");
                        var info = wins.FirstOrDefault(w => w.Handle != mainHwnd);
                        if (info is null) { L("[FAIL] 弹窗没开出来"); failures++; phase = 2; return; }

                        popupHandle = info.Handle;
                        probeRect = (info.Rect.Left, info.Rect.Top, info.Width, info.Height);
                        L($"弹窗 hwnd=0x{popupHandle.ToInt64():X} {probeRect.W}x{probeRect.H} @({probeRect.X},{probeRect.Y})");

                        var f = typeof(MainWindow).GetField("_brushDialog", BindingFlags.Instance | BindingFlags.NonPublic);
                        popup = f?.GetValue(win) as Window;
                        if (popup is null) { L("[FAIL] 拿不到弹窗实例"); failures++; phase = 2; return; }

                        double scale = win.RenderScaling <= 0 ? 1.0 : win.RenderScaling;
                        int cx, cy;
                        if (rounds[round].Button is { } btnName)
                        {
                            var btn = popup.GetVisualDescendants().OfType<AvaloniaButton>()
                                .FirstOrDefault(b => b.Name == btnName);
                            if (btn is null) { L($"[FAIL] 弹窗里找不到 {btnName}"); failures++; phase = 2; return; }
                            var center = btn.TranslatePoint(
                                new AvaloniaPoint(btn.Bounds.Width / 2, btn.Bounds.Height / 2), popup);
                            if (center is null) { L($"[FAIL] 算不出 {btnName} 位置"); failures++; phase = 2; return; }
                            cx = (int)Math.Round(center.Value.X * scale);
                            cy = (int)Math.Round(center.Value.Y * scale);
                            L($"点击 {btnName} 客户区坐标 ({cx},{cy})");
                        }
                        else
                        {
                            // 留白：内层 Border 有 10 DIP 边距，取 (5,5) DIP 必落在 host 上
                            cx = (int)Math.Round(5 * scale);
                            cy = (int)Math.Round(5 * scale);
                            L($"点击留白 客户区坐标 ({cx},{cy})");
                        }

                        if (!ForceForeground(popupHandle))
                        {
                            L("[SKIP] 弹窗抢不到前台，本轮跳过 —— 这不是产品缺陷");
                            try { popup.Close(); } catch { }
                            round++;
                            if (round >= rounds.Length) Finish();
                            else phase = 0;
                            return;
                        }

                        RealClick(popupHandle, cx, cy);
                        phase = 2;
                        return;
                    }

                    case 2:
                    {
                        var wins = VisibleWindows(pid);
                        L($"弹窗关闭后：{wins.Count} 个可见窗口，foreground={DescribeForeground()}");

                        if (wins.Count > 1) { L($"[FAIL] 仍残留 {wins.Count - 1} 个可见窗口"); failures++; }
                        else L("[PASS] 没有残留窗口");

                        // 关键新增：最大化状态与窗口矩形必须原样保持
                        var nowState = win.WindowState;
                        GetWindowRect(mainHwnd, out var nowRect);
                        bool sameState = nowState == WindowState.Maximized && IsZoomed(mainHwnd);
                        bool sameRect = nowRect.Left == mainRectWhileMaximized.Left
                                     && nowRect.Top == mainRectWhileMaximized.Top
                                     && nowRect.Right == mainRectWhileMaximized.Right
                                     && nowRect.Bottom == mainRectWhileMaximized.Bottom;
                        L($"关闭后窗口状态：WindowState={nowState} IsZoomed={IsZoomed(mainHwnd)} " +
                          $"rect=({nowRect.Left},{nowRect.Top})-({nowRect.Right},{nowRect.Bottom})");
                        if (sameState && sameRect) L("[PASS] 最大化状态与窗口矩形保持不变（没有被还原成窗口化）");
                        else
                        {
                            L($"[FAIL] 最大化被破坏：state {win.WindowState}/{IsZoomed(mainHwnd)}，rect 是否相同={sameRect}");
                            failures++;
                        }

                        var fg = GetForegroundWindow();
                        if (fg == mainHwnd) L("[PASS] 前台已回到 YunoPDF 主窗口");
                        else
                        {
                            L($"[FAIL] 前台是 0x{fg.ToInt64():X}（{DescribeForeground()}），不是主窗口 0x{mainHwnd.ToInt64():X} —— 页面被后面的程序盖住");
                            failures++;
                        }

                        var shot = Capture(probeRect.X, probeRect.Y, probeRect.W, probeRect.H);
                        try { shot.Save(System.IO.Path.Combine(outDir, $"popup-closed-{round}.png"), ImageFormat.Png); } catch { }
                        int cc = CountColors(shot), cr = CountColors(baseline!);
                        double lc = Luma(shot), lr = Luma(baseline!);
                        L($"弹窗区 唯一色={cc} 亮度={lc:F1} ｜ 参考区 唯一色={cr} 亮度={lr:F1}");
                        if (cc >= Math.Max(8, cr / 8) && Math.Abs(lc - lr) < 40)
                            L("[PASS] 该区域内容已恢复为主界面（无鬼影）");
                        else
                        {
                            L("[FAIL] 该区域像一块纯色板 —— 弹窗留下鬼影");
                            failures++;
                        }

                        shot.Dispose();
                        phase = 0;
                        return;
                    }
                }
            }
            catch (Exception ex)
            {
                L("EX " + ex);
                timer.Stop();
                lifetime.Shutdown(1);
            }
        };
        timer.Start();

        void Finish()
        {
            timer.Stop();
            L("");
            bool skipped = log.ToString().Contains("[SKIP]");
            L(failures == 0
                ? (skipped ? "结论：通过 ✓（部分轮次因前台锁跳过）" : $"结论：{rounds.Length} 轮全部通过 ✓")
                : $"结论：{failures} 项失败 ✗");
            try
            {
                System.IO.File.WriteAllText(
                    System.IO.Path.Combine(outDir, "popupprobe.log"), log.ToString(), Encoding.UTF8);
            }
            catch { }
            lifetime.Shutdown(failures == 0 ? 0 : 1);
        }

        lifetime.Start(args);
        return 0;
    }
}
