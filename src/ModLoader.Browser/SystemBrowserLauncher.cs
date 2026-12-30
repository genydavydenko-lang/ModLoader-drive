using System.Diagnostics;
using Microsoft.Win32;
using ModLoader.Core.Abstractions;

namespace ModLoader.Browser;

/// <summary>
/// Opens URLs in the user's default browser as a separate new window.
/// Known Chromium and Firefox browsers are started with their "new window" flag;
/// for anything else the shell opens a new window. No existing tab is reused.
/// </summary>
public sealed class SystemBrowserLauncher : IBrowserLauncher
{
    public bool Open(string url) => OpenNewWindow(url);

    public bool OpenNewWindow(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return false;
        }

        var target = uri.AbsoluteUri;
        try
        {
            if (TryStartInstalledBrowser(target))
            {
                return true;
            }

            Process.Start(new ProcessStartInfo(target)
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

    private static bool TryStartInstalledBrowser(string url)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        var (executable, argument) = FindBrowserWithNewWindowFlag();
        if (executable is null || argument is null)
        {
            return false;
        }

        try
        {
            Process.Start(new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                ArgumentList = { argument, url }
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static (string? Executable, string? Argument) FindBrowserWithNewWindowFlag()
    {
        // Default browser command (ProgId) decides which browser the user expects.
        var progId = ReadDefaultBrowserProgId();
        if (!string.IsNullOrWhiteSpace(progId))
        {
            var command = ReadCommand($"Software\\Classes\\{progId}\\shell\\open\\command");
            if (!string.IsNullOrWhiteSpace(command))
            {
                var executable = ExtractExecutable(command);
                if (executable is not null)
                {
                    if (IsChromium(executable) || IsChromium(progId))
                    {
                        return (executable, "--new-window");
                    }

                    if (IsFirefox(executable) || IsFirefox(progId))
                    {
                        return (executable, "-new-window");
                    }
                }
            }
        }

        // Fall back to known browser locations.
        var candidates = new (string Path, string Argument)[]
        {
            (@"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe", "--new-window"),
            (@"C:\Program Files\Microsoft\Edge\Application\msedge.exe", "--new-window"),
            (@"C:\Program Files\Google\Chrome\Application\chrome.exe", "--new-window"),
            (@"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe", "--new-window"),
            (@"C:\Program Files\Mozilla Firefox\firefox.exe", "-new-window")
        };

        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate.Path))
            {
                return (candidate.Path, candidate.Argument);
            }
        }

        return (null, null);
    }

    private static string? ReadDefaultBrowserProgId()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\http\UserChoice");
            return key?.GetValue("ProgId") as string;
        }
        catch
        {
            return null;
        }
    }

    private static string? ReadCommand(string subKey)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(subKey);
            return key?.GetValue(string.Empty) as string;
        }
        catch
        {
            return null;
        }
    }

    private static string? ExtractExecutable(string command)
    {
        var trimmed = command.Trim();
        if (trimmed.StartsWith('"'))
        {
            var end = trimmed.IndexOf('"', 1);
            return end > 1 ? trimmed[1..end] : null;
        }

        var space = trimmed.IndexOf(' ');
        return space > 0 ? trimmed[..space] : trimmed;
    }

    private static bool IsChromium(string value) =>
        value.Contains("chrome", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("msedge", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("brave", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("opera", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("vivaldi", StringComparison.OrdinalIgnoreCase);

    private static bool IsFirefox(string value) =>
        value.Contains("firefox", StringComparison.OrdinalIgnoreCase);
}
