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

    static string ReadList(string path, string placeholder) {
        if (!File.Exists(path)) return "";
        var lines = File.ReadAllLines(path);
        return string.Join(Environment.NewLine, lines.Where(line =>
            !line.Trim().Equals(placeholder, StringComparison.OrdinalIgnoreCase) &&
            !line.Trim().Equals("# Never leave this file empty", StringComparison.OrdinalIgnoreCase)));
    }

    static FlowsealPreferences ReadCurrent(string folder) {
        var profile = new FlowsealPreferences {
            Domains = ReadList(Path.Combine(folder, "lists", "list-general-user.txt"), PlaceholderDomain),
            ExcludedDomains = ReadList(Path.Combine(folder, "lists", "list-exclude-user.txt"), PlaceholderDomain),
            ExcludedAddresses = ReadList(Path.Combine(folder, "lists", "ipset-exclude-user.txt"), PlaceholderNetwork)
        };
        var flag = Path.Combine(folder, "utils", "game_filter.enabled");
        if (!File.Exists(flag)) return profile;
        foreach (var line in File.ReadLines(flag)) {
            string[] pair = line.Split(new[] { '=' }, 2);
            string key = pair[0].Trim().ToLowerInvariant();
            string value = pair.Length > 1 ? pair[1].Trim().ToLowerInvariant() : "";
            if (key == "mode" && ValidMode(value)) profile.GameMode = value;
            if (key == "all" || ((key == "tcp" || key == "udp") && value.Length == 0)) profile.GameMode = key;
            if (key == "tcp" && value.Length > 0) profile.Tcp = value;
            if (key == "udp" && value.Length > 0) profile.Udp = value;
        }
        return profile;
    }

    static FlowsealPreferences ReadSaved(string home) {
        var path = ConfigPath(home);
        if (!File.Exists(path)) return null;
        using (var stream = File.OpenRead(path))
            return (FlowsealPreferences)Serializer.ReadObject(stream);
    }

    internal static FlowsealPreferences Open(string home, string folder) {
        return ReadSaved(home) ?? ReadCurrent(folder);
    }

    // Apply upgrades only after the user has configured these overrides in Zapret Desk.
    internal static void Apply(string home, string folder) {
        var profile = ReadSaved(home);
        if (profile == null) return;
        profile.Validate();
        Commit(profile.BuildFiles(folder));
    }

    internal void Save(string home, string folder) {
        Validate();
        var files = BuildFiles(folder);
        using (var stream = new MemoryStream()) {
            Serializer.WriteObject(stream, this);
            files.Add(ConfigPath(home), stream.ToArray());
        }
        Commit(files);
    }

    Dictionary<string, byte[]> BuildFiles(string folder) {
        var lists = Path.Combine(folder, "lists");
        var utils = Path.Combine(folder, "utils");
        if (!Directory.Exists(lists) || !Directory.Exists(utils))
            throw new InvalidOperationException("Сначала загрузите сборку Flowseal.");
        return new Dictionary<string, byte[]> {
            { Path.Combine(lists, "list-general-user.txt"), ListBytes(Domains, PlaceholderDomain) },
            { Path.Combine(lists, "list-exclude-user.txt"), ListBytes(ExcludedDomains, PlaceholderDomain) },
            { Path.Combine(lists, "ipset-exclude-user.txt"), ListBytes(ExcludedAddresses, PlaceholderNetwork) },
            { Path.Combine(utils, "game_filter.enabled"),
                Utf8.GetBytes("mode=" + GameMode + "\r\ntcp=" + Tcp + "\r\nudp=" + Udp + "\r\n") }
        };
    }

    static byte[] ListBytes(string value, string placeholder) {
        bool hasEntries = SplitLines(value).Any(line => line.Length > 0 && !line.StartsWith("#", StringComparison.Ordinal));
        if (!hasEntries) value = string.IsNullOrEmpty(value) ? placeholder : value + "\r\n" + placeholder;
        return Utf8.GetBytes(value + "\r\n");
    }

    internal void Validate() {
        if (!ValidMode(GameMode)) throw new FormatException("Неизвестный режим игрового фильтра.");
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

    static void Commit(Dictionary<string, byte[]> files) {
        var old = new Dictionary<string, byte[]>();
        var committed = new List<string>();
        foreach (var item in files) old.Add(item.Key, File.Exists(item.Key) ? File.ReadAllBytes(item.Key) : null);
        try {
            foreach (var item in files) {
                if (old[item.Key] != null && old[item.Key].SequenceEqual(item.Value)) continue;
                AtomicWrite(item.Key, item.Value);
                committed.Add(item.Key);
            }
        } catch (Exception error) {
            try {
                foreach (string path in Enumerable.Reverse(committed)) {
                    if (old[path] == null) File.Delete(path);
                    else AtomicWrite(path, old[path]);
                }
            } catch (Exception restoreError) {
                throw new IOException("Сохранение прервано. Не удалось восстановить часть файлов Flowseal.", new AggregateException(error, restoreError));
            }
            throw;
        }
    }

    static void AtomicWrite(string path, byte[] content) {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            File.WriteAllBytes(temp, content);
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        } finally {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
