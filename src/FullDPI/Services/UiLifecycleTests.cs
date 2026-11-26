using System.Windows.Threading;

namespace FullDPI.Services;

internal static class UiLifecycleTests
{
    public static async Task RunAsync(string outputPath)
    {
        var results = new List<string>();
        var errors = new List<string>();
        void OnError(object sender, DispatcherUnhandledExceptionEventArgs e) { errors.Add(e.Exception.ToString()); e.Handled = true; }
        System.Windows.Application.Current.DispatcherUnhandledException += OnError;
        async Task Until(Func<bool> condition)
        {
            var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
            while (!condition()) { if (DateTimeOffset.UtcNow > deadline) throw new TimeoutException("WPF lifecycle wait timed out."); await Task.Delay(15); }
        }
        void Check(bool ok, string name) { if (!ok) throw new InvalidOperationException(name); results.Add("PASS: " + name); }
        MainWindow Make(Func<Task> cleanup, bool tray = false)
        {
            var window = new MainWindow(previewMode: true) { CleanupForLifecycleTest = cleanup, Opacity = 0, ShowInTaskbar = false };
            window.Settings.MinimizeToTray = tray; window.Show(); return window;
        }
        try
        {
            foreach (var asynchronous in new[] { false, true })
            {
                var calls = 0;
                var window = Make(async () => { calls++; if (asynchronous) await Task.Delay(25); });
                window.Close();
                Check(!window.IsPermanentlyClosed, "Closing first cancels before cleanup (async=" + asynchronous + ")");
                await Until(() => window.IsPermanentlyClosed);
                Check(calls == 1 && !window.IsVisible, "Close completes once without reentering Closing (async=" + asynchronous + ")");
                window.RestoreForLifecycleTest();
                Check(!window.IsVisible, "Closed window cannot be restored");
            }
            {
                var calls = 0;
                var window = Make(async () => { calls++; await Task.Delay(30); });
                window.RequestExit(); window.RequestExit(); window.RequestExit();
                await Until(() => window.IsPermanentlyClosed);
                Check(calls == 1, "Repeated exit requests run cleanup only once");
            }
            {
                var calls = 0;
                var window = Make(() => { calls++; return Task.FromException(new IOException("Expected cleanup failure")); });
                window.Close(); await Until(() => calls == 1 && window.IsEnabled);
                Check(!window.IsPermanentlyClosed && window.IsVisible, "Cleanup failure leaves a usable open window");
                window.CleanupForLifecycleTest = () => Task.CompletedTask;
                window.RequestExit(); await Until(() => window.IsPermanentlyClosed);
                Check(true, "Exit can be retried after cleanup failure");
            }
            {
                var calls = 0;
                var window = Make(() => { calls++; return Task.CompletedTask; }, tray: true);
                window.Close();
                Check(!window.IsVisible && !window.IsPermanentlyClosed && calls == 0, "Close to tray hides without cleanup");
                window.RequestExit(); await Until(() => window.IsPermanentlyClosed);
                Check(calls == 1, "Exit from tray closes permanently");
            }
            {
                var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var calls = 0;
                var window = Make(() => { calls++; return Task.CompletedTask; });
                var operation = window.RunOperationForLifecycleTestAsync(() => pending.Task);
                window.RequestExit(); await Task.Delay(25);
                Check(!window.IsPermanentlyClosed && calls == 0, "Exit waits for active operation");
                pending.SetResult(); await operation; await Until(() => window.IsPermanentlyClosed);
                Check(calls == 1, "Pending exit completes after operation");
            }
            Check(errors.Count == 0, "No unhandled WPF lifecycle exceptions");
        }
        finally
        {
            System.Windows.Application.Current.DispatcherUnhandledException -= OnError;
            File.WriteAllLines(outputPath, results.Concat(errors));
        }
    }
}
