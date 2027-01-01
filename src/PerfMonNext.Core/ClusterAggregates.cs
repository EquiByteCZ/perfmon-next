namespace PerfMonNext.Core;

/// <summary>
/// Computed "cluster total" series: combines one template counter across the nodes of a cluster.
/// - sum: adds the node values (IOPS, bytes/sec, counts).
/// - average: unweighted mean of the node values (percentages, queue lengths).
/// - weightedAverage: mean weighted by a weight counter on the same node and instance, for example
///   latency weighted by reads/sec. Nodes whose weight is missing fall back to weight 1 only when no
///   node has a weight; when every weight is 0 the unweighted mean is used.
/// Nodes of the same cluster are the machines added from that cluster (label "cluster X").
/// Machines added individually form one group "all machines". A group needs at least two machines.
/// </summary>
public static class ClusterAggregates
{
    public const string KeyPrefix = "aggregate\u001f";

    public static IReadOnlyList<SeriesSnapshot> Build(Workspace workspace, IReadOnlyList<SeriesSnapshot> series)
    {
        var definitions = workspace.TemplateAggregates ?? [];
        if (definitions.Count == 0)
            return [];

        var machines = workspace.Machines.ToDictionary(m => m.Id, StringComparer.Ordinal);
        var groups = new Dictionary<string, List<TemplateAggregateDefinition>>(StringComparer.OrdinalIgnoreCase);
        var order = new List<string>();
        foreach (var definition in definitions)
        {
            if (!machines.TryGetValue(definition.MachineId, out var machine))
                continue;
            // The selection must still exist; removing the counter removes its total.
            if (!workspace.Counters.Any(c => c.Enabled
                    && string.Equals(c.MachineId, machine.Id, StringComparison.Ordinal)
                    && WorkspaceEditor.NameEquals(c.Category, definition.Category)
                    && WorkspaceEditor.NameEquals(c.Counter, definition.Counter)
                    && string.Equals(c.Instance ?? "", definition.Instance ?? "", StringComparison.OrdinalIgnoreCase)))
                continue;

            var (groupKey, _) = GroupOf(workspace, machine);
            var key = string.Join('\u001f', groupKey, definition.Category.ToLowerInvariant(), definition.Counter.ToLowerInvariant(),
                (definition.Instance ?? "").ToLowerInvariant(), definition.Mode);
            if (!groups.TryGetValue(key, out var list))
            {
                list = [];
                groups[key] = list;
                order.Add(key);
            }

            if (!list.Any(d => d.MachineId == definition.MachineId))
                list.Add(definition);
        }

        var result = new List<SeriesSnapshot>();
        var colorIndex = 0;
        foreach (var key in order)
        {
            var list = groups[key];
            if (list.Count < 2)
                continue;
            var first = list[0];
            var (_, groupLabel) = GroupOf(workspace, machines[first.MachineId]);
            var snapshot = Combine(key, groupLabel, first, list, series, workspace, colorIndex++);
            if (snapshot is not null)
                result.Add(snapshot);
        }

        return result;
    }

    public static (string Key, string Label) GroupOf(Workspace workspace, MachineTarget machine)
    {
        if (!string.IsNullOrWhiteSpace(machine.Cluster))
            return ("cluster:" + machine.Cluster.Trim().ToLowerInvariant(), machine.Cluster.Trim() + " total");
        return ("all", "All machines total");
    }

