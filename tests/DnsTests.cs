using System;
using System.IO;
using System.Linq;

static partial class DeskTests {
    static void CheckDns(string home) {
        string[] ipv4 = { "192.0.2.1" }, ipv6 = { "2001:db8::1" };
        var v4 = new DnsSystem.FamilyChange(() => ipv4, next => { ipv4 = next; return 0; }, null);
        var v6 = new DnsSystem.FamilyChange(() => ipv6, next => { ipv6 = next; return 0; }, null);
        v4.Set(new[] { "192.0.2.2" });
        v6.Set(new[] { "2001:db8::2" });
        ipv4 = new[] { "192.0.2.3" };
        string details;
        bool restored = DnsSystem.RestoreSettings(Guid.Empty, v4.Original, v6.Original, out details, v4, v6);
        Require(!restored && details.Contains("IPv4 не восстановлен") && ipv4.Single() == "192.0.2.3",
            "Rollback overwrote an external DNS change or allowed backup deletion");
        Require(ipv6.Single() == "2001:db8::1", "IPv4 conflict blocked independent IPv6 rollback");

        int commands = 0;
        var interrupted = new DnsSystem.FamilyChange(() => {
            var observed = ipv4;
            if (commands == 1) ipv4 = new[] { "192.0.2.9" };
            return observed;
        }, next => 50, (next, i) => {
            commands++;
            ipv4 = next.Take(i + 1).ToArray();
        });
        bool conflict = false;
        try { interrupted.Set(new[] { "192.0.2.4", "192.0.2.5" }); }
        catch (InvalidOperationException) { conflict = true; }
        Require(conflict && commands == 1 && ipv4.Single() == "192.0.2.9", "netsh continued after a concurrent edit");

        foreach (bool external in new[] { false, true }) {
            ipv6 = new string[0];
            var change = new DnsSystem.FamilyChange(() => ipv6, next => 50, (next, i) => {
                if (i == 2) {
                    if (external) ipv6 = new[] { "2001:db8::9" };
                    throw new IOException("netsh add failed");
                }
                ipv6 = next.Take(i + 1).ToArray();
            });
            try {
                change.Set(new[] { "2001:db8::2", "2001:db8::3", "2001:db8::4" });
                throw new InvalidOperationException("Partial netsh failure was ignored");
            } catch (IOException) {}
            restored = DnsSystem.RestoreSettings(Guid.Empty, null, change.Original, out details, null, change);
            if (external)
                Require(!restored && details.Contains("IPv6 не восстановлен") && ipv6.Single() == "2001:db8::9",
                    "Partial netsh rollback overwrote an external IPv6 change");
            else
                Require(restored && ipv6.Length == 0, "Partial netsh update was not rolled back to DHCP");
        }

        Guid id = Guid.NewGuid();
        string shared = Path.Combine(home, "shared.json");
        string legacy = Path.Combine(home, "DnsBackups", id.ToString("N") + ".json");
        Directory.CreateDirectory(Path.GetDirectoryName(legacy));
        File.WriteAllText(legacy, "{\"V4\":[]}");
        Require(DnsSystem.ExistingBackup(shared, home, id) == legacy, "Missing legacy DNS backup");
        File.WriteAllText(shared, "{\"V6\":[]}");
        Require(DnsSystem.ExistingBackup(shared, home, id) == shared, "Legacy backup hid shared DNS backup");
        Require(DnsSystem.ExistingBackup(shared, Path.Combine(home, "other"), id) == shared, "Backup tied to user");
        File.WriteAllText(shared + ".restored", "");
        File.Delete(shared);
        Require(DnsSystem.ExistingBackup(shared, home, id) == null, "Old DNS backup resurfaced after restore");
    }
}
