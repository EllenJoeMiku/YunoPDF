using YunoPDF.Localization;

namespace YunoPDF.ViewModels;

/// <summary>
/// 关于页列表项的展示模型。
/// <see cref="OpenSourceComponent.PurposeKey"/> 存的是本地化键，
/// 由这里按当前界面语言解析成文字；语言切换时整个列表会重建。
/// </summary>
public sealed class OssItemViewModel
{
    public OssItemViewModel(OpenSourceComponent source)
    {
        Name = source.Name;
        Version = source.Version;
        License = source.License;
        Copyright = source.Copyright;
        Url = source.Url;
        Purpose = Loc.T(source.PurposeKey);
    }

    public string Name { get; }

    public string Version { get; }

    public string License { get; }

    public string Copyright { get; }

    public string Url { get; }

    /// <summary>作用说明（已按当前语言解析）。</summary>
    public string Purpose { get; }
}
