using System.IO;
using System.Windows;
using ModLoader.Automation;
using ModLoader.Catalog;
using ModLoader.Core.Abstractions;
using ModLoader.Core.Models;
using ModLoader.Downloads;

namespace ModLoader.UI.Services;

/// <summary>
/// Connects the UI, the browser automation and the DownloadManager:
/// enriches the item, opens the external browser window, resolves the page through Playwright
/// (or the HTTP fallback) and hands the file URL to the internal download manager.
/// </summary>
public sealed class DownloadCoordinator
{
    private readonly ICatalogService _catalog;
    private readonly ISettingsService _settings;
    private readonly IBeamNgPathResolver _paths;
    private readonly IUserPromptService _prompts;
    private readonly IBrowserLauncher _browser;
    private readonly IDownloadRepository _history;
    private readonly ISourceRegistry _registry;
    private readonly IReadOnlyList<IModSource> _adapters;
    private readonly DownloadManager _manager;

    public DownloadCoordinator(
        ICatalogService catalog,
        ISettingsService settings,
        IBeamNgPathResolver paths,
        IUserPromptService prompts,
        IBrowserLauncher browser,
        IDownloadRepository history,
        ISourceRegistry registry,
        IEnumerable<IModSource> adapters,
        DownloadManager manager)
    {
        _catalog = catalog;
        _settings = settings;
        _paths = paths;
        _prompts = prompts;
        _browser = browser;
        _history = history;
        _registry = registry;
        _adapters = adapters.ToList();
        _manager = manager;
    }

    public DownloadManager Manager => _manager;

