using ModLoader.Core.Models;

namespace ModLoader.Automation;

/// <summary>
/// Retrieves a page with the app-managed Chromium instance. It does not solve or bypass
/// CAPTCHA/Cloudflare challenges; those are reported to the caller.
/// </summary>
public static class PlaywrightPageFetcher
{
    public static async Task<string> FetchHtmlAsync(Uri uri, CancellationToken cancellationToken = default)
    {
        var options = new PlaywrightDriverOptions
        {
            Headed = false,
            NavigationTimeout = TimeSpan.FromSeconds(45)
        };

        await using var driver = await PlaywrightDownloadDriver.CreateAsync(options, cancellationToken).ConfigureAwait(false);
        await driver.NavigateAsync(uri.AbsoluteUri, cancellationToken).ConfigureAwait(false);

        var html = await driver.GetHtmlAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(html))
        {
            throw new InvalidOperationException("Chromium не получил HTML страницы.");
        }

        var challengeMarkers = new[]
        {
            "cf-challenge", "challenge-platform", "Just a moment",
            "Attention Required! | Cloudflare", "captcha", "cf-turnstile",
            "verify you are human", "blocked by Cloudflare"
        };

        if (challengeMarkers.Any(marker => html.Contains(marker, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException(
                "ModLand показал CAPTCHA или Cloudflare. Автоматический доступ остановлен, обход защиты не выполняется.");
        }

        return html;
    }
}
