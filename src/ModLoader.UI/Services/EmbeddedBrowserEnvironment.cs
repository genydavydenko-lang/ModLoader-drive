using System.IO;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace ModLoader.UI.Services;

/// <summary>
/// One shared WebView2 environment for the embedded browser and the mod page.
/// The user data folder lives inside the application data folder, never in system browser profiles.
/// </summary>
public static class EmbeddedBrowserEnvironment
{
    private static Task<CoreWebView2Environment>? _environmentTask;
    private static string? _userDataFolder;

    public static string UserDataFolder =>
        _userDataFolder ??= Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ModLoader.drive",
            "webview2");

    public static Task<CoreWebView2Environment> GetAsync()
    {
        _environmentTask ??= CreateAsync();
        return _environmentTask;
    }

    private static async Task<CoreWebView2Environment> CreateAsync()
    {
        Directory.CreateDirectory(UserDataFolder);
        return await CoreWebView2Environment.CreateAsync(null, UserDataFolder);
    }

    /// <summary>
    /// Clears cookies of one domain in the embedded WebView2 profile and clears this profile's cache.
    /// Only the application's own WebView2 profile is touched; system browsers are never changed.
    /// </summary>
    public static async Task<bool> ClearDomainAsync(string host)
    {
        try
        {
            if (!Uri.TryCreate($"https://{host}/", UriKind.Absolute, out var uri))
            {
                return false;
            }

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher is null)
            {
                return false;
            }

            var task = await dispatcher.InvokeAsync(async () =>
            {
                var probe = new WebView2();
                try
                {
                    var environment = await GetAsync();
                    await probe.EnsureCoreWebView2Async(environment);
                    var core = probe.CoreWebView2;

                    // Delete only cookies that belong to the requested domain.
                    var cookies = await core.CookieManager.GetCookiesAsync(uri.AbsoluteUri);
                    foreach (var cookie in cookies)
                    {
                        core.CookieManager.DeleteCookie(cookie);
                    }

                    // Cache entries in this local profile are cleared for the whole app profile.
                    await core.Profile.ClearBrowsingDataAsync(
                        CoreWebView2BrowsingDataKinds.DiskCache | CoreWebView2BrowsingDataKinds.CacheStorage);
                    return true;
                }
                catch
                {
                    return false;
                }
                finally
                {
                    try
                    {
                        probe.Dispose();
                    }
                    catch
                    {
                        // ignored
                    }
                }
            });

            return await task;
        }
        catch
        {
            return false;
        }
    }
}
