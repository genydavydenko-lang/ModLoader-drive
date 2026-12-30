using System.Collections.ObjectModel;
using ModLoader.Catalog;
using ModLoader.Core.Abstractions;
using ModLoader.Core.Models;
using ModLoader.UI.Converters;
using ModLoader.UI.Infrastructure;
using ModLoader.UI.Services;

namespace ModLoader.UI.ViewModels;

/// <summary>Short source state on the home page.</summary>
public sealed class SourceSummaryViewModel
{
    public SourceSummaryViewModel(string name, SourceHealth health, string? message, int cachedCount)
    {
        Name = name;
        Health = health;
        Message = message ?? string.Empty;
        CountText = $"Материалов в кэше: {cachedCount}";
    }

    public string Name { get; }

    public SourceHealth Health { get; }

    public string HealthText => SourceHealthText.Describe(Health);

    public string Message { get; }

    public string CountText { get; }
}

/// <summary>Home page: source state and latest modifications from the local cache.</summary>
public sealed class HomeViewModel : ObservableObject, IPageViewModel
{
    private readonly MainViewModel _shell;
    private readonly ICatalogService _catalog;
    private readonly ISettingsService _settings;
    private readonly IImageCacheService _images;
    private readonly ISourceRegistry _registry;
    private string _statusText = string.Empty;

    public HomeViewModel(
        MainViewModel shell,
        ICatalogService catalog,
        ISettingsService settings,
        IImageCacheService images,
        ISourceRegistry registry)
    {
        _shell = shell;
        _catalog = catalog;
        _settings = settings;
        _images = images;
        _registry = registry;

        GoToCatalogCommand = new RelayCommand(_ => _shell.GoToCatalog());
        OpenCommand = shell.Catalog.OpenCommand;
        DownloadCommand = shell.Catalog.DownloadCommand;
        RefreshCommand = new AsyncRelayCommand(_ => _shell.Catalog.RefreshAsync());
    }

    public ObservableCollection<SourceSummaryViewModel> Sources { get; } = new();

    public ObservableCollection<ModCardViewModel> RecentItems { get; } = new();

    public RelayCommand GoToCatalogCommand { get; }

    public RelayCommand OpenCommand { get; }

    public AsyncRelayCommand DownloadCommand { get; }

    public AsyncRelayCommand RefreshCommand { get; }

    public bool HasRecentItems => RecentItems.Count > 0;

    public bool HasNoRecentItems => RecentItems.Count == 0;

    public string RecentSummary => RecentItems.Count > 0 ? $"Последние {RecentItems.Count} материалов из кэша" : string.Empty;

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
            var overviews = await _catalog.GetSourcesAsync(_settings.Current);
            Sources.Clear();
            foreach (var overview in overviews)
            {
                Sources.Add(new SourceSummaryViewModel(
                    overview.Definition.Name,
                    overview.State.Health,
                    overview.Enabled ? overview.State.Message : "Источник отключён в настройках.",
                    overview.CachedItemCount));
            }

            var recent = await _catalog.GetRecentAsync(6);
            RecentItems.Clear();
            foreach (var item in recent)
            {
                var card = new ModCardViewModel(item, _registry.Find(item.SourceId)?.Name ?? item.SourceId, _images);
                RecentItems.Add(card);
                _ = card.EnsureImageAsync();
            }

            OnPropertyChanged(nameof(HasRecentItems));
            OnPropertyChanged(nameof(HasNoRecentItems));
            OnPropertyChanged(nameof(RecentSummary));
            StatusText = string.Empty;
        }
        catch (Exception ex)
        {
            StatusText = "Не удалось загрузить главную страницу: " + ex.Message;
        }
    }
}
