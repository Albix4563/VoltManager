using System.IO;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using VoltManager.Models;
using VoltManager.Services;

namespace VoltManager.Bridge;

internal sealed class LauncherDropHandler(App app, string widgetType, Action<string, object> pushEvent)
{
    internal bool TryHandle(string json, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("kind", out var kind) ||
                kind.ValueKind != JsonValueKind.String ||
                !string.Equals(kind.GetString(), "launcherDropFiles", StringComparison.Ordinal))
                return false;
        }
        catch
        {
            return false;
        }

        // Only the bundled widget page may add launchers, never a navigated-to document.
        string source;
        try { source = e.Source ?? ""; }
        catch { source = ""; }
        if (!WebViewNavigationPolicy.IsTrustedAppUri(source))
        {
            Logger.Warn("Launcher drop ignored from unexpected source: " + source);
            return true;
        }

        string category = string.Equals(widgetType, "apps", StringComparison.OrdinalIgnoreCase) ? "apps" : "games";
        int added = 0;
        int duplicates = 0;
        int rejected = 0;
        bool limitReached = false;

        try
        {
            foreach (object additionalObject in e.AdditionalObjects)
            {
                if (additionalObject is not CoreWebView2File file)
                {
                    rejected++;
                    continue;
                }

                string path;
                try { path = Path.GetFullPath(file.Path); }
                catch
                {
                    rejected++;
                    continue;
                }
                if (!LauncherSettings.IsAllowedCustomPath(path) || !File.Exists(path))
                {
                    rejected++;
                    continue;
                }

                string? persistedPath = app.Launchers.ShortcutStore.PersistDropped(path);
                if (persistedPath == null)
                {
                    rejected++;
                    continue;
                }
                path = persistedPath;

                var current = app.Settings.ReadSnapshot.Launcher.CustomApps;
                string id = LauncherSettings.CustomIdFor(path);
                if (current.Any(app => string.Equals(app.Id, id, StringComparison.OrdinalIgnoreCase)))
                {
                    duplicates++;
                    continue;
                }
                if (current.Count(app => string.Equals(
                        LauncherSettings.NormalizeCategory(app.Category), category, StringComparison.Ordinal)) >= LauncherSettings.MaxPerCategory)
                {
                    limitReached = true;
                    break;
                }

                try
                {
                    app.Launchers.AddCustomFromDrop(path, category);
                    added++;
                }
                catch (InvalidOperationException ex) when (ex.Message == LauncherDiscoveryService.LimitReachedMessage)
                {
                    limitReached = true;
                    break;
                }
                catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
                {
                    rejected++;
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Error("Launcher drop failed", ex);
        }

        if (added > 0)
            app.Launchers.NotifyChanged();
        pushEvent(BridgeEventNames.LauncherDropResult, new { added, duplicates, rejected, limitReached });
        return true;
    }
}
