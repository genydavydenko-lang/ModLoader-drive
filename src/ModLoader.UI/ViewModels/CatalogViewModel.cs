using System.Collections.ObjectModel;
using System.Windows.Threading;
using ModLoader.Catalog;
using ModLoader.Core.Abstractions;
using ModLoader.Core.Models;
using ModLoader.UI.Infrastructure;
using ModLoader.UI.Services;

namespace ModLoader.UI.ViewModels;

/// <summary>Option in the source filter drop-down.</summary>
public sealed class SourceFilterOption : ObservableObject
{
    private string _name;

    public SourceFilterOption(string? id, string name)
    {
        Id = id;
        _name = name;
    }

    /// <summary>Null means "all sources".</summary>
    public string? Id { get; }

    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, value);
    }
}

/// <summary>Option in the sort drop-down.</summary>
public sealed class SortOption
{
    public SortOption(CatalogSort sort, string name)
    {
        Sort = sort;
        Name = name;
    }

    public CatalogSort Sort { get; }

    public string Name { get; }
}

/// <summary>The unified catalog page: refresh, search, filter, sort, open and download.</summary>
public sealed class CatalogViewModel : ObservableObject, IPageViewModel
{
    private readonly ICatalogService _catalog;
    private readonly ISettingsService _settings;
    private readonly IBrowserLauncher _browser;
    private readonly IDownloadRepository _downloads;
    private readonly IImageCacheService _images;
    private readonly ISourceRegistry _registry;
    private readonly MainViewModel _shell;
    private readonly DispatcherTimer _searchDebounce;

    private CancellationTokenSource? _refreshCts;
    private CancellationTokenSource? _queryCts;
    private string _searchText = string.Empty;
    private SourceFilterOption? _selectedSourceFilter;
    private SortOption? _selectedSort;
    private bool _isBusy;
    private bool _isEmpty;
    private string _progressText = string.Empty;
    private string _statusText = string.Empty;

    public CatalogViewModel(
        MainViewModel shell,
        ICatalogService catalog,
        ISettingsService settings,
        IBrowserLauncher browser,
        IDownloadRepository downloads,
        IImageCacheService images,
        ISourceRegistry registry)
    {
        _shell = shell;
        _catalog = catalog;
        _settings = settings;
        _browser = browser;
        _downloads = downloads;
        _images = images;
        _registry = registry;

        _searchDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _searchDebounce.Tick += async (_, _) =>
        {
            _searchDebounce.Stop();
            await ReloadAsync();
        };

        SortOptions = new List<SortOption>
        {
            new(CatalogSort.TitleAscending, "Название: А → Я"),
            new(CatalogSort.TitleDescending, "Название: Я → А"),
            new(CatalogSort.Source, "По источнику"),
            new(CatalogSort.DownloadsDescending, "По скачиваниям"),
            new(CatalogSort.RecentlyFetched, "Последние добавленные")
        };
        _selectedSort = SortOptions[0];

        BuildSourceFilters();
        _selectedSourceFilter = SourceFilters[0];

        RefreshCommand = new AsyncRelayCommand(_ => RefreshAsync());
        CancelCommand = new RelayCommand(_ => CancelRefresh(), _ => IsBusy);
        ClearFiltersCommand = new RelayCommand(_ => ClearFilters());
        OpenCommand = new RelayCommand(Open);
        DownloadCommand = new AsyncRelayCommand(p => DownloadAsync(p as ModItem));
        RetryFailedCommand = new RelayCommand(_ => _ = ReloadAsync());
    }

    public ObservableCollection<ModCardViewModel> Items { get; } = new();

    public ObservableCollection<SourceFilterOption> SourceFilters { get; } = new();

    public IReadOnlyList<SortOption> SortOptions { get; }

    public AsyncRelayCommand RefreshCommand { get; }

    public RelayCommand CancelCommand { get; }

    public RelayCommand ClearFiltersCommand { get; }

    public RelayCommand OpenCommand { get; }

    public AsyncRelayCommand DownloadCommand { get; }

