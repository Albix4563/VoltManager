using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using VoltManager.Models;
using VoltManager.Features.Gaming;
using VoltManager.Features.Monitoring;
using VoltManager.Features.Power;
using VoltManager.Host;
using VoltManager.WebView;

namespace VoltManager.WindowsHarness;

internal static partial class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var options = HarnessOptions.Parse(args);
        Directory.CreateDirectory(options.OutputDirectory);

        if (options.Mode == "tray-lifecycle")
            return TrayLifecycleSmoke.Run(options, args);
        if (options.Mode == "synthetic-cpu")
            return RunSyntheticCpu(options);
        if (options.Mode == "app-proxy")
            return RunAppProxy(options);
        if (options.Mode == "graphics-benchmark")
            return RunGraphicsBenchmark(options);
        if (options.Mode == "app-benchmark")
            return AppBenchmarkRunner.Run(options);
        if (options.Mode == "startup-benchmark")
            return StartupBenchmarkRunner.Run(options);
        if (options.Mode == "soak")
            return SoakRunner.Run(options);

        var results = new HarnessReport
        {
            StartedAtUtc = DateTime.UtcNow,
            Machine = Environment.MachineName,
            Os = Environment.OSVersion.VersionString,
            Runtime = Environment.Version.ToString(),
            Commit = TryGitCommit(),
        };

        if (options.Mode == "ui-smoke")
        {
            RunUiSmokeChecks(results, options);
        }
        else
        {
            RunDeterministicChecks(results, options);
            if (options.Mode is "webview" or "all")
                RunWebViewChecks(results, options);
        }

        results.CompletedAtUtc = DateTime.UtcNow;
        WriteReport(results, options.OutputDirectory);
        return results.Checks.Any(check => check.Status == "failed") ? 1 : 0;
    }

    private static void RunDeterministicChecks(HarnessReport report, HarnessOptions options)
    {
        string isolatedRoot = Path.Combine(options.OutputDirectory, "isolated-appdata");
        Environment.SetEnvironmentVariable(ValidationEnvironment.RootVariable, isolatedRoot);
        Environment.SetEnvironmentVariable(ValidationEnvironment.SuppressPowerVariable, "1");

        AddCheck(report, "isolated_appdata", () =>
            Path.GetFullPath(ValidationEnvironment.ApplicationDataRoot) == Path.GetFullPath(isolatedRoot),
            ValidationEnvironment.ApplicationDataRoot);

        AddCheck(report, "power_actions_suppressed", () =>
            ValidationEnvironment.SuppressPowerChanges
            && PowerPlanService.IsMutatingPowercfg("/setactive 381b4222-f694-41f0-9685-ff5bb260df2e")
            && !PowerPlanService.IsMutatingPowercfg("/getactivescheme"),
            "mutating powercfg calls are classified while read-only calls remain allowed");

        SoakAnalyzerChecks.Add(report);
        AddCheck(report, "hardware_renderer_identification", BenchmarkEvidenceChecks.RendererIdentification,
            "Missing, masked and software adapter strings cannot certify native GPU hardware.");
        AddCheck(report, "cpu_same_identity_intervals", BenchmarkEvidenceChecks.CpuIntervals,
            "Only complete PID/lifetime intervals can produce a tree CPU value, including zero.");
        AddCheck(report, "memory_and_live_targets", BenchmarkEvidenceChecks.MemoryAndTargets,
            "The original root and app must exist; each memory metric requires the complete group.");
        AddCheck(report, "private_working_set_current_owners", BenchmarkEvidenceChecks.PrivateWorkingSetOwners,
            "Counter names resolve to current PID/lifetime, not another same-named process.");
        AddCheck(report, "gpu_target_sample_coverage", TargetGpuCounters.CheckAccounting,
            "No matching PID, failing counter or invalid value is not a measured zero; partial coverage is explicit.");
        AddCheck(report, "startup_monotonic_marker_validation", () =>
            StartupBenchmarkRunner.VerifyMarkerCalculation(options.OutputDirectory),
            "session PID and monotonic launch correlation, incomplete/out-of-order readiness rejected");

        string swift = WebViewRuntimeOptions.BrowserArguments(WebViewRendererVariant.SwiftShader);
        string hardware = WebViewRuntimeOptions.BrowserArguments(WebViewRendererVariant.HardwareDefault);
        AddCheck(report, "renderer_variants_are_benchmark_only_and_isolated", () =>
            swift.Contains("--use-angle=swiftshader", StringComparison.Ordinal)
            && !hardware.Contains("swiftshader", StringComparison.OrdinalIgnoreCase)
            && CommonArgumentsEquivalent(swift, hardware),
            "hardware variant differs only by the SwiftShader/ANGLE selection switches");

        try
        {
            using var vram = new VramCounterProvider();
            VramMemorySnapshot sample = new();
            bool ready = SpinWait.SpinUntil(() =>
            {
                sample = vram.Read(force: true);
                return sample.Available;
            }, TimeSpan.FromSeconds(5));
            report.Checks.Add(sample.Available
                ? new HarnessCheck("vram_real_counters", "passed",
                    $"{sample.Adapters.Count} dedicated adapter sample(s), max {sample.PressurePercent:0.0}%")
                : new HarnessCheck("vram_real_counters", "not_verified",
                    ready
                        ? "GPU Adapter Memory/DXGI sample became available without valid dedicated adapters"
                        : "GPU Adapter Memory/DXGI dedicated-memory samples unavailable after 5 seconds"));
        }
        catch (Exception ex)
        {
            report.Checks.Add(new HarnessCheck("vram_real_counters", "not_verified", ex.Message));
        }

        AddCheck(report, "harness_trusted_executable_paths", () =>
        {
            ProcessStartInfo? notepadPsi = null;
            try
            {
                _ = AppBenchmarkRunner.StartFocusHelper(psi =>
                {
                    notepadPsi = psi;
                    return null;
                });
                return false;
            }
            catch (InvalidOperationException)
            {
                // Atteso quando il launcher sintetico restituisce null senza avviare notepad.exe reale.
            }

            string expectedNotepad = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.System),
                "notepad.exe");
            bool notepadOk = notepadPsi != null
                && string.Equals(notepadPsi.FileName, expectedNotepad, StringComparison.OrdinalIgnoreCase)
                && notepadPsi.UseShellExecute;

            string dotnetResolved = ResolveDotnetExecutablePath(
                processPath: @"C:\Custom\VoltManager.WindowsHarness.exe",
                runtimeDirectory: @"C:\TrustedDotnet\shared\Microsoft.NETCore.App\8.0.11\",
                programFiles: @"C:\Program Files",
                fileExists: path => string.Equals(path, @"C:\TrustedDotnet\dotnet.exe", StringComparison.OrdinalIgnoreCase));
            bool dotnetOk = string.Equals(dotnetResolved, @"C:\TrustedDotnet\dotnet.exe", StringComparison.OrdinalIgnoreCase);

            string? gitMissing = ResolveTrustedGitExecutablePath(
                programFiles: @"C:\Program Files",
                programFilesX86: @"C:\Program Files (x86)",
                fileExists: _ => false);
            string? gitFound = ResolveTrustedGitExecutablePath(
                programFiles: @"C:\Program Files",
                programFilesX86: @"C:\Program Files (x86)",
                fileExists: path => string.Equals(path, @"C:\Program Files\Git\cmd\git.exe", StringComparison.OrdinalIgnoreCase));
            bool gitOk = gitMissing == null
                && string.Equals(gitFound, @"C:\Program Files\Git\cmd\git.exe", StringComparison.OrdinalIgnoreCase);

            return notepadOk && dotnetOk && gitOk;
        }, "harness notepad, dotnet, and git executable resolution uses trusted absolute paths without PATH");
    }

    private static void RunWebViewChecks(HarnessReport report, HarnessOptions options)
    {
        if (!Environment.UserInteractive)
        {
            report.Checks.Add(new HarnessCheck("webview_interactive", "not_verified",
                "Windows session is not interactive"));
            return;
        }

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        Exception? failure = null;
        var completed = new ManualResetEventSlim();
        app.Dispatcher.BeginInvoke(async () =>
        {
            try { await RunWebViewChecksAsync(report, options); }
            catch (Exception ex) { failure = ex; }
            finally
            {
                completed.Set();
                app.Shutdown();
            }
        });
        app.Run();
        completed.Wait();

        if (failure != null)
            report.Checks.Add(new HarnessCheck("webview_interactive", "failed", failure.ToString()));
    }

    private static void RunUiSmokeChecks(HarnessReport report, HarnessOptions options)
    {
        string isolatedRoot = Path.Combine(options.OutputDirectory, "isolated-appdata");
        Environment.SetEnvironmentVariable(ValidationEnvironment.RootVariable, isolatedRoot);
        Environment.SetEnvironmentVariable(ValidationEnvironment.SuppressPowerVariable, "1");
        Environment.SetEnvironmentVariable(ValidationEnvironment.RendererVariable, "swiftshader");

        AddCheck(report, "ui_smoke_validation_isolation", () =>
            Path.GetFullPath(ValidationEnvironment.ApplicationDataRoot) == Path.GetFullPath(isolatedRoot)
            && ValidationEnvironment.SuppressPowerChanges
            && ValidationEnvironment.RendererVariant == WebViewRendererVariant.SwiftShader,
            "isolated appdata, suppressed power mutations, SwiftShader renderer");

        if (!Environment.UserInteractive)
        {
            report.Checks.Add(new HarnessCheck("ui_smoke_webview", "failed",
                "WebView2 UI smoke requires an interactive Windows session"));
            return;
        }

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        Exception? failure = null;
        var completed = new ManualResetEventSlim();
        app.Dispatcher.BeginInvoke(async () =>
        {
            try { await RunUiSmokeChecksAsync(report, options); }
            catch (Exception ex) { failure = ex; }
            finally
            {
                completed.Set();
                app.Shutdown();
            }
        });
        app.Run();
        completed.Wait();

        if (failure != null)
            report.Checks.Add(new HarnessCheck("ui_smoke_webview", "failed", failure.ToString()));
    }

    private static async Task RunUiSmokeChecksAsync(HarnessReport report, HarnessOptions options)
    {
        report.Checks.AddRange(await WebViewSurface.CheckBuildCacheAsync(options.OutputDirectory));
        string profileRoot = Path.Combine(options.OutputDirectory, "ui-smoke-profile");
        Directory.CreateDirectory(profileRoot);
        var environment = await CoreWebView2Environment.CreateAsync(null, profileRoot,
            new CoreWebView2EnvironmentOptions(
                WebViewRuntimeOptions.BrowserArguments(WebViewRendererVariant.SwiftShader)));

        string theme = ReadRepositoryText("src", "VoltManager", "wwwroot", "js", "theme.js");
        string html = "<!doctype html><html data-theme-color=\"blue\"><head><meta charset=\"utf-8\"></head><body>" +
            "<script>window.__voltSmokeErrors=[];" +
            "window.addEventListener('error',e=>window.__voltSmokeErrors.push(String(e.message||e.error||'error')));" +
            "window.addEventListener('unhandledrejection',e=>window.__voltSmokeErrors.push(String(e.reason||'rejection')));</script>" +
            "<script>" + EscapeInlineScript(theme) + "</script></body></html>";

        await using var surface = new WebViewSurface(environment, "ui-smoke");
        await surface.OpenHtmlAsync(html);

        const string probeScript = """
            (() => {
              const palette = {
                background:'#101010', surface:'#202020', surfaceElevated:'#303030', border:'#404040',
                text:'#ffffff', mutedText:'#aaaaaa', primary:'#ff0000', secondary:'#cc0000',
                hover:'#ee0000', onPrimary:'#000000'
              };
              const applied = window.VoltTheme.apply('black', palette);
              return {
                applied,
                theme: document.documentElement.dataset.themeColor,
                accent: getComputedStyle(document.documentElement).getPropertyValue('--vm-accent').trim(),
                errors: window.__voltSmokeErrors.slice()
              };
            })()
            """;
        string json = await surface.ExecuteAsync(probeScript).WaitAsync(TimeSpan.FromSeconds(10));
        var probe = JsonSerializer.Deserialize<UiSmokeProbe>(json, CaseInsensitiveJsonOptions);
        bool passed = probe is not null
            && probe.Applied == "black" && probe.Theme == "black" && probe.Accent == "#ff0000"
            && probe.Errors.Length == 0;
        report.Checks.Add(new HarnessCheck("ui_smoke_webview", passed ? "passed" : "failed",
            probe is null
                ? "WebView2 returned no probe result"
                : $"theme={probe.Theme}; accent={probe.Accent}; errors={probe.Errors.Length}"));

        string wwwroot = Path.Combine(Directory.GetCurrentDirectory(), "src", "VoltManager", "wwwroot");
        if (!Directory.Exists(wwwroot))
            throw new DirectoryNotFoundException("Required UI smoke wwwroot was not found: " + wwwroot);

        const string cspListenerScript = """
            document.addEventListener('securitypolicyviolation', e => (window.__vmCspViolations ||= []).push(e.violatedDirective + ' ' + e.blockedURI));
            """;
        await surface.ConfigureVirtualHostAsync("app.local", wwwroot, cspListenerScript);

        var cspViolations = new List<string>();
        var cspMetaMissing = new List<string>();
        foreach (string page in new[] { "index.html" })
        {
            await surface.NavigateAsync("https://app.local/" + page, dismissScriptDialogs: true);
            await Task.Delay(TimeSpan.FromSeconds(2));
            const string cspProbeScript = """
                (() => ({
                  metaPresent: !!document.querySelector('meta[http-equiv="Content-Security-Policy"]'),
                  violations: (window.__vmCspViolations || []).slice()
                }))()
                """;
            string cspJson = await surface.ExecuteAsync(cspProbeScript).WaitAsync(TimeSpan.FromSeconds(10));
            var cspProbe = JsonSerializer.Deserialize<UiSmokeCspProbe>(cspJson, CaseInsensitiveJsonOptions);
            if (cspProbe is null || !cspProbe.MetaPresent)
                cspMetaMissing.Add(page);
            if (cspProbe is not null)
                cspViolations.AddRange(cspProbe.Violations.Select(violation => $"{page}: {violation}"));
            try
            {
                await CheckTopbarResizeAsync(surface, report);
                try { report.Checks.Add(await surface.CheckScheduledActionsAsync()); }
                catch (Exception ex) { report.Checks.Add(new HarnessCheck("ui_smoke_scheduled_actions", "failed", ex.ToString())); }
            }
            finally { await surface.ClearViewportAsync().WaitAsync(TimeSpan.FromSeconds(10)); }
        }

        // A separate surface has its inert native reply handler in place before the real document boots.
        await using var settingsSurface = new WebViewSurface(environment, "settings-index");
        try { report.Checks.Add(await settingsSurface.CheckSettingsIndexAsync(wwwroot)); }
        catch (Exception ex) { report.Checks.Add(new HarnessCheck("ui_smoke_settings_index", "failed", ex.Message)); }

        bool cspPassed = cspMetaMissing.Count == 0 && cspViolations.Count == 0;
        string firstViolations = cspViolations.Count == 0
            ? "none"
            : string.Join(" | ", cspViolations.Take(4));
        report.Checks.Add(new HarnessCheck("ui_smoke_csp", cspPassed ? "passed" : "failed",
            $"violations={cspViolations.Count}; metaMissing={(cspMetaMissing.Count == 0 ? "none" : string.Join(",", cspMetaMissing))}; " +
            $"first={firstViolations}"));
    }

    private static async Task CheckTopbarResizeAsync(WebViewSurface surface, HarnessReport report)
    {
        const string probe = """
            (() => {
              const nav = document.getElementById('side-nav');
              const main = document.getElementById('app-main');
              const navWrap = nav?.querySelector('.vm-nav-wrap');
              const context = nav?.querySelector('.side-nav__context');
              const actions = nav?.querySelector('.side-nav__actions');
              if (!nav || !main || !navWrap || !actions) {
                return { error: 'missing shell elements', nav: !!nav, main: !!main, navWrap: !!navWrap, actions: !!actions };
              }
              const hitTestable = el => {
                const r = el.getBoundingClientRect();
                if (r.width <= 0 || r.height <= 0) return false;
                const x = r.left + r.width / 2, y = r.top + r.height / 2;
                const hit = document.elementFromPoint(x, y);
                return !!hit && el.contains(hit);
              };
              const inBox = (r, box) => r.left >= box.left - 1 && r.right <= box.right + 1 && r.top >= box.top - 1 && r.bottom <= box.bottom + 1;
              const isVisibleEl = el => {
                if (!el || el.getClientRects().length === 0) return false;
                const s = getComputedStyle(el);
                if (s.display === 'none' || s.visibility === 'hidden' || parseFloat(s.opacity) <= 0) return false;
                const r = el.getBoundingClientRect();
                return r.width > 1 && r.height > 1;
              };
              const isSrOnly = el => {
                const s = getComputedStyle(el);
                return s.position === 'absolute' && parseFloat(s.width) <= 2 && parseFloat(s.height) <= 2;
              };

              const navRect = nav.getBoundingClientRect();
              const mainRect = main.getBoundingClientRect();
              const navWrapRect = navWrap.getBoundingClientRect();
              const actionsRect = actions.getBoundingClientRect();

              const horizontal = getComputedStyle(nav).flexDirection === 'row'
                && navRect.top >= -1 && navRect.left >= -1 && navRect.right <= innerWidth + 1
                && navRect.width >= innerWidth - 1 && navRect.height > 0 && navRect.height <= 48;
              const mainBelowNav = mainRect.top >= navRect.bottom - 1
                && mainRect.left >= -1 && mainRect.right <= innerWidth + 1;

              const links = [...nav.querySelectorAll('#nav-list > li > a[data-view]')]
                .filter(link => link.getClientRects().length > 0);
              const visibleViews = links.map(link => link.dataset.view);
              const visibleSectionLabels = [...nav.querySelectorAll('#nav-list > li.nav-section-label')]
                .filter(row => row.getClientRects().length > 0).length;
              const linkBounds = links.map(link => link.getBoundingClientRect());
              const nonOverlapping = linkBounds.every((r, i) =>
                r.width > 0 && r.height > 0 && (i === 0 || r.left >= linkBounds[i - 1].right - 1));
              const linksInsideNav = linkBounds.every(r => inBox(r, navRect) && inBox(r, navWrapRect));
              const linksReachable = links.every(hitTestable);
              const blankLinks = links.filter(link => {
                const icon = link.querySelector('.material-symbols-outlined');
                const label = link.querySelector('.nav-item__label');
                const hasIcon = isVisibleEl(icon);
                const hasLabel = isVisibleEl(label) && !isSrOnly(label);
                return !hasIcon && !hasLabel;
              }).map(link => link.dataset.view);
              const activeLink = links.find(link => link.classList.contains('text-secondary-container'));
              const activeAriaCurrent = !!activeLink && activeLink.getAttribute('aria-current') === 'page';

              const expectedActions = ['btn-monitoring-toggle', 'btn-sidebar-toggle', 'btn-minimize-tray']
                .filter(id => id !== 'btn-sidebar-toggle' || innerWidth > 560);
              const actionEls = expectedActions.map(id => document.getElementById(id));
              const actionStatus = expectedActions.map((id, i) => {
                const el = actionEls[i];
                if (!el) return { id, ok: false, reason: 'missing' };
                const r = el.getBoundingClientRect();
                const accessibleName = (el.getAttribute('aria-label') || el.innerText || '').trim();
                const visible = isVisibleEl(el);
                const inside = inBox(r, navRect);
                const hit = hitTestable(el);
                const named = accessibleName.length > 0;
                return { id, ok: visible && inside && hit && named, visible, inside, hit, named, left: r.left, right: r.right };
              });
              const actionBounds = actionEls.filter(Boolean).map(el => el.getBoundingClientRect());
              const actionsNonOverlapping = actionBounds.length === expectedActions.length
                && actionsRect.left >= navWrapRect.right - 1
                && actionBounds.every((r, i) => i === 0 || r.left >= actionBounds[i - 1].right - 1);
              const actionsReachable = actionsNonOverlapping && actionStatus.every(a => a.ok);

              const centerY = r => (r.top + r.bottom) / 2;
              const centered = links.every(el => {
                const icon = el.querySelector('.material-symbols-outlined');
                const label = el.querySelector('.nav-item__label');
                const nearCenter = n => Math.abs(centerY(n.getBoundingClientRect()) - centerY(navRect)) <= 1;
                return isVisibleEl(icon) && nearCenter(icon) && nearCenter(el)
                  && !!label?.textContent.trim() && (isSrOnly(label) || nearCenter(label));
              });
              const rightHandSide = [...actions.querySelectorAll('button, .vm-status-item')].filter(isVisibleEl);
              const rowOk = !!context && context.contains(document.getElementById('vm-top-plan'))
                && actions.contains(document.getElementById('vm-top-automation'))
                && !nav.querySelector('.side-nav__brand')
                && rightHandSide.every((el, i) => {
                    const r = el.getBoundingClientRect();
                    return inBox(r, navRect) && Math.abs(centerY(r) - centerY(navRect)) <= 1
                      && (!i || r.left >= rightHandSide[i-1].getBoundingClientRect().right - 1);
                });
              // The ordinary non-laptop fixture hides a chip. Stress the same live row
              // synchronously, restoring the original nodes before observers or paint run.
              const readableStatuses = (() => {
                const plan = document.getElementById('vm-top-plan');
                const chip = document.getElementById('vm-top-battery-chip');
                const battery = document.getElementById('vm-top-battery');
                const automation = document.getElementById('vm-top-automation');
                if (!plan || !chip || !battery || !automation) return false;
                const values = [plan, battery, automation];
                const originalText = values.map(el => el.textContent);
                const visibility = ['hidden', 'class', 'style', 'aria-hidden']
                  .map(key => [key, chip.getAttribute(key)]);
                try {
                  chip.hidden = false;
                  chip.setAttribute('aria-hidden', 'false');
                  chip.classList.remove('hidden');
                  chip.style.removeProperty('display');
                  plan.textContent = 'Sample long plan '.repeat(12);
                  battery.textContent = '100%';
                  automation.textContent = window.VoltUiReorg.t('state_inactive');
                  const fits = el => isVisibleEl(el) && el.scrollWidth <= el.clientWidth + 1;
                  const chips = values.map(el => el.parentElement.getBoundingClientRect());
                  const after = id => document.getElementById(id).getBoundingClientRect();
                  const before = after('btn-monitoring-toggle'), toggle = after('btn-sidebar-toggle');
                  return fits(battery) && fits(automation) && plan.clientWidth >= 40
                    && chips[0].left >= before.right - 1 && chips[2].right <= toggle.left + 1
                    && chips.every((r,i) => inBox(r, navRect) && inBox(values[i].getBoundingClientRect(),r)
                      && (i === 0 || r.left >= chips[i-1].right - 1))
                    && after('btn-minimize-tray').right <= navRect.right + 1;
                } finally {
                  values.forEach((el, i) => { el.textContent = originalText[i]; });
                  for (const [key, value] of visibility) {
                    if (value === null) chip.removeAttribute(key);
                    else chip.setAttribute(key, value);
                  }
                }
              })();
              const current = main.querySelector('.vm-reorg-view[aria-hidden="false"]');
              const viewWidth = current?.getBoundingClientRect().width || 0;
              const fluid = viewWidth > 0 && (innerWidth < 1920 || viewWidth >= innerWidth * .9);

              const noNavOverflow = nav.scrollHeight <= nav.clientHeight + 1
                && nav.scrollWidth <= nav.clientWidth + 1
                && navWrap.scrollWidth <= navWrap.clientWidth + 1;
              const noOverflow = document.documentElement.scrollWidth <= innerWidth;
              const collapsed = document.body.classList.contains('sidebar-collapsed')
                && nav.dataset.collapsed === 'true'
                && document.getElementById('btn-sidebar-toggle')?.getAttribute('aria-expanded') === 'false';
              const expanded = !document.body.classList.contains('sidebar-collapsed')
                && nav.dataset.collapsed === 'false'
                && document.getElementById('btn-sidebar-toggle')?.getAttribute('aria-expanded') === 'true';

              return {
                width: innerWidth, height: innerHeight, navHeight: Math.round(navRect.height * 10) / 10,
                horizontal, mainBelowNav, visibleViews, visibleSectionLabels,
                nonOverlapping, linksInsideNav, linksReachable, blankLinks, activeAriaCurrent,
                actionsReachable, actionsNonOverlapping, actionStatus, centered, rowOk, readableStatuses, viewWidth, fluid,
                noNavOverflow, noOverflow, collapsed, expanded,
                navScrollW: nav.scrollWidth, navClientW: nav.clientWidth,
                navWrapScrollW: navWrap.scrollWidth, navWrapClientW: navWrap.clientWidth,
                docScrollW: document.documentElement.scrollWidth
              };
            })()
            """;

        string[] expectedViews = ["overview", "monitoring", "power-plans", "automations", "settings"];
        bool LayoutPassed(JsonElement layout, int width, int height, bool expectCollapsed, string phase)
        {
            if (layout.ValueKind != JsonValueKind.Object)
                throw new InvalidOperationException($"Topbar probe returned {layout.ValueKind} at {width}x{height} ({phase}).");
            return !layout.TryGetProperty("error", out _)
            && TopbarViewport.WidthMatches(width, layout.GetProperty("width").GetInt32(), surface.HostScaleX)
            && layout.GetProperty("height").GetInt32() == height
            && layout.GetProperty("horizontal").GetBoolean()
            && layout.GetProperty("mainBelowNav").GetBoolean()
            && layout.GetProperty("visibleViews").EnumerateArray()
                .Select(view => view.GetString() ?? string.Empty)
                .SequenceEqual(expectedViews, StringComparer.Ordinal)
            && layout.GetProperty("visibleSectionLabels").GetInt32() == 0
            && layout.GetProperty("nonOverlapping").GetBoolean()
            && layout.GetProperty("linksInsideNav").GetBoolean()
            && layout.GetProperty("linksReachable").GetBoolean()
            && layout.GetProperty("blankLinks").GetArrayLength() == 0
            && layout.GetProperty("activeAriaCurrent").GetBoolean()
            && layout.GetProperty("actionsReachable").GetBoolean()
            && layout.GetProperty("rowOk").GetBoolean()
            && layout.GetProperty("readableStatuses").GetBoolean()
            && layout.GetProperty("centered").GetBoolean()
            && layout.GetProperty("fluid").GetBoolean()
            && layout.GetProperty("noNavOverflow").GetBoolean()
            && layout.GetProperty("noOverflow").GetBoolean()
            && layout.GetProperty(expectCollapsed ? "collapsed" : "expanded").GetBoolean();
        }

        // Check native client vs outer sizes, compact/expanded transitions and the wide layout.
        foreach (var (width, height) in new[] { (664, 420), (680, 460), (884, 560), (900, 600), (961, 700), (975, 700), (1100, 700), (1120, 700),
            (1121, 700), (1281, 800), (1440, 900), (1441, 900), (1920, 1080) })
        {
            await surface.SetViewportAsync(width, height).WaitAsync(TimeSpan.FromSeconds(10));
            string initJson = await surface.ExecuteAsync(
                "({ domCollapsed: document.body.classList.contains('sidebar-collapsed'), saved: localStorage.getItem('volt.sidebarCollapsed') })")
                .WaitAsync(TimeSpan.FromSeconds(10));
            using var initDoc = JsonDocument.Parse(initJson);
            if (initDoc.RootElement.ValueKind != JsonValueKind.Object)
                throw new InvalidOperationException($"Topbar initial-state probe returned {initDoc.RootElement.ValueKind} at {width}x{height}.");
            bool wasCollapsed = initDoc.RootElement.GetProperty("domCollapsed").GetBoolean();
            string? savedCollapsed = initDoc.RootElement.GetProperty("saved").GetString();
            try
            {
                if (wasCollapsed)
                    await surface.ExecuteAsync("document.getElementById('btn-sidebar-toggle')?.click()").WaitAsync(TimeSpan.FromSeconds(10));

                string expandedJson = await surface.ExecuteAsync(probe).WaitAsync(TimeSpan.FromSeconds(10));
                using var expandedResult = JsonDocument.Parse(expandedJson);
                bool expandedOk = LayoutPassed(expandedResult.RootElement, width, height, expectCollapsed: false, "expanded");

                await surface.ExecuteAsync("document.getElementById('btn-sidebar-toggle')?.click()").WaitAsync(TimeSpan.FromSeconds(10));
                string collapsedJson = await surface.ExecuteAsync(probe).WaitAsync(TimeSpan.FromSeconds(10));
                using var collapsedResult = JsonDocument.Parse(collapsedJson);
                bool collapsedOk = LayoutPassed(collapsedResult.RootElement, width, height, expectCollapsed: true, "collapsed");

                await surface.ExecuteAsync("document.getElementById('btn-sidebar-toggle')?.click()").WaitAsync(TimeSpan.FromSeconds(10));
                string restoredJson = await surface.ExecuteAsync(probe).WaitAsync(TimeSpan.FromSeconds(10));
                using var restoredResult = JsonDocument.Parse(restoredJson);
                bool restoredOk = LayoutPassed(restoredResult.RootElement, width, height, expectCollapsed: false, "restored");

                bool interaction = await CheckTopbarInteractionAsync(surface, width, height);
                bool passed = expandedOk && collapsedOk && restoredOk && interaction;
                report.Checks.Add(new HarnessCheck($"ui_smoke_topbar_{width}x{height}", passed ? "passed" : "failed",
                    $"hostScaleX={surface.HostScaleX}; interaction={interaction}; expandedOk={expandedOk}; collapsedOk={collapsedOk}; restoredOk={restoredOk}; expanded={expandedJson}; collapsed={collapsedJson}"));
            }
            finally
            {
                string restoreKey = savedCollapsed is null
                    ? "localStorage.removeItem('volt.sidebarCollapsed')"
                    : $"localStorage.setItem('volt.sidebarCollapsed',{JsonSerializer.Serialize(savedCollapsed)})";
                string target = wasCollapsed ? "true" : "false";
                await surface.ExecuteAsync(
                    $"(() => {{ if (document.body.classList.contains('sidebar-collapsed') !== {target}) document.getElementById('btn-sidebar-toggle')?.click(); {restoreKey}; }})()")
                    .WaitAsync(TimeSpan.FromSeconds(10));
            }
        }
    }

    private static async Task<bool> CheckTopbarInteractionAsync(WebViewSurface surface, int width, int height)
    {
        const string inspect = """
            (() => {
              const e=document.querySelector('#nav-list a[data-view="monitoring"]'), r=e.getBoundingClientRect();
              const styles=[getComputedStyle(e),getComputedStyle(e,'::before'),getComputedStyle(e,'::after')];
              return { x:r.x,y:r.y,w:r.width,h:r.height, hover:e.matches(':hover'),
                feedback:styles.map(s=>[s.color,s.backgroundColor,s.borderColor,s.boxShadow,s.opacity,s.backgroundImage]),
                // getAnimations() includes the transition on the target/pseudo, not arbitrary ancestors.
                bounded:e.getAnimations({subtree:true}).every(a=>a.effect.getComputedTiming().endTime <= 250) };
            })()
            """;
        await surface.MovePointerAsync(width - 1, height - 1);
        await Task.Delay(280); // Let the previous viewport's hover leave transition finish.
        using var neutral = JsonDocument.Parse(await surface.ExecuteAsync(inspect));
        var n = neutral.RootElement;
        await surface.MovePointerAsync(n.GetProperty("x").GetDouble() + n.GetProperty("w").GetDouble()/2,
            n.GetProperty("y").GetDouble() + n.GetProperty("h").GetDouble()/2);
        using var entering = JsonDocument.Parse(await surface.ExecuteAsync(inspect));
        await Task.Delay(280);
        using var hovered = JsonDocument.Parse(await surface.ExecuteAsync(inspect));
        var h = hovered.RootElement;
        await surface.ExecuteAsync("document.querySelector('#nav-list a[data-view=overview]').focus()");
        await surface.PressTabAsync();
        const string focus = """
            (() => { const e=document.querySelector('#nav-list a[data-view="monitoring"]'), s=getComputedStyle(e);
              return document.activeElement===e && e.matches(':focus-visible') &&
                ((s.outlineStyle!=='none' && parseFloat(s.outlineWidth)>0) || s.boxShadow!=='none'); })()
            """;
        return !n.GetProperty("hover").GetBoolean() && h.GetProperty("hover").GetBoolean()
            && n.GetProperty("feedback").GetRawText() != h.GetProperty("feedback").GetRawText()
            && entering.RootElement.GetProperty("bounded").GetBoolean() && h.GetProperty("bounded").GetBoolean()
            && new[] { "x","y","w","h" }.All(k => Math.Abs(n.GetProperty(k).GetDouble()-h.GetProperty(k).GetDouble()) < 0.6)
            && await surface.ExecuteAsync(focus) == "true";
    }

    private static string ReadRepositoryText(params string[] segments)
    {
        string path = Path.Combine(new[] { Directory.GetCurrentDirectory() }.Concat(segments).ToArray());
        if (!File.Exists(path))
            throw new FileNotFoundException("Required UI smoke asset was not found", path);
        return File.ReadAllText(path);
    }

    private static string EscapeInlineScript(string script)
        => script.Replace("</script", "<\\/script", StringComparison.OrdinalIgnoreCase);

    private static async Task RunWebViewChecksAsync(HarnessReport report, HarnessOptions options)
    {
        string root = Path.Combine(options.OutputDirectory, "webview-profile");
        Directory.CreateDirectory(root);
        var variant = options.Renderer == "hardware"
            ? WebViewRendererVariant.HardwareDefault
            : WebViewRendererVariant.SwiftShader;
        var env = await CoreWebView2Environment.CreateAsync(null, root,
            new CoreWebView2EnvironmentOptions(WebViewRuntimeOptions.BrowserArguments(variant)));

        using var first = new WebViewSurface(env, "dashboard");
        using var second = new WebViewSurface(env, "secondary");
        await first.OpenAsync();
        await second.OpenAsync();

        RunSyntheticFullscreenCoverageCheck(report, first, second);

        string backend = await first.ReadRendererAsync();
        bool software = !BenchmarkEvidence.IsHardware(backend);
        string backendStatus = variant == WebViewRendererVariant.HardwareDefault && software
            ? "not_verified"
            : "passed";
        report.Checks.Add(new HarnessCheck("webview_renderer_backend", backendStatus,
            $"requested={variant}; renderer={backend}"));

        var restoreLatencies = new List<double>();
        IReadOnlyList<Process> warmProcesses = AssociatedWebViewProcesses();
        int childCountBefore = warmProcesses.Count;
        long? warmMemory = BenchmarkEvidence.ReadPrivateBytesAndDispose(warmProcesses);
        for (int i = 0; i < options.Cycles; i++)
        {
            await first.SuspendAsync().WaitAsync(TimeSpan.FromSeconds(5));
            string live = await second.ExecuteAsync("String(++window.__ticks)").WaitAsync(TimeSpan.FromSeconds(5));
            if (string.IsNullOrWhiteSpace(live)) throw new InvalidOperationException("visible secondary surface stopped responding");

            var sw = Stopwatch.StartNew();
            await first.ResumeAsync();
            _ = await first.ExecuteAsync("document.body.dataset.resume=String(Date.now()); 'ok'")
                .WaitAsync(TimeSpan.FromSeconds(5));
            sw.Stop();
            restoreLatencies.Add(sw.Elapsed.TotalMilliseconds);
        }

        IReadOnlyList<Process> finalProcesses = AssociatedWebViewProcesses();
        int childCountAfter = finalProcesses.Count;
        long? finalMemory = BenchmarkEvidence.ReadPrivateBytesAndDispose(finalProcesses);
        string stability = childCountAfter > childCountBefore + 1 ? "failed"
            : warmMemory is not long warm || finalMemory is not long final ? "not_verified"
            : final - warm <= Math.Max(warm * 0.10, 20L * 1024 * 1024) ? "passed" : "failed";
        report.Checks.Add(new HarnessCheck("webview_suspend_resume_cycles", stability,
            $"cycles={options.Cycles}; restoreMaxMs={restoreLatencies.DefaultIfEmpty().Max():0.0}; " +
            $"children={childCountBefore}->{childCountAfter}; privateBytes={warmMemory?.ToString() ?? "n/a"}->{finalMemory?.ToString() ?? "n/a"}"));

        report.Metrics["restoreLatencyMeanMs"] = restoreLatencies.Count == 0 ? 0 : restoreLatencies.Average();
        report.Metrics["restoreLatencyP95Ms"] = Percentile(restoreLatencies, 0.95);
        if (warmMemory.HasValue) report.Metrics["webViewPrivateBytesWarm"] = warmMemory.Value;
        if (finalMemory.HasValue) report.Metrics["webViewPrivateBytesFinal"] = finalMemory.Value;

        await using var closing = new WebViewSurface(env, "closing-race");
        await closing.OpenAsync();
        Task<bool> pending = closing.BeginSuspendAsync();
        closing.Close();
        try { _ = await pending.WaitAsync(TimeSpan.FromSeconds(5)); }
        catch { /* disposal is an allowed completion for this race */ }
        report.Checks.Add(new HarnessCheck("close_during_pending_suspend", "passed",
            "surface closed while TrySuspendAsync was pending without blocking the shared environment"));

        _ = await second.ExecuteAsync("'still-alive'");
        report.Checks.Add(new HarnessCheck("suspended_surface_isolation", "passed",
            "second WebView in the shared environment remained script-responsive"));

        await WebViewRecoveryChecks.RunAsync(report, options, variant);
    }

    private static void RunSyntheticFullscreenCoverageCheck(
        HarnessReport report,
        WebViewSurface first,
        WebViewSurface second)
    {
        IntPtr firstMonitor = MonitorFromWindow(first.WindowHandle, 2);
        if (firstMonitor == IntPtr.Zero || !TryGetMonitorRect(firstMonitor, out NativeRect firstBounds))
        {
            report.Checks.Add(new HarnessCheck("synthetic_fullscreen_coverage", "not_verified",
                "monitor geometry was unavailable"));
            return;
        }

        using var coverage = new ProtectedFullscreenCoverageService(
            () => new HashSet<int> { Environment.ProcessId });
        coverage.RegisterSurface(first.WindowHandle);
        coverage.RegisterSurface(second.WindowHandle);
        coverage.Start();

        var fullscreen = new Window
        {
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Topmost = true,
            Title = "VoltManager synthetic protected fullscreen",
        };
        fullscreen.Show();
        IntPtr fullHwnd = new WindowInteropHelper(fullscreen).Handle;
        SetWindowPos(fullHwnd, new IntPtr(-1), firstBounds.Left, firstBounds.Top,
            firstBounds.Right - firstBounds.Left, firstBounds.Bottom - firstBounds.Top,
            0x0010 | 0x0040);

        coverage.NotifyProtectedProcessesChanged();
        bool covered = SpinWait.SpinUntil(() => coverage.IsCovered(first.WindowHandle), TimeSpan.FromSeconds(3));
        report.Checks.Add(new HarnessCheck("synthetic_fullscreen_coverage", covered ? "passed" : "failed",
            covered
                ? "real top-level fullscreen window covered the registered surface on the same monitor"
                : "coverage service did not detect the real fullscreen window"));

        List<(IntPtr Handle, NativeRect Bounds)> monitors = EnumerateMonitors();
        var other = monitors.FirstOrDefault(m => m.Handle != firstMonitor);
        if (other.Handle == IntPtr.Zero)
        {
            report.Checks.Add(new HarnessCheck("real_multimonitor_surface_isolation", "not_verified",
                "only one monitor is available; deterministic geometry tests cover the multi-monitor policy"));
        }
        else
        {
            int width = Math.Min(500, other.Bounds.Right - other.Bounds.Left);
            int height = Math.Min(350, other.Bounds.Bottom - other.Bounds.Top);
            SetWindowPos(second.WindowHandle, IntPtr.Zero,
                other.Bounds.Left + 40, other.Bounds.Top + 40, width, height, 0x0010 | 0x0004);
            coverage.NotifyProtectedProcessesChanged();
            bool isolated = SpinWait.SpinUntil(
                () => coverage.IsCovered(first.WindowHandle) && !coverage.IsCovered(second.WindowHandle),
                TimeSpan.FromSeconds(3));
            report.Checks.Add(new HarnessCheck("real_multimonitor_surface_isolation",
                isolated ? "passed" : "failed",
                isolated
                    ? "fullscreen coverage remained limited to the monitor containing the protected window"
                    : "coverage leaked to the surface moved onto the other monitor"));
        }

        fullscreen.Close();
        coverage.NotifyProtectedProcessesChanged();
        bool cleared = SpinWait.SpinUntil(() => !coverage.IsCovered(first.WindowHandle), TimeSpan.FromSeconds(3));
        report.Checks.Add(new HarnessCheck("fullscreen_close_restores_surface", cleared ? "passed" : "failed",
            cleared ? "coverage cleared after the synthetic fullscreen window closed" : "coverage remained set after close"));
    }

    private static bool TryGetMonitorRect(IntPtr monitor, out NativeRect rect)
    {
        var info = new NativeMonitorInfo { Size = Marshal.SizeOf<NativeMonitorInfo>() };
        if (GetMonitorInfo(monitor, ref info))
        {
            rect = info.Monitor;
            return true;
        }
        rect = default;
        return false;
    }

    private static List<(IntPtr Handle, NativeRect Bounds)> EnumerateMonitors()
    {
        var result = new List<(IntPtr, NativeRect)>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (monitor, _, _, _) =>
        {
            if (TryGetMonitorRect(monitor, out NativeRect bounds)) result.Add((monitor, bounds));
            return true;
        }, IntPtr.Zero);
        return result;
    }

    [return: MarshalAs(UnmanagedType.Bool)]
    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, IntPtr rect, IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }

    [LibraryImport("user32.dll")]
    private static partial IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfo(IntPtr monitor, ref NativeMonitorInfo info);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

    private static int RunSyntheticCpu(HarnessOptions options)
    {
        var sw = Stopwatch.StartNew();
        TimeSpan nextReport = TimeSpan.FromSeconds(1);
        long operations = 0;
        double value = 1.000001;
        while (sw.Elapsed < options.Duration)
        {
            for (int i = 0; i < 100_000; i++)
            {
                value = Math.Sqrt(value + 1.0000001);
                operations++;
            }
            if (sw.Elapsed >= nextReport)
            {
                WriteSyntheticCpuResult(options.OutputDirectory, sw.Elapsed, operations, value);
                nextReport += TimeSpan.FromSeconds(1);
            }
        }
        WriteSyntheticCpuResult(options.OutputDirectory, sw.Elapsed, operations, value);
        return 0;
    }

    private static void WriteSyntheticCpuResult(string outputDirectory, TimeSpan elapsed, long operations, double value)
    {
        var result = new
        {
            durationSeconds = elapsed.TotalSeconds,
            operations,
            operationsPerSecond = operations / Math.Max(0.001, elapsed.TotalSeconds),
            checksum = value,
        };
        File.WriteAllText(Path.Combine(outputDirectory, "synthetic-cpu.json"),
            JsonSerializer.Serialize(result, JsonOptions));
    }

    private static int RunAppProxy(HarnessOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.AppPath) || !File.Exists(options.AppPath))
            throw new FileNotFoundException("--app must point to VoltManager.dll in app-proxy mode", options.AppPath);

        string appDll = Path.GetFullPath(options.AppPath);
        string appDir = Path.GetDirectoryName(appDll)!;
        string dotnetPath = ResolveDotnetExecutablePath();
        var start = new ProcessStartInfo(dotnetPath)
        {
            WorkingDirectory = appDir,
            UseShellExecute = false,
        };
        start.ArgumentList.Add(appDll);
        start.ArgumentList.Add("--supervised");
        if (options.Scenario is "tray-no-widgets" or "protected-cpu")
            start.ArgumentList.Add("--minimized");

        using Process process = Process.Start(start)
            ?? throw new InvalidOperationException("Could not start VoltManager.dll through dotnet.");
        File.WriteAllText(Path.Combine(options.OutputDirectory, "app-proxy.json"),
            JsonSerializer.Serialize(new { pid = process.Id, appDll }, JsonOptions));
        process.WaitForExit();
        return process.ExitCode;
    }

    private static int RunGraphicsBenchmark(HarnessOptions options)
    {
        if (!Environment.UserInteractive)
        {
            File.WriteAllText(Path.Combine(options.OutputDirectory, "graphics-benchmark.json"),
                JsonSerializer.Serialize(new GraphicsBenchmarkRun
                {
                    Label = options.Label,
                    Renderer = options.Renderer,
                    Iteration = options.Iteration,
                    SettledSeconds = options.SettleDuration.TotalSeconds,
                    MeasuredSeconds = options.MeasureDuration.TotalSeconds,
                    Status = "not_verified",
                    Detail = "Windows session is not interactive",
                }, JsonOptions));
            return 0;
        }

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        Exception? failure = null;
        GraphicsBenchmarkRun? result = null;
        app.Dispatcher.BeginInvoke(async () =>
        {
            try { result = await RunGraphicsBenchmarkAsync(options); }
            catch (Exception ex) { failure = ex; }
            finally { app.Shutdown(); }
        });
        app.Run();

        if (failure != null)
        {
            result = new GraphicsBenchmarkRun
            {
                Label = options.Label,
                Renderer = options.Renderer,
                Iteration = options.Iteration,
                SettledSeconds = options.SettleDuration.TotalSeconds,
                MeasuredSeconds = options.MeasureDuration.TotalSeconds,
                Status = "failed",
                Detail = failure.ToString(),
            };
        }

        result ??= new GraphicsBenchmarkRun
        {
            Label = options.Label,
            Renderer = options.Renderer,
            Iteration = options.Iteration,
            SettledSeconds = options.SettleDuration.TotalSeconds,
            MeasuredSeconds = options.MeasureDuration.TotalSeconds,
            Status = "failed",
            Detail = "graphics benchmark produced no result",
        };
        File.WriteAllText(Path.Combine(options.OutputDirectory, "graphics-benchmark.json"),
            JsonSerializer.Serialize(result, JsonOptions));
        File.WriteAllText(Path.Combine(options.OutputDirectory, "graphics-benchmark.csv"),
            "renderer,iteration,status,settled_seconds,measured_seconds,cpu_avg_pct,cpu_p95_pct,private_bytes_avg,vram_bytes_avg,vram_bytes_max,vram_status,draws_per_sec,backend\n" +
            string.Join(',', new[]
            {
                result.Renderer,
                result.Iteration.ToString(),
                result.Status,
                result.SettledSeconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
                result.MeasuredSeconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
                result.CpuAveragePercent?.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture) ?? "",
                result.CpuP95Percent?.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture) ?? "",
                result.PrivateBytesAverage?.ToString() ?? "",
                result.VramBytesAverage?.ToString() ?? "",
                result.VramBytesMax?.ToString() ?? "",
                result.VramStatus,
                result.DrawsPerSecond?.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) ?? "",
                '"' + result.Backend.Replace("\"", "\"\"") + '"',
            }) + "\n");
        return result.Status == "failed" ? 1 : 0;
    }

    private static async Task<GraphicsBenchmarkRun> RunGraphicsBenchmarkAsync(HarnessOptions options)
    {
        string root = Path.Combine(options.OutputDirectory, "graphics-profile");
        Directory.CreateDirectory(root);
        var variant = options.Renderer == "hardware"
            ? WebViewRendererVariant.HardwareDefault
            : WebViewRendererVariant.SwiftShader;
        var env = await CoreWebView2Environment.CreateAsync(null, root,
            new CoreWebView2EnvironmentOptions(WebViewRuntimeOptions.BrowserArguments(variant)));
        await using var surface = new WebViewSurface(env, "graphics-benchmark");
        await surface.OpenAsync();
        string backend = await surface.ReadRendererAsync();
        bool softwareFallback = variant == WebViewRendererVariant.HardwareDefault && !BenchmarkEvidence.IsHardware(backend);

        string started = await surface.ExecuteAsync("""
            (() => {
              const canvas = document.createElement('canvas');
              canvas.width = 1024; canvas.height = 768; document.body.appendChild(canvas);
              const gl = canvas.getContext('webgl', { antialias: false, preserveDrawingBuffer: false });
              if (!gl) return 'no-webgl';
              const vs = gl.createShader(gl.VERTEX_SHADER);
              gl.shaderSource(vs, 'attribute vec2 p; void main(){ gl_Position=vec4(p,0.0,1.0); }'); gl.compileShader(vs);
              const fs = gl.createShader(gl.FRAGMENT_SHADER);
              gl.shaderSource(fs, 'precision mediump float; void main(){ gl_FragColor=vec4(0.2,0.7,0.9,1.0); }'); gl.compileShader(fs);
              const program = gl.createProgram(); gl.attachShader(program,vs); gl.attachShader(program,fs); gl.linkProgram(program); gl.useProgram(program);
              const buffer = gl.createBuffer(); gl.bindBuffer(gl.ARRAY_BUFFER, buffer);
              gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([-1,-1, 1,-1, 0,1]), gl.STATIC_DRAW);
              const loc = gl.getAttribLocation(program,'p'); gl.enableVertexAttribArray(loc); gl.vertexAttribPointer(loc,2,gl.FLOAT,false,0,0);
              window.__gfxCount = 0; window.__gfxRunning = true;
              function pump(){ if(!window.__gfxRunning) return; for(let i=0;i<300;i++){ gl.drawArrays(gl.TRIANGLES,0,3); } gl.flush(); window.__gfxCount += 300; setTimeout(pump,0); }
              pump(); return 'ok';
            })()
            """);
        if (!started.Contains("ok", StringComparison.OrdinalIgnoreCase))
            return new GraphicsBenchmarkRun
            {
                Label = options.Label,
                Renderer = options.Renderer,
                Iteration = options.Iteration,
                SettledSeconds = options.SettleDuration.TotalSeconds,
                MeasuredSeconds = options.MeasureDuration.TotalSeconds,
                Status = "not_verified",
                Backend = backend,
                Detail = "WebGL context unavailable",
            };

        await Task.Delay(options.SettleDuration);
        _ = await surface.ExecuteAsync("window.__gfxCount=0; 'reset'");
        GraphicsProcessSample sample = await MeasureGraphicsProcessesAsync(options.MeasureDuration);
        string countJson = await surface.ExecuteAsync("String(window.__gfxCount)");
        _ = await surface.ExecuteAsync("window.__gfxRunning=false; 'stopped'");
        string? countText;
        try { countText = JsonSerializer.Deserialize<string>(countJson); }
        catch (JsonException) { countText = null; }
        double? draws = double.TryParse(countText, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out double parsed) && double.IsFinite(parsed) && parsed >= 0 ? parsed : null;

        return new GraphicsBenchmarkRun
        {
            Label = options.Label,
            Renderer = options.Renderer,
            Iteration = options.Iteration,
            SettledSeconds = options.SettleDuration.TotalSeconds,
            MeasuredSeconds = options.MeasureDuration.TotalSeconds,
            Status = softwareFallback ? "not_verified" : "passed",
            Detail = softwareFallback ? "hardware request returned software or an unverified renderer" : "requested renderer verified",
            Backend = backend,
            HardwareAdapterVerified = variant == WebViewRendererVariant.HardwareDefault && !softwareFallback,
            CpuAveragePercent = sample.CpuAverage,
            CpuP95Percent = sample.CpuP95,
            PrivateBytesAverage = sample.PrivateBytesAverage,
            VramBytesAverage = sample.VramBytesAverage,
            VramBytesMax = sample.VramBytesMax,
            VramStatus = sample.VramStatus,
            DrawsPerSecond = draws / Math.Max(0.001, options.MeasureDuration.TotalSeconds),
        };
    }

    private static async Task<GraphicsProcessSample> MeasureGraphicsProcessesAsync(
        TimeSpan duration)
    {
        var cpu = new List<double>();
        var memory = new List<long>();
        var vram = new List<long>();
        using var groupVram = TargetGpuCounters.DedicatedBytes();
        using var root = Process.GetCurrentProcess();
        var identity = (root.Id, root.StartTime.ToUniversalTime().Ticks);
        var previous = AppBenchmarkRunner.CaptureTree(identity, identity);
        groupVram.Warm(previous.Keys.ToHashSet());
        long previousAt = Stopwatch.GetTimestamp();
        int attempts = 0;
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < duration)
        {
            await Task.Delay(1000);
            var current = AppBenchmarkRunner.CaptureTree(identity, identity);
            long now = Stopwatch.GetTimestamp();
            attempts++;
            // This benchmark hosts WebView. A lone harness without its WebView children isn't the workload.
            if (current.Count > 1)
            {
                if (BenchmarkEvidence.CpuPercent(previous, current, Stopwatch.GetElapsedTime(previousAt, now),
                    Environment.ProcessorCount) is double value) cpu.Add(value);
                if (BenchmarkEvidence.Sum(current, p => p.PrivateBytes) is long bytes) memory.Add(bytes);
                if (current.Values.All(p => p.Birth is > 0))
                {
                    if (BenchmarkEvidence.ReusedPid(previous, current)) groupVram.Invalidate();
                    if (groupVram.Read(current.Keys.ToHashSet()) is double dedicated) vram.Add((long)dedicated);
                }
                else groupVram.Invalidate();
            }
            else groupVram.Invalidate();
            previous = current;
            previousAt = now;
        }
        bool Full(int count) => attempts > 0 && count == attempts;
        return new GraphicsProcessSample(
            Full(cpu.Count) ? cpu.Average() : null,
            Full(cpu.Count) ? Percentile(cpu, 0.95) : null,
            Full(memory.Count) ? (long)memory.Average() : null,
            Full(vram.Count) ? (long)vram.Average() : null,
            Full(vram.Count) ? vram.Max() : null,
            TargetGpuCounters.Coverage(vram.Count, attempts));
    }

    private static List<Process> AssociatedWebViewProcesses()
    {
        var ownedPids = AppBenchmarkRunner.DescendantsAndSelf(Environment.ProcessId);
        return Process.GetProcessesByName("msedgewebview2")
            .Where(process =>
            {
                try
                {
                    if (!ownedPids.Contains(process.Id))
                    {
                        process.Dispose();
                        return false;
                    }
                    return true;
                }
                catch
                {
                    process.Dispose();
                    return false;
                }
            })
            .ToList();
    }

    private static bool CommonArgumentsEquivalent(string swift, string hardware)
    {
        string normalized = swift
            .Replace("--use-angle=swiftshader", "", StringComparison.Ordinal)
            .Replace("--use-gl=angle", "", StringComparison.Ordinal);
        return string.Equals(NormalizeWhitespace(normalized), NormalizeWhitespace(hardware), StringComparison.Ordinal);
    }

    private static string NormalizeWhitespace(string value)
        => string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static double Percentile(IReadOnlyList<double> values, double percentile)
    {
        if (values.Count == 0) return 0;
        double[] ordered = values.OrderBy(value => value).ToArray();
        int index = (int)Math.Ceiling(percentile * ordered.Length) - 1;
        return ordered[Math.Clamp(index, 0, ordered.Length - 1)];
    }

    private static void AddCheck(HarnessReport report, string name, Func<bool> predicate, string detail)
    {
        try { report.Checks.Add(new HarnessCheck(name, predicate() ? "passed" : "failed", detail)); }
        catch (Exception ex) { report.Checks.Add(new HarnessCheck(name, "failed", ex.Message)); }
    }

    internal static void WriteReport(HarnessReport report, string output)
    {
        File.WriteAllText(Path.Combine(output, "windows-harness.json"), JsonSerializer.Serialize(report, JsonOptions));
        var markdown = new List<string>
        {
            "# VoltManager Windows validation",
            "",
            $"Commit: `{report.Commit}`  ",
            $"OS: {report.Os}  ",
            $"Runtime: {report.Runtime}",
            "",
            "| Check | Status | Detail |",
            "|---|---|---|",
        };
        markdown.AddRange(report.Checks.Select(check =>
            $"| {check.Name} | **{check.Status.ToUpperInvariant()}** | {check.Detail.Replace("|", "\\|")} |"));
        File.WriteAllLines(Path.Combine(output, "windows-harness.md"), markdown);
    }

    internal static string ResolveDotnetExecutablePath(
        string? processPath = null,
        string? runtimeDirectory = null,
        string? programFiles = null,
        Func<string, bool>? fileExists = null)
    {
        Func<string, bool> exists = fileExists ?? File.Exists;
        // Risoluzione diretta da host attivo, runtime CLR o Program Files senza dipendere da PATH (S4036).
        string? currentProcess = processPath ?? Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(currentProcess)
            && string.Equals(Path.GetFileName(currentProcess), "dotnet.exe", StringComparison.OrdinalIgnoreCase)
            && Path.IsPathRooted(currentProcess)
            && exists(currentProcess))
        {
            return currentProcess;
        }

        string runtimeDir = runtimeDirectory ?? RuntimeEnvironment.GetRuntimeDirectory();
        if (!string.IsNullOrWhiteSpace(runtimeDir))
        {
            string? sharedDir = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(runtimeDir));
            string? frameworkDir = sharedDir == null ? null : Path.GetDirectoryName(sharedDir);
            string? hostRoot = frameworkDir == null ? null : Path.GetDirectoryName(frameworkDir);
            if (!string.IsNullOrWhiteSpace(hostRoot))
            {
                string runtimeHost = Path.Combine(hostRoot, "dotnet.exe");
                if (Path.IsPathRooted(runtimeHost) && exists(runtimeHost))
                    return runtimeHost;
            }
        }

        string pf = programFiles ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrWhiteSpace(pf))
        {
            string standardHost = Path.Combine(pf, "dotnet", "dotnet.exe");
            if (Path.IsPathRooted(standardHost) && exists(standardHost))
                return standardHost;
        }

        throw new FileNotFoundException("Could not locate dotnet.exe in trusted runtime or Program Files paths.");
    }

    internal static string? ResolveTrustedGitExecutablePath(
        string? programFiles = null,
        string? programFilesX86 = null,
        Func<string, bool>? fileExists = null)
    {
        Func<string, bool> exists = fileExists ?? File.Exists;
        string pf = programFiles ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string pf86 = programFilesX86 ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

        string[] candidates =
        [
            string.IsNullOrWhiteSpace(pf) ? "" : Path.Combine(pf, "Git", "cmd", "git.exe"),
            string.IsNullOrWhiteSpace(pf) ? "" : Path.Combine(pf, "Git", "bin", "git.exe"),
            string.IsNullOrWhiteSpace(pf86) ? "" : Path.Combine(pf86, "Git", "cmd", "git.exe"),
        ];

        foreach (string candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate) && Path.IsPathRooted(candidate) && exists(candidate))
                return candidate;
        }
        return null;
    }

    internal static string TryGitCommit()
    {
        try
        {
            // Percorso assoluto da installazioni note di Git per evitare risoluzioni tramite PATH (S4036).
            string? gitPath = ResolveTrustedGitExecutablePath();
            if (gitPath == null) return "unknown";

            using var process = Process.Start(new ProcessStartInfo(gitPath, "rev-parse HEAD")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                CreateNoWindow = true,
            });
            if (process == null) return "unknown";
            string result = process.StandardOutput.ReadToEnd().Trim();
            process.WaitForExit(2000);
            return string.IsNullOrEmpty(result) ? "unknown" : result;
        }
        catch { return "unknown"; }
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly JsonSerializerOptions CaseInsensitiveJsonOptions = new() { PropertyNameCaseInsensitive = true };
}

