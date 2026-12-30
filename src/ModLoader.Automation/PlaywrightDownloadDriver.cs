using Microsoft.Playwright;
using ModLoader.Core.Models;

namespace ModLoader.Automation;

/// <summary>Raised when no Playwright-compatible browser (Edge, Chrome or bundled Chromium) can be started.</summary>
public sealed class PlaywrightBrowserUnavailableException : Exception
{
    public PlaywrightBrowserUnavailableException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>Options for the Playwright driver.</summary>
public sealed class PlaywrightDriverOptions
{
    /// <summary>Show the browser window. Required for manual CAPTCHA/Cloudflare verification.</summary>
    public bool Headed { get; init; } = true;

    /// <summary>Called when the user must pass a CAPTCHA or Cloudflare check. The task completes when the user continues.</summary>
    public Func<string, Task>? OnManualVerification { get; init; }

    /// <summary>Timeout of one navigation.</summary>
    public TimeSpan NavigationTimeout { get; init; } = TimeSpan.FromSeconds(30);
}

/// <summary>
/// Real browser driver on the app-managed Playwright Chromium installation.
/// It watches the active page, popup pages, responses and download events to capture the final file URL.
/// </summary>
public sealed class PlaywrightDownloadDriver : IDownloadPageDriver
{
    private const string DefaultUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36";

    private readonly IPlaywright _playwright;
    private readonly IBrowser _browser;
    private readonly IBrowserContext _context;
    private IPage _page;
    private readonly PlaywrightDriverOptions _options;
    private readonly string _userAgent;

    private string? _fileUrl;
    private string? _lastContentType;
    private string? _lastContentDisposition;

    private PlaywrightDownloadDriver(
        IPlaywright playwright,
        IBrowser browser,
        IBrowserContext context,
        IPage page,
        PlaywrightDriverOptions options,
        string userAgent)
    {
        _playwright = playwright;
        _browser = browser;
        _context = context;
        _page = page;
        _options = options;
        _userAgent = userAgent;
    }

    public string CurrentUrl => _page.Url;

    public string UserAgent => _userAgent;

    public static async Task<PlaywrightDownloadDriver> CreateAsync(PlaywrightDriverOptions? options = null, CancellationToken cancellationToken = default)
    {
        options ??= new PlaywrightDriverOptions();
        IPlaywright? playwright = null;
        IBrowser? browser = null;

        try
        {
            await PlaywrightBrowserInstaller.EnsureInstalledAsync(cancellationToken).ConfigureAwait(false);
            playwright = await Playwright.CreateAsync().ConfigureAwait(false);
            browser = await LaunchWithFallbackAsync(playwright, options.Headed).ConfigureAwait(false);

            var context = await browser.NewContextAsync(new BrowserNewContextOptions
            {
                AcceptDownloads = true,
                Locale = "ru-RU",
                UserAgent = DefaultUserAgent,
                ViewportSize = new ViewportSize { Width = 1280, Height = 900 },
                ExtraHTTPHeaders = new Dictionary<string, string>
                {
                    ["Accept-Language"] = "ru-RU,ru;q=0.9,en-US;q=0.8,en;q=0.7"
                }
            }).ConfigureAwait(false);

            var page = await context.NewPageAsync().ConfigureAwait(false);
            page.SetDefaultTimeout(10_000);
            page.SetDefaultNavigationTimeout((float)options.NavigationTimeout.TotalMilliseconds);

            var driver = new PlaywrightDownloadDriver(playwright, browser, context, page, options, DefaultUserAgent);
            driver.AttachEvents();
            return driver;
        }
        catch (PlaywrightBrowserUnavailableException)
        {
            if (browser is not null) await browser.DisposeAsync().ConfigureAwait(false);
            playwright?.Dispose();
            throw;
        }
        catch (Exception ex)
        {
            if (browser is not null)
            {
                try { await browser.DisposeAsync().ConfigureAwait(false); } catch { }
            }

            playwright?.Dispose();
            throw new PlaywrightBrowserUnavailableException("Не удалось запустить браузер Playwright: " + ex.Message, ex);
        }
    }

