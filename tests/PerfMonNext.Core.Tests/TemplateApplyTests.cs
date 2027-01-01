using PerfMonNext.Core;
using Xunit;

namespace PerfMonNext.Core.Tests;

public class TemplateApplyTests
{
    private static Workspace Cluster(int nodes = 2, string? cluster = "CLUS")
    {
        var workspace = WorkspaceFactory.CreateNew();
        for (var i = 1; i <= nodes; i++)
            workspace.Machines.Add(new MachineTarget { Id = "n" + i, Host = "node" + i, DisplayName = "node" + i, Cluster = cluster });
        return workspace;
    }

    private static CounterSetInfo Set(string name, bool multi, string[] instances, params string[] counters) => new()
    {
        Name = name,
        MultiInstance = multi,
        Instances = instances,
        Counters = counters.Select(c => new CounterInfo { Name = c }).ToList()
    };

    private static CounterCatalog Catalog(params CounterSetInfo[] sets) => new() { SourceHost = "node", Sets = sets };

    private static MonitorTemplate Bundled(string file) => TemplateSchema.ParseTemplate(BundledTemplates.Read(file)!);

    [Fact]
    public void New_workspace_starts_empty()
    {
        var workspace = WorkspaceFactory.CreateNew();
        Assert.Empty(workspace.Machines);
        Assert.Empty(workspace.Counters);
        Assert.Empty(workspace.TemplateCharts);
    }

    [Fact]
    public void Saved_workspace_without_machines_stays_empty_and_old_workspaces_still_load()
    {
        var empty = WorkspaceStore.Deserialize("""{ "version": 1, "name": "Empty", "machines": [], "counters": [] }""").Workspace;
        Assert.Empty(empty.Machines);

        var old = WorkspaceStore.Deserialize("""
            { "version": 1, "name": "Local overview",
              "machines": [ { "id": "local", "host": ".", "displayName": "Local" } ],
              "counters": [ { "id": "c1", "machineId": "*", "category": "Processor", "counter": "% Processor Time", "instance": "_Total" } ] }
            """).Workspace;
        Assert.Single(old.Machines);
        Assert.Single(old.Counters);
        Assert.Null(old.Counters[0].Chart);
    }

    [Fact]
    public void Template_round_trips_through_workspace_json()
    {
        var workspace = Cluster();
        var template = Bundled("azure-local-storage.json");
        TemplateApplier.Apply(workspace, template, ["n1", "n2"], new Dictionary<string, CounterCatalog?>());
        workspace.ChartGrouping = ChartGrouping.ByTemplate;
        var loaded = WorkspaceStore.Deserialize(WorkspaceStore.Serialize(workspace)).Workspace;
        Assert.Equal(ChartGrouping.ByTemplate, loaded.ChartGrouping);
        Assert.Equal(template.Charts.Count, loaded.TemplateCharts.Count);
        Assert.Equal(workspace.TemplateAggregates.Count, loaded.TemplateAggregates.Count);
        Assert.All(loaded.Counters, c => Assert.NotNull(c.Chart));
    }

    [Fact]
    public void Missing_counters_are_skipped_per_machine_with_a_summary()
    {
        var workspace = Cluster();
        var template = Bundled("azure-local-rdma-network.json");
        var full = Catalog(
            Set("RDMA Activity", true, ["Ethernet"], "RDMA Inbound Bytes/sec", "RDMA Outbound Bytes/sec", "RDMA Failed Connection Attempts", "RDMA Connection Errors", "RDMA Completion Queue Errors", "RDMA Active Connections", "RDMA Accepted Connections", "RDMA Initiated Connections", "RDMA Inbound Frames/sec", "RDMA Outbound Frames/sec"),
            Set("Network Adapter", true, ["Ethernet"], "Bytes Received/sec", "Bytes Sent/sec", "Packets Received Discarded", "Packets Outbound Discarded", "Packets Received Errors", "Packets Outbound Errors"));
        var catalogs = new Dictionary<string, CounterCatalog?> { ["n1"] = full, ["n2"] = full };

        var result = TemplateApplier.Apply(workspace, template, ["n1", "n2"], catalogs);
        Assert.Equal(32, result.Added); // 16 counters on each of the two nodes
        Assert.DoesNotContain(template.Counters, c => c.Object.StartsWith("Mellanox", StringComparison.Ordinal));
        Assert.DoesNotContain(workspace.Counters, c => c.Category == "SMB Direct Connection");
        Assert.Contains(result.Skipped, s => s.Counter.StartsWith("SMB", StringComparison.Ordinal));
        var summary = TemplateApplier.Summarize(template, result);
        Assert.Contains("skipped", summary);
        Assert.Contains("skipped 26 not available", summary);
    }

