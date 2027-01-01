using System.Text.Json.Serialization;

namespace PerfMonNext.Core;

public enum ChartGrouping
{
    Combined,
    ByMachine,
    ByCounter,
    /// <summary>One chart per template chart, in template order, with cluster totals next to the node series.</summary>
    ByTemplate
}

public enum CredentialMode
{
    Current,
    Alternate
}

public sealed class MachineCredential
{
    public CredentialMode Mode { get; set; } = CredentialMode.Current;
    public string? UserName { get; set; }
}

public sealed class MachineTarget
{
    public string Id { get; set; } = Ids.New("m");
    public string Host { get; set; } = ".";
    public string DisplayName { get; set; } = "Local";
    /// <summary>Failover cluster the machine was added from, if any. Only used as a label.</summary>
    public string? Cluster { get; set; }
    public MachineCredential Credential { get; set; } = new();
}

public sealed class CounterSelection
{
    public string Id { get; set; } = Ids.New("c");
    public string MachineId { get; set; } = "*";
    public string Category { get; set; } = "";
    public string Counter { get; set; } = "";
    public string Instance { get; set; } = "";
    public double Scale { get; set; } = 1;
    public bool Enabled { get; set; } = true;
    public string? Color { get; set; }
    /// <summary>Template chart this selection belongs to (template id + chart title). Null for counters added by hand.</summary>
    public string? Chart { get; set; }
}

public sealed class Workspace
{
    public int Version { get; set; } = 1;
    public string Name { get; set; } = "Untitled";
    public int SampleIntervalMs { get; set; } = 1000;
    public int HistoryCapacity { get; set; } = 1800;
    public ChartGrouping ChartGrouping { get; set; } = ChartGrouping.ByCounter;
    public int VisibleWindowSeconds { get; set; } = 300;
    public bool FollowLive { get; set; } = true;
    public bool ShowLegend { get; set; } = true;
    /// <summary>Null means "on" so workspaces saved before this field still show charts.</summary>
    public bool? ShowCharts { get; set; }

