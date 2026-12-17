using System.IO;

namespace VoltManager.Tests;

public class ThemeStartupThemeContrastTests
{
    [Theory]
    [InlineData("MainWindow.xaml.cs", "index.html")]
    [InlineData("WidgetWindow.xaml.cs", "widgets.html")]
    public void Every_host_navigation_bootstraps_the_persisted_mode(string file, string document)
    {
        string host = LocateRepoFile("src", "VoltManager", file);
        Assert.Contains("appearanceMode=", host);
        Assert.Contains("Settings.CurrentAppearanceMode", host);
        string html = LocateRepoFile("src", "VoltManager", "wwwroot", document);
        Assert.Contains("js/theme.js", html[..html.IndexOf("</head>", StringComparison.Ordinal)]);
        Assert.Contains("data-appearance-mode=\"dark\"", html);
    }

    [Fact]
    public void Covered_widget_replays_latest_mode_and_material_on_resume_without_navigation()
    {
        var host = LocateRepoFile("src", "VoltManager", "WidgetWindow.xaml.cs");
        int visible = host.IndexOf("_bridge?.SetSurfaceVisible(active)", StringComparison.Ordinal);
        Assert.True(visible >= 0 && visible < host.IndexOf("ResumeWebView();", visible, StringComparison.Ordinal));
        int start = host.IndexOf("private void ResumeWebView()", StringComparison.Ordinal);
        var resume = host[start..host.IndexOf("private void OnCpuAutomationStateChanged", start, StringComparison.Ordinal)];
        Assert.Contains("BridgeEventNames.ThemeChanged, _context.Theme.GetWebTheme()", resume);
        Assert.Contains("PushAppearanceEvent();", resume);
        Assert.DoesNotContain(".Navigate(", resume);
    }

    [Fact]
    public void Theme_retry_publishes_final_material_once_if_solid_fallback_changes()
    {
        string host = LocateRepoFile("src", "VoltManager", "WidgetWindow.xaml.cs");
        int start = host.IndexOf("internal void ApplyTheme(ThemeWebState", StringComparison.Ordinal);
        var retry = host[start..host.IndexOf("private void SetWebViewBackgroundForAppearance", start, StringComparison.Ordinal)];
        int before = retry.IndexOf("previousMaterial = _appearance.Material;", StringComparison.Ordinal);
        int apply = retry.IndexOf("ApplyNativeAppearanceSafe(pushFallbackToWeb: false);", StringComparison.Ordinal);
        int compare = retry.IndexOf("if (_appearance.Material != previousMaterial)", StringComparison.Ordinal);
        int publish = retry.IndexOf("PushAppearanceEvent();", StringComparison.Ordinal);
        Assert.True(before >= 0 && before < apply && apply < compare && compare < publish,
            "Compare both outcomes after the DWM retry: solid-to-acrylic recovery and acrylic-to-solid fallback.");
        Assert.Equal(publish, retry.LastIndexOf("PushAppearanceEvent();", StringComparison.Ordinal));
    }

    private static string LocateRepoFile(params string[] pathParts)
    {
        string? directory = AppContext.BaseDirectory;
        while (directory != null)
        {
            string candidate = Path.Combine(new[] { directory }.Concat(pathParts).ToArray());
            if (File.Exists(candidate))
                return File.ReadAllText(candidate);

            directory = Directory.GetParent(directory)?.FullName;
        }

        throw new FileNotFoundException("Could not locate " + string.Join('/', pathParts));
    }
}
