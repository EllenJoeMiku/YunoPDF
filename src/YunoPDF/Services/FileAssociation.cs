using System.Runtime.InteropServices;
using Avalonia.Platform;
using Microsoft.Win32;

namespace YunoPDF.Services;

/// <summary>
/// Windows 文件关联（逐用户，HKCU\Software\Classes）。
///
/// <para><b>Windows 10/11 的限制</b></para>
/// 应用<b>不能</b>静默把自己设为 .pdf 的默认打开程序：<c>UserChoice</c> 键带哈希校验，
/// 第三方写入会被系统判为篡改并重置。合规做法是注册 ProgID 后由用户确认 —— 
/// 本程序在「更多 → 设为默认 PDF 阅读器」里调用系统设置页（ms-settings:defaultapps）。
///
/// <para><b>单文件分发</b></para>
/// 发布为单个 exe 时，PDF 图标与许可文件都嵌在程序集里（AvaloniaResource），
/// 首次运行释放到 <c>%LOCALAPPDATA%\YunoPDF\</c>。这样分发物只有 exe 一个文件，
/// 又不违反开源许可"必须随二进制提供许可文本"的要求。
/// </summary>
public static class FileAssociation
{
    private const string ProgId = "YunoPDF.Document";
    private const string FriendlyName = "YunoPDF 文档";
    private const string AppModelId = "YunoPDF.Document.1";

    private static string ExePath => Environment.ProcessPath ?? string.Empty;

