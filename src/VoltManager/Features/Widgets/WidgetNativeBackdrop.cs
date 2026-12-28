using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Drawing = System.Drawing;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using VoltManager.Models;
using VoltManager.Performance;

using VoltManager.Interop;
using VoltManager.Host;
using VoltManager.WebView;
using static VoltManager.Interop.NativeMethods;

namespace VoltManager.Features.Widgets;

public partial class WidgetWindow
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int WcaAccentPolicy = 19;
    private const int AccentDisabled = 0;
    private const int AccentEnableBlurBehind = 3;
    private const int AccentEnableAcrylicBlurBehind = 4;
    private WidgetAppearance _appearance = new();
    private WidgetAppearance _requestedAppearance = new();
    private IntPtr _requestedAppearanceHwnd;

    internal bool MatchesAppearance(WidgetAppearance appearance)
        => _requestedAppearance.ValueEquals(appearance);

    internal void ApplyAppearance(WidgetAppearance appearance)
    {
        if (_closed) return;
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.InvokeAsync(() => ApplyAppearance(appearance));
            return;
        }

        var normalized = (appearance ?? new WidgetAppearance()).CloneNormalized();
        var hwnd = (PresentationSource.FromVisual(this) as HwndSource)?.Handle ?? IntPtr.Zero;
        if (_requestedAppearanceHwnd == hwnd && _requestedAppearance.ValueEquals(normalized)) return;
        _requestedAppearance = normalized.CloneNormalized();
        _requestedAppearanceHwnd = IntPtr.Zero;
        _appearance = EffectiveAppearance(normalized, _context.ResourcePressureState().Profile);
        SetPresentationBackgrounds();
        ApplyNativeAppearanceSafe(pushFallbackToWeb: false);
        PushAppearanceEvent();
    }

    internal static string ResolveEffectiveAppearanceMaterial(string requestedMaterial, ResourceProfile profile)
    {
        string normalized = WidgetAppearance.NormalizeMaterial(requestedMaterial);
        return profile is ResourceProfile.Gaming or ResourceProfile.Critical
            ? "solid"
            : normalized;
    }

    internal static WidgetAppearance EffectiveAppearance(WidgetAppearance requested, ResourceProfile profile)
    {
        var copy = requested.CloneNormalized();
        copy.Material = ResolveEffectiveAppearanceMaterial(copy.Material, profile);
        return copy;
    }

    private void PushAppearanceEvent()
        => _bridge?.PushEvent(BridgeEventNames.WidgetAppearanceChanged, _appearance.CloneNormalized());

    private bool IsEffectiveSolid => string.Equals(
        ResolveEffectiveAppearanceMaterial(_appearance.Material, _context.ResourcePressureState().Profile),
        "solid",
        StringComparison.OrdinalIgnoreCase);

    private void SetWebViewBackgroundForAppearance()
    {
        WebView.DefaultBackgroundColor = IsEffectiveSolid
            ? Drawing.Color.FromArgb(255, 14, 26, 46)
            : Drawing.Color.Transparent;
    }

    private void SetPresentationBackgrounds()
    {
        if (IsEffectiveSolid)
        {
            SetResourceReference(BackgroundProperty, "ThemeBackgroundBrush");
            RootGrid.SetResourceReference(System.Windows.Controls.Panel.BackgroundProperty, "ThemeBackgroundBrush");
        }
        else
        {
            Background = Brushes.Transparent;
            RootGrid.Background = Brushes.Transparent;
        }
        SetWebViewBackgroundForAppearance();
    }

    private void ApplyNativeAppearanceSafe(bool pushFallbackToWeb = true)
    {
        if (PresentationSource.FromVisual(this) is not HwndSource source || source.Handle == IntPtr.Zero)
            return;
        if (_requestedAppearanceHwnd == source.Handle)
            return;

        ResourceProfile profile = _context.ResourcePressureState().Profile;
        var requested = _requestedAppearance.CloneNormalized();
        var effective = EffectiveAppearance(requested, profile);
        _requestedAppearanceHwnd = source.Handle;
        if (!_appearance.ValueEquals(effective))
        {
            _appearance = effective.CloneNormalized();
            SetPresentationBackgrounds();
        }

        try
        {
            if (!TryApplyNativeAppearance(source, requested.Material, profile))
                throw new InvalidOperationException("Native material API returned failure.");
        }
        catch (Exception ex)
        {
            Logger.Warn($"Widget '{_type}' appearance '{requested.Material}' failed; using solid: {ex.Message}");
            _appearance = new WidgetAppearance
            {
                Material = "solid",
                Tint = requested.Tint,
                Gradient = requested.Gradient,
                Intensity = requested.Intensity,
            };
            SetPresentationBackgrounds();
            try
            {
                _ = TryApplyNativeAppearance(source, "solid", profile);
            }
            catch (Exception resetEx) { Logger.Warn($"Widget '{_type}' native appearance reset failed: {resetEx.Message}"); }
            if (pushFallbackToWeb) PushAppearanceEvent();
        }
    }

    private static bool TryApplyNativeAppearance(HwndSource source, string material, ResourceProfile profile = ResourceProfile.Full)
    {
        string effectiveMaterial = ResolveEffectiveAppearanceMaterial(material, profile);
        IntPtr hwnd = source.Handle;
        if (!TryClearNativeEffects(hwnd)) return false;

        if (string.Equals(effectiveMaterial, "solid", StringComparison.OrdinalIgnoreCase))
        {
            source.CompositionTarget.BackgroundColor = Color.FromRgb(14, 26, 46);
            var opaqueMargins = new MARGINS();
            return DwmExtendFrameIntoClientArea(hwnd, ref opaqueMargins) == 0;
        }

        source.CompositionTarget.BackgroundColor = Colors.Transparent;
        var glassMargins = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        if (DwmExtendFrameIntoClientArea(hwnd, ref glassMargins) != 0) return false;
        // A borderless popup only gets per-pixel alpha from DWM once blur-behind is enabled;
        // an empty blur region keeps it see-through without blurring (same trick as winit/Tauri).
        // Without it transparent pixels (and the rounded corners) are composed as black.
        if (!TrySetBlurBehind(hwnd, enable: true)) return false;

        if (string.Equals(effectiveMaterial, "transparent", StringComparison.OrdinalIgnoreCase))
            return true;

        if (!string.Equals(effectiveMaterial, "acrylic", StringComparison.OrdinalIgnoreCase))
            return false;

        int dark = 1;
        _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));
        // Near-zero native tint: the user-selected tint/gradient is painted by the page CSS.
        // Alpha must stay > 0, Windows 10 acrylic glitches with a fully transparent gradient.
        if (TrySetAccent(hwnd, AccentEnableAcrylicBlurBehind, 0x01000000)) return true;
        return TrySetAccent(hwnd, AccentEnableBlurBehind, 0);
    }

    private static bool TryClearNativeEffects(IntPtr hwnd)
    {
        bool accentCleared = TrySetAccent(hwnd, AccentDisabled, 0);
        return TrySetBlurBehind(hwnd, enable: false) && accentCleared;
    }

    private static bool TrySetBlurBehind(IntPtr hwnd, bool enable)
    {
        const int DwmBbEnable = 0x1;
        const int DwmBbBlurRegion = 0x2;
        IntPtr region = enable ? CreateRectRgn(0, 0, -1, -1) : IntPtr.Zero;
        try
        {
            var blur = new DWM_BLURBEHIND
            {
                dwFlags = enable ? DwmBbEnable | DwmBbBlurRegion : DwmBbEnable,
                fEnable = enable ? 1 : 0,
                hRgnBlur = region,
            };
            return DwmEnableBlurBehindWindow(hwnd, ref blur) == 0;
        }
        finally
        {
            if (region != IntPtr.Zero) DeleteObject(region);
        }
    }

    private static bool TrySetAccent(IntPtr hwnd, int state, uint gradientColor)
    {
        var policy = new ACCENT_POLICY
        {
            AccentState = state,
            AccentFlags = 2,
            GradientColor = gradientColor,
        };
        IntPtr dataPtr = Marshal.AllocHGlobal(Marshal.SizeOf<ACCENT_POLICY>());
        try
        {
            Marshal.StructureToPtr(policy, dataPtr, false);
            var data = new WINDOWCOMPOSITIONATTRIBDATA
            {
                Attribute = WcaAccentPolicy,
                Data = dataPtr,
                SizeOfData = new IntPtr(Marshal.SizeOf<ACCENT_POLICY>()),
            };
            return SetWindowCompositionAttribute(hwnd, ref data);
        }
        finally
        {
            Marshal.FreeHGlobal(dataPtr);
        }
    }
}