internal sealed partial class WebViewSurface : IDisposable, IAsyncDisposable
{
    private readonly CoreWebView2Environment _environment;
    private readonly Window _window;
    private readonly WebView2 _webView;
    private readonly string _name;
    private bool _closed;

    public WebViewSurface(CoreWebView2Environment environment, string name)
    {
        _environment = environment;
        _name = name;
        _webView = new WebView2();
        _window = new Window
        {
            Width = 420,
            Height = 280,
            ShowInTaskbar = false,
            Title = "VoltManager validation " + name,
            Content = _webView,
        };
    }

    public IntPtr WindowHandle => new WindowInteropHelper(_window).Handle;
    public double HostScaleX => System.Windows.Media.VisualTreeHelper.GetDpi(_webView).DpiScaleX;

    public async Task OpenAsync()
        => await OpenHtmlAsync($"<html><body><h1>{_name}</h1><script>window.__ticks=0;</script></body></html>");

    public async Task OpenHtmlAsync(string html)
    {
        _window.Show();
        await _webView.EnsureCoreWebView2Async(_environment);
        var navigation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Completed(object? sender, CoreWebView2NavigationCompletedEventArgs args) => navigation.TrySetResult(args.IsSuccess);
        _webView.CoreWebView2.NavigationCompleted += Completed;
        _webView.CoreWebView2.NavigateToString(html);
        bool ok = await navigation.Task.WaitAsync(TimeSpan.FromSeconds(15));
        _webView.CoreWebView2.NavigationCompleted -= Completed;
        if (!ok) throw new InvalidOperationException("WebView navigation failed: " + _name);
    }