    [Fact]
    public void Mellanox_template_is_skipped_entirely_without_the_winof2_driver()
    {
        var workspace = Cluster(1);
        var template = Bundled("mellanox-winof2-troubleshooting.json");
        Assert.All(template.Counters, c => Assert.True(c.Optional));
        var catalog = Catalog(Set("RDMA Activity", true, ["Ethernet"], "RDMA Failed Connection Attempts", "RDMA Connection Errors"));
        var result = TemplateApplier.Apply(workspace, template, ["n1"], new Dictionary<string, CounterCatalog?> { ["n1"] = catalog });
        Assert.Equal(2, result.Added);
        Assert.Equal(template.CounterCount - 2, result.Skipped.Count);
        Assert.All(result.Skipped, s => Assert.True(s.Optional));
    }

    [Fact]
    public void Unreadable_catalog_adds_everything()
    {
        var workspace = Cluster(1);
        var template = Bundled("azure-local-rdma-network.json");
        var result = TemplateApplier.Apply(workspace, template, ["n1"], new Dictionary<string, CounterCatalog?> { ["n1"] = null });
        Assert.Equal(template.CounterCount, result.Added);
        Assert.Empty(result.Skipped);
        Assert.Single(result.UncheckedMachines);
    }

    [Fact]
    public void Missing_total_instance_is_skipped()
    {
        var workspace = Cluster(1);
        var template = Bundled("azure-local-storage.json");
        var catalog = Catalog(Set("Cluster CSVFS", true, ["Volume1"], "Reads/sec", "Writes/sec", "Read Bytes/sec", "Write Bytes/sec", "Avg. sec/Read", "Avg. sec/Write", "Avg. Read Queue Length", "Avg. Write Queue Length"));
        var result = TemplateApplier.Apply(workspace, template, ["n1"], new Dictionary<string, CounterCatalog?> { ["n1"] = catalog });
        Assert.Equal(0, result.Added);
        Assert.All(result.Skipped, s => Assert.Contains("_Total", s.Reason));
    }

    [Fact]
    public void Applying_twice_does_not_duplicate()
    {
        var workspace = Cluster();
        var template = Bundled("azure-local-storage.json");
        TemplateApplier.Apply(workspace, template, ["n1", "n2"], new Dictionary<string, CounterCatalog?>());
        var count = workspace.Counters.Count;
        var second = TemplateApplier.Apply(workspace, template, ["n1", "n2"], new Dictionary<string, CounterCatalog?>());
        Assert.Equal(count, workspace.Counters.Count);
        Assert.Equal(0, second.Added);
        Assert.Equal(template.Charts.Count, workspace.TemplateCharts.Count);
    }

    [Fact]
    public void Targets_resolve_to_all_cluster_or_one_machine()
    {
        var workspace = Cluster(3);
        workspace.Machines.Add(new MachineTarget { Id = "other", Host = "other", DisplayName = "other" });
        Assert.Equal(4, TemplateTargets.Resolve(workspace, TemplateTargets.AllMachines, null).Count);
        Assert.Equal(["n1", "n2", "n3"], TemplateTargets.Resolve(workspace, TemplateTargets.ClusterPrefix + "clus", null));
        Assert.Equal(["n2"], TemplateTargets.Resolve(workspace, "n2", null));
        Assert.Equal(["n3"], TemplateTargets.Resolve(workspace, "selected", "n3"));
    }

    private static SeriesSnapshot Series(string machineId, string machine, string category, string counter, string instance, params (int Second, double? Value)[] samples) => new()
    {
        Key = machineId + category + counter + instance,
        OverrideKey = machineId + "|" + category + "|" + counter + "|" + instance,
        MachineId = machineId,
        MachineDisplay = machine,
        Host = machine,
        Path = new CounterPath(category, counter, instance),
        SelectionId = null,
        Color = "#FFFFFF",
        Scale = 1,
        Visible = true,
        Samples = samples.Select(s => new SamplePoint(DateTimeOffset.UnixEpoch.AddSeconds(s.Second), s.Value)).ToList(),
        Stats = default
    };

    private static Workspace Applied(string file)
    {
        var workspace = Cluster();
        TemplateApplier.Apply(workspace, Bundled(file), ["n1", "n2"], new Dictionary<string, CounterCatalog?>());
        return workspace;
    }

    [Fact]
    public void Cluster_total_sums_rates_across_nodes()
    {
        var workspace = Applied("azure-local-storage.json");
        var series = new[]
        {
            Series("n1", "node1", "Cluster CSVFS", "Reads/sec", "_Total", (0, 100), (1, 110)),
            Series("n2", "node2", "Cluster CSVFS", "Reads/sec", "_Total", (0, 50), (1, 40))
        };
        var totals = ClusterAggregates.Build(workspace, series);
        var reads = Assert.Single(totals, t => t.Path.Counter == "Reads/sec");
        Assert.True(reads.IsAggregate);
        Assert.Equal("CLUS total", reads.MachineDisplay);
        Assert.Equal([150d, 150d], reads.Samples.Select(s => s.Value!.Value));
        Assert.Equal("azure-local-storage/CSVFS IOPS", reads.Chart);
    }

