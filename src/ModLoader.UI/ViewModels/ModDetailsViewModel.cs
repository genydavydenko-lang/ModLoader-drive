using System.Collections.ObjectModel;
using System.Windows.Media.Imaging;
using ModLoader.Catalog;
using ModLoader.Core.Abstractions;
using ModLoader.Core.Models;
using ModLoader.UI.Infrastructure;
using ModLoader.UI.Services;

namespace ModLoader.UI.ViewModels;

/// <summary>Image in the gallery of the mod page.</summary>
public sealed class GalleryImageViewModel : ObservableObject
{
    private BitmapImage? _image;

    public GalleryImageViewModel(string url)
    {
        Url = url;
    }

    public string Url { get; }

    public BitmapImage? Image
    {
        get => _image;
        private set => SetProperty(ref _image, value);
    }

    public async Task LoadAsync(IImageCacheService images)
    {
        try
        {
            Image = await images.GetAsync(Url);
        }
        catch
        {
            Image = null;
        }
    }
}

/// <summary>Full mod page inside the application: metadata, gallery, download and buttons.</summary>
public sealed class ModDetailsViewModel : ObservableObject, IPageViewModel
{
    private readonly MainViewModel _shell;
    private readonly ICatalogService _catalog;
    private readonly DownloadCoordinator _coordinator;
    private readonly IBrowserLauncher _browser;
    private readonly IImageCacheService _images;
    private readonly ISourceRegistry _registry;

    private ModItem _item;
    private string _statusText = string.Empty;
    private bool _isBusy;
    private BitmapImage? _mainImage;
    private bool _isEnriching;

    public ModDetailsViewModel(
        MainViewModel shell,
        ModItem item,
        ICatalogService catalog,
        DownloadCoordinator coordinator,
        IBrowserLauncher browser,
        IImageCacheService images,
        ISourceRegistry registry)
    {
        _shell = shell;
        _catalog = catalog;
        _coordinator = coordinator;
        _browser = browser;
        _images = images;
        _registry = registry;
        _item = item;

        BackCommand = new RelayCommand(_ => _shell.GoBackFromDetails());
        DownloadCommand = new AsyncRelayCommand(_ => DownloadAsync());
        OpenExternalCommand = new RelayCommand(_ => OpenExternal());
        ReloadEmbeddedCommand = new RelayCommand(_ => ReloadEmbeddedRequested?.Invoke());
    }

    /// <summary>Raised when the user asks the embedded browser to reload.</summary>
    public event Action? ReloadEmbeddedRequested;

    public ModItem Item => _item;

    public string Title => _item.Title;

    public string SourceName => _registry.Find(_item.SourceId)?.Name ?? _item.SourceId;

    public string PageUrl => _item.Url ?? string.Empty;

    public bool HasPageUrl => !string.IsNullOrWhiteSpace(_item.Url);

    public string Author => string.IsNullOrWhiteSpace(_item.Author) ? "Автор не указан" : _item.Author!;

    public string Category => string.IsNullOrWhiteSpace(_item.Category) ? "Категория не указана" : _item.Category!;

    public string PublishedText => _item.PublishedAt.HasValue
        ? _item.PublishedAt.Value.ToLocalTime().ToString("dd.MM.yyyy")
        : "Дата публикации неизвестна";

    public string DownloadsText => _item.Downloads.HasValue ? $"Скачиваний: {_item.Downloads.Value}" : "Счётчик скачиваний неизвестен";

    public string Description => string.IsNullOrWhiteSpace(_item.Description) ? "Описание не указано." : _item.Description!;

    public string TagsText => _item.Tags is { Count: > 0 } ? string.Join(" · ", _item.Tags) : "Теги не указаны";

    public bool HasTags => _item.Tags is { Count: > 0 };

    public ObservableCollection<GalleryImageViewModel> Gallery { get; } = new();

    public bool HasGallery => Gallery.Count > 1;

    public BitmapImage? MainImage
    {
        get => _mainImage;
        private set => SetProperty(ref _mainImage, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set => SetProperty(ref _isBusy, value);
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

    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusText);

    public RelayCommand BackCommand { get; }

    public AsyncRelayCommand DownloadCommand { get; }

    public RelayCommand OpenExternalCommand { get; }

    public RelayCommand ReloadEmbeddedCommand { get; }

    public Task ActivateAsync() => LoadGalleryAsync();

    /// <summary>Loads preview and gallery images, then reads the full mod page once.</summary>
    public async Task LoadGalleryAsync()
    {
        Gallery.Clear();
        if (!string.IsNullOrWhiteSpace(_item.ImageUrl))
        {
            Gallery.Add(new GalleryImageViewModel(_item.ImageUrl!));
        }

        foreach (var url in _item.GalleryUrls ?? Array.Empty<string>())
        {
            if (!string.IsNullOrWhiteSpace(url) && Gallery.All(g => !string.Equals(g.Url, url, StringComparison.OrdinalIgnoreCase)))
            {
                Gallery.Add(new GalleryImageViewModel(url));
            }
        }

        OnPropertyChanged(nameof(HasGallery));
        foreach (var image in Gallery)
        {
            _ = image.LoadAsync(_images);
        }

        if (Gallery.Count > 0)
        {
            MainImage = await _images.GetAsync(Gallery[0].Url);
        }

        if (!_isEnriching)
        {
            _isEnriching = true;
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                var enriched = await _catalog.EnrichAsync(_item, cts.Token);
                ApplyItem(enriched);
            }
            catch
            {
                // The page still shows the catalog data.
            }
            finally
            {
                _isEnriching = false;
            }
        }
    }

    private void ApplyItem(ModItem item)
    {
        _item = item;
        OnPropertyChanged(nameof(Item));
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Author));
        OnPropertyChanged(nameof(Category));
        OnPropertyChanged(nameof(PublishedText));
        OnPropertyChanged(nameof(DownloadsText));
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(TagsText));
        OnPropertyChanged(nameof(HasTags));
        _ = LoadGalleryAsync();
    }

    private async Task DownloadAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        StatusText = "Открытие окна браузера и запуск обработки страницы загрузки…";
        try
        {
            var job = await _coordinator.StartAsync(_item);
            StatusText = job is null
                ? "Загрузка не запущена."
                : "Загрузка добавлена в очередь. Откройте раздел «Загрузки», чтобы видеть прогресс.";
            await _shell.Downloads.ReloadAsync();
        }
        catch (Exception ex)
        {
            StatusText = "Ошибка запуска загрузки: " + ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void OpenExternal()
    {
        if (!HasPageUrl)
        {
            StatusText = "У модификации нет ссылки на страницу.";
            return;
        }

        StatusText = _browser.OpenNewWindow(PageUrl)
            ? "Страница открыта в отдельном окне браузера."
            : "Не удалось открыть браузер.";
    }
}
