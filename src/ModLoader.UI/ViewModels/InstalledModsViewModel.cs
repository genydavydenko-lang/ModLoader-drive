using ModLoader.Core.Abstractions;
using ModLoader.Core.Models;
using ModLoader.UI.Infrastructure;

namespace ModLoader.UI.ViewModels;

/// <summary>Installed mods page. Shows the mods folder and the .zip files already downloaded into it.</summary>
public sealed class InstalledModsViewModel : ObservableObject, IPageViewModel
{
    private readonly ISettingsService _settings;
    private readonly IGameDetector _detector;
    private readonly IBeamNgPathResolver _pathResolver;
    private string _gamePathText = "Папка игры не выбрана";
    private string _gameStatusText = "Укажите расположение BeamNG.drive в разделе «Настройки».";
    private string _modsFolderText = string.Empty;
    private string _modsStatusText = string.Empty;

    public InstalledModsViewModel(ISettingsService settings, IGameDetector detector, IBeamNgPathResolver pathResolver)
    {
        _settings = settings;
        _detector = detector;
        _pathResolver = pathResolver;
    }

    public string GamePathText
    {
        get => _gamePathText;
        private set => SetProperty(ref _gamePathText, value);
    }

    public string GameStatusText
    {
        get => _gameStatusText;
        private set => SetProperty(ref _gameStatusText, value);
    }

    public string ModsFolderText
    {
        get => _modsFolderText;
        private set => SetProperty(ref _modsFolderText, value);
    }

    public string ModsStatusText
    {
        get => _modsStatusText;
        private set => SetProperty(ref _modsStatusText, value);
    }

    public Task ActivateAsync() => ReloadAsync();

    public Task ReloadAsync()
    {
        var paths = _pathResolver.Resolve(_settings.Current.ModsPath);
        ModsFolderText = paths.ModsFolder;
        if (!paths.ModsFolderExists)
        {
            ModsStatusText = "Папка модов не найдена. Создайте её в разделе «Настройки».";
        }
        else
        {
            try
            {
                var zips = System.IO.Directory.GetFiles(paths.ModsFolder, "*.zip");
                ModsStatusText = $"Файлов .zip в папке модов: {zips.Length}. Загруженные архивы остаются ZIP-файлами и не распаковываются автоматически.";
            }
            catch (Exception ex)
            {
                ModsStatusText = "Не удалось прочитать папку модов: " + ex.Message;
            }
        }

        var path = _settings.Current.GamePath;
        if (string.IsNullOrWhiteSpace(path))
        {
            GamePathText = "Папка игры не выбрана";
            GameStatusText = "Укажите расположение BeamNG.drive в разделе «Настройки».";
            return Task.CompletedTask;
        }

        GamePathText = path;
        if (_detector is GameDetection.BeamNgGameDetector detector)
        {
            var location = detector.Validate(path, "Сохранённый путь");
            GameStatusText = location.IsValid
                ? "Путь сохранён. " + location.ValidationMessage
                : "Путь сохранён, но проверка не пройдена: " + location.ValidationMessage;
        }
        else
        {
            GameStatusText = "Путь сохранён.";
        }

        return Task.CompletedTask;
    }
}
