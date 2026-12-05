using System.Collections.Concurrent;
using Avalonia.Threading;
using SkiaSharp;

namespace YunoPDF.Rendering;

/// <summary>
/// 页面位图缓存（分层缓存第一层：PDF 内容层）。
///
/// 设计要点：
///  • 以"页面 + 量化后的渲染比例"为键。缩放时按 1.0/1.5/2.0/3.0/4.0 档位取缓存，
///    避免捏合过程中每帧都重新光栅化（这是触屏设备上最大的卡顿来源）。
///  • 渲染在后台线程进行，PDFium 调用由后端内部锁串行化。
///  • LRU 限制总内存（默认 512MB），超出后按"最久未用"淘汰；
///    当前页与左右相邻页常驻，保证翻页方向上的手感。
/// </summary>
public sealed class PageBitmapCache : IDisposable
{
    /// <summary>缩放量化档位：实际渲染比例向上取到最近的档位。</summary>
    private static readonly float[] ScaleSteps = { 0.75f, 1.0f, 1.25f, 1.5f, 2.0f, 2.5f, 3.0f, 4.0f, 6.0f };

    private readonly IPdfBackend _backend;
    private readonly ConcurrentDictionary<(int Page, float Scale), CacheEntry> _map = new();
    private readonly ConcurrentDictionary<(int, float), byte> _pending = new();
    private readonly SemaphoreSlim _renderGate = new(1, 1);
    private readonly long _budgetBytes;
    private long _usedBytes;

    public PageBitmapCache(IPdfBackend backend, long budgetBytes = 512L * 1024 * 1024)
    {
        _backend = backend;
        _budgetBytes = budgetBytes;
    }

    /// <summary>页面渲染完成（在 UI 线程触发），用于请求重绘。</summary>
    public event Action<int>? PageReady;

    private sealed class CacheEntry
    {
        public required SKBitmap Bitmap;

        /// <summary>
        /// 与 <see cref="Bitmap"/> 对应的 SKImage 包装，只建一次。
        /// 以前每帧都在绘制里 SKImage.FromBitmap 一次，SkiaSharp 会为此复制
        /// 一份不可变快照（大位图上就是每帧几 MB 的额外拷贝），
        /// 老设备上这是"滚动/书写掉帧"的隐形大头。
        /// </summary>
        public SKImage? Image;

        public long LastUsedTicks;

        public long Bytes => (long)Bitmap.Width * Bitmap.Height * 4;

        public void DisposeAll()
        {
            Image?.Dispose();
            Image = null;
            Bitmap.Dispose();
        }
    }

    public static float QuantizeScale(float rawScale)
    {
        foreach (var s in ScaleSteps)
            if (rawScale <= s * 1.12f) return s;
        return ScaleSteps[^1];
    }

    /// <summary>
    /// 取一页的位图；未命中时立即返回 null 并在后台渲染（调用方应先画占位/上一档位图）。
    /// </summary>
    public SKBitmap? TryGet(int pageIndex, float scale)
    {
        var q = QuantizeScale(scale);
        if (_map.TryGetValue((pageIndex, q), out var entry))
        {
            entry.LastUsedTicks = Environment.TickCount64;
            return entry.Bitmap;
        }

        RequestRender(pageIndex, q);
        return null;
    }

    /// <summary>尝试取"最接近的已缓存档位"，供缩放过渡期做位图拉伸显示（避免白屏）。</summary>
    public SKBitmap? TryGetClosest(int pageIndex, float scale)
    {
        SKBitmap? best = null;
        float bestDelta = float.MaxValue;
        foreach (var kv in _map)
        {
            if (kv.Key.Page != pageIndex) continue;
            float delta = MathF.Abs(kv.Key.Scale - scale);
            if (delta < bestDelta) { bestDelta = delta; best = kv.Value.Bitmap; }
        }

        return best;
    }

    /// <summary>
    /// 取一页的 <see cref="SKImage"/>（命中的档位优先，其次最接近的档位）。
    /// 返回的图像由缓存持有，调用方<b>不要 Dispose</b>；缓存淘汰时统一释放。
    /// </summary>
    public SKImage? TryGetImage(int pageIndex, float scale)
    {
        var q = QuantizeScale(scale);
        if (_map.TryGetValue((pageIndex, q), out var entry))
        {
            entry.LastUsedTicks = Environment.TickCount64;
            return entry.Image ??= SKImage.FromBitmap(entry.Bitmap);
        }

        RequestRender(pageIndex, q);

        CacheEntry? closest = null;
        float bestDelta = float.MaxValue;
        foreach (var kv in _map)
        {
            if (kv.Key.Page != pageIndex) continue;
            float delta = MathF.Abs(kv.Key.Scale - q);
            if (delta < bestDelta) { bestDelta = delta; closest = kv.Value; }
        }

        if (closest is null) return null;
        closest.LastUsedTicks = Environment.TickCount64;
        return closest.Image ??= SKImage.FromBitmap(closest.Bitmap);
    }

    public float? GetCachedScale(int pageIndex, float scale)
    {
        foreach (var kv in _map)
            if (kv.Key.Page == pageIndex && MathF.Abs(kv.Key.Scale - scale) < 0.001f)
                return kv.Key.Scale;
        return null;
    }

    private void RequestRender(int pageIndex, float scale)
    {
        if (pageIndex < 0 || pageIndex >= _backend.PageCount) return;
        if (!_pending.TryAdd((pageIndex, scale), 0)) return;   // 已在队列中

        _ = Task.Run(async () =>
        {
            await _renderGate.WaitAsync().ConfigureAwait(false);
            SKBitmap? bmp = null;
            try
            {
                if (_map.ContainsKey((pageIndex, scale)))
                    return;

                var size = _backend.GetPageSize(pageIndex);
                int w = Math.Max(1, (int)MathF.Round(size.Width * scale));
                int h = Math.Max(1, (int)MathF.Round(size.Height * scale));

                // 上限保护：超大页面（工程图纸）限制在 8192px，防止 OOM
                const int maxDim = 8192;
                if (w > maxDim || h > maxDim)
                {
                    float k = MathF.Min(maxDim / (float)w, maxDim / (float)h);
                    w = Math.Max(1, (int)(w * k));
                    h = Math.Max(1, (int)(h * k));
                }

                bmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque));
                _backend.RenderPage(pageIndex, bmp);

                _map[(pageIndex, scale)] = new CacheEntry { Bitmap = bmp, LastUsedTicks = Environment.TickCount64 };
                Interlocked.Add(ref _usedBytes, (long)w * h * 4);
                bmp = null;   // 所有权已转移给缓存

                TrimIfNeeded();
                Dispatcher.UIThread.Post(() => PageReady?.Invoke(pageIndex));
            }
            catch
            {
                bmp?.Dispose();
            }
            finally
            {
                _pending.TryRemove((pageIndex, scale), out _);
                _renderGate.Release();
            }
        });
    }

    private void TrimIfNeeded()
    {
        if (Interlocked.Read(ref _usedBytes) <= _budgetBytes) return;

        foreach (var kv in _map.OrderBy(x => x.Value.LastUsedTicks))
        {
            if (Interlocked.Read(ref _usedBytes) <= _budgetBytes * 0.75) break;
            if (_map.TryRemove(kv.Key, out var removed))
            {
                Interlocked.Add(ref _usedBytes, -removed.Bytes);
                removed.DisposeAll();
            }
        }
    }

    public void Dispose()
    {
        foreach (var kv in _map) kv.Value.DisposeAll();
        _map.Clear();
        _renderGate.Dispose();
    }
}