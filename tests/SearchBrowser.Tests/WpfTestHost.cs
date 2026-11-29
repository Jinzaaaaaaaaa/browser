using System.Windows;
using System.Windows.Threading;
using SearchBrowser;
using Xunit;

namespace SearchBrowser.Tests;

[CollectionDefinition("WPF tests", DisableParallelization = true)]
public sealed class WpfTestCollection;

internal static class WpfTestHost
{
    private sealed class TestApp : App
    {
        protected override void OnStartup(StartupEventArgs e) { }
        protected override void OnExit(ExitEventArgs e) { }
    }

    private static readonly Lazy<Task<Dispatcher>> DispatcherTask = new(StartDispatcher);

    public static async Task RunAsync(Func<App, Task> action)
    {
        var dispatcher = await DispatcherTask.Value.WaitAsync(TimeSpan.FromSeconds(15));
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = dispatcher.BeginInvoke(new Action(async () =>
        {
            try { await action((App)Application.Current); completion.TrySetResult(true); }
            catch (Exception exception) { completion.TrySetException(exception); }
        }));
        await completion.Task.WaitAsync(TimeSpan.FromSeconds(45));
    }

    private static Task<Dispatcher> StartDispatcher()
    {
        var ready = new TaskCompletionSource<Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
                var app = new TestApp { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/SearchBrowser;component/Themes/DarkTheme.xaml", UriKind.Relative) });
                app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/SearchBrowser;component/Themes/SharedStyles.xaml", UriKind.Relative) });
                ready.TrySetResult(dispatcher);
                Dispatcher.Run();
            }
            catch (Exception exception) { ready.TrySetException(exception); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return ready.Task;
    }
}
