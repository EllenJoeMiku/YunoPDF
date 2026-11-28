using System.Text;
using System.Threading;

namespace YunoPDF.Services;

using System.IO.Pipes;
using System.Threading.Tasks;
using Avalonia.Threading;

/// <summary>
/// 单实例 + 第二实例参数转发。
///
/// Windows 上双击关联文件会启动新进程（"...\YunoPDF.exe" "C:\x\y.pdf"）；
/// 若不做单实例，用户会看到多个窗口，墨迹 sidecar 也可能被并发写坏。
///
/// 方案：Mutex 判首实例；第二实例把规范化后的路径经命名管道发给首实例后立刻退出。
/// 未用 WM_COPYDATA，因为管道不依赖窗口句柄与消息循环时序，跨会话更稳。
/// </summary>
public static class SingleInstance
{
    private const string MutexName = @"Local\YunoPDF.SingleInstance";
    private const string PipeName = "YunoPDF.Activation";

    private static Mutex? _mutex;
    private static CancellationTokenSource? _cts;

    /// <summary>首实例收到的"打开这些文件"通知（已切回 UI 线程）。</summary>
    public static event Action<string[]>? ActivationReceived;

    /// <summary>
    /// 尝试成为首实例。返回 false 表示已有实例在运行，参数已转发，当前进程应退出。
    /// </summary>
    public static bool TryAcquire(string[] args)
    {
        _mutex = new Mutex(initiallyOwned: true, MutexName, out bool createdNew);

        if (!createdNew)
        {
            ForwardToExisting(args);
            return false;
        }

        _ = ListenAsync();
        return true;
    }

    private static void ForwardToExisting(string[] args)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(800);

            using var writer = new StreamWriter(client, new UTF8Encoding(false));
            writer.Write(string.Join('\n', args.Where(File.Exists)));
        }
        catch
        {
            // 首实例刚好在退出：退化为独立启动（不再转发）
        }
    }

    private static async Task ListenAsync()
    {
        _cts = new CancellationTokenSource();

        while (!_cts.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(
                    PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

                await server.WaitForConnectionAsync(_cts.Token).ConfigureAwait(false);

                using var reader = new StreamReader(server, new UTF8Encoding(false));
                string text = await reader.ReadToEndAsync().ConfigureAwait(false);
                string[] files = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);

                if (files.Length > 0)
                    Dispatcher.UIThread.Post(() => ActivationReceived?.Invoke(files));
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch
            {
                // 管道被占用等异常：稍后重试
                await Task.Delay(300).ConfigureAwait(false);
            }
        }
    }

    public static void Release()
    {
        _cts?.Cancel();

        try { _mutex?.ReleaseMutex(); }
        catch { /* 已释放 */ }

        _mutex?.Dispose();
        _mutex = null;
    }
}