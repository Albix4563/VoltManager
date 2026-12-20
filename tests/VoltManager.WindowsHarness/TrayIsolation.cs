using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using VoltManager.Services;

namespace VoltManager.WindowsHarness;

internal sealed partial class TrayLifecycleSmoke
{
    private static bool IsIsolationScenario(string scenario) => scenario is "diag-exit-empty" or "diag-wpf-empty";
    private static bool IsVisualScenario(string scenario) => scenario is "visual-empty" or "visual-widget" || IsIsolationScenario(scenario) || IsLayoutScenario(scenario) || IsBoundaryScenario(scenario) || IsRestoreScenario(scenario);

    // All coordinates are client-relative. HwndHost.Handle *reads* the already created child; no EnsureHandle,
    // UpdateLayout, browser call, invalidation, focus, cached bitmap or traversal of a foreign HWND tree.
    private sealed record Geometry(bool SourceIsOwner, bool WpfLoaded, bool WpfVisible, int DipWidth, int DipHeight,
        bool HostExists, bool HostIsChild, bool? HostVisible, int? X, int? Y, int? Width, int? Height)
    {
        internal static Geometry? Read(MainWindow owner, WebView2? view)
        {
            if (view == null) return null;
            try
            {
                nint main = new WindowInteropHelper(owner).Handle, host = view.Handle;
                bool child = main != 0 && host != 0 && IsChild(main, host);
                var pt = new NativePoint();
                NativeRect r = default;
                bool rect = child && ClientToScreen(main, ref pt) && GetWindowRect(host, out r);
                return new(PresentationSource.FromVisual(view) is HwndSource s && s.Handle == main &&
                    ReferenceEquals(s.RootVisual, owner), view.IsLoaded, view.IsVisible,
                    (int)Math.Round(view.ActualWidth), (int)Math.Round(view.ActualHeight),
                    host != 0, child, child ? IsWindowVisible(host) : null,
                    rect ? r.Left - pt.X : null, rect ? r.Top - pt.Y : null,
                    rect ? r.Right - r.Left : null, rect ? r.Bottom - r.Top : null);
            }
            catch (Exception) { return null; } // Optional observations cannot manufacture or change a verification result.
        }
    }

    private sealed class IsolationObservation(string scenario) : IDisposable
    {
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly TaskCompletionSource _matchingExit = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private CoreWebView2Environment? _environment;
        private PlainWindow? _plain;
        public string Scope { get; private set; } = IsIsolationScenario(scenario) ? "blocked-before-intervention" : "unmodified-control";
        public string PreEnsure => IsLayoutScenario(scenario) ? "see layoutProbe" : "unavailable: no exact passive hook on first launch and reopen";
        public Geometry? Startup { get; set; }
        public Geometry? AtTrayAttachment { get; set; }
        public Geometry? AtNativeReady { get; set; }
        public Geometry? AfterPassiveVerdict { get; set; }
        public bool SubscribedToOriginalEnvironment { get; private set; }
        public TrayBrowserTrace? Browser { get; private set; }
        public string ReplacementBrowser { get; private set; } = "not-observed";
        public double? ExitWaitMs { get; private set; }
        public bool PlainMappedAtHardBoundary { get; private set; }
        public string PostMismatchDocument { get; set; } = "not-probed";
        internal nint PlainHandle => _plain?.Handle ?? 0;
        private double Now => _clock.Elapsed.TotalMilliseconds;

        private DesktopNotVerified Blocked(string reason)
        {
            Scope = "ineligible: " + reason;
            return new DesktopNotVerified(Scope);
        }

