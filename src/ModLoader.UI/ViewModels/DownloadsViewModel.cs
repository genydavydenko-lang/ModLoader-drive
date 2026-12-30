using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using ModLoader.Core.Abstractions;
using ModLoader.Core.Models;
using ModLoader.Downloads;
using ModLoader.UI.Infrastructure;
using ModLoader.UI.Services;

namespace ModLoader.UI.ViewModels;

/// <summary>One live download job row.</summary>
public sealed class DownloadJobViewModel : ObservableObject
{
    private DownloadProgress _progress;

    public DownloadJobViewModel(DownloadProgress progress, string sourceName)
    {
        _progress = progress;
        SourceName = sourceName;
    }

    public Guid Id => _progress.Id;

    public string SourceName { get; }

    public DownloadProgress Progress => _progress;

    public string ModTitle => _progress.ModTitle;

    public string FileName => string.IsNullOrWhiteSpace(_progress.FileName) ? "Имя файла ещё не известно" : _progress.FileName!;

    public string SourceAndFile => $"{SourceName} · {FileName}";

    public DownloadStatus Status => _progress.Status;

    public string StatusText => _progress.Status switch
    {
        DownloadStatus.Queued => "Ожидание",
        DownloadStatus.ProcessingPage => "Обработка страницы",
        DownloadStatus.WaitingTimer => "Ожидание таймера",
        DownloadStatus.NeedsUserVerification => "Требуется проверка пользователя",
        DownloadStatus.Downloading => "Загрузка",
        DownloadStatus.Paused => "Приостановлено",
        DownloadStatus.Completed => "Завершено",
        DownloadStatus.Failed => "Ошибка",
        DownloadStatus.Canceled => "Отменено",
        _ => _progress.Status.ToString()
    };

    public string DetailText
    {
        get
        {
            if (_progress.Status == DownloadStatus.Failed && !string.IsNullOrWhiteSpace(_progress.ErrorMessage))
            {
                return _progress.ErrorMessage!;
            }

            if (_progress.Status == DownloadStatus.Completed)
            {
                var note = _progress.ExistingFileKept ? "Существующий файл сохранён, новый файл получил другое имя. " : string.Empty;
                return note + (_progress.FilePath ?? string.Empty);
            }

            if (_progress.Status == DownloadStatus.NeedsUserVerification)
            {
                return string.IsNullOrWhiteSpace(_progress.Message)
                    ? "Пройдите проверку в открытом окне браузера и нажмите «ОК» в диалоге."
                    : _progress.Message!;
            }

            return string.IsNullOrWhiteSpace(_progress.Message) ? string.Empty : _progress.Message!;
        }
    }

    public bool IsIndeterminate => _progress.Status is DownloadStatus.Queued or DownloadStatus.ProcessingPage or DownloadStatus.WaitingTimer or DownloadStatus.NeedsUserVerification;

    public double ProgressPercent => _progress.Percent ?? 0;

    public string PercentText => _progress.Percent is { } p ? $"{p:F0}%" : _progress.TotalBytes == 0 && _progress.Status == DownloadStatus.Downloading ? "размер неизвестен" : string.Empty;

    public string SizeText
    {
        get
        {
            if (_progress.Status is DownloadStatus.Queued or DownloadStatus.ProcessingPage or DownloadStatus.WaitingTimer or DownloadStatus.NeedsUserVerification)
            {
                return string.Empty;
            }

            if (_progress.TotalBytes > 0)
            {
                return $"{FormatBytes(_progress.BytesReceived)} / {FormatBytes(_progress.TotalBytes)}";
            }

            return _progress.BytesReceived > 0 ? $"{FormatBytes(_progress.BytesReceived)} / ?" : string.Empty;
        }
    }

    public string SpeedText => _progress.Status == DownloadStatus.Downloading && _progress.BytesPerSecond > 0
        ? $"{FormatBytes((long)_progress.BytesPerSecond)}/с"
        : string.Empty;

    public string EtaText => _progress.Eta is { } eta
        ? $"осталось {FormatEta(eta)}"
        : string.Empty;

    public string MetaLine
    {
        get
        {
            var parts = new List<string> { StatusText };
            if (!string.IsNullOrWhiteSpace(SizeText)) parts.Add(SizeText);
            if (!string.IsNullOrWhiteSpace(PercentText)) parts.Add(PercentText);
            if (!string.IsNullOrWhiteSpace(SpeedText)) parts.Add(SpeedText);
            if (!string.IsNullOrWhiteSpace(EtaText)) parts.Add(EtaText);
            if (_progress.Attempt > 1) parts.Add($"попытка {_progress.Attempt}");
            return string.Join(" · ", parts);
        }
    }

    public bool CanCancel => _progress.Status is DownloadStatus.Queued or DownloadStatus.ProcessingPage or DownloadStatus.WaitingTimer or DownloadStatus.NeedsUserVerification or DownloadStatus.Downloading or DownloadStatus.Paused;

    public bool CanRetry => _progress.Status is DownloadStatus.Failed or DownloadStatus.Canceled;

    public bool CanPause => _progress.Status == DownloadStatus.Downloading;

    public bool CanResume => _progress.Status == DownloadStatus.Paused;

    public bool CanOpenFolder => _progress.Status == DownloadStatus.Completed && !string.IsNullOrWhiteSpace(_progress.FilePath) && File.Exists(_progress.FilePath);

