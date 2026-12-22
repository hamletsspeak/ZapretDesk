using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

internal static class GitHubAssets {
    internal static readonly HttpClient Client = MakeClient();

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

    internal static async Task Download(string url, long size, string destination, CancellationToken cancellationToken) {
        using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)) {
            deadline.CancelAfter(TimeSpan.FromMinutes(3));
            try {
                using (var response = await OpenAsset(url, deadline.Token).ConfigureAwait(false))
                using (var source = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true)) {
                    byte[] buffer = new byte[65536];
                    long total = 0;
                    int count;
                    while ((count = await source.ReadAsync(buffer, 0, buffer.Length, deadline.Token).ConfigureAwait(false)) != 0) {
                        total += count;
                        if (total > size) throw new IOException("Размер файла превышает указанный на GitHub.");
                        await output.WriteAsync(buffer, 0, count, deadline.Token).ConfigureAwait(false);
                    }
                    if (total != size) throw new IOException("Файл загружен не полностью.");
                }
            } catch (OperationCanceledException) {
                cancellationToken.ThrowIfCancellationRequested();
                throw new IOException("Истекло время загрузки файла с GitHub.");
            }
        }
    }

    static async Task<HttpResponseMessage> OpenAsset(string url, CancellationToken token) {
        var current = new Uri(url);
        for (int step = 0; step < 5; step++) {
            if (!IsGitHubAssetHost(current))
                throw new IOException("Неподдерживаемый адрес загрузки с GitHub.");
            var response = await Client.GetAsync(current, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.OK) return response;
            using (response) {
                var location = response.Headers.Location;
                var code = (int)response.StatusCode;
                if (code != 301 && code != 302 && code != 303 && code != 307 && code != 308)
                    throw new IOException("GitHub вернул HTTP " + code + " при загрузке файла.");
                if (location == null) throw new IOException("GitHub не указал адрес файла.");
                current = new Uri(current, location);
            }
        }
        throw new IOException("Слишком много перенаправлений при загрузке с GitHub.");
    }

    internal static bool IsGitHubAssetHost(Uri address) {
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
}
