using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;

namespace YunoPDF.Services;

/// <summary>
/// Windows 触屏/触控笔调优：把系统级"触摸视觉反馈"与平板的按住圆环关掉。
///
/// 为什么必须做：
///  • 默认情况下，手指落下会在光标处画一个"触点白点/扩散圈"，笔按住会出现"按住圆环"，
///    在阅读器里这些东西会盖住正文，并且让"落笔即书写"感觉有 100~300ms 延迟
///    （系统要等按住阈值来区分 tap / hold）。
///  • 这些都是<b>逐窗口</b>设置，不需要用户改系统偏好，也不会影响其他应用。
///
/// 使用的 API：
///  • SetWindowFeedbackSetting(hwnd, FEEDBACK_*, 0, sizeof(BOOL), &FALSE)   —— Win8+
///  • SetProp(hwnd, "MicrosoftTabletPenServiceProperty", flags)            —— 平板笔服务
/// </summary>
public static class TouchTuning
{
    // ── FEEDBACK_TYPE（winuser.h）──────────────────────────────
    private const int FEEDBACK_TOUCH_CONTACTVISUALIZATION = 1;   // 触点小白点/拖尾
    private const int FEEDBACK_PEN_BARRELVISUALIZATION = 2;
    private const int FEEDBACK_PEN_PRESSANDHOLD = 5;             // 笔"按住"圆环
    private const int FEEDBACK_TOUCH_TAP = 7;                    // 点击涟漪
    private const int FEEDBACK_TOUCH_DOUBLETAP = 8;
    private const int FEEDBACK_TOUCH_PRESSANDHOLD = 9;           // 手指"按住"圆环 → 右键
    private const int FEEDBACK_TOUCH_RIGHTTAP = 10;
    private const int FEEDBACK_GESTURE_PRESSANDTAP = 11;

    // ── 平板笔服务属性（tpcshrd.h）────────────────────────────
    private const int TABLET_DISABLE_PRESSANDHOLD = 0x00000001;
    private const int TABLET_DISABLE_PENTAPFEEDBACK = 0x00000008;
    private const int TABLET_DISABLE_PENBARRELFEEDBACK = 0x00000010;
    private const int TABLET_DISABLE_TOUCHUIFORCEOFF = 0x00000200;
    private const int TABLET_DISABLE_FLICKS = 0x00010000;
    private const int TABLET_DISABLE_SMOOTHSCROLLING = 0x00080000;

    private const string TabletProperty = "MicrosoftTabletPenServiceProperty";
    private static readonly HashSet<IntPtr> Tuned = new();

    /// <summary>
    /// 对某个窗口应用触控调优。需在窗口句柄创建之后调用（Opened 事件即可）。
    /// 幂等：同一句柄重复调用无副作用。
    /// </summary>
    public static void Apply(TopLevel? topLevel)
    {
        if (!OperatingSystem.IsWindows() || topLevel is null) return;

        try
        {
            var handle = topLevel.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (handle == IntPtr.Zero || !Tuned.Add(handle)) return;

            // 1) 关掉所有"视觉反馈"：触点圈、点击涟漪、按住圆环
            Disable(handle, FEEDBACK_TOUCH_CONTACTVISUALIZATION);
            Disable(handle, FEEDBACK_TOUCH_TAP);
            Disable(handle, FEEDBACK_TOUCH_DOUBLETAP);
            Disable(handle, FEEDBACK_TOUCH_PRESSANDHOLD);
            Disable(handle, FEEDBACK_TOUCH_RIGHTTAP);
            Disable(handle, FEEDBACK_PEN_PRESSANDHOLD);
            Disable(handle, FEEDBACK_PEN_BARRELVISUALIZATION);
            Disable(handle, FEEDBACK_GESTURE_PRESSANDTAP);

            // 2) 平板笔服务：禁用"按住右键"、轻扫(flick)与惯性滚动，
            //    让所有触摸都直接进入我们的手势识别器，不再被系统截获。
            int flags = TABLET_DISABLE_PRESSANDHOLD
                        | TABLET_DISABLE_PENTAPFEEDBACK
                        | TABLET_DISABLE_PENBARRELFEEDBACK
                        | TABLET_DISABLE_TOUCHUIFORCEOFF
                        | TABLET_DISABLE_FLICKS
                        | TABLET_DISABLE_SMOOTHSCROLLING;

            var atom = GlobalAddAtom(TabletProperty);
            if (atom != 0)
            {
                SetProp(handle, atom, (IntPtr)flags);
                // 注意：atom 故意不 Delete，属性生命周期跟随窗口；进程退出即释放
            }
        }
        catch
        {
            // 触控调优失败不影响基本功能
        }
    }

    private static void Disable(IntPtr hwnd, int feedbackType)
    {
        bool enabled = false;
        // dwFlags = 0, size = sizeof(BOOL), config = &false
        SetWindowFeedbackSetting(hwnd, feedbackType, 0, sizeof(int), ref enabled);
    }

    /// <summary>恢复默认（关闭窗口前调用可不做；系统在窗口销毁时自动清理）。</summary>
    public static void Reset(IntPtr hwnd)
    {
        if (!OperatingSystem.IsWindows()) return;
        Tuned.Remove(hwnd);
        foreach (var type in new[]
                 {
                     FEEDBACK_TOUCH_CONTACTVISUALIZATION, FEEDBACK_TOUCH_TAP, FEEDBACK_TOUCH_DOUBLETAP,
                     FEEDBACK_TOUCH_PRESSANDHOLD, FEEDBACK_TOUCH_RIGHTTAP, FEEDBACK_PEN_PRESSANDHOLD,
                     FEEDBACK_PEN_BARRELVISUALIZATION, FEEDBACK_GESTURE_PRESSANDTAP,
                 })
        {
            // size=0 且 config=NULL 表示"恢复系统默认"
            SetWindowFeedbackSetting(hwnd, type, 0, 0, IntPtr.Zero);
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowFeedbackSetting(
        IntPtr hwnd, int feedback, uint flags, uint size, ref bool configuration);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowFeedbackSetting(
        IntPtr hwnd, int feedback, uint flags, uint size, IntPtr configuration);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort GlobalAddAtom(string name);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetProp(IntPtr hwnd, ushort atom, IntPtr data);
}