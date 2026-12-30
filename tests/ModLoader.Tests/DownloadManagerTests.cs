using System.Text;
using ModLoader.Automation;
using ModLoader.Core.Abstractions;
using ModLoader.Core.Models;
using ModLoader.Downloads;
using Xunit;

namespace ModLoader.Tests;

public class DownloadManagerTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _modsFolder;

    public DownloadManagerTests()
    {
        _modsFolder = Path.Combine(_temp.Path, "mods");
        Directory.CreateDirectory(_modsFolder);
    }

    public void Dispose() => _temp.Dispose();

    private DownloadRequest Request(string title, string url) =>
        new() { SourceId = "test", ExternalId = "1", Title = title, PageUrl = url, StartUrl = url };

    private static SourceDownloadInfo Info(string url) =>
        new() { SourceId = "test", StartUrl = url, PageUrl = url, FileNameHint = null };

    private static byte[] ZipBytes(int size = 4096)
    {
        var bytes = new byte[size];
        new Random(42).NextBytes(bytes);
        bytes[0] = (byte)'P';
        bytes[1] = (byte)'K';
        return bytes;
    }

    private static async Task<DownloadProgress> WaitForAsync(DownloadManager manager, Guid id, Func<DownloadProgress, bool> predicate, int timeoutMs = 15000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        DownloadProgress? last = null;
        while (DateTime.UtcNow < deadline)
        {
            last = manager.GetJobs().FirstOrDefault(j => j.Id == id);
            if (last is not null && predicate(last))
            {
                return last;
            }

            await Task.Delay(50);
        }

        throw new TimeoutException($"Состояние не достигнуто. Последнее: {last?.Status} / {last?.Message} / {last?.ErrorMessage}");
    }

    [Fact]
    public async Task Download_Zip_CompletesInModsFolder_AndReportsProgress()
    {
        var zip = ZipBytes(200_000);
        await using var server = new TestHttpServer();
        server.Handler = ctx => TestHttpServer.WriteBytesAsync(ctx, zip, fileName: "CoolMod.zip");

        await using var manager = new DownloadManager(() => _modsFolder, null);
        var statuses = new List<DownloadStatus>();
        manager.JobChanged += p => { lock (statuses) statuses.Add(p.Status); };

        var job = manager.Enqueue(Request("Cool Mod", server.BaseUrl + "CoolMod.zip"), Info(server.BaseUrl + "CoolMod.zip"));
        var done = await WaitForAsync(manager, job.Id, p => p.Status is DownloadStatus.Completed or DownloadStatus.Failed);

        Assert.Equal(DownloadStatus.Completed, done.Status);
        Assert.Equal("CoolMod.zip", done.FileName);
        Assert.NotNull(done.FilePath);
        Assert.True(File.Exists(done.FilePath));
        Assert.Equal(zip, await File.ReadAllBytesAsync(done.FilePath!));
        Assert.Equal(zip.Length, done.TotalBytes);
        Assert.Equal(100, done.Percent);
        lock (statuses)
        {
            Assert.Contains(DownloadStatus.ProcessingPage, statuses);
            Assert.Contains(DownloadStatus.Downloading, statuses);
            Assert.Contains(DownloadStatus.Completed, statuses);
        }

        // The ZIP archive is kept as an archive, not unpacked.
        Assert.Empty(Directory.GetDirectories(_modsFolder));
        Assert.Empty(Directory.GetFiles(_modsFolder, "*.part"));
    }

    [Fact]
    public async Task Download_HtmlInsteadOfFile_IsRejected_AndNotSaved()
    {
        await using var server = new TestHttpServer();
        server.Handler = ctx => TestHttpServer.WriteTextAsync(ctx, "<!DOCTYPE html><html><body>Access denied</body></html>", "text/html; charset=utf-8");

        await using var manager = new DownloadManager(() => _modsFolder, null);
        var url = server.BaseUrl + "fake.zip?x=1"; // URL looks like a file, content is HTML
        // Make the manager start from a non-file URL so the URL itself does not look like a file.
        var job = manager.Enqueue(Request("Fake", server.BaseUrl + "page"), Info(server.BaseUrl + "page?file=fake.zip"));
        server.Handler = ctx =>
        {
            if (ctx.Request.Url!.AbsolutePath == "/page")
            {
                ctx.Response.StatusCode = 302;
                ctx.Response.Redirect(server.BaseUrl + "fake.zip");
                return Task.CompletedTask;
            }

            return TestHttpServer.WriteTextAsync(ctx, "<html><body>This is a login page, not a file</body></html>", "text/html");
        };

        var done = await WaitForAsync(manager, job.Id, p => p.Status is DownloadStatus.Completed or DownloadStatus.Failed);

        Assert.Equal(DownloadStatus.Failed, done.Status);
        Assert.DoesNotContain(Directory.GetFiles(_modsFolder), f => f.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(Directory.GetFiles(_modsFolder), f => f.EndsWith(".part", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("HTML", done.ErrorMessage ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        _ = url;
    }

    [Fact]
    public async Task Download_ServerReturnsHtmlWithUnknownContentType_IsDetectedBySniffing()
    {
        await using var server = new TestHttpServer();
        // The content type says "binary", but the body is an HTML page.
        server.Handler = ctx => TestHttpServer.WriteTextAsync(ctx, "<!doctype html><html><body>Oops</body></html>", "application/octet-stream");

        DownloadResolver resolver = (request, info, progress, ct) => Task.FromResult(new DownloadResolveResult
        {
            Success = true,
            Resolution = new DownloadResolution { Url = server.BaseUrl + "start", IsDirectFile = true }
        });
        await using var manager = new DownloadManager(() => _modsFolder, resolver, 1);
        var job = manager.Enqueue(Request("Sniff", server.BaseUrl + "start"), Info(server.BaseUrl + "start"));
        var done = await WaitForAsync(manager, job.Id, p => p.Status is DownloadStatus.Completed or DownloadStatus.Failed, 20000);

        Assert.Equal(DownloadStatus.Failed, done.Status);
        Assert.Contains("HTML", done.ErrorMessage ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Directory.GetFiles(_modsFolder, "*.zip"));
    }

    [Fact]
    public async Task Download_UnknownSize_CompletesWithReceivedSize()
    {
        await using var server = new TestHttpServer();
        server.Handler = async ctx =>
        {
            ctx.Response.ContentType = "application/zip";
            ctx.Response.SendChunked = true;
            var data = ZipBytes(10_000);
            await ctx.Response.OutputStream.WriteAsync(data);
            await ctx.Response.OutputStream.FlushAsync();
        };

        await using var manager = new DownloadManager(() => _modsFolder, null);
        var job = manager.Enqueue(Request("Chunked", server.BaseUrl + "chunk.zip"), Info(server.BaseUrl + "chunk.zip"));
        var done = await WaitForAsync(manager, job.Id, p => p.Status is DownloadStatus.Completed or DownloadStatus.Failed);

        Assert.Equal(DownloadStatus.Completed, done.Status);
        Assert.Equal(10_000, done.BytesReceived);
        Assert.True(File.Exists(done.FilePath));
    }

    [Fact]
    public async Task Download_Cancel_StopsAndRemovesPartialFile()
    {
        await using var server = new TestHttpServer();
        var cancelled = new CancellationTokenSource();
        server.Handler = async ctx =>
        {
            ctx.Response.ContentType = "application/zip";
            ctx.Response.ContentLength64 = 200_000;
            var chunk = ZipBytes(4096);
            try
            {
                for (var i = 0; i < 50; i++)
                {
                    await ctx.Response.OutputStream.WriteAsync(chunk);
                    await ctx.Response.OutputStream.FlushAsync();
                    await Task.Delay(50);
                }
            }
            catch
            {
                // Client closed the connection.
            }
        };

        await using var manager = new DownloadManager(() => _modsFolder, null);
        var url = server.BaseUrl + "slow.zip";
        var job = manager.Enqueue(Request("Slow", url), Info(url));
        await WaitForAsync(manager, job.Id, p => p.Status == DownloadStatus.Downloading && p.BytesReceived > 0);

        manager.Cancel(job.Id);
        var done = await WaitForAsync(manager, job.Id, p => p.Status == DownloadStatus.Canceled);

        Assert.Equal(DownloadStatus.Canceled, done.Status);
        Assert.Empty(Directory.GetFiles(_modsFolder));
    }

    [Fact]
    public async Task Download_PauseAndResume_FinishesFile()
    {
        var data = ZipBytes(60_000);
        await using var server = new TestHttpServer();
        server.Handler = async ctx =>
        {
            // Slow first request so the test can pause in the middle; Range supports resume.
            ctx.Response.ContentType = "application/zip";
            ctx.Response.AddHeader("Accept-Ranges", "bytes");
            var range = ctx.Request.Headers["Range"];
            var offset = 0;
            if (range is not null && range.StartsWith("bytes="))
            {
                int.TryParse(range["bytes=".Length..].Split('-')[0], out offset);
                ctx.Response.StatusCode = 206;
                ctx.Response.AddHeader("Content-Range", $"bytes {offset}-{data.Length - 1}/{data.Length}");
            }

            var slice = data.AsMemory(offset);
            ctx.Response.ContentLength64 = slice.Length;
            try
            {
                for (var written = 0; written < slice.Length; written += 4000)
                {
                    var count = Math.Min(4000, slice.Length - written);
                    await ctx.Response.OutputStream.WriteAsync(slice.Slice(written, count));
                    await ctx.Response.OutputStream.FlushAsync();
                    await Task.Delay(offset == 0 ? 30 : 1);
                }
            }
            catch
            {
                // paused
            }
        };

        await using var manager = new DownloadManager(() => _modsFolder, null);
        var url = server.BaseUrl + "resumable.zip";
        var job = manager.Enqueue(Request("Resumable", url), Info(url));
        var downloading = await WaitForAsync(manager, job.Id, p => p.Status == DownloadStatus.Downloading && p.BytesReceived > 0);
        manager.Pause(job.Id);
        var paused = await WaitForAsync(manager, job.Id, p => p.Status == DownloadStatus.Paused);
        Assert.True(paused.BytesReceived > 0);

        manager.Resume(job.Id);
        var done = await WaitForAsync(manager, job.Id, p => p.Status is DownloadStatus.Completed or DownloadStatus.Failed);
        Assert.Equal(DownloadStatus.Completed, done.Status);
        Assert.Equal(data, await File.ReadAllBytesAsync(done.FilePath!));
        _ = downloading;
    }

    [Fact]
    public async Task Download_NetworkError_RetriesAutomaticallyAndCompletes()
    {
        var data = ZipBytes(20_000);
        var calls = 0;
        await using var server = new TestHttpServer();
        server.Handler = ctx =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                ctx.Response.StatusCode = 500;
                return Task.CompletedTask;
            }

            return TestHttpServer.WriteBytesAsync(ctx, data, fileName: "retry.zip");
        };

        await using var manager = new DownloadManager(() => _modsFolder, null);
        var url = server.BaseUrl + "retry.zip";
        var job = manager.Enqueue(Request("Retry", url), Info(url));
        var done = await WaitForAsync(manager, job.Id, p => p.Status is DownloadStatus.Completed or DownloadStatus.Failed, 20000);

        Assert.Equal(DownloadStatus.Completed, done.Status);
        Assert.True(done.Attempt >= 2);
        Assert.Equal(data, await File.ReadAllBytesAsync(done.FilePath!));
    }

    [Fact]
    public async Task Download_FailedJob_CanBeRetriedManually()
    {
        var data = ZipBytes(15_000);
        var fail = true;
        await using var server = new TestHttpServer();
        server.Handler = ctx =>
        {
            if (fail)
            {
                ctx.Response.StatusCode = 404;
                return Task.CompletedTask;
            }

            return TestHttpServer.WriteBytesAsync(ctx, data, fileName: "manual.zip");
        };

        await using var manager = new DownloadManager(() => _modsFolder, null);
        var url = server.BaseUrl + "manual.zip";
        var job = manager.Enqueue(Request("Manual", url), Info(url));
        var failed = await WaitForAsync(manager, job.Id, p => p.Status is DownloadStatus.Failed or DownloadStatus.Completed, 20000);
        Assert.Equal(DownloadStatus.Failed, failed.Status);

        fail = false;
        manager.Retry(job.Id);
        var done = await WaitForAsync(manager, job.Id, p => p.Status is DownloadStatus.Completed or DownloadStatus.Failed, 20000);
        Assert.Equal(DownloadStatus.Completed, done.Status);
        Assert.True(File.Exists(done.FilePath));
    }

    [Fact]
    public async Task Download_ExistingFile_IsKeptAndNewFileGetsUniqueName()
    {
        var existing = Path.Combine(_modsFolder, "Same.zip");
        await File.WriteAllTextAsync(existing, "old file");
        var data = ZipBytes(5000);

        await using var server = new TestHttpServer();
        server.Handler = ctx => TestHttpServer.WriteBytesAsync(ctx, data, fileName: "Same.zip");

        await using var manager = new DownloadManager(() => _modsFolder, null);
        var url = server.BaseUrl + "Same.zip";
        var job = manager.Enqueue(Request("Same", url), Info(url));
        var done = await WaitForAsync(manager, job.Id, p => p.Status is DownloadStatus.Completed or DownloadStatus.Failed);

        Assert.Equal(DownloadStatus.Completed, done.Status);
        Assert.True(done.ExistingFileKept);
        Assert.Equal("Same (1).zip", done.FileName);
        Assert.Equal("old file", await File.ReadAllTextAsync(existing));
        Assert.Equal(data, await File.ReadAllBytesAsync(done.FilePath!));
    }

    [Fact]
    public async Task Download_ParallelJobs_RespectConcurrencyLimit()
    {
        var data = ZipBytes(8000);
        await using var server = new TestHttpServer();
        server.Handler = async ctx =>
        {
            await Task.Delay(300);
            await TestHttpServer.WriteBytesAsync(ctx, data, fileName: Path.GetFileName(ctx.Request.Url!.AbsolutePath));
        };

        await using var manager = new DownloadManager(() => _modsFolder, null, maxConcurrency: 2);
        var jobs = new List<DownloadProgress>();
        for (var i = 0; i < 5; i++)
        {
            var url = server.BaseUrl + $"mod{i}.zip";
            jobs.Add(manager.Enqueue(Request($"Mod {i}", url), Info(url)));
        }

        foreach (var job in jobs)
        {
            var done = await WaitForAsync(manager, job.Id, p => p.Status is DownloadStatus.Completed or DownloadStatus.Failed, 20000);
            Assert.Equal(DownloadStatus.Completed, done.Status);
        }

        Assert.True(server.MaxConcurrent <= 2, $"Слишком много одновременных запросов: {server.MaxConcurrent}");
        Assert.True(server.MaxConcurrent >= 2, $"Загрузки не шли параллельно: {server.MaxConcurrent}");
        Assert.Equal(5, Directory.GetFiles(_modsFolder, "*.zip").Length);
    }

    [Fact]
    public async Task Download_ThroughIntermediatePage_ResolvesLinkAndDownloads()
    {
        var data = ZipBytes(30_000);
        await using var server = new TestHttpServer();
        server.Handler = ctx =>
        {
            var path = ctx.Request.Url!.AbsolutePath;
            if (path == "/mod-page")
            {
                return TestHttpServer.WriteTextAsync(ctx,
                    """<html><body><h1>Mod</h1><a class="filedowl-a" href="/download/step">Скачать</a></body></html>""");
            }

            if (path == "/download/step")
            {
                return TestHttpServer.WriteTextAsync(ctx,
                    """<html><body><div class="timer">Подождите, осталось 1 сек</div><a id="download-link" href="/files/Final.zip">Скачать файл</a></body></html>""");
            }

            if (path == "/files/Final.zip")
            {
                return TestHttpServer.WriteBytesAsync(ctx, data, fileName: "Final.zip");
            }

            ctx.Response.StatusCode = 404;
            return Task.CompletedTask;
        };

        var httpResolver = new HttpDownloadResolver();
        DownloadResolver resolver = async (request, info, progress, ct) =>
        {
            var outcome = await httpResolver.ResolveAsync(new DownloadAutomationRequest
            {
                SourceId = request.SourceId,
                StartUrl = info.StartUrl ?? request.StartUrl!,
                PageUrl = request.PageUrl
            }, progress, ct);

            return new DownloadResolveResult
            {
                Success = outcome.Success,
                Resolution = outcome.Resolution,
                FinalStatus = outcome.FinalStatus,
                Message = outcome.Message
            };
        };

        await using var manager = new DownloadManager(() => _modsFolder, resolver);
        var pageUrl = server.BaseUrl + "mod-page";
        var job = manager.Enqueue(Request("Intermediate", pageUrl), Info(pageUrl));
        var done = await WaitForAsync(manager, job.Id, p => p.Status is DownloadStatus.Completed or DownloadStatus.Failed, 20000);

        Assert.Equal(DownloadStatus.Completed, done.Status);
        Assert.NotNull(done.ResolvedUrl);
        Assert.EndsWith("Final.zip", done.ResolvedUrl);
        Assert.Equal(data, await File.ReadAllBytesAsync(done.FilePath!));
    }

    [Fact]
    public async Task Download_HtmlResponseAfterResolution_ReProcessesPageOnce()
    {
        var data = ZipBytes(12_000);
        await using var server = new TestHttpServer();
        server.Handler = ctx =>
        {
            var path = ctx.Request.Url!.AbsolutePath;
            if (path == "/page")
            {
                return TestHttpServer.WriteTextAsync(ctx, "<html>page</html>", "application/octet-stream");
            }

            if (path == "/real.zip")
            {
                return TestHttpServer.WriteBytesAsync(ctx, data, fileName: "real.zip");
            }

            ctx.Response.StatusCode = 404;
            return Task.CompletedTask;
        };

        var resolveCalls = 0;
        DownloadResolver resolver = (request, info, progress, ct) =>
        {
            var call = Interlocked.Increment(ref resolveCalls);
            progress?.Report(new DownloadAutomationStatus { Status = DownloadStatus.ProcessingPage, Message = "Шаг" });
            return Task.FromResult(new DownloadResolveResult
            {
                Success = true,
                Resolution = new DownloadResolution
                {
                    Url = call == 1 ? server.BaseUrl + "page" : server.BaseUrl + "real.zip",
                    IsDirectFile = true
                }
            });
        };

        await using var manager = new DownloadManager(() => _modsFolder, resolver);
        var job = manager.Enqueue(Request("Reprocess", server.BaseUrl + "start"), Info(server.BaseUrl + "start?x=1"));
        var done = await WaitForAsync(manager, job.Id, p => p.Status is DownloadStatus.Completed or DownloadStatus.Failed, 20000);

        Assert.Equal(DownloadStatus.Completed, done.Status);
        Assert.Equal(2, resolveCalls);
        Assert.Equal(data, await File.ReadAllBytesAsync(done.FilePath!));
    }
}
