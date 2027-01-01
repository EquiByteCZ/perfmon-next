namespace PerfMonNext.Core;

/// <summary>What one machine offers: its counter sets, or null when the catalog could not be read.</summary>
public sealed record MachineCatalogSnapshot(string MachineId, CounterCatalog? Catalog);

public sealed record SkippedCounter(string MachineDisplay, string Counter, string Reason, bool Optional);

public sealed class TemplateApplyResult
{
    public int Added { get; set; }
    public int AlreadyPresent { get; set; }
    public int WeightCountersAdded { get; set; }
    public List<SkippedCounter> Skipped { get; } = [];
    public List<string> UncheckedMachines { get; } = [];
    public List<string> TargetMachines { get; } = [];
}

/// <summary>Adds the counters of a template to a workspace, skipping counters a machine does not have.</summary>
public static class TemplateApplier
{
    public static TemplateApplyResult Apply(
        Workspace workspace,
        MonitorTemplate template,
        IReadOnlyCollection<string> machineIds,
        IReadOnlyDictionary<string, CounterCatalog?> catalogs)
    {
        workspace.TemplateCharts ??= [];
        workspace.TemplateAggregates ??= [];
        var result = new TemplateApplyResult();
        var targets = workspace.Machines.Where(m => machineIds.Contains(m.Id)).ToList();
        result.TargetMachines.AddRange(targets.Select(m => m.DisplayName));

        var order = workspace.TemplateCharts.Count == 0 ? 0 : workspace.TemplateCharts.Max(c => c.Order) + 1;
        foreach (var chart in template.Charts)
        {
            var key = ChartKey(template, chart.Title);
            if (!workspace.TemplateCharts.Any(c => string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase)))
                workspace.TemplateCharts.Add(new TemplateChartDefinition { Key = key, Title = chart.Title, TemplateName = template.Name, Order = order++ });
        }

        foreach (var machine in targets)
        {
            catalogs.TryGetValue(machine.Id, out var catalog);
            var usable = catalog is not null && !catalog.IsStarter && catalog.Sets.Count > 0;
            if (!usable && !result.UncheckedMachines.Contains(machine.DisplayName))
                result.UncheckedMachines.Add(machine.DisplayName);

            foreach (var counter in template.Counters)
            {
                if (usable)
                {
                    var reason = MissingReason(catalog!, counter.Object, counter.Counter, counter.Instance);
                    if (reason is not null)
                    {
                        result.Skipped.Add(new SkippedCounter(machine.DisplayName, counter.Display, reason, counter.Optional));
                        continue;
                    }
                }

                if (AddSelection(workspace, machine.Id, counter.Object, counter.Counter, counter.Instance, counter.Scale, ChartKey(template, counter.Chart)))
                    result.Added++;
                else
                    result.AlreadyPresent++;

                if (counter.Aggregate is { } aggregate)
                {
                    string? weightInstance = null;
                    if (aggregate.Mode == AggregateMode.WeightedAverage && aggregate.WeightCounter is string weight)
                    {
                        weightInstance = aggregate.WeightInstance ?? counter.Instance;
                        var weightMissing = usable ? MissingReason(catalog!, counter.Object, weight, weightInstance) : null;
                        if (weightMissing is null)
                        {
                            if (AddSelection(workspace, machine.Id, counter.Object, weight, weightInstance, 1, null))
                                result.WeightCountersAdded++;
                        }
                        else
                        {
                            weightInstance = null;
                        }
                    }

                    UpsertAggregate(workspace, new TemplateAggregateDefinition
                    {
                        MachineId = machine.Id,
                        Category = counter.Object,
                        Counter = counter.Counter,
                        Instance = counter.Instance,
                        Mode = aggregate.Mode,
                        WeightCounter = weightInstance is null ? null : aggregate.WeightCounter,
                        WeightInstance = weightInstance,
                        Chart = ChartKey(template, counter.Chart)
                    });
                }
            }
        }

