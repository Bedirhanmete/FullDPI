using System.Diagnostics;
using System.Windows;
using FullDPI.Services;

namespace FullDPI;

public partial class App : System.Windows.Application
{
    private Mutex? singleton;
    internal EventWaitHandle? ExitSignal { get; private set; }
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            if (e.Args.Length == 2 && e.Args[0] == "--ui-lifecycle-test")
            { await UiLifecycleTests.RunAsync(e.Args[1]); Shutdown(0); return; }
            if (e.Args.Length == 2 && e.Args[0] == "--render-preview")
            {
                var previewWindow = new MainWindow(previewMode: true);
                _ = new System.Windows.Interop.WindowInteropHelper(previewWindow).EnsureHandle();
                var content = (FrameworkElement)previewWindow.Content;
                var width = (int)previewWindow.Width;
                var height = (int)previewWindow.Height - 48;
                var size = new Size(width, height);
                content.Measure(size); content.Arrange(new Rect(size)); content.UpdateLayout();
                var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(width, height, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                bitmap.Render(content);
                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                using (var file = File.Create(e.Args[1])) encoder.Save(file);
                previewWindow.Close(); Shutdown(0); return;
            }
            if (e.Args.Length == 4 && e.Args[0] == "--worker")
            {
                Shutdown(await DpiEngineService.RunWorkerAsync(int.Parse(e.Args[1]), long.Parse(e.Args[2]), e.Args[3]));
                return;
            }
            var cleanup = e.Args.Contains("--cleanup");
            var networkTest = e.Args.Length >= 2 && e.Args[0] is "--network-test" or "--packet-network-test";
            if (cleanup || networkTest)
            {
                try { using var signal = EventWaitHandle.OpenExisting(@"Global\FullDPI.Exit"); signal.Set(); }
                catch (WaitHandleCannotBeOpenedException) { }
            }
            singleton = new Mutex(false, @"Global\FullDPI.Singleton");
            bool acquired;
            try { acquired = singleton.WaitOne(cleanup || networkTest ? TimeSpan.FromSeconds(70) : TimeSpan.Zero); }
            catch (AbandonedMutexException) { acquired = true; }
            if (!acquired)
            {
                if (!cleanup) MessageBox.Show("FullDPI zaten çalışıyor. Sistem tepsisindeki simgeyi kullanın.", "FullDPI");
                singleton.Dispose(); singleton = null; Shutdown(cleanup ? 1 : 0); return;
            }
            await SystemPolicy.ScriptAsync("Initialize");
            await SystemPolicy.WaitForPreviousWorkerAsync();
            await SystemPolicy.RecoverAsync();
            if (cleanup)
            {
                if (!e.Args.Contains("--keep-startup")) await SystemPolicy.SetStartupAsync(false);
                Shutdown(0); return;
            }
            ExitSignal = new EventWaitHandle(false, EventResetMode.ManualReset, @"Global\FullDPI.Exit");
            ExitSignal.Reset();
            if (networkTest)
            {
                var engine = new DpiEngineService();
                try {
                    var settings = FullDPI.Models.SettingsStore.Load();
                    settings.Profile = "Auto";
                    if (e.Args[0] == "--packet-network-test")
                    {
                        settings.Backend = "Native";
                        settings.Packets = new PacketSettings { BlockQuic = true, Reverse = true, FakeTcp = true, BadChecksum = true };
                    }
                    await engine.StartAsync(settings);
                    File.WriteAllText(e.Args[1], System.Text.Json.JsonSerializer.Serialize(engine.Report, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
                    var code = engine.Report.Usable ? 0 : 2;
                    if (e.Args.Length == 4 && e.Args[2] == "--hold-seconds" && int.TryParse(e.Args[3], out var holdSeconds) && holdSeconds is > 0 and <= 600)
                    {
                        var deadline = DateTimeOffset.UtcNow.AddSeconds(holdSeconds);
                        while (DateTimeOffset.UtcNow < deadline && ExitSignal?.WaitOne(0) != true) {
                            await Task.Delay(500); await engine.PollAsync();
                            if (!engine.IsActive) throw new IOException("Canlı istemci testi sırasında motor durdu.");
                        }
                    }
                    await engine.StopAsync(); Shutdown(code);
                } catch (Exception ex) {
                    SystemPolicy.Log(ex.ToString());
                    File.WriteAllText(e.Args[1], ex.ToString());
                    try { await engine.StopAsync(); } catch (Exception cleanupError) { SystemPolicy.Log(cleanupError.ToString()); }
                    Shutdown(1);
                }
                return;
            }
            DispatcherUnhandledException += (_, args) => {
                SystemPolicy.Log(args.Exception.ToString());
                args.Handled = true;
                MessageBox.Show(args.Exception.Message, "FullDPI — hata");
                if (MainWindow is not MainWindow { IsPermanentlyClosed: false }) Shutdown(1);
            };
            var window = new MainWindow();
            MainWindow = window; window.Show();
            if (e.Args.Contains("--startup") && window.Settings.MinimizeToTray) window.Hide();
            if (e.Args.Contains("--connect")) await window.ConnectOnLaunchAsync();
            else if (e.Args.Contains("--startup") && window.Settings.ConnectOnStartup) await window.ConnectOnStartupAsync();
        }
        catch (Exception ex)
        {
            SystemPolicy.Log(ex.ToString());
            if (e.Args.Length == 2 && (e.Args[0] == "--render-preview" || e.Args[0] == "--ui-lifecycle-test")) File.WriteAllText(e.Args[1] + ".error.txt", ex.ToString());
            else if (!e.Args.Contains("--cleanup") && !e.Args.Contains("--network-test") && !e.Args.Contains("--packet-network-test")) MessageBox.Show(ex.Message, "FullDPI — başlatma hatası");
            Shutdown(1);
        }
    }
    protected override void OnExit(ExitEventArgs e)
    {
        ExitSignal?.Dispose();
        if (singleton != null) { singleton.ReleaseMutex(); singleton.Dispose(); }
        base.OnExit(e);
    }
}
