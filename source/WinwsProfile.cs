using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

internal sealed class WinwsProfile {
    static readonly Regex Start = new Regex(@"^\s*start[ \t]+""[^""\r\n]*""[ \t]+(?:/min[ \t]+)?""%BIN%(winws2?\.exe)""[ \t]+",
        RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex Words = new Regex(@"(?:[^""\s]+|""[^""\r\n]*"")+", RegexOptions.CultureInvariant);
    static readonly Regex Variable = new Regex(@"%([a-z0-9_]+)%", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly string[] UserLists = { "list-general-user.txt", "list-exclude-user.txt", "ipset-exclude-user.txt" };
    static readonly HashSet<string> Options = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
        "wf-tcp", "wf-udp", "wf-tcp-out", "wf-udp-out", "wf-tcp-in", "wf-udp-in", "wf-tcp-empty",
        "wf-raw", "wf-l3", "wf-iface", "filter-l3", "filter-l7", "filter-tcp", "filter-udp",
        "new", "name", "template", "import", "skip", "ipcache-hostname", "ipcache-lifetime", "ipset", "ipset-exclude",
        "hostlist", "hostlist-exclude", "hostlist-domains", "hostlist-exclude-domains", "out-range", "in-range",
        "payload", "blob", "lua-init", "lua-desync", "hostcase", "hostspell", "hostnospace", "domcase",
        "wssize", "wssize-cutoff", "dup", "dup-cutoff", "dup-fooling", "dup-ttl", "dup-ttl6", "dup-autottl",
        "dup-badseq-increment", "dup-badack-increment", "orig-ttl", "orig-ttl6", "orig-autottl", "orig-fooling"
    };

    internal readonly string Executable, Arguments;
    internal string WorkingDirectory { get { return Path.GetDirectoryName(Executable); } }
    internal string ServiceCommand { get { return Quote(Executable) + " " + Arguments; } }

    WinwsProfile(string executable, IEnumerable<string> arguments) {
        Executable = executable;
        Arguments = string.Join(" ", arguments.Select(Quote));
    }

    internal static void PrepareSettings(ProtectedFlowseal package, string home, string catalog, string data) {
        string source = SafeCatalog(home, catalog) ?? package.DirectoryPath;
        Directory.CreateDirectory(Path.Combine(data, "lists"));
        Directory.CreateDirectory(Path.Combine(data, "utils"));
        FlowsealPreferences.CopyTo(source, data);
        string youtube = Path.Combine(source, "utils", "youtube_ws.enabled");
        if (File.Exists(youtube)) {
            var file = new FileInfo(youtube);
            ProtectedFlowseal.CheckAttributes(file);
            if (file.Length > 1024) throw new InvalidDataException("Файл режима YouTube WS слишком большой.");
            string value = File.ReadAllText(file.FullName).Trim();
            if (YoutubeModes.ContainsKey(value))
                File.WriteAllText(Path.Combine(data, "utils", "youtube_ws.enabled"), value);
        }
        ProtectedFlowseal.ProtectTree(data);
    }

    static string SafeCatalog(string home, string folder) {
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return null;
        string path = Path.GetFullPath(folder);
        string limit = Path.Combine(home, "Flowseal");
        if (!path.StartsWith(limit + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return null;
        for (var directory = new DirectoryInfo(path);
            directory.FullName.StartsWith(limit, StringComparison.OrdinalIgnoreCase); directory = directory.Parent) {
            ProtectedFlowseal.CheckAttributes(directory);
        }
        foreach (string sub in new[] { "lists", "utils" }) {
            string directory = Path.Combine(path, sub);
            if (Directory.Exists(directory)) ProtectedFlowseal.CheckAttributes(new DirectoryInfo(directory));
        }
        foreach (string file in UserLists.Select(name => Path.Combine(path, "lists", name))
            .Concat(new[] { Path.Combine(path, "utils", "game_filter.enabled") })) {
            if (!File.Exists(file)) continue;
            var info = new FileInfo(file);
            ProtectedFlowseal.CheckAttributes(info);
            if (info.Length > 1024 * 1024) throw new InvalidDataException("Файл настроек Flowseal слишком большой.");
        }
        return path;
    }

    internal static bool ValidName(string file) {
        return !string.IsNullOrEmpty(file) && file.Length <= 200 && file.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
            file.StartsWith("general", StringComparison.OrdinalIgnoreCase) && file.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);
    }

    internal static WinwsProfile Load(ProtectedFlowseal package, string data, string file) {
        if (!ValidName(file)) throw new InvalidDataException("Недопустимое имя стратегии Flowseal.");
        string folder = package.DirectoryPath;
        string path = Path.Combine(folder, file);
        if (!File.Exists(path)) throw new InvalidDataException("Стратегия отсутствует в официальном выпуске Flowseal: " + file);
        string raw = File.ReadAllText(path);
        var start = Start.Match(raw);
        if (!start.Success) throw new InvalidDataException("Формат стратегии Flowseal не поддерживается: " + file);
        string binary = start.Groups[1].Value.ToLowerInvariant();
        string executable = Path.Combine(folder, "bin", binary);
        if (!File.Exists(executable)) throw new InvalidDataException("В выпуске отсутствует " + binary + ".");

        var preferences = FlowsealPreferences.Open(data, data);
        preferences.Validate();
        bool tcp = preferences.GameMode == "tcp" || preferences.GameMode == "all";
        bool udp = preferences.GameMode == "udp" || preferences.GameMode == "all";
        var variables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
            { "BIN", Path.Combine(folder, "bin") + Path.DirectorySeparatorChar },
            { "LISTS", Path.Combine(folder, "lists") + Path.DirectorySeparatorChar },
            { "LUA", Path.Combine(folder, "lua") + Path.DirectorySeparatorChar },
            { "GameFilter", tcp ? preferences.Tcp : udp ? preferences.Udp : "12" },
            { "GameFilterTCP", tcp ? preferences.Tcp : "12" },
            { "GameFilterUDP", udp ? preferences.Udp : "12" }
        };
        string wsSettings = Path.Combine(data, "utils", "youtube_ws.enabled");
        string youtube = File.Exists(wsSettings) ? File.ReadAllText(wsSettings).Trim() : "mode=ws-disorder";
        string youtubeActions;
        if (!YoutubeModes.TryGetValue(youtube, out youtubeActions)) youtubeActions = "";
        variables["YoutubeWSOptions"] = youtubeActions.Length == 0 ? "" : "--wf-tcp-empty=1 --ipcache-hostname=1 " +
            "--lua-init=@\"" + variables["LUA"] + "wssize-compensate.lua\" --lua-init=@\"" + variables["LUA"] + "wssize-retry.lua\"" +
            (youtube == "mode=ws-fake" ? " --blob=gz:0x00000000" : "");
        variables["YoutubeWSProfile"] = youtubeActions.Length == 0 ? "" :
            "--name=GooglevideoWS --filter-tcp=443 --hostlist-domains=googlevideo.com --payload=all --in-range=-s1 " +
            "--lua-desync=wssize_first_retry --lua-desync=wssize_compensate --in-range=x --lua-desync=wssize:wsize=1:scale=1 " +
            "--payload=tls_client_hello " + youtubeActions + " --new";

        string stagedOptions = Regex.Replace(raw.Substring(start.Index + start.Length).Trim(), @"\^[ \t]*\r?\n", " ");
        stagedOptions = Variable.Replace(stagedOptions, match => {
            string value;
            if (!variables.TryGetValue(match.Groups[1].Value, out value))
                throw new InvalidDataException("Неизвестный параметр в стратегии Flowseal: " + match.Value);
            return value;
        });
        foreach (string list in UserLists) {
            string bundled = Path.Combine(folder, "lists", list);
            stagedOptions = stagedOptions.Replace(bundled, Path.Combine(data, "lists", list));
        }

        int index = 0;
        var arguments = new List<string>();
        if (binary == "winws2.exe") arguments.Add("--chdir");
        foreach (Match word in Words.Matches(stagedOptions)) {
            if (!string.IsNullOrWhiteSpace(stagedOptions.Substring(index, word.Index - index)))
                throw new InvalidDataException("Неверные кавычки в стратегии Flowseal.");
            index = word.Index + word.Length;
            string argument = word.Value.Replace("\"", "");
            int equals = argument.IndexOf('=');
            string name = equals < 0 ? argument : argument.Substring(0, equals);
            if (!name.StartsWith("--", StringComparison.Ordinal) ||
                (!Options.Contains(name.Substring(2)) && name != "--dpi-desync" && !name.StartsWith("--dpi-desync-", StringComparison.Ordinal)))
                throw new InvalidDataException("Не поддерживается параметр стратегии Flowseal: " + name);
            if (argument.IndexOf('%') >= 0 || argument.IndexOf('^') >= 0)
                throw new InvalidDataException("В стратегии осталась неподдерживаемая подстановка.");
            if (name == "--lua-init") {
                string value = equals < 0 ? "" : argument.Substring(equals + 1);
                string lua = Path.Combine(folder, "lua") + Path.DirectorySeparatorChar;
                string script = value.StartsWith("@", StringComparison.Ordinal) ? Path.GetFullPath(value.Substring(1)) : "";
                if (!script.StartsWith(lua, StringComparison.OrdinalIgnoreCase) || !File.Exists(script))
                    throw new InvalidDataException("Lua-модуль стратегии отсутствует в проверенном пакете.");
            }
            arguments.Add(argument);
        }
        if (arguments.Count == (binary == "winws2.exe" ? 1 : 0) || !string.IsNullOrWhiteSpace(stagedOptions.Substring(index)))
            throw new InvalidDataException("Формат аргументов WinWS не поддерживается.");
        return new WinwsProfile(executable, arguments);
    }

    static readonly Dictionary<string, string> YoutubeModes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
        { "mode=disabled", "" },
        { "mode=ws-fake", "--lua-desync=fake:blob=gz:tcp_seq=-10000:tcp_ack=-66000:ip_id=zero:repeats=5 --lua-desync=multidisorder:pos=1,midsld:ip_id=zero" },
        { "mode=ws-disorder", "--lua-desync=multidisorder:pos=1,midsld-1:ip_id=zero" },
        { "mode=ws-disorder2", "--lua-desync=multidisorder:pos=1,sld+2,midsld+2,endhost-3:ip_id=zero" }
    };

    static string Quote(string value) {
        if (!value.Any(c => char.IsWhiteSpace(c) || c == '"')) return value;
        var result = new StringBuilder("\"");
        int slashes = 0;
        foreach (char c in value) {
            if (c == '\\') { slashes++; continue; }
            result.Append('\\', c == '"' ? slashes * 2 + 1 : slashes);
            result.Append(c);
            slashes = 0;
        }
        return result.Append('\\', slashes * 2).Append('"').ToString();
    }
}
