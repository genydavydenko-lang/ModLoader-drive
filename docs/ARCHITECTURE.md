# Архитектура ModLoader.drive

Документ описывает устройство V0.0.1 и правила, по которым проект расширяется без переписывания каталога.

## 1. Слои и зависимости

```
ModLoader.UI (WPF, net8.0-windows)
   │  использует все модули ниже
   ├── ModLoader.Catalog      объединение источников, кэш, поиск/фильтр/сортировка
   ├── ModLoader.Settings     настройки поверх SQLite
   ├── ModLoader.Browser      открытие URL в браузере
   ├── ModLoader.GameDetection поиск BeamNG.drive
   ├── ModLoader.Database     SQLite-схема и репозитории
   ├── ModLoader.Sources      адаптеры сайтов и парсеры (AngleSharp)
   └── ModLoader.Core         модели и контракты, без внешних зависимостей
```

Правила зависимостей:

- `ModLoader.Core` не ссылается ни на один другой проект.
- `ModLoader.Sources` и `ModLoader.Catalog` работают только с контрактами из `Core`.
- `ModLoader.UI` не содержит парсинга HTML и SQL: только представление, view models и сервисы интерфейса (кэш картинок, выбор папки).
- Будущие модули (загрузчик, установщик, менеджер архивов, коллекции) добавляются как новые проекты, которые ссылаются на `Core` и `Database`, и подключаются в `App.xaml.cs` композиционном корне.

## 2. Контракт источника

```csharp
public interface IModSource
{
    SourceDefinition Definition { get; }
    Task<SourceCheckResult> CheckAsync(CancellationToken ct = default);
    Task<SourceFetchResult> FetchCatalogAsync(int page, CancellationToken ct = default);
    Task<ModItem> EnrichAsync(ModItem item, CancellationToken ct = default);
}
```

- `FetchCatalogAsync` возвращает страницу каталога: список `ModItem`, флаг `HasNextPage`, статус (`Ok`, `Degraded`, `Blocked`, `Error`) и сообщение.
- `CheckAsync` проверяет доступность, фактически загружая первую страницу.
- `EnrichAsync` открывает страницу мода и дополняет `ModItem` автором и прямой ссылкой на скачивание (`DownloadUrl`). Если страницу прочитать не удалось, возвращается исходный элемент — каталог остаётся рабочим.
- Адаптеры реализуют `SourceAdapterBase`: базовый класс выполняет HTTP-запрос, классифицирует ошибки (сеть, тайм-аут, HTTP-код, блокировка/капча), обрабатывает отмену и не даёт исключению выйти наружу из `FetchCatalogAsync`/`EnrichAsync`.

### Идентичность модификации

`ModItem` определяется парой `(SourceId, ExternalId)` (свойство `Key`). Одинаковые названия с разных сайтов — это разные модификации; автоматического удаления «дублей» по названию нет.

### Добавление нового источника

1. В `config/sources.json` добавить запись с `id`, `name`, `baseUrl`, `catalogUrl`, `enabled`.
2. В `src/ModLoader.Sources/Parsing/` создать парсер: статические методы `ParseCatalog(html, pageUri, fetchedAt)` и `ParseDetails(html)`, при необходимости `BuildPageUrl(firstPageUri, page)`.
3. В `src/ModLoader.Sources/Adapters/` создать адаптер, унаследованный от `SourceAdapterBase`.
4. Зарегистрировать `id` в `SourceAdapterFactory`.
5. Добавить фикстуру страницы в `tests/ModLoader.Tests/Fixtures/` и тесты парсера.

Каталог, интерфейс и база данных при этом не меняются.

## 3. Разбор сайтов (V0.0.1)

| Источник | Каталог | Детали | Пагинация |
|---|---|---|---|
| ModsGaming | `div[id^=entryID]`, `a.vidmattit`, `td[data-src]`, `.vidmatmes`, `#det-03` | `a.filedowl-a` (ссылка), `Автор мода: …` | `/load/beamng_drive/35-{page}` |
| STMods | `article.mod-card`, `h3 a b`, `.card-media img`, `.card-description`, `.card-byline a`, `.card-stats` | `a[href^='/download_file.php']`, `a[href^='/author/']` | `?page={page}` |
| VGTimes | `div.one_file_full`, `a.file_title`, `.description`, `.author`, `.downloads`, `.category` | `a[data-href*='op=showfile']:not(.vgtmods)` | `/page/{page}/` |
| ModLand | эвристика по ссылкам `/beamng.drive-mods/{id}-{slug}.html` | `a[href*='download']` | `?page={page}` |