    private static SeriesSnapshot? Combine(
        string key,
        string groupLabel,
        TemplateAggregateDefinition definition,
        List<TemplateAggregateDefinition> members,
        IReadOnlyList<SeriesSnapshot> series,
        Workspace workspace,
        int colorIndex)
    {
        var interval = TimeSpan.FromMilliseconds(Math.Max(WorkspaceSanitizer.MinIntervalMs, workspace.SampleIntervalMs));
        var tolerance = interval.TotalSeconds * 0.6;

        // Per member machine: its series for this counter, and its weight series.
        var inputs = new List<(List<SeriesSnapshot> Values, List<SeriesSnapshot> Weights)>();
        foreach (var member in members)
        {
            var values = series.Where(s => !s.IsAggregate && s.MachineId == member.MachineId
                && WorkspaceEditor.NameEquals(s.Path.Category, member.Category)
                && WorkspaceEditor.NameEquals(s.Path.Counter, member.Counter)
                && InstanceMatcher.Matches(member.Instance, s.Path.Instance)).ToList();
            var weights = new List<SeriesSnapshot>();
            if (definition.Mode == AggregateMode.WeightedAverage && member.WeightCounter is string weightCounter)
            {
                weights = series.Where(s => !s.IsAggregate && s.MachineId == member.MachineId
                    && WorkspaceEditor.NameEquals(s.Path.Category, member.Category)
                    && WorkspaceEditor.NameEquals(s.Path.Counter, weightCounter)
                    && InstanceMatcher.Matches(member.WeightInstance ?? member.Instance, s.Path.Instance)).ToList();
            }

            if (values.Count > 0)
                inputs.Add((values, weights));
        }

        if (inputs.Count == 0)
            return null;

        var timeline = inputs.SelectMany(i => i.Values).SelectMany(s => s.Samples).Select(s => s.Timestamp)
            .Distinct().OrderBy(t => t).ToList();
        var samples = new List<SamplePoint>(timeline.Count);
        foreach (var time in timeline)
        {
            var contributions = new List<(double Value, double Weight)>();
            foreach (var (values, weights) in inputs)
            {
                // Several instances on one node (for example "*"): rates are summed, other values averaged.
                var nodeValues = values.Select(s => ValueAt(s, time, tolerance)).Where(v => v is not null).Select(v => v!.Value).ToList();
                if (nodeValues.Count == 0)
                    continue;
                if (definition.Mode == AggregateMode.Sum)
                {
                    contributions.Add((nodeValues.Sum(), 1));
                    continue;
                }

                if (definition.Mode == AggregateMode.WeightedAverage && weights.Count > 0)
                {
                    double weighted = 0, totalWeight = 0;
                    var matched = false;
                    foreach (var valueSeries in values)
                    {
                        if (ValueAt(valueSeries, time, tolerance) is not double v)
                            continue;
                        var weightSeries = weights.FirstOrDefault(w => string.Equals(w.Path.Instance ?? "", valueSeries.Path.Instance ?? "", StringComparison.OrdinalIgnoreCase));
                        if (weightSeries is null || ValueAt(weightSeries, time, tolerance) is not double w || w < 0)
                            continue;
                        weighted += v * w;
                        totalWeight += w;
                        matched = true;
                    }

                    if (matched)
                    {
                        contributions.Add(totalWeight > 0 ? (weighted / totalWeight, totalWeight) : (nodeValues.Average(), 0));
                        continue;
                    }
                }

                contributions.Add((nodeValues.Average(), double.NaN));
            }

            if (contributions.Count == 0)
            {
                samples.Add(new SamplePoint(time, null));
                continue;
            }

            double value;
            switch (definition.Mode)
            {
                case AggregateMode.Sum:
                    value = contributions.Sum(c => c.Value);
                    break;
                case AggregateMode.WeightedAverage when contributions.Any(c => !double.IsNaN(c.Weight)):
                    var totalWeight = contributions.Where(c => !double.IsNaN(c.Weight)).Sum(c => c.Weight);
                    value = totalWeight > 0
                        ? contributions.Where(c => !double.IsNaN(c.Weight)).Sum(c => c.Value * c.Weight) / totalWeight
                        : contributions.Average(c => c.Value);
                    break;
                default:
                    value = contributions.Average(c => c.Value);
                    break;
            }

            samples.Add(new SamplePoint(time, value));
        }

        var path = new CounterPath(definition.Category, definition.Counter, definition.Instance ?? "");
        var seriesKey = KeyPrefix + key;
        var overrideKey = "aggregate|" + key.Replace('\u001f', '|');
        var scale = workspace.ScaleOverrides.TryGetValue(overrideKey, out var scaleOverride) && double.IsFinite(scaleOverride) && scaleOverride != 0
            ? scaleOverride
            : SelectionScale(workspace, definition);
        var color = workspace.ColorOverrides.TryGetValue(overrideKey, out var chosen) ? chosen : SeriesPalette.ColorFor(colorIndex);
        var visible = !workspace.Visibility.TryGetValue(overrideKey, out var shown) || shown;
        var modeText = definition.Mode switch
        {
            AggregateMode.Sum => "sum",
            AggregateMode.WeightedAverage => definition.WeightCounter is null ? "average" : "average weighted by " + definition.WeightCounter,
            _ => "average"
        };
        return new SeriesSnapshot
        {
            Key = seriesKey,
            OverrideKey = overrideKey,
            MachineId = "",
            MachineDisplay = groupLabel,
            Host = "",
            Path = path,
            SelectionId = null,
            Color = color,
            Scale = scale,
            Visible = visible,
            Samples = samples,
            Stats = SeriesStats.FromSamples(samples, 1),
            LastError = null,
            IsAggregate = true,
            Chart = definition.Chart,
            AggregateNote = "Cluster " + modeText + " across " + inputs.Count + " nodes"
        };
    }

    private static double SelectionScale(Workspace workspace, TemplateAggregateDefinition definition)
    {
        var selection = workspace.Counters.FirstOrDefault(c =>
            string.Equals(c.MachineId, definition.MachineId, StringComparison.Ordinal)
            && WorkspaceEditor.NameEquals(c.Category, definition.Category)
            && WorkspaceEditor.NameEquals(c.Counter, definition.Counter));
        return selection?.Scale ?? 1;
    }

    /// <summary>Value of the sample nearest to <paramref name="time"/> within the tolerance, or null.</summary>
    public static double? ValueAt(SeriesSnapshot series, DateTimeOffset time, double toleranceSeconds)
    {
        var samples = series.Samples;
        if (samples.Count == 0)
            return null;
        var lo = 0;
        var hi = samples.Count - 1;
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            if (samples[mid].Timestamp < time)
                lo = mid + 1;
            else
                hi = mid;
        }

        var best = lo;
        if (lo > 0 && Math.Abs((samples[lo - 1].Timestamp - time).TotalSeconds) < Math.Abs((samples[lo].Timestamp - time).TotalSeconds))
            best = lo - 1;
        if (Math.Abs((samples[best].Timestamp - time).TotalSeconds) > toleranceSeconds)
            return null;
        return samples[best].Value is double v && double.IsFinite(v) ? v : null;
    }
}
