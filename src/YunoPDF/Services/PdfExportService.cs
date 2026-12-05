using Avalonia.Platform.Storage;
using SkiaSharp;
using YunoPDF.Ink;
using YunoPDF.Rendering;
using YunoPDF.Localization;

namespace YunoPDF.Services;

/// <summary>
/// "另存为带笔迹的 PDF"。
///
/// 两种实现，按后端能力自动选择：
///  • <b>矢量导出</b>（PDFium）：把每一笔写回成真正的 PDF 路径对象，
///    文件只增大几十 KB，缩放不失真，其他阅读器里也能看出"这是在 PDF 上画的"；
///  • <b>栅格回退</b>（其他后端）：把 页面位图 + 墨迹 合成整页 PNG 再嵌入 PDF，
///    文件会明显变大，但能保证任何后端都导得出来。
///
/// 导出永远写"新文件"，不覆盖原 PDF —— 避免用户误操作丢失原稿。
/// </summary>
public static class PdfExportService
{
    /// <summary>导出结果。</summary>
    public sealed record Result(bool Success, string? Path, string Message, int StrokeCount);

    /// <summary>
    /// 把当前会话的笔迹合成为新 PDF。
    /// </summary>
    /// <param name="session">文档会话。</param>
    /// <param name="targetPath">目标路径（已由用户在选择器里确认）。</param>
    public static async Task<Result> SaveAnnotatedAsync(DocumentSession session, string targetPath)
    {
        try
        {
            var inkByPage = new Dictionary<int, IReadOnlyList<InkStroke>>();
            int total = 0;

            foreach (var page in session.Ink.Pages)
            {
                if (page.Strokes.Count == 0) continue;
                inkByPage[page.Index] = page.Strokes;
                total += page.Strokes.Count;
            }

            if (total == 0)
                return new Result(false, null, Localization.Loc.T("export.noInk"), 0);

            // 矢量导出（PDFium）。其它后端会抛 NotSupportedException，走栅格回退。
            byte[] bytes;
            try
            {
                bytes = await Task.Run(() => session.Backend.ExportWithInk(inkByPage)).ConfigureAwait(false);
            }
            catch (NotSupportedException)
            {
                bytes = await Task.Run(() => RasterFallback(session, inkByPage)).ConfigureAwait(false);
            }

            var dir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            await File.WriteAllBytesAsync(targetPath, bytes).ConfigureAwait(false);

            double sizeKb = bytes.Length / 1024.0;
            return new Result(true, targetPath,
                Localization.Loc.F("export.done", total, Path.GetFileName(targetPath), sizeKb), total);
        }
        catch (Exception ex)
        {
            return new Result(false, null, Localization.Loc.F("export.failed", ex.Message), 0);
        }
    }

    /// <summary>
    /// 栅格回退：逐页把"PDF 渲染 + 墨迹"合成为 PNG，再用 SkiaSharp 的 SKDocument 重新打包成 PDF。
    /// </summary>
    private static byte[] RasterFallback(DocumentSession session,
        IReadOnlyDictionary<int, IReadOnlyList<InkStroke>> inkByPage)
    {
        const float exportDpi = 150f;
        using var ms = new MemoryStream();

        using (var pdf = SKDocument.CreatePdf(ms))
        {
            for (int i = 0; i < session.PageCount; i++)
            {
                var size = session.GetPageSize(i);

                // SKDocument 使用 pt 为单位
                var canvas = pdf.BeginPage(size.Width, size.Height);
                canvas.Clear(SKColors.White);

                // 页面内容：按 150 DPI 渲染后缩放到 pt 空间
                float scale = exportDpi / 72f;
                using (var bmp = new SKBitmap(
                           Math.Max(1, (int)(size.Width * scale)),
                           Math.Max(1, (int)(size.Height * scale)),
                           SKColorType.Bgra8888, SKAlphaType.Opaque))
                {
                    session.Backend.RenderPage(i, bmp);
                    using var img = SKImage.FromBitmap(bmp);
                    canvas.DrawImage(img, new SKRect(0, 0, size.Width, size.Height),
                        new SKPaint { FilterQuality = SKFilterQuality.High });
                }

                // 墨迹：直接画在 pt 空间，天然矢量
                if (inkByPage.TryGetValue(i, out var strokes))
                    session.Renderer.Draw(canvas, strokes, Array.Empty<SKRect>());

                pdf.EndPage();
            }

            pdf.Close();
        }

        return ms.ToArray();
    }

    /// <summary>建议的默认文件名：原文件名 + "（带批注）"。</summary>
    public static string SuggestFileName(DocumentSession session)
    {
        var stem = Path.GetFileNameWithoutExtension(session.FilePath);
        var dir = Path.GetDirectoryName(session.FilePath) ?? string.Empty;
        return Path.Combine(dir, $"{stem}{Localization.Loc.T("export.suffix")}.pdf");
    }

    /// <summary>弹出系统保存对话框并导出。</summary>
    public static async Task<Result> SaveWithPickerAsync(DocumentSession session, IStorageProvider storage)
    {
        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Localization.Loc.T("export.title"),
            SuggestedFileName = Path.GetFileName(SuggestFileName(session)),
            DefaultExtension = "pdf",
            ShowOverwritePrompt = true,
            FileTypeChoices = new[]
            {
                new FilePickerFileType(Localization.Loc.T("export.pdfType")) { Patterns = new[] { "*.pdf" }, MimeTypes = new[] { "application/pdf" } },
            },
        });

        if (file is null)
            return new Result(false, null, Localization.Loc.T("export.cancelled"), 0);

        return await SaveAnnotatedAsync(session, file.Path.LocalPath);
    }
}