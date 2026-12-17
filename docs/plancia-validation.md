# Volt Manager V1: Plancia verification

The dashboard uses existing bridge events and RPC methods. Layout and color tests do not apply Windows power plans. Headless Chromium is not the native WPF/WebView2 host.

## Automated regression checks

- `node --test tests/*.test.mjs tests/web/*.test.js`: router, startup, four language catalogs, legacy settings, shared palettes, lazy features and widget contracts.
- `python tests/browser/plancia_smoke.py`: uses Python Playwright, Pillow, and Chromium (or set `VOLTMANAGER_CHROME` to an installed Chromium executable). Starts a temporary loopback server and a synthetic native bridge. Exercises real UI in IT/EN/ES/ZH, both themes, pinpoints rendered contrast on lazy panels, checks keyboard navigation, read-only storage and eleven widget documents. No data is sent to a server.
- On Windows, build Release and run the unfiltered suite: `dotnet build VoltManager.sln -c Release`, then `dotnet test tests/VoltManager.Tests/VoltManager.Tests.csproj -c Release --no-build`. The regular xUnit project targets Microsoft.WindowsDesktop.App: a successful Linux cross-build does not mean these native tests ran.

## Native acceptance and performance

With a fresh isolated profile on Windows, verify dark startup and reopen after choosing light. Toggle in both directions with open, newly created, and fullscreen-covered widgets; uncover them and restore from tray. Window handles, size, orientation, placement and monitor should not change. Check solid, acrylic, transparent, gradient and intensity; test below and above the resource threshold that temporarily falls back to solid. Import a valid opposite-mode backup and a legacy backup, then restart; check that other preferences survive. Also check the `webview` (including recovery) and `ui-smoke` harness modes.

For a measured comparison, use unsigned local Dev builds of the baseline and candidate on the **same** machine and renderer. Run the existing harness:

```powershell
.\scripts\Run-ResourceValidation.ps1 -BaselineApp C:\qa\baseline\VoltManager.exe -CandidateApp C:\qa\candidate\VoltManager.exe
```

The script alternates runs, stabilizes before sampling, and distinguishes unavailable GPU counters from measured values. Keep its reports per scenario (dashboard, tray, tray with widget). Removing decorative loops does not establish any percentage saving in RAM, CPU or GPU.
