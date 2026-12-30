using System.IO;
using System.Windows;
using System.Windows.Threading;
using ModLoader.Browser;
using ModLoader.Catalog;
using ModLoader.Database;
using ModLoader.Downloads;
using ModLoader.GameDetection;
using ModLoader.Settings;
using ModLoader.Sources;
using ModLoader.Sources.Diagnostics;
using ModLoader.UI.Services;
using ModLoader.UI.ViewModels;

namespace ModLoader.UI;

public partial class App : Application
{
    private MainViewModel? _mainViewModel;
    private DownloadManager? _downloadManager;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;

        try
        {
            var dataDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ModLoader.drive");
            Directory.CreateDirectory(dataDirectory);

            var databasePath = Path.Combine(dataDirectory, "modloader.db");
            var sourcesConfigPath = Path.Combine(AppContext.BaseDirectory, "config", "sources.json");

            SourceRegistry registry;
            try
            {
                registry = SourceRegistry.FromFile(sourcesConfigPath);
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    "Не удалось прочитать конфигурацию источников.\n\n" + ex.Message + "\n\nФайл: " + sourcesConfigPath,
                    "ModLoader.drive",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                Shutdown(1);
                return;
            }

            var database = new ModLoaderDatabase(databasePath);
            await database.InitializeAsync();

            var catalogRepository = new SqliteCatalogRepository(database);
            var stateRepository = new SqliteSourceStateRepository(database);
            var downloadRepository = new SqliteDownloadRepository(database);
            var settingsService = new SettingsService(new SqliteSettingsRepository(database));
            await settingsService.LoadAsync();

            var adapters = SourceAdapterFactory.CreateAll(registry);
            var catalogService = new CatalogService(registry, adapters, catalogRepository, stateRepository);
            var browserLauncher = new SystemBrowserLauncher();
            var imageCache = new ImageCacheService(Path.Combine(dataDirectory, "cache", "images"));
            var gameDetector = new BeamNgGameDetector(() => settingsService.Current.GamePath);
            var pathResolver = new BeamNgPathResolver();
            var folderPicker = new FolderPickerService();
            var prompts = new UserPromptService();
            var diagnostics = new SourceDiagnosticsService();

            _downloadManager = new DownloadManager(
                () => pathResolver.Resolve(settingsService.Current.ModsPath).ModsFolder,
                resolver: null,
                maxConcurrency: settingsService.Current.MaxParallelDownloads);

            var coordinator = new DownloadCoordinator(
                catalogService,
                settingsService,
                pathResolver,
                prompts,
                browserLauncher,
                downloadRepository,
                registry,
                adapters,
                _downloadManager);

            // DownloadManager resolves page-based downloads through the coordinator (Playwright or HTTP fallback).
            _downloadManager.SetResolver(coordinator.ResolveAsync);

            _mainViewModel = new MainViewModel(
                catalogService,
                settingsService,
                downloadRepository,
                browserLauncher,
                imageCache,
                folderPicker,
                gameDetector,
                registry,
                pathResolver,
                diagnostics,
                coordinator,
                prompts,
                databasePath,
                sourcesConfigPath);

            var window = new MainWindow { DataContext = _mainViewModel };
            MainWindow = window;
            window.Show();

            await _mainViewModel.InitializeAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                "Не удалось запустить приложение.\n\n" + ex,
                "ModLoader.drive",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        try
        {
            if (_downloadManager is not null)
            {
                await _downloadManager.DisposeAsync();
            }
        }
        catch
        {
            // ignored
        }

        base.OnExit(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // Keep the application alive and show the problem instead of closing silently.
        MessageBox.Show(
            "Произошла непредвиденная ошибка.\n\n" + e.Exception.Message,
            "ModLoader.drive",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
        e.Handled = true;
    }
}
