using System.Diagnostics.CodeAnalysis;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace YunoPDF.Services;

/// <summary>颜色工具：在 uint(ARGB) / SKColor / Avalonia Color 之间转换，并计算对比色。</summary>
public static class ColorUtil
{
    public static Color ToColor(uint argb) => Color.FromArgb(
        (byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);

    public static IBrush ToBrush(uint argb) => new ImmutableSolidColorBrush(ToColor(argb));

    public static uint ToArgb(Color c) => ((uint)c.A << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;

    /// <summary>根据背景亮度选择黑/白前景，保证荧光笔色板上的勾选符号总可见。</summary>
    public static Color ContrastForeground(uint argb)
    {
        var c = ToColor(argb);
        double luma = (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0;
        return luma > 0.6 ? Color.FromRgb(32, 32, 36) : Colors.White;
    }

    public static string ToHex(uint argb) => $"#{argb:X8}".Insert(1, string.Empty);
}

/// <summary>阅读背景（护眼模式）配色。</summary>
public sealed record ReaderPalette(string Name, Color Background, Color PageChrome, bool IsDark)
{
    public static readonly ReaderPalette Paper = new("纸白", Color.FromRgb(0xEF, 0xF1, 0xF4), Color.FromRgb(0xFF, 0xFF, 0xFF), false);
    public static readonly ReaderPalette Sepia = new("羊皮纸", Color.FromRgb(0xE8, 0xDD, 0xC7), Color.FromRgb(0xFA, 0xF4, 0xE4), false);
    public static readonly ReaderPalette Green = new("豆沙绿", Color.FromRgb(0xCC, 0xE8, 0xD0), Color.FromRgb(0xE6, 0xF6, 0xE8), false);
    public static readonly ReaderPalette Night = new("夜间", Color.FromRgb(0x12, 0x13, 0x17), Color.FromRgb(0x1E, 0x20, 0x26), true);

    public static ReaderPalette From(YunoPDF.Models.ReaderTheme theme) => theme switch
    {
        YunoPDF.Models.ReaderTheme.Sepia => Sepia,
        YunoPDF.Models.ReaderTheme.Green => Green,
        YunoPDF.Models.ReaderTheme.Night => Night,
        _ => Paper,
    };
}