    [JsonIgnore]
    public bool ChartsEnabled
    {
        get => ShowCharts ?? true;
        set => ShowCharts = value;
    }
    public List<MachineTarget> Machines { get; set; } = [];
    public List<CounterSelection> Counters { get; set; } = [];
    public Dictionary<string, string> ColorOverrides { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, double> ScaleOverrides { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, bool> Visibility { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Chart heights the user set by dragging a chart's bottom edge, keyed by chart key. Missing means default.</summary>
    public Dictionary<string, double> ChartHeights { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Charts defined by applied templates, in display order.</summary>
    public List<TemplateChartDefinition> TemplateCharts { get; set; } = [];
    /// <summary>Cluster-total series computed from template counters.</summary>
    public List<TemplateAggregateDefinition> TemplateAggregates { get; set; } = [];

    [JsonIgnore]
    public TimeSpan? VisibleWindow => VisibleWindowSeconds <= 0 ? null : TimeSpan.FromSeconds(VisibleWindowSeconds);
}

public sealed class TemplateChartDefinition
{
    public string Key { get; set; } = "";
    public string Title { get; set; } = "";
    public string TemplateName { get; set; } = "";
    public int Order { get; set; }
}

public sealed class TemplateAggregateDefinition
{
    public string MachineId { get; set; } = "";
    public string Category { get; set; } = "";
    public string Counter { get; set; } = "";
    public string Instance { get; set; } = "";
    public AggregateMode Mode { get; set; } = AggregateMode.Sum;
    public string? WeightCounter { get; set; }
    public string? WeightInstance { get; set; }
    public string Chart { get; set; } = "";

    public bool SameTarget(TemplateAggregateDefinition other) =>
        string.Equals(MachineId, other.MachineId, StringComparison.Ordinal)
        && WorkspaceEditor.NameEquals(Category, other.Category)
        && WorkspaceEditor.NameEquals(Counter, other.Counter)
        && string.Equals(Instance ?? "", other.Instance ?? "", StringComparison.OrdinalIgnoreCase);
}

public static class WorkspaceFactory
{
    public static Workspace CreateNew()
    {
        return new Workspace
        {
            // Start empty: no machines and no counters. The user adds machines and picks counters or a template.
            Name = "Untitled"
        };
    }

    public static CounterSelection Selection(string machineId, string category, string counter, string instance) =>
        new()
        {
            MachineId = machineId,
            Category = category,
            Counter = counter,
            Instance = instance
        };
}

public static class WorkspaceSanitizer
{
    public const int MinIntervalMs = 200;
    public const int MaxIntervalMs = 600_000;
    public const int MinHistory = 30;
    public const int MaxHistory = 100_000;

    public static IReadOnlyList<string> Sanitize(Workspace workspace)
    {
        var warnings = new List<string>();
        if (workspace.Version <= 0)
            workspace.Version = 1;

        var heights = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, height) in workspace.ChartHeights ?? [])
        {
            if (!string.IsNullOrWhiteSpace(key) && !double.IsNaN(height) && !double.IsInfinity(height))
                heights[key] = ChartSizing.Clamp(height);
        }
        workspace.ChartHeights = heights;

        if (workspace.SampleIntervalMs < MinIntervalMs)
        {
            workspace.SampleIntervalMs = MinIntervalMs;
            warnings.Add("Sample interval was raised to 200 ms.");
        }
        else if (workspace.SampleIntervalMs > MaxIntervalMs)
        {
            workspace.SampleIntervalMs = MaxIntervalMs;
            warnings.Add("Sample interval was capped at 10 minutes.");
        }

        if (workspace.HistoryCapacity < MinHistory)
            workspace.HistoryCapacity = MinHistory;
        else if (workspace.HistoryCapacity > MaxHistory)
            workspace.HistoryCapacity = MaxHistory;

        if (string.IsNullOrWhiteSpace(workspace.Name))
            workspace.Name = "Untitled";

        workspace.Machines ??= [];
        workspace.Counters ??= [];
        workspace.ColorOverrides ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        workspace.ScaleOverrides ??= new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        workspace.Visibility ??= new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        for (var i = workspace.Machines.Count - 1; i >= 0; i--)
        {
            var machine = workspace.Machines[i];
            if (string.IsNullOrWhiteSpace(machine.Id) || !seenIds.Add(machine.Id))
            {
                workspace.Machines.RemoveAt(i);
                warnings.Add("Removed a machine with a missing or duplicate id.");
                continue;
            }

            machine.Host = string.IsNullOrWhiteSpace(machine.Host) ? "." : machine.Host.Trim();
            machine.DisplayName = MachineHost.Display(machine.Host, machine.DisplayName);
            machine.Credential ??= new MachineCredential();
        }


        workspace.TemplateCharts = (workspace.TemplateCharts ?? [])
            .Where(c => !string.IsNullOrWhiteSpace(c.Key))
            .ToList();
        workspace.TemplateAggregates = (workspace.TemplateAggregates ?? [])
            .Where(a => !string.IsNullOrWhiteSpace(a.MachineId) && !string.IsNullOrWhiteSpace(a.Category) && !string.IsNullOrWhiteSpace(a.Counter))
            .ToList();
        foreach (var counter in workspace.Counters)
        {
            if (string.IsNullOrWhiteSpace(counter.Chart))
                counter.Chart = null;
        }

        workspace.Counters.RemoveAll(c => string.IsNullOrWhiteSpace(c.Category) || string.IsNullOrWhiteSpace(c.Counter));
        foreach (var counter in workspace.Counters)
        {
            if (string.IsNullOrWhiteSpace(counter.Id))
                counter.Id = Ids.New("c");
            if (string.IsNullOrWhiteSpace(counter.MachineId))
                counter.MachineId = "*";
            counter.Instance ??= "";
            if (!double.IsFinite(counter.Scale) || counter.Scale == 0)
                counter.Scale = 1;
        }

        return warnings;
    }
}

public static class WorkspaceEditor
{
    /// <summary>Ask before clearing when more than this many series would disappear.</summary>
    public const int ConfirmClearAbove = 3;

    public static bool ClearNeedsConfirmation(int seriesCount) => seriesCount > ConfirmClearAbove;

    /// <summary>
    /// Removes every counter selection and its per-series display overrides (visibility, scale, color).
    /// Machines are left alone. Returns how many selections were removed.
    /// </summary>
    public static int ClearCounters(Workspace workspace)
    {
        var removed = workspace.Counters.Count;
        workspace.Counters.Clear();
        workspace.TemplateCharts?.Clear();
        workspace.TemplateAggregates?.Clear();
        workspace.Visibility.Clear();
        workspace.ScaleOverrides.Clear();
        workspace.ColorOverrides.Clear();
        return removed;
    }

    public static CounterSelection AddCounterPath(Workspace workspace, string pathText, string scopeMachineId)
    {
        var path = CounterPathParser.Parse(pathText);
        var machineId = scopeMachineId;
        if (!string.IsNullOrWhiteSpace(path.Machine))
        {
            var host = MachineHost.Normalize(path.Machine);
            var existing = workspace.Machines.FirstOrDefault(m =>
                string.Equals(MachineHost.Normalize(m.Host), host, StringComparison.OrdinalIgnoreCase));
            if (existing is null)
            {
                existing = new MachineTarget
                {
                    Id = Ids.New("m"),
                    Host = MachineHost.IsLocal(path.Machine) ? "." : path.Machine.Trim(),
                    DisplayName = MachineHost.Display(path.Machine, null)
                };
                workspace.Machines.Add(existing);
            }

            machineId = existing.Id;
        }

        var created = new CounterSelection
        {
            MachineId = machineId,
            Category = path.Category,
            Counter = path.Counter,
            Instance = path.Instance
        };
        var duplicate = workspace.Counters.FirstOrDefault(c => SameSelection(c, created));
        if (duplicate is not null)
            return duplicate;

        workspace.Counters.Add(created);
        return created;
    }

    public static void SetInstances(
        Workspace workspace,
        string scopeMachineId,
        string category,
        string counter,
        IReadOnlyList<string> instances,
        double? scale = null,
        string? color = null)
    {
        var previous = workspace.Counters.FirstOrDefault(c => MatchesCounter(c, scopeMachineId, category, counter));
        workspace.Counters.RemoveAll(c => MatchesCounter(c, scopeMachineId, category, counter));
        foreach (var instance in instances.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            workspace.Counters.Add(new CounterSelection
            {
                MachineId = scopeMachineId,
                Category = category,
                Counter = counter,
                Instance = instance,
                Scale = scale ?? previous?.Scale ?? 1,
                Color = color ?? previous?.Color,
                Enabled = previous?.Enabled ?? true
            });
        }
    }

    public static string? DefaultInstance(CounterSetInfo set)
    {
        if (set.Instances.Any(i => i.Equals("_Total", StringComparison.OrdinalIgnoreCase)))
            return "_Total";
        if (set.Instances.Count > 0)
            return "*";
        if (set.MultiInstance)
            return null;
        return "";
    }

    public static bool HasCounter(Workspace workspace, string scopeMachineId, string category, string counter) =>
        workspace.Counters.Any(c => c.Enabled && MatchesCounter(c, scopeMachineId, category, counter));

    public static IReadOnlyList<string> InstancesFor(Workspace workspace, string scopeMachineId, string category, string counter) =>
        workspace.Counters
            .Where(c => c.Enabled && MatchesCounter(c, scopeMachineId, category, counter))
            .Select(c => c.Instance)
            .ToList();

    public static IReadOnlyList<string> ToggleInstance(IReadOnlyList<string> current, string instance, bool enable)
    {
        var next = current.ToList();
        if (enable)
        {
            // "*" (every instance except _Total) replaces specific instances but keeps a ticked aggregate,
            // and ticking an aggregate such as _Total next to "*" keeps "*".
            if (instance == "*")
                return ["*", .. next.Where(InstanceMatcher.IsAggregate)];
            if (!InstanceMatcher.IsAggregate(instance))
                next.RemoveAll(value => value == "*");
            if (!next.Contains(instance, StringComparer.OrdinalIgnoreCase))
                next.Add(instance);
            return next;
        }

        next.RemoveAll(value => string.Equals(value, instance, StringComparison.OrdinalIgnoreCase));
        return next;
    }

    public static void RemoveMachine(Workspace workspace, string machineId)
    {
        workspace.TemplateAggregates?.RemoveAll(a => a.MachineId == machineId);
        workspace.Machines.RemoveAll(m => m.Id == machineId);
        workspace.Counters.RemoveAll(c => c.MachineId == machineId);
    }

    public static bool SameSelection(CounterSelection left, CounterSelection right) =>
        string.Equals(left.MachineId, right.MachineId, StringComparison.Ordinal)
        && NameEquals(left.Category, right.Category)
        && NameEquals(left.Counter, right.Counter)
        && string.Equals(left.Instance ?? "", right.Instance ?? "", StringComparison.OrdinalIgnoreCase);

    public static bool MatchesCounter(CounterSelection selection, string scopeMachineId, string category, string counter) =>
        string.Equals(selection.MachineId, scopeMachineId, StringComparison.Ordinal)
        && NameEquals(selection.Category, category)
        && NameEquals(selection.Counter, counter);

    public static bool NameEquals(string? left, string? right) =>
        string.Equals(left?.Trim() ?? "", right?.Trim() ?? "", StringComparison.OrdinalIgnoreCase);
}

public static class SeriesIdentity
{
    public static string Key(string? host, CounterPath path) =>
        string.Join('\u001f', MachineHost.Normalize(host), path.Category, path.Counter, path.Instance ?? "");

    public static string OverrideKey(string? host, CounterPath path) =>
        string.Join("|", MachineHost.Normalize(host), path.Category, path.Counter, path.Instance ?? "");
}
