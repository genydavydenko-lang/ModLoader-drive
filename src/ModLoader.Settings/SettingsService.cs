using System.Text.Json;
using ModLoader.Core.Abstractions;
using ModLoader.Core.Models;
using ModLoader.Database;

namespace ModLoader.Settings;

/// <summary>Stores <see cref="AppSettings"/> as one JSON value in the settings table.</summary>
public sealed class SettingsService : ISettingsService
{
    public const string SettingsKey = "app.settings";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true
    };

    private readonly SqliteSettingsRepository _repository;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SettingsService(SqliteSettingsRepository repository)
    {
        _repository = repository;
        Current = new AppSettings();
    }

    public AppSettings Current { get; private set; }

    public async Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var json = await _repository.GetAsync(SettingsKey, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(json))
            {
                Current = new AppSettings();
                return Current;
            }

            AppSettings? parsed;
            try
            {
                parsed = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
            }
            catch (JsonException)
            {
                parsed = null;
            }

            Current = Normalize(parsed ?? new AppSettings());
            return Current;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        var normalized = Normalize(settings);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var json = JsonSerializer.Serialize(normalized, JsonOptions);
            await _repository.SetAsync(SettingsKey, json, cancellationToken).ConfigureAwait(false);
            Current = normalized;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SetGamePathAsync(string? gamePath, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        AppSettings updated;
        try
        {
            updated = Clone(Current);
            updated.GamePath = string.IsNullOrWhiteSpace(gamePath) ? null : gamePath.Trim();
            var json = JsonSerializer.Serialize(Normalize(updated), JsonOptions);
            await _repository.SetAsync(SettingsKey, json, cancellationToken).ConfigureAwait(false);
            Current = Normalize(updated);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static AppSettings Clone(AppSettings source) =>
        new()
        {
            GamePath = source.GamePath,
            ModsPath = source.ModsPath,
            SourceEnabled = new Dictionary<string, bool>(source.SourceEnabled, StringComparer.OrdinalIgnoreCase),
            CatalogPagesPerSource = source.CatalogPagesPerSource,
            MaxParallelDownloads = source.MaxParallelDownloads
        };

    private static AppSettings Normalize(AppSettings settings)
    {
        settings.GamePath = string.IsNullOrWhiteSpace(settings.GamePath) ? null : settings.GamePath.Trim();
        settings.ModsPath = string.IsNullOrWhiteSpace(settings.ModsPath) ? null : settings.ModsPath.Trim();
        settings.SourceEnabled = settings.SourceEnabled is null
            ? new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, bool>(settings.SourceEnabled, StringComparer.OrdinalIgnoreCase);
        settings.CatalogPagesPerSource = Math.Clamp(
            settings.CatalogPagesPerSource <= 0 ? AppSettings.DefaultCatalogPagesPerSource : settings.CatalogPagesPerSource,
            1,
            AppSettings.MaxCatalogPagesPerSource);
        settings.MaxParallelDownloads = Math.Clamp(
            settings.MaxParallelDownloads <= 0 ? AppSettings.DefaultMaxParallelDownloads : settings.MaxParallelDownloads,
            1,
            AppSettings.MaxParallelDownloadsLimit);
        return settings;
    }
}