    /// <summary>
    /// Starts a download: opens the external browser in a new window at the found link,
    /// then starts the intelligent page processing and internal download.
    /// </summary>
    public async Task<DownloadProgress?> StartAsync(ModItem item, bool openExternalWindow = true)
    {
        var working = item;

        // Resolve the best start link first (the page is read once when the direct link is unknown).
        if (string.IsNullOrWhiteSpace(working.DownloadUrl) && !string.IsNullOrWhiteSpace(working.Url))
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                working = await _catalog.EnrichAsync(working, cts.Token);
            }
            catch
            {
                // The original page remains the start point.
            }
        }

        var paths = _paths.Resolve(_settings.Current.ModsPath);
        if (!Directory.Exists(paths.ModsFolder))
        {
            var create = await Application.Current.Dispatcher.InvokeAsync(() =>
                _prompts.Confirm(
                    "Папка модов не найдена",
                    $"Папка модов BeamNG.drive не найдена:\n{paths.ModsFolder}\n\nСоздать её сейчас?"));

            if (!create)
            {
                return null;
            }

            var error = _paths.CreateModsFolder(paths);
            if (error is not null)
            {
                await Application.Current.Dispatcher.InvokeAsync(() => _prompts.Info("Ошибка", error));
                return null;
            }
        }

        var startUrl = working.EffectiveDownloadUrl;
        if (string.IsNullOrWhiteSpace(startUrl))
        {
            await Application.Current.Dispatcher.InvokeAsync(() =>
                _prompts.Info("ModLoader.drive", "У этой модификации нет ссылки для скачивания."));
            return null;
        }

        var adapter = _adapters.FirstOrDefault(a =>
            string.Equals(a.Definition.Id, working.SourceId, StringComparison.OrdinalIgnoreCase));
        var info = adapter?.GetDownloadInfo(working) ?? new SourceDownloadInfo
        {
            SourceId = working.SourceId,
            StartUrl = startUrl,
            PageUrl = working.Url,
            IsDirectFile = DownloadPageAnalyzer.IsFileUrl(startUrl)
        };
        info = info with
        {
            StartUrl = startUrl,
            PageUrl = working.Url ?? info.PageUrl,
            FileNameHint = info.FileNameHint ?? working.Title
        };

        // The "Download" button opens a separate window of the external browser.
        if (openExternalWindow)
        {
            _browser.OpenNewWindow(startUrl);
        }

        var request = new DownloadRequest
        {
            SourceId = working.SourceId,
            ExternalId = working.ExternalId,
            Title = working.Title,
            PageUrl = working.Url,
            StartUrl = startUrl
        };

        try
        {
            await _history.AddAsync(working.SourceId, working.ExternalId, working.Title, startUrl);
        }
        catch
        {
            // History is optional.
        }

        return _manager.Enqueue(request, info);
    }

    /// <summary>Called by DownloadManager for jobs that need page processing.</summary>
    public async Task<DownloadResolveResult> ResolveAsync(
        DownloadRequest request,
        SourceDownloadInfo info,
        IProgress<DownloadAutomationStatus>? progress,
        CancellationToken cancellationToken)
    {
        var startUrl = info.StartUrl ?? request.StartUrl ?? request.PageUrl ?? string.Empty;
        if (string.IsNullOrWhiteSpace(startUrl))
        {
            return new DownloadResolveResult
            {
                Success = false,
                FinalStatus = DownloadStatus.Failed,
                Message = "Нет ссылки для скачивания."
            };
        }

        var automationRequest = new DownloadAutomationRequest
        {
            SourceId = request.SourceId,
            StartUrl = startUrl,
            PageUrl = request.PageUrl,
            FileNameHint = info.FileNameHint
        };

        try
        {
            var options = new PlaywrightDriverOptions
            {
                Headed = true,
                OnManualVerification = HandleManualVerificationAsync
            };

            await using var driver = await PlaywrightDownloadDriver.CreateAsync(options, cancellationToken);
            var engine = new DownloadAutomationEngine();
            var outcome = await engine.ResolveAsync(automationRequest, driver, progress, cancellationToken);
            return Map(outcome);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (PlaywrightBrowserUnavailableException)
        {
            // No Edge/Chrome/Chromium for automation: process the page over HTTP instead.
            progress?.Report(new DownloadAutomationStatus
            {
                Status = DownloadStatus.ProcessingPage,
                Message = "Браузер автоматизации недоступен. Обработка страницы через HTTP…"
            });

            var fallback = new HttpDownloadResolver();
            var outcome = await fallback.ResolveAsync(automationRequest, progress, cancellationToken);
            return Map(outcome);
        }
        catch (Exception ex)
        {
            return new DownloadResolveResult
            {
                Success = false,
                FinalStatus = DownloadStatus.Failed,
                Message = "Ошибка автоматизации: " + ex.Message
            };
        }
    }

    private static DownloadResolveResult Map(DownloadAutomationOutcome outcome)
    {
        if (outcome.Success && outcome.Resolution is not null)
        {
            return new DownloadResolveResult
            {
                Success = true,
                Resolution = outcome.Resolution,
                FinalStatus = DownloadStatus.Downloading,
                Message = outcome.Message
            };
        }

        return new DownloadResolveResult
        {
            Success = false,
            FinalStatus = outcome.FinalStatus == DownloadStatus.NeedsUserVerification
                ? DownloadStatus.NeedsUserVerification
                : DownloadStatus.Failed,
            ErrorKind = outcome.ErrorKind,
            Message = string.IsNullOrWhiteSpace(outcome.Message) ? "Не удалось получить ссылку на файл." : outcome.Message
        };
    }

    private async Task HandleManualVerificationAsync(string reason)
    {
        // The Playwright browser window is visible: the user passes CAPTCHA/Cloudflare there.
        var message = reason + "\n\nБраузер автоматизации остаётся открытым.\nПройдите проверку в его окне, затем нажмите «ОК».\n";
        var shouldContinue = await Application.Current.Dispatcher.InvokeAsync(() =>
            _prompts is UserPromptService promptService
                ? promptService.Confirm("Требуется проверка пользователя", message, allowCancel: true)
                : _prompts.Confirm("Требуется проверка пользователя", message));

        if (!shouldContinue)
        {
            throw new OperationCanceledException("Проверка пользователя отменена.");
        }
    }
}
