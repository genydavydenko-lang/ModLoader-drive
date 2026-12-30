using ModLoader.Automation;
using ModLoader.Core.Models;
using ModLoader.Sources.Http;
using Xunit;

namespace ModLoader.Tests;

public class DownloadPageAnalyzerTests
{
    [Fact]
    public void Analyze_DetectsCloudflare_AndDoesNotTreatItAsDownloadPage()
    {
        var analysis = DownloadPageAnalyzer.Analyze(
            "<html><head><title>Just a moment...</title></head><body>cf-challenge challenge-platform</body></html>",
            "https://example.test/download/1");

        Assert.Equal(DownloadPageKind.Cloudflare, analysis.Kind);
        Assert.NotNull(analysis.ChallengeReason);
    }

    [Fact]
    public void Analyze_DetectsCaptchaForm()
    {
        var analysis = DownloadPageAnalyzer.Analyze(
            """<html><body><form><div class="g-recaptcha" data-sitekey="x"></div><button>Download</button></form></body></html>""",
            "https://example.test/download/1");

        Assert.Equal(DownloadPageKind.Captcha, analysis.Kind);
        Assert.Contains("CAPTCHA", analysis.ChallengeReason);
    }

    [Fact]
    public void Analyze_DetectsTimerTextAndAttributes()
    {
        var page = DownloadPageAnalyzer.Analyze(
            """<html><body><div data-countdown="15"></div><a href="/download/file.zip">Скачать</a></body></html>""",
            "https://example.test/files/1");

        Assert.Equal(15, page.TimerSeconds);
        Assert.Equal("https://example.test/download/file.zip", page.DirectFileUrl);
    }

    [Fact]
    public void Analyze_ClassifiesModPageIntermediateAndDownloadPage()
    {
        var modPage = DownloadPageAnalyzer.Analyze(
            """<html><body><h1>Mod</h1><a class="filedowl-a" href="/load/0-0-1-5-20">Скачать</a><a href="/comments">Комментарии</a></body></html>""",
            "https://modsgaming.ru/load/beamng_drive/mashiny/mod/38-1-0-5");

        Assert.Equal(DownloadPageKind.ModPage, modPage.Kind);
        Assert.Contains(modPage.Candidates, c => c.Href == "https://modsgaming.ru/load/0-0-1-5-20");
        Assert.DoesNotContain(modPage.Candidates, c => c.IsSkip && c.Priority > 0);

        var intermediate = DownloadPageAnalyzer.Analyze(
            """<html><body><a href="/download/next-step">Продолжить</a></body></html>""",
            "https://stmods.org/beamng_drive/mods/file/");

        Assert.Equal(DownloadPageKind.Intermediate, intermediate.Kind);

        var download = DownloadPageAnalyzer.Analyze(
            """<html><body><a href="/download_file.php?update_id=123">Скачать</a></body></html>""",
            "https://stmods.org/download/123");

        Assert.Equal(DownloadPageKind.DownloadPage, download.Kind);
    }

    [Fact]
    public void Analyze_RecognisesAdPageAndSkipsAdLinks()
    {
        var ad = DownloadPageAnalyzer.Analyze("<html><body>Advertisement</body></html>", "https://adf.ly/12345");
        Assert.Equal(DownloadPageKind.AdPage, ad.Kind);

        var meta = DownloadPageAnalyzer.Analyze(
            """<html><head><meta http-equiv="refresh" content="0; url=https://ouo.io/abc"></head><body></body></html>""",
            "https://example.test/go/1");
        Assert.Equal(DownloadPageKind.AdPage, meta.Kind);

        // An ad link is marked as ad and is not chosen as the download button.
        var page = DownloadPageAnalyzer.Analyze(
            """<html><body><a href="https://adf.ly/xyz" target="_blank">Download</a><a href="/files/real.zip">Скачать</a></body></html>""",
            "https://example.test/mod/1");
        Assert.Contains(page.Candidates, c => c.IsAd);
        Assert.Equal("https://example.test/files/real.zip", page.DirectFileUrl);
    }

    [Fact]
    public void Analyze_FileResponseByContentTypeAndDisposition()
    {
        Assert.Equal(DownloadPageKind.FileResponse, DownloadPageAnalyzer.Analyze("", "https://x.test/get?id=1", contentType: "application/zip").Kind);
        Assert.Equal(DownloadPageKind.FileResponse, DownloadPageAnalyzer.Analyze("", "https://x.test/get?id=1", contentType: "text/html", contentDisposition: "attachment; filename=mod.zip").Kind);
        Assert.Equal(DownloadPageKind.FileResponse, DownloadPageAnalyzer.Analyze("", "https://x.test/files/mod.rar").Kind);
        Assert.True(DownloadPageAnalyzer.IsHtmlResponse("text/html; charset=utf-8"));
        Assert.False(DownloadPageAnalyzer.IsHtmlResponse("application/zip"));
    }

