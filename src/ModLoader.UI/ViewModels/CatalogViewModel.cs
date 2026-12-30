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

/// <summary>
/// The unified catalog page: refresh, infinite loading, smart search across all sources,
/// filter, sort, open the mod page inside the app and start a real download.
/// </summary>
public sealed class CatalogViewModel : ObservableObject, IPageViewModel
{
    private readonly ICatalogService _catalog;
    private readonly ISettingsService _settings;
    private readonly IBrowserLauncher _browser;
    private readonly IDownloadRepository _downloads;
    private readonly IImageCacheService _images;
    private readonly ISourceRegistry _registry;
    private readonly MainViewModel _shell;
    private readonly DownloadCoordinator _coordinator;
    private readonly IUserPromptService _prompts;
    private readonly DispatcherTimer _searchDebounce;

    private CancellationTokenSource? _refreshCts;
    private CancellationTokenSource? _queryCts;
    private string _searchText = string.Empty;
    private SourceFilterOption? _selectedSourceFilter;
    private SortOption? _selectedSort;
    private bool _isBusy;
    private bool _isLoadingMore;
    private bool _isEmpty;
    private bool _hasMore;
    private string _progressText = string.Empty;
    private string _statusText = string.Empty;
    private string _loadMoreText = string.Empty;

    public CatalogViewModel(
        MainViewModel shell,
        ICatalogService catalog,
        ISettingsService settings,
        IBrowserLauncher browser,
        IDownloadRepository downloads,
        IImageCacheService images,
        ISourceRegistry registry,
        DownloadCoordinator coordinator,
        IUserPromptService prompts)
    {
        _shell = shell;
        _catalog = catalog;
        _settings = settings;
        _browser = browser;
        _downloads = downloads;
        _images = images;
        _registry = registry;
        _coordinator = coordinator;
        _prompts = prompts;

        _searchDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _searchDebounce.Tick += async (_, _) =>
        {
            _searchDebounce.Stop();
            await RunSearchAsync();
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
        LoadMoreCommand = new AsyncRelayCommand(_ => LoadMoreAsync());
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

    public AsyncRelayCommand LoadMoreCommand { get; }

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

    public bool IsLoadingMore
    {
        get => _isLoadingMore;
        private set
        {
            if (SetProperty(ref _isLoadingMore, value))
            {
                OnPropertyChanged(nameof(HasLoadMoreInfo));
            }
        }
    }

    public bool IsEmpty
    {
        get => _isEmpty;
        private set => SetProperty(ref _isEmpty, value);
    }

    public bool HasMore
    {
        get => _hasMore;
        private set
        {
            if (SetProperty(ref _hasMore, value))
            {
                OnPropertyChanged(nameof(HasLoadMoreInfo));
            }
        }
    }

    public string LoadMoreText
    {
        get => _loadMoreText;
        private set
        {
            if (SetProperty(ref _loadMoreText, value))
            {
                OnPropertyChanged(nameof(HasLoadMoreInfo));
            }
        }
    }

    public bool HasLoadMoreInfo => IsLoadingMore || !string.IsNullOrWhiteSpace(LoadMoreText);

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
        LoadMoreText = string.Empty;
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
            await UpdateHasMoreAsync();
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

    /// <summary>Smart search with a fresh cancellation token: a new query cancels the previous search.</summary>
    private async Task RunSearchAsync()
    {
        _queryCts?.Cancel();
        _queryCts?.Dispose();
        _queryCts = new CancellationTokenSource();
        var token = _queryCts.Token;

        try
        {
            var query = BuildQuery();
            var sourceIds = query.SourceIds;

            if (!string.IsNullOrWhiteSpace(SearchText))
            {
                var search = await _catalog.SearchAsync(_settings.Current, SearchText, sourceIds, token);
                if (token.IsCancellationRequested)
                {
                    return;
                }

                UpdateFilterCounts(search.CountBySource, search.TotalCached);
                ApplyItems(search.Items);

                var parts = new List<string>
                {
                    $"Найдено: {search.Items.Count}",
                    $"поиск по источникам: {search.RemoteSourcesSearched - search.RemoteSourcesFailed} из {search.RemoteSourcesSearched}"
                };
                if (search.Warnings.Count > 0)
                {
                    parts.Add(string.Join("; ", search.Warnings));
                }

                StatusText = string.Join(" · ", parts);
                return;
            }

            await LoadCachedAsync(token);
        }
        catch (OperationCanceledException)
        {
            // A newer query replaced this one.
        }
        catch (Exception ex)
        {
            StatusText = "Ошибка поиска: " + ex.Message;
        }
    }

    private CatalogQuery BuildQuery() =>
        new()
        {
            SearchText = SearchText,
            Sort = SelectedSort?.Sort ?? CatalogSort.TitleAscending,
            SourceIds = SelectedSourceFilter?.Id is { } sourceId
                ? new HashSet<string>(StringComparer.OrdinalIgnoreCase) { sourceId }
                : null
        };

    private async Task LoadCachedAsync(CancellationToken token)
    {
        var result = await _catalog.QueryAsync(BuildQuery(), token);
        if (token.IsCancellationRequested)
        {
            return;
        }

        UpdateFilterCounts(result.CountBySource, result.TotalCached);
        ApplyItems(result.Items);
        IsEmpty = Items.Count == 0;

        if (!IsBusy)
        {
            StatusText = result.TotalCached == 0
                ? "Каталог пуст. Нажмите «Обновить каталог», чтобы получить моды с сайтов."
                : $"Показано материалов: {Items.Count} из {result.TotalCached} в локальном кэше";
        }
    }

    private void ApplyItems(IReadOnlyList<ModItem> items)
    {
        Items.Clear();
        foreach (var item in items)
        {
            var card = new ModCardViewModel(item, SourceName(item.SourceId), _images);
            Items.Add(card);
            _ = card.EnsureImageAsync();
        }

        IsEmpty = Items.Count == 0;
    }

    /// <summary>Reads the cached items with the current search, filter and sort settings.</summary>
    public async Task ReloadAsync()
    {
        _searchDebounce.Stop();
        await RunSearchAsync();
    }

    private async Task UpdateHasMoreAsync()
    {
        try
        {
            var overviews = await _catalog.GetSourcesAsync(_settings.Current);
            HasMore = overviews.Any(o => o.Enabled && o.HasAdapter && o.State.HasMorePages);
            if (!HasMore && Items.Count > 0)
            {
                LoadMoreText = "Страницы источников закончились.";
            }
        }
        catch
        {
            // The scroll state is not critical.
        }
    }

    /// <summary>
    /// Infinite catalog: loads the next page of every source that still has pages
    /// and appends only new cards (no duplicates, the scroll position stays).
    /// </summary>
    public async Task LoadMoreAsync()
    {
        if (IsLoadingMore || IsBusy || !HasMore)
        {
            return;
        }

        IsLoadingMore = true;
        LoadMoreText = "Загрузка следующих материалов…";
        _queryCts?.Cancel();
        _queryCts?.Dispose();
        _queryCts = new CancellationTokenSource();
        var token = _queryCts.Token;

        try
        {
            var result = await _catalog.LoadNextPagesAsync(_settings.Current, token);
            if (token.IsCancellationRequested)
            {
                return;
            }

            var cached = await _catalog.QueryAsync(BuildQuery(), token);
            var existingKeys = new HashSet<string>(Items.Select(i => i.Item.Key), StringComparer.OrdinalIgnoreCase);
            var added = 0;
            foreach (var item in cached.Items)
            {
                if (!existingKeys.Add(item.Key))
                {
                    continue;
                }

                // New items go to the top according to the current sort: re-apply the full ordered list.
                added++;
            }

            if (added > 0)
            {
                // Append only new cards: the scroll position and already visible cards stay in place.
                foreach (var item in cached.Items)
                {
                    if (!existingKeys.Add(item.Key))
                    {
                        continue;
                    }

                    var card = new ModCardViewModel(item, SourceName(item.SourceId), _images);
                    Items.Add(card);
                    _ = card.EnsureImageAsync();
                }
            }

            UpdateFilterCounts(cached.CountBySource, cached.TotalCached);
            IsEmpty = Items.Count == 0;
            StatusText = result.Message ?? $"Загружено новых материалов: {added}. Всего в кэше: {cached.TotalCached}";

            var overviews = await _catalog.GetSourcesAsync(_settings.Current);
            HasMore = overviews.Any(o => o.Enabled && o.HasAdapter && o.State.HasMorePages);
            var failed = result.Results.Where(r => !r.Success).ToList();
            LoadMoreText = !HasMore
                ? failed.Count > 0
                    ? "Загрузка следующих страниц остановлена из-за ошибки. Нажмите «Обновить каталог», чтобы повторить."
                    : "Страницы источников закончились."
                : string.Empty;
        }
        catch (OperationCanceledException)
        {
            // A new search replaced this load.
        }
        catch (Exception ex)
        {
            LoadMoreText = "Ошибка загрузки следующих материалов: " + ex.Message;
        }
        finally
        {
            IsLoadingMore = false;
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

    /// <summary>"Open" shows the full mod page inside ModLoader.drive with the embedded browser.</summary>
    private void Open(object? parameter)
    {
        if (parameter is not ModItem item)
        {
            return;
        }

        _shell.OpenModDetails(item);
    }

    /// <summary>"Download" opens a new external browser window and starts the internal download.</summary>
    public async Task DownloadAsync(ModItem? item)
    {
        if (item is null)
        {
            return;
        }

        var card = Items.FirstOrDefault(c => string.Equals(c.Item.Key, item.Key, StringComparison.OrdinalIgnoreCase));
        if (card is not null)
        {
            card.IsBusy = true;
        }

        StatusText = $"Открытие страницы загрузки и запуск обработки: {item.Title}…";
        try
        {
            var job = await _coordinator.StartAsync(item);
            StatusText = job is null
                ? "Загрузка не запущена."
                : $"Загрузка добавлена в очередь: {item.Title}. Прогресс — в разделе «Загрузки».";
            await _shell.Downloads.ReloadAsync();
        }
        catch (Exception ex)
        {
            StatusText = "Ошибка запуска загрузки: " + ex.Message;
        }
        finally
        {
            if (card is not null)
            {
                card.IsBusy = false;
            }
        }
    }

    private string SourceName(string sourceId) => _registry.Find(sourceId)?.Name ?? sourceId;
}
