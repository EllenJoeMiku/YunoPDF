using System.Runtime.InteropServices;
using Avalonia.Controls;

namespace YunoPDF.Services;

/// <summary>
/// 把本进程的主窗口强行拉回前台。
///
/// <para><b>要解决的现象</b></para>
/// 点开笔刷/橡皮弹层后，无论点留白、右上角叉还是"完成"关掉它，
/// YunoPDF 都会被后面那个程序盖住 —— 看起来像 YunoPDF 自己消失或缩到后台。
///
/// <para><b>原因</b></para>
/// 弹层是独立 HWND（还带 AcrylicBlur / 透明分层）。它被销毁时，
/// Win32 会把"前台窗口"交给"下一个候选窗口"，候选里往往包含启动器 / 桌面 /
/// 之前激活过的浏览器，而不一定是我们的主窗口。Avalonia 的
/// <see cref="Avalonia.Controls.WindowBase.Activate"/> 只发给自己的平台实现，
/// 在分层窗口 + 前台锁（foreground lock）场景下经常被系统忽略。
///
/// <para><b>做法</b></para>
/// 直接走 Win32：先用 <c>AttachThreadInput</c> 把当前线程挂到前台窗口的输入队列上，
/// 绕过"只有前台进程才能设置前台窗口"的限制，再 <c>BringWindowToTop</c> +
/// <c>SetForegroundWindow</c> + <c>SetFocus</c>。用完立刻解除挂接。
/// 非 Windows 平台上退化为 <see cref="WindowBase.Activate"/>。
/// </summary>
internal static class WindowFocus
{
    private const int SwRestore = 9;
    private const int AsfwAny = 0;

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);

    [DllImport("user32.dll")]
    private static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr SetFocus(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int cmd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    private static bool _unavailable;

    /// <summary>把窗口拉到前台并给它键盘焦点。可在任意线程崩溃点安全调用。</summary>
    public static void Force(WindowBase? window)
    {
        if (window is null) return;

        // 窗口还没显示出来就没有 HWND，直接走托管路径
        var handle = window.TryGetPlatformHandle();
        if (_unavailable || handle is null || handle.Handle == IntPtr.Zero)
        {
            try { window.Activate(); } catch { /* 已销毁 */ }
            return;
        }

        var hwnd = handle.Handle;
        try
        {
            uint currentThread = GetCurrentThreadId();
            var foreground = GetForegroundWindow();
            uint foregroundThread = 0;
            if (foreground != IntPtr.Zero)
            {
                foregroundThread = GetWindowThreadProcessId(foreground, out _);
            }

            bool attached = false;
            if (foregroundThread != 0 && foregroundThread != currentThread)
            {
                attached = AttachThreadInput(currentThread, foregroundThread, true);
            }

            try
            {
                // 只有最小化时才还原。SW_RESTORE 对最大化窗口会把它打回窗口化 ——
                // 这正是"最大化状态下关掉调节弹窗后窗口突然变小"的根因，
                // 所以必须先判 IsIconic，窗口化/最大化都不要碰窗口状态。
                if (IsIconic(hwnd)) ShowWindow(hwnd, SwRestore);
                BringWindowToTop(hwnd);
                AllowSetForegroundWindow(AsfwAny);
                SetForegroundWindow(hwnd);
                SetFocus(hwnd);
            }
            finally
            {
                if (attached) AttachThreadInput(currentThread, foregroundThread, false);
            }

            // 托管侧状态也同步一下，Avalonia 的 IsActive 才会跟着变
            try { if (!window.IsActive) window.Activate(); } catch { /* 已销毁 */ }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // 非 Windows 平台：只保留托管路径
            _unavailable = true;
            try { window.Activate(); } catch { /* 已销毁 */ }
        }
        catch
        {
            // 前台锁太紧也允许失败，不要因此影响 UI 线程
        }
    }
}
