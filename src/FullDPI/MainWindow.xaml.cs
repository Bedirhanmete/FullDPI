using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using FullDPI.Models;
using FullDPI.Services;
using Wpf.Ui.Appearance;
using Forms = System.Windows.Forms;

namespace FullDPI;

public partial class MainWindow : Wpf.Ui.Controls.FluentWindow
{
    public Settings Settings { get; private set; }
    private readonly ObservableCollection<string> targets;
    private readonly ObservableCollection<string> exclusions;
    private readonly DpiEngineService engine = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Forms.NotifyIcon? tray;
    private readonly bool preview;
    private readonly SolidColorBrush connectedRingBrush = new(Color.FromRgb(0x35, 0xE8, 0xB2));
    private readonly SolidColorBrush disconnectedRingBrush = new(Color.FromRgb(0xF0, 0x6C, 0x75));
    private bool busy, exiting, closed, shutdownInProgress;
    private int viewRevision;
    private (bool Active, bool Session, bool Busy, DateTimeOffset ReportTime, int Revision)? lastView;
    internal Func<Task>? CleanupForLifecycleTest { get; set; }
    internal bool IsPermanentlyClosed => closed;
    internal Task RunOperationForLifecycleTestAsync(Func<Task> operation) => RunAsync(operation, false);
    internal void RestoreForLifecycleTest() => Restore();
    internal Task ConnectOnLaunchAsync() => RunAsync(() => engine.StartAsync(Settings));

    /// <summary>Windows logon: wait up to 60 s for a routed network, then connect; retry once if the session failed.</summary>
    internal async Task ConnectOnStartupAsync()
    {
        for (var i = 0; i < 60 && !HasRoutedNetwork() && !closed; i++) { Notice.Text = "Ağ bağlantısı bekleniyor…"; await Task.Delay(1000); }
        for (var attempt = 0; attempt < 2 && !closed; attempt++)
        {
            if (attempt > 0) { Notice.Text = "Otomatik bağlantı yeniden deneniyor…"; await Task.Delay(10000); }
            await RunAsync(() => engine.StartAsync(Settings));
            if (engine.HasSession) return;
        }
    }

    private static bool HasRoutedNetwork()
    {
        try {
            return System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable() &&
                System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces().Any(n =>
                    n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up &&
                    n.NetworkInterfaceType != System.Net.NetworkInformation.NetworkInterfaceType.Loopback &&
                    n.GetIPProperties().GatewayAddresses.Count > 0);
        } catch (System.Net.NetworkInformation.NetworkInformationException) { return false; }
    }

    private async void QuickStartup_Click(object sender, RoutedEventArgs e)
    {
        var enabled = QuickStartupToggle.IsChecked == true;
        await RunAsync(async () => {
            try {
                await SystemPolicy.SetStartupAsync(enabled);
                Settings.StartWithWindows = enabled; Settings.ConnectOnStartup = enabled || Settings.ConnectOnStartup;
                SettingsStore.Save(Settings); viewRevision++;
                StartupBox.IsChecked = enabled; ConnectStartupBox.IsChecked = Settings.ConnectOnStartup;
                Notice.Text = enabled ? "Windows açılışında başlayıp otomatik bağlanacak." : "Windows ile başlatma kapatıldı.";
            } catch { QuickStartupToggle.IsChecked = Settings.StartWithWindows; throw; }
        });
    }

