using System.Reflection;

namespace PerfMonNext.Core;

public enum TemplateSource
{
    GitHub,
    Cache,
    Bundled
}

public sealed record LoadedTemplate(MonitorTemplate Template, TemplateSource Source);

public sealed record TemplateLibrary(IReadOnlyList<LoadedTemplate> Templates, TemplateSource Source, string Status, IReadOnlyList<string> Problems);

/// <summary>Downloads text with a timeout. Returns null when the file does not exist (HTTP 404).</summary>
public interface ITemplateDownloader
{
    Task<string?> GetStringAsync(string url, CancellationToken cancellationToken);
}

/// <summary>
/// Loads monitoring templates: from GitHub (raw.githubusercontent.com, main branch) when possible,
/// otherwise from the last download cached on this PC, otherwise from the copies bundled in the app.
/// Every file is validated with <see cref="TemplateSchema"/> before it is used.
/// </summary>
public sealed class TemplateLibraryLoader
{
    public const string BaseUrl = "https://raw.githubusercontent.com/EquiByteCZ/perfmon-next/main/templates/";
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(5);

    private readonly ITemplateDownloader? _downloader;
    private readonly string? _cacheDirectory;
    private readonly Func<string, string?> _bundled;
    private readonly TimeSpan _timeout;

    public TemplateLibraryLoader(ITemplateDownloader? downloader, string? cacheDirectory, Func<string, string?>? bundled = null, TimeSpan? timeout = null)
    {
        _downloader = downloader;
        _cacheDirectory = cacheDirectory;
        _bundled = bundled ?? BundledTemplates.Read;
        _timeout = timeout ?? DefaultTimeout;
    }

    public async Task<TemplateLibrary> LoadAsync(CancellationToken cancellationToken = default)
    {
        var problems = new List<string>();
        if (_downloader is not null)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(_timeout);
                var indexJson = await _downloader.GetStringAsync(BaseUrl + "index.json", timeout.Token).ConfigureAwait(false)
                    ?? throw new TemplateFormatException("index.json was not found on GitHub.");
                var entries = TemplateSchema.ParseIndex(indexJson);
                var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["index.json"] = indexJson };
                var loaded = new List<LoadedTemplate>();
                foreach (var entry in entries)
                {
                    timeout.Token.ThrowIfCancellationRequested();
                    try
                    {
                        var json = await _downloader.GetStringAsync(BaseUrl + entry.File, timeout.Token).ConfigureAwait(false)
                            ?? throw new TemplateFormatException(entry.File + " was not found on GitHub.");
                        loaded.Add(new LoadedTemplate(TemplateSchema.ParseTemplate(json, entry.Id), TemplateSource.GitHub));
                        files[entry.File] = json;
                    }
                    catch (TemplateFormatException ex)
                    {
                        problems.Add(entry.File + ": " + ex.Message);
                    }
                }

                if (loaded.Count > 0 || entries.Count == 0)
                {
                    WriteCache(files);
                    return new TemplateLibrary(loaded, TemplateSource.GitHub,
                        "Templates loaded from GitHub (" + loaded.Count + ")." + (problems.Count == 0 ? "" : " Skipped " + problems.Count + " invalid file(s)."),
                        problems);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                problems.Add("GitHub: " + Describe(ex));
            }
        }

        var cached = LoadFrom(ReadCache, TemplateSource.Cache, problems);
        if (cached is not null)
            return new TemplateLibrary(cached, TemplateSource.Cache, "GitHub is not reachable. Using the templates downloaded earlier (" + cached.Count + ").", problems);

        var bundled = LoadFrom(_bundled, TemplateSource.Bundled, problems) ?? [];
        return new TemplateLibrary(bundled, TemplateSource.Bundled, "GitHub is not reachable. Using the templates bundled with the app (" + bundled.Count + ").", problems);
    }

    private List<LoadedTemplate>? LoadFrom(Func<string, string?> read, TemplateSource source, List<string> problems)
    {
        try
        {
            var indexJson = read("index.json");
            if (indexJson is null)
                return null;
            var entries = TemplateSchema.ParseIndex(indexJson);
            var loaded = new List<LoadedTemplate>();
            foreach (var entry in entries)
            {
                try
                {
                    var json = read(entry.File) ?? throw new TemplateFormatException(entry.File + " is missing.");
                    loaded.Add(new LoadedTemplate(TemplateSchema.ParseTemplate(json, entry.Id), source));
                }
                catch (TemplateFormatException ex)
                {
                    problems.Add(source + " " + entry.File + ": " + ex.Message);
                }
            }

            return loaded.Count > 0 ? loaded : null;
        }
        catch (Exception ex) when (ex is TemplateFormatException or IOException or UnauthorizedAccessException)
        {
            problems.Add(source + " index: " + ex.Message);
            return null;
        }
    }

    private string? ReadCache(string file)
    {
        if (_cacheDirectory is null || !TemplateSchema.IsSafeFileName(file))
            return null;
        var path = Path.Combine(_cacheDirectory, file);
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    private void WriteCache(Dictionary<string, string> files)
    {
        if (_cacheDirectory is null)
            return;
        try
        {
            Directory.CreateDirectory(_cacheDirectory);
            foreach (var stale in Directory.GetFiles(_cacheDirectory, "*.json"))
            {
                if (!files.ContainsKey(Path.GetFileName(stale)))
                    File.Delete(stale);
            }

            foreach (var (file, json) in files)
            {
                var path = Path.Combine(_cacheDirectory, file);
                var temp = path + ".tmp";
                File.WriteAllText(temp, json);
                File.Move(temp, path, overwrite: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A read-only profile only means there is no offline cache.
        }
    }

    private static string Describe(Exception ex) => ex switch
    {
        OperationCanceledException => "timed out.",
        _ => ex.Message
    };
}

/// <summary>Template copies embedded in PerfMonNext.Core, used when GitHub and the cache are unavailable.</summary>
public static class BundledTemplates
{
    private const string Prefix = "PerfMonNext.Core.Templates.";

    public static string? Read(string file)
    {
        if (!TemplateSchema.IsSafeFileName(file))
            return null;
        var assembly = typeof(BundledTemplates).Assembly;
        using var stream = assembly.GetManifestResourceStream(Prefix + file);
        if (stream is null)
            return null;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public static IReadOnlyList<string> Files() =>
        typeof(BundledTemplates).Assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith(Prefix, StringComparison.Ordinal))
            .Select(name => name[Prefix.Length..])
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();
}
