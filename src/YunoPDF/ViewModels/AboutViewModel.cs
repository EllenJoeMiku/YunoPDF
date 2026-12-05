using System.Collections.ObjectModel;
using System.ComponentModel;
using YunoPDF.Localization;
using YunoPDF.Services;

namespace YunoPDF.ViewModels;

/// <summary>关于页的 ViewModel（内容随界面语言切换实时刷新）。</summary>
public sealed class AboutViewModel : INotifyPropertyChanged
{
    public AboutViewModel()
    {
        Loc.Changed += OnLanguageChanged;
        RebuildLists();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnLanguageChanged()
    {
        RebuildLists();

        foreach (var name in new[]
                 {
                     nameof(VersionLine), nameof(AuthorLine), nameof(FeatureSummary),
                     nameof(BackendRationale), nameof(TouchCheatsheet), nameof(InputCheatsheet)
                 })
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }

    /// <summary>
    /// 组件列表里的说明文字是本地化键解析出来的，语言一变就必须整表重建，
    /// 否则列表项还挂着旧语言的文案。
    /// </summary>
    private void RebuildLists()
    {
        Direct = Wrap(AboutInfo.Direct);
        Runtime = Wrap(AboutInfo.Runtime);
        Alternatives = Wrap(AboutInfo.Alternatives);

        foreach (var name in new[] { nameof(Direct), nameof(Runtime), nameof(Alternatives) })
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }

    private static ObservableCollection<OssItemViewModel> Wrap(IEnumerable<OpenSourceComponent> source)
    {
        var list = new ObservableCollection<OssItemViewModel>();
        foreach (var item in source)
        {
            list.Add(new OssItemViewModel(item));
        }

        return list;
    }

    public string VersionLine => Loc.F("about.versionLine", AboutInfo.AppVersion);

    /// <summary>
    /// 署名行。出现在「关于」页头部与 Windows 文件属性里（csproj 的 Company/Authors）。
    /// </summary>
    public string AuthorLine => Loc.T("about.authorLine");

    public string RuntimeLine => AboutInfo.RuntimeVersion;

    public ObservableCollection<OssItemViewModel> Direct { get; private set; } = new();

    public ObservableCollection<OssItemViewModel> Runtime { get; private set; } = new();

    public ObservableCollection<OssItemViewModel> Alternatives { get; private set; } = new();

    public string FeatureSummary => Loc.T("about.featureSummary");

    public string BackendRationale => Loc.T("about.backendRationale");

    public string TouchCheatsheet => Loc.T("about.touchCheatsheet");

    public string InputCheatsheet => Loc.T("about.inputCheatsheet");
}
