using YunoPDF.Models;

namespace YunoPDF.Services;

/// <summary>
/// 性能档位的最终裁决：把用户选的 <see cref="PerfProfile"/> 归一成"实际生效"的档位，
/// 并对外暴露一组开关，避免调用点到处写 <c>if (lite) ...</c>。
///
/// <para><b>为什么需要它</b></para>
/// 这个应用在 150% 缩放的触屏上要同时做三件事：PDFium 光栅化、Skia 合成、每页一张墨迹位图。
/// 2015 年前后的二合一平板（Atom x5 / 4GB 内存 / 双核四线程）跑"完整效果"会明显掉帧，
/// 但用户并不知道该关什么。所以默认 Auto，由这里按硬件判断后静默降级。
/// </summary>
public static class PerfPolicy
{
    private static PerfProfile _requested = PerfProfile.Auto;
    private static PerfProfile _effective = PerfProfile.Full;

    /// <summary>用户在设置里选的值。</summary>
    public static PerfProfile Requested => _requested;

    /// <summary>实际生效的档位（永远不是 Auto）。</summary>
    public static PerfProfile Effective => _effective;

    /// <summary>生效档位发生变化（界面据此重建缓存 / 重绘）。</summary>
    public static event Action? Changed;

    private static bool _detected;

    /// <summary>
    /// 老设备自动判定结果，例如"4 核 / 3.9 GB"，供"更多 → 性能档位"的副标题显示。
    /// 文案随界面语言变化，所以每次读取时按当前语言重新拼。
    /// </summary>
    public static string AutoReason => !_detected
        ? string.Empty
        : MemoryGb > 0
            ? Localization.Loc.F("perf.hwMem", Cores, MemoryGb)
            : Localization.Loc.F("perf.hw", Cores);

    /// <summary>是否已经套用过一次（防重复初始化）。</summary>
    public static bool Initialized => _detected;

    /// <summary>CPU 逻辑处理器数量。</summary>
    public static int Cores { get; private set; } = Environment.ProcessorCount;

    /// <summary>物理内存（GB，取整；拿不到时为 0）。</summary>
    public static double MemoryGb { get; private set; }

    // —— 对外开关（各绘制/缓存路径直接读这些） ——

    /// <summary>纸张是否画投影。阴影是 SKImageFilter 高斯模糊，老设备上单页就要额外一次全页模糊。</summary>
    public static bool PaperShadow => _effective == PerfProfile.Full;

    /// <summary>预取（屏幕外）页面的余量，单位 DIP。</summary>
    public static float PrefetchBuffer => _effective == PerfProfile.Full ? 640f : 220f;

    /// <summary>同时保留的墨迹层上限。每层是一张 RGBA 位图，大页面上每张可达十余 MB。</summary>
    public static int MaxInkLayers => _effective == PerfProfile.Full ? 8 : 4;

    /// <summary>光栅化倍率上限（PDF 位图的实际像素密度）。</summary>
    public static float MaxRasterScale => _effective == PerfProfile.Full ? 6.0f : 3.0f;

    /// <summary>缩小时是否用高质量过滤（高质量要走 mipmap，慢）。</summary>
    public static bool HighQualityWhenSmall => _effective == PerfProfile.Full;

    /// <summary>是否允许绘制笔尖指示圆。</summary>
    public static bool ToolCursor => true;

    /// <summary>光标跟随的高频重绘是否合并到 30fps（老设备降帧更稳）。</summary>
    public static double MaxFrameRate => _effective == PerfProfile.Full ? 0 : 30;

    /// <summary>
    /// 页面位图缓存的内存预算。
    /// Lite 档砍到 192MB：4GB 内存的平板一旦让位图缓存吃掉半个 GB，
    /// 系统就会开始换页，滚动时表现为"一顿一顿"的卡顿——比缺图更伤体验。
    /// </summary>
    public static long PageCacheBudgetBytes => _effective == PerfProfile.Full
        ? 512L * 1024 * 1024
        : 192L * 1024 * 1024;

    /// <summary>
    /// 墨迹层的像素密度上限（相对 RenderScaling 的倍数）。
    /// Lite 档压到 1.0：墨迹层只是"已提交笔画"的预烘焙，放大时靠页面位图撑精度，
    /// 把它按 2 倍 DPI 烘焙只会白白多吃显存并拖慢重建。
    /// </summary>
    public static float InkLayerScaleCap => _effective == PerfProfile.Full ? 6.0f : 1.0f;

    /// <summary>
    /// 应用一个档位。传 <see cref="PerfProfile.Auto"/> 时按硬件判定：
    /// ≤4 逻辑核 或 物理内存 ≤4.5GB 判为 Lite（覆盖 Atom / 早期 Core M / 4GB 平板）。
    /// </summary>
    public static void Apply(PerfProfile requested)
    {
        _requested = requested;
        var resolved = requested == PerfProfile.Auto ? Detect() : requested;
        bool changed = resolved != _effective || !_detected;
        _effective = resolved;
        if (changed) Changed?.Invoke();
    }

    private static PerfProfile Detect()
    {
        Cores = Math.Max(1, Environment.ProcessorCount);
        MemoryGb = ReadMemoryGb();
        _detected = true;

        if (Cores <= 4) return PerfProfile.Lite;
        if (MemoryGb > 0 && MemoryGb <= 4.5) return PerfProfile.Lite;
        return PerfProfile.Full;
    }

    /// <summary>读物理内存总量。优先 GC 的 TotalAvailableMemoryBytes，退化到 Win32 查询。</summary>
    private static double ReadMemoryGb()
    {
        try
        {
            long bytes = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
            if (bytes > 0) return bytes / 1024.0 / 1024.0 / 1024.0;
        }
        catch
        {
            // 忽略，走下面的 Win32 路径
        }

        try
        {
            if (NativeMemoryStatus(out ulong total))
                return total / 1024.0 / 1024.0 / 1024.0;
        }
        catch
        {
            // 忽略
        }

        return 0;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    private static bool NativeMemoryStatus(out ulong totalPhys)
    {
        totalPhys = 0;
        var status = new MemoryStatusEx { Length = (uint)System.Runtime.InteropServices.Marshal.SizeOf<MemoryStatusEx>() };
        if (!GlobalMemoryStatusEx(ref status)) return false;
        totalPhys = status.TotalPhys;
        return true;
    }
}