    public RelayCommand RetryFailedCommand { get; }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
            {
                _searchDebounce.Stop();
                _searchDebounce.Start();
            }
        }
    }

    public SourceFilterOption? SelectedSourceFilter
    {
        get => _selectedSourceFilter;
        set
        {
            if (SetProperty(ref _selectedSourceFilter, value))
            {
                _ = ReloadAsync();
            }
        }
    }

    public SortOption? SelectedSort
    {
        get => _selectedSort;
        set
        {
            if (SetProperty(ref _selectedSort, value))
            {
                _ = ReloadAsync();
            }
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(HasStatus));
            }
        }
    }

    public bool IsEmpty
    {
        get => _isEmpty;
        private set => SetProperty(ref _isEmpty, value);
    }

    public string ProgressText
    {
        get => _progressText;
        private set => SetProperty(ref _progressText, value);
    }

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

    public bool HasStatus => !IsBusy && !string.IsNullOrWhiteSpace(StatusText);

    public Task ActivateAsync() => ReloadAsync();

    public void RebuildSourceFilters()
    {
        var previousId = _selectedSourceFilter?.Id;
        BuildSourceFilters();
        _selectedSourceFilter = SourceFilters.FirstOrDefault(f => f.Id == previousId) ?? SourceFilters[0];
        OnPropertyChanged(nameof(SelectedSourceFilter));
    }

    private void BuildSourceFilters()
    {
        SourceFilters.Clear();
        SourceFilters.Add(new SourceFilterOption(null, "Все источники"));
        foreach (var definition in _registry.Sources)
        {
            SourceFilters.Add(new SourceFilterOption(definition.Id, definition.Name));
        }
    }

    private void ClearFilters()
    {
        _searchDebounce.Stop();
        _searchText = string.Empty;
        _selectedSourceFilter = SourceFilters[0];
        _selectedSort = SortOptions[0];
        OnPropertyChanged(nameof(SearchText));
        OnPropertyChanged(nameof(SelectedSourceFilter));
        OnPropertyChanged(nameof(SelectedSort));
        _ = ReloadAsync();
    }

    private void CancelRefresh()
    {
        _refreshCts?.Cancel();
    }

    /// <summary>Loads the configured pages from every enabled source.</summary>
    public async Task RefreshAsync()
    {
        if (IsBusy)
        {
            return;
        }

        _refreshCts?.Dispose();
        _refreshCts = new CancellationTokenSource();
        IsBusy = true;
        StatusText = string.Empty;
        ProgressText = "Подключение к источникам…";

        try
        {
            var progress = new Progress<SourceRefreshProgress>(p =>
            {
                ProgressText = p.Result.Success
                    ? $"{p.SourceName}: загружено материалов — {p.Result.Items.Count}"
                    : $"{p.SourceName}: {p.Result.Message}";
            });

            var summary = await _catalog.RefreshAsync(_settings.Current, progress, _refreshCts.Token);

            var parts = new List<string>
            {
                $"Обновлено материалов: {summary.TotalItems} (источников ответило: {summary.SucceededSources} из {summary.Results.Count})"
            };
            foreach (var failed in summary.Results.Where(r => !r.Success))
            {
                parts.Add($"{SourceName(failed.SourceId)}: {failed.Message}");
            }

            StatusText = string.Join(" · ", parts);
            ProgressText = string.Empty;
            await _shell.NotifyDataChangedAsync();
        }
        catch (OperationCanceledException)
        {
            StatusText = "Обновление отменено.";
            ProgressText = string.Empty;
        }
        catch (Exception ex)
        {
            StatusText = "Ошибка обновления: " + ex.Message;
            ProgressText = string.Empty;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Reads the cached items with the current search, filter and sort settings.</summary>
    public async Task ReloadAsync()
    {
        _queryCts?.Cancel();
        _queryCts?.Dispose();
        _queryCts = new CancellationTokenSource();
        var token = _queryCts.Token;

        try
        {
            var query = new CatalogQuery
            {
                SearchText = SearchText,
                Sort = SelectedSort?.Sort ?? CatalogSort.TitleAscending,
                SourceIds = SelectedSourceFilter?.Id is { } sourceId
                    ? new HashSet<string>(StringComparer.OrdinalIgnoreCase) { sourceId }
                    : null
            };

            var result = await _catalog.QueryAsync(query, token);
            if (token.IsCancellationRequested)
            {
                return;
            }

            UpdateFilterCounts(result.CountBySource, result.TotalCached);

            Items.Clear();
            foreach (var item in result.Items)
            {
                var card = new ModCardViewModel(item, SourceName(item.SourceId), _images);
                Items.Add(card);
                _ = card.EnsureImageAsync();
            }

            IsEmpty = Items.Count == 0;
            if (!IsBusy)
            {
                StatusText = result.TotalCached == 0
                    ? "Каталог пуст. Нажмите «Обновить каталог», чтобы получить моды с сайтов."
                    : $"Показано материалов: {Items.Count} из {result.TotalCached} в локальном кэше";
            }
        }
        catch (OperationCanceledException)
        {
            // A newer query replaced this one.
        }
        catch (Exception ex)
        {
            StatusText = "Ошибка чтения каталога: " + ex.Message;
        }
    }

    private void UpdateFilterCounts(IReadOnlyDictionary<string, int> countBySource, int total)
    {
        var all = SourceFilters.FirstOrDefault(f => f.Id is null);
        if (all is not null)
        {
            all.Name = $"Все источники ({total})";
        }

        foreach (var filter in SourceFilters.Where(f => f.Id is not null))
        {
            countBySource.TryGetValue(filter.Id!, out var count);
            filter.Name = $"{SourceName(filter.Id!)} ({count})";
        }
    }

    private void Open(object? parameter)
    {
        if (parameter is not ModItem item || string.IsNullOrWhiteSpace(item.Url))
        {
            return;
        }

        StatusText = _browser.Open(item.Url)
            ? $"Открыта страница модификации: {item.Title}"
            : "Не удалось открыть браузер.";
    }

    /// <summary>
    /// Opens the download page of the modification in the system browser.
    /// When the direct link is unknown, the modification page is read once to find it;
    /// if it is still unknown, the original page is opened.
    /// </summary>
    public async Task DownloadAsync(ModItem? item)
    {
        if (item is null)
        {
            return;
        }

        var card = Items.FirstOrDefault(c => string.Equals(c.Item.Key, item.Key, StringComparison.OrdinalIgnoreCase));

        if (string.IsNullOrWhiteSpace(item.DownloadUrl) && !string.IsNullOrWhiteSpace(item.Url))
        {
            if (card is not null)
            {
                card.IsBusy = true;
            }

            StatusText = $"Поиск ссылки на скачивание: {item.Title}…";
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(12));
                var enriched = await _catalog.EnrichAsync(item, cts.Token);
                item = enriched;
                card?.UpdateItem(enriched);
            }
            catch (Exception)
            {
                // The original page is still available as a fallback.
            }
            finally
            {
                if (card is not null)
                {
                    card.IsBusy = false;
                }
            }
        }

        var url = item.EffectiveDownloadUrl;
        if (string.IsNullOrWhiteSpace(url))
        {
            StatusText = "У этой модификации нет ссылки для открытия.";
            return;
        }

        if (!_browser.Open(url))
        {
            StatusText = "Не удалось открыть браузер.";
            return;
        }

        try
        {
            await _downloads.AddAsync(item.SourceId, item.ExternalId, item.Title, url);
        }
        catch
        {
            // History is optional; the browser window is already open.
        }

        StatusText = string.IsNullOrWhiteSpace(item.DownloadUrl)
            ? $"Открыта страница модификации (прямая ссылка не найдена): {item.Title}"
            : $"Открыта страница скачивания: {item.Title}";

        _ = _shell.Downloads.ReloadAsync();
    }

    private string SourceName(string sourceId) => _registry.Find(sourceId)?.Name ?? sourceId;
}
