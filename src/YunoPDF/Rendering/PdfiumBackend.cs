using System.Runtime.InteropServices;
using PDFiumCore;
using SkiaSharp;
using YunoPDF.Ink;
using YunoPDF.Localization;

namespace YunoPDF.Rendering;

/// <summary>
/// PDFium 后端（Google PDFium，BSD-3-Clause；C# 绑定 PDFiumCore，Apache-2.0）。
///
/// 为什么选 PDFium：
///  • 渲染质量与 Chrome 内置 PDF 阅读器一致（CJK 字体、透明度组、混合模式支持完整）；
///  • 提供 <c>fpdf_edit</c> 矢量编辑 API，可以把笔迹作为真正的 PDF 路径写回，而不是贴一张大图；
///  • 原生库体积约 4.6MB，可随包分发，无需联网。
///
/// 线程模型：PDFium 的 <c>FPDF_DOCUMENT</c> 不是线程安全的，本类所有调用都走同一把锁，
/// 渲染在后台线程执行（见 <see cref="PageRenderCache"/>），锁粒度是"单页渲染"级别。
/// </summary>
public sealed class PdfiumBackend : IPdfBackend
{
    private static readonly object LibraryLock = new();
    private static bool _libraryReady;

    private readonly object _gate = new();
    private readonly byte[] _source;
    private readonly GCHandle _pinned;
    private FpdfDocumentT? _document;
    private bool _disposed;

    /// <summary>FPDFBitmap 的 BGRA 格式常量（fpdfview.h: FPDFBitmap_BGRA = 4）。</summary>
    private const int FpdfBitmapBgra = 4;

    /// <summary>
    /// 渲染标志（fpdfview.h）：
    ///  • FPDF_ANNOT (0x01)        —— 渲染文档中已有的注释（别人的高亮/表单也要显示）；
    ///  • FPDF_NO_NATIVETEXT 不开 —— 保持原生文字渲染，缩放后字形清晰；
    ///  • FPDF_LCD_TEXT 刻意不开 —— 彩色子像素抗锯齿在非 100% 缩放下会出彩边，改为灰度更稳。
    /// </summary>
    private const int RenderFlags = 0x01;

    public PdfiumBackend(byte[] pdfBytes)
    {
        _source = pdfBytes;
        _pinned = GCHandle.Alloc(_source, GCHandleType.Pinned);

        EnsureLibrary();

        lock (_gate)
        {
            _document = fpdfview.FPDF_LoadMemDocument(_pinned.AddrOfPinnedObject(), _source.Length, null);
            if (_document == null || _document.__Instance == IntPtr.Zero)
            {
                uint err = fpdfview.FPDF_GetLastError();
                _pinned.Free();
                throw new PdfException(err switch
                {
                    1 => Loc.T("pdf.err1"),
                    2 => Loc.T("pdf.err2"),
                    3 => Loc.T("pdf.err3"),
                    4 => Loc.T("pdf.err4"),
                    _ => Loc.F("pdf.errOther", err),
                });
            }

            PageCount = fpdfview.FPDF_GetPageCount(_document);
        }
    }

    public int PageCount { get; }

    private static void EnsureLibrary()
    {
        lock (LibraryLock)
        {
            if (_libraryReady) return;
            fpdfview.FPDF_InitLibrary();
            _libraryReady = true;
        }
    }

    public SKSize GetPageSize(int pageIndex)
    {
        lock (_gate)
        {
            double w = 0, h = 0;
            fpdfview.FPDF_GetPageSizeByIndex(_document!, pageIndex, ref w, ref h);
            if (w <= 0.5 || h <= 0.5)
            {
                // 少数文档页框异常，退回 A4
                return new SKSize(595f, 842f);
            }

            return new SKSize((float)w, (float)h);
        }
    }

