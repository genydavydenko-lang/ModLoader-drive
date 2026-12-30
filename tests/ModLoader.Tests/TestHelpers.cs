using ModLoader.Sources.Http;
using Xunit;

namespace ModLoader.Tests;

internal static class Fixtures
{
    public static string Load(string fileName)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", fileName);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"Фикстура не найдена: {path}", path);
        }

        return File.ReadAllText(path);
    }
}

/// <summary>Returns a canned HTTP response, so adapter error handling can be tested without the network.</summary>
internal sealed class StubHttpHandler : HttpMessageHandler
{
    private readonly int _statusCode;
    private readonly string _body;
    private readonly Exception? _exception;

    public StubHttpHandler(int statusCode, string body)
    {
        _statusCode = statusCode;
        _body = body;
    }

    public StubHttpHandler(Exception exception)
    {
        _exception = exception;
        _statusCode = 0;
        _body = string.Empty;
    }

    public List<Uri> RequestedUris { get; } = new();

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri is not null)
        {
            RequestedUris.Add(request.RequestUri);
        }

        if (_exception is not null)
        {
            throw _exception;
        }

        return Task.FromResult(new HttpResponseMessage((System.Net.HttpStatusCode)_statusCode)
        {
            Content = new StringContent(_body, System.Text.Encoding.UTF8, "text/html")
        });
    }

    public static HttpClient CreateClient(HttpMessageHandler handler) =>
        new(handler) { Timeout = TimeSpan.FromSeconds(30) };
}

/// <summary>An xUnit fact that runs only when MODLOADER_INTEGRATION=1 (it uses the real network).</summary>
public sealed class IntegrationFactAttribute : FactAttribute
{
    public IntegrationFactAttribute()
    {
        if (!string.Equals(Environment.GetEnvironmentVariable("MODLOADER_INTEGRATION"), "1", StringComparison.Ordinal))
        {
            Skip = "Интеграционный тест. Задайте MODLOADER_INTEGRATION=1, чтобы обращаться к реальным сайтам.";
        }
    }
}

/// <summary>Temporary directory that is deleted after the test.</summary>
internal sealed class TempDirectory : IDisposable
{
    public TempDirectory()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "modloader-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch
        {
            // Best effort cleanup.
        }
    }
}
