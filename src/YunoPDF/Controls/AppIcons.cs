using Avalonia.Media;

namespace YunoPDF.Controls;

/// <summary>
/// 矢量图标几何数据。
///
/// 为什么需要它：<see cref="ToolButton.Glyph"/> 走的是 Segoe Fluent Icons 字体，
/// 但"张开的手掌"在 Fluent / MDL2 里没有语义正确的字形（E8B0 是触摸指针、E7C2 是窗格，
/// 画出来都不像手掌），而系统字体又不可再分发、不能内嵌自带字形。
/// 因此对这类图标改为内置 <see cref="Geometry"/>，与字体图标二选一显示。
/// </summary>
public static class AppIcons
{
    /// <summary>
    /// 张开的手掌（24×24 设计网格，非零填充）。
    /// 由四根手指 + 拇指 + 掌心共 6 个胶囊/圆角形状叠成剪影，
    /// 比描边式线稿在小尺寸（19px）下更清晰，触屏上远看也能认出来。
    /// </summary>
    public static Geometry Hand { get; } = Geometry.Parse(
        // 食指
        "M7.6 5.6 A1 1 0 0 1 9.6 5.6 L9.6 13 A1 1 0 0 1 7.6 13 Z " +
        // 中指（最高）
        "M10.4 4.4 A1 1 0 0 1 12.4 4.4 L12.4 13 A1 1 0 0 1 10.4 13 Z " +
        // 无名指
        "M13.2 6.0 A1 1 0 0 1 15.2 6.0 L15.2 13 A1 1 0 0 1 13.2 13 Z " +
        // 小指（最矮）
        "M15.8 8.2 A1 1 0 0 1 17.8 8.2 L17.8 13.4 A1 1 0 0 1 15.8 13.4 Z " +
        // 拇指
        "M4.6 9.4 A1 1 0 0 1 6.6 9.4 L6.6 12.8 A1 1 0 0 1 4.6 12.8 Z " +
        // 掌心
        "M4.8 12 H18 V14.6 A6.6 6.6 0 0 1 4.8 14.6 Z");

    /// <summary>
    /// I 形文本选择光标（24×24 设计网格）。
    /// 做成实心竖笔 + 上下两条横杠，与 Fluent 的 "TextCursor"（E8C1 类）视觉一致，
    /// 但不必依赖系统字体版本，19px 下也不会糊成一条线。
    /// </summary>
    public static Geometry TextSelect { get; } = Geometry.Parse(
        // 上横杠
        "M8 3 H16 V5 H8 Z " +
        // 下横杠
        "M8 19 H16 V21 H8 Z " +
        // 竖笔
        "M10.8 5 H13.2 V19 H10.8 Z");
}