    public int GetPageRotation(int pageIndex)
    {
        lock (_gate)
        {
            var page = fpdfview.FPDF_LoadPage(_document!, pageIndex);
            if (page == null || page.__Instance == IntPtr.Zero) return 0;
            try { return NormalizeRotation(fpdf_edit.FPDFPageGetRotation(page)); }
            finally { fpdfview.FPDF_ClosePage(page); }
        }
    }

    private static int NormalizeRotation(int r) => ((r % 360) + 360) % 360 switch
    {
        >= 45 and < 135 => 90,
        >= 135 and < 225 => 180,
        >= 225 and < 315 => 270,
        _ => 0,
    };

    public void RenderPage(int pageIndex, SKBitmap target)
    {
        lock (_gate)
        {
            var page = fpdfview.FPDF_LoadPage(_document!, pageIndex);
            if (page == null || page.__Instance == IntPtr.Zero)
                throw new PdfException(Loc.F("pdf.loadPage", pageIndex + 1));

            FpdfBitmapT? bitmap = null;
            try
            {
                // 直接把 PDFium 的像素写进 SKBitmap 的 native 内存：零拷贝
                bitmap = fpdfview.FPDFBitmapCreateEx(
                    target.Width, target.Height, FpdfBitmapBgra, target.GetPixels(), target.RowBytes);

                if (bitmap == null || bitmap.__Instance == IntPtr.Zero)
                    throw new PdfException(Loc.T("pdf.bitmap"));

                // 白底：PDF 页面本身通常无背景色，避免透明叠加后发灰
                fpdfview.FPDFBitmapFillRect(bitmap, 0, 0, target.Width, target.Height, 0xFFFFFFFF);

                fpdfview.FPDF_RenderPageBitmap(
                    bitmap, page, 0, 0, target.Width, target.Height, 0, RenderFlags);
            }
            finally
            {
                if (bitmap != null && bitmap.__Instance != IntPtr.Zero)
                    fpdfview.FPDFBitmapDestroy(bitmap);

                fpdfview.FPDF_ClosePage(page);
            }
        }
    }

    public IReadOnlyList<SKRect> GetTextLineRects(int pageIndex)
    {
        var result = new List<SKRect>(64);
        lock (_gate)
        {
            var page = fpdfview.FPDF_LoadPage(_document!, pageIndex);
            if (page == null || page.__Instance == IntPtr.Zero) return result;

            FpdfTextpageT? textPage = null;
            try
            {
                textPage = fpdf_text.FPDFTextLoadPage(page);
                if (textPage == null || textPage.__Instance == IntPtr.Zero) return result;

                int charCount = fpdf_text.FPDFTextCountChars(textPage);
                if (charCount <= 0) return result;

                int rectCount = fpdf_text.FPDFTextCountRects(textPage, 0, charCount);
                for (int i = 0; i < rectCount; i++)
                {
                    double left = 0, top = 0, right = 0, bottom = 0;
                    if (fpdf_text.FPDFTextGetRect(textPage, i, ref left, ref top, ref right, ref bottom) == 0)
                        continue;

                    // PDFium 返回 PDF 用户空间（原点左下、y 向上），转换为"原点左上、y 向下"
                    float pageH = fpdfview.FPDF_GetPageHeightF(page);
                    var rect = new SKRect(
                        (float)left,
                        pageH - (float)top,
                        (float)right,
                        pageH - (float)bottom);

                    if (rect.Width > 0.5f && rect.Height > 0.5f)
                        result.Add(rect);
                }
            }
            finally
            {
                if (textPage != null && textPage.__Instance != IntPtr.Zero)
                    fpdf_text.FPDFTextClosePage(textPage);
                fpdfview.FPDF_ClosePage(page);
            }
        }

        return result;
    }

