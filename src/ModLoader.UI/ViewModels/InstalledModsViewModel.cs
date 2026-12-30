using ModLoader.Core.Abstractions;
using ModLoader.GameDetection;
using ModLoader.UI.Infrastructure;

namespace ModLoader.UI.ViewModels;

/// <summary>Installed mods page. V0.0.1 shows only the detected game location; mod management comes later.</summary>
public sealed class InstalledModsViewModel : ObservableObject, IPageViewModel
{
    private readonly ISettingsService _settings;
    private readonly IGameDetector _detector;
    private string _gamePathText = "Папка игры не выбрана";
    private string _gameStatusText = "Укажите расположение BeamNG.drive в разделе «Настройки».";

    public InstalledModsViewModel(ISettingsService settings, IGameDetector detector)
    {
        _settings = settings;
        _detector = detector;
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

    public Task ActivateAsync() => ReloadAsync();

    public Task ReloadAsync()
    {
        var path = _settings.Current.GamePath;
        if (string.IsNullOrWhiteSpace(path))
        {
            GamePathText = "Папка игры не выбрана";
            GameStatusText = "Укажите расположение BeamNG.drive в разделе «Настройки».";
            return Task.CompletedTask;
        }

        GamePathText = path;
        if (_detector is BeamNgGameDetector detector)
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
