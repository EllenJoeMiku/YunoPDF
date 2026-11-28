using SkiaSharp;

namespace YunoPDF.Ink;

/// <summary>
/// 墨迹几何构建：把离散采样点变成平滑的 SKPath。
///
/// 算法：Catmull-Rom → 三次贝塞尔（Cubic Bezier）。
/// 对相邻四点 P0..P3，P1→P2 段转换为：
///   C1 = P1 + (P2 - P0) / 6 * tension
///   C2 = P2 - (P3 - P1) / 6 * tension
/// tension = 1.0 时曲线经过所有采样点且切线连续（C1 连续），手感最接近真实笔迹。
/// 相比"直接连线"或"中点二次贝塞尔"，Catmull-Rom 不会在拐角处产生"削角"。
/// </summary>
public static class InkPathBuilder
{
    /// <summary>张力系数：1.0 = 标准 Catmull-Rom；调小(&lt;1)更"硬"，调大(&gt;1)更"飘"。</summary>
    public const float Tension = 1.0f;

    /// <summary>
    /// 构建"中心线"路径（用于荧光笔、细笔画、命中测试）。
    /// <paramref name="scale"/>：页面坐标 → 目标像素的缩放（renderDpi / 72）。
    /// </summary>
    public static SKPath BuildCenterLine(InkStroke stroke, float scale = 1f, SKRect? offset = null)
    {
        var path = new SKPath();
        var pts = stroke.Points;
        int n = pts.Count;
        if (n == 0) return path;

        float ox = offset?.Left ?? 0, oy = offset?.Top ?? 0;
        SKPoint P(int i) => new((pts[i].X - ox) * scale, (pts[i].Y - oy) * scale);

        if (n == 1)
        {
            var p = P(0);
            // 单点：用一个极小圆点占位，保证"点一下"也能留下墨点
            path.AddCircle(p.X, p.Y, Math.Max(stroke.WidthPt * scale * 0.5f, 0.6f));
            return path;
        }

        path.MoveTo(P(0));

        if (n == 2)
        {
            path.LineTo(P(1));
            return path;
        }

        for (int i = 0; i < n - 1; i++)
        {
            var p0 = P(Math.Max(i - 1, 0));
            var p1 = P(i);
            var p2 = P(i + 1);
            var p3 = P(Math.Min(i + 2, n - 1));

            var c1 = new SKPoint(p1.X + (p2.X - p0.X) / 6f * Tension, p1.Y + (p2.Y - p0.Y) / 6f * Tension);
            var c2 = new SKPoint(p2.X - (p3.X - p1.X) / 6f * Tension, p2.Y - (p3.Y - p1.Y) / 6f * Tension);
            path.CubicTo(c1, c2, p2);
        }

        return path;
    }