    [Fact]
    public void BlockDetection_ClassifiesErrorKinds()
    {
        Assert.Equal(DiagnosticErrorKind.Cloudflare, BlockDetection.Classify(403, "<html>Just a moment...</html>"));
        Assert.Equal(DiagnosticErrorKind.Captcha, BlockDetection.Classify(200, "<html><div class=\"g-recaptcha\"></div></html>"));
        Assert.Equal(DiagnosticErrorKind.Http403, BlockDetection.Classify(403, "<html>Forbidden</html>"));
        Assert.Equal(DiagnosticErrorKind.Http429, BlockDetection.Classify(429, "<html>Too many requests</html>"));
    }
}

/// <summary>Fake browser driver for testing the automation state machine without a real browser or network.</summary>
internal sealed class FakeDownloadPageDriver : IDownloadPageDriver
{
    private readonly Dictionary<string, string> _pages = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (string Html, string? FileUrl, bool Navigate)> _clicks = new(StringComparer.OrdinalIgnoreCase);
    private string _url = "about:blank";
    private string? _fileUrl;

    public int ManualVerificationCalls { get; private set; }
    public List<TimeSpan> Waits { get; } = new();
    public List<string> Clicked { get; } = new();
    public Func<string, string>? AfterManualVerification { get; set; }
    public bool CancelManualVerification { get; set; }

    public void AddPage(string url, string html)
    {
        _pages[url] = html;
        if (_url == "about:blank") _url = url;
    }

    /// <summary>Defines what happens when a candidate with this text/href is clicked.</summary>
    public void OnClick(string match, string? nextUrl = null, string? fileUrl = null)
    {
        _clicks[match] = (_pages.TryGetValue(nextUrl ?? string.Empty, out var html) ? html : string.Empty, fileUrl, nextUrl is not null);
    }

    public string CurrentUrl => _url;
    public string UserAgent => "FakeBrowser/1.0";
    public string CurrentHtml => _pages.TryGetValue(_url, out var html) ? html : string.Empty;

    public Task NavigateAsync(string url, CancellationToken cancellationToken)
    {
        if (!_pages.ContainsKey(url))
        {
            throw new InvalidOperationException("Нет страницы для " + url);
        }

        _url = url;
        return Task.CompletedTask;
    }

    public Task<string> GetHtmlAsync(CancellationToken cancellationToken) => Task.FromResult(CurrentHtml);

    public Task<string?> GetContentTypeAsync(CancellationToken cancellationToken) => Task.FromResult<string?>(null);

    public Task<string?> GetContentDispositionAsync(CancellationToken cancellationToken) => Task.FromResult<string?>(null);

    public Task ClickAsync(DownloadCandidate candidate, CancellationToken cancellationToken)
    {
        Clicked.Add(candidate.Href ?? candidate.Text);
        var key = candidate.Href ?? candidate.Text;
        if (_clicks.TryGetValue(key, out var action))
        {
            if (action.Navigate && !string.IsNullOrWhiteSpace(candidate.Href))
            {
                _url = candidate.Href!;
            }

            _fileUrl = action.FileUrl;
            return Task.CompletedTask;
        }

        // Default: navigate to the href if a page exists there.
        if (!string.IsNullOrWhiteSpace(candidate.Href) && _pages.ContainsKey(candidate.Href!))
        {
            _url = candidate.Href!;
        }

        return Task.CompletedTask;
    }

