using System.Text;
using System.Text.Json;

namespace PerfMonNext.Core;

public enum AggregateMode
{
    Sum,
    Average,
    WeightedAverage
}

/// <summary>How a counter is combined across the nodes of a cluster.</summary>
public sealed record AggregateSpec(AggregateMode Mode, string? WeightCounter = null, string? WeightInstance = null);

public sealed class TemplateCounter
{
    public required string Object { get; init; }
    public required string Counter { get; init; }
    /// <summary>Instance name, "*" (every instance except _Total), a prefix such as "C*", or "" for single-instance sets.</summary>
    public string Instance { get; init; } = "";
    public double Scale { get; init; } = 1;
    public string? Unit { get; init; }
    /// <summary>Vendor-specific or role-specific counter that many machines do not have. Still skipped when missing; only changes the wording.</summary>
    public bool Optional { get; init; }
    public AggregateSpec? Aggregate { get; init; }
    public string Chart { get; init; } = "";

    public string Display => Object + (Instance.Length == 0 ? "" : "(" + Instance + ")") + "\\" + Counter;
}

public sealed class TemplateChart
{
    public required string Title { get; init; }
    public required IReadOnlyList<TemplateCounter> Counters { get; init; }
}

public sealed class MonitorTemplate
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string Description { get; init; } = "";
    public string Category { get; init; } = "";
    public required IReadOnlyList<TemplateChart> Charts { get; init; }

    public IEnumerable<TemplateCounter> Counters => Charts.SelectMany(chart => chart.Counters);
    public int CounterCount => Charts.Sum(chart => chart.Counters.Count);
}

public sealed class TemplateIndexEntry
{
    public required string Id { get; init; }
    public required string File { get; init; }
    public string Name { get; init; } = "";
    public string Category { get; init; } = "";
}

public sealed class TemplateFormatException : Exception
{
    public TemplateFormatException(string message) : base(message) { }
}

