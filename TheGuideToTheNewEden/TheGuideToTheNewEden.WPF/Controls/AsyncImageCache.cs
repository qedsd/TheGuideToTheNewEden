using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Windows.Media.Imaging;

namespace TheGuideToTheNewEden.WPF.Controls;

/// <summary>
/// 进程内图片缓存 + 非阻塞下载器：按 URL 缓存已 <c>Freeze()</c> 的位图，同一地址并发请求合并为一次下载。
///
/// <para>
/// <b>为什么不用 <c>BitmapImage.UriSource</c></b>：那是 WIC 的按需下载路径，首次 <c>EndInit()</c> 会在
/// 调用线程（图像绑定都在 UI 线程求值）**同步下载**——列表每行一张图时整页会卡住一会儿
/// （击杀者多的 KB 详情页、击杀列表页最明显）。<c>CacheOption=OnLoad</c> 配 <c>UriSource</c>
/// 同样是同步下载，只是把时机提前。这里先在线程池抓字节、再同线程解码并冻结。
/// </para>
/// </summary>
public static class AsyncImageCache
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    private sealed record CacheEntry(BitmapSource? Bitmap, DateTimeOffset RetryAfter);

    private static readonly ConcurrentDictionary<string, CacheEntry> Cache = new();
    private static readonly ConcurrentDictionary<string, Lazy<Task<BitmapSource?>>> Pending = new();

    private static bool TryRead(string url, out BitmapSource? bitmap)
    {
        if (Cache.TryGetValue(url, out var entry) &&
            (entry.Bitmap != null || entry.RetryAfter > DateTimeOffset.UtcNow))
        {
            bitmap = entry.Bitmap;
            return true;
        }

        bitmap = null;
        return false;
    }

    private static Task<BitmapSource?> GetOrLoad(string url) =>
        Pending.GetOrAdd(url, static key => new(() => LoadAndCacheAsync(key))).Value;

    private static async Task<BitmapSource?> LoadAndCacheAsync(string url)
    {
        try
        {
            if (TryRead(url, out var cached))
                return cached;

            var bitmap = await DownloadAsync(url).ConfigureAwait(false);
            Cache[url] = new(bitmap, DateTimeOffset.UtcNow.AddSeconds(30));
            return bitmap;
        }
        finally
        {
            Pending.TryRemove(url, out _);
        }
    }

    /// <summary>命中缓存时同步交付，否则下载后回到调用方的同步上下文交付。</summary>
    public static void Load(string? url, Action<BitmapSource?> onLoaded)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            onLoaded(null);
            return;
        }

        if (TryRead(url, out var cached))
        {
            onLoaded(cached);
            return;
        }

        _ = GetOrLoad(url).ContinueWith(
            task => onLoaded(task.Status == TaskStatus.RanToCompletion ? task.Result : null),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            SynchronizationContext.Current is null ? TaskScheduler.Default : TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>同步取图；未命中时后台预热。</summary>
    public static BitmapSource? TryGet(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return null;

        if (TryRead(url, out var cached))
            return cached;

        _ = GetOrLoad(url);
        return null;
    }

    private static async Task<BitmapSource?> DownloadAsync(string url)
    {
        try
        {
            var bytes = await Http.GetByteArrayAsync(url).ConfigureAwait(false);
            if (bytes.Length == 0)
            {
                return null;
            }

            // 解码与冻结必须同一线程（BitmapSource 冻结前有线程亲缘性）；此处为线程池线程
            using var stream = new MemoryStream(bytes);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception ex)
        {
            Core.Log.Warn($"[AsyncImage] 加载失败（{url}）：{ex.Message}");
            return null;
        }
    }
}
