using System.Collections.ObjectModel;
using ModLoader.Core.Abstractions;
using ModLoader.Core.Models;
using ModLoader.UI.Infrastructure;

namespace ModLoader.UI.ViewModels;

/// <summary>One row in the download history.</summary>
public sealed class DownloadRowViewModel
{
    public DownloadRowViewModel(DownloadRecord record, string sourceName)
    {
        Title = record.Title;
        SourceName = sourceName;
        Url = record.Url;
        CreatedText = $"{record.CreatedAt.ToLocalTime():dd.MM.yyyy HH:mm}";
    }

    public string Title { get; }

    public string SourceName { get; }

    public string Url { get; }

    public string CreatedText { get; }

    public string MetaText => $"{SourceName} · {CreatedText}";
}

/// <summary>Downloads page: history of transitions to download pages (V0.0.1 has no file downloader yet).</summary>
public sealed class DownloadsViewModel : ObservableObject, IPageViewModel
{
    private readonly IDownloadRepository _downloads;
    private readonly IBrowserLauncher _browser;
    private readonly ISourceRegistry _registry;
    private string _statusText = string.Empty;

    public DownloadsViewModel(IDownloadRepository downloads, IBrowserLauncher browser, ISourceRegistry registry)
    {
        _downloads = downloads;
        _browser = browser;
        _registry = registry;

        OpenCommand = new RelayCommand(Open);
        ClearCommand = new AsyncRelayCommand(_ => ClearAsync());
    }

    public ObservableCollection<DownloadRowViewModel> Items { get; } = new();

    public RelayCommand OpenCommand { get; }

    public AsyncRelayCommand ClearCommand { get; }

    public bool HasItems => Items.Count > 0;

    public bool HasNoItems => Items.Count == 0;

    public string StatusText
    {
        get => _statusText;
        private set
        {
            if (SetProperty(ref _statusText, value))
            {
                OnPropertyChanged(nameof(HasStatus));
            }
        }
    }

    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusText);

    public Task ActivateAsync() => ReloadAsync();

    public async Task ReloadAsync()
    {
        try
        {
            var records = await _downloads.GetRecentAsync(200);
            Items.Clear();
            foreach (var record in records)
            {
                Items.Add(new DownloadRowViewModel(record, _registry.Find(record.SourceId)?.Name ?? record.SourceId));
            }

            OnPropertyChanged(nameof(HasItems));
            OnPropertyChanged(nameof(HasNoItems));
        }
        catch (Exception ex)
        {
            StatusText = "Не удалось прочитать историю: " + ex.Message;
        }
    }

    private void Open(object? parameter)
    {
        if (parameter is not DownloadRowViewModel row)
        {
            return;
        }

        StatusText = _browser.Open(row.Url)
            ? $"Открыта ссылка: {row.Title}"
            : "Не удалось открыть браузер.";
    }

    private async Task ClearAsync()
    {
        try
        {
            await _downloads.ClearAsync();
            StatusText = "История переходов очищена.";
            await ReloadAsync();
        }
        catch (Exception ex)
        {
            StatusText = "Не удалось очистить историю: " + ex.Message;
        }
    }
}
