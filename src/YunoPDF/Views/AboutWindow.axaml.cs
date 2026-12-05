using Avalonia.Controls;
using YunoPDF.Services;

namespace YunoPDF.Views;

/// <summary>
/// 关于窗口：组件清单 + 完备的许可入口。
///
/// 数据在 <see cref="ViewModels.AboutViewModel"/>（纯展示）。
/// </summary>
public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
        DataContext = new ViewModels.AboutViewModel();

        CloseButton.Click += (_, _) => Close();
        CloseButton2.Click += (_, _) => Close();
        NoticesButton.Click += (_, _) => OpenNotices();
        LicenseButton.Click += (_, _) => OpenLicense();

        // 关于页是大对话框：留白只吞掉点击、不关闭，避免误触就消失
        PopupChrome.Attach(this, closeOnBlank: false);
    }

    /// <summary>
    /// 打开第三方许可全文。
    /// 单文件发布时该文件内嵌在程序集里，这里先释放到 %LOCALAPPDATA% 再交系统打开；
    /// 打开失败则退化为项目主页。
    /// </summary>
    private void OpenNotices() => OpenPath(FileAssociation.EnsureNotices());

    private void OpenLicense()
        => OpenPath(FileAssociation.EnsureAsset(
            Path.Combine(Path.GetDirectoryName(FileAssociation.NoticesPath)!, "LICENSE.txt"),
            "avares://YunoPDF/Resources/LICENSE.txt"));

    private static void OpenPath(string path)
    {
        try
        {
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path)
                {
                    UseShellExecute = true,
                });
                return;
            }

            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                ViewModels.AboutInfo.ProjectUrl)
            {
                UseShellExecute = true,
            });
        }
        catch
        {
            // 打不开就算了：不影响阅读
        }
    }
}