    [Fact]
    public void Cluster_latency_is_weighted_by_io_rate()
    {
        var workspace = Applied("azure-local-storage.json");
        var series = new[]
        {
            Series("n1", "node1", "Cluster CSVFS", "Avg. sec/Read", "_Total", (0, 0.010), (1, 0.004)),
            Series("n2", "node2", "Cluster CSVFS", "Avg. sec/Read", "_Total", (0, 0.002), (1, 0.004)),
            Series("n1", "node1", "Cluster CSVFS", "Reads/sec", "_Total", (0, 300), (1, 0)),
            Series("n2", "node2", "Cluster CSVFS", "Reads/sec", "_Total", (0, 100), (1, 0))
        };
        var latency = Assert.Single(ClusterAggregates.Build(workspace, series), t => t.Path.Counter == "Avg. sec/Read");
        // (0.010 * 300 + 0.002 * 100) / 400 = 0.008; at t=1 no IO, so the plain average 0.004.
        Assert.Equal(0.008, latency.Samples[0].Value!.Value, 9);
        Assert.Equal(0.004, latency.Samples[1].Value!.Value, 9);
    }

    [Fact]
    public void Cluster_cpu_is_averaged_and_single_machines_get_no_total()
    {
        var workspace = Applied("azure-local-hyperv-cpu.json");
        var series = new[]
        {
            Series("n1", "node1", "Hyper-V Hypervisor Logical Processor", "% Total Run Time", "_Total", (0, 20)),
            Series("n2", "node2", "Hyper-V Hypervisor Logical Processor", "% Total Run Time", "_Total", (0, 40))
        };
        var total = Assert.Single(ClusterAggregates.Build(workspace, series), t => t.Path.Instance == "_Total");
        Assert.Equal(30, total.Samples[0].Value!.Value, 9);

        var single = Cluster(1);
        TemplateApplier.Apply(single, Bundled("azure-local-hyperv-cpu.json"), ["n1"], new Dictionary<string, CounterCatalog?>());
        Assert.Empty(ClusterAggregates.Build(single, [series[0]]));
    }

    [Fact]
    public void Machines_added_individually_form_one_group_and_clusters_stay_separate()
    {
        var workspace = Cluster(2, null);
        workspace.Machines.Add(new MachineTarget { Id = "n3", Host = "node3", DisplayName = "node3", Cluster = "OTHER" });
        workspace.Machines.Add(new MachineTarget { Id = "n4", Host = "node4", DisplayName = "node4", Cluster = "OTHER" });
        TemplateApplier.Apply(workspace, Bundled("azure-local-storage.json"), ["n1", "n2", "n3", "n4"], new Dictionary<string, CounterCatalog?>());
        var series = new[]
        {
            Series("n1", "node1", "Cluster CSVFS", "Writes/sec", "_Total", (0, 1)),
            Series("n2", "node2", "Cluster CSVFS", "Writes/sec", "_Total", (0, 2)),
            Series("n3", "node3", "Cluster CSVFS", "Writes/sec", "_Total", (0, 4)),
            Series("n4", "node4", "Cluster CSVFS", "Writes/sec", "_Total", (0, 8))
        };
        var totals = ClusterAggregates.Build(workspace, series).Where(t => t.Path.Counter == "Writes/sec").ToList();
        Assert.Equal(2, totals.Count);
        Assert.Equal(3, totals.Single(t => t.MachineDisplay == "All machines total").Samples[0].Value);
        Assert.Equal(12, totals.Single(t => t.MachineDisplay == "OTHER total").Samples[0].Value);
    }

    [Fact]
    public void Template_charts_follow_template_order_and_put_totals_with_nodes()
    {
        var workspace = Applied("azure-local-storage.json");
        var store = new List<SeriesSnapshot>();
        foreach (var (id, name) in new[] { ("n1", "node1"), ("n2", "node2") })
        {
            foreach (var counter in Bundled("azure-local-storage.json").Counters)
            {
                var s = Series(id, name, counter.Object, counter.Counter, counter.Instance, (0, 1), (1, 2));
                store.Add(new SeriesSnapshot
                {
                    Key = s.Key, OverrideKey = s.OverrideKey, MachineId = s.MachineId, MachineDisplay = s.MachineDisplay, Host = s.Host,
                    Path = s.Path, SelectionId = null, Color = s.Color, Scale = 1, Visible = true, Samples = s.Samples, Stats = default,
                    Chart = workspace.Counters.First(c => c.MachineId == id && c.Counter == counter.Counter).Chart
                });
            }
        }

        var all = new List<SeriesSnapshot>(ClusterAggregates.Build(workspace, store));
        all.AddRange(store);
        var frames = ChartFrames.Build(all, ChartGrouping.ByTemplate, true, null, workspace.TemplateCharts);
        Assert.Equal(Bundled("azure-local-storage.json").Charts.Select(c => c.Title), frames.Select(f => f.Title));
        Assert.Equal(6, frames[0].Series.Count); // reads and writes, 2 nodes + 2 cluster totals
        Assert.StartsWith("template:", frames[0].Key);
    }
}
