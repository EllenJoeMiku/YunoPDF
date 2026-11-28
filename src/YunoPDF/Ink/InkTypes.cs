using System.Text.Json.Serialization;
using SkiaSharp;

namespace YunoPDF.Ink;

/// <summary>笔迹工具类型。</summary>
public enum InkToolKind
{
    /// <summary>水性笔：纯色、不透明、圆头圆角、抗锯齿。</summary>
    Pen = 0,

    /// <summary>荧光笔：半透明、混合模式（Multiply / Overlay），可限制在文字行内。</summary>
    Highlighter = 1,
}

/// <summary>
/// 单个采样点。坐标统一使用 <b>PDF 页面坐标（点位，1pt = 1/72 英寸，原点左上，y 轴向下）</b>，
/// 与渲染 DPI 解耦：任何时候缩放都不会让已有墨迹失真。
/// </summary>
public struct InkPoint
{
    public float X;
    public float Y;

    /// <summary>压力 0..1；触摸屏无压感时固定 0.5（笔尖粗细不随压力变化）。</summary>
    public float Pressure;

    /// <summary>采样时间戳（毫秒），用于速度/宽度插值与"快笔变细"效果。</summary>
    public float T;

    public InkPoint(float x, float y, float pressure = 0.5f, float t = 0)
    {
        X = x;
        Y = y;
        Pressure = pressure;
        T = t;
    }
}

/// <summary>一条墨迹（一次落笔到抬笔）。序列化后的最小单元。</summary>
public sealed class InkStroke
{
    /// <summary>稳定 ID（撤销/选择/持久化都以它为准）。</summary>
    [JsonPropertyName("id")] public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];

    [JsonPropertyName("tool")] public InkToolKind Tool { get; set; } = InkToolKind.Pen;

    /// <summary>ARGB 颜色，例如 0xFF1E88E5（不透明蓝）。</summary>
    [JsonPropertyName("color")] public uint Color { get; set; } = 0xFF1E88E5;

    /// <summary>线宽，单位 pt（0.5 ~ 20）。</summary>
    [JsonPropertyName("width")] public float WidthPt { get; set; } = 2f;

    /// <summary>不透明度 0..1。水性笔固定 1.0；荧光笔默认 0.35。</summary>
    [JsonPropertyName("opacity")] public float Opacity { get; set; } = 1f;

    /// <summary>荧光笔混合模式：Multiply（默认，最接近真实荧光笔）/ Overlay / Normal。</summary>
    [JsonPropertyName("blend")] public string BlendMode { get; set; } = "Multiply";

    /// <summary>是否启用"仅高亮文字行"遮罩（有文字层时生效）。</summary>
    [JsonPropertyName("textMask")] public bool TextMask { get; set; } = true;

    [JsonPropertyName("points")] public List<InkPoint> Points { get; set; } = new();

    /// <summary>惰性缓存的包围盒（页面坐标），用于脏矩形刷新与橡皮擦命中测试。</summary>
    [JsonIgnore] public SKRect Bounds;

    [JsonIgnore] public bool BoundsDirty = true;

    /// <summary>
    /// 几何修订号：每追加一个采样点自增。
    /// <para>
    /// 渲染器按"笔画对象引用"缓存 <c>SKPath</c>，但书写中的笔画是不断变长的 ——
    /// 只看引用就会把第一版（一两个点）的路径一直复用下去，表现成一整笔只画出开头一小段，
    /// 手写时看到的就是"断断续续、不连贯"。所以缓存必须带上这个修订号。
    /// </para>
    /// </summary>
    [JsonIgnore] public int Revision;

    /// <summary>笔画是否已定稿（抬笔提交）。未定稿的笔画不进入长期路径缓存。</summary>
    [JsonIgnore] public bool Sealed;

    /// <summary>追加一个点；若与上一个点距离过近则丢弃，降低点数并减少抖动。</summary>
    public void AddPoint(InkPoint p, float minDistancePt = 0.35f)
    {
        if (Points.Count > 0)
        {
            var last = Points[^1];
            float dx = p.X - last.X, dy = p.Y - last.Y;
            if (dx * dx + dy * dy < minDistancePt * minDistancePt)
                return;
        }

        Points.Add(p);
        BoundsDirty = true;
        Revision++;
    }

    public SKRect GetBounds()
    {
        if (!BoundsDirty) return Bounds;

        float pad = Math.Max(WidthPt, 1f) * 0.75f + 1f;
        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        foreach (var p in Points)
        {
            if (p.X < minX) minX = p.X;
            if (p.Y < minY) minY = p.Y;
            if (p.X > maxX) maxX = p.X;
            if (p.Y > maxY) maxY = p.Y;
        }

        if (Points.Count == 0)
            Bounds = SKRect.Empty;
        else
            Bounds = new SKRect(minX - pad, minY - pad, maxX + pad, maxY + pad);

        BoundsDirty = false;
        return Bounds;
    }

    public InkStroke Clone()
    {
        var c = (InkStroke)MemberwiseClone();
        c.Points = new List<InkPoint>(Points);
        c.Bounds = Bounds;
        c.BoundsDirty = BoundsDirty;
        return c;
    }
}

