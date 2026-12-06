using System;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

static class HttpChecks {
    internal static async Task<Tuple<bool,long,string>[]> Round(string[] urls,CancellationToken cancel) {
        using(var client=new HttpClient(new HttpClientHandler {
            AllowAutoRedirect=false,UseProxy=true,UseCookies=false
        }) {Timeout=TimeSpan.FromSeconds(6)}) {
            client.DefaultRequestHeaders.ConnectionClose=true;
            client.DefaultRequestHeaders.UserAgent.ParseAdd("ZapretDesk/1.4");
            return await Task.WhenAll(urls.Select(url=>Probe(client,new Uri(url),cancel))).ConfigureAwait(false);
        }
    }

    static async Task<Tuple<bool,long,string>> Probe(HttpClient client,Uri original,CancellationToken cancel) {
        var clock=Stopwatch.StartNew();
        using(var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancel)) {
            deadline.CancelAfter(TimeSpan.FromSeconds(6));
            try {
                Uri current=original;
                for(int redirects=0;redirects<4;redirects++) {
                    using(var reply=await client.GetAsync(current,HttpCompletionOption.ResponseHeadersRead,deadline.Token).ConfigureAwait(false)) {
                        int code=(int)reply.StatusCode;
                        long elapsed=clock.ElapsedMilliseconds;
                        if(code==301||code==302||code==303||code==307||code==308) {
                            Uri location=reply.Headers.Location;
                            if(location==null)return Tuple.Create(false,elapsed,"Пустое перенаправление");
                            var next=new Uri(current,location);
                            if(!IsExpectedRedirect(original,next))return Tuple.Create(false,elapsed,"Перенаправление на другой сайт");
                            current=next;
                            continue;
                        }
                        return Tuple.Create(reply.IsSuccessStatusCode,elapsed,
                            reply.IsSuccessStatusCode?"Доступен":"HTTP "+code);
                    }
                }
                return Tuple.Create(false,clock.ElapsedMilliseconds,"Цикл перенаправлений");
            } catch(OperationCanceledException) {cancel.ThrowIfCancellationRequested();return Tuple.Create(false,0L,"Тайм-аут");}
            catch(HttpRequestException error) {return Tuple.Create(false,0L,Explain(error));}
        }
    }

    internal static bool IsExpectedRedirect(Uri original,Uri next) {
        if(!next.Scheme.Equals("https",StringComparison.OrdinalIgnoreCase)||next.Port!=443||next.UserInfo.Length!=0)return false;
        string host=original.IdnHost;
        if(host.StartsWith("www.",StringComparison.OrdinalIgnoreCase))host=host.Substring(4);
        return next.IdnHost.Equals(host,StringComparison.OrdinalIgnoreCase)||
            next.IdnHost.EndsWith("."+host,StringComparison.OrdinalIgnoreCase);
    }

    static string Explain(HttpRequestException error) {
        for(Exception cause=error;cause!=null;cause=cause.InnerException) {
            var web=cause as WebException;
            if(web!=null) {
                switch(web.Status) {
                    case WebExceptionStatus.NameResolutionFailure:return "Ошибка DNS";
                    case WebExceptionStatus.ProxyNameResolutionFailure:return "Ошибка DNS прокси";
                    case WebExceptionStatus.ConnectFailure:return "Не удалось подключиться";
                    case WebExceptionStatus.TrustFailure:
                    case WebExceptionStatus.SecureChannelFailure:return "Ошибка TLS";
                    case WebExceptionStatus.Timeout:return "Тайм-аут";
                }
            }
            if(cause is System.Security.Authentication.AuthenticationException)return "Ошибка TLS";
            var socket=cause as System.Net.Sockets.SocketException;
            if(socket!=null && (socket.SocketErrorCode==System.Net.Sockets.SocketError.HostNotFound ||
                socket.SocketErrorCode==System.Net.Sockets.SocketError.NoData))return "Ошибка DNS";
        }
        return "Нет ответа";
    }
}