    public Task<string?> WaitForFileUrlAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        var url = _fileUrl;
        _fileUrl = null;
        return Task.FromResult(url);
    }

    public Task WaitAsync(TimeSpan duration, Action<int>? onSecondsLeft, CancellationToken cancellationToken)
    {
        Waits.Add(duration);
        onSecondsLeft?.Invoke(0);
        return Task.CompletedTask;
    }

    public Task WaitForManualVerificationAsync(string reason, CancellationToken cancellationToken)
    {
        ManualVerificationCalls++;
        if (CancelManualVerification)
        {
            throw new OperationCanceledException("Пользователь отменил проверку.");
        }

        if (AfterManualVerification is not null)
        {
            var url = _url;
            _pages[url] = AfterManualVerification(_pages[url]);
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<string>> GetCookieHeadersAsync(string url, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<string>>(new[] { "session=abc; sid=1" });

    public Task<IReadOnlyDictionary<string, string>> GetExtraHeadersAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

public class DownloadAutomationEngineTests
{
    private const string Intermediate = """<html><body><a href="https://site.test/download/step2">Скачать</a></body></html>""";
    private const string TimerPage = """<html><body><div>Подождите, осталось 5 сек</div><a href="https://site.test/files/mod.zip">Скачать</a></body></html>""";
    private const string DirectPage = """<html><body><a href="https://site.test/files/Final.zip">Download</a></body></html>""";
    private const string CaptchaPage = """<html><body><div class="g-recaptcha"></div><a href="https://site.test/files/mod.zip">Скачать</a></body></html>""";

    [Fact]
    public async Task Resolve_IntermediatePage_ClicksThroughToDownloadPage()
    {
        await using var driver = new FakeDownloadPageDriver();
        driver.AddPage("https://site.test/mod/1", """<html><body><a href="https://site.test/download/step1">Скачать</a></body></html>""");
        driver.AddPage("https://site.test/download/step1", Intermediate);
        driver.AddPage("https://site.test/download/step2", DirectPage);

        var engine = new DownloadAutomationEngine();
        var outcome = await engine.ResolveAsync(new DownloadAutomationRequest
        {
            SourceId = "stmods",
            StartUrl = "https://site.test/mod/1",
            PageUrl = "https://site.test/mod/1"
        }, driver);

        Assert.True(outcome.Success, outcome.Message);
        Assert.Equal("https://site.test/files/Final.zip", outcome.Resolution!.Url);
        Assert.Equal(new[] { "session=abc; sid=1" }, outcome.Resolution.CookieHeaders);
        Assert.True(driver.Clicked.Count >= 2);
    }

    [Fact]
    public async Task Resolve_Timer_WaitsThenUsesEnabledButton()
    {
        await using var driver = new FakeDownloadPageDriver();
        driver.AddPage("https://site.test/download/timer", TimerPage);

        var engine = new DownloadAutomationEngine();
        var outcome = await engine.ResolveAsync(new DownloadAutomationRequest
        {
            SourceId = "modsgaming",
            StartUrl = "https://site.test/download/timer"
        }, driver);

        Assert.True(outcome.Success, outcome.Message);
        Assert.Contains(TimeSpan.FromSeconds(5), driver.Waits);
        Assert.Equal("https://site.test/files/mod.zip", outcome.Resolution!.Url);
    }

    [Fact]
    public async Task Resolve_Captcha_StopsForManualVerification_AndContinuesAfterUserCheck()
    {
        await using var driver = new FakeDownloadPageDriver();
        driver.AddPage("https://site.test/download/captcha", CaptchaPage);
        driver.AfterManualVerification = _ => DirectPage;

        var statuses = new List<DownloadStatus>();
        var progress = new Progress<DownloadAutomationStatus>(s => { lock (statuses) statuses.Add(s.Status); });
        var engine = new DownloadAutomationEngine();
        var outcome = await engine.ResolveAsync(new DownloadAutomationRequest
        {
            SourceId = "vgtimes",
            StartUrl = "https://site.test/download/captcha"
        }, driver, progress);

        Assert.True(outcome.Success, outcome.Message);
        Assert.Equal(1, driver.ManualVerificationCalls);
        Assert.Equal("https://site.test/files/Final.zip", outcome.Resolution!.Url);
        await Task.Delay(50);
        lock (statuses)
        {
            Assert.Contains(DownloadStatus.NeedsUserVerification, statuses);
        }
    }

    [Fact]
    public async Task Resolve_Captcha_UserCancels_StopsWithFailure()
    {
        await using var driver = new FakeDownloadPageDriver();
        driver.AddPage("https://site.test/download/captcha", CaptchaPage);
        driver.CancelManualVerification = true;

        var engine = new DownloadAutomationEngine();
        var outcome = await engine.ResolveAsync(new DownloadAutomationRequest
        {
            SourceId = "vgtimes",
            StartUrl = "https://site.test/download/captcha"
        }, driver);

        Assert.False(outcome.Success);
        Assert.Equal(DownloadStatus.Failed, outcome.FinalStatus);
        Assert.Contains("отмен", outcome.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Resolve_ClickStartsBrowserDownload_CapturesFileUrl()
    {
        await using var driver = new FakeDownloadPageDriver();
        driver.AddPage("https://site.test/mod/2", """<html><body><button id="dl">Скачать</button></body></html>""");
        driver.OnClick("Скачать", fileUrl: "https://cdn.site.test/files/captured.zip");

        var engine = new DownloadAutomationEngine();
        var outcome = await engine.ResolveAsync(new DownloadAutomationRequest
        {
            SourceId = "modland",
            StartUrl = "https://site.test/mod/2"
        }, driver);

        Assert.True(outcome.Success, outcome.Message);
        Assert.Equal("https://cdn.site.test/files/captured.zip", outcome.Resolution!.Url);
    }

    [Fact]
    public async Task Resolve_NoDownloadButton_FailsWithHtmlChanged()
    {
        await using var driver = new FakeDownloadPageDriver();
        driver.AddPage("https://site.test/mod/empty", "<html><body><p>Nothing here</p></body></html>");

        var engine = new DownloadAutomationEngine();
        var outcome = await engine.ResolveAsync(new DownloadAutomationRequest
        {
            SourceId = "stmods",
            StartUrl = "https://site.test/mod/empty"
        }, driver);

        Assert.False(outcome.Success);
        Assert.Equal(DiagnosticErrorKind.HtmlChanged, outcome.ErrorKind);
        Assert.Equal(DownloadStatus.Failed, outcome.FinalStatus);
    }
}
