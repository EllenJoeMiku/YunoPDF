using SkiaSharp;
using YunoPDF.Ink;

namespace YunoPDF.Rendering;

/// <summary>
/// 墨迹层缓存（分层缓存的第二层）。
///
/// <para><b>问题</b></para>
/// 一页上几百条贝塞尔路径，每帧全部重放会把平板的 Skia 光栅化打满（实测 400 笔约 9ms/帧）。
///
/// <para><b>做法</b></para>
/// 把"已提交的墨迹"烘焙到一张与页面同尺寸的离屏位图上（BGRA + 预乘 alpha），
/// 之后每帧只做一次 drawImage；只有下面三种情况才重建：
/// <list type="number">
///   <item>页码变化（换页）；</item>
///   <item>缩放跨越量化档位（避免低分辨率墨迹被放大发虚）；</item>
///   <item>笔迹集合变化（新增/撤销/擦除/切换主题导致的遮罩变化）。</item>
/// </list>
/// 正在书写的那一笔不进缓存，直接叠在上面画 —— 保证"落笔即见"，零延迟。
/// </summary>
public sealed class InkLayerCache : IDisposable
{
    /// <summary>墨迹层允许的最大像素边长。超过就降低档位，避免 4K 屏 + 6 倍缩放直接 OOM。</summary>
    private const int MaxDim = 6144;

    private SKBitmap? _layer;
    private SKImage? _image;
    private LayerKey _key;
    private bool _valid;

    /// <summary>当前墨迹层（可能为 null：尚未构建）。</summary>
    public SKBitmap? Layer => _layer;

    /// <summary>
    /// 当前墨迹层的 <see cref="SKImage"/> 包装（只建一次）。
    /// 调用方<b>不要 Dispose</b>，由本类在重建/释放时统一回收。
    /// </summary>
    public SKImage? Image
    {
        get
        {
            if (_layer is null) return null;
            return _image ??= SKImage.FromBitmap(_layer);
        }
    }

    /// <summary>该层对应的缩放（用于把层贴回页面时校正像素比）。</summary>
    public float CachedScale => _key.Scale;

    /// <summary>失效：下次 <see cref="Ensure"/> 时重建。</summary>
    public void Invalidate() => _valid = false;

    /// <summary>
    /// 确保墨迹层与当前状态一致；需要时重建。
    /// </summary>
    /// <param name="key">层身份（页、缩放、墨迹版本、遮罩版本）。</param>
    /// <param name="pageSizePt">页面尺寸（pt）。</param>
    /// <param name="strokes">该页已提交的笔画。</param>
    /// <param name="textRects">文字行矩形（页面坐标），荧光笔遮罩用。</param>
    /// <param name="renderer">墨迹渲染器（路径缓存）。</param>
    /// <param name="dpiScale">RenderScaling，决定层像素密度。</param>
    public void Ensure(in LayerKey key, SKSize pageSizePt, IReadOnlyList<InkStroke> strokes,
        IReadOnlyList<SKRect> textRects, InkRenderer renderer, float dpiScale)
    {
        if (_valid && _key.Equals(key) && _layer is not null)
            return;

        float effectiveScale = Math.Min(key.Scale * dpiScale, MaxDim / Math.Max(pageSizePt.Width, 1f));
        int w = Math.Max(1, (int)MathF.Ceiling(pageSizePt.Width * effectiveScale));
        int h = Math.Max(1, (int)MathF.Ceiling(pageSizePt.Height * effectiveScale));

        if (_layer is null || _layer.Width != w || _layer.Height != h)
        {
            _image?.Dispose();
            _image = null;
            _layer?.Dispose();
            _layer = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        }
        else
        {
            // 同一张位图重画：旧图像包装持有的是旧内容快照，必须丢掉重建
            _image?.Dispose();
            _image = null;
        }

        using (var canvas = new SKCanvas(_layer))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.Scale(w / Math.Max(pageSizePt.Width, 1f), h / Math.Max(pageSizePt.Height, 1f));
            renderer.Draw(canvas, strokes, textRects);
        }

        _key = key with { Scale = effectiveScale };
        _valid = true;
    }

    public void Dispose()
    {
        _image?.Dispose();
        _image = null;
        _layer?.Dispose();
        _layer = null;
        _valid = false;
    }
}

/// <summary>
/// 墨迹层身份。任一项变化都触发重建；
/// <see cref="InkVersion"/> 由 <see cref="InkRenderer.Version"/> 提供，笔迹一变就自增。
/// </summary>
public readonly record struct LayerKey(
    int PageIndex,
    float Scale,
    int InkVersion,
    int MaskVersion,
    int PageCount);