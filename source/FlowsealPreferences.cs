using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;

[DataContract]
internal sealed class FlowsealPreferences {
    internal const string DefaultRange = "1024-65535";
    const string PlaceholderDomain = "domain.example.abc";
    const string PlaceholderNetwork = "203.0.113.113/32";

    [DataMember] internal string Domains = "";
    [DataMember] internal string ExcludedDomains = "";
    [DataMember] internal string ExcludedAddresses = "";
    [DataMember] internal string GameMode = "disabled";
    [DataMember] internal string Tcp = DefaultRange;
    [DataMember] internal string Udp = DefaultRange;

    static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
    static readonly DataContractJsonSerializer Serializer =
        new DataContractJsonSerializer(typeof(FlowsealPreferences));

    static string ConfigPath(string home) { return Path.Combine(home, "flowseal-preferences.json"); }

    static string[] Lines(byte[] bytes) {
        var result = new List<string>();
        if (bytes != null) {
            using (var stream = new MemoryStream(bytes))
            using (var reader = new StreamReader(stream, Utf8, true)) {
                string line;
                while ((line = reader.ReadLine()) != null) result.Add(line);
            }
        }
        return result.ToArray();
    }

    static string ReadList(byte[] bytes, string placeholder) {
        return string.Join(Environment.NewLine, Lines(bytes).Where(line =>
            !line.Trim().Equals(placeholder, StringComparison.OrdinalIgnoreCase) &&
            !line.Trim().Equals("# Never leave this file empty", StringComparison.OrdinalIgnoreCase)));
    }

    // Keep the bytes that were parsed, including the distinction between absent and empty.
    sealed class EditedFile {
        internal readonly string Path;
        internal readonly byte[] Before;
        internal bool MissingOrEmpty { get { return Before == null || Before.Length == 0; } }
        internal byte[] After { get; private set; }

        internal EditedFile(string path) {
            Path = path;
            Before = Read();
        }

        byte[] Read() {
            try { return File.ReadAllBytes(Path); }
            catch (FileNotFoundException) { return null; }
        }

        internal EditedFile With(byte[] content) {
            After = content;
            return this;
        }

        internal void Write(bool restore) {
            var expected = restore ? After : Before;
            var content = restore ? Before : After;
            if (content == null) {
                Verify(expected);
                File.Delete(Path);
                return;
            }
            string temp = Path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try {
                File.WriteAllBytes(temp, content);
                Verify(expected);
                if (expected == null) File.Move(temp, Path);
                else File.Replace(temp, Path, null);
            } finally {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }

        void Verify(byte[] expected) {
            var current = Read();
            if (expected == null ? current != null : current == null || !current.SequenceEqual(expected))
                throw new Conflict(System.IO.Path.GetFileName(Path));
        }
    }

    sealed class SettingsFiles {
        internal readonly EditedFile Domains, Excluded, Addresses, Game;
        internal readonly FlowsealPreferences Current;

        internal SettingsFiles(string folder) {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(Path.Combine(folder, "lists")) ||
                !Directory.Exists(Path.Combine(folder, "utils")))
                throw new DirectoryNotFoundException("Каталог настроек Flowseal недоступен.");
            Domains = new EditedFile(Path.Combine(folder, "lists", "list-general-user.txt"));
            Excluded = new EditedFile(Path.Combine(folder, "lists", "list-exclude-user.txt"));
            Addresses = new EditedFile(Path.Combine(folder, "lists", "ipset-exclude-user.txt"));
            Game = new EditedFile(Path.Combine(folder, "utils", "game_filter.enabled"));
            Current = new FlowsealPreferences {
                Domains = ReadList(Domains.Before, PlaceholderDomain),
                ExcludedDomains = ReadList(Excluded.Before, PlaceholderDomain),
                ExcludedAddresses = ReadList(Addresses.Before, PlaceholderNetwork)
            };
            foreach (var line in Lines(Game.Before)) Current.ReadGameLine(line);
        }

        internal List<EditedFile> Changes(FlowsealPreferences next, bool ensureLists = false) {
            var changes = new List<EditedFile>();
            // A fresh working directory must contain all three files, even for empty lists.
            if (next.Domains != Current.Domains || (ensureLists && Domains.MissingOrEmpty))
                changes.Add(Domains.With(ListBytes(next.Domains, PlaceholderDomain)));
            if (next.ExcludedDomains != Current.ExcludedDomains || (ensureLists && Excluded.MissingOrEmpty))
                changes.Add(Excluded.With(ListBytes(next.ExcludedDomains, PlaceholderDomain)));
            if (next.ExcludedAddresses != Current.ExcludedAddresses || (ensureLists && Addresses.MissingOrEmpty))
                changes.Add(Addresses.With(ListBytes(next.ExcludedAddresses, PlaceholderNetwork)));
            if (next.GameMode != Current.GameMode || next.Tcp != Current.Tcp || next.Udp != Current.Udp) {
                // Preserve upstream options and comments. Also recognize the legacy bare mode directives.
                var lines = Lines(Game.Before).Where(line => {
                    var parts = line.Split(new[] { '=' }, 2);
                    var key = parts[0].Trim().ToLowerInvariant();
                    bool bare = parts.Length == 1 || string.IsNullOrWhiteSpace(parts[1]);
                    if (key == "mode" || key == "all" || (bare && (key == "tcp" || key == "udp")))
                        return next.GameMode == Current.GameMode;
                    if (key == "tcp") return next.Tcp == Current.Tcp;
                    if (key == "udp") return next.Udp == Current.Udp;
                    return true;
                }).ToList();
                if (next.GameMode != Current.GameMode) lines.Add("mode=" + next.GameMode);
                if (next.Tcp != Current.Tcp) lines.Add("tcp=" + next.Tcp);
                if (next.Udp != Current.Udp) lines.Add("udp=" + next.Udp);
                changes.Add(Game.With(Utf8.GetBytes(string.Join("\r\n", lines) + "\r\n")));
            }
            return changes;
        }
    }

