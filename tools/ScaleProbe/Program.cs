using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Threading;
using SkiaSharp;

// 目的：确定 ICustomDrawOperation 里拿到的 SkCanvas 是否已经被 RenderScaling 缩放过了。
// 做法：在 RenderTargetBitmap(144 dpi = 1.5x) 里，用 DIP 坐标 (100,100)-(300,200) 画一个红矩形：
//   若画布"已"被缩放 → 红色像素盒 = (150,150)-(450,300)，宽 300
//   若画布"未"被缩放 → 红色像素盒 = (100,100)-(300,200)，宽 200
// 这个判定直接决定 PdfPageView 里那句 canvas.Scale(scaling) 是不是重复缩放。

internal static class Program
{
    private const int DipX = 100;
    private const int DipY = 100;
    private const int DipW = 200;
    private const int DipH = 100;

    [STAThread]
    public static int Main()
    {
        AppBuilder.Configure<ProbeApp>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .SetupWithoutStarting();

        var canvas = new ProbeCanvas();
        var win = new Window { Content = canvas, Width = 600, Height = 400 };
        win.Show();

        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();

        var bmp = new RenderTargetBitmap(new PixelSize(900, 600), new Vector(144, 144));
        bmp.Render(win);
        Dispatcher.UIThread.RunJobs();

        using var ms = new MemoryStream();
        bmp.Save(ms);
        ms.Position = 0;
        using var sk = SKBitmap.Decode(ms);

        Console.WriteLine($"bitmap            = {sk.Width}x{sk.Height}");
        Console.WriteLine($"RenderScaling(win)= {win.RenderScaling:0.00}");
        Console.WriteLine($"canvas custom dpi = {ProbeCanvas.LastScaling:0.00}");

        var box = FindRed(sk);
        Console.WriteLine($"drawn DIP rect    = ({DipX},{DipY})-({DipX + DipW},{DipY + DipH})  w={DipW} h={DipH}");
        Console.WriteLine($"actual pixel box  = {box}");

        if (box is { } r)
        {
            double scale = (double)r.Width / DipW;
            Console.WriteLine($"effective scale   = {scale:0.000}");
            Console.WriteLine(scale > 1.2
                ? "结论：Skia 画布【已被】RenderScaling 预缩放 → 代码里再 canvas.Scale(scaling) 就是重复缩放（笔迹与纸面错位根因）"
                : "结论：Skia 画布【未被】预缩放 → canvas.Scale(scaling) 是必要的");
        }

        return 0;
    }

    private static SKRectI? FindRed(SKBitmap bmp)
    {
        int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
        for (int y = 0; y < bmp.Height; y++)
        for (int x = 0; x < bmp.Width; x++)
        {
            var c = bmp.GetPixel(x, y);
            if (c.Red <= 200 || c.Green >= 60 || c.Blue >= 60) continue;
            if (x < minX) minX = x;
            if (y < minY) minY = y;
            if (x > maxX) maxX = x;
            if (y > maxY) maxY = y;
        }

        return maxX < 0 ? null : new SKRectI(minX, minY, maxX + 1, maxY + 1);
    }
}

internal sealed class ProbeApp : Application
{
}

internal sealed class ProbeCanvas : Control
{
    public static float LastScaling { get; private set; }

    public ProbeCanvas()
    {
        Width = 600;
        Height = 400;
    }

    public override void Render(DrawingContext context)
        => context.Custom(new RedOp(new Rect(0, 0, 600, 400)));

    private sealed class RedOp(Rect bounds) : ICustomDrawOperation
    {
        public Rect Bounds { get; } = bounds;

        public bool HitTest(Point p) => false;

        public bool Equals(ICustomDrawOperation? other) => false;

        public void Dispose()
        {
        }

        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature(typeof(ISkiaSharpApiLeaseFeature)) is not ISkiaSharpApiLeaseFeature feature)
                return;

            using var lease = feature.Lease();
            var canvas = lease.SkCanvas;
            LastScaling = canvas.TotalMatrix.ScaleX;

            // 不自作缩放，直接按 DIP 画
            using var paint = new SKPaint { Color = new SKColor(220, 30, 30), IsAntialias = false };
            canvas.DrawRect(new SKRect(100, 100, 300, 200), paint);
        }
    }
}
