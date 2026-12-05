using System.Globalization;

namespace YunoPDF.Localization;

/// <summary>界面语言。System 表示"跟随 Windows 系统语言"。</summary>
public enum AppLanguage
{
    System = 0,
    ZhHans = 1,
    ZhHant = 2,
    English = 3,
    Japanese = 4,
    Korean = 5,
}

/// <summary>
/// 轻量本地化入口（不引入 .resx / satellite assembly）。
///
/// <para><b>为什么不上 .resx</b></para>
/// 单文件自包含发布下 satellite assembly 需要额外处理才能进 exe；语言只有 5 个、
/// 键约 90 个，用字典换"零配置、零反射、启动不等 ResourceManager 解析"更划算。
///
/// <para><b>默认语言</b></para>
/// <see cref="AppLanguage.System"/> 首次取值时按 <see cref="CultureInfo.CurrentUICulture"/> 解析：
/// zh-TW / zh-HK / zh-MO / zh-Hant 归繁体，其余 zh 归简体，ja / ko 各自独立，
/// 其它语种一律英文（与 VS Code / Steam 的做法一致）。
/// </summary>
public static class Loc
{
    private static AppLanguage _requested = AppLanguage.System;
    private static AppLanguage _effective = AppLanguage.ZhHans;

    /// <summary>用户在设置里选的值（可能是 <see cref="AppLanguage.System"/>）。</summary>
    public static AppLanguage Requested => _requested;

    /// <summary>实际生效的语言（永远不是 System）。</summary>
    public static AppLanguage Effective => _effective;

    /// <summary>语言发生变化（含首次解析）。</summary>
    public static event Action? Changed;

    /// <summary>语言选择器里显示的条目名。System 条目会括注实际识别到的语言。</summary>
    public static string NameOf(AppLanguage lang) => lang switch
    {
        AppLanguage.System => $"Auto — {NativeName(_effective)}",
        AppLanguage.ZhHans => "简体中文",
        AppLanguage.ZhHant => "繁體中文",
        AppLanguage.English => "English",
        AppLanguage.Japanese => "日本語",
        AppLanguage.Korean => "한국어",
        _ => "English",
    };

    private static string NativeName(AppLanguage lang) => lang switch
    {
        AppLanguage.ZhHans => "简体中文",
        AppLanguage.ZhHant => "繁體中文",
        AppLanguage.Japanese => "日本語",
        AppLanguage.Korean => "한국어",
        _ => "English",
    };

    /// <summary>按系统 UI 语言猜一个具体语言。</summary>
    public static AppLanguage DetectSystem()
    {
        string name;
        try
        {
            name = CultureInfo.CurrentUICulture.Name ?? string.Empty;
        }
        catch
        {
            return AppLanguage.English;
        }

        if (name.StartsWith("ja", StringComparison.OrdinalIgnoreCase)) return AppLanguage.Japanese;
        if (name.StartsWith("ko", StringComparison.OrdinalIgnoreCase)) return AppLanguage.Korean;

        if (name.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
        {
            bool hant = name.Contains("Hant", StringComparison.OrdinalIgnoreCase)
                        || name.Contains("TW", StringComparison.OrdinalIgnoreCase)
                        || name.Contains("HK", StringComparison.OrdinalIgnoreCase)
                        || name.Contains("MO", StringComparison.OrdinalIgnoreCase);
            return hant ? AppLanguage.ZhHant : AppLanguage.ZhHans;
        }

        // 其余（含 en-*）统一英文：显示看得懂的语言比显示中文更好
        return AppLanguage.English;
    }

    private static AppLanguage Resolve(AppLanguage lang)
        => lang == AppLanguage.System ? DetectSystem() : lang;

    /// <summary>切换语言；触发 <see cref="Changed"/>，界面据此刷新文案。</summary>
    public static void Set(AppLanguage lang)
    {
        AppLanguage resolved = Resolve(lang);
        bool changed = resolved != _effective || lang != _requested;

        _requested = lang;
        _effective = resolved;

        // 同步进程区域，让系统对话框 / 日期 / 数字格式跟着走
        try
        {
            string culture = resolved switch
            {
                AppLanguage.ZhHant => "zh-TW",
                AppLanguage.English => "en-US",
                AppLanguage.Japanese => "ja-JP",
                AppLanguage.Korean => "ko-KR",
                _ => "zh-CN",
            };
            var ci = CultureInfo.GetCultureInfo(culture);
            CultureInfo.DefaultThreadCurrentUICulture = ci;
            CultureInfo.CurrentUICulture = ci;
        }
        catch
        {
            // 区域缺失不影响文案刷新
        }

        if (changed) Changed?.Invoke();
    }

    /// <summary>XAML 绑定用的单例代理：<c>Source={x:Static loc:Loc.Proxy}</c>。</summary>
    public static LocProxy Proxy { get; } = new();

    /// <summary>取一条文案（缺失时回退简体，再缺失返回键名，便于发现漏翻）。</summary>
    public static string T(string key) => Strings.Get(_effective, key);

    /// <summary>带参数的文案；译文占位符写错时不让界面崩。</summary>
    public static string F(string key, params object?[] args)
    {
        string format = T(key);
        try
        {
            return string.Format(CultureInfo.CurrentCulture, format, args);
        }
        catch (FormatException)
        {
            return format;
        }
    }
}
