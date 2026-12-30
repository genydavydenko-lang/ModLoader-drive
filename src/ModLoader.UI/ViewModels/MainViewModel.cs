using ModLoader.Catalog;
using ModLoader.Core.Abstractions;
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
    private NavSection _selectedSection;
    private object? _currentPage;

    public MainViewModel(
        ICatalogService catalog,
        ISettingsService settings,
        IDownloadRepository downloads,
        IBrowserLauncher browser,
        IImageCacheService images,
        IFolderPickerService folderPicker,
        IGameDetector detector,
        ISourceRegistry registry,
        string databasePath,
        string sourcesConfigPath)
    {
        _settings = settings;
        _registry = registry;

        Catalog = new CatalogViewModel(this, catalog, settings, browser, downloads, images, registry);
        Home = new HomeViewModel(this, catalog, settings, images, registry);
        Sources = new SourcesViewModel(this, catalog, settings);
        Downloads = new DownloadsViewModel(downloads, browser, registry);
        InstalledMods = new InstalledModsViewModel(settings, detector);
        Settings = new SettingsViewModel(this, settings, detector, registry, folderPicker, databasePath, sourcesConfigPath);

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

            CurrentPage = value.Page;
            Activate(value.Page);
        }
    }

    public object? CurrentPage
    {
        get => _currentPage;
        private set => SetProperty(ref _currentPage, value);
    }

    public void GoToCatalog()
    {
        var section = Sections.FirstOrDefault(s => ReferenceEquals(s.Page, Catalog));
        if (section is not null)
        {
            SelectedSection = section;
        }
    }

    /// <summary>Initial load. On the very first launch the catalog is refreshed automatically.</summary>
    public async Task InitializeAsync()
    {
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
