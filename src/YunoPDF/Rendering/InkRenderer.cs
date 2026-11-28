using System.Collections.Concurrent;
using SkiaSharp;
using YunoPDF.Ink;

namespace YunoPDF.Rendering;

/// <summary>
/// 墨迹矢量渲染器（分层缓存的"几何层"）。
///
/// <para><b>为什么还要一层缓存</b></para>
/// SKPath 的构建（Catmull-Rom → 三次贝塞尔，每条 20 点）大约 40µs/笔，
/// 100 笔就要 4ms —— 在一帧 16.7ms 的预算里这已经不可接受。
/// 因此每个 <see cref="InkStroke"/> 只构建一次 SKPath 并缓存，
/// 之后无论缩放/平移多少次都复用同一条路径（路径建在"页面 pt 坐标系"里，
/// 缩放只改画布矩阵，不会让路径失效）。
///
/// <para><b>混合模式</b></para>
/// 水性笔：<c>SrcOver</c> 不透明填充（变宽轮廓，支持压感）；
/// 荧光笔：<c>Multiply</c> 正片叠底 + 半透明描边，
/// 在白纸上等效于"淡色马克笔"，压住黑色文字时仍可读 —— 这与真实荧光笔的物理混色一致。
/// 若用户想要更"亮"的效果，可切 Overlay；Normal 则完全按普通透明度叠加。
/// </summary>
public sealed class InkRenderer
{
    /// <summary>缓存条目：路径 + 构建时该笔画的修订号。</summary>
    private sealed class PathEntry
    {
        public SKPath Path = null!;
        public int Revision;
    }

    private readonly ConcurrentDictionary<InkStroke, PathEntry> _pathCache = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// 待释放的旧路径。
    /// 书写中每次追加点都会重建路径，旧对象可能仍被"渲染线程上一帧"持有，
    /// 立刻 Dispose 有崩溃风险；延迟一帧再释放既安全又不会无限堆积。
    /// </summary>
    private readonly ConcurrentQueue<SKPath> _retired = new();

    /// <summary>几何版本号：每次提交/撤销/擦除后自增，供离屏层判断是否需要重建。</summary>
    public int Version { get; private set; }

    /// <summary>版本变化通知（<see cref="InkLayerCache"/> 据此失效）。</summary>
    public event Action? VersionChanged;

    public void Invalidate()
    {
        Version++;
        VersionChanged?.Invoke();
    }

    public void ClearCache()
    {
        foreach (var e in _pathCache.Values) e.Path.Dispose();
        _pathCache.Clear();
        DrainRetired();
        Invalidate();
    }

    /// <summary>释放上一帧淘汰下来的旧路径（画完一帧后调用）。</summary>
    public void DrainRetired()
    {
        while (_retired.TryDequeue(out var p)) p.Dispose();
    }

    /// <summary>丢弃某一笔画的缓存（抬笔定稿后调用，避免缓存无限增长）。</summary>
    public void DropCache(InkStroke stroke)
    {
        if (_pathCache.TryRemove(stroke, out var e)) _retired.Enqueue(e.Path);
    }

    private SKPath GetPath(InkStroke stroke)
    {
        // 关键：书写中的笔画每追加一个点都在变长，缓存必须带修订号比对。
        // 只按引用命中会一直复用"第一版"路径（可能只有一两个点），
        // 用户看到的就是一整笔只画出开头一小段 —— 断断续续的短划。
        if (_pathCache.TryGetValue(stroke, out var cached) && cached.Revision == stroke.Revision)
            return cached.Path;

        // 荧光笔用"中心线 + 粗描边"，水性笔用"描边中心线"（见 DrawLayer 里的描边策略）
        SKPath path = InkPathBuilder.BuildCenterLine(stroke);

        if (_pathCache.TryGetValue(stroke, out var old))
        {
            // 原地替换：先把新路径交出去，旧的排队延后释放
            var dead = old.Path;
            old.Path = path;
            old.Revision = stroke.Revision;
            _retired.Enqueue(dead);
            return path;
        }

        _pathCache[stroke] = new PathEntry { Path = path, Revision = stroke.Revision };
        return path;
    }