/// <summary>一个页面的全部墨迹。</summary>
public sealed class InkPage
{
    [JsonPropertyName("index")] public int Index { get; set; }

    [JsonPropertyName("strokes")] public List<InkStroke> Strokes { get; set; } = new();
}

/// <summary>
/// 批注文档：与 PDF 原文完全解耦（sidecar），可单独备份/同步。
/// 文件扩展名 <c>.yunoink</c>，JSON 结构，便于第三方工具读写。
/// </summary>
public sealed class InkDocument
{
    public const string FileExtension = ".yunoink";
    public const int CurrentVersion = 1;

    [JsonPropertyName("version")] public int Version { get; set; } = CurrentVersion;

    /// <summary>绑定的 PDF 文件名（重命名后仍可提示用户重新关联）。</summary>
    [JsonPropertyName("sourceName")] public string? SourceName { get; set; }

    /// <summary>PDF 内容 SHA-256（前 16 字节 hex），用于检测"批注与文档不匹配"。</summary>
    [JsonPropertyName("sourceHash")] public string? SourceHash { get; set; }

    [JsonPropertyName("createdUtc")] public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;

    [JsonPropertyName("modifiedUtc")] public DateTimeOffset ModifiedUtc { get; set; } = DateTimeOffset.UtcNow;

    [JsonPropertyName("pages")] public List<InkPage> Pages { get; set; } = new();

    /// <summary>载入时检测到 sidecar 与当前 PDF 不是同一份（内容哈希不一致）。</summary>
    [JsonIgnore] public bool IsMismatched { get; set; }

    private readonly Dictionary<int, InkPage> _index = new();

    public InkPage Page(int pageIndex)
    {
        if (_index.TryGetValue(pageIndex, out var p)) return p;

        p = Pages.FirstOrDefault(x => x.Index == pageIndex) ?? new InkPage { Index = pageIndex };
        if (!Pages.Contains(p)) Pages.Add(p);
        _index[pageIndex] = p;
        return p;
    }

    public int StrokeCount => Pages.Sum(p => p.Strokes.Count);

    public int PageStrokeCount(int pageIndex) => _index.TryGetValue(pageIndex, out var p) ? p.Strokes.Count : 0;

    public void RemoveWhere(Func<InkStroke, bool> predicate)
    {
        foreach (var page in Pages)
        {
            int removed = page.Strokes.RemoveAll(s => predicate(s));
            if (removed > 0) ModifiedUtc = DateTimeOffset.UtcNow;
        }
    }

    public void Touch() => ModifiedUtc = DateTimeOffset.UtcNow;
}