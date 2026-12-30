using System.Collections.ObjectModel;
using ModLoader.Catalog;
using ModLoader.Core.Abstractions;
using ModLoader.Core.Models;
using ModLoader.UI.Converters;
using ModLoader.UI.Infrastructure;

namespace ModLoader.UI.ViewModels;

/// <summary>One source card on the Sources page.</summary>
public sealed class SourceCardViewModel : ObservableObject
{
    private SourceHealth _health;
    private string _message;
    private DateTimeOffset? _lastCheckedAt;
    private int _cachedCount;
    private bool _enabled;
    private bool _isBusy;

    public SourceCardViewModel(SourceOverview overview)
    {
        SourceId = overview.Definition.Id;
        Name = overview.Definition.Name;
        Description = overview.Definition.Description ?? string.Empty;
        CatalogUrl = overview.Definition.FirstPageUri.AbsoluteUri;
        HasAdapter = overview.HasAdapter;
        _health = overview.State.Health;
        _message = overview.State.Message ?? string.Empty;
        _lastCheckedAt = overview.State.LastCheckedAt;
        _cachedCount = overview.CachedItemCount;
        _enabled = overview.Enabled;
    }

    public string SourceId { get; }

    public string Name { get; }

    public string Description { get; }

    public string CatalogUrl { get; }

    public bool HasAdapter { get; }

    public SourceHealth Health
    {
        get => _health;
        private set
        {
            if (SetProperty(ref _health, value))
            {
                OnPropertyChanged(nameof(HealthText));
            }
        }
    }

    public string HealthText => SourceHealthText.Describe(Health);

    public string Message
    {
        get => _message;
        private set
        {
            if (SetProperty(ref _message, value))
            {
                OnPropertyChanged(nameof(HasMessage));
            }
        }
    }

    public bool HasMessage => !string.IsNullOrWhiteSpace(Message);

    public string CountText => $"В кэше: {_cachedCount}";

    public string LastCheckedText => _lastCheckedAt.HasValue
        ? $"Последняя проверка: {_lastCheckedAt.Value.ToLocalTime():dd.MM.yyyy HH:mm}"
        : "Ещё не проверялся";

    public bool Enabled
    {
        get => _enabled;
        set => SetProperty(ref _enabled, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        set => SetProperty(ref _isBusy, value);
    }

    public void Update(SourceOverview overview)
    {
        Health = overview.State.Health;
        Message = overview.State.Message ?? string.Empty;
        _lastCheckedAt = overview.State.LastCheckedAt;
        _cachedCount = overview.CachedItemCount;
        OnPropertyChanged(nameof(LastCheckedText));
        OnPropertyChanged(nameof(CountText));
        if (Enabled != overview.Enabled)
        {
            _enabled = overview.Enabled;
            OnPropertyChanged(nameof(Enabled));
        }
    }
}

/// <summary>Sources page: state of the four sites, check and refresh buttons, enable switches.</summary>
public sealed class SourcesViewModel : ObservableObject, IPageViewModel
{
    private readonly MainViewModel _shell;
    private readonly ICatalogService _catalog;
    private readonly ISettingsService _settings;
    private string _statusText = string.Empty;

    public SourcesViewModel(MainViewModel shell, ICatalogService catalog, ISettingsService settings)
    {
        _shell = shell;
        _catalog = catalog;
        _settings = settings;

        RefreshAllCommand = new AsyncRelayCommand(_ => _shell.Catalog.RefreshAsync());
        CheckCommand = new AsyncRelayCommand(p => CheckAsync(p as SourceCardViewModel), p => p is SourceCardViewModel { IsBusy: false, HasAdapter: true });
        RefreshSourceCommand = new AsyncRelayCommand(p => RefreshSourceAsync(p as SourceCardViewModel), p => p is SourceCardViewModel { IsBusy: false, HasAdapter: true });
        GoToCatalogCommand = new RelayCommand(_ => _shell.GoToCatalog());
    }

    public ObservableCollection<SourceCardViewModel> Sources { get; } = new();

    public AsyncRelayCommand RefreshAllCommand { get; }

    public AsyncRelayCommand CheckCommand { get; }

    public AsyncRelayCommand RefreshSourceCommand { get; }

    public RelayCommand GoToCatalogCommand { get; }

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
            foreach (var overview in overviews)
            {
                var existing = Sources.FirstOrDefault(s => string.Equals(s.SourceId, overview.Definition.Id, StringComparison.OrdinalIgnoreCase));
                if (existing is not null)
                {
                    existing.Update(overview);
                    continue;
                }

                var card = new SourceCardViewModel(overview);
                card.PropertyChanged += OnCardPropertyChanged;
                Sources.Add(card);
            }
        }
        catch (Exception ex)
        {
            StatusText = "Не удалось получить состояние источников: " + ex.Message;
        }
    }

    private async void OnCardPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SourceCardViewModel.Enabled) || sender is not SourceCardViewModel card)
        {
            return;
        }

        try
        {
            _settings.Current.SourceEnabled[card.SourceId] = card.Enabled;
            await _settings.SaveAsync(_settings.Current);
            StatusText = card.Enabled
                ? $"Источник {card.Name} включён."
                : $"Источник {card.Name} отключён и не будет участвовать в обновлении каталога.";
        }
        catch (Exception ex)
        {
            StatusText = "Не удалось сохранить настройку источника: " + ex.Message;
        }
    }

    private async Task CheckAsync(SourceCardViewModel? card)
    {
        if (card is null)
        {
            return;
        }

        card.IsBusy = true;
        StatusText = $"Проверка источника {card.Name}…";
        try
        {
            var result = await _catalog.CheckSourceAsync(card.SourceId);
            StatusText = $"{card.Name}: {SourceHealthText.Describe(result.Health)}. {result.Message}";
            await ReloadAsync();
        }
        catch (Exception ex)
        {
            StatusText = $"Ошибка проверки {card.Name}: {ex.Message}";
        }
        finally
        {
            card.IsBusy = false;
        }
    }

    private async Task RefreshSourceAsync(SourceCardViewModel? card)
    {
        if (card is null)
        {
            return;
        }

        card.IsBusy = true;
        StatusText = $"Обновление источника {card.Name}…";
        try
        {
            // A copy of the settings with only this source enabled updates exactly one site.
            var all = _settings.Current;
            var single = new AppSettings
            {
                GamePath = all.GamePath,
                CatalogPagesPerSource = all.CatalogPagesPerSource,
                SourceEnabled = new Dictionary<string, bool>(all.SourceEnabled, StringComparer.OrdinalIgnoreCase)
            };
            single.SourceEnabled[card.SourceId] = true;
            foreach (var other in Sources)
            {
                single.SourceEnabled[other.SourceId] = false;
            }

            var summary = await _catalog.RefreshAsync(single);
            var result = summary.Results.FirstOrDefault(r => string.Equals(r.SourceId, card.SourceId, StringComparison.OrdinalIgnoreCase));
            StatusText = result is null
                ? $"{card.Name}: нет адаптера для обновления."
                : result.Success
                    ? $"{card.Name}: загружено материалов — {result.Items.Count}."
                    : $"{card.Name}: {result.Message}";

            await _shell.NotifyDataChangedAsync();
        }
        catch (Exception ex)
        {
            StatusText = $"Ошибка обновления {card.Name}: {ex.Message}";
        }
        finally
        {
            card.IsBusy = false;
        }
    }
}
