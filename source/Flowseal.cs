using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
#if !NET10_0_OR_GREATER
using System.Net;
#endif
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
#if !NET10_0_OR_GREATER
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
#endif
        return client;
    }

    internal static string Profiles(string root) {
        if (!Directory.Exists(root)) return null;
        return Directory.EnumerateFiles(root, "general*.bat", SearchOption.AllDirectories)
            .Select(Path.GetDirectoryName)
            .FirstOrDefault(d => File.Exists(Path.Combine(d, "bin", "winws.exe")) ||
                                 File.Exists(Path.Combine(d, "bin", "winws2.exe")));
    }

    sealed class Release {
        internal string Version, Url, Digest;
        internal long Id, Size;
    }

    static async Task<Release> ReadRelease(string expected, bool pinned, CancellationToken token) {
        string endpoint = pinned ? "https://api.github.com/repos/Flowseal/zapret-discord-youtube/releases/tags/" +
            Uri.EscapeDataString(expected) : Api;
        byte[] json;
        using (var response = await Client.GetAsync(endpoint, token).ConfigureAwait(false)) {
            response.EnsureSuccessStatusCode();
            json = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
        }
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
            !long.TryParse((string)asset.Element("size"), out size) || size <= 0 || size > 100 * 1024 * 1024 ||
            !url.StartsWith(ReleasePrefix, StringComparison.OrdinalIgnoreCase) ||
            !digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) || digest.Length != 71)
            throw new IOException("GitHub вернул неполные данные ZIP-архива.");
        return new Release { Version = version, Url = url, Digest = digest, Id = id, Size = size };
    }

    internal static async Task<Tuple<string,string>> Fetch(string home,string expected=null) {
        var release = await ReadRelease(expected, false, CancellationToken.None).ConfigureAwait(false);
        string version = release.Version;
        long id = release.Id;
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
            await ExtractRelease(release, archivePath, contents, CancellationToken.None).ConfigureAwait(false);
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

    internal static async Task FetchVerified(string version, string staging, CancellationToken token) {
        var release = await ReadRelease(version, true, token).ConfigureAwait(false);
        string archive = Path.Combine(staging, "release.zip");
        await ExtractRelease(release, archive, Path.Combine(staging, "contents"), token).ConfigureAwait(false);
        File.Delete(archive);
    }

    static async Task ExtractRelease(Release release, string archive, string contents, CancellationToken token) {
        await Download(release.Url, release.Size, archive, token).ConfigureAwait(false);
        using (var stream = File.OpenRead(archive)) {
            using (var sha = SHA256.Create()) {
                string actual = "sha256:" + BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
                if (!string.Equals(actual, release.Digest, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Контрольная сумма SHA-256 не совпадает с опубликованной на GitHub.");
            }
            stream.Position = 0;
            Extract(stream, contents, token);
        }
    }

    static async Task Download(string url, long expected, string outputPath, CancellationToken token) {
        using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token)) {
            deadline.CancelAfter(TimeSpan.FromMinutes(3));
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
    }

    static void Extract(Stream stream, string target, CancellationToken token) {
        Directory.CreateDirectory(target);
        string prefix = Path.GetFullPath(target) + Path.DirectorySeparatorChar;
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Read, true)) {
            if (zip.Entries.Count > 4096 || zip.Entries.Sum(entry => entry.Length) > 250 * 1024 * 1024)
                throw new IOException("Архив Flowseal превышает допустимый размер после распаковки.");
            foreach (var entry in zip.Entries) {
                token.ThrowIfCancellationRequested();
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
        if(syncing||checkingRelease||trialCancellation!=null||busy)return;
        if(expected==null){
            try {
                if(CatalogProfiles().Length>0){await CheckRelease();return;}
            } catch(Exception error) {
                syncStatus="Не удалось открыть каталог Flowseal. "+error.Message;
                core.Log("[Ошибка] "+syncStatus);
                if(page==1||page==6)Navigate(page);
                return;
            }
        }
        syncing=true;syncStatus="Проверяем релиз на GitHub…";
        if(page==1||page==6)Navigate(page);
        try{
            var data=await Task.Run(()=>Flowseal.Fetch(core.Home,expected));
            string oldFolder=core.Settings.Folder;
            bool changed=!string.Equals(oldFolder,data.Item1,StringComparison.OrdinalIgnoreCase) || core.Settings.Release!=data.Item2;
            if(changed)await Task.Run(()=>FlowsealPreferences.Apply(core.Home,data.Item1,oldFolder));
            // Snapshot after the await, so a failed save cannot undo unrelated edits made during migration.
            var previous=core.Settings.Copy();
            core.Settings.Folder=data.Item1;core.Settings.Release=data.Item2;
            if(!string.IsNullOrEmpty(core.Settings.Strategy)){
                try{core.ResolveStrategy();}catch(InvalidOperationException){core.Settings.Strategy="";changed=true;}catch(FileNotFoundException){core.Settings.Strategy="";changed=true;}
            }
            if(changed){
                try{core.Save();}catch{core.Settings=previous;throw;}
                core.Log("Flowseal обновлён до "+data.Item2);
            }
            syncStatus="Установлена версия "+data.Item2;
        }catch(Exception e){syncStatus="Не удалось обновить Flowseal: "+e.Message;core.Log("[Ошибка] "+syncStatus);}
        finally{syncing=false;if(page==1||page==6)Navigate(page);Refresh();}
    }
}






