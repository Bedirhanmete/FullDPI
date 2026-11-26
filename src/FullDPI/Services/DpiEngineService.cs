using System.Diagnostics;
using System.Net;
using System.Text.Json;
using FullDPI.Models;
using Microsoft.Win32;

namespace FullDPI.Services;

internal sealed class DpiEngineService
{
    public const string StopEvent = @"Global\FullDPI.Stop";
    private Process? worker;
    private EventWaitHandle? stop;
    public bool IsActive => worker is { HasExited: false } && File.Exists(Path.Combine(SystemPolicy.Root, "ready"));
    public bool HasSession => worker != null;
    public bool HasExitedWorker => worker is { HasExited: true };
    public event Action? UnexpectedExit;
    public DateTimeOffset? ConnectedAt { get; private set; }
    private ConnectionReport reportCache = new();
    private DateTime reportTimestamp;
    private long nextReportCheck;
    public ConnectionReport Report
    {
        get {
            var now = Environment.TickCount64;
            if (now < nextReportCheck) return reportCache;
            nextReportCheck = now + (ConnectedAt != null ? 2000 : 200);
            var stamp = File.GetLastWriteTimeUtc(ConnectionReport.ReportPath);
            if (stamp != reportTimestamp) { reportCache = ConnectionReport.Read(); reportTimestamp = stamp; }
            return reportCache;
        }
    }
    public void RequestStop() => stop?.Set();