    /// <summary>
    /// 仅供测试/诊断：取某笔画的渲染路径。
    /// 用于回归验证"一整笔是否得到整条路径"（断断续续 bug 的判据）。
    /// </summary>
    public SKPath GetPathForTest(InkStroke stroke) => GetPath(stroke);

    /// <summary>
    /// 绘制一页的全部墨迹（坐标单位 = 页面 pt，调用方需先把画布变换到页面坐标系）。
    /// </summary>
    /// <param name="canvas">已应用"页面 → 目标"矩阵的画布。</param>
    /// <param name="strokes">该页笔画（可含正在书写的临时笔）。</param>
    /// <param name="textRects">文字行矩形（页面坐标）；无文字层时传空集合。</param>
    /// <param name="selectedIds">选中高亮的笔画 ID。</param>
    public void Draw(SKCanvas canvas, IReadOnlyList<InkStroke> strokes, IReadOnlyList<SKRect> textRects,
        IReadOnlySet<string>? selectedIds = null)
    {
        // 荧光笔垫底、水性笔在上 —— 与真实阅读顺序一致（高亮在下，笔记压上去）
        DrawLayer(canvas, strokes, InkToolKind.Highlighter, textRects, selectedIds);
        DrawLayer(canvas, strokes, InkToolKind.Pen, textRects, selectedIds);
    }

    private void DrawLayer(SKCanvas canvas, IReadOnlyList<InkStroke> strokes, InkToolKind tool,
        IReadOnlyList<SKRect> textRects, IReadOnlySet<string>? selectedIds)
    {
        SKPath? mask = null;
        bool maskBuilt = false;

        try
        {
            foreach (var stroke in strokes)
            {
                if (stroke.Tool != tool || stroke.Points.Count == 0) continue;

                var path = GetPath(stroke);
                using var paint = CreatePaint(stroke);

                // 单点（"点一下"）：中心线退化成一个圆路径，描边只会得到空心圆环，
                // 必须改用填充，否则用户点一下就什么都看不见。
                if (stroke.Points.Count == 1)
                {
                    paint.Style = SKPaintStyle.Fill;
                }

                // 荧光笔"仅在文字下方"：用文字行矩形求并集做裁剪，
                // 笔画只落在文字行内，不会溢出到行间距弄脏版面。
                //
                // 但裁剪是把双刃剑：如果这一笔完全没落在任何文字行上（写在页边、
                // 图表区、或者文字层还没解析完），ClipPath 会把整笔裁成空白 ——
                // 用户看到的就是"荧光笔有时候写不出来"。所以先判断笔画包围盒
                // 与文字行是否相交，不相交就退回不裁剪，宁可高亮溢出也不能吞笔。
                bool useMask = tool == InkToolKind.Highlighter && stroke.TextMask
                               && textRects.Count > 0 && IntersectsAny(path, textRects);
                if (useMask)
                {
                    if (!maskBuilt)
                    {
                        mask = InkPathBuilder.BuildMask(textRects, null, expand: 1.5f);
                        maskBuilt = true;
                    }

                    canvas.Save();
                    canvas.ClipPath(mask, SKClipOperation.Intersect, antialias: true);
                }

                canvas.DrawPath(path, paint);

                if (useMask) canvas.Restore();

                // 选中反馈：外描一圈淡蓝轮廓（触屏上没有"蚂蚁线"概念，色块更醒目）
                if (selectedIds is { Count: > 0 } && selectedIds.Contains(stroke.Id))
                {
                    using var halo = new SKPaint
                    {
                        Style = SKPaintStyle.Stroke,
                        StrokeWidth = Math.Max(stroke.WidthPt, 1f) + 6f,
                        Color = new SKColor(0x33, 0x99, 0xFF, 0x8C),
                        IsAntialias = true,
                        BlendMode = SKBlendMode.SrcOver,
                    };
                    canvas.DrawPath(path, halo);
                }
            }
        }
        finally
        {
            mask?.Dispose();
        }
    }