    public string? GetTitle()
    {
        lock (_gate)
        {
            const int cap = 1024;
            var buf = Marshal.AllocHGlobal(cap);
            try
            {
                uint need = fpdf_doc.FPDF_GetMetaText(_document!, "Title", buf, cap);
                if (need == 0) return null;
                var s = Marshal.PtrToStringUni(buf)?.Trim('\0', ' ', '\uFEFF');
                return string.IsNullOrWhiteSpace(s) ? null : s;
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }
    }

    public string GetPageText(int pageIndex)
    {
        lock (_gate)
        {
            var page = fpdfview.FPDF_LoadPage(_document!, pageIndex);
            if (page == null || page.__Instance == IntPtr.Zero) return string.Empty;

            FpdfTextpageT? textPage = null;
            try
            {
                textPage = fpdf_text.FPDFTextLoadPage(page);
                if (textPage == null || textPage.__Instance == IntPtr.Zero) return string.Empty;

                int count = fpdf_text.FPDFTextCountChars(textPage);
                if (count <= 0) return string.Empty;

                var sb = new System.Text.StringBuilder(count + 16);
                for (int i = 0; i < count; i++)
                {
                    ushort ch = (ushort)fpdf_text.FPDFTextGetUnicode(textPage, i);
                    sb.Append(ch switch
                    {
                        0 => ' ',
                        '\r' or '\u0002' => '\n',
                        '\n' or '\u0003' => '\n',
                        _ => (char)ch,
                    });
                }

                return sb.ToString();
            }
            finally
            {
                if (textPage != null && textPage.__Instance != IntPtr.Zero)
                    fpdf_text.FPDFTextClosePage(textPage);
                fpdfview.FPDF_ClosePage(page);
            }
        }
    }

    /// <summary>
    /// 取矩形框内的文字。PDFium 的 <c>FPDFText_GetBoundedText</c> 用的是 PDF 用户空间
    /// （原点左下、y 向上），而本应用内部统一"原点左上、y 向下"，所以调用前要把 y 翻一次。
    /// </summary>
    public string GetTextInRect(int pageIndex, SKRect rect)
    {
        lock (_gate)
        {
            var page = fpdfview.FPDF_LoadPage(_document!, pageIndex);
            if (page == null || page.__Instance == IntPtr.Zero) return string.Empty;

            FpdfTextpageT? textPage = null;
            try
            {
                textPage = fpdf_text.FPDFTextLoadPage(page);
                if (textPage == null || textPage.__Instance == IntPtr.Zero) return string.Empty;

                float pageH = fpdfview.FPDF_GetPageHeightF(page);

                // 页面坐标（左上原点）→ PDF 用户空间（左下原点）
                double left = rect.Left;
                double right = rect.Right;
                double top = pageH - rect.Top;      // 屏幕上的上边 = PDF 里较高的 y
                double bottom = pageH - rect.Bottom;

                if (right <= left || top <= bottom) return string.Empty;

                // 先问长度（buflen = 0 时只返回所需长度），再按需分配；PDFium 以 UTF-16 码元计
                var probe = new ushort[1];
                int need = fpdf_text.FPDFTextGetBoundedText(textPage, left, top, right, bottom, ref probe[0], 0);
                if (need <= 0) return string.Empty;

                var buffer = new ushort[need + 2];
                int written = fpdf_text.FPDFTextGetBoundedText(textPage, left, top, right, bottom, ref buffer[0], buffer.Length);
                if (written <= 0) return string.Empty;

                var sb = new System.Text.StringBuilder(written);
                for (int i = 0; i < written && i < buffer.Length; i++)
                {
                    ushort ch = buffer[i];
                    sb.Append(ch switch
                    {
                        0 => ' ',
                        '\r' or '\u0002' => '\n',
                        '\n' or '\u0003' => '\n',
                        _ => (char)ch,
                    });
                }

                return sb.ToString().Trim('\0', ' ');
            }
            catch
            {
                return string.Empty;
            }
            finally
            {
                if (textPage != null && textPage.__Instance != IntPtr.Zero)
                    fpdf_text.FPDFTextClosePage(textPage);
                fpdfview.FPDF_ClosePage(page);
            }
        }
    }

    /// <summary>
    /// 把笔迹写成 PDF 矢量对象。
    ///
    /// 坐标系转换：应用内使用"原点左上、y 向下、单位 pt"，PDF 用户空间是"原点左下、y 向上"，
    /// 因此 y' = pageHeight - y；同时 X 不需要翻转（PDF 页面的 CropBox 原点在左下角时，
    /// 仅 y 反向即可与渲染结果吻合）。
    ///
    /// 描边路径用 <c>FPDFPathSetDrawMode(0, 1)</c>（只描边）；荧光笔用轮廓填充路径
    /// <c>(2, 0)</c>（非零环绕填充），并设置 <c>Multiply</c> 混合模式与半透明填充色，
    /// 这样在 Adobe/Foxit/Chrome 中都能得到接近原始观感的高亮。
    /// </summary>
    public byte[] ExportWithInk(IReadOnlyDictionary<int, IReadOnlyList<InkStroke>> ink)
    {
        lock (_gate)
        {
            if (_document == null) throw new PdfException(Loc.T("pdf.closed"));

            int pageCount = PageCount;
            for (int index = 0; index < pageCount; index++)
            {
                if (!ink.TryGetValue(index, out var strokes) || strokes.Count == 0) continue;

                var page = fpdfview.FPDF_LoadPage(_document, index);
                if (page == null || page.__Instance == IntPtr.Zero) continue;

                try
                {
                    float pageH = fpdfview.FPDF_GetPageHeightF(page);
                    foreach (var stroke in strokes)
                    {
                        if (stroke.Points.Count == 0) continue;
                        AppendStroke(page, stroke, pageH);
                    }

                    // 必须调用：把新增对象真正写入页面内容流
                    fpdf_edit.FPDFPageGenerateContent(page);
                }
                finally
                {
                    fpdfview.FPDF_ClosePage(page);
                }
            }

            using var ms = new MemoryStream(capacity: _source.Length + 64 * 1024);
            using var sink = new PdfWriteSink(ms);
            const uint noIncremental = 2;   // FPDF_NO_INCREMENTAL
            if (fpdf_save.FPDF_SaveAsCopy(_document, sink.Struct, noIncremental) == 0)
                throw new PdfException(Loc.T("pdf.saveFailed"));

            return ms.ToArray();
        }
    }

    private static void AppendStroke(FpdfPageT page, InkStroke stroke, float pageHeight)
    {
        var color = stroke.Color;
        uint r = (color >> 16) & 0xFF;
        uint g = (color >> 8) & 0xFF;
        uint b = color & 0xFF;

        var pts = stroke.Points;
        // PDF 用户空间：y 轴翻转
        float X(InkPoint p) => p.X;
        float Y(InkPoint p) => pageHeight - p.Y;

        if (stroke.Tool == InkToolKind.Highlighter)
        {
            // 荧光笔：把"中心线 + 线宽"扩成四边形条带，避免 PDF 端重复计算
            for (int i = 0; i < pts.Count - 1; i++)
            {
                var p1 = pts[i];
                var p2 = pts[i + 1];
                float dx = p2.X - p1.X, dy = p2.Y - p1.Y;
                float len = MathF.Sqrt(dx * dx + dy * dy);
                if (len < 0.01f) continue;

                float nx = -dy / len * stroke.WidthPt * 0.5f;
                float ny = dx / len * stroke.WidthPt * 0.5f;

                // 页面坐标系中取法线，转换到 PDF 空间时 y 取反
                var quad = fpdf_edit.FPDFPageObjCreateNewPath(p1.X + nx, pageHeight - (p1.Y + ny));
                if (quad == null) continue;

                fpdf_edit.FPDFPathLineTo(quad, p2.X + nx, pageHeight - (p2.Y + ny));
                fpdf_edit.FPDFPathLineTo(quad, p2.X - nx, pageHeight - (p2.Y - ny));
                fpdf_edit.FPDFPathLineTo(quad, p1.X - nx, pageHeight - (p1.Y - ny));
                fpdf_edit.FPDFPathClose(quad);

                fpdf_edit.FPDFPathSetDrawMode(quad, 2, 0);       // 非零环绕填充
                uint alpha = (uint)Math.Clamp(stroke.Opacity * 255f, 0, 255);
                fpdf_edit.FPDFPageObjSetFillColor(quad, r, g, b, alpha);
                if (!string.IsNullOrEmpty(stroke.BlendMode))
                    fpdf_edit.FPDFPageObjSetBlendMode(quad, stroke.BlendMode);

                fpdf_edit.FPDFPageInsertObject(page, quad);
            }

            return;
        }

        // 水性笔：真正的贝塞尔路径，保留曲率，缩放不失真
        var path = fpdf_edit.FPDFPageObjCreateNewPath(X(pts[0]), Y(pts[0]));
        if (path == null) return;

        if (pts.Count == 1)
        {
            // 单点：画一个极短线段，保证可见
            fpdf_edit.FPDFPathLineTo(path, X(pts[0]) + 0.1f, Y(pts[0]));
        }
        else
        {
            for (int i = 0; i < pts.Count - 1; i++)
            {
                var p0 = pts[Math.Max(i - 1, 0)];
                var p1 = pts[i];
                var p2 = pts[i + 1];
                var p3 = pts[Math.Min(i + 2, pts.Count - 1)];

                // 与 Skia 端 InkPathBuilder 完全一致的 Catmull-Rom 转贝塞尔
                float c1x = p1.X + (p2.X - p0.X) / 6f;
                float c1y = p1.Y + (p2.Y - p0.Y) / 6f;
                float c2x = p2.X - (p3.X - p1.X) / 6f;
                float c2y = p2.Y - (p3.Y - p1.Y) / 6f;

                fpdf_edit.FPDFPathBezierTo(path, c1x, pageHeight - c1y, c2x, pageHeight - c2y, p2.X, pageHeight - p2.Y);
            }
        }

        fpdf_edit.FPDFPathSetDrawMode(path, 0, 1);               // 只描边
        fpdf_edit.FPDFPageObjSetStrokeColor(path, r, g, b, 255);
        fpdf_edit.FPDFPageObjSetStrokeWidth(path, Math.Max(stroke.WidthPt, 0.3f));
        fpdf_edit.FPDFPageObjSetLineCap(path, 1);                // 圆头
        fpdf_edit.FPDFPageObjSetLineJoin(path, 1);               // 圆角
        fpdf_edit.FPDFPageInsertObject(page, path);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;

            if (_document != null && _document.__Instance != IntPtr.Zero)
            {
                fpdfview.FPDF_CloseDocument(_document);
                _document = null;
            }
        }

        if (_pinned.IsAllocated)
            _pinned.Free();
    }