    public void Update(DownloadProgress progress)
    {
        _progress = progress;
        OnPropertyChanged(nameof(Progress));
        OnPropertyChanged(nameof(ModTitle));
        OnPropertyChanged(nameof(FileName));
        OnPropertyChanged(nameof(SourceAndFile));
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(DetailText));
        OnPropertyChanged(nameof(IsIndeterminate));
        OnPropertyChanged(nameof(ProgressPercent));
        OnPropertyChanged(nameof(PercentText));
        OnPropertyChanged(nameof(SizeText));
        OnPropertyChanged(nameof(SpeedText));
        OnPropertyChanged(nameof(EtaText));
        OnPropertyChanged(nameof(MetaLine));
        OnPropertyChanged(nameof(CanCancel));
        OnPropertyChanged(nameof(CanRetry));
        OnPropertyChanged(nameof(CanPause));
        OnPropertyChanged(nameof(CanResume));
        OnPropertyChanged(nameof(CanOpenFolder));
    }

    public static string FormatBytes(long bytes)
    {
        string[] units = { "Б", "КБ", "МБ", "ГБ" };
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0 ? $"{value:F0} {units[unit]}" : $"{value:F1} {units[unit]}";
    }

    private static string FormatEta(TimeSpan eta)
    {
        if (eta.TotalHours >= 1)
        {
            return $"{(int)eta.TotalHours} ч {eta.Minutes} мин";
        }

        return eta.TotalMinutes >= 1 ? $"{(int)eta.TotalMinutes} мин {eta.Seconds} с" : $"{Math.Max(1, eta.Seconds)} с";
    }
}

/// <summary>Downloads page: live progress of every download job with cancel, retry, pause and open-folder actions.</summary>
public sealed class DownloadsViewModel : ObservableObject, IPageViewModel
{
    private readonly MainViewModel _shell;
    private readonly DownloadManager _manager;
    private readonly ISourceRegistry _registry;
    private readonly IUserPromptService _prompts;
    private string _statusText = string.Empty;

    public DownloadsViewModel(MainViewModel shell, DownloadManager manager, ISourceRegistry registry, IUserPromptService prompts)
    {
        _shell = shell;
        _manager = manager;
        _registry = registry;
        _prompts = prompts;

        _manager.JobChanged += OnJobChanged;
        CancelCommand = new RelayCommand(p => { if (p is DownloadJobViewModel job) _manager.Cancel(job.Id); });
        RetryCommand = new RelayCommand(p => { if (p is DownloadJobViewModel job) _manager.Retry(job.Id); });
        PauseCommand = new RelayCommand(p => { if (p is DownloadJobViewModel job) _manager.Pause(job.Id); });
        ResumeCommand = new RelayCommand(p => { if (p is DownloadJobViewModel job) _manager.Resume(job.Id); });
        OpenFolderCommand = new RelayCommand(OpenFolder);
    }

    public ObservableCollection<DownloadJobViewModel> Jobs { get; } = new();

    public RelayCommand CancelCommand { get; }

    public RelayCommand RetryCommand { get; }

    public RelayCommand PauseCommand { get; }

    public RelayCommand ResumeCommand { get; }

    public RelayCommand OpenFolderCommand { get; }

    public bool HasJobs => Jobs.Count > 0;

    public bool HasNoJobs => Jobs.Count == 0;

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

    public Task ReloadAsync()
    {
        var snapshots = _manager.GetJobs();
        var existing = Jobs.ToDictionary(j => j.Id);
        Jobs.Clear();
        foreach (var snapshot in snapshots.AsEnumerable().Reverse())
        {
            var row = existing.TryGetValue(snapshot.Id, out var known) ? known : new DownloadJobViewModel(snapshot, SourceName(snapshot.SourceId));
            row.Update(snapshot);
            Jobs.Add(row);
        }

        OnPropertyChanged(nameof(HasJobs));
        OnPropertyChanged(nameof(HasNoJobs));
        return Task.CompletedTask;
    }

    private void OnJobChanged(DownloadProgress progress)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null)
        {
            return;
        }

        if (dispatcher.CheckAccess())
        {
            Apply(progress);
        }
        else
        {
            _ = dispatcher.BeginInvoke(() => Apply(progress));
        }
    }

    private void Apply(DownloadProgress progress)
    {
        var row = Jobs.FirstOrDefault(j => j.Id == progress.Id);
        if (row is null)
        {
            row = new DownloadJobViewModel(progress, SourceName(progress.SourceId));
            Jobs.Insert(0, row);
        }
        else
        {
            row.Update(progress);
        }

        OnPropertyChanged(nameof(HasJobs));
        OnPropertyChanged(nameof(HasNoJobs));
    }

    private void OpenFolder(object? parameter)
    {
        if (parameter is not DownloadJobViewModel job)
        {
            return;
        }

        var path = job.Progress.FilePath;
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            if (File.Exists(path))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
            }
            else
            {
                var folder = Path.GetDirectoryName(path);
                if (!string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder))
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
                }
            }
        }
        catch (Exception ex)
        {
            StatusText = "Не удалось открыть папку: " + ex.Message;
        }
    }

    private string SourceName(string sourceId) => _registry.Find(sourceId)?.Name ?? sourceId;
}
