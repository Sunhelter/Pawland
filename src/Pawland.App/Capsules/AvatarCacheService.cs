using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media.Imaging;
using Pawland.Core.Settings;

namespace Pawland.App.Capsules;

/// <summary>
/// Google 账号头像本地与内存缓存服务
/// </summary>
internal sealed class AvatarCacheService
{
    private const int MaxAvatarBytes = 256 * 1024;
    private const int MaxMemoryEntries = 64;
    private const int DecodeWidth = 64;
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromSeconds(10);

    private readonly HttpClient _httpClient;
    private readonly string _cacheDirectory;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, LinkedListNode<CacheEntry>> _memory = new(StringComparer.Ordinal);
    private readonly LinkedList<CacheEntry> _lru = new();
    private readonly Dictionary<string, Task<BitmapSource?>> _inFlight = new(StringComparer.Ordinal);

    public AvatarCacheService(HttpClient httpClient, string cacheDirectory)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheDirectory);

        _httpClient = httpClient;
        _cacheDirectory = cacheDirectory;
    }

    /// <summary>
    /// 从内存缓存同步读取已解码头像
    /// </summary>
    public BitmapSource? TryGetCached(string? url)
    {
        string? normalized = QuotaAccountConfig.NormalizeAvatarUrl(url);
        if (normalized is null)
        {
            return null;
        }

        lock (_gate)
        {
            if (!_memory.TryGetValue(normalized, out LinkedListNode<CacheEntry>? node))
            {
                return null;
            }

            MoveToFront(node);
            return node.Value.Image;
        }
    }

    /// <summary>
    /// 异步加载并缓存受信任的头像图片
    /// </summary>
    public async Task<BitmapSource?> LoadAsync(string? url, CancellationToken cancellationToken = default)
    {
        string? normalized = QuotaAccountConfig.NormalizeAvatarUrl(url);
        if (normalized is null || cancellationToken.IsCancellationRequested)
        {
            return null;
        }

        Task<BitmapSource?> task;
        lock (_gate)
        {
            if (_memory.TryGetValue(normalized, out LinkedListNode<CacheEntry>? cached))
            {
                MoveToFront(cached);
                return cached.Value.Image;
            }

            if (!_inFlight.TryGetValue(normalized, out task!))
            {
                task = LoadAndTrackAsync(normalized);
                _inFlight.Add(normalized, task);
            }
        }

        try
        {
            return cancellationToken.CanBeCanceled
                ? await task.WaitAsync(cancellationToken).ConfigureAwait(false)
                : await task.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    private async Task<BitmapSource?> LoadAndTrackAsync(string normalizedUrl)
    {
        try
        {
            return await LoadCoreAsync(normalizedUrl).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
        finally
        {
            lock (_gate)
            {
                _inFlight.Remove(normalizedUrl);
            }
        }
    }

    private async Task<BitmapSource?> LoadCoreAsync(string normalizedUrl)
    {
        string filePath = BuildCachePath(normalizedUrl);

        if (TryLoadFromDisk(filePath) is BitmapSource diskImage)
        {
            PutMemory(normalizedUrl, diskImage);
            return diskImage;
        }

        byte[]? downloaded = await DownloadBytesAsync(normalizedUrl).ConfigureAwait(false);
        if (downloaded is null || downloaded.Length == 0)
        {
            return null;
        }

        BitmapSource? decoded = TryDecodeBitmap(downloaded);
        if (decoded is null)
        {
            return null;
        }

        TryWriteDisk(filePath, downloaded);
        PutMemory(normalizedUrl, decoded);
        return decoded;
    }

    private async Task<byte[]?> DownloadBytesAsync(string normalizedUrl)
    {
        using var timeout = new CancellationTokenSource(DownloadTimeout);
        using var request = new HttpRequestMessage(HttpMethod.Get, normalizedUrl);

        try
        {
            using HttpResponseMessage response = await _httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            string? finalUrl = response.RequestMessage?.RequestUri?.AbsoluteUri;
            if (QuotaAccountConfig.NormalizeAvatarUrl(finalUrl) is null)
            {
                return null;
            }

            long? declaredLength = response.Content.Headers.ContentLength;
            if (declaredLength is > MaxAvatarBytes)
            {
                return null;
            }

            string? mediaType = response.Content.Headers.ContentType?.MediaType;
            if (!string.IsNullOrWhiteSpace(mediaType)
                && !mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(mediaType, "application/octet-stream", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            using Stream stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            return await ReadBoundedAsync(stream, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    private static async Task<byte[]?> ReadBoundedAsync(Stream stream, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[8192];

        while (true)
        {
            int read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            if (buffer.Length + read > MaxAvatarBytes)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.Length > 0 ? buffer.ToArray() : null;
    }

    private static BitmapSource? TryLoadFromDisk(string filePath)
    {
        try
        {
            var info = new FileInfo(filePath);
            if (!info.Exists || info.Length <= 0 || info.Length > MaxAvatarBytes)
            {
                return null;
            }

            byte[] bytes = File.ReadAllBytes(filePath);
            BitmapSource? image = TryDecodeBitmap(bytes);
            if (image is not null)
            {
                return image;
            }

            // 解码失败说明缓存文件已损坏，移除以便重新拉取。
            TryDeleteFile(filePath);
            return null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    private static BitmapImage? TryDecodeBitmap(byte[] bytes)
    {
        if (bytes.Length == 0 || bytes.Length > MaxAvatarBytes)
        {
            return null;
        }

        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bitmap.DecodePixelWidth = DecodeWidth;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    private void TryWriteDisk(string filePath, byte[] bytes)
    {
        string tempPath = string.Concat(filePath, ".", Guid.NewGuid().ToString("N"), ".tmp");

        try
        {
            Directory.CreateDirectory(_cacheDirectory);
            File.WriteAllBytes(tempPath, bytes);
            File.Move(tempPath, filePath, overwrite: true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            TryDeleteFile(tempPath);
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // 清理失败不中断主流程。
        }
    }

    private string BuildCachePath(string normalizedUrl)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalizedUrl));
        string fileName = string.Concat(Convert.ToHexStringLower(hash), ".img");
        return Path.Combine(_cacheDirectory, fileName);
    }

    private void PutMemory(string normalizedUrl, BitmapSource image)
    {
        lock (_gate)
        {
            if (_memory.TryGetValue(normalizedUrl, out LinkedListNode<CacheEntry>? existing))
            {
                existing.Value = new CacheEntry(normalizedUrl, image);
                MoveToFront(existing);
                return;
            }

            var node = new LinkedListNode<CacheEntry>(new CacheEntry(normalizedUrl, image));
            _lru.AddFirst(node);
            _memory.Add(normalizedUrl, node);

            while (_memory.Count > MaxMemoryEntries && _lru.Last is LinkedListNode<CacheEntry> oldest)
            {
                _lru.RemoveLast();
                _memory.Remove(oldest.Value.Url);
            }
        }
    }

    private void MoveToFront(LinkedListNode<CacheEntry> node)
    {
        if (!ReferenceEquals(_lru.First, node))
        {
            _lru.Remove(node);
            _lru.AddFirst(node);
        }
    }

    private readonly record struct CacheEntry(string Url, BitmapSource Image);
}
