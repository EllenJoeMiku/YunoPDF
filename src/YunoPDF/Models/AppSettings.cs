using System.Text.Json;
using System.Text.Json.Serialization;

namespace YunoPDF.Models;

/// <summary>阅读器主题（护眼模式）。</summary>
public enum ReaderTheme
{
    Paper = 0,      // 纸白（默认）
    Sepia = 1,      // 羊皮纸
    Green = 2,      // 豆沙绿（护眼）
    Night = 3,      // 夜间
}

/// <summary>工具栏停靠边。</summary>
public enum DockEdge
{
    Bottom = 0,
    Left = 1,
    Right = 2,
}

/// <summary>当前输入工具。</summary>
public enum InkTool
{
    None = 0,
    Pen = 1,
    Highlighter = 2,
    Eraser = 3,

    /// <summary>
    /// 手形拖动：显式选择"单指拖动画布"。
    /// 和 <see cref="None"/>（阅读模式）不同 —— 阅读模式是"什么都不选"的默认态，
    /// 手形是用户主动按下的模式，按钮高亮、状态栏给出提示，触屏上更符合直觉。
    /// </summary>
    Hand = 4,
}

/// <summary>应用设置（%LOCALAPPDATA%\YunoPDF\settings.json）。</summary>
public sealed class AppSettings
{
    [JsonPropertyName("theme")] public ReaderTheme Theme { get; set; } = ReaderTheme.Paper;
    [JsonPropertyName("isDarkUi")] public bool IsDarkUi { get; set; }
    [JsonPropertyName("dockEdge")] public DockEdge DockEdge { get; set; } = DockEdge.Bottom;
    [JsonPropertyName("dockLocked")] public bool DockLocked { get; set; }
    [JsonPropertyName("penColor")] public uint PenColor { get; set; } = 0xFF1E88E5;
    [JsonPropertyName("penWidth")] public double PenWidth { get; set; } = 2.0;
    [JsonPropertyName("highlighterColor")] public uint HighlighterColor { get; set; } = 0xFFFFD54F;
    [JsonPropertyName("highlighterWidth")] public double HighlighterWidth { get; set; } = 14.0;
    [JsonPropertyName("highlighterOpacity")] public double HighlighterOpacity { get; set; } = 0.42;
    [JsonPropertyName("highlighterBlend")] public string HighlighterBlend { get; set; } = "Multiply";
    [JsonPropertyName("highlighterTextMask")] public bool HighlighterTextMask { get; set; } = true;
    [JsonPropertyName("eraserSize")] public double EraserSize { get; set; } = 16;
    [JsonPropertyName("zoom")] public double Zoom { get; set; } = 1.0;
    [JsonPropertyName("restoreLastDocument")] public bool RestoreLastDocument { get; set; } = true;
    [JsonPropertyName("lastDocumentPath")] public string? LastDocumentPath { get; set; }
    [JsonPropertyName("windowWidth")] public double WindowWidth { get; set; } = 1280;
    [JsonPropertyName("windowHeight")] public double WindowHeight { get; set; } = 860;
    [JsonPropertyName("windowMaximized")] public bool WindowMaximized { get; set; }
}

/// <summary>设置持久化：读写失败一律吞掉，绝不让设置问题阻断启动。</summary>
public static class AppSettingsStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static string Dir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "YunoPDF");

    private static string FilePath => Path.Combine(Dir, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return new AppSettings();
            var json = File.ReadAllText(FilePath);
            return JsonSerializer.Deserialize<AppSettings>(json, Options) ?? new AppSettings();
        }
        catch
        {
            return new AppSettings();
        }
    }

    public static void Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(settings, Options));
        }
        catch
        {
            // 忽略
        }
    }
}