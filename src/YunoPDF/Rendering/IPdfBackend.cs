using SkiaSharp;

namespace YunoPDF.Rendering;

/// <summary>
/// 页面渲染后端抽象。
/// 设计目标：让"阅读器 View"与"具体 PDF 引擎"解耦，方便替换为 MuPDF / Pdfium / 其他商业内核。
/// </summary>
public interface IPdfBackend : IDisposable
{
    int PageCount { get; }

    /// <summary>页面在 72 DPI（PDF pt）下的尺寸，未含旋转。</summary>
    SKSize GetPageSize(int pageIndex);

    /// <summary>页面旋转角（0/90/180/270）。</summary>
    int GetPageRotation(int pageIndex);

    /// <summary>
    /// 把第 <paramref name="pageIndex"/> 页渲染进调用方提供的 <paramref name="target"/>（BGRA，非预乘）。
    /// 直接渲染到目标位图内存，避免多一次全尺寸拷贝。
    /// </summary>
    void RenderPage(int pageIndex, SKBitmap target);

    /// <summary>
    /// 文字行矩形（页面坐标，pt，原点左上）。用于荧光笔"仅文字下方"遮罩。
    /// 无文字层时返回空集合。
    /// </summary>
    IReadOnlyList<SKRect> GetTextLineRects(int pageIndex);

    /// <summary>
    /// 把笔迹作为矢量对象写回 PDF，返回新的 PDF 字节流（不修改原文件）。
    /// <paramref name="ink"/> 为按页组织的笔画。
    /// </summary>
    byte[] ExportWithInk(IReadOnlyDictionary<int, IReadOnlyList<Ink.InkStroke>> ink);

    /// <summary>文档标题（元数据，用于窗口标题/最近文件）。</summary>
    string? GetTitle();

    /// <summary>当前页的纯文本（用于"复制文本"与调试；无文字层返回空串）。</summary>
    string GetPageText(int pageIndex);

    /// <summary>
    /// 取出落在矩形框内的文字（页面坐标 pt，原点左上），用于"选择文本"工具。
    /// 后端不支持文字层时返回空串。
    /// </summary>
    string GetTextInRect(int pageIndex, SKRect rect);
}