    public MainWindow(bool previewMode = false)
    {
        preview = previewMode;
        Settings = preview ? new Settings() : SettingsStore.Load();
        targets = new(Settings.Targets.Select(DomainPolicy.Normalize).Distinct());
        exclusions = new(Settings.Exclusions.Select(DomainPolicy.Normalize).Distinct());
        InitializeComponent();
        TargetList.ItemsSource = targets; ExcludeList.ItemsSource = exclusions;
        TargetPreview.ItemsSource = targets; ExcludePreview.ItemsSource = exclusions;
        ProviderBox.SelectedValue = Settings.Provider; CustomDnsBox.Text = Settings.CustomDns;
        ThemeBox.SelectedValue = Settings.Theme; TtlBox.Text = Settings.Ttl.ToString();
        ProfileBox.SelectedValue = Settings.Profile;
        StartupBox.IsChecked = Settings.StartWithWindows; TrayBox.IsChecked = Settings.MinimizeToTray;
        ConnectStartupBox.IsChecked = Settings.ConnectOnStartup; QuickStartupToggle.IsChecked = Settings.StartWithWindows;
        BrowserBox.IsChecked = Settings.BrowserCompatibility;
        BackendBox.SelectedValue = Settings.Backend;
        QuicBox.IsChecked = Settings.Packets.BlockQuic;
        ReverseBox.IsChecked = Settings.Packets.Reverse;
        FakeTcpBox.IsChecked = Settings.Packets.FakeTcp;
        BadChecksumBox.IsChecked = Settings.Packets.BadChecksum;
        FakeVoiceBox.IsChecked = Settings.Packets.FakeVoice;
        VoiceIpBox.Text = Settings.Packets.VoiceServerAddresses;
        ApplyTheme();
        if (preview) { UpdateStatus(); return; }
        IsVisibleChanged += (_, _) => { UpdateTimerInterval(); if (IsVisible && !closed && !shutdownInProgress) UpdateStatus(force: true); };
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("FullDPI'yi aç", null, (_, _) => Dispatcher.Invoke(Restore));
        menu.Items.Add("Bağlantıyı kes", null, async (_, _) => await Dispatcher.InvokeAsync(() => RunAsync(engine.StopAsync)).Task.Unwrap());
        menu.Items.Add("Çıkış", null, (_, _) => Dispatcher.Invoke(RequestExit));
        using var iconStream = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/FullDPI;component/Assets/FullDPI.ico")).Stream;
        using var sourceIcon = new System.Drawing.Icon(iconStream);
        tray = new Forms.NotifyIcon { Text = "FullDPI — Pasif", Icon = (System.Drawing.Icon)sourceIcon.Clone(), Visible = true, ContextMenuStrip = menu };
        tray.DoubleClick += (_, _) => Dispatcher.Invoke(Restore);
        engine.UnexpectedExit += () => Notice.Text = engine.ReadError();
        timer.Tick += async (_, _) => {
            if (closed || shutdownInProgress) return;
            if (((App)System.Windows.Application.Current).ExitSignal?.WaitOne(0) == true)
            { RequestExit(); return; }
            if (!busy && engine.HasExitedWorker) await RunAsync(engine.PollAsync, false);
            UpdateStatus();
        };
        timer.Start(); UpdateStatus();
    }