    public async Task ConfigureVirtualHostAsync(string hostName, string folder, string documentCreatedScript)
    {
        _window.Show();
        await WebViewDiskCacheMaintenance.InitializeDefaultControllerAsync(_webView, _environment);
        _webView.CoreWebView2.SetVirtualHostNameToFolderMapping(hostName, folder,
            CoreWebView2HostResourceAccessKind.DenyCors);
        await _webView.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(documentCreatedScript);
    }

    public async Task NavigateAsync(string uri, bool dismissScriptDialogs = false)
    {
        _window.Show();
        await _webView.EnsureCoreWebView2Async(_environment);
        // WebView2 applies this setting when loading the document, not when a button is pressed.
        _webView.CoreWebView2.Settings.AreDefaultScriptDialogsEnabled = !dismissScriptDialogs;
        var navigation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Completed(object? sender, CoreWebView2NavigationCompletedEventArgs args) => navigation.TrySetResult(args.IsSuccess);
        _webView.CoreWebView2.NavigationCompleted += Completed;
        _webView.CoreWebView2.Navigate(uri);
        bool ok = await navigation.Task.WaitAsync(TimeSpan.FromSeconds(15));
        _webView.CoreWebView2.NavigationCompleted -= Completed;
        if (!ok) throw new InvalidOperationException("WebView navigation failed: " + _name + " -> " + uri);
    }

