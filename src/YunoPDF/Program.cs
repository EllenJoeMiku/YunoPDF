using Avalonia;
using YunoPDF.Services;

namespace YunoPDF;

internal static class Program
{
    // Avalonia 初始化入口（Designer 与运行期共用，方法名不可修改）
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .With(new Win32PlatformOptions
            {
                // WinUI 合成路径：标题栏 / 亚克力效果与系统一致；
                // 驱动异常时回退 DirectComposition。
                CompositionMode = new[]
                {
                    Win32CompositionMode.WinUIComposition,
                    Win32CompositionMode.DirectComposition,
                },
            });

    [STAThread]
    public static int Main(string[] args)
    {
        // 任务栏图标与跳转列表分组：必须在任何窗口创建之前设置
        FileAssociation.SetAppUserModelId();

        // ── 自检模式（无界面，跑完即退）：
        //    YunoPDF.exe --selftest
        //    结果同时打印到控制台与 %LOCALAPPDATA%\YunoPDF\selftest.log
        if (args.Any(a => a.Equals("--selftest", StringComparison.OrdinalIgnoreCase)
                          || a.Equals("-selftest", StringComparison.OrdinalIgnoreCase)))
            return SelfTest.Run(args);

        // 单实例：第二实例把要打开的文件转发给首实例后退出
        string[] documents = FileAssociation.ExtractDocuments(args);
        if (!SingleInstance.TryAcquire(documents))
            return 0;

        App.StartupDocuments = documents;

        try
        {
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            SingleInstance.Release();
        }
    }
}