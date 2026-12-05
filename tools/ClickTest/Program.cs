using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SkiaSharp;

// 用 Avalonia Headless 模拟真实鼠标点击，验证"按钮点下去有没有反应"。
// 这是复现"所有按钮都点不了"的关键：只有真的走一遍命中测试 + 路由，才能暴露问题。
internal static class Program
{
    private static int _fail;
    private static string OutDir = "";

    public static int Main(string[] args)
    {
        OutDir = args.Length > 0 ? args[0] : Path.Combine(AppContext.BaseDirectory, "click");
        Directory.CreateDirectory(OutDir);

        AppBuilder.Configure<YunoPDF.App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .WithInterFont()
            .SetupWithoutStarting();

        string pdf = MakeSamplePdf(OutDir);
        Console.WriteLine("sample: " + pdf);

        RunClickSuite(pdf);

        Console.WriteLine();
        Console.WriteLine(_fail == 0 ? "全部通过 OK" : $"{_fail} 项失败 FAILED");
        return _fail == 0 ? 0 : 1;
    }

    private static void RunClickSuite(string pdf)
    {
        var vm = new YunoPDF.ViewModels.MainViewModel(new YunoPDF.Models.AppSettings());
        var win = new YunoPDF.Views.MainWindow { DataContext = vm };

        win.Width = 1280;
        win.Height = 860;
        win.Show();
        Pump(10);

        vm.OpenDocumentSync(pdf);
        Pump(40);

        Console.WriteLine($"hasDoc={vm.HasDocument} pages={vm.PageCount} page={vm.PageNumber} tool={vm.CurrentTool}");

        // ── 1. 空状态下"打开 PDF"按钮应可命中 ──────────────────────────
        var openBtn = Find<Button>(win, "OpenButton");
        Report("OpenButton 存在", openBtn is not null);

        // ── 2. 工具按钮：点击应切换工具 ────────────────────────────────
        var pen = Find<YunoPDF.Controls.ToolButton>(win, "PenButton");
        Report("PenButton 存在", pen is not null);
        if (pen is not null)
        {
            Report($"PenButton 可见(vis={pen.IsVisible}, eff={pen.IsEffectivelyVisible})",
                pen.IsEffectivelyVisible);
            Report($"PenButton 尺寸 {pen.Bounds.Width:0}x{pen.Bounds.Height:0}",
                pen.Bounds.Width > 20 && pen.Bounds.Height > 20);

            var pt = Center(pen, win);
            Console.WriteLine($"    中心点=({pt.X:0},{pt.Y:0})");

            var hit = win.InputHitTest(pt);
            Console.WriteLine($"    InputHitTest -> {Describe(hit)}");

            vm.CurrentTool = YunoPDF.Models.InkTool.None;
            Pump(3);

            Click(win, pt);
            Pump(6);

            Report($"点 PenButton 后 CurrentTool=Pen（实际 {vm.CurrentTool}）",
                vm.CurrentTool == YunoPDF.Models.InkTool.Pen);
        }

        // ── 3. 翻页按钮 ────────────────────────────────────────────────
        var next = Find<Button>(win, "NextButton");
        Report("NextButton 存在", next is not null);
        if (next is not null)
        {
            Report($"NextButton 可见(eff={next.IsEffectivelyVisible}) enabled={next.IsEffectivelyEnabled}",
                next.IsEffectivelyVisible && next.IsEffectivelyEnabled);

            int before = vm.PageNumber;
            Click(win, Center(next, win));
            Pump(6);
            Report($"点 NextButton 后页码 {before}->{vm.PageNumber}",
                vm.PageNumber == before + 1);
        }

        // ── 4. 页码按钮应弹出跳页窗口 ─────────────────────────────────
        var pageNumBtn = Find<Button>(win, "PageNumberButton");
        Report("PageNumberButton 存在", pageNumBtn is not null);

        // ── 4b. 连续滚动：翻页应改变滚动偏移，而不是整页替换 ───────────
        var session = vm.Session;
        Report("Session 已建立", session is not null);
        if (session is not null)
        {
            Report($"连续滚动：文档总高 {session.DocumentHeight:0} > 视口高 {session.Viewport.Height:0}",
                session.DocumentHeight > session.Viewport.Height);
            Report($"连续滚动：页面矩形第 0 页 {session.GetPageRect(0)}", session.GetPageRect(0).Height > 100);
            Report($"连续滚动：第 1 页在第 0 页下方（gap={session.GetPageRect(1).Top - session.GetPageRect(0).Bottom:0}）",
                session.GetPageRect(1).Top > session.GetPageRect(0).Bottom);

            double before = session.Pan.Y;
            var nextBtn = Find<Button>(win, "NextButton");
            if (nextBtn is not null)
            {
                Click(win, Center(nextBtn, win));
                Pump(30);

                int target = vm.PageNumber - 1;
                var screenRect = session.GetPageScreenRect(target);
                Report($"翻页后滚动偏移变化 {before:0} -> {session.Pan.Y:0}", Math.Abs(session.Pan.Y - before) > 20);
                Report($"翻页后目标页顶边贴视口顶边（第 {target + 1} 页 top={screenRect.Top:0.0}）",
                    Math.Abs(screenRect.Top) < 2f);
                Report($"翻页后 CurrentPage 等于目标页（{session.CurrentPage} vs {target}）",
                    session.CurrentPage == target);
            }
        }

        // ── 4c. 页码胶囊不再与底栏重叠 ─────────────────────────────────
        var cornerLeft = Find<Button>(win, "CornerLeft");
        var bar = Find<Control>(win, "HorizontalBar");
        if (cornerLeft is not null && bar is not null)
        {
            var a = cornerLeft.TranslatePoint(new Point(0, 0), win) ?? new Point();
            var b = bar.TranslatePoint(new Point(0, 0), win) ?? new Point();
            bool overlap = a.Y < b.Y + bar.Bounds.Height && b.Y < a.Y + cornerLeft.Bounds.Height
                           && a.X < b.X + bar.Bounds.Width && b.X < a.X + cornerLeft.Bounds.Width;
            Report($"页码胶囊与底栏不重叠（胶囊 y={a.Y:0}, 底栏 y={b.Y:0}..{b.Y + bar.Bounds.Height:0}）", !overlap);
        }

        // ── 4d. 落笔归属页：连续滚动时第二页上的点必须落到第 2 页 ──────────
        if (session is not null)
        {
            var page1Rect = session.GetPageScreenRect(1);
            var probe = new Point(page1Rect.Left + page1Rect.Width / 2, page1Rect.Top + 40);
            bool inside = session.TryScreenToPage(probe, out int hitPage, out var hitPt);
            Report($"落笔归属页：屏幕点 ({(int)probe.X},{(int)probe.Y}) -> 第 {hitPage + 1} 页 页内点 ({hitPt.X:0},{hitPt.Y:0})",
                inside && hitPage == 1 && hitPt.Y < 80);

            int p0Before = session.Ink.Page(0).Strokes.Count;
            int p1Before = session.Ink.Page(1).Strokes.Count;
            session.BeginStroke(YunoPDF.Models.InkTool.Pen, 0xFF000000, 2, 1, "Multiply", true, hitPage);
            session.ExtendStroke(new SKPoint(hitPt.X, hitPt.Y + 20));
            session.CommitStroke();
            // sidecar 会在多次运行间累积，所以只能断言"增量落在第 2 页、第 1 页不变"
            Report($"笔画写入第 2 页（第 1 页 {p0Before}->{session.Ink.Page(0).Strokes.Count} / 第 2 页 {p1Before}->{session.Ink.Page(1).Strokes.Count}）",
                session.Ink.Page(1).Strokes.Count == p1Before + 1 && session.Ink.Page(0).Strokes.Count == p0Before);
        }

        // ── 4e. 滚轮滚动：应改变纵向偏移并联动页码 ────────────────────
        if (session is not null)
        {
            double beforeWheel = session.Pan.Y;
            var pv = Find<Control>(win, "PageView")!;
            var centre = Center(pv, win);
            // Headless 的 MouseWheel 依赖"指针当前所在位置"来定位命中目标，
            // 所以必须先发一次 MouseMove 把指针挪进画布，否则滚轮事件没有投递目标。
            win.MouseMove(centre, RawInputModifiers.None);
            Pump(2);
            Report($"画布命中测试落在 PdfPageView（实际 {win.InputHitTest(centre)?.GetType().Name}）",
                win.InputHitTest(centre) is YunoPDF.Controls.PdfPageView);

            // 修复后语义：Delta.Y > 0 = 向上滚 = 内容下移 = Pan.Y 增大。
            // Headless 的 MouseWheel 传正 Delta 表示向上滚一格。
            win.MouseWheel(centre, new Vector(0, 1));
            Pump(8);
            Report($"滚轮滚动 {beforeWheel:0} -> {session.Pan.Y:0}（上滚 64 DIP，内容下移、Pan.Y 增大）",
                session.Pan.Y > beforeWheel + 40);

            // 连续多格滚轮应能跨页，联动页码与 CurrentPage
            int pageAfterOne = vm.PageNumber;
            for (int i = 0; i < 12; i++) win.MouseWheel(centre, new Vector(0, 1));
            Pump(10);
            Report($"连续滚轮跨页（页码 {pageAfterOne} -> {vm.PageNumber}，CurrentPage={session.CurrentPage + 1}）",
                vm.PageNumber != pageAfterOne && vm.PageNumber == session.CurrentPage + 1);
        }

        // ── 4f. 跨页缩放锚点：焦点下的文档点必须停在原屏幕位置 ──────────
        if (session is not null)
        {
            session.SetScrollY(session.GetScrollYForPage(1) + 220, new Size(1280, 704));
            Pump(4);

            var focus = new Point(640, 300);
            session.TryScreenToPage(focus, out int anchorPage, out var anchorPt);
            float zoomBefore = session.Zoom;
            session.SetZoom(zoomBefore * 1.6f, focus, new Size(1280, 704));
            var after = session.PageToScreen(anchorPage, anchorPt);

            double drift = Math.Sqrt(Math.Pow(after.X - focus.X, 2) + Math.Pow(after.Y - focus.Y, 2));
            Report($"跨页缩放锚点不漂移（{zoomBefore:0.00}→{session.Zoom:0.00}，漂移 {drift:0.0} DIP）", drift < 2.0);

            session.SetZoom(zoomBefore, null, new Size(1280, 704));
            Pump(3);
        }

        // ── 4g. 真实笔迹：批注模式下用指针画一笔，必须落到当前页 ──────────
        if (session is not null)
        {
            var pv = Find<Control>(win, "PageView")!;
            var c = Center(pv, win);
            vm.CurrentTool = YunoPDF.Models.InkTool.Pen;
            Pump(3);

            int inkBefore = session.Ink.StrokeCount;

            var start = new Point(c.X - 60, c.Y - 20);
            win.MouseMove(start, RawInputModifiers.None);
            win.MouseDown(start, MouseButton.Left);
            Pump(2);
            for (int i = 1; i <= 12; i++)
            {
                win.MouseMove(new Point(start.X + i * 10, start.Y + Math.Sin(i / 2.0) * 12), RawInputModifiers.LeftMouseButton);
                Pump(1);
            }
            win.MouseUp(new Point(start.X + 120, start.Y), MouseButton.Left);
            Pump(6);

            int inkAfter = session.Ink.StrokeCount;
            // 笔画归属页由落笔点决定，不一定等于 CurrentPage，所以按全文档统计
            var stroke = inkAfter > inkBefore
                ? session.Ink.Pages.SelectMany(p => p.Strokes).Last()
                : null;
            Report($"指针作画落到文档（{inkBefore} -> {inkAfter} 笔，点数 {stroke?.Points.Count ?? 0}）",
                inkAfter == inkBefore + 1 && (stroke?.Points.Count ?? 0) >= 6);

            // 笔画连续性：一整笔必须在渲染器里得到"整条路径"，而不是只有开头一小段。
            // 回归点：渲染器曾按对象引用缓存 SKPath，书写中点数增长却不重建路径，
            // 表现就是手写时笔迹断断续续。这里直接检查路径包围盒是否覆盖全笔。
            if (stroke is not null && session.Renderer is { } renderer)
            {
                var path = renderer.GetPathForTest(stroke);
                var pb = path.Bounds;
                var sb = stroke.GetBounds();
                Report($"笔迹路径覆盖整笔（路径 {pb.Width:0}x{pb.Height:0} vs 笔画 {sb.Width:0}x{sb.Height:0}）",
                    pb.Width >= sb.Width * 0.85f && pb.Height >= sb.Height * 0.5f);
            }

            // "再点一次水性笔"应只弹参数弹层、保持选中（用户要求）
            if (pen is not null)
            {
                vm.CurrentTool = YunoPDF.Models.InkTool.Pen;
                Pump(2);
                Click(win, Center(pen, win));
                Pump(3);
                Report($"再点 PenButton 仍保持水性笔选中（实际 {vm.CurrentTool}）",
                    vm.CurrentTool == YunoPDF.Models.InkTool.Pen && vm.IsPenTool);
                vm.SelectReadMode();
                Pump(2);
            }
        }

        // ── 4h. 手形拖动按钮：点一下进拖动模式，再点一下回阅读模式 ──────────
        {
            var hand = Find<YunoPDF.Controls.ToolButton>(win, "HandButton");
            Report("HandButton 存在", hand is not null);

            if (hand is not null)
            {
                Click(win, Center(hand, win));
                Pump(3);
                Report($"点 HandButton 后 CurrentTool=Hand（实际 {vm.CurrentTool}）",
                    vm.CurrentTool == YunoPDF.Models.InkTool.Hand && vm.IsHandTool);

                Click(win, Center(hand, win));
                Pump(3);
                Report($"再点 HandButton 回到阅读模式（实际 {vm.CurrentTool}）",
                    vm.CurrentTool == YunoPDF.Models.InkTool.None);
            }
        }

        // ── 4i. 橡皮弹层：五级粗细 + 拖到底清除本页笔迹 ────────────────────
        if (session is not null)
        {
            var dlg = new YunoPDF.Views.EraserSettingsWindow(vm);
            // 必须真的 Show 一次：窗口没显示时控件模板尚未应用，视觉树是空的，找不到子控件
            dlg.Show();
            Pump(4);

            var panel = Find<Avalonia.Controls.Primitives.UniformGrid>(dlg, "LevelPanel");
            int levelCount = panel?.Children.Count ?? 0;
            Report($"橡皮弹层有五级粗细（实际 {levelCount} 级）", levelCount == 5);

            // 点第 5 档（48 DIP），EraserSize 应随之变化
            // 弹层是独立 Window，用 RaiseEvent 触发 Click，避免依赖它自己的坐标空间
            if (panel is not null && panel.Children.Count == 5 && panel.Children[4] is Button big)
            {
                big.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(2);
                Report($"点第 5 档后 EraserSize={vm.EraserSize:0}（期望 48）", Math.Abs(vm.EraserSize - 48) < 0.5);
            }

            // 先把笔迹铺到当前页，再拖到底清除
            int pageIndex = session.CurrentPage;
            vm.CurrentTool = YunoPDF.Models.InkTool.Pen;
            session.BeginStroke(YunoPDF.Models.InkTool.Pen, 0xFF1E88E5, 2, 1.0, "Multiply", true, pageIndex);
            session.ExtendStroke(new SkiaSharp.SKPoint(40, 40));
            session.ExtendStroke(new SkiaSharp.SKPoint(120, 90));
            session.CommitStroke();
            Pump(2);

            int beforeClear = session.Ink.Page(pageIndex).Strokes.Count;

            var slider = Find<Slider>(dlg, "ClearSlider");
            if (slider is not null)
            {
                // 90% 不该触发清除（防止手滑误删）
                slider.Value = 90;
                Pump(2);
                int at90 = session.Ink.Page(pageIndex).Strokes.Count;
                Report($"滑块 90% 不清除（笔迹 {beforeClear} -> {at90}）", at90 == beforeClear && beforeClear > 0);

                slider.Value = 100;
                Pump(2);
                int afterClear = session.Ink.Page(pageIndex).Strokes.Count;
                Report($"滑块拖到底清除本页笔迹（{at90} -> {afterClear}）", afterClear == 0 && at90 > 0);

                Report($"清除后滑块自动复位（实际 {slider.Value:0}）", slider.Value < 1);
            }
            else
            {
                Report("橡皮弹层存在 ClearSlider", false);
            }

            dlg.Close();
            Pump(2);
        }

        // ── 4j. v1.5.0：撤销 / 选文 / 进度条 / 多语言 / 性能档位 ────────
        var undoBtn = Find<YunoPDF.Controls.ToolButton>(win, "UndoButton");
        Report("UndoButton 存在（已从更多菜单移到工具栏）", undoBtn is not null);

        var selectBtn = Find<YunoPDF.Controls.ToolButton>(win, "SelectButton");
        Report("SelectButton 存在（选文工具）", selectBtn is not null);
        if (selectBtn is not null)
        {
            Click(win, Center(selectBtn, win));
            Pump(6);
            Report($"点 SelectButton 后 CurrentTool=Select（实际 {vm.CurrentTool}）", vm.CurrentTool == YunoPDF.Models.InkTool.Select);
            vm.SelectReadMode();
            Pump(2);
        }

        // 进度条：拖动到 0.5 后 ViewModel 的 ScrollProgress 应跟到 0.5 附近
        var barRight = Find<Slider>(win, "ScrollBarRight");
        var barBottom = Find<Slider>(win, "ScrollBarBottom");
        Report("右侧进度条存在", barRight is not null);
        Report("底部进度条存在", barBottom is not null);
        if (barRight is not null)
        {
            barRight.Value = 0.5;
            Pump(4);
            Report($"进度条 0.5 -> ScrollProgress={vm.ScrollProgress:0.00}（期望≈0.5）",
                Math.Abs(vm.ScrollProgress - 0.5) < 0.06);
            double expectY = session.Pan.Y;
            Report($"进度条跳转后滚动偏移已变化（Pan.Y={expectY:0}）", expectY < -100);
        }
        if (barBottom is not null)
        {
            barBottom.Value = 1.0;
            Pump(4);
            Report($"底部进度条拖到底 ScrollProgress={vm.ScrollProgress:0.00}（期望≈1）",
                vm.ScrollProgress > 0.94);
        }

        // ── 4k. Word 式选文：I 形光标 + 框选保留 + 右键复制 ─────────────
        if (session is not null)
        {
            var pv = Find<YunoPDF.Controls.PdfPageView>(win, "PageView");
            Report("PageView 找到（选文依赖它）", pv is not null);

            if (pv is not null)
            {
                vm.CurrentTool = YunoPDF.Models.InkTool.Select;
                Pump(3);
                Report($"选文模式下指针为 I 形（实际 {pv.CursorType}）",
                    pv.CursorType == Avalonia.Input.StandardCursorType.Ibeam);

                vm.SelectReadMode();
                Pump(3);
                Report($"切回阅读模式后指针恢复箭头（实际 {pv.CursorType}）",
                    pv.CursorType == Avalonia.Input.StandardCursorType.Arrow);

                // 框选一块区域：应留下选区文字，且松手后仍保留（Word 行为）
                vm.CurrentTool = YunoPDF.Models.InkTool.Select;
                Pump(2);
                string copied = string.Empty;
                void OnText(string t) => copied = t;
                pv.TextSelected += OnText;

                // 拖框位置不能拍脑袋：样本 PDF 的文字只在页面顶部一行（y≈88..112pt），
                // 所以先由会话算出那一行在屏幕上的矩形，再换算到窗口坐标。
                //
                // 另外前面的进度条测试已经把视图滚到了文档末尾，必须先回到第 0 页，
                // 否则 pageRect0 的 Top 是 -5585 这种量级，点出去落在窗口外。
                session.GoToPage(0, animate: false);
                Pump(6);

                var pvOrigin = pv.TranslatePoint(new Avalonia.Point(0, 0), win) ?? new Avalonia.Point(0, 0);
                var pageRect0 = session.GetPageScreenRect(0);
                float z0 = session.Zoom;
                var p0 = new Avalonia.Point(
                    pvOrigin.X + pageRect0.Left + 40 * z0,
                    pvOrigin.Y + pageRect0.Top + 80 * z0);
                var p1 = new Avalonia.Point(
                    pvOrigin.X + pageRect0.Left + 420 * z0,
                    pvOrigin.Y + pageRect0.Top + 120 * z0);
                Console.WriteLine($"    选文框选 ({p0.X:0},{p0.Y:0}) -> ({p1.X:0},{p1.Y:0})");
                win.MouseMove(p0, Avalonia.Input.RawInputModifiers.None);
                win.MouseDown(p0, Avalonia.Input.MouseButton.Left);
                Pump(2);
                win.MouseMove(p1, Avalonia.Input.RawInputModifiers.LeftMouseButton);
                Pump(2);
                win.MouseUp(p1, Avalonia.Input.MouseButton.Left);
                Pump(4);

                Report($"框选后取到文字（{copied.Length} 字）", copied.Length > 0);
                Report($"松手后选区文字仍保留（{pv.SelectionText.Length} 字）",
                    pv.SelectionText.Length > 0 && pv.SelectionText == copied);

                // 右键应弹出"复制"菜单，且菜单项可用
                win.MouseDown(new Avalonia.Point(400, 300), Avalonia.Input.MouseButton.Right);
                Pump(4);
                win.MouseUp(new Avalonia.Point(400, 300), Avalonia.Input.MouseButton.Right);
                Pump(4);

                var menu = pv.ContextMenu;
                var copyItem = menu?.Items.OfType<Avalonia.Controls.MenuItem>().FirstOrDefault();
                Report("右键弹出上下文菜单", menu is not null);
                Report($"菜单里有“复制”项（{copyItem?.Header}）",
                    copyItem is not null && (copyItem.Header as string ?? string.Empty).Length > 0 && copyItem.IsEnabled);

                if (copyItem is not null)
                {
                    copied = string.Empty;
                    copyItem.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.MenuItem.ClickEvent));
                    Pump(3);
                    Report($"菜单复制再次送出文字（{copied.Length} 字）", copied.Length > 0);
                }

                pv.TextSelected -= OnText;
                menu?.Close();
                vm.SelectReadMode();
                Pump(2);
            }
        }

        // 多语言：切到英文后按钮 Caption 应变成英文，切回简体应还原
        var penBtn = Find<YunoPDF.Controls.ToolButton>(win, "PenButton");
        string captionZh = penBtn?.Caption ?? string.Empty;
        vm.Language = YunoPDF.Localization.AppLanguage.English;
        Pump(4);
        string captionEn = penBtn?.Caption ?? string.Empty;
        Report($"切到 English 后水性笔按钮文案变为“{captionEn}”（原“{captionZh}”）",
            captionEn.Length > 0 && captionEn != captionZh);
        vm.Language = YunoPDF.Localization.AppLanguage.ZhHans;
        Pump(4);
        Report($"切回简体后文案还原为“{penBtn?.Caption}”", penBtn?.Caption == captionZh);

        // 性能档位：Auto → Full → Lite 循环
        var beforePerf = vm.Performance;
        vm.Performance = YunoPDF.Models.PerfProfile.Lite;
        Pump(2);
        Report($"性能档位可设为 Lite（实际 {vm.Performance}，PerfPolicy={YunoPDF.Services.PerfPolicy.Effective}）",
            vm.Performance == YunoPDF.Models.PerfProfile.Lite && YunoPDF.Services.PerfPolicy.Effective == YunoPDF.Models.PerfProfile.Lite);
        vm.Performance = YunoPDF.Models.PerfProfile.Full;
        Pump(2);
        Report($"性能档位可设为 Full（实际 {vm.Performance}）", vm.Performance == YunoPDF.Models.PerfProfile.Full);
        vm.Performance = beforePerf;
        Pump(2);

        // 性能档位弹层：三档齐备，点第 3 档（流畅优先）应立即生效
        {
            var dlg = new YunoPDF.Views.PerformanceWindow(vm);
            dlg.Show();
            Pump(4);

            var panel = Find<Avalonia.Controls.Primitives.UniformGrid>(dlg, "ProfilePanel");
            Report($"性能弹层有三档（实际 {panel?.Children.Count}）", panel?.Children.Count == 3);

            if (panel is { Children.Count: >= 3 } && panel.Children[2] is Button liteBtn)
            {
                liteBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(2);
                Report($"点第 3 档后性能为 Lite（实际 {vm.Performance}）",
                    vm.Performance == YunoPDF.Models.PerfProfile.Lite);
            }

            dlg.Close();
            vm.Performance = beforePerf;
            Pump(2);
        }

        // ── 5. 截图看按钮到底在哪 ─────────────────────────────────────
        using (var frame = win.CaptureRenderedFrame())
        {
            frame?.Save(Path.Combine(OutDir, "click-main.png"));
            Console.WriteLine("saved click-main.png " + frame?.PixelSize);
        }

        DumpToolbar(win);

        win.Close();
        Pump(2);
    }

    private static void DumpToolbar(Window win)
    {
        Console.WriteLine("--- 工具条控件位置（窗口坐标） ---");
        foreach (string name in new[]
                 {
                     "Dock", "HorizontalBar", "VerticalBar",
                     "PrevButton", "PageNumberButton", "NextButton",
                     "PenButton", "HighlighterButton", "EraserButton", "UndoButton",
                     "HandButton", "SelectButton",
                     "LockButton", "ThemeButton", "ExportButton", "MoreButton",
                     "ScrollBarRight", "ScrollBarBottom",
                     "CornerLeft", "CornerRight", "TitleBar", "PageView",
                 })
        {
            var c = Find<Control>(win, name);
            if (c is null)
            {
                Console.WriteLine($"  {name,-20} <未找到>");
                continue;
            }

            var tl = c.TranslatePoint(new Point(0, 0), win);
            Console.WriteLine($"  {name,-20} tl=({tl?.X,6:0},{tl?.Y,5:0}) " +
                              $"size={c.Bounds.Width,5:0}x{c.Bounds.Height,4:0} " +
                              $"vis={c.IsVisible} effVis={c.IsEffectivelyVisible} " +
                              $"hit={c.IsHitTestVisible} enabled={c.IsEffectivelyEnabled}");
        }
    }

    private static string Describe(IInputElement? e)
    {
        if (e is null) return "null";
        var parts = new List<string>();
        var cur = e as Visual;
        while (cur is not null && parts.Count < 4)
        {
            string n = (cur as Control)?.Name ?? cur.GetType().Name;
            parts.Add(n);
            cur = cur.GetVisualParent();
        }

        return string.Join(" <- ", parts);
    }

    private static T? Find<T>(Visual root, string name) where T : Control
    {
        foreach (var v in root.GetVisualDescendants())
            if (v is T t && t.Name == name)
                return t;
        return null;
    }

    private static Point Center(Control c, Window win)
    {
        var tl = c.TranslatePoint(new Point(c.Bounds.Width / 2, c.Bounds.Height / 2), win);
        return tl ?? new Point(0, 0);
    }

    private static void Click(Window win, Point p)
    {
        win.MouseDown(p, MouseButton.Left);
        win.MouseUp(p, MouseButton.Left);
    }

    private static void Report(string what, bool ok)
    {
        if (!ok) _fail++;
        Console.WriteLine($"[{(ok ? "PASS" : "FAIL")}] {what}");
    }

    private static void Pump(int frames = 5)
    {
        for (int i = 0; i < frames; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }

        Dispatcher.UIThread.RunJobs();
    }

    private static string MakeSamplePdf(string dir)
    {
        string path = Path.Combine(dir, "sample.pdf");
        if (File.Exists(path)) return path;

        var tf = SKTypeface.FromFamilyName("Microsoft YaHei") ?? SKTypeface.Default;
        using var doc = SKDocument.CreatePdf(path);
        for (int i = 0; i < 6; i++)
        {
            var c = doc.BeginPage(595, 842);
            c.Clear(SKColors.White);
            using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
            using var font = new SKFont(tf, 22);
            c.DrawText($"第 {i + 1} 页 · 点击测试样本", 60, 110, font, paint);
            doc.EndPage();
        }

        doc.Close();
        return path;
    }
}