    public async Task SuspendAsync()
    {
        _webView.Visibility = Visibility.Hidden;
        bool suspended = await _webView.CoreWebView2.TrySuspendAsync();
        if (!suspended) throw new InvalidOperationException("TrySuspendAsync returned false for " + _name);
    }

    public Task<bool> BeginSuspendAsync()
    {
        _webView.Visibility = Visibility.Hidden;
        return _webView.CoreWebView2.TrySuspendAsync();
    }

    public Task ResumeAsync()
    {
        _webView.CoreWebView2.Resume();
        _webView.Visibility = Visibility.Visible;
        return Task.CompletedTask;
    }

    public Task<string> ExecuteAsync(string script)
        => _webView.CoreWebView2.ExecuteScriptAsync(script);

    public Task<string> SetViewportAsync(int width, int height)
        => _webView.CoreWebView2.CallDevToolsProtocolMethodAsync("Emulation.setDeviceMetricsOverride",
            JsonSerializer.Serialize(new { width, height, deviceScaleFactor = 1, mobile = false }));

    public Task<string> MovePointerAsync(double x, double y)
        => _webView.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",
            JsonSerializer.Serialize(new { type = "mouseMoved", x, y }));

    public Task PressTabAsync(bool backwards = false) => PressKeyAsync("Tab", "Tab", 9, backwards ? 8 : 0);

    private async Task PressKeyAsync(string key, string code, int virtualKey, int modifiers = 0)
    {
        foreach (string type in new[] { "rawKeyDown", "keyUp" })
            await _webView.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent",
                JsonSerializer.Serialize(new { type, key, code, windowsVirtualKeyCode = virtualKey, modifiers }));
    }

    public Task<string> ClearViewportAsync()
        => _webView.CoreWebView2.CallDevToolsProtocolMethodAsync("Emulation.clearDeviceMetricsOverride", "{}");

    public async Task<HarnessCheck> CheckScheduledActionsAsync()
    {
        var core = _webView.CoreWebView2;
        var dialogs = new List<string>();
        var drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int powerRequests = 0;
        void Dismiss(object? sender, CoreWebView2ScriptDialogOpeningEventArgs e)
        {
            dialogs.Add(e.Kind == CoreWebView2ScriptDialogKind.Confirm && Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) && uri.Host == "app.local"
                ? e.Message : $"Unexpected {e.Kind}: {e.Message}");
            // Deliberately never call Accept(). No default UI, even if the app opens another dialog.
        }
        void Observe(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            if (new Uri(e.Source).Host != "app.local") return;
            using var json = JsonDocument.Parse(e.WebMessageAsJson);
            var data = json.RootElement;
            if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("method", out var method)) return;
            if (method.GetString() == "executePowerAction")
            {
                powerRequests++;
                // This boundary has no native dispatcher. Refuse even a regressed request so the other button can be tested.
                core.PostWebMessageAsJson(JsonSerializer.Serialize(new { id = data.GetProperty("id").GetString(), ok = false,
                    error = "Unexpected power request refused by UI smoke." }));
            }
            if (method.GetString() == "bridge.ping" && data.TryGetProperty("payload", out var payload)
                && payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("uiSmoke", out var marker)
                && marker.GetString() == "scheduled-complete")
            {
                core.PostWebMessageAsJson(JsonSerializer.Serialize(new { id = data.GetProperty("id").GetString(), ok = true, result = true }));
                drained.TrySetResult();
            }
        }
        core.ScriptDialogOpening += Dismiss;
        core.WebMessageReceived += Observe;
        try
        {
            await ExecuteAsync("document.querySelector('#nav-list a[data-view=automations]').click(); document.getElementById('vm-tab-automations-scheduled').click()");
            bool passed = true;
            var details = new List<string>();
            foreach (var (lang, shutdown, restart) in new[] {
                ("en", "Shut down PC", "Restart PC"), ("it", "Spegni PC", "Riavvia PC") })
            {
                await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", JsonSerializer.Serialize(new
                {
                    expression = $"I18n.setLang({JsonSerializer.Serialize(lang)})",
                    awaitPromise = true,
                })).WaitAsync(TimeSpan.FromSeconds(5));
                bool backwards = lang == "en";
                string action = backwards ? "shutdown" : "restart";
                string setup = $$"""
                    (() => {
                      const footer = document.querySelector('#vm-panel-automations-scheduled #schedule-immediate');
                      if (!Host.available || !footer) return false;
                      footer.scrollIntoView({block:'center', behavior:'instant'});
                      const buttons = [...footer.querySelectorAll('button')];
                      const expected = {{JsonSerializer.Serialize(new[] { shutdown, restart })}};
                      const visibleLabels = buttons.length === 2 && buttons.every((button, i) => {
                        const label = button.querySelector('[data-schedule-label]');
                        if (!label || button.disabled || button.tabIndex !== 0 || !label.checkVisibility({checkOpacity:true, checkVisibilityCSS:true})) return false;
                        const r = label.getBoundingClientRect();
                        const hit = document.elementFromPoint(r.x + r.width / 2, r.y + r.height / 2);
                        return r.width > 1 && r.height > 1 && button.contains(hit)
                          && label.innerText.trim() === expected[i] && button.getAttribute('aria-label') === expected[i];
                      });
                      buttons[{{(backwards ? 1 : 0)}}]?.focus();
                      return visibleLabels;
                    })()
                    """;
                bool labelsOk = await ExecuteAsync(setup) == "true";
                await PressTabAsync(backwards);
                bool focusOk = await ExecuteAsync($$"""
                    (() => { const b=document.querySelector('#schedule-immediate button[data-power-action="{{action}}"]');
                      if (!b || b !== document.activeElement || !b.matches(':focus-visible')) return false;
                      const s=getComputedStyle(b);
                      return (s.outlineStyle !== 'none' && parseFloat(s.outlineWidth) > 0) || s.boxShadow !== 'none'; })()
                    """) == "true";
                details.Add($"{lang}/{action}: labels={labelsOk}, keyboard focus={focusOk}");
                passed &= labelsOk && focusOk;
                if (labelsOk && focusOk) await PressKeyAsync(" ", "Space", 32);
            }
            // Same-page postMessages are ordered; a missing/dead observer must not pass as zero power calls.
            await ExecuteAsync("void Host.call('bridge.ping', {uiSmoke:'scheduled-complete'}).catch(() => {})");
            await drained.Task.WaitAsync(TimeSpan.FromSeconds(5));
            passed &= dialogs.SequenceEqual(new[] { "Shut down the PC now?", "Riavviare il PC adesso?" }) && powerRequests == 0;
            details.Add($"dismissed=[{string.Join(", ", dialogs)}]; executePowerAction messages={powerRequests}");
            return new HarnessCheck("ui_smoke_scheduled_actions", passed ? "passed" : "failed", string.Join("; ", details));
        }
        finally { core.ScriptDialogOpening -= Dismiss; core.WebMessageReceived -= Observe; }
    }

    public async Task<string> ReadRendererAsync()
    {
        const string script = "(() => { const c=document.createElement('canvas'); const gl=c.getContext('webgl'); if(!gl) return 'unavailable'; const e=gl.getExtension('WEBGL_debug_renderer_info'); const value=e && gl.getParameter(e.UNMASKED_RENDERER_WEBGL); return typeof value==='string' && value.trim() ? value.trim() : 'unavailable'; })()";
        string json = await ExecuteAsync(script);
        return BenchmarkEvidence.DecodeRenderer(json);
    }

    public void Close()
    {
        if (_closed) return;
        _closed = true;
        _window.Close();
        _webView.Dispose();
    }

    public void Dispose() => Close();
    public ValueTask DisposeAsync() { Close(); return ValueTask.CompletedTask; }
}

