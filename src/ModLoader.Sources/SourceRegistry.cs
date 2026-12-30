using System.Text.Json;
using ModLoader.Core.Abstractions;
using ModLoader.Core.Models;

namespace ModLoader.Sources;

/// <summary>Loads source definitions from config/sources.json.</summary>
public sealed class SourceRegistry : ISourceRegistry
{
    private sealed class SourcesFile
    {
        public List<SourceDefinition> Sources { get; set; } = new();
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private readonly List<SourceDefinition> _sources;

    public SourceRegistry(IEnumerable<SourceDefinition> sources)
    {
        _sources = sources.ToList();
    }

    public IReadOnlyList<SourceDefinition> Sources => _sources;

    public SourceDefinition? Find(string sourceId) =>
        _sources.FirstOrDefault(s => string.Equals(s.Id, sourceId, StringComparison.OrdinalIgnoreCase));

    /// <summary>Reads the configuration file. Throws <see cref="InvalidOperationException"/> on bad content.</summary>
    public static SourceRegistry FromFile(string path)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"Файл конфигурации источников не найден: {path}", path);
        }

        var json = File.ReadAllText(path);
        var file = JsonSerializer.Deserialize<SourcesFile>(json, JsonOptions)
                   ?? throw new InvalidOperationException("Файл конфигурации источников пуст.");

        var invalid = file.Sources.FirstOrDefault(s =>
            string.IsNullOrWhiteSpace(s.Id) || string.IsNullOrWhiteSpace(s.Name) || string.IsNullOrWhiteSpace(s.BaseUrl));
        if (invalid is not null)
        {
            throw new InvalidOperationException("У источника должны быть заполнены поля id, name и baseUrl.");
        }

        return new SourceRegistry(file.Sources);
    }
}
