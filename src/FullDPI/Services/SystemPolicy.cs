using System.Diagnostics;
using System.Text;

namespace FullDPI.Services;

internal static class SystemPolicy
{
    public static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FullDPI");
    public static string Journal => Path.Combine(Root, "session.json");
    public static string PowerShell => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");

    public static async Task<string> RunAsync(string executable, IEnumerable<string> args, int timeoutSeconds = 45)
    {
        using var process = new Process { StartInfo = new ProcessStartInfo(executable) {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        }};
        foreach (var arg in args) process.StartInfo.ArgumentList.Add(arg);
        process.Start();
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch { process.Kill(true); await process.WaitForExitAsync(); throw; }
        var text = await output;
        var errors = await error;
        if (process.ExitCode != 0) throw new InvalidOperationException($"Sistem işlemi başarısız ({process.ExitCode}): {errors} {text}");
        return text;
    }

    public static Task<string> ScriptAsync(string action, params string[] extra) => RunAsync(PowerShell,
        new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(AppContext.BaseDirectory, "NetworkPolicy.ps1"), "-Action", action, "-StatePath", Journal }.Concat(extra));

    public static Task<string> SetStartupAsync(bool enabled) => RunAsync(PowerShell,
        ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command",
         "& '" + Path.Combine(AppContext.BaseDirectory, "NetworkPolicy.ps1").Replace("'", "''") + "' -Action Startup -Executable '" + Environment.ProcessPath!.Replace("'", "''") + "' -Enabled $" + (enabled ? "true" : "false")]);

    public static async Task RecoverAsync(string? expectedTag = null)
    {
        if (!File.Exists(Journal)) return;
        if (expectedTag != null)
        {
            var state = System.Text.Json.JsonSerializer.Deserialize<SessionState>(File.ReadAllText(Journal));
            if (state?.Tag != expectedTag) return;
        }
        await ScriptAsync("Cleanup");
        File.Delete(Journal);
    }

    public static async Task WaitForPreviousWorkerAsync()
    {
        try { using var stop = EventWaitHandle.OpenExisting(DpiEngineService.StopEvent); stop.Set(); }
        catch (WaitHandleCannotBeOpenedException) { }
        // The file handle is released by Windows even if the worker is killed.
        for (var i = 0; i < 650; i++)
        {
            try
            {
                using var held = new FileStream(Path.Combine(Root, "worker.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                return;
            }
            catch (IOException) { await Task.Delay(100); }
        }
        throw new TimeoutException("Önceki gözetmen temizliği tamamlanamadı.");
    }

    public static void Log(string message)
    {
        try { File.AppendAllText(Path.Combine(Root, "diagnostics.log"), $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}", Encoding.UTF8); }
        catch { /* Logging must not prevent cleanup. */ }
    }
}
