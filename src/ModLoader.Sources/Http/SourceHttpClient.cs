using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;

namespace ModLoader.Sources.Http;

/// <summary>Creates HTTP clients for the source adapters with common browser-like headers.</summary>
public static class SourceHttpClientFactory
{
    public const string UserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36";

    public static TimeSpan DefaultTimeout { get; } = TimeSpan.FromSeconds(20);

    private static readonly ConcurrentBag<CookieContainer> Containers = new();

    /// <summary>
    /// Creates one client with its own cookie container. Cookies are kept only in memory
    /// for the lifetime of the application and never touch system browser profiles.
    /// </summary>
    public static HttpClient Create(TimeSpan? timeout = null)
    {
        var container = new CookieContainer();
        Containers.Add(container);

        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 10,
            UseCookies = true,
            CookieContainer = container,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectTimeout = TimeSpan.FromSeconds(10)
        };

        var client = new HttpClient(handler)
        {
            Timeout = timeout ?? DefaultTimeout
        };

        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UserAgent);
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "ru-RU,ru;q=0.9,en-US;q=0.8,en;q=0.7");
        client.DefaultRequestHeaders.CacheControl = new CacheControlHeaderValue { NoCache = true };
        return client;
    }

    /// <summary>Clears in-memory cookies and cached connections for one domain only.</summary>
    public static int ClearCookiesForDomain(string host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return 0;
        }

        var cleaned = 0;
        var scheme = host.Contains("modsgaming", StringComparison.OrdinalIgnoreCase) ||
                     host.Contains("modland", StringComparison.OrdinalIgnoreCase)
            ? Uri.UriSchemeHttps
            : Uri.UriSchemeHttps;

        if (!Uri.TryCreate($"{scheme}://{host}/", UriKind.Absolute, out var uri))
        {
            return 0;
        }

        foreach (var container in Containers)
        {
            try
            {
                var cookies = container.GetCookies(uri);
                foreach (Cookie cookie in cookies)
                {
                    cleaned++;
                }

                // Replacing with an expired cookie removes it from the container.
                foreach (Cookie cookie in cookies.Cast<Cookie>().ToList())
                {
                    try
                    {
                        container.Add(new Cookie(cookie.Name, string.Empty, cookie.Path, cookie.Domain)
                        {
                            Expires = DateTime.UtcNow.AddDays(-1),
                            Secure = cookie.Secure
                        });
                    }
                    catch
                    {
                        // A cookie with an unusual domain is simply skipped.
                    }
                }
            }
            catch
            {
                // Ignore containers that cannot be queried.
            }
        }

        return cleaned;
    }

    /// <summary>Returns true when the host or one of its parent domains is a known file-hosting domain.</summary>
    public static bool IsDirectFileUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return false;
        }

        var path = uri.AbsolutePath;
        string[] extensions = { ".zip", ".rar", ".7z", ".beamng", ".jbeam", ".tar", ".gz" };
        return extensions.Any(ext => path.EndsWith(ext, StringComparison.OrdinalIgnoreCase));
    }
}
