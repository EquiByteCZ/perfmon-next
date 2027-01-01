using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using PerfMonNext.Core;

namespace PerfMonNext;

public sealed record TemplateListItem(LoadedTemplate Loaded)
{
    public string Name => Loaded.Template.Name;
    public string Subtitle => (Loaded.Template.Category.Length == 0 ? "" : Loaded.Template.Category + " · ")
        + Loaded.Template.Charts.Count + " charts · " + Loaded.Template.CounterCount + " counters";
}

public sealed record TemplateChartItem(string Title, string Counters);

public partial class TemplatePickerWindow : Window
{
    private readonly MainViewModel _vm;

    public TemplatePickerWindow(MainViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        foreach (var choice in vm.TemplateTargetChoices())
            TargetBox.Items.Add(choice);
        TargetBox.SelectedIndex = 0;
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        ReloadButton.IsEnabled = false;
        SourceText.Text = "Loading templates…";
        try
        {
            var library = await _vm.LoadTemplatesAsync();
            var previous = (TemplateList.SelectedItem as TemplateListItem)?.Loaded.Template.Id;
            TemplateList.Items.Clear();
            foreach (var template in library.Templates
                         .OrderBy(t => t.Template.Category, StringComparer.OrdinalIgnoreCase)
                         .ThenBy(t => t.Template.Name, StringComparer.OrdinalIgnoreCase))
                TemplateList.Items.Add(new TemplateListItem(template));
            SourceText.Text = library.Status + (library.Problems.Count == 0 ? "" : " " + string.Join(" ", library.Problems.Take(3)));
            TemplateList.SelectedItem = TemplateList.Items.OfType<TemplateListItem>().FirstOrDefault(i => i.Loaded.Template.Id == previous)
                ?? (TemplateList.Items.Count > 0 ? TemplateList.Items[0] : null);
        }
        catch (Exception ex)
        {
            SourceText.Text = "Templates could not be loaded. " + ex.Message;
        }
        finally
        {
            ReloadButton.IsEnabled = true;
        }
    }

    private async void Reload_Click(object sender, RoutedEventArgs e) => await LoadAsync();

    private void TemplateList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        ChartList.Items.Clear();
        if (TemplateList.SelectedItem is not TemplateListItem item)
        {
            DetailName.Text = "";
            DetailDescription.Text = "";
            ApplyButton.IsEnabled = false;
            return;
        }

        DetailName.Text = item.Name;
        DetailDescription.Text = item.Loaded.Template.Description;
        foreach (var chart in item.Loaded.Template.Charts)
        {
            var counters = chart.Counters.Select(c =>
            {
                var text = c.Display;
                if (c.Aggregate is { } aggregate)
                    text += " · cluster " + aggregate.Mode switch
                    {
                        AggregateMode.Sum => "sum",
                        AggregateMode.WeightedAverage => "average weighted by " + aggregate.WeightCounter,
                        _ => "average"
                    };
                if (c.Optional)
                    text += " · optional";
                return text;
            });
            ChartList.Items.Add(new TemplateChartItem(chart.Title, string.Join("\n", counters)));
        }

        ApplyButton.IsEnabled = TargetBox.Items.Count > 0;
    }

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (TemplateList.SelectedItem is not TemplateListItem item || TargetBox.SelectedValue is not string target)
            return;
        ApplyButton.IsEnabled = false;
        ResultText.Text = "Checking which counters exist on the target machines…";
        try
        {
            ResultText.Text = await _vm.ApplyTemplateAsync(item.Loaded.Template, target);
        }
        catch (Exception ex)
        {
            ResultText.Text = "The template could not be applied. " + ex.Message;
        }
        finally
        {
            ApplyButton.IsEnabled = true;
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}

/// <summary>GET-only downloader for template JSON. Sends nothing but the request itself.</summary>
public sealed class HttpTemplateDownloader : ITemplateDownloader
{
    private static readonly HttpClient Client = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = true }) { Timeout = TimeSpan.FromSeconds(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("PerfMonNext");
        return client;
    }

    public async Task<string?> GetStringAsync(string url, CancellationToken cancellationToken)
    {
        if (!url.StartsWith(TemplateLibraryLoader.BaseUrl, StringComparison.Ordinal))
            throw new InvalidOperationException("Templates are only downloaded from " + TemplateLibraryLoader.BaseUrl);
        using var response = await Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            return null;
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is long length && length > TemplateSchema.MaxBytes)
            throw new TemplateFormatException("The file is larger than " + TemplateSchema.MaxBytes / 1024 + " KB.");
        var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (System.Text.Encoding.UTF8.GetByteCount(text) > TemplateSchema.MaxBytes)
            throw new TemplateFormatException("The file is larger than " + TemplateSchema.MaxBytes / 1024 + " KB.");
        return text;
    }
}