        internal void Prepare(App app, MainWindow owner, CoreWebView2 original)
        {
            Startup = Geometry.Read(owner, owner.WebView);
            uint originalId = 0;
            try { originalId = original.BrowserProcessId; } catch (Exception) { /* optional on untouched controls */ }
            Browser = new(originalId);
            if (!IsIsolationScenario(scenario)) return;
            if (originalId == 0) throw Blocked("original browser identity unavailable");
            try
            {
                var env = original.Environment;
                if (!IsHostedDesktop || !ValidationEnvironmentIsolated() ||
                    !string.Equals(Path.TrimEndingDirectorySeparator(env.UserDataFolder),
                        WebViewDiskCacheMaintenance.UserDataFolder, StringComparison.OrdinalIgnoreCase))
                    throw Blocked("original environment outside isolated default profile");
                env.BrowserProcessExited += SawExit; // Exact environment from the original live core, BEFORE WM_CLOSE.
                _environment = env;
                SubscribedToOriginalEnvironment = true;
            }
            catch (DesktopNotVerified) { throw; }
            catch (Exception) { throw Blocked("original browser exit observation unavailable"); }
            if (scenario == "diag-wpf-empty")
            {
                try { _plain = new PlainWindow(owner); _plain.Show(); }
                catch (Exception) { throw Blocked("independent WPF window could not be mapped"); }
            }
            CheckPlainAndWindows(app, owner);
            if (_plain != null && ReadClientPixels(owner, out _, eligibilityOnly: true, plain: PlainHandle) is { } why)
                throw Blocked("independent WPF window not eligible before close: " + why);
        }

        private void SawExit(object? _, CoreWebView2BrowserProcessExitedEventArgs e)
        {
            // Callback is observational only. A different PID never satisfies the wait, nor does elapsed time.
            try
            {
                Browser!.Exit(e.BrowserProcessId, e.BrowserProcessExitKind == CoreWebView2BrowserProcessExitKind.Normal, Now);
                if (Browser.MatchingExit != "unobserved") _matchingExit.TrySetResult();
            }
            catch (Exception) { /* no matching event is not evidence that the old browser is still alive */ }
        }

        internal void Close() => Browser?.Close(Now);
        internal void Hidden() => Browser?.Hidden(Now);
        internal void Entry() => Browser?.Entry(Now);
        internal void Replacement(CoreWebView2? core)
        {
            try { if (core != null) ReplacementBrowser = Browser?.Compare(core.BrowserProcessId) ?? "unknown"; }
            catch (Exception) { ReplacementBrowser = "unknown"; }
        }

        internal async Task BeforeEntryAsync(App app, MainWindow owner)
        {
            if (!IsIsolationScenario(scenario)) return;
            CheckPlainAndWindows(app, owner);
            if (_plain != null) PlainMappedAtHardBoundary = true;
            if (scenario == "diag-exit-empty")
            {
                double started = Now;
                try { await _matchingExit.Task.WaitAsync(TimeSpan.FromSeconds(10)); }
                catch (TimeoutException) { throw Blocked(Browser!.OtherProcessEvents > 0
                    ? "only other browser exits observed before deadline" : "matching browser exit not observed before deadline"); }
                finally { ExitWaitMs = Now - started; }
                if (!Browser!.ConfirmsExitBeforeEntry) throw Blocked("matching normal browser exit not observed in the close-to-entry interval");
            }
            CheckPlainAndWindows(app, owner);
            if (owner.WebView != null || owner.IsVisible || IsWindowVisible(new WindowInteropHelper(owner).Handle))
                throw Blocked("dashboard did not remain hidden and detached before entry");
            Scope = "eligible";
        }

        internal void CheckPlainAndWindows(App app, MainWindow owner)
        {
            if (!IsIsolationScenario(scenario)) return;
            if (app.Windows.Cast<Window>().Any(w => w.IsVisible && w != owner && w != _plain?.Window))
                throw Blocked("unexpected visible WPF surface");
            if (scenario == "diag-wpf-empty" && _plain?.IsMapped != true)
                throw Blocked("independent WPF window lost its mapping, nonactivation or ownership");
            if (Scope == "eligible" && ReplacementBrowser == "unknown") throw Blocked("replacement browser identity unavailable");
            if (scenario == "diag-exit-empty" && Scope == "eligible" &&
                (Browser?.ConfirmsExitBeforeEntry != true || ReplacementBrowser == "same"))
                throw Blocked("browser identity inconsistent with observed pre-entry exit");
        }

