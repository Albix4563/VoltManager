#pragma warning disable CA1416
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using VoltManager.Models;

namespace VoltManager.Services;

/// <summary>
/// Shell icon handlers and WPF bitmap creation are run on one background STA dispatcher.
/// This keeps launcher discovery off the UI thread while preserving the apartment/message-pump
/// environment used by the working interactive add path.
/// </summary>
internal static class LauncherIconStaDispatcher
{
    private static readonly Lazy<Dispatcher> StaDispatcher = new(CreateDispatcher, LazyThreadSafetyMode.ExecutionAndPublication);
    private static readonly object Gate = new();
    private static bool _shutdown;

    public static async Task<T> InvokeAsync<T>(Func<T> action, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        DispatcherOperation<T> operation;
        lock (Gate)
        {
            ObjectDisposedException.ThrowIf(_shutdown, typeof(LauncherIconStaDispatcher));
            operation = StaDispatcher.Value.InvokeAsync(action, DispatcherPriority.Background, ct);
        }
        T result = await operation.Task.ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return result;
    }

    public static void Shutdown()
    {
        lock (Gate)
        {
            _shutdown = true;
            if (StaDispatcher.IsValueCreated)
                StaDispatcher.Value.BeginInvokeShutdown(DispatcherPriority.Send);
        }
    }

    private static Dispatcher CreateDispatcher()
    {
        var ready = new TaskCompletionSource<Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            ready.TrySetResult(dispatcher);
            Dispatcher.Run();
        })
        {
            IsBackground = true,
            Name = "VoltManager.LauncherIcons.STA",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return ready.Task.GetAwaiter().GetResult();
    }
}
