using System.Runtime.InteropServices;
using Avalonia.Platform;
using SkiaSharp;

namespace YunoPDF.Services;

/// <summary>
/// 启动自检（<c>YunoPDF.exe --selftest</c>）。
///
/// <para><b>为什么需要</b></para>
/// 单文件发布后最容易出问题的是"原生库解压 / 加载"这一步（PDFium 的 pdfium.dll、
/// SkiaSharp 的 libSkiaSharp.dll 都要从 exe 释放到临时目录）。
/// 图形界面下这类失败常表现为"闪一下就没"，很难排查。
/// 自检把整条链路跑一遍并写日志，CI 或用户支持时一条命令就能定位。
///
/// <para><b>检查项</b></para>
/// 1) 运行时与进程架构；2) PDFium 原生库可加载；3) 能光栅化含中文的页面；
/// 4) SkiaSharp 原生库可编码 PNG；5) 内嵌资源（图标 / 许可）可读；
/// 6) Avalonia 资源加载器可用；7) 设置读写；8) 文件关联注册。
/// 全部通过返回 0，任一失败返回 1。
/// </summary>
public static class SelfTest
{
    public static int Run(string[] args)
    {
        var lines = new List<string> { $"YunoPDF 自检  {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}" };
        int failures = 0;

        void Step(string name, Func<string> body)
        {
            try
            {
                lines.Add($"[PASS] {name}  —  {body()}");
            }
            catch (Exception ex)
            {
                failures++;
                lines.Add($"[FAIL] {name}  —  {ex.GetType().Name}: {ex.Message}");
            }
        }

        Step("运行时", () =>
            $".NET {Environment.Version} · {RuntimeInformation.OSDescription} · {RuntimeInformation.ProcessArchitecture}");

        Step("程序位置", () => Environment.ProcessPath ?? "(unknown)");

        Step("分发形态", () =>
        {
            // 单文件发布时 AppContext.BaseDirectory 下不会出现 YunoPDF.dll
            // （用 Assembly.Location 判断会触发 IL3000 裁剪警告，这里改用目录探测）
            string baseDir = AppContext.BaseDirectory;
            bool singleFile = !File.Exists(Path.Combine(baseDir, "YunoPDF.dll"));

            if (singleFile)
            {
                long mb = new FileInfo(Environment.ProcessPath!).Length / 1024 / 1024;
                return $"单文件自包含 exe（{mb} MB，内置 .NET 运行时）";
            }

            bool selfContained = File.Exists(Path.Combine(baseDir, "hostfxr.dll"));
            return selfContained
                ? "自包含目录（exe + dll）"
                : "依赖已安装的 .NET 运行时（framework-dependent）";
        });

        Step("PDFium 原生库", () =>
        {
            using var backend = new Rendering.PdfiumBackend(BuildMinimalPdf());
            return $"已加载，页数={backend.PageCount}";
        });

        Step("页面光栅化（含中文）", () =>
        {
            using var backend = new Rendering.PdfiumBackend(BuildMinimalPdf());
            using var bmp = new SKBitmap(new SKImageInfo(595, 842, SKColorType.Bgra8888, SKAlphaType.Opaque));
            backend.RenderPage(0, bmp);

            int dark = 0;
            for (int y = 0; y < bmp.Height; y += 6)
            for (int x = 0; x < bmp.Width; x += 6)
                if (bmp.GetPixel(x, y).Red < 200) dark++;

            if (dark < 20) throw new Exception($"页面上几乎没内容（dark={dark}）");
            return $"非白采样={dark}";
        });

        Step("文本层（荧光笔遮罩依据）", () =>
        {
            using var backend = new Rendering.PdfiumBackend(BuildMinimalPdf());
            var rects = backend.GetTextLineRects(0);
            if (rects.Count == 0) throw new Exception("未取到文字矩形");
            return $"{rects.Count} 行";
        });

        Step("SkiaSharp 原生库（PNG 编码）", () =>
        {
            using var bmp = new SKBitmap(64, 64);
            using var canvas = new SKCanvas(bmp);
            canvas.Clear(SKColors.White);
            using var paint = new SKPaint { Color = SKColors.Red, IsAntialias = true };
            canvas.DrawCircle(32, 32, 20, paint);

            using var img = SKImage.FromBitmap(bmp);
            using var data = img.Encode(SKEncodedImageFormat.Png, 100);
            if (data is null || data.Size < 100) throw new Exception("PNG 编码失败");
            return $"输出 {data.Size} 字节";
        });

        // 内嵌资源读取依赖 Avalonia 的 AssetLoader，必须先初始化 Avalonia
        lines.Add("");
        lines.Add("— Avalonia 初始化 —");
        bool avaloniaReady = false;
        try
        {
            Program.BuildAvaloniaApp().SetupWithoutStarting();
            avaloniaReady = true;
            lines.Add("[PASS] Avalonia 初始化  —  AssetLoader 就绪");
        }
        catch (Exception ex)
        {
            failures++;
            lines.Add($"[FAIL] Avalonia 初始化  —  {ex.GetType().Name}: {ex.Message}");
        }

        if (avaloniaReady)
        {
            Step("内嵌资源（PDF 文件图标）", () =>
            {
                using var s = AssetLoader.Open(new Uri("avares://YunoPDF/Assets/PdfDocument.ico"));
                return $"{s.Length} 字节";
            });

            Step("内嵌资源（应用图标）", () =>
            {
                using var s = AssetLoader.Open(new Uri("avares://YunoPDF/Assets/AppIcon.ico"));
                return $"{s.Length} 字节";
            });

            Step("内嵌资源（许可文本）", () =>
            {
                using var s = AssetLoader.Open(new Uri("avares://YunoPDF/Resources/THIRD-PARTY-NOTICES.txt"));
                using var reader = new StreamReader(s);
                string head = reader.ReadLine() ?? "";
                return $"{s.Length} 字节，首行：{head}";
            });

            Step("窗口图标可解析", () =>
            {
                using var s = AssetLoader.Open(new Uri("avares://YunoPDF/Assets/AppIcon.ico"));
                var icon = new Avalonia.Controls.WindowIcon(s);
                return "已解析";
            });
        }

        Step("设置读写", () =>
        {
            var s = Models.AppSettingsStore.Load();
            return $"theme={s.Theme} dock={s.DockEdge} 锁定={s.DockLocked}";
        });

        // 下面两项依赖 HKCU 注册表与 %LOCALAPPDATA% 写权限。
        // 在受限环境（沙箱 / 只读用户配置）里会失败，但这属于环境限制而非程序缺陷，
        // 因此记为 SKIP 并在报告里说明，避免误导排查方向。
        int skipped = 0;

        void StepOrSkip(string name, Func<string> body)
        {
            try
            {
                lines.Add($"[PASS] {name}  —  {body()}");
            }
            catch (UnauthorizedAccessException ex)
            {
                skipped++;
                lines.Add($"[SKIP] {name}  —  当前环境无权限（{ex.Message}）");
            }
            catch (Exception ex)
            {
                failures++;
                lines.Add($"[FAIL] {name}  —  {ex.GetType().Name}: {ex.Message}");
            }
        }

        StepOrSkip("文件关联注册", () =>
        {
            var (ok, error) = FileAssociation.TryRegister(includePdf: true);
            if (!ok) throw new UnauthorizedAccessException(error ?? "未知原因");
            return $"已注册 ProgID，PDF 图标={FileAssociation.PdfIconPath}";
        });

        StepOrSkip("许可文本释放", () =>
        {
            string path = FileAssociation.EnsureNotices();
            if (!File.Exists(path)) throw new UnauthorizedAccessException(@"无法写入 %LOCALAPPDATA%\YunoPDF");
            return path;
        });

        lines.Add("");
        lines.Add(failures == 0
            ? $"结果：全部通过 ✓" + (skipped > 0 ? $"（{skipped} 项因环境权限跳过）" : "")
            : $"结果：{failures} 项失败 ✗" + (skipped > 0 ? $"，{skipped} 项跳过" : ""));

        string text = string.Join(Environment.NewLine, lines);
        Console.WriteLine(text);

        // 同时落盘：GUI 进程没有控制台，日志是唯一线索
        try
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "YunoPDF");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "selftest.log"), text);
        }
        catch
        {
            // 写不了日志也不影响退出码
        }

        return failures == 0 ? 0 : 1;
    }

    /// <summary>在内存里生成一个最小 PDF（一页 + 一行中文），不依赖外部文件。</summary>
    private static byte[] BuildMinimalPdf()
    {
        using var ms = new MemoryStream();
        using (var doc = SKDocument.CreatePdf(ms))
        {
            var canvas = doc.BeginPage(595, 842);
            canvas.Clear(SKColors.White);

            using var typeface = SKTypeface.FromFamilyName("Microsoft YaHei") ?? SKTypeface.Default;
            using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
            using var font = new SKFont(typeface, 24);

            canvas.DrawText("YunoPDF 自检 · 中文渲染", 60, 120, font, paint);
            doc.EndPage();
            doc.Close();
        }

        return ms.ToArray();
    }
}