    /// <summary>桥接 PDFium 的 FPDF_FILEWRITE 回调，把数据写进托管流。</summary>
    private sealed class PdfWriteSink : IDisposable
    {
        private readonly Stream _stream;
        private readonly FPDF_FILEWRITE_ _fileWrite = new();
        // 必须保持委托引用，否则被 GC 回收后原生回调会崩溃
        private readonly PDFiumCore.Delegates.Func_int___IntPtr___IntPtr_uint _callback;

        public PdfWriteSink(Stream stream)
        {
            _stream = stream;
            _callback = WriteBlock;
            _fileWrite.Version = 1;
            _fileWrite.WriteBlock = _callback;
        }

        public FPDF_FILEWRITE_ Struct => _fileWrite;

        private int WriteBlock(IntPtr pThis, IntPtr data, uint size)
        {
            if (size == 0) return 1;
            var buffer = new byte[size];
            Marshal.Copy(data, buffer, 0, (int)size);
            _stream.Write(buffer, 0, buffer.Length);
            return 1;
        }

        public void Dispose()
        {
            GC.KeepAlive(_callback);
            _fileWrite.Dispose();
        }
    }
}

/// <summary>PDF 解析/渲染异常。</summary>
public sealed class PdfException : Exception
{
    public PdfException(string message) : base(message) { }
    public PdfException(string message, Exception inner) : base(message, inner) { }
}