using System.Diagnostics;
using Avalonia.Controls;
using YunoPDF.Services;

namespace YunoPDF.ViewModels;

/// <summary>关于页的 ViewModel（数据静态，纯展示）。</summary>
public sealed class AboutViewModel
{
    public string VersionLine =>
        $"版本 {AboutInfo.AppVersion} · Windows 触屏优先的 PDF 阅读与批注器";

    /// <summary>
    /// 署名行。出现在「关于」页头部与 Windows 文件属性里（csproj 的 Company/Authors）。
    /// </summary>
    public string AuthorLine => "作者 Arale ｜ 应用代码 MIT ｜ 内置组件许可见第三方声明";

    public string RuntimeLine => AboutInfo.RuntimeVersion;

    public System.Collections.ObjectModel.ObservableCollection<OpenSourceComponent> Direct => AboutInfo.Direct;

    public System.Collections.ObjectModel.ObservableCollection<OpenSourceComponent> Runtime => AboutInfo.Runtime;

    public System.Collections.ObjectModel.ObservableCollection<OpenSourceComponent> Alternatives => AboutInfo.Alternatives;

    public string FeatureSummary =>
        "YunoPDF 把「阅读」和「批注」放在同一张纸上：PDF 页面由 PDFium 光栅化后与 Skia 绘制的墨迹分层合成，" +
        "所以缩放不会让笔迹变糊。批注与 PDF 原文分离存放为 .yunoink（JSON），可以单独备份、同步、做版本管理；" +
        "需要分享时用「另存为带笔迹的 PDF」把笔迹写成真正的 PDF 矢量路径，对方用任何阅读器都能看到。" +
        "手势遵循触屏直觉：单指写、单指上下拖动连续滚动、双指缩放平移、多指横滑翻页，" +
        "第二根手指落下会立刻撤回误画的笔迹。";

    public string BackendRationale =>
        "选择 PDFium（Google，BSD-3-Clause）的三个理由：\n\n" +
        "1) 渲染质量与 Chrome 内置阅读器一致 —— CJK 字体、透明度组、混合模式都完整，不需要额外处理字体缺失；\n\n" +
        "2) 它有 fpdf_edit 这套矢量编辑 API，可以把每一笔写成真正的 PDF 路径对象（不是贴图），" +
        "「另存为带笔迹的 PDF」因此只增加几十 KB，且在别的阅读器里缩放依然清晰；\n\n" +
        "3) 许可是 BSD-3，允许闭源商用与二进制分发，只需在文档中保留版权声明与免责声明。" +
        "相比之下 MuPDF 是 AGPL-3.0（闭源商用须另购授权），PdfPig 擅长文本抽取但渲染能力有限，PDF.js 需要宿主 WebView。";

    public string TouchCheatsheet =>
        "• 单指上下拖动：连续滚动（Word 式页面视图，所有页自上而下排列，带惯性）\n" +
        "• 单指轻扫（阅读模式）：横向平移画布；批注模式下书写\n" +
        "• 双指捏合：以双指中心为锚点缩放（0.25×–6×），跟手无延迟\n" +
        "• 双指 / 三指快速横滑：翻页（需横向位移 ≥110 DIP 且速度 ≥0.7 DIP/ms，避免误翻）\n" +
        "• 第二根手指在 180ms 内落下：自动撤回刚画的笔画、切换为平移（防掌侧误触）\n" +
        "• 长按工具条空白处 720ms：解锁后可拖到屏幕左 / 右边缘吸附\n" +
        "• 点左下 / 右下角页码：弹出数字键盘直接跳页";

    public string InputCheatsheet =>
        "• 滚轮：上下平移；Ctrl + 滚轮：以光标为中心缩放\n" +
        "• 双击标题栏：最大化 / 还原\n" +
        "• 触控笔：支持压感（笔尖粗细随压力变化），笔杆键等同右键\n" +
        "• Esc：关闭当前弹层";
}