        internal void Finish(bool notVerified)
        {
            if (IsIsolationScenario(scenario) && Scope == "eligible" && notVerified)
                Scope = "ineligible: visual evidence unavailable";
        }

        public void Dispose()
        {
            try { if (_environment != null) _environment.BrowserProcessExited -= SawExit; }
            catch (Exception) { /* app is shutting down */ }
            _plain?.Dispose();
        }
    }

    // Only this disposable harness HWND gets the no-activate tool style. The app/dashboard HWND never changes.
    private sealed class PlainWindow(MainWindow main) : IDisposable
    {
        internal Window Window { get; } = new()
        {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowActivated = false,
            // WPF's ShowInTaskbar=false creates an implicit HWND owner. Use a native tool style instead.
            ShowInTaskbar = true, Focusable = false, Topmost = true, Width = 18, Height = 18,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = SystemParameters.WorkArea.Right - 26, Top = SystemParameters.WorkArea.Bottom - 26,
        };
        private const long NoActivate = 0x08000000, ToolWindow = 0x80, AppWindow = 0x40000;
        private bool _watching, _lost;
        internal nint Handle { get; private set; }
        internal void Show()
        {
            Window.Activated += (_, _) => _lost = true;
            Window.IsVisibleChanged += (_, _) => { if (_watching && !Window.IsVisible) _lost = true; };
            Window.SourceInitialized += (_, _) =>
            {
                Handle = new WindowInteropHelper(Window).Handle;
                nint ex = GetWindowLongPtrW(Handle, -20);
                SetWindowLongPtrW(Handle, -20, (nint)((ex.ToInt64() & ~AppWindow) | NoActivate | ToolWindow));
                HwndSource.FromHwnd(Handle)?.AddHook(OnNativeMessage);
            };
            Window.Show();
            _watching = true;
        }

        private nint OnNativeMessage(nint hwnd, int message, nint wp, nint lp, ref bool handled)
        {
            if (_watching && ((message == 0x0018 && wp == 0) || // WM_SHOWWINDOW, or native hide/destroy
                message == 0x0082 || (message == 0x0047 && lp != 0 &&
                (Marshal.PtrToStructure<NativeWindowPos>(lp).Flags & 0x80) != 0))) _lost = true;
            return 0;
        }
        internal bool IsMapped => _watching && !_lost && Handle != 0 &&
            Window.Dispatcher == main.Dispatcher && Window.Owner == null && GetWindow(Handle, 4 /* GW_OWNER */) == 0 &&
            new WindowInteropHelper(Window).Handle == Handle && HwndSource.FromHwnd(Handle)?.RootVisual == Window &&
            Window.IsVisible && !Window.IsActive && IsWindowVisible(Handle) && !IsIconic(Handle) && Cloaked(Handle) == false &&
            (GetWindowLongPtrW(Handle, -20).ToInt64() & NoActivate) != 0 && GetWindowRect(Handle, out var r) &&
            r.Right > r.Left && r.Bottom > r.Top && WindowFromPoint(new() { X = (r.Left+r.Right)/2, Y = (r.Top+r.Bottom)/2 }) == Handle;
        public void Dispose()
        {
            _watching = false;
            if (Window.IsVisible) Window.Close();
        }
    }

    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsChild(nint parent, nint possibleChild);
    [LibraryImport("user32.dll")] private static partial nint GetWindowLongPtrW(nint hwnd, int index);
    [LibraryImport("user32.dll")] private static partial nint SetWindowLongPtrW(nint hwnd, int index, nint value);
    [LibraryImport("user32.dll")] private static partial nint WindowFromPoint(NativePoint point);
}
