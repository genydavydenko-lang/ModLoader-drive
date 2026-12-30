using System.Windows.Media.Imaging;
using ModLoader.Core.Models;
using ModLoader.UI.Infrastructure;
using ModLoader.UI.Services;

namespace ModLoader.UI.ViewModels;

/// <summary>One modification card in the UI.</summary>
public sealed class ModCardViewModel : ObservableObject
{
    private readonly IImageCacheService _images;
    private ModItem _item;
    private BitmapImage? _image;
    private bool _isBusy;
    private bool _imageRequested;

    public ModCardViewModel(ModItem item, string sourceName, IImageCacheService images)
    {
        _item = item;
        _images = images;
        SourceName = sourceName;
    }

    public ModItem Item => _item;

    public string SourceName { get; }

    public string Title => _item.Title;

    public string Description => string.IsNullOrWhiteSpace(_item.Description) ? "Описание не указано." : _item.Description;

    public string AuthorText => _item.Author ?? string.Empty;

    public bool HasAuthor => !string.IsNullOrWhiteSpace(_item.Author);

    public string DownloadsText => _item.Downloads.HasValue ? $"Скачиваний: {_item.Downloads.Value}" : string.Empty;

    public bool HasDownloads => _item.Downloads.HasValue;

    public BitmapImage? Image
    {
        get => _image;
        private set => SetProperty(ref _image, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        set => SetProperty(ref _isBusy, value);
    }

    /// <summary>Starts loading the preview image once. Failures are silent: the card simply has no picture.</summary>
    public Task EnsureImageAsync()
    {
        if (_imageRequested || string.IsNullOrWhiteSpace(_item.ImageUrl))
        {
            return Task.CompletedTask;
        }

        _imageRequested = true;
        return LoadImageAsync();
    }

    private async Task LoadImageAsync()
    {
        try
        {
            Image = await _images.GetAsync(_item.ImageUrl);
        }
        catch
        {
            Image = null;
        }
    }

    /// <summary>Applies an enriched item (new author or download link) to the card.</summary>
    public void UpdateItem(ModItem item)
    {
        _item = item;
        OnPropertyChanged(nameof(Item));
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(AuthorText));
        OnPropertyChanged(nameof(HasAuthor));
        OnPropertyChanged(nameof(DownloadsText));
        OnPropertyChanged(nameof(HasDownloads));
    }
}
