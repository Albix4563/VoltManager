using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using Drawing = System.Drawing;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using VoltManager.Bridge;
using VoltManager.Localization;
using VoltManager.Models;
using VoltManager.Services;
using Media = System.Windows.Media;

namespace VoltManager;

public partial class MainWindow
{
    private readonly GlobalHotkeyService _globalHotkeys = new();
    private IReadOnlyDictionary<string, bool> _lastHotkeyRegistrations =
        new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
    private HwndSource? _hotkeySource;

    private void BindGlobalHotkeys()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        _hotkeySource ??= HwndSource.FromHwnd(hwnd);
        if (_hotkeySource != null && !_hotkeyHookInstalled)
        {
            _hotkeySource.AddHook(GlobalHotkeyWndProc);
            _hotkeyHookInstalled = true;
        }

        _lastHotkeyRegistrations = _globalHotkeys.Rebind(hwnd, _app.Settings.ReadSnapshot.GlobalHotkeys);
        _bridge?.PushEvent(BridgeEventNames.GlobalHotkeysChanged, new { registrations = _lastHotkeyRegistrations });
    }

    private bool _hotkeyHookInstalled;

    private IntPtr GlobalHotkeyWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmExitSizeMove)
        {
            UpdateAdaptiveMinimumSize();
            return IntPtr.Zero;
        }

        if (msg != GlobalHotkeyService.WmHotkey || !_globalHotkeys.TryGetCommand(wParam.ToInt32(), out var command))
            return IntPtr.Zero;

        handled = true;
        _ = Task.Run(() => _app.ApplyRemoteCommand(command));
        return IntPtr.Zero;
    }
}
