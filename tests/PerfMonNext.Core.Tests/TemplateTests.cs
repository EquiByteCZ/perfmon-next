using Xunit;
using PerfMonNext.Core;

namespace PerfMonNext.Core.Tests;

public class TemplateSchemaTests
{
    private const string Valid = """
        {
          "schemaVersion": 1,
          "id": "t1",
          "name": "Test",
          "charts": [
            { "title": "A", "counters": [
              { "object": "Cluster CSVFS", "counter": "Reads/sec", "instance": "_Total", "aggregate": "sum" },
              { "object": "Cluster CSVFS", "counter": "Avg. sec/Read", "instance": "_Total", "aggregate": { "mode": "weightedAverage", "weightCounter": "Reads/sec" } }
            ] }
          ]
        }
        """;

    [Fact]
    public void Parses_a_valid_template()
    {
        var template = TemplateSchema.ParseTemplate(Valid, "t1");
        Assert.Equal("Test", template.Name);
        Assert.Equal(2, template.CounterCount);
        Assert.Equal(AggregateMode.Sum, template.Charts[0].Counters[0].Aggregate!.Mode);
        var weighted = template.Charts[0].Counters[1].Aggregate!;
        Assert.Equal(AggregateMode.WeightedAverage, weighted.Mode);
        Assert.Equal("Reads/sec", weighted.WeightCounter);
        Assert.Equal("A", template.Charts[0].Counters[0].Chart);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{ "schemaVersion": 2, "id": "t1", "name": "x", "charts": [ { "title": "A", "counters": [ { "object": "o", "counter": "c" } ] } ] }""")]
    [InlineData("""{ "id": "t1", "name": "x", "charts": [ { "title": "A", "counters": [ { "object": "o", "counter": "c" } ] } ] }""")]
    [InlineData("""{ "schemaVersion": 1, "id": "t1", "name": "x", "script": "calc.exe", "charts": [ { "title": "A", "counters": [ { "object": "o", "counter": "c" } ] } ] }""")]
    [InlineData("""{ "schemaVersion": 1, "id": "t1", "name": "x", "charts": [] }""")]
    [InlineData("""{ "schemaVersion": 1, "id": "t1", "name": "x", "charts": [ { "title": "A", "counters": [ { "object": "o" } ] } ] }""")]
    [InlineData("""{ "schemaVersion": 1, "id": "t1", "name": "x", "charts": [ { "title": "A", "counters": [ { "object": "o", "counter": "c", "aggregate": "median" } ] } ] }""")]
    [InlineData("""{ "schemaVersion": 1, "id": "t1", "name": "x", "charts": [ { "title": "A", "counters": [ { "object": "o", "counter": "c", "aggregate": "weightedAverage" } ] } ] }""")]
    [InlineData("""{ "schemaVersion": 1, "id": "t1", "name": "x", "charts": [ { "title": "A", "counters": [ { "object": "o", "counter": "c", "scale": 0 } ] } ] }""")]
    [InlineData("""{ "schemaVersion": 1, "id": "t1", "name": "x", "charts": [ { "title": "A", "counters": [ { "object": "o", "counter": "c", "scale": "2" } ] } ] }""")]
    [InlineData("""{ "schemaVersion": 1, "id": "t1", "name": "x", "charts": [ { "title": "A", "counters": [ { "object": "o", "counter": "c", "run": true } ] } ] }""")]
    [InlineData("""{ "schemaVersion": 1, "id": "t1", "id": "t2", "name": "x", "charts": [ { "title": "A", "counters": [ { "object": "o", "counter": "c" } ] } ] }""")]
    [InlineData("""{ "schemaVersion": 1, "id": "../x", "name": "x", "charts": [ { "title": "A", "counters": [ { "object": "o", "counter": "c" } ] } ] }""")]
    [InlineData("""{ "schemaVersion": 1, "id": "t1", "name": "x", "charts": [ { "title": "A", "counters": [ { "object": "o", "counter": "c" } ] } ], }""")]
    [InlineData("""{ "schemaVersion": 1, "id": "t1", "name": "x", /* c */ "charts": [ { "title": "A", "counters": [ { "object": "o", "counter": "c" } ] } ] }""")]
    [InlineData("""{ "schemaVersion": 1, "id": "t1", "name": "x", "charts": [ { "title": "A", "counters": [ { "object": "\\host\o", "counter": "c" } ] } ] }""")]
    public void Rejects_invalid_templates(string json)
    {
        Assert.Throws<TemplateFormatException>(() => TemplateSchema.ParseTemplate(json));
    }

    [Fact]
    public void Rejects_oversized_and_mismatched_templates()
    {
        var big = Valid.Replace("\"Test\"", "\"" + new string('x', TemplateSchema.MaxBytes) + "\"");
        Assert.Throws<TemplateFormatException>(() => TemplateSchema.ParseTemplate(big));
        Assert.Throws<TemplateFormatException>(() => TemplateSchema.ParseTemplate(Valid, "other"));
    }

    [Theory]
    [InlineData("""{ "schemaVersion": 1, "templates": [ { "id": "a", "file": "../a.json" } ] }""")]
    [InlineData("""{ "schemaVersion": 1, "templates": [ { "id": "a", "file": "https://evil.example/a.json" } ] }""")]
    [InlineData("""{ "schemaVersion": 1, "templates": [ { "id": "a", "file": "a.json" }, { "id": "a", "file": "b.json" } ] }""")]
    [InlineData("""{ "schemaVersion": 1, "templates": [ { "id": "a", "file": "sub/a.json" } ] }""")]
    [InlineData("""{ "schemaVersion": 1, "templates": {} }""")]
    public void Rejects_invalid_index(string json)
    {
        Assert.Throws<TemplateFormatException>(() => TemplateSchema.ParseIndex(json));
    }

    [Fact]
    public void Bundled_templates_are_valid_and_listed_in_the_index()
    {
        var index = TemplateSchema.ParseIndex(BundledTemplates.Read("index.json")!);
        Assert.Equal(5, index.Count);
        foreach (var entry in index)
        {
            var json = BundledTemplates.Read(entry.File);
            Assert.NotNull(json);
            var template = TemplateSchema.ParseTemplate(json!, entry.Id);
            Assert.Equal(entry.Name, template.Name);
        }

        Assert.Equal(6, BundledTemplates.Files().Count);
    }

    [Fact]
    public void Bundled_storage_template_matches_watch_cluster_counters()
    {
        var template = TemplateSchema.ParseTemplate(BundledTemplates.Read("azure-local-storage.json")!);
        var counters = template.Counters.Select(c => c.Object + "|" + c.Counter + "|" + c.Instance).ToList();
        Assert.Contains("Cluster CSVFS|Reads/sec|_Total", counters);
        Assert.Contains("Cluster CSVFS|Writes/sec|_Total", counters);
        Assert.Contains("Cluster CSVFS|Read Bytes/sec|_Total", counters);
        Assert.Contains("Cluster CSVFS|Write Bytes/sec|_Total", counters);
        Assert.Contains("Cluster CSVFS|Avg. sec/Read|_Total", counters);
        Assert.Contains("Cluster CSVFS|Avg. sec/Write|_Total", counters);
        Assert.All(template.Counters, c => Assert.NotNull(c.Aggregate));
    }
}

public class TemplateLibraryTests
{
    private sealed class FakeDownloader : ITemplateDownloader
    {
        public Dictionary<string, string?> Files { get; } = new(StringComparer.Ordinal);
        public bool Offline { get; set; }
        public int Calls { get; private set; }

        public Task<string?> GetStringAsync(string url, CancellationToken cancellationToken)
        {
            Calls++;
            if (Offline)
                throw new HttpRequestException("offline");
            var file = url[TemplateLibraryLoader.BaseUrl.Length..];
            return Task.FromResult(Files.TryGetValue(file, out var text) ? text : null);
        }
    }

    private static string TempDir() => Path.Combine(Path.GetTempPath(), "perfmon-templates-" + Guid.NewGuid().ToString("N"));

    private const string Index = """{ "schemaVersion": 1, "templates": [ { "id": "remote", "file": "remote.json", "name": "Remote" } ] }""";
    private const string Remote = """{ "schemaVersion": 1, "id": "remote", "name": "Remote", "charts": [ { "title": "A", "counters": [ { "object": "Memory", "counter": "Available MBytes" } ] } ] }""";

    [Fact]
    public async Task Downloads_from_github_and_caches()
    {
        var dir = TempDir();
        var downloader = new FakeDownloader { Files = { ["index.json"] = Index, ["remote.json"] = Remote } };
        var library = await new TemplateLibraryLoader(downloader, dir).LoadAsync();
        Assert.Equal(TemplateSource.GitHub, library.Source);
        Assert.Equal("remote", Assert.Single(library.Templates).Template.Id);
        Assert.True(File.Exists(Path.Combine(dir, "remote.json")));

        downloader.Offline = true;
        var offline = await new TemplateLibraryLoader(downloader, dir).LoadAsync();
        Assert.Equal(TemplateSource.Cache, offline.Source);
        Assert.Equal("remote", Assert.Single(offline.Templates).Template.Id);
        Directory.Delete(dir, true);
    }

    [Fact]
    public async Task Invalid_download_is_not_cached_and_falls_back_to_bundled()
    {
        var dir = TempDir();
        var downloader = new FakeDownloader { Files = { ["index.json"] = Index, ["remote.json"] = "{ broken" } };
        var library = await new TemplateLibraryLoader(downloader, dir).LoadAsync();
        Assert.Equal(TemplateSource.Bundled, library.Source);
        Assert.Equal(5, library.Templates.Count);
        Assert.False(Directory.Exists(dir) && File.Exists(Path.Combine(dir, "index.json")));
        Assert.NotEmpty(library.Problems);
    }

    [Fact]
    public async Task Corrupt_cache_falls_back_to_bundled()
    {
        var dir = TempDir();
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "index.json"), "garbage");
        var library = await new TemplateLibraryLoader(new FakeDownloader { Offline = true }, dir).LoadAsync();
        Assert.Equal(TemplateSource.Bundled, library.Source);
        Assert.Equal(5, library.Templates.Count);
        Directory.Delete(dir, true);
    }

    [Fact]
    public async Task Without_network_uses_bundled()
    {
        var library = await new TemplateLibraryLoader(null, null).LoadAsync();
        Assert.Equal(TemplateSource.Bundled, library.Source);
        Assert.Contains(library.Templates, t => t.Template.Id == "azure-local-rdma-network");
    }
}
