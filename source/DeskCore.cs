using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.ServiceProcess;
using System.Threading.Tasks;

[DataContract]
public class Options {
    [DataMember] public string Service = "zapret";
    [DataMember] public string Release;
    [DataMember] public string Folder = "";
    [DataMember] public string Strategy = "";
    [DataMember] public bool Light;
    [DataMember] public bool SystemTheme;
    [DataMember] public bool Notices;
    [DataMember] public bool ConnectOnLaunch;
    [DataMember] internal TelegramProxyOptions Telegram;
    [DataMember] public string LastWorkingStrategy;
    [DataMember] public string LastWorkingNetwork;
    [DataMember] public string LastWorkingFolder;
    [DataMember] public string[] Favorites;
    [DataMember] public bool Tray = true;

    internal Options Copy() { return (Options)MemberwiseClone(); }

    [OnDeserializing]
    void ReadDefaults(StreamingContext context) {
        Tray = true;
        Service = "zapret";
        Folder = "";
        Strategy = "";
    }
}
public class DeskCore {
    public readonly string Home;
    public Options Settings;
    public readonly List<string> Events = new List<string>();
    public readonly string[] Sites = {"https://www.youtube.com/","https://discord.com/","https://telegram.org/","https://x.com/","https://www.reddit.com/"};

    readonly object saveGate = new object();
    bool recoveredBackup;

    public DeskCore() : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ZapretDesk")) {}

    internal DeskCore(string home) {
        Home = Path.GetFullPath(home);
        Directory.CreateDirectory(Home);
        Settings = LoadOptions(SettingsFile);
        if (Settings == null) {
            Settings = LoadOptions(SettingsFile + ".bak");
            recoveredBackup = Settings != null;
        }
        if (Settings == null) Settings = new Options();
        if (string.IsNullOrWhiteSpace(Settings.Service)) Settings.Service = "zapret";
        if (Settings.Folder == null) Settings.Folder = "";
        if (Settings.Strategy == null) Settings.Strategy = "";

        try {
            ReadRecentEvents();
        } catch (IOException) {
            Events.Add("Журнал временно недоступен.");
        } catch (UnauthorizedAccessException) {
            Events.Add("Нет доступа к файлу журнала.");
        }
        if (recoveredBackup) Log("Настройки восстановлены из резервной копии.");
    }

    string SettingsFile { get { return Path.Combine(Home, "settings.json"); } }
    public string LogFile { get { return Path.Combine(Home, "events.log"); } }

    static Options LoadOptions(string path) {
        try {
            using (var stream = File.OpenRead(path)) {
                return (Options)new DataContractJsonSerializer(typeof(Options)).ReadObject(stream);
            }
        } catch (FileNotFoundException) {
            return null;
        } catch (SerializationException) {
            return null;
        }
    }

