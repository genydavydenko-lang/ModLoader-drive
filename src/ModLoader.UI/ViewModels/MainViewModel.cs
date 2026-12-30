using ModLoader.Catalog;
using ModLoader.Core.Abstractions;
using ModLoader.Core.Models;
using ModLoader.Sources.Diagnostics;
using ModLoader.UI.Infrastructure;
using ModLoader.UI.Services;

namespace ModLoader.UI.ViewModels;

/// <summary>Sidebar navigation entry.</summary>
public sealed class NavSection
{
    public NavSection(string title, string glyph, object page)
    {
        Title = title;
        Glyph = glyph;
        Page = page;
    }

    public string Title { get; }

    /// <summary>Segoe MDL2 Assets glyph.</summary>
    public string Glyph { get; }

    public object Page { get; }
}

/// <summary>Shell of the application: navigation and shared page view models.</summary>
public sealed class MainViewModel : ObservableObject
{
    private readonly ISettingsService _settings;
    private readonly ISourceRegistry _registry;
    private readonly ICatalogService _catalog;
    private readonly DownloadCoordinator _coordinator;
    private readonly IImageCacheService _images;
    private readonly IBrowserLauncher _browser;
    private NavSection _selectedSection;
    private object? _currentPage;
    private object? _pageBeforeDetails;
    private bool _isDetailsOpen;

    public MainViewModel(
        ICatalogService catalog,
        ISettingsService settings,
        IDownloadRepository downloads,
        IBrowserLauncher browser,
        IImageCacheService images,
        IFolderPickerService folderPicker,
        IGameDetector detector,
        ISourceRegistry registry,
        IBeamNgPathResolver pathResolver,
        SourceDiagnosticsService diagnostics,
        DownloadCoordinator coordinator,
        IUserPromptService prompts,
        string databasePath,
        string sourcesConfigPath)
    {
        _settings = settings;
        _registry = registry;
        _catalog = catalog;
        _coordinator = coordinator;
        _images = images;
        _browser = browser;

        Catalog = new CatalogViewModel(this, catalog, settings, browser, downloads, images, registry, coordinator, prompts);
        Home = new HomeViewModel(this, catalog, settings, images, registry);
        Sources = new SourcesViewModel(this, catalog, settings, diagnostics, registry);
        Downloads = new DownloadsViewModel(shell: this, coordinator.Manager, registry, prompts);
        InstalledMods = new InstalledModsViewModel(settings, detector, pathResolver);
        Settings = new SettingsViewModel(this, settings, detector, registry, folderPicker, pathResolver, prompts, databasePath, sourcesConfigPath);

        RefreshAllCommand = new AsyncRelayCommand(_ => Catalog.RefreshAsync());

        Sections = new List<NavSection>
        {
            new("Главная", "\uE80F", Home),
            new("Каталог", "\uE8FD", Catalog),
            new("Источники", "\uE774", Sources),
            new("Загрузки", "\uE896", Downloads),
            new("Установленные моды", "\uE8B7", InstalledMods),
            new("Настройки", "\uE713", Settings)
        };

        _selectedSection = Sections[0];
        _currentPage = _selectedSection.Page;
    }

    public CatalogViewModel Catalog { get; }

    public HomeViewModel Home { get; }

    public SourcesViewModel Sources { get; }

    public DownloadsViewModel Downloads { get; }

    public InstalledModsViewModel InstalledMods { get; }

    public SettingsViewModel Settings { get; }

    public IReadOnlyList<NavSection> Sections { get; }

    public AsyncRelayCommand RefreshAllCommand { get; }

    public NavSection SelectedSection
    {
        get => _selectedSection;
        set
        {
            if (value is null || !SetProperty(ref _selectedSection, value))
            {
                return;
            }

            _isDetailsOpen = false;
            _pageBeforeDetails = null;
            CurrentPage = value.Page;
            OnPropertyChanged(nameof(IsDetailsOpen));
            Activate(value.Page);
        }
    }

    public object? CurrentPage
    {
        get => _currentPage;
        private set => SetProperty(ref _currentPage, value);
    }

    public bool IsDetailsOpen
    {
        get => _isDetailsOpen;
        private set => SetProperty(ref _isDetailsOpen, value);
    }

    public void GoToCatalog()
    {
        var section = Sections.FirstOrDefault(s => ReferenceEquals(s.Page, Catalog));
        if (section is not null)
        {
            SelectedSection = section;
        }
    }

    /// <summary>Opens the full mod page inside ModLoader.drive (metadata + embedded WebView2).</summary>
    public void OpenModDetails(ModItem item)
    {
        if (!_isDetailsOpen)
        {
            _pageBeforeDetails = CurrentPage;
        }

        _isDetailsOpen = true;
        CurrentPage = new ModDetailsViewModel(this, item, _catalog, _coordinator, _browser, _images, _registry);
        OnPropertyChanged(nameof(IsDetailsOpen));
    }

    public void GoBackFromDetails()
    {
        _isDetailsOpen = false;
        OnPropertyChanged(nameof(IsDetailsOpen));
        CurrentPage = _pageBeforeDetails ?? Catalog;
        _pageBeforeDetails = null;
    }

    /// <summary>Opens a URL in the embedded WebView2 browser window.</summary>
    public void ShowEmbeddedBrowser(string url, string? title = null)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        var window = new ModWebViewWindow(url, title)
        {
            Owner = System.Windows.Application.Current.MainWindow
        };
        window.Show();
    }

    public async Task ApplySettingsAsync()
    {
        _coordinator.Manager.SetMaxConcurrency(_settings.Current.MaxParallelDownloads);
        await Task.CompletedTask;
    }

    /// <summary>Initial load. On the very first launch the catalog is refreshed automatically.</summary>
    public async Task InitializeAsync()
    {
        await ApplySettingsAsync();
        await Home.ReloadAsync();
        await Sources.ReloadAsync();
        await Downloads.ReloadAsync();
        await InstalledMods.ReloadAsync();
        await Settings.ReloadAsync();
        await Catalog.ReloadAsync();

        var anyEnabled = _registry.Sources.Any(d => _settings.Current.IsSourceEnabled(d.Id, d.Enabled));
        if (Catalog.IsEmpty && anyEnabled)
        {
            await Catalog.RefreshAsync();
        }
    }

    /// <summary>Reloads every page after a refresh, a download click or a settings change.</summary>
    public async Task NotifyDataChangedAsync()
    {
        try
        {
            Catalog.RebuildSourceFilters();
            await Catalog.ReloadAsync();
            await Home.ReloadAsync();
            await Sources.ReloadAsync();
            await Downloads.ReloadAsync();
            await InstalledMods.ReloadAsync();
            await Settings.ReloadAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Не удалось обновить данные страниц: {ex}");
        }
    }

    private async void Activate(object page)
    {
        if (page is not IPageViewModel viewModel)
        {
            return;
        }

        try
        {
            await viewModel.ActivateAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Не удалось активировать страницу: {ex}");
        }
    }
}