**ModLand.** Сайт отвечает на запросы из среды сборки страницей «Sorry, access to this page was blocked by Cloudflare firewall» (HTTP 403). `BlockDetection` распознаёт такие ответы, и адаптер возвращает статус `Blocked` без попыток обхода. Селекторы ModLand основаны на общей эвристике и не проверены на живой разметке — их нужно уточнить, когда страница сайта будет доступна (например, с домашней сети). Тест `ModLandTests` покрывает распознавание блокировки и эвристику на синтетической разметке.

## 4. Каталог

`CatalogService`:

- `RefreshAsync(settings, progress, ct)` — для каждого включённого источника запускает отдельную задачу: загружает до `CatalogPagesPerSource` страниц, останавливается при `HasNextPage = false` или ошибке, дедуплицирует элементы по `Key`, заменяет кэш источника одной транзакцией, сохраняет состояние источника. Результат каждого источника приходит в `IProgress<SourceRefreshProgress>`.
- Отмена: `CancellationToken` пробрасывается в HTTP-запросы; `OperationCanceledException` выходит из `RefreshAsync`.
- `QueryAsync(query)` — читает кэш, применяет поиск (название, автор, описание), фильтр по источнику и сортировку (`TitleAscending`, `TitleDescending`, `Source`, `DownloadsDescending`, `RecentlyFetched`).
- `CheckSourceAsync(id)` — проверка одного источника с сохранением статуса.
- `EnrichAsync(item)` — дополняет элемент и сохраняет изменения в кэш.
- `GetSourcesAsync(settings)` — состояние источников для страниц «Главная» и «Источники».

## 5. База данных (SQLite)

Файл: `%LOCALAPPDATA%\ModLoader.drive\modloader.db`, режим WAL. Записи сериализуются семафором `ModLoaderDatabase.WriteLock`.

| Таблица | Назначение |
|---|---|
| `schema_info` | версия схемы (сейчас 1) |
| `settings` | пары ключ/значение; `app.settings` — JSON `AppSettings` |
| `mods` | кэш каталога, первичный ключ `(source_id, external_id)` |
| `source_state` | последний статус источника: `health`, `message`, `last_checked_at`, `item_count` |
| `downloads` | история нажатий «Скачать»: мод, URL, время |

Даты хранятся строками ISO 8601 (`"O"`) в UTC.

## 6. Определение игры

`BeamNgGameDetector`:

1. Сохранённый путь из настроек (`Сохранённый путь`).
2. На Windows: пути Steam из реестра (`HKCU\Software\Valve\Steam\SteamPath`, `HKLM\SOFTWARE\WOW6432Node\Valve\Steam\InstallPath`) и стандартные `C:\Program Files (x86)\Steam`, `C:\Program Files\Steam`.
3. Для каждого корня Steam: `steamapps\common\BeamNG.drive` и все библиотеки из `steamapps\libraryfolders.vdf` (парсер `SteamLibraryParser`, поддерживает новый и старый формат файла).

Проверка папки (`Validate`): наличие `BeamNG.drive.exe` или структуры `content\vehicles` / `content\levels`. Ручной выбор — через диалог папки в настройках. Результат сохраняется в `settings`.

## 7. Браузер и переходы к скачиванию

`SystemBrowserLauncher` открывает URL через `Process.Start` с `UseShellExecute = true` — это отдельный процесс браузера, интерфейс приложения не блокируется.

- «Открыть» → `ModItem.Url`.
- «Скачать» → если `DownloadUrl` неизвестен, вызывается `EnrichAsync` (тайм-аут 12 с); затем открывается `EffectiveDownloadUrl` = `DownloadUrl ?? Url`. Переход пишется в таблицу `downloads`.

Playwright в V0.0.1 не используется: все четыре источника отдают серверный HTML. Его можно добавить позже как отдельный адаптер для сайтов, которым нужен браузер.

## 8. Интерфейс

