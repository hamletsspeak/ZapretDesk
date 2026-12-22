using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.ServiceProcess;

// Compiled only by -Verify / the Verify configuration. No startup jobs, downloads or system changes.
static partial class DeskTests {
    [STAThread]
    static int Main(string[] args) {
#if !NET10_0_OR_GREATER
        if (args.Length == 2 && args[0] == "--after-update") {
            try {
                var id = Guid.ParseExact(args[1], "N");
                Program.PrepareUpdatedWindow(id, new DeskCore(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "test-profile")));
                DeskUpdate.RemoveBackup(id).GetAwaiter().GetResult();
                return 0;
            } catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if (args.Length == 1 && args[0] == "--check-rollback") {
            try { CheckRunningRollback(); return 0; }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
#endif
        if (args.Length == 1 && args[0] == "--check-environment") {
            string windows = Path.GetDirectoryName(Environment.SystemDirectory);
            return Environment.GetEnvironmentVariable("PATH") == Environment.SystemDirectory &&
                Environment.GetEnvironmentVariable("SystemRoot") == windows &&
                Environment.GetEnvironmentVariable("WINDIR") == windows ? 0 : 1;
        }
        if (args.Length == 1 && args[0] == "--wait-for-stop") {
            System.Threading.Thread.Sleep(30000);
            return 1;
        }
        var home = Path.Combine(Path.GetTempPath(), "DeskTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(home);
        try {
            CheckProcess(home);
            CheckDeskUpdates(home);
            CheckDns(home);
            CheckService();
            CheckTelegram(home);
            CheckDirectConnection();
            CheckPreferences(Path.Combine(home, "preferences"));
            CheckRecovery(Path.Combine(home, "recovery"));
            CheckStates();
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            System.Threading.SynchronizationContext.SetSynchronizationContext(
                new System.Windows.Threading.DispatcherSynchronizationContext(app.Dispatcher));
            new Program(new DeskCore(Path.Combine(home, "ui"))).CheckPages();
            app.Shutdown();
            Console.WriteLine("Desk tests passed");
            return 0;
        } catch (Exception error) {
            Console.Error.WriteLine(error);
            return 1;
        } finally { Directory.Delete(home, true); }
    }

    internal static void Require(bool ok, string message) {
        if (!ok) throw new InvalidOperationException(message);
    }

    static void CheckProcess(string home) {
        string exe = Path.ChangeExtension(typeof(DeskTests).Assembly.Location, ".exe");
        using (var child = new TrialJob(home, exe, "--check-environment", engine: true)) {
            child.WaitForExit(10000);
            Require(child.ExitCode == 0, "Invalid engine environment");
        }
        using (var child = new TrialJob(home, exe, "--wait-for-stop", engine: true)) {
            child.StopAndWait();
            Require(child.ExitCode != 259, "Child still active after stopping its job");
        }
    }

    static void CheckDirectConnection() {
        var good = new StrategyResult(null, 4, 2, 2, 50, null, null, new[] { 2, 2 });
        var partial = new StrategyResult(null, 3, 1, 2, 50, null, null, new[] { 2, 1 });
        var result = new StrategyEvaluation { Baseline = good };
        Require(result.KeepDirectConnection(true), "Recovery restarted a failing profile on a healthy network");
        Require(!result.KeepDirectConnection(false), "Manual test discarded the previous profile");
        result.Baseline = StrategyQuality.Combine(good, partial);
        Require(!result.KeepDirectConnection(true), "Intermittent connection treated as stable");
    }

    static void CheckRecovery(string home) {
        var desk = new DeskCore(home);
        desk.Settings.Service = "test-service";
        desk.Save();
        desk.Settings.Service = "other";
        desk.Save();
        string file = Path.Combine(home, "settings.json");
        File.WriteAllText(file, "{");
        var recovered = new DeskCore(home);
        Require(recovered.Settings.Service == "test-service", "Invalid main file prevented recovery");
        var backup = File.ReadAllBytes(file + ".bak");
        recovered.Save();
        Require(File.ReadAllBytes(file + ".bak").SequenceEqual(backup), "Corrupt file replaced the backup");
        var tail = "first\n" + new string('x', 512 * 1024 - 12) + "\nlast\n";
        File.WriteAllText(desk.LogFile, "before\n" + tail);
        var lines = new DeskCore(home).Events;
        Require(lines.Count == 3 && lines.First() == "last" && lines.Last() == "first", "Broken journal boundary");
    }

    static void CheckStates() {
        Require(DeskCore.EventMessage("29.02 17:30:04   [Ошибка] DNS") == "[Ошибка] DNS", "Timestamp");
        foreach (var line in new[] { "", "X", "Строка   без времени", "00.00 25:99:00   текст", "[Ошибка] DNS" })
            Require(DeskCore.EventMessage(line) == line, "Invalid log entry truncated");
        var service = new WinwsServiceSnapshot { State = ServiceControllerStatus.Running };
        var state = new ConnectionSnapshot { Service = service, Pids = new[] { 31 } };
        foreach (var kind in new[] { ServiceKind.Unsupported, ServiceKind.Unavailable, ServiceKind.AccessDenied,
                                     ServiceKind.External, ServiceKind.Missing }) {
            service.Kind = kind;
            Require(!state.CanDeploy && !service.CanStart && !service.CanStop && !service.CanChangeStartup, "Unsafe controls");
        }
        service.Kind = ServiceKind.Verified;
        Require(state.CanDeploy && service.CanStop, "Verified service");
        service.Disabled = true;
        Require(!state.CanDeploy && service.CanStop, "Disabled service cannot restart");
        service.Disabled = false;
        service.State = ServiceControllerStatus.StopPending;
        Require(!state.CanDeploy && !service.CanChangeStartup && !service.CanStart, "Transition state");
        service.State = ServiceControllerStatus.Stopped;
        Require(state.CanDeploy && service.CanStart, "Stopped service");
    }

    internal static string Catalog(string home, string name) {
        string dir = Path.Combine(home, name);
        Directory.CreateDirectory(Path.Combine(dir, "lists"));
        Directory.CreateDirectory(Path.Combine(dir, "utils"));
        return dir;
    }

    static void CheckPreferences(string home) {
        string folder = Catalog(home, "catalog");
        string domains = Path.Combine(folder, "lists", "list-general-user.txt");
        string exclude = Path.Combine(folder, "lists", "list-exclude-user.txt");
        string game = Path.Combine(folder, "utils", "game_filter.enabled");
        string manifest = Path.Combine(home, "flowseal-preferences.json");
        string target = Catalog(home, "target");
        File.WriteAllBytes(Path.Combine(target, "lists", "list-general-user.txt"), new byte[0]);
        FlowsealPreferences.CopyTo(folder, target);
        Require(Directory.GetFiles(Path.Combine(target, "lists")).Count(f => new FileInfo(f).Length > 0) == 3,
            "Missing required lists in a fresh directory");
        var original = FlowsealPreferences.Open(home, folder);
        var edit = FlowsealPreferences.Open(home, folder);
        edit.Domains = "Example.test\r\nexample.test";
        const string external = "# test\nmode=tcp\ntcp=4000-5000\nfuture=on\n";
        File.WriteAllText(game, external);
        edit.Save(home, folder, original);
        Require(File.ReadAllText(domains).Trim() == "example.test" && File.ReadAllText(game) == external,
            "Unrelated external change overwritten");

        original = FlowsealPreferences.Open(home, folder);
        edit = FlowsealPreferences.Open(home, folder);
        edit.Tcp = "7000";
        edit.Udp = "8000";
        File.WriteAllText(game, external.Replace("4000-5000", "6000"));
        try {
            edit.Save(home, folder, original);
            throw new Exception("Expected a conflict");
        } catch (FlowsealPreferences.Conflict) {}
        var current = FlowsealPreferences.Open(home, folder);
        edit = edit.Reload(original, current);
        Require(edit.Tcp == "6000" && edit.Udp == "8000", "Reload lost edits");
        edit.Save(home, folder, current);
        Require(File.ReadAllText(game).Contains("future=on"), "Unknown game option lost");

        // Windows allows reading the open manifest but denies its replacement.
        original = FlowsealPreferences.Open(home, folder);
        edit = FlowsealPreferences.Open(home, folder);
        edit.Domains = "changed.test";
        edit.ExcludedDomains = "excluded.test";
        var before = File.ReadAllBytes(domains);
        using (File.OpenRead(manifest)) {
            try {
                edit.Save(home, folder, original);
                throw new Exception("Expected a write error");
            } catch (IOException) {}
        }
        Require(File.ReadAllBytes(domains).SequenceEqual(before) && !File.Exists(exclude), "Rollback failed");
        Require(!Directory.EnumerateFiles(home, "*.tmp", SearchOption.AllDirectories).Any(), "Staging file left behind");
        File.WriteAllText(domains, "new.test");
        FlowsealPreferences.Apply(home, target, folder);
        Require(FlowsealPreferences.Open(home, target).Domains == "new.test", "Migration used stale data");
    }
}

partial class Program {
    static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T) yield return (T)child;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    void CheckDialog() {
        string game = Path.Combine(core.Settings.Folder, "utils", "game_filter.enabled");
        File.WriteAllText(game, "mode=tcp\ntcp=6000\nudp=8000");
        var dialog = FlowsealPreferencesView.Create(w, core);
        try {
            var root = (FrameworkElement)dialog.Content;
            root.Measure(new Size(360, 500));
            root.Arrange(new Rect(0, 0, 360, 500));
            root.UpdateLayout();
            var fields = Descendants<TextBox>(root).ToArray();
            var commands = Descendants<Button>(root);
            var save = commands.Single(b => b.IsDefault);
            var reload = commands.Single(b => (b.Content as string) == "Перечитать с диска");
            fields[0].Text = "1234";
            fields[1].Text = "7001";
            File.WriteAllText(game, "mode=udp\ntcp=5005\nudp=8000");
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            DeskTests.Require(reload.Visibility == Visibility.Visible, "No conflict recovery action");
            root.Measure(new Size(340, 300));
            root.Arrange(new Rect(0, 0, 340, 300));
            root.UpdateLayout();
            var editor = Descendants<ScrollViewer>(root).Single(s => s.Content is StackPanel);
            DeskTests.Require(editor.ViewportHeight > 50, "Conflict message obscures the editor");
            reload.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            DeskTests.Require(fields[0].Text == "5005" && fields[1].Text == "7001", "Dialog lost pending edits");
            DeskTests.Require(Descendants<RadioButton>(root).Single(b => b.IsChecked == true).Content.ToString() == "UDP",
                "Game mode radio buttons are stale");
        } finally { dialog.Close(); }
    }

    internal void CheckPages() {
        LoadWindow();
        try {
            // Freeze the periodic refresh so the fixtures remain deterministic.
            refreshing = true;
            core.Settings.Folder = DeskTests.Catalog(core.Home, "catalog");
            core.Settings.Release = "v1.9.4";
            core.Settings.Service = "zapret-test";
            core.Settings.Strategy = "general (FAKE TLS AUTO ALT).bat";
            File.WriteAllText(Path.Combine(core.Settings.Folder, core.Settings.Strategy), "");
            core.Events.AddRange(new[] { "15.12 12:42:01   [Ошибка] Нет сети",
                "15.12 12:40:00   [Ошибка] Нет сети", "15.12 12:00:00   Запуск приложения", "", "X", "[Ошибка] DNS" });
            connectionState = new ConnectionSnapshot {
                HasService = true, Profile = "general (ALT7).bat", Elapsed = "18 ч 42 мин",
                Pids = new[] { 4321 }, OwnerText = "Служба zapret-test",
                Service = new WinwsServiceSnapshot {
                    Name = core.Settings.Service, Kind = ServiceKind.Verified, State = ServiceControllerStatus.Running,
                    Profile = "general (ALT7).bat", Version = "v1.9.3", StartupText = "Автоматически"
                }
            };
            PaintEngine(connectionState);
            Set("NetworkBadge", "Сетевой маршрут найден");
            Set("CheckSummary", "Доступны 3 из 5  ·  12:42:01");
            dnsAdapterId = Guid.NewGuid();
            dnsAdapters = new[] { new DnsAdapterInfo(dnsAdapterId, "Wi-Fi (офис) — беспроводное соединение",
                new[] { "192.0.2.53", "2001:db8:1234:5678:9012:3456:7890:abcd" }, 3, 4, true) };
            proposal = DnsProbes.Providers[0];
            proposalSnapshot = DnsSnapshot(dnsAdapters[0]);
            Result(0, "Перенаправление на другой сайт", "1250 мс", false);
            Result(1, "Тайм-аут", "—", false);
            for (int i = 2; i < rows.Length; i++) Result(i, "Доступен", "128 мс", true);
            var root = (FrameworkElement)w.Content;
            string preview = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "preview");
            Directory.CreateDirectory(preview);
            foreach (int width in new[] { 1200, 360, 860 }) {
                core.Settings.Light = width == 860;
                Theme();
                if (width == 1200) CheckDialog();
                foreach (int index in new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9 }) {
                    dnsWorking = index == 9; // Skip adapter enumeration.
                    Navigate(index);
                    if (index == 9) { dnsWorking = false; NotifyDnsPage(); }
                    var pageRoot = index == 0 ? (FrameworkElement)Find<StackPanel>("Dashboard") : Find<Border>("Sub");
                    pageRoot.BeginAnimation(UIElement.OpacityProperty, null);
                    var size = new Size(width, 720);
                    root.Measure(size);
                    root.Arrange(new Rect(size));
                    root.UpdateLayout();
                    if (width == 360) CheckButtonBounds(pageRoot, index);
                    if (index == 6) {
                        var commands = Descendants<Button>(Panel).Where(b => (b.Content as string) == "Проверить обновления").ToArray();
                        DeskTests.Require(commands.Length == 2 && commands.All(b => b.IsEnabled),
                            "Desk and Flowseal need independent update actions");
                        deskUpdate = DeskTests.NewDeskUpdate();
                        Navigate(6);
                        string label = DeskUpdate.InstallRestriction() == null ? "Установить 2.10.0" : "Скачать 2.10.0 ↗";
                        var install = Descendants<Button>(Panel).Single(b => (b.Content as string) == label);
                        busy = true;
                        refreshKit();
                        DeskTests.Require(!install.IsEnabled, "Update enabled during a system operation");
                        busy = false;
                        refreshKit();
                        DeskTests.Require(install.IsEnabled, "Cannot install the available Desk update");
                        deskUpdate = null;
                        Navigate(6);
                        pageRoot.BeginAnimation(UIElement.OpacityProperty, null);
                        root.UpdateLayout();
                    }
                    if (index == 1) {
                        DeskTests.Require(Descendants<TextBlock>(Panel).Any(t => t.Text.Contains("general (ALT7)")),
                            "Catalog did not show the service profile");
                        DeskTests.Require(!Descendants<Button>(Panel).Single(b => (b.Content as string) == "▶  Запустить").IsEnabled,
                            "Launching another instance is enabled");
                        var test = Descendants<Button>(Panel).Single(b => (b.Content as string) == "Тест стратегии");
                        DeskTests.Require(test.IsEnabled, "Verified service cannot be paused for testing");
                        connectionState.Service.Disabled = true;
                        serviceSnapshotChanged(connectionState);
                        DeskTests.Require(!test.IsEnabled, "Cannot restore a disabled service");
                        connectionState.Service.Disabled = false;
                        serviceSnapshotChanged(connectionState);
                    }
                    if (index == 7) {
                        var message = Descendants<TextBox>(Panel).First(t => t.Text == "[Ошибка] Нет сети");
                        DeskTests.Require(message.ActualWidth >= 240, "Journal message column too narrow");
                    }
                    if (index == 9) {
                        var apply = Descendants<Button>(Panel).First(b => (b.Content as string) == "Применить DNS");
                        DeskTests.Require(apply.IsEnabled, "DNS apply not enabled");
                        serviceLookup = true;
                        refreshKit();
                        DeskTests.Require(!apply.IsEnabled, "DNS apply during service lookup");
                        serviceLookup = false;
                        refreshKit();
                    }
                    var bitmap = new RenderTargetBitmap(width, 720, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(root);
                    var png = new PngBitmapEncoder();
                    png.Frames.Add(BitmapFrame.Create(bitmap));
                    using (var file = File.Create(Path.Combine(preview, width + "-" + index + ".png"))) png.Save(file);
                }
            }
        } finally { w.Close(); }
    }

    static void CheckButtonBounds(FrameworkElement pageRoot, int index) {
        var commands = Descendants<Button>(pageRoot).Where(b => b.Visibility == Visibility.Visible &&
            b.ActualWidth > 0 && (b.Content is string || b.Content is StackPanel)).ToArray();
        DeskTests.Require(commands.Length > 0, "No commands on page " + index);
        foreach (var button in commands) {
            var position = button.TranslatePoint(new Point(), pageRoot);
            string label = button.Content as string ?? string.Join(" ", Descendants<TextBlock>(button).Select(t => t.Text));
            DeskTests.Require(position.X >= -1 && position.X + button.ActualWidth <= pageRoot.ActualWidth + 1,
                "Button outside page " + index + ": " + label);
            foreach (var text in Descendants<TextBlock>(button)) {
                var origin = text.TranslatePoint(new Point(), button);
                DeskTests.Require(origin.X >= -1 && origin.X + text.ActualWidth <= button.ActualWidth + 1 &&
                    origin.Y >= -1 && origin.Y + text.ActualHeight <= button.ActualHeight + 1,
                    "Clipped label on page " + index + ": " + label);
            }
        }
    }
}