    void ReadGameLine(string line) {
            string[] pair = line.Split(new[] { '=' }, 2);
            string key = pair[0].Trim().ToLowerInvariant();
            string value = pair.Length > 1 ? pair[1].Trim().ToLowerInvariant() : "";
            if (key == "mode") GameMode = ValidMode(value) ? value : "disabled";
            if (key == "all" || ((key == "tcp" || key == "udp") && value.Length == 0)) GameMode = key;
            if (key == "tcp" && value.Length > 0) Tcp = value;
            if (key == "udp" && value.Length > 0) Udp = value;
    }

    internal static FlowsealPreferences Open(string home, string folder) {
        return new SettingsFiles(folder).Current;
    }

    internal static void Apply(string home, string folder, string previousFolder = null) {
        var manifest = new EditedFile(ConfigPath(home));
        FlowsealPreferences profile;
        if (Directory.Exists(previousFolder)) profile = new SettingsFiles(previousFolder).Current;
        else {
            if (manifest.Before == null) return;
            using (var stream = new MemoryStream(manifest.Before))
                profile = (FlowsealPreferences)Serializer.ReadObject(stream);
        }
        if (profile == null) throw new InvalidDataException("Сохранённые настройки Flowseal пусты.");
        profile.Validate();
        var changes = new SettingsFiles(folder).Changes(profile, true);
        changes.Add(manifest.With(profile.Serialize()));
        Commit(changes);
    }

    internal static void CopyTo(string sourceFolder, string destinationFolder) {
        var profile = new SettingsFiles(sourceFolder).Current;
        profile.Validate();
        Commit(new SettingsFiles(destinationFolder).Changes(profile, true));
    }

    byte[] Serialize() {
        using (var stream = new MemoryStream()) {
            Serializer.WriteObject(stream, this);
            return stream.ToArray();
        }
    }

    internal sealed class Conflict : IOException {
        internal Conflict(string fields) : base("Настройки изменились на диске (" + fields + "). Перечитайте значения и проверьте свои правки.") {}
    }

    internal void Save(string home, string folder, FlowsealPreferences original) {
        var manifest = new EditedFile(ConfigPath(home));
        var files = new SettingsFiles(folder);
        var conflicts = new List<string>();
        var merged = Merge(original, files.Current, conflicts, true);
        if (conflicts.Count > 0) throw new Conflict(string.Join(", ", conflicts));
        var changes = files.Changes(merged);
        changes.Add(manifest.With(merged.Serialize()));
        Commit(changes);
    }

    // On reload, adopt conflicting fields from disk while retaining the other edits in the dialog.
    internal FlowsealPreferences Reload(FlowsealPreferences original, FlowsealPreferences current) {
        return Merge(original, current, new List<string>(), false);
    }

    FlowsealPreferences Merge(FlowsealPreferences original, FlowsealPreferences current, List<string> conflicts, bool validate) {
        return new FlowsealPreferences {
            Domains = MergeField("домены", original.Domains, Domains, current.Domains, conflicts, validate, s => ValidateList(s,"Домены",NormalizeDomain)),
            ExcludedDomains = MergeField("исключения доменов", original.ExcludedDomains, ExcludedDomains, current.ExcludedDomains, conflicts, validate, s => ValidateList(s,"Исключения доменов",NormalizeDomain)),
            ExcludedAddresses = MergeField("исключения IP", original.ExcludedAddresses, ExcludedAddresses, current.ExcludedAddresses, conflicts, validate, s => ValidateList(s,"Исключения IP",NormalizeNetwork)),
            GameMode = MergeField("режим фильтра", original.GameMode, GameMode, current.GameMode, conflicts, validate, ValidateMode),
            Tcp = MergeField("порты TCP", original.Tcp, Tcp, current.Tcp, conflicts, validate, s => ValidatePorts(s,"TCP")),
            Udp = MergeField("порты UDP", original.Udp, Udp, current.Udp, conflicts, validate, s => ValidatePorts(s,"UDP"))
        };
    }

    static string MergeField(string name, string original, string draft, string current, List<string> conflicts,
        bool validate, Func<string,string> normalize) {
        if (draft == original) return current;
        var edited = validate ? normalize(draft) : draft;
        if (current == original || current == edited) return edited;
        conflicts.Add(name);
        return current;
    }