    private void Restore()
    {
        if (closed || exiting || shutdownInProgress) return;
        Show(); WindowState = WindowState.Normal; Activate();
    }
    private void Menu_Click(object sender, RoutedEventArgs e)
    {
        var opening = Sidebar.Visibility != Visibility.Visible;
        Sidebar.Visibility = opening ? Visibility.Visible : Visibility.Collapsed;
        SidebarColumn.Width = new GridLength(opening ? 220 : 0);
        Width = Math.Max(MinWidth, Width + (opening ? 220 : -220));
    }
    private void OpenDns_Click(object sender, RoutedEventArgs e) => Nav.SelectedIndex = 2;
    private void OpenEngine_Click(object sender, RoutedEventArgs e) => Nav.SelectedIndex = 3;
    private void OpenDomains_Click(object sender, RoutedEventArgs e)
    { DomainTabs.SelectedIndex = QuickDomainTabs.SelectedIndex; Nav.SelectedIndex = 1; DomainInput.Focus(); }
    private void QuickRemove_Click(object sender, RoutedEventArgs e)
    {
        if (busy || engine.HasSession) return;
        try
        {
            var list = QuickDomainTabs.SelectedIndex == 0 ? targets : exclusions;
            var selected = QuickDomainTabs.SelectedIndex == 0 ? TargetPreview.SelectedItem : ExcludePreview.SelectedItem;
            if (selected is string domain) { list.Remove(domain); PersistDomains(); UpdateStatus(); }
        }
        catch (Exception ex) { Notice.Text = ex.Message; }
    }
    private void QuickEngine_Click(object sender, RoutedEventArgs e)
    {
        if (busy || engine.HasSession) { UpdateStatus(force: true); return; }
        try
        {
            Settings.Backend = NativeRadio.IsChecked == true ? "Native" : "GoodbyeDPI";
            BackendBox.SelectedValue = Settings.Backend;
            SettingsStore.Save(Settings); viewRevision++; UpdateStatus();
        }
        catch (Exception ex) { Notice.Text = ex.Message; }
    }
    private void QuickProvider_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || busy || engine.HasSession || e.Source != QuickProviderBox || QuickProviderBox.SelectedValue is not string provider || provider == Settings.Provider) return;
        var previous = Settings.Provider;
        try
        {
            Settings.Provider = provider; _ = Settings.DnsServers();
            SettingsStore.Save(Settings); ProviderBox.SelectedValue = provider;
            viewRevision++; UpdateStatus(); Notice.Text = "DNS sağlayıcısı kaydedildi.";
        }
        catch (Exception ex) { Settings.Provider = previous; QuickProviderBox.SelectedValue = previous; Notice.Text = ex.Message; }
    }
    private void Nav_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Pages == null || e.Source != Nav) return;
        Pages.SelectedIndex = Nav.SelectedIndex;
        MoveNavIndicator(animate: Nav.IsLoaded);
        UpdateTimerInterval();
        if (Nav.IsLoaded) UpdateStatus(force: true);
    }
    private void Nav_Loaded(object sender, RoutedEventArgs e) => MoveNavIndicator(animate: false);
    private void Nav_SizeChanged(object sender, SizeChangedEventArgs e) => MoveNavIndicator(animate: false);
    private void MoveNavIndicator(bool animate)
    {
        if (NavIndicatorPosition == null || NavHost == null ||
            Nav.ItemContainerGenerator.ContainerFromIndex(Nav.SelectedIndex) is not FrameworkElement item || item.ActualHeight <= 0) return;
        var target = item.TranslatePoint(new Point(0, (item.ActualHeight - NavIndicator.Height) / 2), NavHost).Y;
        var from = NavIndicatorPosition.Y;
        NavIndicatorPosition.BeginAnimation(TranslateTransform.YProperty, null);
        NavIndicatorPosition.Y = target;
        if (animate && SystemParameters.ClientAreaAnimation)
            NavIndicatorPosition.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(from, target, TimeSpan.FromMilliseconds(220)) {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop
                }, HandoffBehavior.SnapshotAndReplace);
    }
    private void UpdateTimerInterval()
    {
        if (closed || shutdownInProgress) return;
        timer.Interval = TimeSpan.FromSeconds(!IsVisible || WindowState == WindowState.Minimized ? 5 : Nav.SelectedIndex == 0 ? 1 : 2);
    }
    private void Page_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not TabControl tabs || !ReferenceEquals(e.Source, tabs) || !tabs.IsLoaded ||
            tabs.RenderTransform is not TranslateTransform slide) return;
        // Replace the previous transition on fast navigation; no queued callbacks
        // or repeating clocks remain when the page or window is closed.
        if (!SystemParameters.ClientAreaAnimation)
        {
            tabs.BeginAnimation(OpacityProperty, null);
            slide.BeginAnimation(TranslateTransform.YProperty, null);
            return;
        }
        var duration = TimeSpan.FromMilliseconds(220);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        tabs.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0, 1, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop },
            HandoffBehavior.SnapshotAndReplace);
        slide.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(12, 0, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop },
            HandoffBehavior.SnapshotAndReplace);
    }
    private async void Connect_Click(object sender, RoutedEventArgs e)
    {
        if (busy && engine.HasSession) { engine.RequestStop(); Notice.Text = "İptal ediliyor…"; return; }
        await RunAsync(async () => {
            if (engine.HasSession) { await engine.StopAsync(); Notice.Text = "Bağlantı kesildi · DNS ilkeleri temizlendi"; }
            else {
                await engine.StartAsync(Settings);
                Notice.Text = engine.Report.Usable ? "Discord API ve Gateway erişimi doğrulandı." : "Motor çalışıyor; erişim doğrulanamadı. Tanılamayı inceleyin.";
            }
        });
    }

    private async Task RunAsync(Func<Task> action, bool showBusy = true)
    {
        if (busy) return;
        busy = true;
        if (showBusy) { ConnectButton.IsEnabled = false; ConnectionHint.Text = "İşlem sürüyor…"; }
        DomainEditor.IsEnabled = false; DnsSettingsEditor.IsEnabled = false; GeneralSettingsEditor.IsEnabled = false;
        try { await action(); }
        catch (Exception ex) { Notice.Text = ex.Message; SystemPolicy.Log(ex.ToString()); }
        finally
        {
            busy = false;
            if (!closed && !shutdownInProgress) UpdateStatus();
            if (exiting) RequestExit();
        }
    }

    private void UpdateStatus(bool force = false)
    {
        var active = engine.IsActive;
        var report = preview ? new ConnectionReport() : engine.Report;
        if (preview || (IsVisible && Nav.SelectedIndex == 0))
            ElapsedLabel.Text = engine.ConnectedAt is { } elapsedStart ? (DateTimeOffset.Now - elapsedStart).ToString(@"hh\:mm\:ss") : "00:00:00";
        var signature = (active, engine.HasSession, busy, report.CheckedAt, viewRevision);
        if (!force && lastView == signature) return;
        lastView = signature;
        var starting = engine.HasSession && !active;
        StatusLabel.Text = starting ? "TEST EDİLİYOR" : active ? report.Usable ? "AKTİF" : "DOĞRULANAMADI" : "DEVRE DIŞI";
        StatusLabel.FontSize = 11;
        var color = active && report.Usable ? "#4DE293" : engine.HasSession ? "#F3C874" : "#A6AFBD";
        StatusLabel.Foreground = StatusDot.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        ConnectLabel.Text = starting ? "Bağlanıyor…" : active ? report.Usable ? "Bağlı" : "Bağlı · test başarısız" : "Bağlı değil";
        ConnectLabel.FontSize = 22;
        ConnectButton.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(starting || active && !report.Usable ? "#976C17" : active ? "#20A43C" : "#AA161B"));
        QuickProviderBox.SelectedValue = Settings.Provider;
        QuickProviderBox.IsEnabled = !engine.HasSession && !busy;
        CliRadio.IsChecked = Settings.Backend != "Native"; NativeRadio.IsChecked = Settings.Backend == "Native";
        CliRadio.IsEnabled = NativeRadio.IsEnabled = QuickAddButton.IsEnabled = QuickRemoveButton.IsEnabled = !engine.HasSession && !busy;
        ConnectionStateLabel.Text = starting ? "BAĞLANIYOR" : active ? "MOTOR ÇALIŞIYOR" : "BAĞLANTI KAPALI";
        ConnectionRing.Stroke = active ? connectedRingBrush : disconnectedRingBrush;
        ConnectionStateLabel.Foreground = ConnectionRing.Stroke;
        ConnectionHint.Text = starting ? EngineProfiles.Name(report.Profile) + " · iptal için dokunun" : active ? report.Usable ? "Discord erişimi doğrulandı" : report.Detail : "Başlatmak için düğmeye dokunun";
        ConnectButton.IsEnabled = !busy || starting;
        DomainEditor.IsEnabled = !engine.HasSession && !busy;
        DnsSettingsEditor.IsEnabled = GeneralSettingsEditor.IsEnabled = !engine.HasSession && !busy;
        DnsLabel.Text = active ? $"{Settings.Provider}\n{Settings.DnsServers()[0]}" : "Adaptör DNS'i";
        DnsTransportLabel.Text = active ? Settings.Provider == "Özel" ? "Özel DNS · UDP/TCP 53" : "Hedefler için şifreli DNS · DoH" : "Mevcut DNS ayarları korunuyor";
        EngineLabel.Text = starting ? "Motor hazırlanıyor…" : active ? "WinDivert motoru arka planda çalışıyor" : "Servis durduruldu";
        ProfileLabel.Text = active || starting ? EngineProfiles.Name(report.Profile) : "custom_blacklist.txt hazır";
        EngineBadge.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(active ? "#5542BD89" : "#334E657F"));
        ProbeLabel.Text = engine.HasSession ? report.Detail : "Henüz doğrulanmadı. Bağlanınca Discord API ve Gateway test edilir.";
        RetestButton.IsEnabled = active && !busy;
        var effective = DomainPolicy.Effective(targets, exclusions);
        TargetCount.Text = effective.Length + " site yönlendiriliyor";
        PolicySummary.Text = $"{effective.Length} etkin kök alan adı · {targets.Count} hedef · {exclusions.Count} istisna.\nÇakışan üst alan adları güvenlik için tamamen devre dışı bırakılır. Düzenlemek için bağlantıyı kesin.";
        if (tray != null) tray.Text = active ? report.Usable ? "FullDPI — Discord doğrulandı" : "FullDPI — Erişim doğrulanamadı" : "FullDPI — Pasif";
    }

    private void AddDomain_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var domain = DomainPolicy.Normalize(DomainInput.Text);
            var list = DomainTabs.SelectedIndex == 0 ? targets : exclusions;
            if (!list.Contains(domain)) list.Add(domain);
            PersistDomains(); DomainInput.Clear(); UpdateStatus();
        }
        catch (Exception ex) { Notice.Text = ex.Message; }
    }
    private void RemoveDomain_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var list = DomainTabs.SelectedIndex == 0 ? targets : exclusions;
            var selected = DomainTabs.SelectedIndex == 0 ? TargetList.SelectedItem : ExcludeList.SelectedItem;
            if (selected is string domain) list.Remove(domain);
            PersistDomains(); UpdateStatus();
        }
        catch (Exception ex) { Notice.Text = ex.Message; }
    }
    private void PersistDomains()
    {
        Settings.Targets = targets.ToList(); Settings.Exclusions = exclusions.ToList();
        viewRevision++;
        SettingsStore.Save(Settings);
    }
    private async void SaveSettings_Click(object sender, RoutedEventArgs e) => await RunAsync(async () => {
        var updated = new Settings {
            Targets = targets.ToList(), Exclusions = exclusions.ToList(),
            Provider = (string?)ProviderBox.SelectedValue ?? "Cloudflare", CustomDns = CustomDnsBox.Text.Trim(),
            Theme = (string?)ThemeBox.SelectedValue ?? "Dark", MinimizeToTray = TrayBox.IsChecked == true,
            StartWithWindows = StartupBox.IsChecked == true, ConnectOnStartup = ConnectStartupBox.IsChecked == true,
            Profile = (string?)ProfileBox.SelectedValue ?? "Auto",
            BrowserCompatibility = BrowserBox.IsChecked == true,
            Backend = (string?)BackendBox.SelectedValue ?? "GoodbyeDPI",
            Packets = new PacketSettings { BlockQuic = QuicBox.IsChecked == true, Reverse = ReverseBox.IsChecked == true,
                FakeTcp = FakeTcpBox.IsChecked == true, BadChecksum = BadChecksumBox.IsChecked == true,
                FakeVoice = FakeVoiceBox.IsChecked == true, VoiceServerAddresses = VoiceIpBox.Text.Trim() },
            Ttl = int.TryParse(TtlBox.Text, out var ttl) && ttl is >= 1 and <= 64 ? ttl : throw new ArgumentException("TTL 1–64 aralığında olmalıdır.")
        };
        _ = updated.DnsServers();
        if (updated.Backend == "Native") updated.Packets.Options(updated.Ttl).Validate();
        await SystemPolicy.SetStartupAsync(updated.StartWithWindows);
        SettingsStore.Save(updated); Settings = updated; viewRevision++; ApplyTheme(); QuickStartupToggle.IsChecked = updated.StartWithWindows; Notice.Text = "Ayarlar kaydedildi.";
    });
    private void ApplyTheme()
    {
        var light = Settings.Theme == "Light";
        ApplicationThemeManager.Apply(light ? ApplicationTheme.Light : ApplicationTheme.Dark);
        var resources = System.Windows.Application.Current.Resources;
        resources["PanelBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(light ? "#CFFFFFFF" : "#A12B303E"));
        resources["WindowBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(light ? "#ECF0F4" : "#252A31"));
        resources["SidebarBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(light ? "#BDE5EAF1" : "#BA22272D"));
        resources["ContentBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(light ? "#77F4F7FB" : "#66404A58"));
        resources["TextBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(light ? "#15243B" : "#F2F6FC"));
        resources["MutedBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(light ? "#53647B" : "#A9B5C9"));
        resources["AccentBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(light ? "#087C68" : "#35E8B2"));
    }
    private void RestoreDiscord_Click(object sender, RoutedEventArgs e)
    {
        try {
            foreach (var domain in Settings.DiscordDomains) if (!targets.Contains(domain)) targets.Add(domain);
            PersistDomains(); UpdateStatus(); Notice.Text = "Discord listesi eklendi. İstisnalarınız korunuyor.";
        } catch (Exception ex) { Notice.Text = ex.Message; }
    }
    private void Retest_Click(object sender, RoutedEventArgs e)
    {
        try { File.WriteAllText(Path.Combine(SystemPolicy.Root, "retest"), "test"); Notice.Text = "Discord testi istendi…"; }
        catch (Exception ex) { Notice.Text = ex.Message; }
    }
    private string DiagnosticText()
    {
        var report = engine.Report;
        var logPath = Path.Combine(SystemPolicy.Root, "diagnostics.log");
        var log = File.Exists(logPath) ? string.Join(Environment.NewLine, File.ReadLines(logPath).TakeLast(160)) : "Henüz günlük kaydı yok.";
        return $"FullDPI 1.6.0\nDNS: {Settings.Provider}\nProfil: {EngineProfiles.Name(report.Profile)}\nAPI: {report.ApiVerified} | HTTP/2: {report.Http2Verified} | Manifest: {report.UpdateManifestVerified} | Gateway: {report.GatewayVerified}\n{report.Detail}\n\n{log}";
    }
    private void RefreshDiagnostics_Click(object sender, RoutedEventArgs e)
    { try { DiagnosticsBox.Text = DiagnosticText(); } catch (Exception ex) { Notice.Text = ex.Message; } }
    private void ExportDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { FileName = "FullDPI-tanilama.txt", Filter = "Metin dosyası|*.txt" };
        if (dialog.ShowDialog(this) != true) return;
        try { File.WriteAllText(dialog.FileName, DiagnosticText()); Notice.Text = "Tanılama kaydedildi."; }
        catch (Exception ex) { Notice.Text = ex.Message; }
    }
    private void Window_StateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized && Settings.MinimizeToTray) Hide();
        UpdateTimerInterval();
    }
    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (preview && CleanupForLifecycleTest == null) return;
        if (closed) return;
        e.Cancel = true;
        if (!exiting && Settings.MinimizeToTray) { Hide(); return; }
        RequestExit();
    }
    internal void RequestExit()
    {
        if (closed || shutdownInProgress) return;
        exiting = true; timer.Stop();
        if (busy) { engine.RequestStop(); Notice.Text = "Devam eden işlem durduruluyor…"; return; }
        // Always leave the WPF Closing callback before beginning cleanup or Close.
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(async () => await CloseAfterCleanupAsync()));
    }
    private async Task CloseAfterCleanupAsync()
    {
        if (closed || shutdownInProgress) return;
        shutdownInProgress = true; busy = true; IsEnabled = false;
        try
        {
            if (CleanupForLifecycleTest != null) await CleanupForLifecycleTest();
            else await engine.StopAsync();
        }
        catch (Exception ex)
        {
            SystemPolicy.Log(ex.ToString()); Notice.Text = "Temizlik tamamlanamadı: " + ex.Message;
            exiting = false; shutdownInProgress = false; busy = false; IsEnabled = true;
            if (!closed) { Restore(); if (!preview) timer.Start(); }
            return;
        }
        busy = false; closed = true; timer.Stop();
        if (tray != null) { tray.Visible = false; tray.Icon?.Dispose(); tray.Dispose(); }
        Close();
        if (CleanupForLifecycleTest == null) System.Windows.Application.Current.Shutdown();
    }
    protected override void OnClosed(EventArgs e)
    {
        closed = true; timer.Stop();
        base.OnClosed(e);
    }
}
