using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media.Imaging;
using ModLoader.Sources.Http;
using SkiaSharp;

namespace ModLoader.UI.Services;

/// <summary>Loads preview images asynchronously with a disk cache.</summary>
public interface IImageCacheService
{
    /// <summary>Returns the preview image or null when it cannot be loaded. Never throws for network errors.</summary>
    Task<BitmapImage?> GetAsync(string? url, CancellationToken cancellationToken = default);
}

public sealed class ImageCacheService : IImageCacheService
{
    private const int MaxBytes = 8 * 1024 * 1024;

    private readonly HttpClient _http;
    private readonly string _cacheDirectory;
    private readonly ConcurrentDictionary<string, BitmapImage?> _memory = new();
    private readonly SemaphoreSlim _gate = new(4, 4);

    public ImageCacheService(string cacheDirectory)
    {
        _cacheDirectory = cacheDirectory;
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", SourceHttpClientFactory.UserAgent);
        _http.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "image/avif,image/webp,image/apng,image/*,*/*;q=0.8");
        _http.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "ru-RU,ru;q=0.9,en;q=0.8");
    }

    public async Task<BitmapImage?> GetAsync(string? url, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        if (_memory.TryGetValue(url, out var known))
        {
            return known;
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_memory.TryGetValue(url, out known))
            {
                return known;
            }

            var cachePath = Path.Combine(_cacheDirectory, Hash(url) + ".img");
            byte[]? bytes = null;

            if (File.Exists(cachePath))
            {
                try
                {
                    bytes = await File.ReadAllBytesAsync(cachePath, cancellationToken);
                }
                catch
                {
                    bytes = null;
                }
            }

            if (bytes is null or { Length: 0 })
            {
                bytes = await DownloadAsync(url, cancellationToken);
                if (bytes is null)
                {
                    _memory[url] = null;
                    return null;
                }

                try
                {
                    Directory.CreateDirectory(_cacheDirectory);
                    await File.WriteAllBytesAsync(cachePath, bytes, cancellationToken);
                }
                catch
                {
                    // A cache write failure must not prevent showing the image.
                }
            }

            var bitmap = Decode(bytes);
            _memory[url] = bitmap;
            return bitmap;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            _memory[url] = null;
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<byte[]?> DownloadAsync(string url, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Host.EndsWith("vgtimes.ru", StringComparison.OrdinalIgnoreCase))
        {
            request.Headers.Referrer = new Uri("https://vgtimes.ru/");
        }

        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        var mediaType = response.Content.Headers.ContentType?.MediaType;
        if (!string.IsNullOrEmpty(mediaType) && !mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        if (bytes.Length == 0 || bytes.Length > MaxBytes)
        {
            return null;
        }

        return bytes;
    }

    /// <summary>Decodes JPEG/PNG/GIF directly and converts other formats (WebP) to PNG with SkiaSharp.</summary>
    private static BitmapImage? Decode(byte[] bytes)
    {
        try
        {
            return CreateBitmap(bytes);
        }
        catch
        {
            // WPF has no built-in WebP decoder, so convert the picture to PNG first.
        }

        try
        {
            using var bitmap = SKBitmap.Decode(bytes);
            if (bitmap is null)
            {
                return null;
            }

            using var image = SKImage.FromBitmap(bitmap);
            using var data = image.Encode(SKEncodedImageFormat.Png, 90);
            return data is null ? null : CreateBitmap(data.ToArray());
        }
        catch
        {
            return null;
        }
    }

    private static BitmapImage CreateBitmap(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.DecodePixelWidth = 520;
        bitmap.StreamSource = stream;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    private static string Hash(string value)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        return Convert.ToHexString(hash).ToLowerInvariant()[..24];
    }
}
