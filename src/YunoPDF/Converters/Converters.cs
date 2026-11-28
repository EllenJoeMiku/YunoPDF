using System.Globalization;
using System.Runtime.InteropServices;

namespace YunoPDF.Converters;

using Avalonia.Data.Converters;
using Avalonia.Media;
using Avalonia.Media.Immutable;

/// <summary>Color → IBrush（Avalonia 11 无内置 Color→Brush 转换器）。</summary>
public sealed class ColorToBrushConverter : IValueConverter
{
    public static readonly ColorToBrushConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is Color c ? new ImmutableSolidColorBrush(c) : Brushes.Transparent;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is ISolidColorBrush b ? b.Color : Colors.Transparent;
}

/// <summary>uint(ARGB) → IBrush（色板）。</summary>
public sealed class ArgbToBrushConverter : IValueConverter
{
    public static readonly ArgbToBrushConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is uint argb ? new ImmutableSolidColorBrush(Services.ColorUtil.ToColor(argb)) : Brushes.Transparent;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is ISolidColorBrush b ? Services.ColorUtil.ToArgb(b.Color) : 0u;
}

/// <summary>bool 取反。</summary>
public sealed class BoolInvertConverter : IValueConverter
{
    public static readonly BoolInvertConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not true;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not true;
}

/// <summary>bool → 对应索引可见性（用于主题四选一的高亮）。</summary>
public sealed class BoolToOpacityConverter : IValueConverter
{
    public static readonly BoolToOpacityConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is true ? 1.0 : 0.0;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>停靠边是否垂直（侧边）。</summary>
public sealed class DockEdgeToVerticalConverter : IValueConverter
{
    public static readonly DockEdgeToVerticalConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is Models.DockEdge e && e != Models.DockEdge.Bottom;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is true ? Models.DockEdge.Left : Models.DockEdge.Bottom;
}

/// <summary>枚举值 → 是否等于参数（RadioButton 绑定用）。</summary>
public sealed class EnumEqualsConverter : IValueConverter
{
    public static readonly EnumEqualsConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value?.ToString() == parameter?.ToString();

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is true && parameter is string s
            ? Enum.Parse(targetType, s)
            : Avalonia.Data.BindingOperations.DoNothing;
}

/// <summary>uint 颜色是否等于参数字符串（色板打勾）。</summary>
public sealed class ArgbEqualsConverter : IValueConverter
{
    public static readonly ArgbEqualsConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not uint current || parameter is not string hex) return false;
        return uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint expected)
               && current == expected;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}