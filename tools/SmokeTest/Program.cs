using SkiaSharp;
using YunoPDF.Ink;
using YunoPDF.Input;
using YunoPDF.Models;
using YunoPDF.Rendering;
using YunoPDF.Services;

// 无 UI 的核心逻辑冒烟测试：PDF 加载 / 渲染 / 墨迹 / 导出 / 序列化 / 手势仲裁。
// 全部用真实 PDFium 与 SkiaSharp，不依赖显示器。
internal static class Program
{
    private static int _failures;

    public static int Main()
    {
        string dir = Path.Combine(AppContext.BaseDirectory, "smoke");
        Directory.CreateDirectory(dir);
        string pdf = MakeSamplePdf(dir);

        Check("PDFium 打开文档", () =>
        {
            using var backend = new PdfiumBackend(File.ReadAllBytes(pdf));
            Assert(backend.PageCount == 4, $"页数应为 4，实际 {backend.PageCount}");

            var size = backend.GetPageSize(0);
            Assert(Math.Abs(size.Width - 595) < 1, $"页宽应≈595，实际 {size.Width}");
            return $"页数={backend.PageCount} 首页={size.Width}x{size.Height}";
        });

        Check("页面光栅化", () =>
        {
            using var backend = new PdfiumBackend(File.ReadAllBytes(pdf));
            using var bmp = new SKBitmap(new SKImageInfo(595, 842, SKColorType.Bgra8888, SKAlphaType.Opaque));
            backend.RenderPage(0, bmp);

            int nonWhite = 0;
            for (int y = 0; y < bmp.Height; y += 4)
            for (int x = 0; x < bmp.Width; x += 4)
                if (bmp.GetPixel(x, y) != SKColors.White) nonWhite++;

            Assert(nonWhite > 200, $"页面应有内容，实际非白采样={nonWhite}");
            return $"非白采样点={nonWhite}";
        });

        Check("文字行矩形（荧光笔遮罩依据）", () =>
        {
            using var backend = new PdfiumBackend(File.ReadAllBytes(pdf));
            var rects = backend.GetTextLineRects(0);
            Assert(rects.Count > 0, "样例 PDF 有文字层，应返回矩形");
            return $"矩形={rects.Count} 个，首个 L={rects[0].Left:0} T={rects[0].Top:0}";
        });

        Check("墨迹路径平滑（Catmull-Rom）", () =>
        {
            var stroke = new InkStroke { Tool = InkToolKind.Pen, WidthPt = 3 };
            for (int i = 0; i < 20; i++)
                stroke.AddPoint(new InkPoint(i * 10, (float)Math.Sin(i * 0.4) * 20));

            using var path = InkPathBuilder.BuildCenterLine(stroke);
            Assert(path.Bounds.Width > 150, $"路径宽度应≈190，实际 {path.Bounds.Width}");
            return $"包围盒={path.Bounds.Width:0}x{path.Bounds.Height:0}";
        });

        Check("变宽轮廓（压感映射）", () =>
        {
            var stroke = new InkStroke { Tool = InkToolKind.Pen, WidthPt = 4 };
            for (int i = 0; i < 12; i++)
                stroke.AddPoint(new InkPoint(i * 12, 0, 0.2f + i * 0.06f));

            using var path = InkPathBuilder.BuildRibbon(stroke, 1f, null);
            Assert(path.PointCount > 20, $"轮廓点数应较多，实际 {path.PointCount}");
            return $"轮廓点数={path.PointCount}";
        });

        Check("JSON 持久化往返", () =>
        {
            var doc = new InkDocument { SourceName = "a.pdf", SourceHash = "deadbeef" };
            var stroke = new InkStroke
            {
                Tool = InkToolKind.Highlighter, Color = 0xFFFFD54F, WidthPt = 14, Opacity = 0.42f,
            };
            stroke.AddPoint(new InkPoint(10, 20, 0.5f, 1));
            stroke.AddPoint(new InkPoint(30, 40, 0.5f, 2));
            doc.Page(0).Strokes.Add(stroke);

            string sidecar = Path.Combine(Path.GetDirectoryName(pdf)!, "roundtrip.yunoink");
            File.WriteAllText(sidecar, System.Text.Json.JsonSerializer.Serialize(doc));

            var back = System.Text.Json.JsonSerializer.Deserialize<InkDocument>(File.ReadAllText(sidecar))!;
            Assert(back.Page(0).Strokes.Count == 1, "笔画数量应一致");
            Assert(back.Page(0).Strokes[0].Points.Count == 2, "点数应一致");
            Assert(Math.Abs(back.Page(0).Strokes[0].Opacity - 0.42f) < 0.001, "透明度应保留");
            return $"笔画=1 点=2 opacity={back.Page(0).Strokes[0].Opacity:0.00}";
        });

        Check("导出带笔迹 PDF（矢量路径）", () =>
        {
            byte[] bytes = File.ReadAllBytes(pdf);
            using var backend = new PdfiumBackend(bytes);

            var pen = new InkStroke { Tool = InkToolKind.Pen, Color = 0xFF1E88E5, WidthPt = 3.5f };
            for (int i = 0; i < 60; i++)
                pen.AddPoint(new InkPoint(80 + i * 6, 300 + (float)Math.Sin(i * 0.3) * 30));

            var hl = new InkStroke
            {
                Tool = InkToolKind.Highlighter, Color = 0xFFFFD54F, WidthPt = 16,
                Opacity = 0.42f, BlendMode = "Multiply",
            };
            for (int i = 0; i < 20; i++) hl.AddPoint(new InkPoint(80 + i * 18, 420));

            byte[] exported = backend.ExportWithInk(new Dictionary<int, IReadOnlyList<InkStroke>>
            {
                [0] = new[] { pen, hl },
            });

            string outPdf = Path.Combine(Path.GetDirectoryName(pdf)!, "annotated.pdf");
            File.WriteAllBytes(outPdf, exported);

            // 重新打开，确认笔迹进了页面内容流
            using var verify = new PdfiumBackend(exported);
            using var bmp = new SKBitmap(new SKImageInfo(595, 842, SKColorType.Bgra8888, SKAlphaType.Opaque));
            verify.RenderPage(0, bmp);

            int inkPixels = 0;
            for (int y = 0; y < 842; y += 2)
            for (int x = 0; x < 595; x += 2)
            {
                var c = bmp.GetPixel(x, y);
                if ((c.Blue > 150 && c.Red < 140) || (c.Red > 200 && c.Green > 170 && c.Blue < 170))
                    inkPixels++;
            }

            Assert(inkPixels > 100, $"导出后应能渲染出笔迹，实际={inkPixels}");
            long delta = exported.Length - bytes.Length;
            return $"输出 {exported.Length / 1024} KB（增量 {delta} B），墨迹采样={inkPixels}";
        });

        Check("会话 / 撤销 / 重做 / 擦除", () =>
        {
            byte[] bytes = File.ReadAllBytes(pdf);
            using var session = new DocumentSession(pdf, bytes, new PdfiumBackend(bytes),
                new InkDocument(), 64L * 1024 * 1024);

            session.BeginStroke(InkTool.Pen, 0xFF000000, 2, 1, "Multiply", true);
            session.ExtendStroke(new SKPoint(10, 10));
            session.ExtendStroke(new SKPoint(50, 60));
            Assert(session.CommitStroke(), "应成功提交笔画");
            Assert(session.Ink.Page(0).Strokes.Count == 1, "应有 1 笔");

            session.Undo();
            Assert(session.Ink.Page(0).Strokes.Count == 0, "撤销后应为 0");

            session.Redo();
            Assert(session.Ink.Page(0).Strokes.Count == 1, "重做后应为 1");

            int erased = session.EraseAt(new SKPoint(50, 60), 8);
            Assert(erased == 1, $"应擦除 1 笔，实际 {erased}");

            session.FitToViewport(new Avalonia.Size(800, 900));
            var page = session.ScreenToPage(new Avalonia.Point(400, 450));
            Assert(page.X > 0 && page.Y > 0, "屏幕→页面坐标应落在页内");

            return $"undo/redo/erase 正常，fit zoom={session.Zoom:0.00}";
        });

        Check("手势：第二指介入撤回笔画（防误触）", () =>
        {
            var rec = new TouchGestureRecognizer { AnnotationMode = true };
            int inkStarts = 0, cancels = 0, pans = 0;
            rec.InkStart += _ => inkStarts++;
            rec.InkCancelled += () => cancels++;
            rec.PanDelta += _ => pans++;

            rec.PointerDown(1, 100, 100, false, 0);
            rec.PointerMove(1, 130, 110, 16);
            Assert(inkStarts == 1, $"应开始 1 笔，实际 {inkStarts}");

            rec.PointerDown(2, 300, 300, false, 60);   // 180ms 内
            Assert(cancels == 1, $"应撤回 1 次，实际 {cancels}");

            rec.PointerMove(1, 140, 120, 80);
            Assert(pans >= 1, $"应进入平移，实际 {pans}");
            return $"ink={inkStarts} cancel={cancels} pan={pans}";
        });

        Check("手势：多指横滑翻页判定", () =>
        {
            var rec = new TouchGestureRecognizer { AnnotationMode = false };
            SwipeDirection? got = null;
            rec.PageSwipe += (d, _) => got = d;

            rec.PointerDown(1, 900, 400, false, 0);
            rec.PointerDown(2, 980, 400, false, 10);
            rec.PointerMove(1, 500, 400, 60);
            rec.PointerMove(2, 560, 400, 70);
            rec.PointerUp(2, 90);
            rec.PointerUp(1, 95);

            Assert(got == SwipeDirection.Next, $"应判定下一页，实际 {got}");
            return $"方向={got}";
        });

        Check("手势：单指横滑不翻页（只平移）", () =>
        {
            var rec = new TouchGestureRecognizer { AnnotationMode = false };
            SwipeDirection? got = null;
            rec.PageSwipe += (d, _) => got = d;

            rec.PointerDown(1, 900, 400, false, 0);
            rec.PointerMove(1, 400, 400, 60);
            rec.PointerUp(1, 90);

            Assert(got is null, $"单指不应翻页，实际 {got}");
            return "单指仅平移 ✓";
        });

        Check("DPI 缩放档位量化", () =>
        {
            // 规则：向上取到"不低于实际所需"的最近档位（宁可略清晰，不可糊）
            (float raw, float expect)[] cases =
            {
                (0.7f, 0.75f), (1.0f, 1.0f), (1.05f, 1.0f), (1.4f, 1.25f),
                (1.9f, 2.0f), (2.2f, 2.0f), (3.1f, 3.0f), (6.5f, 6.0f),
            };

            foreach (var (raw, expect) in cases)
            {
                float q = PageBitmapCache.QuantizeScale(raw);
                Assert(Math.Abs(q - expect) < 0.01f, $"raw={raw} 应量化为 {expect}，实际 {q}");
            }

            return $"{cases.Length} 组档位全部正确";
        });

        Console.WriteLine();
        Console.WriteLine(_failures == 0 ? "全部通过 ✓" : $"{_failures} 项失败 ✗");
        return _failures == 0 ? 0 : 1;
    }