    public async Task StartAsync(Settings settings)
    {
        if (worker != null) throw new InvalidOperationException("Önce mevcut oturumu durdurun.");
        var domains = DomainPolicy.Effective(settings.Targets, settings.Exclusions);
        if (domains.Length == 0) throw new InvalidOperationException("İstisnalar sonrası etkin hedef kalmadı.");
        if (settings.Ttl is < 1 or > 64) throw new ArgumentException("TTL 1–64 aralığında olmalıdır.");
        _ = EngineProfiles.Candidates(settings.Profile);
        if (settings.Backend is not ("GoodbyeDPI" or "Native")) throw new ArgumentException("Geçersiz motor.");
        if (settings.Backend == "Native") settings.Packets.Options(settings.Ttl).Validate();
        foreach (var file in new[] { "goodbyedpi.exe", "WinDivert.dll", "WinDivert64.sys" })
            if (!File.Exists(Path.Combine(AppContext.BaseDirectory, "engine", file)))
                throw new FileNotFoundException("Motor dosyası eksik. engine/README.md yönergelerini izleyin.", file);
        EngineProfiles.ValidateEngine(Path.Combine(AppContext.BaseDirectory, "engine", "goodbyedpi.exe"));
        await SystemPolicy.RecoverAsync();
        nextReportCheck = 0; reportTimestamp = default;
        File.Delete(Path.Combine(SystemPolicy.Root, "ready"));
        File.Delete(Path.Combine(SystemPolicy.Root, "error.txt"));
        File.Delete(Path.Combine(SystemPolicy.Root, "retest"));
        var state = new SessionState { Domains = domains, Dns = settings.DnsServers(), Ttl = settings.Ttl, Provider = settings.Provider, Profile = settings.Profile, BrowserCompatibility = settings.BrowserCompatibility,
            Backend = settings.Backend, Packets = settings.Packets, PreexistingDrivers = WinDivertServices() };
        File.WriteAllText(SystemPolicy.Journal + ".tmp", JsonSerializer.Serialize(state));
        File.Move(SystemPolicy.Journal + ".tmp", SystemPolicy.Journal, true);
        new ConnectionReport { Phase = "starting", Detail = "Seçici DNS ve DPI motoru hazırlanıyor…" }.Save();
        stop = new EventWaitHandle(false, EventResetMode.ManualReset, StopEvent);
        stop.Reset();
        var parent = Process.GetCurrentProcess();
        worker = new Process { StartInfo = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true } };
        worker.StartInfo.ArgumentList.Add("--worker");
        worker.StartInfo.ArgumentList.Add(parent.Id.ToString());
        worker.StartInfo.ArgumentList.Add(parent.StartTime.ToUniversalTime().Ticks.ToString());
        worker.StartInfo.ArgumentList.Add(state.Tag);
        try
        {
            try { worker.Start(); }
            catch { worker.Dispose(); worker = null; throw; }
            for (var i = 0; i < 2700; i++)
            {
                if (worker.HasExited) throw new InvalidOperationException(stop.WaitOne(0) ? "Bağlantı iptal edildi." : ReadError());
                if (IsActive) { ConnectedAt = DateTimeOffset.Now; nextReportCheck = 0; return; }
                await Task.Delay(100);
            }
            throw new TimeoutException("Motor başlatma zaman aşımına uğradı.");
        }
        catch { await StopAsync(); throw; }
    }

    // Service keys are enumerated from the registry: same names as Win32_SystemDriver, without spawning PowerShell.
    private static string[] WinDivertServices()
    {
        try {
            using var services = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
            return services?.GetSubKeyNames().Where(n => n.StartsWith("WinDivert", StringComparison.OrdinalIgnoreCase)).ToArray() ?? [];
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return []; }
    }

    // Warms the DoH cache so the first probe does not pay for cold lookups. Failures are ignored.
    private static async Task PrewarmDnsAsync()
    {
        using var cap = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await Task.WhenAll(new[] { "discord.com", "gateway.discord.gg", "cdn.discordapp.com" }.Select(async host => {
            try { await Dns.GetHostAddressesAsync(host, cap.Token); } catch { }
        }));
    }

    public string ReadError() => File.Exists(Path.Combine(SystemPolicy.Root, "error.txt"))
        ? File.ReadAllText(Path.Combine(SystemPolicy.Root, "error.txt")) : "Motor beklenmedik biçimde durdu. Tanılama günlüğünü inceleyin.";

    public async Task PollAsync()
    {
        if (worker is not { HasExited: true }) return;
        await StopAsync();
        UnexpectedExit?.Invoke();
    }

    public async Task StopAsync()
    {
        stop?.Set();
        if (worker != null)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(55));
            try { await worker.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) { worker.Kill(true); await worker.WaitForExitAsync(); }
            worker.Dispose(); worker = null;
        }
        stop?.Dispose(); stop = null;
        ConnectedAt = null;
        await SystemPolicy.RecoverAsync();
        File.Delete(Path.Combine(SystemPolicy.Root, "ready"));
    }

    public static async Task<int> RunWorkerAsync(int parentId, long parentTicks, string expectedTag)
    {
        using var workerLock = new FileStream(Path.Combine(SystemPolicy.Root, "worker.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        Process? engine = null;
        Process? parent = null;
        NativeJob? job = null;
        SelectiveDnsProxy? dns = null;
        DpiBypassWorker? native = null;
        using var lifetime = new CancellationTokenSource();
        var monitor = Task.CompletedTask;
        async Task StopEngineAsync()
        {
            if (engine == null) return;
            if (!engine.HasExited) { engine.Kill(true); await engine.WaitForExitAsync(); await Task.Delay(150); }
            engine.Dispose(); engine = null;
        }
        void StartEngine(string profile, string list, int ttl)
        {
            engine = new Process { StartInfo = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "engine", "goodbyedpi.exe")) {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = SystemPolicy.Root,
                RedirectStandardOutput = true, RedirectStandardError = true
            }};
            foreach (var arg in EngineProfiles.Arguments(profile, ttl, list)) engine.StartInfo.ArgumentList.Add(arg);
            SystemPolicy.Log("DPI profili: " + profile + " " + string.Join(" ", engine.StartInfo.ArgumentList));
            engine.OutputDataReceived += (_, e) => { if (e.Data != null) SystemPolicy.Log(e.Data); };
            engine.ErrorDataReceived += (_, e) => { if (e.Data != null) SystemPolicy.Log(e.Data); };
            try { engine.Start(); }
            catch { engine.Dispose(); engine = null; throw; }
            job!.Assign(engine); engine.BeginOutputReadLine(); engine.BeginErrorReadLine();
        }
        try
        {
            parent = Process.GetProcessById(parentId);
            if (parent.StartTime.ToUniversalTime().Ticks != parentTicks) throw new InvalidOperationException("Ana işlem kimliği değişti.");
            using var stop = EventWaitHandle.OpenExisting(StopEvent);
            var state = JsonSerializer.Deserialize<SessionState>(File.ReadAllText(SystemPolicy.Journal))!;
            if (state.Tag != expectedTag) throw new InvalidOperationException("Oturum kimliği değişti.");
            var list = Path.Combine(SystemPolicy.Root, "custom_blacklist.txt");
            File.WriteAllLines(list, state.Domains.Select(DomainPolicy.Normalize), new System.Text.UTF8Encoding(false));
            dns = new SelectiveDnsProxy(state.Domains, state.Provider, state.Dns, filterHttpsRecords: state.BrowserCompatibility);
            monitor = Task.Run(async () => {
                try {
                    while (!lifetime.IsCancellationRequested) {
                        if (stop.WaitOne(0) || parent.HasExited) { lifetime.Cancel(); break; }
                        await Task.Delay(1000, lifetime.Token);
                    }
                } catch (OperationCanceledException) { }
                catch (ObjectDisposedException) { lifetime.Cancel(); }
            });
            await SystemPolicy.ScriptAsync("Apply");
            await PrewarmDnsAsync();
            lifetime.Token.ThrowIfCancellationRequested();
            job = new NativeJob();
            var discord = state.Domains.Any(d => DomainPolicy.IsWithin("discord.com", d));
            if (state.Backend == "Native")
            {
                native = new DpiBypassWorker(state.Domains, state.Packets.Options(state.Ttl));
                new ConnectionReport { Phase = "testing", Profile = "Native", Detail = "C# WinDivert · Discord erişimi test ediliyor…" }.Save();
                if (discord) SystemPolicy.Log("Native hızlı test: " + (await ConnectionProbe.QuickAsync("Native", lifetime.Token)).Detail);
                var nativeReport = await ConnectionProbe.DiscordAsync("Native", state.Domains, lifetime.Token);
                if (!native.IsHealthy || !dns.IsHealthy) throw new IOException("C# WinDivert veya DNS motoru durdu.");
                nativeReport.Phase = "ready"; nativeReport.Save();
                File.WriteAllText(Path.Combine(SystemPolicy.Root, "ready"), "active");
                while (!lifetime.IsCancellationRequested)
                {
                    if (!native.IsHealthy || !dns.IsHealthy) throw new IOException("C# WinDivert veya DNS motoru durdu.");
                    var retest = Path.Combine(SystemPolicy.Root, "retest");
                    if (File.Exists(retest))
                    {
                        try { File.Delete(retest); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                        var report = await ConnectionProbe.DiscordAsync("Native", state.Domains, lifetime.Token);
                        report.Phase = "ready"; report.Save();
                    }
                    await Task.Delay(1000, lifetime.Token);
                }
                return 0;
            }
            // Returns false if the engine exits within the startup window; the caller then skips that profile.
            async Task<bool> EngineStartedAsync()
            {
                for (var i = 0; i < 3; i++)
                {
                    await Task.Delay(100, lifetime.Token);
                    if (engine!.HasExited) return false;
                }
                return true;
            }
            ConnectionReport? best = null;
            var history = new EngineProfileHistory(Path.Combine(SystemPolicy.Root, "profile-history.json"));
            var networkKey = EngineProfileHistory.NetworkKey(state);
            var preferred = state.Profile == "Auto" ? history.Find(networkKey) : null;
            var candidates = EngineProfiles.Candidates(state.Profile);
            if (preferred != null) candidates = new[] { preferred }.Concat(candidates).Distinct().ToArray();
            string? running = null;
            foreach (var profile in discord ? candidates : candidates.Take(1))
            {
                await StopEngineAsync();
                new ConnectionReport { Phase = "testing", Profile = profile, Detail = EngineProfiles.Name(profile) + " · Discord DNS / HTTPS / Gateway test ediliyor…" }.Save();
                StartEngine(profile, list, state.Ttl); running = profile;
                if (!await EngineStartedAsync()) { SystemPolicy.Log($"{profile} başlatılamadı: {engine!.ExitCode}"); continue; }
                if (!discord) { best = new ConnectionReport { Profile = profile }; break; }
                var quick = await ConnectionProbe.QuickAsync(profile, lifetime.Token);
                if (quick.TimedOut) quick = await ConnectionProbe.QuickAsync(profile, lifetime.Token);
                SystemPolicy.Log(profile + " hızlı: " + quick.Detail);
                if (best == null || quick.Usable || (quick.ApiVerified && !best.ApiVerified)) best = quick;
                if (quick.Usable) break;
            }
            if (best == null) throw new IOException("DPI profili seçilemedi.");
            if (running != best.Profile)
            {
                await StopEngineAsync(); StartEngine(best.Profile, list, state.Ttl);
                if (!await EngineStartedAsync()) throw new IOException($"GoodbyeDPI başlatılamadı: {engine!.ExitCode}");
            }
            if (engine!.HasExited || !dns.IsHealthy) throw new IOException("DPI veya yerel DNS motoru durdu.");
            // One full check on the chosen profile; partial failures (manifest/update host) are described, not fatal.
            var usable = best.Usable;
            var full = await ConnectionProbe.DiscordAsync(best.Profile, state.Domains, lifetime.Token);
            SystemPolicy.Log(best.Profile + ": " + full.Detail);
            if (usable && state.Profile == "Auto") history.Save(networkKey, best.Profile);
            full.Phase = "ready"; full.Save();
            best = full;
            File.WriteAllText(Path.Combine(SystemPolicy.Root, "ready"), "active");
            while (!lifetime.IsCancellationRequested) {
                if (engine.HasExited || !dns.IsHealthy) throw new IOException("DPI veya yerel DNS motoru beklenmedik biçimde durdu.");
                // A UI request is consumed by the worker; no second engine is started.
                var retest = Path.Combine(SystemPolicy.Root, "retest");
                if (File.Exists(retest)) {
                    try { File.Delete(retest); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                    var report = await ConnectionProbe.DiscordAsync(best.Profile, state.Domains, lifetime.Token);
                    report.Phase = "ready"; report.Save();
                }
                await Task.Delay(1000, lifetime.Token);
            }
            return 0;
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { return 0; }
        catch (Exception ex)
        {
            SystemPolicy.Log(ex.ToString());
            File.WriteAllText(Path.Combine(SystemPolicy.Root, "error.txt"), ex.Message);
            return 1;
        }
        finally
        {
            try
            {
                try { if (native != null) await native.DisposeAsync(); }
                finally { await StopEngineAsync(); }
            }
            finally
            {
                lifetime.Cancel(); await monitor;
                job?.Dispose(); parent?.Dispose();
                File.Delete(Path.Combine(SystemPolicy.Root, "ready"));
                try { await SystemPolicy.RecoverAsync(expectedTag); }
                catch (Exception ex) { SystemPolicy.Log("Kurtarma gerekli: " + ex); }
                finally { if (dns != null) await dns.DisposeAsync(); }
            }
        }
    }
}