    private static string SupportDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "YunoPDF");

    /// <summary>PDF 文件图标的本地路径（首次调用时从程序集释放）。</summary>
    public static string PdfIconPath => Path.Combine(SupportDir, "PdfDocument.ico");

    /// <summary>第三方许可文件的本地路径（首次调用时从程序集释放）。</summary>
    public static string NoticesPath => Path.Combine(SupportDir, "THIRD-PARTY-NOTICES.txt");

    // ───────────── 启动参数 ─────────────

    /// <summary>把启动参数规范化为可打开的 .pdf 绝对路径；非文档参数返回 null。</summary>
    public static string? NormalizeLaunchArgument(string arg)
    {
        if (string.IsNullOrWhiteSpace(arg)) return null;

        string trimmed = arg.Trim().Trim('"');
        if (trimmed.StartsWith("--", StringComparison.Ordinal)) return null;

        try
        {
            string full = Path.GetFullPath(trimmed);
            return full.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ? full : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>从命令行里挑出真实存在的 PDF 路径。</summary>
    public static string[] ExtractDocuments(IEnumerable<string>? args)
        => (args ?? Array.Empty<string>())
            .Select(NormalizeLaunchArgument)
            .Where(p => p is not null && File.Exists(p))
            .Select(p => p!)
            .ToArray();

    // ───────────── 注册 ─────────────

    /// <summary>
    /// 注册（或刷新）文件关联。幂等，每次启动调用一次即可。
    /// </summary>
    public static bool Register(bool includePdf = true) => TryRegister(includePdf).Ok;

    /// <summary>
    /// 带错误原因的注册版本（自检与状态栏提示用）。
    /// 失败原因通常是安全软件拦截、注册表被组策略锁定，或 exe 位于只读介质。
    /// </summary>
    public static (bool Ok, string? Error) TryRegister(bool includePdf = true)
    {
        if (!OperatingSystem.IsWindows())
            return (false, "仅支持 Windows");

        if (string.IsNullOrEmpty(ExePath))
            return (false, "无法确定 exe 路径（Environment.ProcessPath 为空）");

        try
        {
            string iconPath = EnsureAsset(PdfIconPath, "avares://YunoPDF/Assets/PdfDocument.ico");
            using var classes = Registry.CurrentUser.CreateSubKey(@"Software\Classes", writable: true);

            // ① ProgID：友好名 + 图标 + 打开命令
            using (var prog = classes.CreateSubKey(ProgId))
            {
                prog.SetValue(null, FriendlyName);
                prog.SetValue("FriendlyTypeName", FriendlyName);
                prog.SetValue("AppUserModelID", AppModelId);

                using var icon = prog.CreateSubKey("DefaultIcon");
                // 优先用释放出来的 PdfDocument.ico（用户看到的"PDF 文件图标"）；
                // 释放失败则退回 exe 内嵌的应用图标（序号 0）。
                icon.SetValue(null, File.Exists(iconPath)
                    ? $"\"{iconPath}\",0"
                    : $"\"{ExePath}\",0");

                using var cmd = prog.CreateSubKey(@"shell\open\command");
                cmd.SetValue(null, $"\"{ExePath}\" \"%1\"");
            }

            if (includePdf)
            {
                using var ext = classes.CreateSubKey(".pdf");
                ext.SetValue(null, ProgId);

                // 只在 OpenWithProgids 登记，把最终选择权交给用户
                using var openWith = ext.CreateSubKey("OpenWithProgids");
                openWith.SetValue(ProgId, Array.Empty<byte>(), RegistryValueKind.None);
            }

            // ② 批注 sidecar 也登记一下（双击 .yunoink 由应用自行决定行为）
            using (var ext = classes.CreateSubKey(".yunoink"))
            {
                ext.SetValue(null, ProgId);
                using var openWith = ext.CreateSubKey("OpenWithProgids");
                openWith.SetValue(ProgId, Array.Empty<byte>(), RegistryValueKind.None);
            }

            // ③ 让应用出现在"打开方式"列表
            using (var apps = classes.CreateSubKey(@"Applications\YunoPDF.exe"))
            {
                apps.SetValue("FriendlyAppName", "YunoPDF");

                using var supported = apps.CreateSubKey("SupportedTypes");
                supported.SetValue(".pdf", string.Empty);
                supported.SetValue(".yunoink", string.Empty);

                using var cmd = apps.CreateSubKey(@"shell\open\command");
                cmd.SetValue(null, $"\"{ExePath}\" \"%1\"");
            }

            return (true, null);
        }
        catch (Exception ex)
        {
            return (false, $"{ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>打开系统"默认应用"设置页，由用户自己把 YunoPDF 选为 PDF 默认程序。</summary>
    public static void OpenDefaultAppsSettings()
    {
        if (!OperatingSystem.IsWindows()) return;

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "ms-settings:defaultapps",
                UseShellExecute = true,
            });
        }
        catch
        {
            // 精简版系统可能没有"设置"应用
        }
    }

    /// <summary>
    /// 设置进程级 AppUserModelID。必须早于任何窗口创建调用，
    /// 否则任务栏会把窗口归到 dotnet.exe 图标下。
    /// </summary>
    public static void SetAppUserModelId()
    {
        if (!OperatingSystem.IsWindows()) return;

        try { SetCurrentProcessExplicitAppUserModelID(AppModelId); }
        catch { /* 老系统没有该 API */ }
    }

    // ───────────── 内嵌资源释放 ─────────────

    /// <summary>
    /// 把程序集内嵌资源写到本地目标路径（已存在则跳过）。
    /// 返回实际路径；失败返回空字符串。
    /// </summary>
    public static string EnsureAsset(string targetPath, string avaresUri)
    {
        try
        {
            if (File.Exists(targetPath)) return targetPath;

            Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);

            using var src = AssetLoader.Open(new Uri(avaresUri));
            using var dst = File.Create(targetPath);
            src.CopyTo(dst);
            return targetPath;
        }
        catch
        {
            return string.Empty;
        }
    }

    /// <summary>确保持续可用的第三方许可文件已释放到本地。</summary>
    public static string EnsureNotices()
        => EnsureAsset(NoticesPath, "avares://YunoPDF/Resources/THIRD-PARTY-NOTICES.txt");

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(
        [MarshalAs(UnmanagedType.LPWStr)] string appId);
}