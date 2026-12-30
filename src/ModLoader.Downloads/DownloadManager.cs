using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using ModLoader.Automation;
using ModLoader.Core.Abstractions;
using ModLoader.Core.Models;

namespace ModLoader.Downloads;

/// <summary>Result of resolving the download page through the browser automation (or HTTP fallback).</summary>
public sealed record DownloadResolveResult
{
    public bool Success { get; init; }
    public DownloadResolution? Resolution { get; init; }
    public DownloadStatus FinalStatus { get; init; } = DownloadStatus.Failed;
    public string Message { get; init; } = string.Empty;
    public DiagnosticErrorKind ErrorKind { get; init; }
}

/// <summary>Resolves the final file URL, cookies and headers for a download request.</summary>
public delegate Task<DownloadResolveResult> DownloadResolver(
    DownloadRequest request,
    SourceDownloadInfo info,
    IProgress<DownloadAutomationStatus>? progress,
    CancellationToken cancellationToken);

/// <summary>Raised when the server returns an HTML page instead of a file.</summary>
public sealed class HtmlInsteadOfFileException : Exception
{
    public HtmlInsteadOfFileException(string url, string message) : base(message) => Url = url;
    public string Url { get; }
}

/// <summary>
/// Real download manager: queue with a concurrency limit, browser-page resolution,
/// streaming download into the BeamNG mods folder with progress, speed, ETA,
/// pause/resume with HTTP Range, cancel, retry, HTML-instead-of-file protection
/// and safe handling of existing files.
/// </summary>
public sealed class DownloadManager : IAsyncDisposable
{
    public const string DefaultUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36";

    private sealed class Job
    {
        public required Guid Id { get; init; }
        public required DownloadRequest Request { get; init; }
        public required SourceDownloadInfo Info { get; init; }
        public CancellationTokenSource? Cts { get; set; }
        public DownloadStatus Status { get; set; } = DownloadStatus.Queued;
        public string? FileName { get; set; }
        public string? FilePath { get; set; }
        public long BytesReceived { get; set; }
        public long TotalBytes { get; set; }
        public double BytesPerSecond { get; set; }
        public string? Message { get; set; }
        public string? ErrorMessage { get; set; }
        public string? ResolvedUrl { get; set; }
        public bool ExistingFileKept { get; set; }
        public int Attempt { get; set; }
        public bool PauseRequested { get; set; }
        public bool Running { get; set; }
        public DownloadResolution? LastResolution { get; set; }
        public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    }

    private readonly Func<string> _modsFolderProvider;
    private DownloadResolver? _resolver;
    private readonly object _sync = new();
    private readonly Dictionary<Guid, Job> _jobs = new();
    private readonly List<Guid> _order = new();
    private readonly Queue<Job> _queue = new();
    private int _maxConcurrency;
    private int _active;
    private bool _disposed;

    public DownloadManager(Func<string> modsFolderProvider, DownloadResolver? resolver, int maxConcurrency = AppSettings.DefaultMaxParallelDownloads)
    {
        _modsFolderProvider = modsFolderProvider;
        _resolver = resolver;
        _maxConcurrency = Math.Clamp(maxConcurrency, 1, AppSettings.MaxParallelDownloadsLimit);
    }

    /// <summary>Raised on every job state change. May be raised from a background thread.</summary>
    public event Action<DownloadProgress>? JobChanged;

    /// <summary>Sets the page-processing resolver after construction (breaks the manager/coordinator cycle).</summary>
    public void SetResolver(DownloadResolver? resolver)
    {
        _resolver = resolver;
    }

    public int MaxConcurrency
    {
        get { lock (_sync) return _maxConcurrency; }
    }

    public void SetMaxConcurrency(int value)
    {
        lock (_sync)
        {
            _maxConcurrency = Math.Clamp(value, 1, AppSettings.MaxParallelDownloadsLimit);
            StartQueuedLocked();
        }
    }

    public IReadOnlyList<DownloadProgress> GetJobs()
    {
        lock (_sync)
        {
            return _order.Select(id => SnapshotLocked(_jobs[id])).ToList();
        }
    }

    /// <summary>Adds a job to the queue. Returns the initial snapshot.</summary>
    public DownloadProgress Enqueue(DownloadRequest request, SourceDownloadInfo info)
    {
        var job = new Job
        {
            Id = Guid.NewGuid(),
            Request = request,
            Info = info,
            FileName = info.FileNameHint,
            Message = "В очереди"
        };

        DownloadProgress snapshot;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _jobs[job.Id] = job;
            _order.Add(job.Id);
            _queue.Enqueue(job);
            snapshot = SnapshotLocked(job);
            StartQueuedLocked();
        }

