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
    internal static class WpfSetupHost
    {
        private static readonly Lazy<Task<Dispatcher>> Host = new Lazy<Task<Dispatcher>>(Start);
        private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);
        private static string? _timedOut;

        public static void Run(Action action, [CallerMemberName] string caller = "")
        {
            string? previous = Volatile.Read(ref _timedOut);
            if (previous != null)
                throw new InvalidOperationException($"Cannot run {caller}: the setup UI host timed out during {previous}.");

            var startup = Host.Value;
            Wait(startup, $"{caller}: STA initialization");
            var operation = startup.GetAwaiter().GetResult().InvokeAsync(action);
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

        private static void Wait(Task task, string context)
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

        private static Task<Dispatcher> Start()
        {
            var ready = new TaskCompletionSource<Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                try
                {
                    // App's constructor queues its real installer OnStartup when the dispatcher runs.
                    _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown, Resources = LoadTheme() };
                    I18n.Initialize("en");
                    ready.SetResult(Dispatcher.CurrentDispatcher);
                }
                catch (Exception ex)
                {
                    ready.SetException(ex);
                    return;
                }
                Dispatcher.Run();
            }) { IsBackground = true, Name = "VoltManager setup UI tests" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return ready.Task;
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
