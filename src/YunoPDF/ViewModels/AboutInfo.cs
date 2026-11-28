using System.Collections.ObjectModel;

namespace YunoPDF.ViewModels;

/// <summary>一个第三方开源组件（关于页展示用）。</summary>
public sealed record OpenSourceComponent(
    string Name,
    string Version,
    string Purpose,
    string License,
    string Copyright,
    string Url,
    string? Note = null);

/// <summary>
/// 关于页数据。所有许可信息以随包分发的 <c>THIRD-PARTY-NOTICES.txt</c> 为准，
/// 界面只做摘要（二进制分发时必须附带完整许可文本）。
/// </summary>
public static class AboutInfo
{
    public static string AppVersion { get; } = ResolveVersion();

    public static string RuntimeVersion => $".NET {Environment.Version} · {System.Runtime.InteropServices.RuntimeInformation.OSDescription}";

    public const string ProjectUrl = "https://github.com/yunopdf/yunopdf";

    private static string ResolveVersion()
    {
        var asm = typeof(AboutInfo).Assembly;
        var info = asm.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false);
        if (info.Length > 0 && info[0] is System.Reflection.AssemblyInformationalVersionAttribute attr
            && !string.IsNullOrWhiteSpace(attr.InformationalVersion))
        {
            return attr.InformationalVersion.Split('+')[0];
        }

        return asm.GetName().Version?.ToString(3) ?? "1.0.0";
    }

    /// <summary>直接依赖（随包分发，必须署名）。</summary>
    public static ObservableCollection<OpenSourceComponent> Direct { get; } = new()
    {
        new("Avalonia UI", "11.3.23", "跨平台 .NET XAML UI 框架：窗口、控件、样式、布局与输入路由",
            "MIT", "Copyright (c) AvaloniaUI OÜ", "https://github.com/AvaloniaUI/Avalonia"),

        new("Avalonia.Skia", "11.3.23", "Avalonia 的 Skia 渲染后端，把控件树光栅化到 Skia 画布",
            "MIT", "Copyright (c) AvaloniaUI OÜ", "https://github.com/AvaloniaUI/Avalonia"),

        new("SkiaSharp", "2.88.9", "2D 图形 API：贝塞尔路径、抗锯齿描边、混合模式、位图与 PDF 生成",
            "MIT", "Copyright (c) 2015-2016 Xamarin, Inc. / 2017-2018 Microsoft Corporation",
            "https://github.com/mono/SkiaSharp",
            "托管封装为 MIT；原生库内嵌 Skia（BSD-3）等第三方组件"),

        new("Skia", "内嵌于 SkiaSharp", "SkiaSharp 背后的 C++ 2D 图形引擎（Chrome / Android 同源）",
            "BSD-3-Clause", "Copyright (c) 2011 Google Inc. All rights reserved.",
            "https://skia.org"),

        new("HarfBuzzSharp", "8.3.1.1", "复杂文字整形：连字、字距调整、双向文本（CJK 排版必需）",
            "MIT", "Copyright (c) 2015-2016 Xamarin, Inc. / 2017-2018 Microsoft Corporation",
            "https://github.com/mono/HarfBuzzSharp"),

        new("HarfBuzz", "内嵌于 HarfBuzzSharp", "底层 OpenType 文本整形引擎",
            "MIT (Old MIT)", "Copyright © 2010-2022 Google, Inc. 等（见 COPYING）",
            "https://github.com/harfbuzz/harfbuzz"),

        new("PDFium", "Chromium 同源版本", "PDF 解析与页面栅格化引擎，也是矢量批注写回的执行者",
            "BSD-3-Clause + Apache-2.0", "Copyright 2014 The PDFium Authors",
            "https://pdfium.googlesource.com/pdfium/",
            "许可文件同时包含 BSD-3 与 Apache-2.0 两段，分发时须整份附带"),

        new("PDFiumCore", "4688.0.0", "PDFium 的 .NET P/Invoke 绑定，附带各平台原生二进制",
            "Apache-2.0", "Dtronix 及贡献者", "https://github.com/Dtronix/PDFiumCore"),

        new("CommunityToolkit.Mvvm", "8.4.2", "MVVM 基础设施：ObservableObject / RelayCommand / Messenger",
            "MIT", "Copyright © .NET Foundation and Contributors",
            "https://github.com/CommunityToolkit/dotnet"),

        new("Inter", "Avalonia.Fonts.Inter", "内置 UI 无衬线字体，保证不同机器排版一致",
            "OFL-1.1", "Copyright (c) 2016 The Inter Project Authors",
            "https://github.com/rsms/inter",
            "字体本身是 OFL-1.1（NuGet 包声明的 MIT 不适用于字体文件）；含保留字体名条款"),

        new("Fluent UI System Icons", "设计语言来源", "界面图标的设计规范（本项目的字形取自系统图标字体，未打包图标文件）",
            "MIT", "Copyright (c) 2020 Microsoft Corporation",
            "https://github.com/microsoft/fluentui-system-icons"),
    };

    /// <summary>运行时 / 系统字体（不随包分发，但属于技术栈）。</summary>
    public static ObservableCollection<OpenSourceComponent> Runtime { get; } = new()
    {
        new(".NET 运行时", Environment.Version.ToString(), "应用运行时与基础类库",
            "MIT", "Copyright (c) .NET Foundation and Contributors",
            "https://github.com/dotnet/runtime"),

        new("Segoe Fluent Icons / Segoe MDL2 Assets", "Windows 系统字体",
            "工具栏图标字形。仅按字体名引用本机已安装版本",
            "专有（不可再分发）", "Microsoft Corporation",
            "https://learn.microsoft.com/windows/apps/design/style/segoe-fluent-icons-font",
            "按微软字体许可不得把 ttf 打进安装包；Win10 早期版本无 Segoe Fluent Icons，已回退到 MDL2"),
    };

    /// <summary>被评估但未采用的 PDF 引擎（透明说明选型理由）。</summary>
    public static ObservableCollection<OpenSourceComponent> Alternatives { get; } = new()
    {
        new("MuPDF", "—", "渲染质量优秀，但 AGPL-3.0 会传染整个闭源应用；商用需另购授权",
            "AGPL-3.0 / 商业", "Artifex Software", "https://mupdf.com", "未采用"),
        new("PdfPig", "—", "文本抽取能力强，不做高保真页面渲染",
            "Apache-2.0", "UglyToad", "https://github.com/UglyToad/PdfPig", "未采用"),
        new("PDF.js", "—", "优秀的 JS 引擎，但原生桌面端需宿主 WebView，集成成本高",
            "Apache-2.0", "Mozilla", "https://mozilla.github.io/pdf.js/", "未采用"),
        new("Docnet.Core", "—", "MIT 封装的 PDFium，API 更薄；本项目需要 fpdf_edit 矢量编辑能力",
            "MIT", "GowenGit", "https://github.com/GowenGit/docnet", "未采用"),
        new("PdfSharp", "—", "6.x 起改为 AGPL-3.0 / 商业双许可，不再是 MIT",
            "AGPL-3.0 / 商业", "empira Software", "https://github.com/empira/PDFsharp", "未采用"),
    };
}