- WPF, тёмная тема в `src/ModLoader.UI/Themes/DarkTheme.xaml` (палитра, стили кнопок, полей, списков, выпадающих списков, полосы прокрутки).
- `MainWindow` — боковая навигация (`ListBox` по `MainViewModel.Sections`) и `ContentControl` с текущей страницей.
- Страницы: `HomePage`, `CatalogPage`, `SourcesPage`, `DownloadsPage`, `InstalledModsPage`, `SettingsPage`. Связь view model → view задана `DataTemplate` в `Themes/ViewMappings.xaml`.
- View models наследуют `ObservableObject`; команды — `RelayCommand` / `AsyncRelayCommand` (повторный запуск во время выполнения игнорируется).
- Изображения-превью загружаются асинхронно сервисом `ImageCacheService`: дисковый кэш, ограничение 4 одновременных загрузок, тайм-аут 15 с, проверка типа содержимого, ограничение размера 8 МБ. WebP (используется VGTimes) конвертируется в PNG через SkiaSharp, так как WPF не умеет читать WebP напрямую.
- Композиционный корень — `App.xaml.cs`: пути, БД, репозитории, настройки, адаптеры, сервисы, `MainViewModel`.

## 9. Задел на следующие версии

- Загрузчик (V0.0.2): `DownloadRecord` и `IDownloadRepository` уже отделяют историю от UI; загрузчику нужен новый сервис, который наполняет таблицу `downloads` файлами и прогрессом.
- Установщик и менеджер модов (V0.0.3–V0.0.4): `IModSource.EnrichAsync` и `ModItem.DownloadUrl` дают точке входа данные о моде; путь к игре уже определяется и хранится.
- Коллекции (V0.0.5): новая таблица в `ModLoader.Database` + сервис; каталог не меняется.
- Расширение источников: `config/sources.json` + адаптер + регистрация в `SourceAdapterFactory`.

## 10. Изменения V0.0.2

Новые модули:

- `ModLoader.Automation`: `DownloadPageAnalyzer` (чистый анализ HTML/URL: тип страницы, кнопки, таймеры, CAPTCHA/Cloudflare, реклама), `DownloadAutomationEngine` (конечный автомат поверх `IDownloadPageDriver`), `PlaywrightDownloadDriver` (реальный браузер, каналы msedge/chrome/Chromium), `HttpDownloadResolver` (запасной HTTP-режим). Зависит только от `Core` и AngleSharp/Playwright.
- `ModLoader.Downloads`: `DownloadManager` — очередь с динамическим лимитом параллельности, разрешение ссылки через `DownloadResolver`, потоковая загрузка в папку `mods`, прогресс/скорость/ETA, пауза с HTTP Range, отмена, повтор, защита от HTML вместо файла, уникальные имена при существующих файлах. Зависит от `Core` и `Automation` (анализатор типов ответа).

Изменения существующих модулей:

- `Core`: `BeamNgPaths`, `ModsFolderCheck`, `IBeamNgPathResolver`, `IUserPromptService`, `DownloadRequest/Resolution/Progress`, `SourceDiagnosticReport`, `ModDetails`, теги/галерея в `ModItem`, `SearchNormalizer`/`SmartMatcher`, новые поля `AppSettings` (`ModsPath`, `MaxParallelDownloads`), `SourceState.LoadedPages/HasMorePages`, `ICatalogRepository.UpsertManyAsync`, `IModSource.SearchAsync/GetDownloadInfo`.
- `GameDetection`: `BeamNgPathResolver` — чтение `%LOCALAPPDATA%\BeamNG\BeamNG.drive.ini` (`userFolder`), относительные пути от папки INI, стандартный путь, ручной override, создание и проверка `mods`.
- `Sources`: диагностика (`SourceDiagnosticsService`), классификация ошибок (`DiagnosticErrorKind`), расширенные `ParseDetails` (описание, категория, дата, теги, галерея), очистка cookies по домену (`SourceHttpClientFactory.ClearCookiesForDomain`), поиск по первой странице через `SmartMatcher`.
- `Catalog`: `LoadNextPagesAsync` (инкрементальная пагинация, upsert, сохранение курсора в `source_state`), `SearchAsync` (параллельный поиск по источникам + ранжирование кэша), `QueryAsync` использует `SmartMatcher`.
- `Database`: схема версии 2, миграция колонок `mods.tags_json`, `mods.gallery_json`, `source_state.loaded_pages`, `source_state.has_more`.
- `Browser`: `OpenNewWindow` — поиск браузера по умолчанию в реестре и запуск с `--new-window` / `-new-window`.
- `UI`: `ModDetailsPage` (метаданные, галерея, встроенный WebView2), `ModWebViewWindow`, `DownloadCoordinator` (связка UI ↔ автоматизация ↔ менеджер загрузок ↔ внешнее окно), живые загрузки на странице «Загрузки», диагностика и действия на странице «Источники», настройки папки модов, виртуализированный каталог с подгрузкой при прокрутке.