internal sealed record HarnessCheck(string Name, string Status, string Detail);

internal sealed class UiSmokeProbe
{
    public string Applied { get; set; } = "";
    public string Theme { get; set; } = "";
    public string Accent { get; set; } = "";
    public string[] Errors { get; set; } = Array.Empty<string>();
}

internal sealed class UiSmokeCspProbe
{
    public bool MetaPresent { get; set; }
    public string[] Violations { get; set; } = Array.Empty<string>();
}

internal sealed class HarnessReport
{
    public DateTime StartedAtUtc { get; set; }
    public DateTime CompletedAtUtc { get; set; }
    public string Machine { get; set; } = "";
    public string Os { get; set; } = "";
    public string Runtime { get; set; } = "";
    public string Commit { get; set; } = "";
    public List<HarnessCheck> Checks { get; } = new();
    public Dictionary<string, double> Metrics { get; } = new();
}

internal sealed class GraphicsBenchmarkRun
{
    public string Label { get; set; } = "";
    public string Renderer { get; set; } = "";
    public int Iteration { get; set; }
    public double SettledSeconds { get; set; }
    public double MeasuredSeconds { get; set; }
    public string Status { get; set; } = "";
    public string Detail { get; set; } = "";
    public string Backend { get; set; } = "";
    public bool HardwareAdapterVerified { get; set; }
    public double? CpuAveragePercent { get; set; }
    public double? CpuP95Percent { get; set; }
    public long? PrivateBytesAverage { get; set; }
    public long? VramBytesAverage { get; set; }
    public long? VramBytesMax { get; set; }
    public string VramStatus { get; set; } = "not_verified";
    public double? DrawsPerSecond { get; set; }
}

