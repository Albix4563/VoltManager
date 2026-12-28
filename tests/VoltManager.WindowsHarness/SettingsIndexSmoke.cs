using System.Diagnostics;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using VoltManager.Bridge;
using VoltManager.Models;

namespace VoltManager.WindowsHarness;

internal sealed partial class WebViewSurface
{
    public async Task<HarnessCheck> CheckSettingsIndexAsync(string wwwroot)
    {
        const string origin = "https://app.local/index.html";
        await ConfigureVirtualHostAsync("app.local", wwwroot,
            "document.addEventListener('securitypolicyviolation',()=>window.__indexCspViolation=true)");
        var core = _webView.CoreWebView2;
        var settings = new AppSettings { Language = "en", WelcomeCompleted = true, TourCompleted = true };
        var settingsReply = new { settings, startWithWindows = false, resolvedLanguage = "en", resolvedLocale = "en-US" };
        var waiting = new List<string>();
        var settingsRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var refused = new List<string>();
        bool holdSettings = true;
        int historyReads = 0;
        // Never attach the application's native dispatcher: only known bootstrap reads may succeed.
        void Reply(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            if (!Uri.TryCreate(e.Source, UriKind.Absolute, out var u) || u.GetLeftPart(UriPartial.Path) != origin) return;
            using var json = JsonDocument.Parse(e.WebMessageAsJson);
            var req = json.RootElement;
            if (req.ValueKind != JsonValueKind.Object || !req.TryGetProperty("method", out var method)
                || !req.TryGetProperty("id", out var idNode) || idNode.GetString() is not string id) return;
            if (method.GetString() == "getSettings" && holdSettings) {
                waiting.Add(id); settingsRequested.TrySetResult(); return;
            }
            object? result = method.GetString() switch {
                "getSettings" => settingsReply,
                "getSystemInfo" => new { hasBattery = false, appVersion = "1.0.521", ramTotalGb = 32 },
                "getWidgetsState" => settings.Widgets,
                "getLaunchers" or "getTopProcesses" or "listPowerPlans" => Array.Empty<object>(),
                "checkDefaultPlans" => new { allPresent = true, missing = Array.Empty<object>() },
                "findExtraPlans" => new { shouldPrompt = false, extras = Array.Empty<object>() },
                "getActivePlan" => new { plan = "balanced", name = "Balanced" },
                "getDisplayBrightness" => new { supported = false },
                "getEnergySuggestions" => new { suggestions = Array.Empty<object>() },
                "getActivePlanReason" or "getScheduledPowerAction" or "getAppPowerProfileStatus" or
                    "getGamingMode" or "getPowerSourcePlanState" or "getKeepAwakeState" => new { active = false },
                "getReleaseHistory" => new { status = "ok", releases = new[] { new { version = "9.8.7", notes = "Local history fixture" } } },
                "bridge.ping" => true,
                _ => null
            };
            if (result == null) refused.Add(method.GetString() ?? "(missing)");
            if (method.GetString() == "getReleaseHistory") historyReads++;
            core.PostWebMessageAsJson(result == null ? BridgeRpc.FormatFailure(id, "Not allowed by settings smoke") : BridgeRpc.FormatSuccess(id, result));
            if (method.GetString() == "bridge.ping" && req.TryGetProperty("payload", out var payload)
                && payload.TryGetProperty("uiSmoke", out var marker) && marker.GetString() == "settings-index-complete") drained.TrySetResult();
        }
        core.WebMessageReceived += Reply;
        try
        {
            await SetViewportAsync(1100, 700);
            await core.CallDevToolsProtocolMethodAsync("Emulation.setEmulatedMedia",
                """{"features":[{"name":"prefers-color-scheme","value":"dark"},{"name":"prefers-reduced-motion","value":"reduce"}]}""");
            await NavigateAsync(origin, dismissScriptDialogs: true);
            await settingsRequested.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await Until("window.Host?.available && window.VoltUiReorg?.ready && !window.__voltSettings", "real application boot before settings");
            // Same checked-in asset and post-navigation insertion as MainWindow.LoadUpdateSuspensionUi.
            await ExecuteAsync("""
                (()=>{const s=document.createElement('script'); s.dataset.updateSuspension='true';
                  s.onload=()=>s.dataset.smokeLoaded='true';
                  s.src=window.VM_ASSET_URL?window.VM_ASSET_URL('js/update-suspension.js'):'js/update-suspension.js';
                  document.head.appendChild(s);})()
                """);
            await Until("document.querySelector('script[data-update-suspension][data-smoke-loaded]') != null && !window.__voltSettings", "suspension script loaded before settings reply");
            holdSettings = false;
            foreach (string id in waiting) core.PostWebMessageAsJson(BridgeRpc.FormatSuccess(id, settingsReply));
            await Until("""
                !!window.__voltSettings && ['maintenance','updates'].every(group=>{
                    const lists=document.getElementById('vm-panel-settings-'+group)?.querySelectorAll('[data-vm-detail-list]');
                    return lists?.length===1 && lists[0].dataset.vmDetailList===group;
                }) && matchMedia('(prefers-color-scheme: dark)').matches && getComputedStyle(document.documentElement).colorScheme.includes('dark')
                """, "one real settings index in each maintenance and updates panel under the app's dark theme");
            await Click("#nav-list a[data-view=settings]");
            foreach (var (group, items) in new[] {
                ("updates", new[] { ("current", "btn-check-updates"), ("history", "vm-changelog-summary"), ("info", "vm-info-heading") }),
                ("maintenance", new[] { ("backup", "btn-export-settings"), ("auto", "btn-suspend-updates"), ("diagnostics", "btn-export-diagnostics") }) })
            {
                await Click("#vm-tab-settings-" + group);
                foreach (var (key, control) in items) {
                    await Click($"#vm-detail-tab-{group}-{key}");
                    await Until($$"""
                        (()=>{const group='{{group}}', key='{{key}}', list=document.querySelector(`[data-vm-detail-list="${group}"]`);
                          const tabs=[...list.querySelectorAll('[role=tab]')], panel=document.getElementById(`vm-detail-panel-${group}-${key}`);
                          return tabs.length===3 && tabs.every(t=>{const p=document.getElementById(t.getAttribute('aria-controls'));
                            const selected=t.id===`vm-detail-tab-${group}-${key}`;
                            return p?.getAttribute('aria-labelledby')===t.id && p.checkVisibility()===selected &&
                              t.getAttribute('aria-selected')===String(selected) && (t.tabIndex===0)===selected;}) &&
                            !!panel?.querySelector('#{{control}}')?.checkVisibility();})()
                        """, $"{group}/{key}: one selected, correctly linked, visible detail with its real control");
                }
            }
            await Until("document.querySelectorAll('#pref-update-suspension').length===1 && !!document.querySelector('#vm-detail-panel-maintenance-auto #pref-update-suspension #btn-suspend-updates')", "exactly one suspension under automatic updates");
            foreach (var (hash, panel) in new[] { ("settings/info", "info"), ("changelog", "history") }) {
                await ExecuteAsync($"location.hash='{hash}'");
                await Until($"document.getElementById('vm-detail-panel-updates-{panel}').checkVisibility()", $"deep link #{hash}");
            }
            foreach (var (query, entry, focus) in new[] { ("Information", "info", "vm-info-heading"), ("Changelog", "changelog", "vm-changelog-summary") }) {
                await PressKeyAsync("k", "KeyK", 75, 2);
                await Until("document.activeElement?.id==='vm-global-search-input'", "global search has keyboard focus");
                await core.CallDevToolsProtocolMethodAsync("Input.insertText", JsonSerializer.Serialize(new { text = query }));
                await Click("#vm-search-option-settings-" + entry);
                await Until($"document.activeElement.id==='{focus}' && document.activeElement.checkVisibility()", $"search {query} focused real visible content");
            }
            await Until("document.getElementById('vm-changelog-disclosure').open && document.getElementById('changelog-list').innerText.includes('Local history fixture')", "expanded native history loaded the fixture");
            await Click("#vm-detail-tab-updates-current");
            foreach (string channel in new[] { "dev", "preview" }) {
                await ExecuteAsync($"(()=>{{const select=document.getElementById('update-channel-select'); select.value='{channel}'; select.dispatchEvent(new Event('change',{{bubbles:true}}))}})()");
                await Until("document.getElementById('channel-warn-confirm').checkVisibility() && document.activeElement.id==='channel-warn-confirm'", $"{channel} confirmation opened");
                await PressKeyAsync("Escape", "Escape", 27);
                await Until("!document.getElementById('channel-warn-overlay').checkVisibility() && document.getElementById('update-channel-select').value==='stable' && window.__voltSettings.get().autoUpdates.updateChannel==='stable'", $"Escape cancelled {channel} without changing channel");
            }
            // Acknowledged, same-document message fence; zero calls can't pass with a broken bridge.
            await ExecuteAsync("void Host.call('bridge.ping',{uiSmoke:'settings-index-complete'})");
            await drained.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Until("!window.__indexCspViolation", "no CSP violations");
            return new HarnessCheck("ui_smoke_settings_index", historyReads > 0 && refused.Count == 0 ? "passed" : "failed",
                $"6 detail tabs and visibility, delayed settings + WPF script, history/about focus, Dev/Preview Escape; history reads={historyReads}; refused RPCs=[{string.Join(", ", refused)}]");
        }
        finally { core.WebMessageReceived -= Reply; }

        async Task Until(string expression, string description)
        {
            var timer = Stopwatch.StartNew();
            do {
                if (await ExecuteAsync(expression).WaitAsync(TimeSpan.FromSeconds(5)) == "true") return;
                await Task.Delay(30);
            } while (timer.Elapsed < TimeSpan.FromSeconds(5));
            throw new InvalidOperationException($"Settings smoke: {description}; refused RPCs=[{string.Join(", ", refused)}]");
        }

        async Task Click(string selector)
        {
            string target = JsonSerializer.Serialize(selector);
            await Until($$"""
                (()=>{const e=document.querySelector({{target}}); if (!e?.checkVisibility()) return false;
                  e.scrollIntoView({block:'center', inline:'nearest', behavior:'instant'}); const r=e.getBoundingClientRect();
                  return e.contains(document.elementFromPoint(r.x+r.width/2,r.y+r.height/2));})()
                """, "visible pointer target " + selector);
            using var point = JsonDocument.Parse(await ExecuteAsync($"(()=>{{const r=document.querySelector({target}).getBoundingClientRect(); return [r.x+r.width/2,r.y+r.height/2]}})()"));
            var x = point.RootElement[0].GetDouble(); var y = point.RootElement[1].GetDouble();
            foreach (var type in new[] { "mousePressed", "mouseReleased" })
                await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", JsonSerializer.Serialize(new { type, x, y, button = "left", clickCount = 1 }));
        }
    }
}
