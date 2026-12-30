using System.Diagnostics;
using ModLoader.Core.Abstractions;

namespace ModLoader.Browser;

/// <summary>
/// Opens URLs in the user's default browser. The browser window is a separate process,
/// so the application UI never freezes while a page loads.
/// </summary>
public sealed class SystemBrowserLauncher : IBrowserLauncher
{
    public bool Open(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return false;
        }

        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri)
            {
                UseShellExecute = true
            });
            return true;
        }
        catch
        {
            return false;
        }
    }
}