    void ReadRecentEvents() {
        if (!File.Exists(LogFile)) return;
        // The dashboard only needs the most recent 100 complete lines.
        using (var stream = new FileStream(LogFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) {
            long offset = stream.Length;
            int lines = 0;
            byte[] buffer = new byte[4096];
            while (offset > 0 && lines <= 100) {
                int count = (int)Math.Min(offset, buffer.Length);
                offset -= count;
                stream.Position = offset;
                int read = stream.Read(buffer, 0, count);
                for (int i = 0; i < read; i++) if (buffer[i] == 10) lines++;
            }
            stream.Position = offset;
            using (var reader = new StreamReader(stream)) {
                if (offset > 0) reader.ReadLine();
                string line;
                var recent = new Queue<string>(100);
                while ((line = reader.ReadLine()) != null) {
                    if (recent.Count == 100) recent.Dequeue();
                    recent.Enqueue(line);
                }
                Events.AddRange(recent.Reverse());
            }
        }
    }

    public void Save() {
        lock (saveGate) {
            string temporary = SettingsFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try {
                using (var stream = File.Create(temporary)) {
                    new DataContractJsonSerializer(typeof(Options)).WriteObject(stream, Settings);
                    stream.Flush(true);
                }
                if (File.Exists(SettingsFile)) {
                    File.Replace(temporary, SettingsFile, recoveredBackup ? null : SettingsFile + ".bak");
                } else {
                    File.Move(temporary, SettingsFile);
                }
                recoveredBackup = false;
            } finally {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }
    }

    public void Log(string message) {
        string line = DateTime.Now.ToString("dd.MM HH:mm:ss") + "   " + message.Replace("\r", " ").Replace("\n", " ");
        Events.Insert(0, line);
        if (Events.Count > 100) Events.RemoveAt(100);
        try {
            File.AppendAllText(LogFile, line + Environment.NewLine);
        } catch (IOException) {
            Debug.WriteLine("Журнал недоступен для записи.");
        } catch (UnauthorizedAccessException) {
            Debug.WriteLine("Нет доступа к журналу.");
        }
    }

    public string ResolveStrategy() {
        string file = Settings.Strategy;
        if (string.IsNullOrWhiteSpace(file) || !Directory.Exists(Settings.Folder) ||
            !string.Equals(file, Path.GetFileName(file), StringComparison.Ordinal) ||
            !file.StartsWith("general", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetExtension(file), ".bat", StringComparison.OrdinalIgnoreCase)) {
            throw new InvalidOperationException("Выберите стратегию в каталоге Flowseal.");
        }
        string path = Path.Combine(Settings.Folder, file);
        if (!File.Exists(path)) throw new FileNotFoundException("Файл выбранной стратегии отсутствует.", path);
        return path;
    }

    public string ServiceState() {
        try {
            using (var service = new ServiceController(Settings.Service)) return service.Status.ToString();
        } catch (InvalidOperationException ex) {
            var native = ex.GetBaseException() as System.ComponentModel.Win32Exception;
            return native != null && native.NativeErrorCode == 5 ? "Нет доступа" : "Недоступна";
        } catch (System.ComponentModel.Win32Exception ex) {
            return ex.NativeErrorCode == 5 ? "Нет доступа" : "Недоступна";
        }
    }

    static void WaitForStableStatus(ServiceController service) {
        var timeout = TimeSpan.FromSeconds(25);
        switch (service.Status) {
            case ServiceControllerStatus.StartPending:
            case ServiceControllerStatus.ContinuePending:
                service.WaitForStatus(ServiceControllerStatus.Running, timeout);
                break;
            case ServiceControllerStatus.StopPending:
                service.WaitForStatus(ServiceControllerStatus.Stopped, timeout);
                break;
            case ServiceControllerStatus.PausePending:
                service.WaitForStatus(ServiceControllerStatus.Paused, timeout);
                break;
        }
        service.Refresh();
    }

    public Task ServiceAction(string action) {
        if (action != "start" && action != "stop" && action != "restart") throw new ArgumentOutOfRangeException("action");
        string name = Settings.Service;
        return Task.Run(delegate {
            using (var service = new ServiceController(name)) {
                var timeout = TimeSpan.FromSeconds(25);
                WaitForStableStatus(service);
                if (action != "start" && service.Status != ServiceControllerStatus.Stopped) {
                    service.Stop();
                    service.WaitForStatus(ServiceControllerStatus.Stopped, timeout);
                }
                service.Refresh();
                if (action != "stop" && service.Status != ServiceControllerStatus.Running) {
                    if (service.Status == ServiceControllerStatus.Paused) service.Continue();
                    else service.Start();
                    service.WaitForStatus(ServiceControllerStatus.Running, timeout);
                }
            }
        });
    }

    public Tuple<bool,string> Engine() {
        var processes = Process.GetProcessesByName("winws").Concat(Process.GetProcessesByName("winws2"));
        DateTime? oldest = null;
        bool seen = false;
        foreach (var process in processes) {
            using (process) {
                try {
                    var start = process.StartTime.ToUniversalTime();
                    if (!oldest.HasValue || start < oldest.Value) oldest = start;
                    seen = true;
                } catch (System.ComponentModel.Win32Exception) {
                    seen = true;
                } catch (InvalidOperationException) {
                    // The process exited between enumeration and reading its start time.
                }
            }
        }
        if (!oldest.HasValue) return Tuple.Create(seen, seen ? "Нет доступа" : "—");
        var elapsed = DateTime.UtcNow - oldest.Value;
        return Tuple.Create(true, (elapsed.TotalHours>=1?(int)elapsed.TotalHours + " ч ":"") + elapsed.Minutes + " мин");
    }
    public string Dns() {
        var ips=NetworkInterface.GetAllNetworkInterfaces().Where(n=>n.OperationalStatus==OperationalStatus.Up && n.NetworkInterfaceType!=NetworkInterfaceType.Loopback).SelectMany(n=>n.GetIPProperties().DnsAddresses).Select(a=>a.ToString()).Distinct().Take(3);
        return string.Join(", ",ips);
    }
    public async Task<Tuple<string,string,bool>> Check(int index) {
        var replies=await HttpChecks.Round(new[]{Sites[index]},System.Threading.CancellationToken.None).ConfigureAwait(false);
        var reply=replies[0];
        return Tuple.Create(reply.Item3,reply.Item2==0?"—":reply.Item2+" мс",reply.Item1);
    }
}




