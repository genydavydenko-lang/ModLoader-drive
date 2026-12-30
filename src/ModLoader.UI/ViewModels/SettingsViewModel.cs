using System.Collections.ObjectModel;
using ModLoader.Core.Abstractions;
using ModLoader.Core.Models;
using ModLoader.UI.Infrastructure;
using ModLoader.UI.Services;

namespace ModLoader.UI.ViewModels;

/// <summary>A game folder found by the automatic search.</summary>
public sealed class GameCandidateViewModel
{
    public GameCandidateViewModel(GameLocation location)
    {
        Path = location.Path;
        Method = location.Method ?? string.Empty;
        IsValid = location.IsValid;
        ValidationText = location.ValidationMessage ?? string.Empty;
    }

    public string Path { get; }

    public string Method { get; }

    public bool IsValid { get; }

    public string ValidationText { get; }

    public string Title => $"{(string.IsNullOrWhiteSpace(Method) ? "Найдено" : Method)}: {Path}";

    public string Subtitle => ValidationText;
}

/// <summary>A source switch on the Settings page.</summary>
public sealed class SourceToggleViewModel : ObservableObject
{
    private bool _enabled;

    public SourceToggleViewModel(string id, string name, bool enabled)
    {
        Id = id;
        Name = name;
        _enabled = enabled;
    }

    public string Id { get; }

    public string Name { get; }

    public bool Enabled
    {
        get => _enabled;
        set => SetProperty(ref _enabled, value);
    }
}

/// <summary>Settings page: game location, source switches, catalog pages.</summary>
public sealed class SettingsViewModel : ObservableObject, IPageViewModel
{
    private readonly ISettingsService _settings;
    private readonly IGameDetector _detector;
    private readonly ISourceRegistry _registry;
    private readonly IFolderPickerService _folderPicker;
    private readonly MainViewModel _shell;

    private string _gamePath = string.Empty;
    private string _gameValidationText = string.Empty;
    private string _statusText = string.Empty;
    private int _selectedPages = AppSettings.DefaultCatalogPagesPerSource;
    private bool _isBusy;

    public SettingsViewModel(
        MainViewModel shell,
        ISettingsService settings,
        IGameDetector detector,
        ISourceRegistry registry,
        IFolderPickerService folderPicker,
        string databasePath,
        string sourcesConfigPath)
    {
        _shell = shell;
        _settings = settings;
        _detector = detector;
        _registry = registry;
        _folderPicker = folderPicker;
        DatabasePath = databasePath;
        SourcesConfigPath = sourcesConfigPath;

        PageOptions = Enumerable.Range(1, AppSettings.MaxCatalogPagesPerSource).ToList();

        DetectCommand = new AsyncRelayCommand(_ => DetectAsync());
        BrowseCommand = new RelayCommand(_ => Browse());
        UseCandidateCommand = new RelayCommand(UseCandidate, p => p is GameCandidateViewModel { IsValid: true });
        SaveCommand = new AsyncRelayCommand(_ => SaveAsync());
    }

    public ObservableCollection<GameCandidateViewModel> Candidates { get; } = new();

    public ObservableCollection<SourceToggleViewModel> Sources { get; } = new();

    public IReadOnlyList<int> PageOptions { get; }

    public string DatabasePath { get; }

    public string SourcesConfigPath { get; }

    public AsyncRelayCommand DetectCommand { get; }

    public RelayCommand BrowseCommand { get; }

    public RelayCommand UseCandidateCommand { get; }

    public AsyncRelayCommand SaveCommand { get; }

    public string GamePath
    {
        get => _gamePath;
        set => SetProperty(ref _gamePath, value ?? string.Empty);
    }

    public string GameValidationText
    {
        get => _gameValidationText;
        private set
        {
            if (SetProperty(ref _gameValidationText, value))
            {
                OnPropertyChanged(nameof(HasGameValidationText));
            }
        }
    }

    public bool HasGameValidationText => !string.IsNullOrWhiteSpace(GameValidationText);

    public bool HasCandidates => Candidates.Count > 0;

    public int SelectedPages
    {
        get => _selectedPages;
        set => SetProperty(ref _selectedPages, value);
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

    public Task ReloadAsync()
    {
        var settings = _settings.Current;
        GamePath = settings.GamePath ?? string.Empty;
        SelectedPages = Math.Clamp(settings.CatalogPagesPerSource, 1, AppSettings.MaxCatalogPagesPerSource);

        Sources.Clear();
        foreach (var definition in _registry.Sources)
        {
            Sources.Add(new SourceToggleViewModel(
                definition.Id,
                definition.Name,
                settings.IsSourceEnabled(definition.Id, definition.Enabled)));
        }

        GameValidationText = string.Empty;
        return Task.CompletedTask;
    }

    private void Browse()
    {
        var folder = _folderPicker.PickFolder(GamePath);
        if (!string.IsNullOrWhiteSpace(folder))
        {
            GamePath = folder;
            ValidateCurrentPath();
        }
    }

    private void UseCandidate(object? parameter)
    {
        if (parameter is GameCandidateViewModel candidate)
        {
            GamePath = candidate.Path;
            ValidateCurrentPath();
        }
    }

    private void ValidateCurrentPath()
    {
        if (string.IsNullOrWhiteSpace(GamePath))
        {
            GameValidationText = "Путь не указан. Приложение будет искать игру автоматически.";
            return;
        }

        var location = _detector.Validate(GamePath, "Ручной выбор");
        GameValidationText = location.IsValid
            ? "Проверка пройдена. " + location.ValidationMessage
            : "Проверка не пройдена: " + location.ValidationMessage;
    }

    private async Task DetectAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        StatusText = "Поиск BeamNG.drive…";
        try
        {
            var result = await _detector.DetectAsync();
            Candidates.Clear();
            foreach (var candidate in result.Candidates)
            {
                Candidates.Add(new GameCandidateViewModel(candidate));
            }

            OnPropertyChanged(nameof(HasCandidates));

            var best = result.Best;
            if (best is not null)
            {
                GamePath = best.Path;
                GameValidationText = "Найдено: " + best.ValidationMessage;
                StatusText = "Игра найдена. Нажмите «Сохранить настройки», чтобы запомнить путь.";
            }
            else
            {
                GameValidationText = string.Empty;
                StatusText = "BeamNG.drive не найдена в стандартных местах и библиотеках Steam. Укажите папку игры вручную.";
            }
        }
        catch (Exception ex)
        {
            StatusText = "Ошибка поиска игры: " + ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task SaveAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        try
        {
            string? pathToSave = string.IsNullOrWhiteSpace(GamePath) ? null : GamePath.Trim();
            if (pathToSave is not null)
            {
                var location = _detector.Validate(pathToSave, "Ручной выбор");
                GameValidationText = location.IsValid
                    ? "Проверка пройдена. " + location.ValidationMessage
                    : "Проверка не пройдена: " + location.ValidationMessage;
                if (!location.IsValid)
                {
                    StatusText = "Настройки не сохранены: путь к игре не прошёл проверку.";
                    return;
                }
            }

            var settings = _settings.Current;
            settings.GamePath = pathToSave;
            settings.CatalogPagesPerSource = SelectedPages;
            foreach (var source in Sources)
            {
                settings.SourceEnabled[source.Id] = source.Enabled;
            }

            await _settings.SaveAsync(settings);
            StatusText = "Настройки сохранены.";
            await _shell.NotifyDataChangedAsync();
        }
        catch (Exception ex)
        {
            StatusText = "Не удалось сохранить настройки: " + ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }
}