        return result;
    }

    public static string ChartKey(MonitorTemplate template, string chartTitle) => template.Id + "/" + chartTitle;

    /// <summary>Null when the counter exists on the machine, otherwise why it is skipped.</summary>
    public static string? MissingReason(CounterCatalog catalog, string category, string counter, string instance)
    {
        var set = catalog.Sets.FirstOrDefault(s => WorkspaceEditor.NameEquals(s.Name, category));
        if (set is null)
            return "counter set not installed";
        if (set.Counters.Count == 0)
            return null; // The set is installed but its counters could not be listed; keep the counter.
        if (!set.Counters.Any(c => WorkspaceEditor.NameEquals(c.Name, counter)))
            return "counter not in this set";
        if (instance.Length > 0 && instance != "*" && !instance.EndsWith('*') && set.MultiInstance && set.Instances.Count > 0
            && !set.Instances.Any(i => string.Equals(i, instance, StringComparison.OrdinalIgnoreCase)))
            return "instance '" + instance + "' not present";
        if (instance.Length > 0 && instance != "*" && instance.EndsWith('*') && set.Instances.Count > 0
            && !set.Instances.Any(i => InstanceMatcher.Matches(instance, i)))
            return "no instance matches '" + instance + "'";
        return null;
    }

    private static bool AddSelection(Workspace workspace, string machineId, string category, string counter, string instance, double scale, string? chart)
    {
        var existing = workspace.Counters.FirstOrDefault(c =>
            string.Equals(c.MachineId, machineId, StringComparison.Ordinal)
            && WorkspaceEditor.NameEquals(c.Category, category)
            && WorkspaceEditor.NameEquals(c.Counter, counter)
            && string.Equals(c.Instance ?? "", instance, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            if (chart is not null && existing.Chart is null)
                existing.Chart = chart;
            existing.Enabled = true;
            return false;
        }

        workspace.Counters.Add(new CounterSelection
        {
            MachineId = machineId,
            Category = category,
            Counter = counter,
            Instance = instance,
            Scale = scale,
            Chart = chart
        });
        return true;
    }

    private static void UpsertAggregate(Workspace workspace, TemplateAggregateDefinition definition)
    {
        workspace.TemplateAggregates.RemoveAll(a => a.SameTarget(definition));
        workspace.TemplateAggregates.Add(definition);
    }

    public static string Summarize(MonitorTemplate template, TemplateApplyResult result)
    {
        var parts = new List<string>
        {
            template.Name + ": added " + result.Added + " counter" + (result.Added == 1 ? "" : "s")
                + " on " + result.TargetMachines.Count + " machine" + (result.TargetMachines.Count == 1 ? "" : "s")
        };
        if (result.AlreadyPresent > 0)
            parts.Add(result.AlreadyPresent + " already present");
        if (result.Skipped.Count > 0)
        {
            var names = result.Skipped.Select(s => s.Counter).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var shown = string.Join(", ", names.Take(4));
            if (names.Count > 4)
                shown += ", +" + (names.Count - 4) + " more";
            parts.Add("skipped " + result.Skipped.Count + " not available (" + shown + ")");
        }

        if (result.UncheckedMachines.Count > 0)
            parts.Add("could not check which counters exist on " + string.Join(", ", result.UncheckedMachines) + ", so all were added");
        return string.Join(" · ", parts) + ".";
    }
}

/// <summary>Chooses the machines a template is applied to.</summary>
public static class TemplateTargets
{
    public const string AllMachines = "*";

    /// <summary>Prefix for a cluster target, followed by the cluster name.</summary>
    public const string ClusterPrefix = "cluster:";

    public static IReadOnlyList<string> Resolve(Workspace workspace, string target, string? selectedMachineId)
    {
        if (target == AllMachines)
            return workspace.Machines.Select(m => m.Id).ToList();
        if (target.StartsWith(ClusterPrefix, StringComparison.Ordinal))
        {
            var cluster = target[ClusterPrefix.Length..];
            return workspace.Machines
                .Where(m => string.Equals(m.Cluster ?? "", cluster, StringComparison.OrdinalIgnoreCase))
                .Select(m => m.Id)
                .ToList();
        }

        if (target == "selected")
            return selectedMachineId is null ? [] : workspace.Machines.Where(m => m.Id == selectedMachineId).Select(m => m.Id).ToList();
        return workspace.Machines.Where(m => m.Id == target).Select(m => m.Id).ToList();
    }

    public static IReadOnlyList<string> Clusters(Workspace workspace) =>
        workspace.Machines
            .Select(m => m.Cluster)
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Select(c => c!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
            .ToList();
}