    private static async Task<IBrowser> LaunchWithFallbackAsync(IPlaywright playwright, bool headed)
    {
        try
        {
            // Always launch the app-managed Playwright Chromium. Never borrow Edge/Chrome
            // installed by the user, and never fall back to the system browser.
            return await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
            {
                Headless = !headed,
                Args = new[]
                {
                    "--disable-blink-features=AutomationControlled",
                    "--no-first-run",
                    "--disable-popup-blocking",
                    "--disable-features=Translate"
                }
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            throw new PlaywrightBrowserUnavailableException(
                "Не удалось запустить отдельный Chromium ModLoader.drive. Проверьте установку браузера и свободное место на диске.", ex);
        }
    }

    private void AttachEvents()
    {
        ConfigurePage(_page);
        AttachPageEvents(_page);

        // Some download providers open the real download step in a popup. The old code
        // closed every popup immediately, destroying the page before the resolver could
        // inspect or click its download button.
        _context.Page += (_, popup) =>
        {
            if (ReferenceEquals(popup, _page))
            {
                return;
            }

            _page = popup;
            ConfigurePage(popup);
            AttachPageEvents(popup);
        };
    }

    private void ConfigurePage(IPage page)
    {
        page.SetDefaultTimeout(10_000);
        page.SetDefaultNavigationTimeout((float)_options.NavigationTimeout.TotalMilliseconds);
    }

    private void AttachPageEvents(IPage page)
    {
        page.Response += (_, response) => HandleResponse(response);
        page.Download += (_, download) =>
        {
            _fileUrl = download.Url;
            _ = download.CancelAsync();
        };
    }

    private void HandleResponse(IResponse response)
    {
        try
        {
            if (response.Request.ResourceType != "document")
            {
                return;
            }

            var headers = response.Headers;
            headers.TryGetValue("content-type", out var contentType);
            headers.TryGetValue("content-disposition", out var disposition);

            // If the document response is a file, the click started a download.
            if (DownloadPageAnalyzer.IsFileResponse(response.Url, contentType, disposition))
            {
                _fileUrl = response.Url;
                return;
            }

            _lastContentType = contentType;
            _lastContentDisposition = disposition;
            _fileUrl = null;
        }
        catch
        {
            // Event handlers must never throw into Playwright.
        }
    }

    public async Task NavigateAsync(string url, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _fileUrl = null;
        _lastContentType = null;
        _lastContentDisposition = null;
        try
        {
            await _page.GotoAsync(url, new PageGotoOptions
            {
                WaitUntil = WaitUntilState.DOMContentLoaded,
                Timeout = (float)_options.NavigationTimeout.TotalMilliseconds
            }).ConfigureAwait(false);
        }
        catch (PlaywrightException ex) when (ex.Message.Contains("Timeout", StringComparison.OrdinalIgnoreCase))
        {
            // A slow page can still be analyzed with the loaded DOM.
            cancellationToken.ThrowIfCancellationRequested();
        }

        await Task.Delay(400, cancellationToken).ConfigureAwait(false);
    }

    public async Task<string> GetHtmlAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            return await _page.ContentAsync().ConfigureAwait(false);
        }
        catch (PlaywrightException)
        {
            return string.Empty;
        }
    }

    public Task<string?> GetContentTypeAsync(CancellationToken cancellationToken) => Task.FromResult(_lastContentType);

    public Task<string?> GetContentDispositionAsync(CancellationToken cancellationToken) => Task.FromResult(_lastContentDisposition);

