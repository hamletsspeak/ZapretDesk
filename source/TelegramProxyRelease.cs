using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

internal sealed class TelegramProxyBinary {
    internal readonly string Path;
    internal readonly string Version;
    readonly string sha256;

    internal TelegramProxyBinary(string path, string version,string digest) {
        Path = path;
        Version = version;
        sha256 = digest;
    }
    internal TelegramProxyBinary TrustedCopy(TelegramProxyBinary trusted) {
        // Keep the digest from GitHub even if a replacement cache manifest names the same file.
        return trusted!=null && string.Equals(trusted.Path,Path,StringComparison.OrdinalIgnoreCase)?trusted:null;
    }
    internal FileStream OpenVerified() {
        var file=new FileStream(Path,FileMode.Open,FileAccess.Read,FileShare.Read);
        try {
            using(var algorithm=SHA256.Create()) {
                string hash=BitConverter.ToString(algorithm.ComputeHash(file)).Replace("-","");
                if(!string.Equals(hash,sha256,StringComparison.OrdinalIgnoreCase))
                    throw new IOException("TG WS Proxy изменился после загрузки. Повторите проверку обновлений.");
            }
            return file;
        } catch {file.Dispose();throw;}
    }
}

internal static class TelegramProxyRelease {
    internal const string ReleasesUrl = "https://github.com/Flowseal/tg-ws-proxy/releases";
    internal const string Repository = "Flowseal/tg-ws-proxy";
    const string LatestApi = "https://api.github.com/repos/" + Repository + "/releases/latest";
    const string CacheManifest = "verified.txt";
    internal const long MaxBinarySize = 128L * 1024 * 1024;
    static readonly Regex TagPattern = new Regex(@"^v?\d+(?:\.\d+){1,3}(?:[-+][\w.-]{1,32})?$", RegexOptions.CultureInvariant);
    static readonly Regex DigestPattern = new Regex(@"^[a-fA-F0-9]{64}$", RegexOptions.CultureInvariant);
    static readonly HttpClient Client = MakeClient();

    static HttpClient MakeClient() {
#if !NET10_0_OR_GREATER
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
#endif
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) {
            Timeout = TimeSpan.FromSeconds(30),
            MaxResponseContentBufferSize = 2 * 1024 * 1024
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("ZapretDesk");
        return client;
    }

