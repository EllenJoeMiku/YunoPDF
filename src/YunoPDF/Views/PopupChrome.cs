using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using YunoPDF.Services;

namespace YunoPDF.Views;

/// <summary>
/// 无边框透明弹窗的「点留白收起」行为。
///
/// <para><b>为什么需要这个</b></para>
/// 弹窗用 <c>Background="Transparent"</c> + 内层 <c>Border Margin="10"</c> 做圆角与阴影，
/// 那圈留白是像素 alpha=0 的。Win32 上 <c>TransparencyLevelHint</c> 退化成 <c>Transparent</c>
/// （分层窗口）时，alpha=0 的区域对命中测试是<b>穿透</b>的：点留白等于点到了弹窗背后的
/// 桌面或别的程序，那个程序被激活，反过来把 YunoPDF 整个盖住。
///
/// <para><b>做法</b></para>
/// 在外层裹一个铺满客户区、alpha=1 的 <see cref="Panel"/>（肉眼不可见，但能接住指针）。
///
/// <para><b>为什么必须在 Released 才关窗</b></para>
/// 早期版本在 <c>PointerPressed</c> 里直接 <c>Close()</c>。窗口在"按下"这一条消息处理到一半时
/// 就被销毁，同一次物理点击的后续消息会被系统重新投递给它<b>下面</b>的窗口 —— 表现就是
/// "点一下弹窗空白处，背后的其它程序被激活，把 YunoPDF 整个盖住"。
/// 因此这里改成：按下只记录并吞掉事件，抬手时才关窗。
///
/// <para><b>关窗之后必须把宿主窗口抢回前台</b></para>
/// 弹窗是独立 HWND，销毁时 Win32 会把前台交给"下一个候选窗口"，候选里常常是
/// 浏览器 / 启动器 / 桌面。所以关窗后统一调 <see cref="WindowFocus.Force"/>
/// 显式把主窗口拉回前台并给它焦点。
/// </summary>
internal static class PopupChrome
{
    // alpha=1/255：肉眼不可见，但对分层窗口的命中测试是"不透明"，不会穿透到下层窗口
    private static readonly IBrush NearlyTransparent = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));

    public static void Attach(Window window, bool closeOnBlank = true)
    {
        // 不进任务栏 = 系统按"工具窗口"对待，激活权优先交还给 Owner，而不是交给桌面/浏览器
        window.ShowInTaskbar = false;

        if (window.Content is not Control inner) return;
        if (inner is PopupHost) return;

        var host = new PopupHost { Background = NearlyTransparent };

        // 先把内容摘下来再挂到 host 上：Avalonia 不允许一个控件同时有两个逻辑父级
        window.Content = null;
        host.Children.Add(inner);
        window.Content = host;

        // 这一轮按下是否落在留白上（抬手时才决定要不要关）
        bool armed = false;

        host.PointerPressed += (_, e) =>
        {
            // 命中落在 host 自己身上 = 点在留白/圆角外侧
            if (!ReferenceEquals(e.Source, host)) return;

            // 无论关不关，都把这个点击吃掉，避免它继续往主窗口冒泡
            e.Handled = true;

            // 大对话框（关于页）只吞点击不关闭，防误触消失
            armed = closeOnBlank;
        };

        host.PointerReleased += (_, e) =>
        {
            if (!ReferenceEquals(e.Source, host))
            {
                armed = false;
                return;
            }

            e.Handled = true;
            if (!armed) return;
            armed = false;

            var owner = window.Owner;

            // 延后到输入队列末尾再关：此时按下/抬起序列已经完整走完，
            // 窗口销毁不会被系统当成"目标窗口消失"而把点击转投给下层程序
            Dispatcher.UIThread.Post(() =>
            {
                try { window.Close(); } catch { /* 已关闭 */ }

                // 关了之后把主窗口抢回前台，否则前台会落到别的程序身上
                WindowFocus.Force(owner);
            }, DispatcherPriority.Input);
        };

        host.PointerCaptureLost += (_, _) => armed = false;

        // 关键：任何关闭路径（点留白 / 右上角叉 / 完成按钮 / 失焦自动关）都会走 Closing。
        // 必须在弹窗真正销毁之前把前台交回主窗口 —— 等 Closed 之后再抢已经晚了：
        // 弹窗销毁时系统会把前台交给"下一层窗口"，也就是 YunoPDF 后面的那个程序，
        // 之后 SetForegroundWindow 又被前台锁拒绝（实测弹窗关闭后 foreground 直接变成 none）。
        window.Closing += (_, _) =>
        {
            WindowFocus.Force(window.Owner);
        };
    }

    /// <summary>仅用于识别"已经包裹过"，避免重复包一层。</summary>
    private sealed class PopupHost : Panel;
}
