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

    internal static async Task<bool[]> SystemResolution(CancellationToken cancel) {
        // A neutral control keeps the rollback decision independent of service-side HTTP access.
        var targets=new[]{"example.com"}.Concat(Services.Select(site=>site.Host));
        var results=await Task.WhenAll(targets.Select(host=>Resolve(host,cancel))).ConfigureAwait(false);
        return results.Select(value=>value==Resolved).ToArray();
    }

    internal static string Regression(bool[] before,bool[] after) {
        if(after==null||after.Length!=Services.Length+1)return "Неполный результат проверки DNS.";
        if(!after[0])return "Системный DNS не разрешает контрольный домен.";
        for(int i=1;i<after.Length;i++)
            if(before[i]&&!after[i])return "После смены DNS перестал разрешаться "+Services[i-1].Name+".";
        return null;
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