    internal static async Task<TelegramProxyBinary> GetLatestAsync(string dataDirectory, CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();
        string assetName = AssetName();
        var release = await GetMetadata(assetName, cancellationToken).ConfigureAwait(false);
        string cache = CachePath(dataDirectory);
        Directory.CreateDirectory(cache);
        string identity = release.Id.ToString(CultureInfo.InvariantCulture);
        string destination = Path.Combine(cache, identity);
        var existing = ReadCached(destination, assetName, release);
        if (existing != null) return existing;

        if (Directory.Exists(destination)) {
            foreach (string repair in Directory.EnumerateDirectories(cache, identity + "-*")) {
                existing = ReadCached(repair, assetName, release);
                if (existing != null) return existing;
            }
            destination += "-" + Guid.NewGuid().ToString("N");
        }

        string stage = Path.Combine(cache, "incoming-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try {
            string stagedBinary = Path.Combine(stage, assetName);
            await Download(release, stagedBinary, cancellationToken).ConfigureAwait(false);
            if (!Verify(stagedBinary, release))
                throw new IOException("TG WS Proxy не прошёл проверку SHA-256 или архитектуры.");
            File.WriteAllLines(Path.Combine(stage, CacheManifest), release.ToLines(), Encoding.UTF8);
            cancellationToken.ThrowIfCancellationRequested();
            try {
                Directory.Move(stage, destination);
            } catch (IOException) {
                var concurrent = ReadCached(destination, assetName, release);
                if (concurrent != null) return concurrent;
                throw;
            }
            return new TelegramProxyBinary(Path.Combine(destination, assetName),release.Version,release.Digest);
        } finally {
            try { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    internal static TelegramProxyBinary FindVerified(string dataDirectory) {
        string assetName = AssetName();
        string cache = CachePath(dataDirectory);
        if (!Directory.Exists(cache)) return null;
        foreach (var folder in Directory.EnumerateDirectories(cache)
            .Select(path => new { Path = path, Id = CachedId(path) })
            .Where(item => item.Id > 0).OrderByDescending(item => item.Id)) {
            var binary = ReadCached(folder.Path, assetName, null);
            if (binary != null) return binary;
        }
        return null;
    }

    static long CachedId(string path) {
        var name = new DirectoryInfo(path).Name;
        long id;
        return long.TryParse(name.Split('-')[0], NumberStyles.None, CultureInfo.InvariantCulture, out id) ? id : 0;
    }

    static string CachePath(string dataDirectory) {
        return Path.Combine(Path.GetFullPath(dataDirectory), "releases");
    }

    static TelegramProxyBinary ReadCached(string directory, string assetName, Release expected) {
        try {
            if (!Directory.Exists(directory) || (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) return null;
            var manifest = new FileInfo(Path.Combine(directory, CacheManifest));
            if (!manifest.Exists || manifest.Length > 1024 || (manifest.Attributes & FileAttributes.ReparsePoint) != 0)
                return null;
            var release = Release.FromLines(File.ReadAllLines(manifest.FullName, Encoding.UTF8));
            if (release == null || release.Name != assetName || release.Id != CachedId(directory) ||
                (expected != null && !release.Matches(expected))) return null;
            string path = Path.Combine(directory, assetName);
            return Verify(path, release) ? new TelegramProxyBinary(path,release.Version,release.Digest) : null;
        } catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    static async Task<Release> GetMetadata(string assetName, CancellationToken token) {
        try {
            using (var response = await Client.GetAsync(LatestApi, token).ConfigureAwait(false)) {
                if (!response.IsSuccessStatusCode)
                    throw new IOException("GitHub вернул HTTP " + (int)response.StatusCode + " при проверке релиза TG WS Proxy.");
                var bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                using (var reader = JsonReaderWriterFactory.CreateJsonReader(bytes, XmlDictionaryReaderQuotas.Max)) {
                    return ParseMetadata(XElement.Load(reader), assetName);
                }
            }
        } catch (HttpRequestException error) {
            throw new IOException("Нет соединения с GitHub для проверки релиза TG WS Proxy.", error);
        } catch (OperationCanceledException) {
            token.ThrowIfCancellationRequested();
            throw new IOException("Истекло время проверки официального релиза TG WS Proxy.");
        }
    }

    internal static Release ParseMetadata(XElement doc, string assetName) {
        string version = (string)doc.Element("tag_name");
        var assets = doc.Element("assets");
        var binary = assets == null ? null : assets.Elements().FirstOrDefault(item =>
            string.Equals((string)item.Element("name"), assetName, StringComparison.Ordinal));
        if (binary == null) throw new IOException("В официальном релизе TG WS Proxy нет сборки для этой архитектуры Windows.");
        var release = Release.FromLines(new[] {
            (string)binary.Element("id"), version, assetName, (string)binary.Element("size"),
            StripDigestPrefix((string)binary.Element("digest"))
        });
        if (release == null) throw new IOException("GitHub вернул неполные данные релиза TG WS Proxy или не опубликовал SHA-256.");

        string download = (string)binary.Element("browser_download_url");
        string expected = ReleasesUrl + "/download/" + Uri.EscapeDataString(version) + "/" + assetName;
        if (!string.Equals(download, expected, StringComparison.Ordinal))
            throw new IOException("GitHub вернул неожиданный адрес сборки TG WS Proxy.");
        release.Url = download;
        return release;
    }

    static string StripDigestPrefix(string value) {
        return value != null && value.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? value.Substring(7) : null;
    }

    static async Task Download(Release release, string destination, CancellationToken cancellationToken) {
        using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)) {
            deadline.CancelAfter(TimeSpan.FromMinutes(3));
            try {
                using (var response = await OpenAsset(release.Url, deadline.Token).ConfigureAwait(false)) {
                    using (var source = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true)) {
                        byte[] buffer = new byte[65536];
                        long total = 0;
                        int count;
                        while ((count = await source.ReadAsync(buffer, 0, buffer.Length, deadline.Token).ConfigureAwait(false)) != 0) {
                            total += count;
                            if (total > release.Size) throw new IOException("Размер TG WS Proxy не соответствует данным GitHub.");
                            await output.WriteAsync(buffer, 0, count, deadline.Token).ConfigureAwait(false);
                        }
                        if (total != release.Size) throw new IOException("Загрузка TG WS Proxy прервалась до завершения.");
                    }
                }
            } catch (OperationCanceledException) {
                cancellationToken.ThrowIfCancellationRequested();
                throw new IOException("Истекло время загрузки TG WS Proxy.");
            }
        }
    }

    static async Task<HttpResponseMessage> OpenAsset(string url, CancellationToken token) {
        var current = new Uri(url);
        for (int step = 0; step < 5; step++) {
            var response = await Client.GetAsync(current, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (response.IsSuccessStatusCode) return response;
            using (response) {
                var location = response.Headers.Location;
                var code = (int)response.StatusCode;
                if (code != 301 && code != 302 && code != 303 && code != 307 && code != 308)
                    response.EnsureSuccessStatusCode();
                if (location == null) throw new IOException("GitHub не указал адрес файла TG WS Proxy.");
                current = new Uri(current, location);
                if (!IsGitHubAssetHost(current))
                    throw new IOException("GitHub перенаправил загрузку TG WS Proxy на неподдерживаемый адрес.");
            }
        }
        throw new IOException("GitHub вернул слишком много перенаправлений для файла TG WS Proxy.");
    }

    static bool IsGitHubAssetHost(Uri address) {
        if (address.Scheme != Uri.UriSchemeHttps || address.Port != 443 || address.UserInfo.Length != 0) return false;
        switch (address.IdnHost.ToLowerInvariant()) {
            case "github.com":
            case "release-assets.githubusercontent.com":
            case "objects.githubusercontent.com":
            case "github-releases.githubusercontent.com":
                return true;
            default:
                return false;
        }
    }

    static bool Verify(string path, Release release) {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length != release.Size || (info.Attributes & FileAttributes.ReparsePoint) != 0) return false;
        using (var stream = File.OpenRead(path))
        using (var pe = new BinaryReader(stream, Encoding.ASCII, true))
        using (var sha = SHA256.Create()) {
            if (stream.Length < 64 || pe.ReadUInt16() != 0x5a4d) return false;
            stream.Position = 0x3c;
            int header = pe.ReadInt32();
            if (header < 64 || header > stream.Length - 6) return false;
            stream.Position = header;
            ushort machine = release.Name == "TgWsProxy_windows_arm64.exe" ? (ushort)0xaa64 : (ushort)0x8664;
            if (pe.ReadUInt32() != 0x00004550 || pe.ReadUInt16() != machine) return false;
            stream.Position = 0;
            string digest = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
            return string.Equals(digest, release.Digest, StringComparison.OrdinalIgnoreCase);
        }
    }

    static string AssetName() {
        try {
            using (var process = Process.GetCurrentProcess()) {
                ushort machine, native;
                if (IsWow64Process2(process.Handle, out machine, out native)) {
                    if (native == 0x8664) return "TgWsProxy_windows.exe";
                    if (native == 0xaa64) return "TgWsProxy_windows_arm64.exe";
                    throw new PlatformNotSupportedException("TG WS Proxy поддерживает Windows x64 и ARM64.");
                }
            }
        } catch (EntryPointNotFoundException) {
            // Older Windows 10 systems may only provide GetNativeSystemInfo.
        }
        SystemInfo info;
        GetNativeSystemInfo(out info);
        switch (info.Architecture) {
            case 9: return "TgWsProxy_windows.exe";
            case 12: return "TgWsProxy_windows_arm64.exe";
            default: throw new PlatformNotSupportedException("TG WS Proxy поддерживает Windows x64 и ARM64.");
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SystemInfo {
        public ushort Architecture, Reserved;
        public uint PageSize;
        public IntPtr MinimumAddress, MaximumAddress, ProcessorMask;
        public uint ProcessorCount, ProcessorType, AllocationGranularity;
        public ushort ProcessorLevel, ProcessorRevision;
    }

    [DllImport("kernel32.dll")]
    static extern void GetNativeSystemInfo(out SystemInfo info);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool IsWow64Process2(IntPtr process, out ushort machine, out ushort nativeMachine);

    internal sealed class Release {
        internal long Id, Size;
        internal string Version, Name, Digest, Url;

        internal static Release FromLines(string[] fields) {
            long id, size;
            if (fields.Length != 5 || !long.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture, out id) || id < 1 ||
                !TagPattern.IsMatch(fields[1] ?? "") ||
                !long.TryParse(fields[3], NumberStyles.None, CultureInfo.InvariantCulture, out size) ||
                size < 64 || size > MaxBinarySize || !DigestPattern.IsMatch(fields[4] ?? "")) return null;
            return new Release { Id = id, Size = size, Version = fields[1], Name = fields[2], Digest = fields[4] };
        }

        internal string[] ToLines() {
            return new[] { Id.ToString(CultureInfo.InvariantCulture), Version, Name, Size.ToString(CultureInfo.InvariantCulture), Digest };
        }

        internal bool Matches(Release other) {
            return Id == other.Id && Size == other.Size && Version == other.Version && Name == other.Name &&
                string.Equals(Digest, other.Digest, StringComparison.OrdinalIgnoreCase);
        }
    }
}