    public async Task ClickAsync(DownloadCandidate candidate, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _fileUrl = null;

        const string script = """
            (c) => {
              const all = Array.from(document.querySelectorAll('a,button,input[type=submit],input[type=button],[role=button],[onclick]'));
              const norm = s => (s || '').replace(/\s+/g, ' ').trim().toLowerCase();
              const visible = el => !!(el.offsetWidth || el.offsetHeight || el.getClientRects().length);
              if (c.href) {
                const byHref = all.find(el => (el.getAttribute('href') || el.getAttribute('data-href') || el.getAttribute('formaction') || '') === c.href || el.href === c.href);
                if (byHref) return byHref;
              }
              if (c.id) {
                const byId = all.find(el => el.id === c.id);
                if (byId) return byId;
              }
              if (c.text) {
                const t = norm(c.text);
                const visibleMatch = all.find(el => visible(el) && norm(el.innerText || el.value || el.textContent).includes(t));
                if (visibleMatch) return visibleMatch;
                const anyMatch = all.find(el => norm(el.innerText || el.value || el.textContent).includes(t));
                if (anyMatch) return anyMatch;
              }
              return null;
            }
            """;

        var handle = await _page.EvaluateHandleAsync(script, new { href = candidate.Href, id = candidate.ElementId, text = candidate.Text }).ConfigureAwait(false);
        var element = handle.AsElement();
        if (element is null)
        {
            throw new InvalidOperationException($"Кнопка не найдена на странице: '{candidate.Text}'");
        }

        try
        {
            await element.ScrollIntoViewIfNeededAsync().ConfigureAwait(false);
            await element.ClickAsync(new ElementHandleClickOptions { Timeout = 8000 }).ConfigureAwait(false);
        }
        catch (PlaywrightException)
        {
            // Hidden, covered or JS-only buttons still react to a DOM click.
            try
            {
                await element.EvaluateAsync("el => el.click()").ConfigureAwait(false);
            }
            catch (PlaywrightException ex)
            {
                throw new InvalidOperationException("Не удалось нажать кнопку: " + ex.Message, ex);
            }
        }

        try
        {
            await _page.WaitForLoadStateAsync(LoadState.DOMContentLoaded, new PageWaitForLoadStateOptions { Timeout = 5000 }).ConfigureAwait(false);
        }
        catch (PlaywrightException)
        {
            // No navigation happened; the click may have started a download.
        }
    }

    public async Task<string?> WaitForFileUrlAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!string.IsNullOrWhiteSpace(_fileUrl))
            {
                var url = _fileUrl;
                _fileUrl = null;
                return url;
            }

            try
            {
                await Task.Delay(200, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
        }

        return null;
    }

    public async Task WaitAsync(TimeSpan duration, Action<int>? onSecondsLeft, CancellationToken cancellationToken)
    {
        var end = DateTime.UtcNow + duration;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var left = (int)Math.Ceiling((end - DateTime.UtcNow).TotalSeconds);
            if (left <= 0)
            {
                onSecondsLeft?.Invoke(0);
                return;
            }

            onSecondsLeft?.Invoke(left);
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
        }
    }

    public async Task WaitForManualVerificationAsync(string reason, CancellationToken cancellationToken)
    {
        if (_options.OnManualVerification is not null)
        {
            await _options.OnManualVerification(reason).WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            // Without a handler, give the user time to solve the check in the visible window.
            await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task<IReadOnlyList<string>> GetCookieHeadersAsync(string url, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var cookies = await _context.CookiesAsync(new[] { url }).ConfigureAwait(false);
            var header = string.Join("; ", cookies.Select(c => $"{c.Name}={c.Value}"));
            return string.IsNullOrWhiteSpace(header) ? Array.Empty<string>() : new[] { header };
        }
        catch (PlaywrightException)
        {
            return Array.Empty<string>();
        }
    }

    public Task<IReadOnlyDictionary<string, string>> GetExtraHeadersAsync(CancellationToken cancellationToken)
    {
        IReadOnlyDictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Accept-Language"] = "ru-RU,ru;q=0.9,en-US;q=0.8,en;q=0.7"
        };
        return Task.FromResult(headers);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await _context.CloseAsync().ConfigureAwait(false);
        }
        catch
        {
            // ignored
        }

        try
        {
            await _browser.CloseAsync().ConfigureAwait(false);
        }
        catch
        {
            // ignored
        }

        _playwright.Dispose();
    }
}
