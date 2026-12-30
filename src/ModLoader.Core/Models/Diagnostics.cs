using System.Text;
using System.Text.Json;

namespace ModLoader.Core.Models;

/// <summary>Classified source failure used by diagnostics and catalog status.</summary>
public enum DiagnosticErrorKind
{
    None = 0,
    Timeout = 1,
    Dns = 2,
    Tls = 3,
    Http403 = 4,
    Http429 = 5,
    Captcha = 6,
    Cloudflare = 7,
    HtmlChanged = 8,
    ParserError = 9,
    NoResults = 10,
    Network = 11,
    HttpError = 12,
    NotFound = 13,
    Unknown = 14,
    AdPage = 15
}

/// <summary>One check inside a source diagnostic run.</summary>
public sealed record DiagnosticStep
{
    public required string Name { get; init; }
    public bool Passed { get; init; }
    public string Detail { get; init; } = string.Empty;
}

/// <summary>Full diagnostic report of one source.</summary>
public sealed record SourceDiagnosticReport
{
    public required string SourceId { get; init; }
    public required string SourceName { get; init; }
    public string CatalogUrl { get; init; } = string.Empty;
    public bool Success { get; init; }
    public DiagnosticErrorKind ErrorKind { get; init; } = DiagnosticErrorKind.None;
    public string Summary { get; init; } = string.Empty;
    public int? StatusCode { get; init; }
    public long ElapsedMs { get; init; }
    public bool DnsOk { get; init; }
    public bool TlsOk { get; init; }
    public bool HttpOk { get; init; }
    public bool ParserOk { get; init; }
    public bool DownloadPageChecked { get; init; }
    public bool DownloadPageReachable { get; init; }
    public string? DownloadPageUrl { get; init; }
    public int ItemsFound { get; init; }
    public bool HasNextPage { get; init; }
    public IReadOnlyList<DiagnosticStep> Steps { get; init; } = Array.Empty<DiagnosticStep>();
    public DateTimeOffset CheckedAt { get; init; } = DateTimeOffset.UtcNow;

    public string ErrorTitle => ErrorKind switch
    {
        DiagnosticErrorKind.None => "Ошибок нет",
        DiagnosticErrorKind.Timeout => "Тайм-аут",
        DiagnosticErrorKind.Dns => "Ошибка DNS",
        DiagnosticErrorKind.Tls => "Ошибка TLS",
        DiagnosticErrorKind.Http403 => "HTTP 403",
        DiagnosticErrorKind.Http429 => "HTTP 429",
        DiagnosticErrorKind.Captcha => "CAPTCHA",
        DiagnosticErrorKind.Cloudflare => "Cloudflare",
        DiagnosticErrorKind.HtmlChanged => "Изменение HTML-разметки",
        DiagnosticErrorKind.ParserError => "Ошибка парсера",
        DiagnosticErrorKind.NoResults => "Отсутствие результатов",
        DiagnosticErrorKind.Network => "Сетевая ошибка",
        DiagnosticErrorKind.HttpError => "Ошибка HTTP",
        DiagnosticErrorKind.NotFound => "Страница не найдена",
        _ => "Неизвестная ошибка"
    };

    /// <summary>Plain-text report for the clipboard.</summary>
    public string ToText()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"ModLoader.drive — диагностика источника {SourceName} ({SourceId})");
        sb.AppendLine($"Время: {CheckedAt.ToLocalTime():dd.MM.yyyy HH:mm:ss}");
        sb.AppendLine($"Каталог: {CatalogUrl}");
        sb.AppendLine($"Итог: {(Success ? "OK" : "ОШИБКА")} — {ErrorTitle}");
        sb.AppendLine($"Сообщение: {Summary}");
        sb.AppendLine($"HTTP: {(StatusCode?.ToString() ?? "нет")}; время ответа: {ElapsedMs} мс");
        sb.AppendLine($"DNS: {(DnsOk ? "OK" : "ошибка")}; TLS: {(TlsOk ? "OK" : "ошибка")}; HTML-парсер: {(ParserOk ? "OK" : "ошибка")}; найдено модов: {ItemsFound}; есть следующая страница: {(HasNextPage ? "да" : "нет")}");
        if (DownloadPageChecked)
        {
            sb.AppendLine($"Переход к загрузке: {(DownloadPageReachable ? "доступен" : "недоступен")} {(DownloadPageUrl ?? string.Empty)}".Trim());
        }

        foreach (var step in Steps)
        {
            sb.AppendLine($"  [{(step.Passed ? "OK" : "FAIL")}] {step.Name}: {step.Detail}");
        }

        return sb.ToString();
    }

    public string ToJson() => JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
}