/// <summary>
/// Strict reader for template JSON. Templates are data only: the reader accepts a fixed set of
/// properties and value types and never evaluates anything in the file.
/// </summary>
public static class TemplateSchema
{
    public const int SupportedVersion = 1;
    public const int MaxBytes = 256 * 1024;
    public const int MaxTemplates = 200;
    public const int MaxCharts = 40;
    public const int MaxCountersPerChart = 40;

    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        AllowTrailingCommas = false,
        CommentHandling = JsonCommentHandling.Disallow,
        MaxDepth = 16
    };

    public static IReadOnlyList<TemplateIndexEntry> ParseIndex(string json)
    {
        using var document = Parse(json, "index");
        var root = RequireObject(document.RootElement, "index");
        CheckProperties(root, "index", ["schemaVersion", "templates"]);
        CheckVersion(root, "index");
        if (!root.TryGetProperty("templates", out var list) || list.ValueKind != JsonValueKind.Array)
            throw new TemplateFormatException("index: 'templates' must be an array.");
        if (list.GetArrayLength() > MaxTemplates)
            throw new TemplateFormatException($"index: more than {MaxTemplates} templates.");

        var entries = new List<TemplateIndexEntry>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var i = 0;
        foreach (var item in list.EnumerateArray())
        {
            var where = $"index.templates[{i++}]";
            RequireObject(item, where);
            CheckProperties(item, where, ["id", "file", "name", "description", "category"]);
            var id = RequireId(item, where);
            var file = RequireString(item, "file", where, 120);
            if (!IsSafeFileName(file))
                throw new TemplateFormatException($"{where}: 'file' must be a plain .json file name.");
            if (!ids.Add(id))
                throw new TemplateFormatException($"{where}: duplicate id '{id}'.");
            if (!files.Add(file))
                throw new TemplateFormatException($"{where}: duplicate file '{file}'.");
            entries.Add(new TemplateIndexEntry
            {
                Id = id,
                File = file,
                Name = OptionalString(item, "name", where, 120) ?? id,
                Category = OptionalString(item, "category", where, 60) ?? ""
            });
        }

        return entries;
    }

    public static MonitorTemplate ParseTemplate(string json, string? expectedId = null)
    {
        using var document = Parse(json, "template");
        var root = RequireObject(document.RootElement, "template");
        CheckProperties(root, "template", ["schemaVersion", "id", "name", "description", "category", "charts"]);
        CheckVersion(root, "template");
        var id = RequireId(root, "template");
        if (expectedId is not null && !string.Equals(expectedId, id, StringComparison.OrdinalIgnoreCase))
            throw new TemplateFormatException($"template: id '{id}' does not match the index entry '{expectedId}'.");
        var name = RequireString(root, "name", "template", 120);
        var description = OptionalString(root, "description", "template", 1000) ?? "";
        var category = OptionalString(root, "category", "template", 60) ?? "";
        if (!root.TryGetProperty("charts", out var chartsElement) || chartsElement.ValueKind != JsonValueKind.Array)
            throw new TemplateFormatException("template: 'charts' must be an array.");
        if (chartsElement.GetArrayLength() == 0)
            throw new TemplateFormatException("template: 'charts' is empty.");
        if (chartsElement.GetArrayLength() > MaxCharts)
            throw new TemplateFormatException($"template: more than {MaxCharts} charts.");

        var charts = new List<TemplateChart>();
        var titles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var c = 0;
        foreach (var chartElement in chartsElement.EnumerateArray())
        {
            var where = $"charts[{c++}]";
            RequireObject(chartElement, where);
            CheckProperties(chartElement, where, ["title", "counters"]);
            var title = RequireString(chartElement, "title", where, 120);
            if (!titles.Add(title))
                throw new TemplateFormatException($"{where}: duplicate chart title '{title}'.");
            if (!chartElement.TryGetProperty("counters", out var countersElement) || countersElement.ValueKind != JsonValueKind.Array)
                throw new TemplateFormatException($"{where}: 'counters' must be an array.");
            if (countersElement.GetArrayLength() == 0)
                throw new TemplateFormatException($"{where}: 'counters' is empty.");
            if (countersElement.GetArrayLength() > MaxCountersPerChart)
                throw new TemplateFormatException($"{where}: more than {MaxCountersPerChart} counters.");

            var counters = new List<TemplateCounter>();
            var k = 0;
            foreach (var counterElement in countersElement.EnumerateArray())
            {
                var counterWhere = $"{where}.counters[{k++}]";
                counters.Add(ParseCounter(counterElement, counterWhere, title));
            }

            charts.Add(new TemplateChart { Title = title, Counters = counters });
        }

        return new MonitorTemplate
        {
            Id = id,
            Name = name,
            Description = description,
            Category = category,
            Charts = charts
        };
    }

    private static TemplateCounter ParseCounter(JsonElement element, string where, string chart)
    {
        RequireObject(element, where);
        CheckProperties(element, where, ["object", "counter", "instance", "scale", "unit", "optional", "aggregate", "weightCounter", "weightInstance"]);
        var obj = RequireString(element, "object", where, 200);
        var counter = RequireString(element, "counter", where, 200);
        CheckName(obj, "object", where);
        CheckName(counter, "counter", where);
        var instance = OptionalString(element, "instance", where, 300) ?? "";
        if (instance.Contains('\\') || instance.Contains('(') || instance.Contains(')'))
            throw new TemplateFormatException($"{where}: 'instance' must not contain '\\', '(' or ')'.");
        if (instance.Contains('*') && !(instance == "*" || (instance.EndsWith('*') && instance.IndexOf('*') == instance.Length - 1)))
            throw new TemplateFormatException($"{where}: '*' is only allowed alone or at the end of an instance prefix.");

        var scale = 1d;
        if (element.TryGetProperty("scale", out var scaleElement))
        {
            if (scaleElement.ValueKind != JsonValueKind.Number || !scaleElement.TryGetDouble(out scale) || !double.IsFinite(scale) || scale == 0)
                throw new TemplateFormatException($"{where}: 'scale' must be a non-zero number.");
        }

        var unit = OptionalString(element, "unit", where, 20);
        var optional = false;
        if (element.TryGetProperty("optional", out var optionalElement))
        {
            if (optionalElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw new TemplateFormatException($"{where}: 'optional' must be true or false.");
            optional = optionalElement.GetBoolean();
        }

        var aggregate = ParseAggregate(element, where);
        return new TemplateCounter
        {
            Object = obj,
            Counter = counter,
            Instance = instance,
            Scale = scale,
            Unit = unit,
            Optional = optional,
            Aggregate = aggregate,
            Chart = chart
        };
    }

    private static AggregateSpec? ParseAggregate(JsonElement element, string where)
    {
        var weightCounter = OptionalString(element, "weightCounter", where, 200);
        var weightInstance = OptionalString(element, "weightInstance", where, 300);
        if (!element.TryGetProperty("aggregate", out var aggregate))
        {
            if (weightCounter is not null || weightInstance is not null)
                throw new TemplateFormatException($"{where}: 'weightCounter' needs an aggregate.");
            return null;
        }

        AggregateMode mode;
        if (aggregate.ValueKind is JsonValueKind.True)
        {
            mode = AggregateMode.Sum;
        }
        else if (aggregate.ValueKind is JsonValueKind.False)
        {
            if (weightCounter is not null || weightInstance is not null)
                throw new TemplateFormatException($"{where}: 'weightCounter' needs an aggregate.");
            return null;
        }
        else if (aggregate.ValueKind == JsonValueKind.String)
        {
            mode = ParseMode(aggregate.GetString()!, where);
        }
        else if (aggregate.ValueKind == JsonValueKind.Object)
        {
            CheckProperties(aggregate, where + ".aggregate", ["mode", "weightCounter", "weightInstance"]);
            mode = ParseMode(RequireString(aggregate, "mode", where + ".aggregate", 30), where);
            weightCounter = OptionalString(aggregate, "weightCounter", where + ".aggregate", 200) ?? weightCounter;
            weightInstance = OptionalString(aggregate, "weightInstance", where + ".aggregate", 300) ?? weightInstance;
        }
        else
        {
            throw new TemplateFormatException($"{where}: 'aggregate' must be true, false, \"sum\", \"average\", \"weightedAverage\", or an object.");
        }

        if (mode == AggregateMode.WeightedAverage && string.IsNullOrWhiteSpace(weightCounter))
            throw new TemplateFormatException($"{where}: weightedAverage needs 'weightCounter'.");
        if (mode != AggregateMode.WeightedAverage && (weightCounter is not null || weightInstance is not null))
            throw new TemplateFormatException($"{where}: 'weightCounter' is only used with weightedAverage.");
        if (weightCounter is not null)
            CheckName(weightCounter, "weightCounter", where);
        return new AggregateSpec(mode, weightCounter, weightInstance);
    }

    private static AggregateMode ParseMode(string text, string where) => text switch
    {
        "sum" => AggregateMode.Sum,
        "average" => AggregateMode.Average,
        "weightedAverage" => AggregateMode.WeightedAverage,
        _ => throw new TemplateFormatException($"{where}: unknown aggregate mode '{text}'.")
    };

    public static bool IsSafeFileName(string file) =>
        file.Length > 5
        && file.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
        && file.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.')
        && !file.Contains("..", StringComparison.Ordinal)
        && !file.StartsWith('.');

    private static JsonDocument Parse(string json, string what)
    {
        if (string.IsNullOrWhiteSpace(json))
            throw new TemplateFormatException($"{what}: empty file.");
        if (Encoding.UTF8.GetByteCount(json) > MaxBytes)
            throw new TemplateFormatException($"{what}: larger than {MaxBytes / 1024} KB.");
        try
        {
            return JsonDocument.Parse(json.TrimStart('\uFEFF'), DocumentOptions);
        }
        catch (JsonException ex)
        {
            throw new TemplateFormatException($"{what}: not valid JSON. " + ex.Message);
        }
    }

    private static JsonElement RequireObject(JsonElement element, string where)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw new TemplateFormatException($"{where}: must be a JSON object.");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (!seen.Add(property.Name))
                throw new TemplateFormatException($"{where}: duplicate property '{property.Name}'.");
        }

        return element;
    }

    private static void CheckProperties(JsonElement element, string where, string[] allowed)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (!allowed.Contains(property.Name, StringComparer.Ordinal))
                throw new TemplateFormatException($"{where}: unknown property '{property.Name}'.");
        }
    }

    private static void CheckVersion(JsonElement root, string where)
    {
        if (!root.TryGetProperty("schemaVersion", out var version) || version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var value))
            throw new TemplateFormatException($"{where}: 'schemaVersion' must be a number.");
        if (value != SupportedVersion)
            throw new TemplateFormatException($"{where}: schemaVersion {value} is not supported (expected {SupportedVersion}).");
    }

    private static string RequireId(JsonElement element, string where)
    {
        var id = RequireString(element, "id", where, 80);
        if (!id.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.'))
            throw new TemplateFormatException($"{where}: 'id' may only contain letters, digits, '-', '_' and '.'.");
        return id;
    }

    private static string RequireString(JsonElement element, string name, string where, int maxLength)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
            throw new TemplateFormatException($"{where}: '{name}' must be a string.");
        var text = value.GetString()!.Trim();
        if (text.Length == 0)
            throw new TemplateFormatException($"{where}: '{name}' is empty.");
        if (text.Length > maxLength)
            throw new TemplateFormatException($"{where}: '{name}' is longer than {maxLength} characters.");
        return text;
    }

    private static string? OptionalString(JsonElement element, string name, string where, int maxLength)
    {
        if (!element.TryGetProperty(name, out var value))
            return null;
        if (value.ValueKind != JsonValueKind.String)
            throw new TemplateFormatException($"{where}: '{name}' must be a string.");
        var text = value.GetString()!.Trim();
        if (text.Length > maxLength)
            throw new TemplateFormatException($"{where}: '{name}' is longer than {maxLength} characters.");
        return text;
    }

    private static void CheckName(string text, string name, string where)
    {
        if (text.Contains('\\') || text.Any(char.IsControl))
            throw new TemplateFormatException($"{where}: '{name}' must not contain '\\' or control characters.");
    }
}