internal readonly record struct GraphicsProcessSample(
    double? CpuAverage,
    double? CpuP95,
    long? PrivateBytesAverage,
    long? VramBytesAverage,
    long? VramBytesMax,
    string VramStatus);

internal sealed record HarnessOptions(
    string Mode,
    string OutputDirectory,
    string Renderer,
    int Cycles,
    TimeSpan Duration,
    string? AppPath,
    string Scenario,
    string Label,
    int Iteration,
    TimeSpan SettleDuration,
    TimeSpan MeasureDuration,
    string? SupervisorPath)
{
    public TimeSpan SoakDuration { get; init; } = TimeSpan.FromMinutes(10);
    public TimeSpan SoakSampleInterval { get; init; } = TimeSpan.FromSeconds(15);
    public TimeSpan SoakWarmup { get; init; } = TimeSpan.FromMinutes(2);
    public SoakThresholds SoakThresholds { get; init; } = SoakThresholds.Default;
    public string ProfileMode { get; init; } = "fresh";
    public string? ProfileRoot { get; init; }

    public static HarnessOptions Parse(string[] args)
    {
        string mode = Value(args, "--mode") ?? "deterministic";
        string output = Path.GetFullPath(Value(args, "--output") ?? Path.Combine("artifacts", "resource-validation", "harness"));
        string renderer = Value(args, "--renderer") ?? "swiftshader";
        int cycles = int.TryParse(Value(args, "--cycles"), out int parsedCycles) ? Math.Clamp(parsedCycles, 1, 1000) : 100;
        double seconds = double.TryParse(Value(args, "--duration-seconds"), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out double parsedSeconds) ? Math.Max(0.1, parsedSeconds) : 120;
        double settleSeconds = double.TryParse(Value(args, "--settle-seconds"), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out double parsedSettle) ? Math.Max(0, parsedSettle) : 30;
        double measureSeconds = double.TryParse(Value(args, "--measure-seconds"), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out double parsedMeasure) ? Math.Max(1, parsedMeasure) : 120;
        int iteration = int.TryParse(Value(args, "--iteration"), out int parsedIteration) ? Math.Max(1, parsedIteration) : 1;
        double soakMinutes = NumberValue(args, "--duration-minutes", 10, 0.01);
        double soakSampleSeconds = NumberValue(args, "--sample-seconds", 15, 1);
        double soakWarmupMinutes = NumberValue(args, "--warmup-minutes", 2, 0);
        var soakThresholds = new SoakThresholds(
            NumberValue(args, "--host-private-mib-per-hour", 30, 0) * 1024 * 1024,
            NumberValue(args, "--group-private-mib-per-hour", 60, 0) * 1024 * 1024,
            NumberValue(args, "--handles-per-hour", 200, 0),
            NumberValue(args, "--gui-objects-per-hour", 100, 0),
            NumberValue(args, "--threads-per-hour", 20, 0),
            (int)NumberValue(args, "--process-count-growth", 2, 0),
            (int)NumberValue(args, "--gui-object-limit", 8000, 1),
            (int)NumberValue(args, "--max-consecutive-hung-samples", 2, 0),
            (int)NumberValue(args, "--minimum-samples", 4, 2));
        return new HarnessOptions(
            mode,
            output,
            renderer,
            cycles,
            TimeSpan.FromSeconds(seconds),
            Value(args, "--app"),
            Value(args, "--scenario") ?? "dashboard-active",
            Value(args, "--label") ?? "candidate",
            iteration,
            TimeSpan.FromSeconds(settleSeconds),
            TimeSpan.FromSeconds(measureSeconds),
            Value(args, "--supervisor"))
        {
            SoakDuration = TimeSpan.FromMinutes(soakMinutes),
            SoakSampleInterval = TimeSpan.FromSeconds(soakSampleSeconds),
            SoakWarmup = TimeSpan.FromMinutes(soakWarmupMinutes),
            SoakThresholds = soakThresholds,
            ProfileMode = Value(args, "--profile-mode") ?? "fresh",
            ProfileRoot = Value(args, "--profile-root"),
        };
    }

    private static string? Value(string[] args, string key)
    {
        int index = Array.FindIndex(args, arg => string.Equals(arg, key, StringComparison.OrdinalIgnoreCase));
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    private static double NumberValue(string[] args, string key, double fallback, double minimum)
    {
        string? value = Value(args, key);
        return double.TryParse(
            value,
            System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture,
            out double parsed)
            ? Math.Max(minimum, parsed)
            : fallback;
    }
}
