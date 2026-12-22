using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

internal sealed class DeskUpdate {
    const string Repository = "hamletsspeak/ZapretDesk";
    internal const string Releases = "https://github.com/" + Repository + "/releases";
    const string Latest = "https://api.github.com/repos/" + Repository + "/releases/latest";
    internal readonly Version Version;
    internal readonly string Url;
    readonly string digest;
    readonly long size;

    DeskUpdate(Version version, string url, long size, string digest) {
        Version = version;
        Url = url;
        this.size = size;
        this.digest = digest;
    }

    internal static async Task<DeskUpdate> Check(Version installed) {
        using (var response = await GitHubAssets.Client.GetAsync(Latest).ConfigureAwait(false)) {
            if (!response.IsSuccessStatusCode)
                throw new IOException("GitHub вернул HTTP " + (int)response.StatusCode + ". Повторите проверку позже.");
            var json = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            using (var reader = JsonReaderWriterFactory.CreateJsonReader(json, XmlDictionaryReaderQuotas.Max))
                return Parse(XElement.Load(reader), installed);
        }
    }

    internal static DeskUpdate Parse(XElement release, Version installed) {
        string tag = (string)release.Element("tag_name");
        Version version;
        if ((string)release.Element("draft") != "false" || (string)release.Element("prerelease") != "false" ||
            string.IsNullOrEmpty(tag) || !Version.TryParse(tag.Substring(1), out version) ||
            version.Build < 0 || version.Revision >= 0 || tag != "v" + version)
            throw new InvalidDataException("GitHub не подтвердил стабильную версию Zapret Desk.");
        if (version <= installed) return null;

        string name = "ZapretDesk-" + version + ".exe";
        string url = Releases + "/download/" + tag + "/" + name;
        var assets = release.Elements("assets").Elements().Where(a => (string)a.Element("name") == name).ToArray();
        if (assets.Length != 1 || (string)assets[0].Element("state") != "uploaded" ||
            (string)assets[0].Element("browser_download_url") != url)
            throw new InvalidDataException("В выпуске Zapret Desk отсутствует ожидаемый файл " + name + ".");
        long size;
        string digest = (string)assets[0].Element("digest");
        if (!long.TryParse((string)assets[0].Element("size"), out size) || size < 64 || size > 32 * 1024 * 1024 ||
            digest == null || !digest.StartsWith("sha256:", StringComparison.Ordinal) ||
            digest.Length != 71 || !digest.Skip(7).All(Uri.IsHexDigit))
            throw new InvalidDataException("GitHub не подтвердил размер или SHA-256 обновления.");
        return new DeskUpdate(version, url, size, digest.Substring(7));
    }

    internal static string ReadyEvent(Guid id) { return @"Local\ZapretDesk.Update." + id.ToString("N"); }
    static string Backup(string exe, Guid id) { return exe + "." + id.ToString("N") + ".bak"; }

    internal static async Task RemoveBackup(Guid id) {
        string path = Backup(typeof(Program).Assembly.Location, id);
        // The previous process can still have the image mapped after releasing the instance event.
        for (int i = 0; i < 10; i++) {
            try { File.Delete(path); return; }
            catch (IOException) {}
            catch (UnauthorizedAccessException) {}
            await Task.Delay(250).ConfigureAwait(false);
        }
    }

    internal static string InstallRestriction() {
        if (!typeof(Program).Assembly.Location.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return "Для установки откройте однофайловую версию из GitHub Releases.";
        if (StrategyTrials.IsElevated())
            return "Для установки выйдите через трей и откройте Zapret Desk без прав администратора.";
        return null;
    }

    internal async Task Install() {
        string restriction = InstallRestriction();
        if (restriction != null) throw new InvalidOperationException(restriction);
        string exe = typeof(Program).Assembly.Location;
        var id = Guid.NewGuid();
        string temp = exe + "." + id.ToString("N") + ".tmp";
        try {
            await GitHubAssets.Download(Url, size, temp, CancellationToken.None).ConfigureAwait(false);
            Replace(exe, temp, id, StartReplacement);
        } finally {
            try { File.Delete(temp); }
            catch (IOException) {}
            catch (UnauthorizedAccessException) {}
        }
    }

    void Verify(FileStream file) {
        using (var sha = SHA256.Create()) {
            if (file.Length != size ||
                !string.Equals(BitConverter.ToString(sha.ComputeHash(file)).Replace("-", ""), digest, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Размер или SHA-256 обновления не совпадает с данными GitHub.");
        }
        var assembly = AssemblyName.GetAssemblyName(file.Name);
        if (assembly.Name != "ZapretDesk" || assembly.Version != new Version(Version.Major, Version.Minor, Version.Build, 0))
            throw new InvalidDataException("Имя или версия программы не соответствует выпуску.");
    }

    internal void Replace(string exe, string temp, Guid id, Action<string, Guid> start) {
        ProtectedFlowseal.CheckAttributes(new FileInfo(exe));
        ProtectedFlowseal.CheckAttributes(new FileInfo(temp));
        using (var file = File.OpenRead(temp)) Verify(file);
        string backup = Backup(exe, id);
        try {
            File.Replace(temp, exe, backup);
        } catch {
            if (!File.Exists(exe) && File.Exists(backup)) File.Move(backup, exe);
            throw;
        }
        try {
            // Hold the installed file against writes and renames until the new window is ready.
            using (var file = File.OpenRead(exe)) {
                Verify(file);
                start(exe, id);
            }
        } catch (Exception error) {
            try {
                // Windows still maps the running image from backup; Replace needs a writable source.
                File.Copy(backup, temp);
                File.Replace(temp, exe, null);
            }
            catch (Exception rollback) {
                throw new IOException(error.Message + " Не удалось вернуть прежний EXE. Копия: " + backup + ". " + rollback.Message);
            }
            throw new IOException("Восстановлена прежняя версия. " + error.Message);
        }
    }

    internal static void StartReplacement(string exe, Guid id) {
        bool created;
        using (var ready = new EventWaitHandle(false, EventResetMode.ManualReset, ReadyEvent(id), out created)) {
            if (!created) throw new IOException("Обновление уже выполняется.");
            var info = new ProcessStartInfo(exe, "--after-update " + id.ToString("N")) {
                UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)
            };
            using (var child = Process.Start(info)) {
                var elapsed = Stopwatch.StartNew();
                while (!ready.WaitOne(100)) {
                    if (child == null || child.HasExited || elapsed.Elapsed > TimeSpan.FromSeconds(25))
                        throw new IOException("Новая версия Zapret Desk не подтвердила запуск.");
                }
            }
        }
    }
}