    /// <summary>
    /// <summary>
    /// 笔画包围盒是否与任一文字行矩形相交（含笔宽外扩）。
    /// 用于决定荧光笔要不要做"仅文字下方"的裁剪：完全不相交时裁剪会把整笔裁空。
    /// </summary>
    private static bool IntersectsAny(SKPath path, IReadOnlyList<SKRect> textRects)
    {
        var bounds = path.Bounds;
        if (bounds.Width <= 0 && bounds.Height <= 0) return false;

        // 笔画有粗细，用略大的包围盒判定，避免贴边的笔画被误判为不相交
        bounds.Inflate(4f, 4f);

        for (int i = 0; i < textRects.Count; i++)
        {
            var r = textRects[i];
            r.Inflate(1.5f, 1.5f);
            if (bounds.IntersectsWith(r)) return true;
        }

        return false;
    }

    /// 按工具类型建画笔。
    /// </summary>
    private static SKPaint CreatePaint(InkStroke stroke)
    {
        // ARGB 位拆解（避免字符串解析的分配与歧义）
        byte a = (byte)((stroke.Color >> 24) & 0xFF);
        byte r = (byte)((stroke.Color >> 16) & 0xFF);
        byte g = (byte)((stroke.Color >> 8) & 0xFF);
        byte b = (byte)(stroke.Color & 0xFF);

        if (stroke.Tool == InkToolKind.Highlighter)
        {
            byte alpha = (byte)Math.Clamp(stroke.Opacity * 255f, 8f, 255f);
            return new SKPaint
            {
                Style = SKPaintStyle.Stroke,
                StrokeWidth = stroke.WidthPt,
                StrokeCap = SKStrokeCap.Butt,       // 平头，像记号笔笔头
                StrokeJoin = SKStrokeJoin.Round,
                Color = new SKColor(r, g, b, alpha),
                IsAntialias = true,
                BlendMode = stroke.BlendMode switch
                {
                    "Overlay" => SKBlendMode.Overlay,
                    "Screen" => SKBlendMode.Screen,
                    "Normal" => SKBlendMode.SrcOver,
                    _ => SKBlendMode.Multiply,      // 默认正片叠底，最接近真实荧光笔
                },
            };
        }

        return new SKPaint
        {
            // 水性笔改用"中心线 + 圆头圆角描边"（以前是变宽轮廓填充）。
            // 填充轮廓在急转弯处会自相交，非零环绕规则下自交区域被挖空 ——
            // 这就是用户看到的"笔迹空心 / 断成一截截"。描边法不存在自相交问题，
            // 且圆头让相邻段自然衔接，线条始终连贯。
            Style = SKPaintStyle.Stroke,
            StrokeWidth = Math.Max(stroke.WidthPt, 0.5f),
            StrokeCap = SKStrokeCap.Round,
            StrokeJoin = SKStrokeJoin.Round,
            Color = new SKColor(r, g, b, a),
            IsAntialias = true,
            BlendMode = SKBlendMode.SrcOver,
        };
    }

    /// <summary>把一页墨迹渲染成整页位图（导出缩略图 / 分享图片用）。</summary>
    public SKBitmap RenderPageBitmap(SKBitmap content, IReadOnlyList<InkStroke> strokes,
        IReadOnlyList<SKRect> textRects, SKSize pageSize, int width)
    {
        float scale = width / Math.Max(pageSize.Width, 1f);
        int height = Math.Max(1, (int)MathF.Round(pageSize.Height * scale));
        var bmp = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));

        using (var canvas = new SKCanvas(bmp))
        {
            canvas.Clear(SKColors.White);
            using (var img = SKImage.FromBitmap(content))
                canvas.DrawImage(img, new SKRect(0, 0, width, height));
            canvas.Scale(scale);
            Draw(canvas, strokes, textRects);
        }

        return bmp;
    }
}