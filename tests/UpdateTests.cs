using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;

static partial class DeskTests {
    static XElement ReleaseInfo(string version, long size, string digest) {
        string file = "ZapretDesk-" + version + ".exe";
        return new XElement("root", new XElement("tag_name", "v" + version),
            new XElement("draft", false), new XElement("prerelease", false),
            new XElement("assets", new XElement("item",
                new XElement("name", file), new XElement("state", "uploaded"),
                new XElement("browser_download_url", "https://github.com/hamletsspeak/ZapretDesk/releases/download/v" + version + "/" + file),
                new XElement("digest", "sha256:" + digest), new XElement("size", size))));
    }

    internal static DeskUpdate NewDeskUpdate() {
        return DeskUpdate.Parse(ReleaseInfo("2.10.0", 128, new string('a', 64)), new Version("2.9.9"));
    }

    static void CheckDeskUpdates(string home) {
        var metadata = ReleaseInfo("2.10.0", 128, new string('a', 64));
        Require(NewDeskUpdate().Version == new Version("2.10.0"), "Update versions compared as text");
        Require(DeskUpdate.Parse(metadata, new Version("2.10.0")) == null, "Reinstall offered");
        Require(DeskUpdate.Parse(metadata, new Version("3.0.0")) == null, "Downgrade offered");
        foreach (var field in new[] { "tag_name", "draft", "prerelease", "name", "state", "browser_download_url", "digest", "size" }) {
            var changed = new XElement(metadata);
            changed.Descendants(field).Single().Value = field == "size" ? "999999999" : field == "browser_download_url"
                ? "https://github.com/other/ZapretDesk/releases/download/v2.10.0/ZapretDesk-2.10.0.exe" : "true";
            try {
                DeskUpdate.Parse(changed, new Version("2.9.9"));
                throw new Exception("Invalid update accepted: " + field);
            } catch (InvalidDataException) {}
        }
        Require(!GitHubAssets.IsGitHubAssetHost(new Uri("http://github.com/a")) &&
                !GitHubAssets.IsGitHubAssetHost(new Uri("https://github.com.example.org/a")) &&
                GitHubAssets.IsGitHubAssetHost(new Uri("https://release-assets.githubusercontent.com/a")), "Unsafe asset redirect");

        string exe = Path.Combine(home, "Запуск Desk.exe"), temp = exe + ".tmp";
        File.WriteAllText(exe, "previous");
        File.WriteAllBytes(temp, new byte[128]);
        try {
            NewDeskUpdate().Replace(exe, temp, Guid.NewGuid(), delegate {throw new Exception("Untrusted update started");});
            throw new Exception("Wrong digest ignored");
        } catch (InvalidDataException) {}
        Require(File.ReadAllText(exe) == "previous", "Invalid update changed installed EXE");

#if !NET10_0_OR_GREATER
        // Build.ps1 compiles the single-file app beside the test runner.
        string candidate = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ZapretDesk.exe");
        var update = LocalUpdate(candidate);
        File.Copy(candidate, temp, true);
        bool started = false;
        update.Replace(exe, temp, Guid.NewGuid(), (path, id) => {
            started = path == exe && File.ReadAllBytes(path).SequenceEqual(File.ReadAllBytes(candidate));
        });
        Require(started && !File.Exists(temp), "Update did not replace EXE in place");
        string probe = Path.Combine(home, "RollbackProbe.exe");
        File.Copy(typeof(DeskTests).Assembly.Location, probe);
        File.Copy(candidate, probe + ".tmp");
        using (var child = new TrialJob(home, probe, "--check-rollback")) {
            child.WaitForExit(15000);
            Require(child.ExitCode == 0, "Failed startup did not restore the running EXE");
        }
        var nonce = Guid.NewGuid();
        string backup = probe + "." + nonce.ToString("N") + ".bak";
        File.WriteAllText(backup, "previous");
        using (File.OpenRead(probe)) DeskUpdate.StartReplacement(probe, nonce);
        Require(System.Threading.SpinWait.SpinUntil(() => !File.Exists(backup), 5000), "Old EXE backup was not removed");
        Require(Directory.Exists(Path.Combine(home, "test-profile")), "New window was not initialized");
#endif
    }

#if !NET10_0_OR_GREATER
    static DeskUpdate LocalUpdate(string candidate) {
        string version = typeof(DeskTests).Assembly.GetName().Version.ToString(3);
        string hash;
        using (var sha = System.Security.Cryptography.SHA256.Create())
            hash = BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(candidate))).Replace("-", "");
        return DeskUpdate.Parse(ReleaseInfo(version, new FileInfo(candidate).Length, hash), new Version("1.0.0"));
    }

    static void CheckRunningRollback() {
        string exe = typeof(DeskTests).Assembly.Location;
        Require(Path.GetFileName(exe) == "RollbackProbe.exe", "Run rollback only on a temporary copy");
        byte[] previous = File.ReadAllBytes(exe);
        bool started = false;
        try {
            LocalUpdate(exe + ".tmp").Replace(exe, exe + ".tmp", Guid.NewGuid(), delegate {
                started = true;
                throw new IOException("Simulated startup failure");
            });
            throw new Exception("Failed startup ignored");
        } catch (IOException) {}
        Require(started && File.ReadAllBytes(exe).SequenceEqual(previous), "Previous EXE not restored");
    }
#endif
}