    static string ValidateMode(string mode) {
        if (!ValidMode(mode)) throw new FormatException("Неизвестный режим игрового фильтра.");
        return mode;
    }

    static byte[] ListBytes(string value, string placeholder) {
        bool hasEntries = SplitLines(value).Any(line => line.Length > 0 && !line.StartsWith("#", StringComparison.Ordinal));
        if (!hasEntries) value = string.IsNullOrEmpty(value) ? placeholder : value + "\r\n" + placeholder;
        return Utf8.GetBytes(value + "\r\n");
    }

    internal void Validate() {
        ValidateMode(GameMode);
        Tcp = ValidatePorts(Tcp, "TCP");
        Udp = ValidatePorts(Udp, "UDP");
        Domains = ValidateList(Domains, "Домены", NormalizeDomain);
        ExcludedDomains = ValidateList(ExcludedDomains, "Исключения доменов", NormalizeDomain);
        ExcludedAddresses = ValidateList(ExcludedAddresses, "Исключения IP", NormalizeNetwork);
    }

    static string[] SplitLines(string text) {
        return (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
    }

    static string ValidateList(string text, string label, Func<string, string> normalize) {
        if ((text ?? "").Length > 262144) throw new FormatException(label + ". Список слишком большой.");
        var normalized = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var lines = SplitLines(text);
        for (int i = 0; i < lines.Length; i++) {
            string line = lines[i].Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith("#", StringComparison.Ordinal)) {
                normalized.Add(line);
                continue;
            }
            string value = normalize(line);
            if (value == null) throw new FormatException(label + " · строка " + (i + 1) + ". Проверьте запись «" + line + "».");
            if (seen.Add(value)) normalized.Add(value);
        }
        return string.Join("\r\n", normalized);
    }

    static string NormalizeDomain(string text) {
        bool exact = text.StartsWith("^", StringComparison.Ordinal);
        if (exact) text = text.Substring(1);
        if (text.EndsWith(".", StringComparison.Ordinal)) text = text.Substring(0, text.Length - 1);
        try {
            text = new IdnMapping { UseStd3AsciiRules = true }.GetAscii(text);
        } catch (ArgumentException) {
            return null;
        }
        if (text.Length > 253 || Uri.CheckHostName(text) != UriHostNameType.Dns) return null;
        return (exact ? "^" : "") + text.ToLowerInvariant();
    }

    static string NormalizeNetwork(string text) {
        string[] pair = text.Split('/');
        IPAddress ip;
        if (pair.Length > 2 || pair[0].Contains("%")) return null;
        if (pair[0].IndexOf(':') < 0 && !Regex.IsMatch(pair[0], @"^(?:0|[1-9][0-9]{0,2})(?:\.(?:0|[1-9][0-9]{0,2})){3}$")) return null;
        if (!IPAddress.TryParse(pair[0], out ip)) return null;
        if (pair.Length == 1) return ip.ToString();
        int prefix;
        int max = ip.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
        if (!int.TryParse(pair[1], NumberStyles.None, CultureInfo.InvariantCulture, out prefix) || prefix > max) return null;
        return ip + "/" + prefix.ToString(CultureInfo.InvariantCulture);
    }

    static bool ValidMode(string mode) {
        return mode == "disabled" || mode == "tcp" || mode == "udp" || mode == "all";
    }

    static string ValidatePorts(string range, string protocol) {
        range = (range ?? "").Trim();
        if (range.Length == 0) return DefaultRange;
        if (range.Length > 500) throw new FormatException(protocol + ". Список портов слишком длинный.");
        var entries = new List<string>();
        foreach (string part in range.Split(',')) {
            string[] bounds = part.Split('-');
            int start, end;
            if (bounds.Length > 2 || !ParsePort(bounds[0], out start) ||
                (bounds.Length == 2 && (!ParsePort(bounds[1], out end) || start > end))) {
                throw new FormatException(protocol + ". Введите порты от 1 до 65535 через запятую. Диапазон задаётся как 5000-5100.");
            }
            entries.Add(string.Join("-", bounds.Select(bound => int.Parse(bound, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture))));
        }
        return string.Join(",", entries);
    }

    static bool ParsePort(string text, out int port) {
        return int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out port) && port > 0 && port <= 65535;
    }

    static void Commit(List<EditedFile> files) {
        var committed = new Stack<EditedFile>();
        try {
            foreach (var item in files) {
                if (item.Before != null && item.Before.SequenceEqual(item.After)) continue;
                item.Write(false);
                committed.Push(item);
            }
        } catch (Exception error) {
            if (committed.Count == 0) throw;
            var failed = new List<string>();
            foreach (var file in committed) {
                try { file.Write(true); }
                catch (Exception) { failed.Add(Path.GetFileName(file.Path)); }
            }
            if (failed.Count > 0)
                throw new IOException("Сохранение прервано. Не удалось восстановить " + string.Join(", ", failed) + ". " + error.Message, error);
            if (error is Conflict) throw;
            throw new IOException("Сохранение прервано. Все внесённые изменения отменены. " + error.Message, error);
        }
    }
}
