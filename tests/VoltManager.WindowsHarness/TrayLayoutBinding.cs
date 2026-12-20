using System.Windows;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Wpf;

namespace VoltManager.WindowsHarness;

internal sealed partial class TrayLifecycleSmoke
{
    private static bool IsLayoutScenario(string scenario) => scenario is "diag-layout-control" or "diag-layout-gated";
    private TrayLayoutTrial? _layout;
#if VOLTMANAGER_VALIDATION_HOOKS
    private MainWindow? _layoutOwner;
#endif
    private WebView2? _layoutEntryChild;

    private void SetLayoutHook(bool enable)
    {
#if VOLTMANAGER_VALIDATION_HOOKS
        MainWindow.ValidationLayoutTrial = enable ? ObserveLayoutEnsure : null;
#else
        if (enable) throw new DesktopNotVerified("Layout comparison requires the isolated validation build.");
#endif
    }

#if VOLTMANAGER_VALIDATION_HOOKS
    private Task ObserveLayoutEnsure(MainWindow owner, WebView2 child, bool startup, Func<bool> current,
        Func<bool> expired, CancellationToken lifetime, Func<Task> ensure)
    {
        if (startup) _layoutOwner ??= owner;
        LayoutSnapshot Read()
        {
            // Normalized WPF facts only: never request/inspect a native child HWND, controller or document.
            if (!current() || !ReferenceEquals(owner, _layoutOwner) || !ReferenceEquals(owner.WebView, child) ||
                !startup && !ReferenceEquals(_layoutEntryChild, child))
                return new(false, false, false, false, false, false, null, null);
            bool ownsSource = PresentationSource.FromVisual(owner) is HwndSource source && !source.IsDisposed &&
                ReferenceEquals(source.RootVisual, owner) && ReferenceEquals(source, PresentationSource.FromVisual(child)) &&
                ReferenceEquals(Window.GetWindow(child), owner);
            var size = child.RenderSize;
            return new(owner.RootGrid.Children.Contains(child), owner.HasVisibleResourceSurface, ownsSource,
                child.IsLoaded, child.IsMeasureValid, child.IsArrangeValid,
                double.IsFinite(size.Width) ? size.Width : null, double.IsFinite(size.Height) ? size.Height : null);
        }
        Action Listen(Action wake)
        {
            void Loaded(object _, RoutedEventArgs __) => wake();
            void Layout(object? _, EventArgs __) => wake();
            child.Loaded += Loaded;
            child.LayoutUpdated += Layout;
            owner.ValidationLayoutSurfaceChanged += wake;
            return () =>
            {
                child.Loaded -= Loaded;
                child.LayoutUpdated -= Layout;
                owner.ValidationLayoutSurfaceChanged -= wake;
            };
        }
        return _layout!.EnsureAsync(startup, Read, expired, Listen, lifetime, ensure);
    }
#endif
}