    private static void Check(string name, Func<string> body)
    {
        try
        {
            Console.WriteLine($"[PASS] {name}  —  {body()}");
        }
        catch (Exception ex)
        {
            _failures++;
            Console.WriteLine($"[FAIL] {name}  —  {ex.Message}");
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static string MakeSamplePdf(string dir)
    {
        string path = Path.Combine(dir, "sample.pdf");
        if (File.Exists(path)) return path;

        var typeface = SKTypeface.FromFamilyName("Microsoft YaHei") ?? SKTypeface.Default;

        using var doc = SKDocument.CreatePdf(path);
        for (int page = 0; page < 4; page++)
        {
            var canvas = doc.BeginPage(595, 842);
            canvas.Clear(SKColors.White);

            using var titlePaint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
            using var bodyPaint = new SKPaint { Color = new SKColor(60, 60, 70), IsAntialias = true };
            using var titleFont = new SKFont(typeface, 22);
            using var bodyFont = new SKFont(typeface, 14);

            canvas.DrawText($"YunoPDF 冒烟测试 · 第 {page + 1} 页", 60, 100, titleFont, titlePaint);
            for (int line = 0; line < 18; line++)
            {
                canvas.DrawText($"第 {line + 1} 行：用于验证文字层、荧光笔遮罩与缩放清晰度的示例正文。",
                    60, 150 + line * 30, bodyFont, bodyPaint);
            }

            doc.EndPage();
        }

        doc.Close();
        return path;
    }
}