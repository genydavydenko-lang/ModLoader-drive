using System.IO;
using Microsoft.Playwright;

namespace ModLoader.Automation;

/// <summary>
/// Installs the Playwright-matched Chromium into ModLoader.drive's own data directory.
/// The browser is separate from the user's Edge/Chrome installation and is reused
/// between downloads.
/// </summary>
internal static class PlaywrightBrowserInstaller
{
    private static readonly SemaphoreSlim InstallGate = new(1, 1);

    private static string BrowserDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ModLoader.drive",
        "browser");

    public static async Task EnsureInstalledAsync(CancellationToken cancellationToken)
    {
        await InstallGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(BrowserDirectory);
            Environment.SetEnvironmentVariable("PLAYWRIGHT_BROWSERS_PATH", BrowserDirectory);

            if (HasChromium())
            {
                return;
            }

            cancellationToken.ThrowIfCancellationRequested();

            // Program.Main is the official Playwright .NET API for invoking its installer.
            var exitCode = await Task.Run(
                () => Microsoft.Playwright.Program.Main(new[] { "install", "chromium" }),
                cancellationToken).ConfigureAwait(false);

            if (exitCode != 0 || !HasChromium())
            {
                throw new PlaywrightBrowserUnavailableException(
                    $"Не удалось установить отдельный Chromium (код установщика: {exitCode}).");
            }
        }
        finally
        {
            InstallGate.Release();
        }
    }

    private static bool HasChromium()
    {
        try
        {
            return Directory.Exists(BrowserDirectory) &&
                   Directory.EnumerateDirectories(BrowserDirectory, "chromium-*", SearchOption.TopDirectoryOnly).Any();
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
