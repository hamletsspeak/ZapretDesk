using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

sealed class DnsAccessCheck {
    internal readonly string Name, Host, Url;

    internal DnsAccessCheck(string name,string host) {
        Name=name;Host=host;Url="https://"+host+"/";
    }

    internal static readonly DnsAccessCheck[] Services={
        new DnsAccessCheck("ChatGPT","chatgpt.com"),
        new DnsAccessCheck("Claude","claude.ai"),
        new DnsAccessCheck("Gemini","gemini.google.com"),
        new DnsAccessCheck("TikTok","www.tiktok.com"),
        new DnsAccessCheck("Instagram","www.instagram.com")
    };

    internal static async Task<DnsAccessResult[]> Check(CancellationToken cancel) {
        var requests=HttpChecks.Round(Services.Select(site=>site.Url).ToArray(),cancel);
        var answers=Task.WhenAll(Services.Select(site=>Resolve(site.Host,cancel)));
        await Task.WhenAll(requests,answers).ConfigureAwait(false);
        return Services.Select((site,index)=>new DnsAccessResult(site.Name,answers.Result[index],requests.Result[index].Item3)).ToArray();
    }

    const string Resolved="Имя разрешено";

    static async Task<string> Resolve(string host,CancellationToken cancel) {
        var query=Dns.GetHostAddressesAsync(host);
        var timeout=Task.Delay(TimeSpan.FromSeconds(4),cancel);
        if(await Task.WhenAny(query,timeout).ConfigureAwait(false)!=query){
            cancel.ThrowIfCancellationRequested();
            ObserveFailure(query);
            return "Тайм-аут DNS";
        }
        try {
            var addresses=await query.ConfigureAwait(false);
            return addresses.Any(Usable)?Resolved:"Нет пригодного адреса";
        } catch(SocketException error) {
            return error.SocketErrorCode==SocketError.HostNotFound||error.SocketErrorCode==SocketError.NoData
                ?"Имя не разрешено":"Ошибка DNS";
        }
    }

    static void ObserveFailure(Task query) {
        query.ContinueWith(completed=>{var ignored=completed.Exception;},TaskContinuationOptions.OnlyOnFaulted);
    }

    static bool Usable(IPAddress address) {
        return !IPAddress.IsLoopback(address)&&!address.Equals(IPAddress.Any)&&!address.Equals(IPAddress.IPv6Any)&&
            !address.Equals(IPAddress.None)&&!address.Equals(IPAddress.IPv6None);
    }
}

sealed class DnsAccessResult {
    internal readonly string Name,Dns,Https;
    internal DnsAccessResult(string name,string dns,string https){Name=name;Dns=dns;Https=https;}
}