        JobChanged?.Invoke(snapshot);
        return snapshot;
    }

    public void Cancel(Guid id)
    {
        DownloadProgress? snapshot = null;
        lock (_sync)
        {
            if (!_jobs.TryGetValue(id, out var job))
            {
                return;
            }

            if (job.Status is DownloadStatus.Completed or DownloadStatus.Canceled)
            {
                return;
            }

            job.PauseRequested = false;
            if (!job.Running)
            {
                // Still waiting in the queue: remove it from the queue.
                job.Status = DownloadStatus.Canceled;
                job.Message = "Загрузка отменена";
                job.ErrorMessage = null;
                job.UpdatedAt = DateTimeOffset.UtcNow;
                snapshot = SnapshotLocked(job);
            }
            else
            {
                job.Message = "Отмена…";
                job.UpdatedAt = DateTimeOffset.UtcNow;
                snapshot = SnapshotLocked(job);
                job.Cts?.Cancel();
            }
        }

        if (snapshot is not null)
        {
            JobChanged?.Invoke(snapshot);
        }
    }

    public void Pause(Guid id)
    {
        DownloadProgress? snapshot = null;
        lock (_sync)
        {
            if (!_jobs.TryGetValue(id, out var job) || !job.Running || job.Status != DownloadStatus.Downloading)
            {
                return;
            }

            job.PauseRequested = true;
            job.Message = "Пауза…";
            job.UpdatedAt = DateTimeOffset.UtcNow;
            snapshot = SnapshotLocked(job);
            job.Cts?.Cancel();
        }

        if (snapshot is not null)
        {
            JobChanged?.Invoke(snapshot);
        }
    }

    public void Resume(Guid id)
    {
        DownloadProgress? snapshot = null;
        lock (_sync)
        {
            if (!_jobs.TryGetValue(id, out var job) || job.Status != DownloadStatus.Paused)
            {
                return;
            }

            job.PauseRequested = false;
            job.Status = DownloadStatus.Queued;
            job.Message = "В очереди";
            job.ErrorMessage = null;
            job.UpdatedAt = DateTimeOffset.UtcNow;
            _queue.Enqueue(job);
            snapshot = SnapshotLocked(job);
            StartQueuedLocked();
        }

        if (snapshot is not null)
        {
            JobChanged?.Invoke(snapshot);
        }
    }

    public void Retry(Guid id)
    {
        DownloadProgress? snapshot = null;
        lock (_sync)
        {
            if (!_jobs.TryGetValue(id, out var job) || job.Running)
            {
                return;
            }

            if (job.Status is DownloadStatus.Completed or DownloadStatus.Downloading or DownloadStatus.Paused or DownloadStatus.Queued)
            {
                return;
            }

            job.PauseRequested = false;
            job.Status = DownloadStatus.Queued;
            job.Message = "Повторная попытка";
            job.ErrorMessage = null;
            job.BytesReceived = 0;
            job.TotalBytes = 0;
            job.BytesPerSecond = 0;
            job.ExistingFileKept = false;
            job.UpdatedAt = DateTimeOffset.UtcNow;
            _queue.Enqueue(job);
            snapshot = SnapshotLocked(job);
            StartQueuedLocked();
        }

        if (snapshot is not null)
        {
            JobChanged?.Invoke(snapshot);
        }
    }

    private void StartQueuedLocked()
    {
        while (_active < _maxConcurrency && _queue.Count > 0)
        {
            var job = _queue.Dequeue();
            if (job.Status != DownloadStatus.Queued)
            {
                continue;
            }

            job.Running = true;
            job.Cts?.Dispose();
            job.Cts = new CancellationTokenSource();
            _active++;
            var token = job.Cts.Token;
            _ = Task.Run(() => RunJobAsync(job, token));
        }
    }

    private async Task RunJobAsync(Job job, CancellationToken cancellationToken)
    {
        try
        {
            await ProcessJobAsync(job, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            HandleCancellation(job);
        }
        catch (Exception ex)
        {
            Update(job, j =>
            {
                if (j.Status is DownloadStatus.Canceled or DownloadStatus.Paused)
                {
                    return;
                }

                j.Status = DownloadStatus.Failed;
                j.ErrorMessage = ex.Message;
                j.Message = "Ошибка загрузки";
                j.BytesPerSecond = 0;
            });
        }
        finally
        {
            lock (_sync)
            {
                job.Running = false;
                _active = Math.Max(0, _active - 1);
                StartQueuedLocked();
            }
        }
    }

    private async Task ProcessJobAsync(Job job, CancellationToken cancellationToken)
    {
        Update(job, j =>
        {
            j.Status = DownloadStatus.ProcessingPage;
            j.Message = "Обработка страницы загрузки…";
            j.ErrorMessage = null;
            j.Attempt = 0;
        });

        var resolution = await ResolveAsync(job, job.Info.StartUrl ?? job.Info.PageUrl, cancellationToken).ConfigureAwait(false);
        if (resolution is null)
        {
            return;
        }

        job.LastResolution = resolution;

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Update(job, j => j.Attempt = attempt);

            try
            {
                await DownloadFileAsync(job, resolution, cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (HtmlInsteadOfFileException ex)
            {
                // An HTML page was returned instead of a ZIP: do not save it, go back to page processing.
                Update(job, j =>
                {
                    j.Status = DownloadStatus.ProcessingPage;
                    j.Message = "Получена HTML-страница вместо файла. Повторная обработка страницы…";
                    j.ErrorMessage = null;
                    j.BytesReceived = 0;
                    j.TotalBytes = 0;
                    j.BytesPerSecond = 0;
                });

                if (attempt >= 2 || _resolver is null)
                {
                    throw;
                }

                var again = await ResolveAsync(job, ex.Url, cancellationToken).ConfigureAwait(false);
                if (again is null)
                {
                    return;
                }

                resolution = again;
                job.LastResolution = again;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }

                if (attempt >= 3)
                {
                    throw new IOException($"Сетевая ошибка после {attempt} попыток: {ex.Message}", ex);
                }

                Update(job, j =>
                {
                    j.Status = DownloadStatus.Downloading;
                    j.Message = $"Разрыв соединения. Повторная попытка {attempt + 1} из 3…";
                    j.ErrorMessage = null;
                });

                await Task.Delay(TimeSpan.FromSeconds(attempt), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task<DownloadResolution?> ResolveAsync(Job job, string? startUrl, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(startUrl))
        {
            Update(job, j =>
            {
                j.Status = DownloadStatus.Failed;
                j.ErrorMessage = "Нет ссылки для скачивания.";
                j.Message = "Ошибка";
            });
            return null;
        }

        // Already a file link: no browser processing needed.
        if (DownloadPageAnalyzer.IsFileUrl(startUrl) || job.Info.IsDirectFile && _resolver is null)
        {
            return new DownloadResolution
            {
                Url = startUrl,
                FileName = job.Info.FileNameHint,
                Referer = job.Info.PageUrl,
                UserAgent = DefaultUserAgent,
                IsDirectFile = true,
                Message = "Прямая ссылка на файл."
            };
        }

        if (_resolver is null)
        {
            return new DownloadResolution
            {
                Url = startUrl,
                FileName = job.Info.FileNameHint,
                Referer = job.Info.PageUrl,
                UserAgent = DefaultUserAgent,
                Message = "Автоматическая обработка страницы недоступна, скачивание по исходной ссылке."
            };
        }

        var progress = new Progress<DownloadAutomationStatus>(status =>
        {
            Update(job, j =>
            {
                switch (status.Status)
                {
                    case DownloadStatus.ProcessingPage:
                        j.Status = DownloadStatus.ProcessingPage;
                        j.Message = status.Message ?? "Обработка страницы загрузки…";
                        break;
                    case DownloadStatus.WaitingTimer:
                        j.Status = DownloadStatus.WaitingTimer;
                        j.Message = status.Message ?? "Ожидание таймера";
                        break;
                    case DownloadStatus.NeedsUserVerification:
                        j.Status = DownloadStatus.NeedsUserVerification;
                        j.Message = status.Message ?? "Требуется проверка пользователя";
                        break;
                    case DownloadStatus.Downloading:
                        j.Status = DownloadStatus.Downloading;
                        j.Message = status.Message;
                        break;
                }
            });
        });

        var result = await _resolver(job.Request, job.Info, progress, cancellationToken).ConfigureAwait(false);
        if (result.Success && result.Resolution is not null)
        {
            return result.Resolution;
        }

        Update(job, j =>
        {
            j.Status = result.FinalStatus is DownloadStatus.NeedsUserVerification or DownloadStatus.WaitingTimer
                ? result.FinalStatus
                : DownloadStatus.Failed;
            j.ErrorMessage = result.Message;
            j.Message = result.FinalStatus == DownloadStatus.NeedsUserVerification
                ? "Требуется проверка пользователя"
                : "Не удалось получить ссылку на файл";
        });
        return null;
    }

    private async Task DownloadFileAsync(Job job, DownloadResolution resolution, CancellationToken cancellationToken)
    {
        var modsFolder = _modsFolderProvider();
        if (string.IsNullOrWhiteSpace(modsFolder))
        {
            throw new InvalidOperationException("Папка модов BeamNG.drive не найдена. Укажите её в настройках.");
        }

        Directory.CreateDirectory(modsFolder);

        using var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 10,
            UseCookies = false,
            ConnectTimeout = TimeSpan.FromSeconds(15),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        };

        using var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        using var request = new HttpRequestMessage(HttpMethod.Get, resolution.Url);

        http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", resolution.UserAgent ?? DefaultUserAgent);
        http.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "*/*");
        if (!string.IsNullOrWhiteSpace(resolution.Referer))
        {
            request.Headers.Referrer = new Uri(resolution.Referer);
        }

        foreach (var cookie in resolution.CookieHeaders.Where(c => !string.IsNullOrWhiteSpace(c)))
        {
            request.Headers.TryAddWithoutValidation("Cookie", cookie);
        }

        foreach (var header in resolution.Headers)
        {
            if (header.Key.Equals("User-Agent", StringComparison.OrdinalIgnoreCase) ||
                header.Key.Equals("Cookie", StringComparison.OrdinalIgnoreCase) ||
                header.Key.Equals("Referer", StringComparison.OrdinalIgnoreCase) ||
                header.Key.Equals("Host", StringComparison.OrdinalIgnoreCase) ||
                header.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            request.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        // Resume support: reuse the .part file of the same destination if one exists.
        var provisionalName = resolution.FileName ?? job.FileName ?? SanitizeName(job.Request.Title) + ".zip";
        var provisionalPath = Path.Combine(modsFolder, SanitizeName(provisionalName));
        var partPath = provisionalPath + ".part";
        long resumeFrom = 0;
        if (File.Exists(partPath))
        {
            resumeFrom = new FileInfo(partPath).Length;
            if (resumeFrom > 0)
            {
                request.Headers.Range = new RangeHeaderValue(resumeFrom, null);
            }
        }
        else
        {
            // A new download attempt starts from zero.
            job.BytesReceived = 0;
        }

        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                TryDelete(partPath);
                throw new IOException("Сервер отклонил продолжение загрузки. Повторная попытка начнётся с нуля.");
            }

            throw new HttpRequestException($"Сайт вернул HTTP {(int)response.StatusCode} при скачивании файла.");
        }

        var contentType = response.Content.Headers.ContentType?.MediaType;
        var disposition = response.Content.Headers.ContentDisposition;
        if (DownloadPageAnalyzer.IsHtmlResponse(contentType))
        {
            throw new HtmlInsteadOfFileException(resolution.Url, "Вместо файла получена HTML-страница. Файл не сохранён.");
        }

        var isPartial = response.StatusCode == HttpStatusCode.PartialContent;
        if (!isPartial && resumeFrom > 0)
        {
            // Server ignored Range: restart from zero.
            resumeFrom = 0;
            TryDelete(partPath);
        }

        var serverFileName = disposition?.FileNameStar ?? disposition?.FileName;
        var fileName = serverFileName ?? resolution.FileName ?? NameFromUrl(response.RequestMessage?.RequestUri?.AbsoluteUri) ?? NameFromUrl(resolution.Url);
        if (string.IsNullOrWhiteSpace(fileName))
        {
            fileName = SanitizeName(job.Request.Title) + ExtensionFromContentType(contentType);
        }

        fileName = SanitizeName(fileName.Trim('"'));
        if (!Path.HasExtension(fileName))
        {
            fileName += ExtensionFromContentType(contentType);
        }

        var desiredPath = Path.Combine(modsFolder, fileName);
        var hasPartial = File.Exists(desiredPath + ".part");
        var existingKept = File.Exists(desiredPath) && !hasPartial;
        var finalPath = existingKept ? UniquePathIfExists(desiredPath) : desiredPath;
        var finalName = Path.GetFileName(finalPath);
        var finalPartPath = finalPath + ".part";
        if (resumeFrom > 0 && !string.Equals(finalPartPath, partPath, StringComparison.OrdinalIgnoreCase))
        {
            // Name changed between attempts: move the existing partial data.
            if (File.Exists(partPath))
            {
                File.Move(partPath, finalPartPath, overwrite: true);
            }
        }

        job.ExistingFileKept = existingKept;
        job.FileName = finalName;
        job.FilePath = finalPath;

        var contentLength = response.Content.Headers.ContentLength;
        long total = 0;
        if (contentLength.HasValue)
        {
            total = isPartial ? resumeFrom + contentLength.Value : contentLength.Value;
        }

        Update(job, j =>
        {
            j.Status = DownloadStatus.Downloading;
            j.Message = "Загрузка…";
            j.BytesReceived = resumeFrom;
            j.TotalBytes = total;
            j.BytesPerSecond = 0;
            j.ErrorMessage = null;
            j.ResolvedUrl = resolution.Url;
            j.FileName = finalName;
            j.FilePath = finalPath;
            j.ExistingFileKept = existingKept;
        });

        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using var target = new FileStream(finalPartPath, resumeFrom > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

        var buffer = new byte[81920];
        long received = resumeFrom;
        var firstRead = true;
        var stopwatch = Stopwatch.StartNew();
        var lastReport = TimeSpan.Zero;
        long lastBytes = resumeFrom;

        while (true)
        {
            var read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            if (firstRead)
            {
                firstRead = false;
                if (LooksLikeHtml(buffer, read))
                {
                    throw new HtmlInsteadOfFileException(resolution.Url, "Вместо файла получена HTML-страница. Файл не сохранён.");
                }
            }

            await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            received += read;
            job.BytesReceived = received;

            var elapsed = stopwatch.Elapsed;
            if (elapsed - lastReport >= TimeSpan.FromMilliseconds(150))
            {
                var deltaTime = Math.Max((elapsed - lastReport).TotalSeconds, 0.001);
                var instantSpeed = (received - lastBytes) / deltaTime;
                job.BytesPerSecond = job.BytesPerSecond <= 0 ? instantSpeed : job.BytesPerSecond * 0.65 + instantSpeed * 0.35;
                lastReport = elapsed;
                lastBytes = received;

                var snapshot = Update(job, j =>
                {
                    j.BytesReceived = received;
                    j.TotalBytes = total;
                    j.BytesPerSecond = job.BytesPerSecond;
                    j.Status = DownloadStatus.Downloading;
                    j.Message = "Загрузка…";
                });
                _ = snapshot;
            }
        }

        await target.FlushAsync(cancellationToken).ConfigureAwait(false);
        await target.DisposeAsync().ConfigureAwait(false);

        if (received == 0)
        {
            TryDelete(finalPartPath);
            throw new IOException("Сервер вернул пустой файл.");
        }

        // The final file name may be taken by a file that appeared during the download.
        if (File.Exists(finalPath))
        {
            finalPath = UniquePathIfExists(finalPath);
            finalName = Path.GetFileName(finalPath);
        }

        File.Move(finalPartPath, finalPath, overwrite: false);

        Update(job, j =>
        {
            j.Status = DownloadStatus.Completed;
            j.Message = "Завершено";
            j.BytesReceived = received;
            j.TotalBytes = total > 0 ? total : received;
            j.BytesPerSecond = 0;
            j.FileName = finalName;
            j.FilePath = finalPath;
            j.ErrorMessage = null;
        });
    }

    private void HandleCancellation(Job job)
    {
        lock (_sync)
        {
            if (job.PauseRequested)
            {
                job.PauseRequested = false;
                job.Status = DownloadStatus.Paused;
                job.Message = "Приостановлено";
                job.ErrorMessage = null;
                job.BytesPerSecond = 0;
                job.UpdatedAt = DateTimeOffset.UtcNow;
            }
            else
            {
                job.Status = DownloadStatus.Canceled;
                job.Message = "Загрузка отменена";
                job.ErrorMessage = null;
                job.BytesPerSecond = 0;
                job.UpdatedAt = DateTimeOffset.UtcNow;
                if (!string.IsNullOrWhiteSpace(job.FilePath))
                {
                    TryDelete(job.FilePath + ".part");
                }

                // Clean partial files that were created before the final name was known.
                if (!string.IsNullOrWhiteSpace(job.FileName))
                {
                    TryDelete(Path.Combine(_modsFolderProvider(), job.FileName + ".part"));
                }
            }
        }

        DownloadProgress snapshot;
        lock (_sync)
        {
            snapshot = SnapshotLocked(job);
        }

        JobChanged?.Invoke(snapshot);
    }

    private DownloadProgress Update(Job job, Action<Job> mutate)
    {
        DownloadProgress snapshot;
        lock (_sync)
        {
            mutate(job);
            job.UpdatedAt = DateTimeOffset.UtcNow;
            snapshot = SnapshotLocked(job);
        }

        JobChanged?.Invoke(snapshot);
        return snapshot;
    }

    private static DownloadProgress SnapshotLocked(Job job)
    {
        TimeSpan? eta = null;
        if (job.Status == DownloadStatus.Downloading && job.TotalBytes > 0 && job.BytesPerSecond > 1)
        {
            var remaining = Math.Max(0, job.TotalBytes - job.BytesReceived);
            eta = TimeSpan.FromSeconds(remaining / job.BytesPerSecond);
        }

        return new DownloadProgress
        {
            Id = job.Id,
            SourceId = job.Request.SourceId,
            ExternalId = job.Request.ExternalId,
            ModTitle = job.Request.Title,
            FileName = job.FileName,
            Status = job.Status,
            BytesReceived = job.BytesReceived,
            TotalBytes = job.TotalBytes,
            BytesPerSecond = job.BytesPerSecond,
            Eta = eta,
            FilePath = job.FilePath,
            Message = job.Message,
            ErrorMessage = job.ErrorMessage,
            ResolvedUrl = job.ResolvedUrl,
            ExistingFileKept = job.ExistingFileKept,
            Attempt = job.Attempt,
            UpdatedAt = job.UpdatedAt
        };
    }

    private static string? NameFromUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return null;
        }

        var name = Path.GetFileName(uri.AbsolutePath);
        return string.IsNullOrWhiteSpace(name) ? null : Uri.UnescapeDataString(name);
    }

    private static string SanitizeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "mod.zip";
        }

        var clean = name.Trim();
        foreach (var ch in Path.GetInvalidFileNameChars())
        {
            clean = clean.Replace(ch, '_');
        }

        clean = clean.Trim('.', ' ');
        if (clean.Length == 0)
        {
            return "mod.zip";
        }

        return clean.Length > 120 ? clean[..120] : clean;
    }

    private static string ExtensionFromContentType(string? contentType)
    {
        var ct = contentType?.ToLowerInvariant() ?? string.Empty;
        if (ct.Contains("zip")) return ".zip";
        if (ct.Contains("rar")) return ".rar";
        if (ct.Contains("7z")) return ".7z";
        return ".zip";
    }

    private static string UniquePathIfExists(string path)
    {
        if (!File.Exists(path))
        {
            return path;
        }

        var directory = Path.GetDirectoryName(path) ?? string.Empty;
        var name = Path.GetFileNameWithoutExtension(path);
        var extension = Path.GetExtension(path);
        for (var i = 1; i < 1000; i++)
        {
            var candidate = Path.Combine(directory, $"{name} ({i}){extension}");
            if (!File.Exists(candidate))
            {
                return candidate;
            }
        }

        return Path.Combine(directory, $"{name} ({Guid.NewGuid():N}){extension}");
    }

    private static bool LooksLikeHtml(byte[] buffer, int count)
    {
        var length = Math.Min(count, 512);
        var text = System.Text.Encoding.UTF8.GetString(buffer, 0, length).TrimStart('\uFEFF', ' ', '\t', '\r', '\n').ToLowerInvariant();
        return text.StartsWith("<!doctype html") || text.StartsWith("<html") || text.StartsWith("<head") ||
               text.StartsWith("<body") || text.StartsWith("<?xml");
    }

    private static void TryDelete(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Best effort cleanup.
        }
    }

    public ValueTask DisposeAsync()
    {
        List<Job> jobs;
        lock (_sync)
        {
            _disposed = true;
            jobs = _jobs.Values.ToList();
            _queue.Clear();
        }

        foreach (var job in jobs)
        {
            try
            {
                job.Cts?.Cancel();
            }
            catch
            {
                // ignored
            }
        }

        return ValueTask.CompletedTask;
    }
}
