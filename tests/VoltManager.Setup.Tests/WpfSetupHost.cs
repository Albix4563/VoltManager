using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Threading;
using System.Xml.Linq;
using VoltManager.Setup.Engine;

namespace VoltManager.Setup.Tests
{
    // Localization is process-wide: do not run the STA collection alongside other tests.
    [CollectionDefinition(SetupUiCollection.Name, DisableParallelization = true)]
    public sealed class SetupUiCollection : ICollectionFixture<WpfSetupHost>
    {
        public const string Name = "Setup UI";
    }

    public sealed class WpfSetupHost : IDisposable
    {
        private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);
        private readonly Lazy<(Thread Thread, Task<Application> Startup)> _host =
            new Lazy<(Thread, Task<Application>)>(Start);
        private string? _timedOut;
        private bool _disposed;

        public void Run(Action action, [CallerMemberName] string caller = "")
        {
            if (_disposed) throw new ObjectDisposedException(nameof(WpfSetupHost));
            string? previous = Volatile.Read(ref _timedOut);
            if (previous != null)
                throw new InvalidOperationException($"Cannot run {caller}: the setup UI host timed out during {previous}.");

            var startup = _host.Value.Startup;
            Wait(startup, $"{caller}: STA initialization");
            var operation = startup.GetAwaiter().GetResult().Dispatcher.InvokeAsync(action);
            try
            {
                Wait(operation.Task, $"{caller}: dispatcher action");
            }
            catch (TimeoutException)
            {
                operation.Abort(); // Cancel a still-queued callback; a running action cannot be interrupted safely.
                throw;
            }
            operation.Task.GetAwaiter().GetResult(); // Preserve the original test exception.
        }

        public void Dispose()
        {
            if (_disposed) return;
            if (!_host.IsValueCreated)
            {
                _disposed = true;
                return;
            }

            var (thread, startup) = _host.Value;
            if (Thread.CurrentThread == thread)
                throw new InvalidOperationException("The setup UI host must be disposed off its STA thread.");
            _disposed = true;

            // Arrange cleanup even if a timed-out startup completes after disposal begins.
            var shutdown = startup.ContinueWith(completed =>
            {
                // Run reports startup failures; Start handles any partially initialized app.
                if (completed.Status != TaskStatus.RanToCompletion) return Task.CompletedTask;
                var application = completed.GetAwaiter().GetResult();
                return application.Dispatcher.InvokeAsync(() => StopDispatcher(application)).Task;
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default).Unwrap();
            if (!thread.Join(Limit))
            {
                // Prefer a concrete dispatcher failure over a secondary teardown timeout.
                if (shutdown.IsFaulted) shutdown.GetAwaiter().GetResult();
                throw new TimeoutException($"The setup UI STA thread did not exit within {Limit.TotalSeconds}s.");
            }
            Wait(shutdown, "STA shutdown request");
            shutdown.GetAwaiter().GetResult();
        }

        private void Wait(Task task, string context)
        {
            // Dispatcher.Invoke's timeout does not bound an action once it has started.
            using var timer = new CancellationTokenSource();
            if (Task.WhenAny(task, Task.Delay(Limit, timer.Token)).GetAwaiter().GetResult() != task)
            {
                Interlocked.CompareExchange(ref _timedOut, context, null);
                throw new TimeoutException($"Setup UI timed out after {Limit.TotalSeconds}s during {context}.");
            }
            timer.Cancel();
        }

        private static (Thread, Task<Application>) Start()
        {
            var ready = new TaskCompletionSource<Application>(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                Application? application = null;
                try
                {
                    // App's constructor queues its real installer OnStartup when the dispatcher runs.
                    application = new Application();
                    application.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                    application.Resources = LoadTheme();
                    I18n.Initialize("en");
                    ready.SetResult(application);
                }
                catch (Exception ex)
                {
                    ready.SetException(ex);
                    if (application == null) return;
                    StopDispatcher(application);
                }
                Dispatcher.Run();
            }) { IsBackground = true, Name = "VoltManager setup UI tests" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return (thread, ready.Task);
        }

        private static void StopDispatcher(Application application)
        {
            try { application.Shutdown(); }
            finally
            {
                // App.Shutdown queues application cleanup at Normal. Enqueue exit
                // behind it at the same priority to stop our separate Dispatcher.Run loop.
                application.Dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal);
            }
        }

        private static ResourceDictionary LoadTheme()
        {
            // App.InitializeComponent cannot be reused on a test subclass: WPF checks that the
            // concrete root type and its BAML belong to the same assembly. Parse only the theme.
            using Stream source = typeof(WpfSetupHost).Assembly.GetManifestResourceStream("SetupThemeSource.xaml")
                ?? throw new InvalidOperationException("The setup theme source was not embedded.");
            var app = XElement.Load(source);
            var ns = app.Name.Namespace;
            var resources = app.Element(ns + "Application.Resources")
                ?? throw new InvalidOperationException("App.xaml no longer declares Application.Resources.");
            // App.Resources may contain implicit dictionary entries, or an explicit dictionary.
            var entries = resources.Elements().ToArray();
            var explicitDictionary = entries.Length == 1 && entries[0].Name == ns + "ResourceDictionary";
            var dictionary = explicitDictionary ? new XElement(entries[0]) : new XElement(ns + "ResourceDictionary", entries);
            foreach (var attribute in resources.Attributes().Concat(app.Attributes()).Where(a => a.IsNamespaceDeclaration))
                if (dictionary.Attribute(attribute.Name) == null)
                    dictionary.Add(new XAttribute(attribute));
            var context = new ParserContext
            {
                BaseUri = new Uri($"pack://application:,,,/{typeof(App).Assembly.GetName().Name};component/App.xaml")
            };
            return (ResourceDictionary)XamlReader.Parse(dictionary.ToString(), context);
        }
    }
}