    /// <summary>
    /// 构建"变宽"轮廓路径：模拟真实笔尖随压力/速度变化的粗细。
    /// 做法：对每个采样点计算切线法线，向两侧各偏移 w/2，得到左右两条折线，再首尾各接一个半圆封口。
    /// 这样得到的填充路径在拐弯处比"描边"更自然，且能表达压感。
    /// </summary>
    /// <param name="minRatio">最细处相对基准宽度的比例（0.35 表示最细为标称的 35%）。</param>
    /// <param name="pressureInfluence">压力对宽度的影响权重 0..1；触摸屏无压感时可传 0。</param>
    public static SKPath BuildRibbon(InkStroke stroke, float scale, SKRect? offset, float minRatio = 0.45f, float pressureInfluence = 0.6f)
    {
        var pts = stroke.Points;
        int n = pts.Count;
        var path = new SKPath();
        if (n == 0) return path;

        float ox = offset?.Left ?? 0, oy = offset?.Top ?? 0;
        float baseW = Math.Max(stroke.WidthPt * scale, 0.8f);

        if (n == 1)
        {
            path.AddCircle((pts[0].X - ox) * scale, (pts[0].Y - oy) * scale, baseW * 0.5f);
            return path;
        }

        var left = new SKPoint[n];
        var right = new SKPoint[n];
        float baseT = pts[0].T;

        for (int i = 0; i < n; i++)
        {
            var prev = pts[Math.Max(i - 1, 0)];
            var next = pts[Math.Min(i + 1, n - 1)];
            float tx = (next.X - prev.X) * scale;
            float ty = (next.Y - prev.Y) * scale;
            float len = MathF.Sqrt(tx * tx + ty * ty);
            if (len < 1e-4f) { tx = 1; ty = 0; len = 1; }
            tx /= len; ty /= len;

            // 法线 = 切线逆时针旋转 90°
            float nx = -ty, ny = tx;

            float p = pts[i].Pressure <= 0 ? 0.5f : pts[i].Pressure;
            float w = baseW * (1f + pressureInfluence * (p - 0.5f) * 2f);
            w = Math.Max(w, baseW * minRatio);

            float cx = (pts[i].X - ox) * scale;
            float cy = (pts[i].Y - oy) * scale;
            left[i] = new SKPoint(cx + nx * w * 0.5f, cy + ny * w * 0.5f);
            right[i] = new SKPoint(cx - nx * w * 0.5f, cy - ny * w * 0.5f);
        }

        // 左半边：用二次贝塞尔穿过相邻点中点，避免折线感
        path.MoveTo(left[0]);
        for (int i = 1; i < n; i++)
        {
            var mid = Mid(left[i - 1], left[i]);
            path.QuadTo(left[i - 1], mid);
        }
        path.LineTo(left[n - 1]);

        // 末端圆头
        var end = new SKPoint((pts[n - 1].X - ox) * scale, (pts[n - 1].Y - oy) * scale);
        path.ArcTo(new SKRect(end.X - baseW * 0.5f, end.Y - baseW * 0.5f, end.X + baseW * 0.5f, end.Y + baseW * 0.5f),
            0, 180, false);

        // 右半边回程
        path.LineTo(right[n - 1]);
        for (int i = n - 1; i > 0; i--)
        {
            var mid = Mid(right[i], right[i - 1]);
            path.QuadTo(right[i], mid);
        }
        path.LineTo(right[0]);

        var start = new SKPoint((pts[0].X - ox) * scale, (pts[0].Y - oy) * scale);
        path.ArcTo(new SKRect(start.X - baseW * 0.5f, start.Y - baseW * 0.5f, start.X + baseW * 0.5f, start.Y + baseW * 0.5f),
            180, 180, false);
        path.Close();
        return path;
    }

    private static SKPoint Mid(SKPoint a, SKPoint b) => new((a.X + b.X) * 0.5f, (a.Y + b.Y) * 0.5f);

    /// <summary>把若干文字行矩形合并成一个遮罩路径（荧光笔"仅文字下方"裁剪）。</summary>
    public static SKPath BuildMask(IEnumerable<SKRect> rects, SKRect? offset, float expand = 0f)
    {
        var path = new SKPath();
        float ox = offset?.Left ?? 0, oy = offset?.Top ?? 0;
        foreach (var r in rects)
        {
            var rr = new SKRect(r.Left - ox - expand, r.Top - oy - expand, r.Right - ox + expand, r.Bottom - oy + expand);
            path.AddRect(rr);
        }

        return path;
    }

    /// <summary>
    /// 点到墨迹的最短距离（页面坐标），用于橡皮擦命中测试。
    /// 采样折线近似 + 阈值，复杂度 O(点数)，一次命中测试通常 &lt; 0.05ms。
    /// </summary>
    public static bool HitTest(InkStroke stroke, SKPoint pagePoint, float tolerancePt)
    {
        var pts = stroke.Points;
        if (pts.Count == 0) return false;
        float tol = tolerancePt + stroke.WidthPt * 0.5f;

        if (pts.Count == 1)
            return Distance(pts[0].X, pts[0].Y, pagePoint) <= tol;

        for (int i = 0; i < pts.Count - 1; i++)
        {
            if (SegmentDistance(pts[i].X, pts[i].Y, pts[i + 1].X, pts[i + 1].Y, pagePoint) <= tol)
                return true;
        }

        return false;
    }

    private static float Distance(float x, float y, SKPoint p)
    {
        float dx = x - p.X, dy = y - p.Y;
        return MathF.Sqrt(dx * dx + dy * dy);
    }

    private static float SegmentDistance(float ax, float ay, float bx, float by, SKPoint p)
    {
        float vx = bx - ax, vy = by - ay;
        float len2 = vx * vx + vy * vy;
        float t = len2 <= 1e-6f ? 0 : ((p.X - ax) * vx + (p.Y - ay) * vy) / len2;
        t = Math.Clamp(t, 0f, 1f);
        float px = ax + vx * t, py = ay + vy * t;
        float dx = p.X - px, dy = p.Y - py;
        return MathF.Sqrt(dx * dx + dy * dy);
    }
}