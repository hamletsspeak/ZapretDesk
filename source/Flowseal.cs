using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

static class Flowseal {
    internal const string Api = "https://api.github.com/repos/Flowseal/zapret-discord-youtube/releases/latest";
    const string ReleasePrefix = "https://github.com/Flowseal/zapret-discord-youtube/releases/download/";
    static readonly HttpClient Client = CreateClient();

    static HttpClient CreateClient() {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(45), MaxResponseContentBufferSize = 4 * 1024 * 1024 };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("ZapretDesk/1.0");
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        return client;
    }

    internal static string Profiles(string root) {
        if (!Directory.Exists(root)) return null;
        return Directory.EnumerateFiles(root, "general*.bat", SearchOption.AllDirectories)
            .Select(Path.GetDirectoryName)
            .FirstOrDefault(d => File.Exists(Path.Combine(d, "bin", "winws.exe")) ||
                                 File.Exists(Path.Combine(d, "bin", "winws2.exe")));
    }

    internal static async Task<Tuple<string,string>> Fetch(string home,string expected=null) {
        byte[] json = await Client.GetByteArrayAsync(Api).ConfigureAwait(false);
        XElement doc;
        using (var reader = JsonReaderWriterFactory.CreateJsonReader(json, XmlDictionaryReaderQuotas.Max)) {
            doc = XElement.Load(reader);
        }
        string version = (string)doc.Element("tag_name");
        if(expected!=null&&version!=expected)throw new IOException("Выпуск изменился. Проверьте обновления ещё раз.");
        var assets = doc.Element("assets");
        var asset = assets == null ? null : assets.Elements().FirstOrDefault(item =>
            ((string)item.Element("name") ?? "").EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
        if (asset == null) throw new IOException("В релизе отсутствует ZIP-архив.");

        string url = (string)asset.Element("browser_download_url") ?? "";
        string digest = (string)asset.Element("digest") ?? "";
        long id, size;
        if (string.IsNullOrWhiteSpace(version) || !long.TryParse((string)asset.Element("id"), out id) || id < 1 ||
            !long.TryParse((string)asset.Element("size"), out size) || size <= 0 ||
            !url.StartsWith(ReleasePrefix, StringComparison.OrdinalIgnoreCase) ||
            !digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) || digest.Length != 71)
            throw new IOException("GitHub вернул неполные данные ZIP-архива.");

        string root = Path.Combine(Path.GetFullPath(home), "Flowseal");
        Directory.CreateDirectory(root);
        string dest = Path.Combine(root, id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        string cached = Profiles(dest);
        if (cached != null) return Tuple.Create(cached, version);

        // A running instance may still reference a damaged installation. Repair beside it.
        if (Directory.Exists(dest)) {
            foreach (var existing in Directory.GetDirectories(root, id + "-repair-*")) {
                cached = Profiles(existing);
                if (cached != null) return Tuple.Create(cached, version);
            }
            dest += "-repair-" + Guid.NewGuid().ToString("N");
        }

        string stage = Path.Combine(root, "incoming-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        string archivePath = Path.Combine(stage, "release.zip");
        string contents = Path.Combine(stage, "contents");
        try {
            await Download(url, size, archivePath).ConfigureAwait(false);
            using (var stream = File.OpenRead(archivePath)) {
                using (var sha = SHA256.Create()) {
                    string actual = "sha256:" + BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
                    if (!string.Equals(actual, digest, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("Контрольная сумма SHA-256 не совпадает с опубликованной на GitHub.");
                }
                stream.Position = 0;
                Extract(stream, contents);
            }
            string installed = Profiles(contents);
            if (installed == null) throw new IOException("В сборке отсутствуют стратегии или WinWS.");
            try {
                Directory.Move(contents, dest);
            } catch (IOException) {
                if (Profiles(dest) == null) throw;
            }
            return Tuple.Create(Profiles(dest), version);
        } finally {
            // Temporary files may be held briefly by an antivirus scanner.
            try { Directory.Delete(stage, true); } catch (IOException) {} catch (UnauthorizedAccessException) {}
        }
    }

    static async Task Download(string url, long expected, string outputPath) {
        using (var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3)))
        using (var response = await Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false)) {
            response.EnsureSuccessStatusCode();
            using (var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
            using (var file = new FileStream(outputPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true)) {
                long total = 0;
                int count;
                byte[] buffer = new byte[65536];
                while ((count = await input.ReadAsync(buffer, 0, buffer.Length, deadline.Token).ConfigureAwait(false)) != 0) {
                    total += count;
                    if (total > expected) throw new IOException("Размер загрузки превышает размер архива релиза.");
                    await file.WriteAsync(buffer, 0, count, deadline.Token).ConfigureAwait(false);
                }
                if (total != expected) throw new IOException("Архив загружен не полностью.");
            }
        }
    }

    static void Extract(Stream stream, string target) {
        Directory.CreateDirectory(target);
        string prefix = Path.GetFullPath(target) + Path.DirectorySeparatorChar;
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Read, true)) {
            foreach (var entry in zip.Entries) {
                string name = entry.FullName;
                if (Path.IsPathRooted(name) || name.IndexOf(':') >= 0)
                    throw new IOException("Недопустимый путь в архиве.");
                string path = Path.GetFullPath(Path.Combine(target, name));
                if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Недопустимый путь в архиве.");
                if (entry.Name.Length == 0) {
                    Directory.CreateDirectory(path);
                    continue;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                using (var output = new FileStream(path, FileMode.CreateNew))
                using (var input = entry.Open()) input.CopyTo(output);
            }
        }
    }
}
partial class Program {
    bool syncing;
    string syncStatus="Подготовка автоматической загрузки…";
    async Task SyncFlowseal(string expected=null){
        if(expected==null&&CatalogProfiles().Length>0){await CheckRelease();return;}
        if(syncing||trialCancellation!=null)return;
        syncing=true;syncStatus="Проверяем релиз на GitHub…";
        if(page==1||page==6)Navigate(page);
        try{
            var data=await Task.Run(()=>Flowseal.Fetch(core.Home,expected));
            var previous=core.Settings.Copy();
            bool changed=!string.Equals(core.Settings.Folder,data.Item1,StringComparison.OrdinalIgnoreCase) || core.Settings.Release!=data.Item2;
            if(changed)await Task.Run(()=>FlowsealPreferences.Apply(core.Home,data.Item1));
            core.Settings.Folder=data.Item1;core.Settings.Release=data.Item2;
            if(!string.IsNullOrEmpty(core.Settings.Strategy)){
                try{core.ResolveStrategy();}catch(InvalidOperationException){core.Settings.Strategy="";changed=true;}catch(FileNotFoundException){core.Settings.Strategy="";changed=true;}
            }
            if(changed){
                try{core.Save();}catch{core.Settings=previous;throw;}
                core.Log("Flowseal обновлён до "+data.Item2);
            }
            syncStatus="Установлена версия "+data.Item2;
        }catch(Exception e){syncStatus="Не удалось обновить Flowseal: "+e.GetBaseException().Message;core.Log("[Ошибка] "+syncStatus);}
        finally{syncing=false;if(page==1||page==6)Navigate(page);Refresh();}
    }
}






