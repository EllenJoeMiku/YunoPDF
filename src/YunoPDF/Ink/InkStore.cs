using System.Security.Cryptography;
using System.Text.Json;
using YunoPDF.Models;

namespace YunoPDF.Ink;

/// <summary>
/// 批注持久化：与 PDF 原文分离的 sidecar 文件（*.yunoink，UTF-8 JSON）。
///
/// 为什么不用 XAML：JSON 更小、跨语言、diff 友好，且不会被 Avalonia 的对象图机制绑死。
/// 文件布局：
/// <code>
/// {
///   "version": 1,
///   "sourceName": "paper.pdf",
///   "sourceHash": "8f14e45fceea167a",
///   "pages": [ { "index": 0, "strokes": [ { "tool": 1, "points": [{x,y,p,t}, ...] } ] } ]
/// }
/// </code>
/// </summary>
public static class InkStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = false,   // 笔迹点很多，压缩可读性换体积
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault,
    };

    /// <summary>sidecar 路径：document.pdf → document.pdf.yunoink（并排放，便于同步/备份）。</summary>
    public static string SidecarPath(string pdfPath) => pdfPath + InkDocument.FileExtension;

    public static string ComputeHash(byte[] pdfBytes)
    {
        var hash = SHA256.HashData(pdfBytes);
        return Convert.ToHexString(hash, 0, 8).ToLowerInvariant();
    }

    public static InkDocument Load(string pdfPath, byte[] pdfBytes)
    {
        var doc = new InkDocument { SourceName = Path.GetFileName(pdfPath), SourceHash = ComputeHash(pdfBytes) };
        try
        {
            var path = SidecarPath(pdfPath);
            if (!File.Exists(path)) return doc;

            var loaded = JsonSerializer.Deserialize<InkDocument>(File.ReadAllText(path), Options);
            if (loaded == null) return doc;

            // 校验：批注绑定的原文档是否还是同一份
            loaded.IsMismatched = loaded.SourceHash is { Length: > 0 } h && h != doc.SourceHash;
            loaded.SourceName ??= doc.SourceName;
            return loaded;
        }
        catch
        {
            return doc;
        }
    }

    public static void Save(string pdfPath, InkDocument document)
    {
        try
        {
            document.ModifiedUtc = DateTimeOffset.UtcNow;
            var path = SidecarPath(pdfPath);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(document, Options));
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            // 只读介质/权限不足时静默失败，由 UI 提示
        }
    }

    public static async Task SaveAsync(string pdfPath, InkDocument document)
    {
        try
        {
            document.ModifiedUtc = DateTimeOffset.UtcNow;
            var path = SidecarPath(pdfPath);
            var tmp = path + ".tmp";
            await File.WriteAllTextAsync(tmp, JsonSerializer.Serialize(document, Options)).ConfigureAwait(false);
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            // 同上
        }
    }
}