using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

sealed class PublicDnsProvider {
    internal readonly string Id, Name, Endpoint;
    internal readonly string[] IPv4, IPv6;

    internal PublicDnsProvider(string id, string name, string endpoint, string[] ipv4, string[] ipv6) {
        Id=id;
        Name=name;
        Endpoint=endpoint;
        IPv4=ipv4;
        IPv6=ipv6;
    }
}

sealed class DnsProbeResult {
    internal readonly PublicDnsProvider Provider;
    internal readonly int Resolved, Total, UdpResolved, SecondaryResolved;
    internal readonly long MedianMilliseconds, UdpMedianMilliseconds;
    internal readonly string[] Details;
    internal bool UdpAvailable {get{return UdpResolved>0;}}

    internal DnsProbeResult(PublicDnsProvider provider, int resolved, int total, long medianMilliseconds,
        int udpResolved, int secondaryResolved, long udpMedianMilliseconds, string[] details) {
        Provider=provider;
        Resolved=resolved;
        Total=total;
        MedianMilliseconds=medianMilliseconds;
        UdpResolved=udpResolved;
        SecondaryResolved=secondaryResolved;
        UdpMedianMilliseconds=udpMedianMilliseconds;
        Details=details;
    }
}

static class DnsProbes {
    internal static readonly PublicDnsProvider[] Providers = {
        new PublicDnsProvider("cloudflare","Cloudflare","https://cloudflare-dns.com/dns-query",
            new[]{"1.1.1.1","1.0.0.1"},new[]{"2606:4700:4700::1111","2606:4700:4700::1001"}),
        new PublicDnsProvider("google","Google Public DNS","https://dns.google/dns-query",
            new[]{"8.8.8.8","8.8.4.4"},new[]{"2001:4860:4860::8888","2001:4860:4860::8844"}),
        new PublicDnsProvider("quad9","Quad9","https://dns.quad9.net/dns-query",
            new[]{"9.9.9.9","149.112.112.112"},new[]{"2620:fe::fe","2620:fe::9"})
    };

    internal static async Task<DnsProbeResult[]> Run(CancellationToken cancel, bool ipv6Only=false) {
        cancel.ThrowIfCancellationRequested();
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        using(var client=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false})){
            client.Timeout=TimeSpan.FromSeconds(5);
            client.MaxResponseContentBufferSize=65535;
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/dns-message"));
            var results=await Task.WhenAll(Providers.Select(provider=>Measure(client,provider,ipv6Only,cancel))).ConfigureAwait(false);
            return results.OrderByDescending(result=>result.UdpResolved)
                .ThenByDescending(result=>result.SecondaryResolved)
                .ThenByDescending(result=>result.Resolved)
                .ThenBy(result=>result.UdpMedianMilliseconds<0?long.MaxValue:result.UdpMedianMilliseconds)
                .ThenBy(result=>result.MedianMilliseconds<0?long.MaxValue:result.MedianMilliseconds)
                .ToArray();
        }
    }

    sealed class Reply {
        internal readonly string Status;
        internal readonly long Milliseconds;
        internal bool Resolved {get{return Status=="Ответ";}}

        internal Reply(string status,long milliseconds=-1){Status=status;Milliseconds=milliseconds;}
    }

    static async Task<DnsProbeResult> Measure(HttpClient client,PublicDnsProvider provider,bool ipv6Only,CancellationToken cancel) {
        var sites=DnsAccessCheck.Services;
        var addresses=(ipv6Only?provider.IPv6:provider.IPv4).Select(IPAddress.Parse).ToArray();
        // DNS transport and record family are independent. Use the same service questions for both transports.
        const int type=1;
        var encrypted=Task.WhenAll(sites.Select(value=>Doh(client,provider,value.Host,type,cancel)));
        var primary=Task.WhenAll(sites.Select(value=>Udp(addresses[0],value.Host,type,cancel)));
        var secondary=Task.WhenAll(sites.Select(value=>Udp(addresses[1],value.Host,type,cancel)));
        await Task.WhenAll(encrypted,primary,secondary).ConfigureAwait(false);
        var http=encrypted.Result;
        var first=primary.Result;
        var next=secondary.Result;
        var details=sites.Select((site,index)=>site.Name+" · DoH "+http[index].Status+
            " · DNS "+first[index].Status+" / "+next[index].Status).ToArray();
        return new DnsProbeResult(provider,http.Count(result=>result.Resolved),sites.Length,Median(http),
            first.Count(result=>result.Resolved),next.Count(result=>result.Resolved),Median(first),details);
    }

    static long Median(IEnumerable<Reply> responses) {
        var times=responses.Where(response=>response.Resolved).Select(response=>response.Milliseconds).OrderBy(value=>value).ToArray();
        return times.Length==0?-1:(times[(times.Length-1)/2]+times[times.Length/2])/2;
    }

    static async Task<Reply> Doh(HttpClient client,PublicDnsProvider provider,string host,int type,CancellationToken cancel) {
        var timer=Stopwatch.StartNew();
        var payload=MakeQuestion(host,type,0);
        string query=Convert.ToBase64String(payload).TrimEnd('=').Replace('+','-').Replace('/','_');
        try {
            using(var response=await client.GetAsync(provider.Endpoint+"?dns="+query,cancel).ConfigureAwait(false)) {
                if(!response.IsSuccessStatusCode)return new Reply("HTTP "+(int)response.StatusCode);
                var contentType=response.Content.Headers.ContentType;
                if(contentType==null||!string.Equals(contentType.MediaType,"application/dns-message",StringComparison.OrdinalIgnoreCase))
                    return new Reply("Неверный тип ответа");
                var answer=await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                return new Reply(ParseAnswer(answer,host,type,0),timer.ElapsedMilliseconds);
            }
        } catch(OperationCanceledException) {cancel.ThrowIfCancellationRequested();return new Reply("Тайм-аут");}
        catch(HttpRequestException) {return new Reply("Ошибка соединения");}
    }

    static async Task<Reply> Udp(IPAddress server,string host,int type,CancellationToken cancel) {
        cancel.ThrowIfCancellationRequested();
        var timer=Stopwatch.StartNew();
        int id=RandomId();
        var payload=MakeQuestion(host,type,id);
        try {
            using(var client=new UdpClient(server.AddressFamily)){
                client.Connect(server,53);
                await client.SendAsync(payload,payload.Length).ConfigureAwait(false);
                var receive=client.ReceiveAsync();
                using(var timerCancel=CancellationTokenSource.CreateLinkedTokenSource(cancel)){
                    if(await Task.WhenAny(receive,Task.Delay(2200,timerCancel.Token)).ConfigureAwait(false)!=receive){
                        ObserveSocketFailure(receive);
                        cancel.ThrowIfCancellationRequested();
                        return new Reply("Тайм-аут");
                    }
                    timerCancel.Cancel();
                }
                var response=await receive.ConfigureAwait(false);
                cancel.ThrowIfCancellationRequested();
                return new Reply(ParseAnswer(response.Buffer,host,type,id),timer.ElapsedMilliseconds);
            }
        } catch(SocketException) {return new Reply("Ошибка соединения");}
    }

    static void ObserveSocketFailure(Task receive) {
        receive.ContinueWith(task=>{var ignored=task.Exception;},TaskContinuationOptions.OnlyOnFaulted);
    }

    static int RandomId() {
        var bytes=new byte[2];
        using(var random=RandomNumberGenerator.Create())random.GetBytes(bytes);
        return (bytes[0]<<8)|bytes[1];
    }

    internal static byte[] MakeQuestion(string host,int type,int id) {
        using(var packet=new MemoryStream()){
            WriteShort(packet,id);
            WriteShort(packet,0x0100); // Recursion desired.
            WriteShort(packet,1);
            for(int i=0;i<3;i++)WriteShort(packet,0);
            foreach(string part in host.Split('.')){
                var label=Encoding.ASCII.GetBytes(part);
                packet.WriteByte((byte)label.Length);
                packet.Write(label,0,label.Length);
            }
            packet.WriteByte(0);
            WriteShort(packet,type);
            WriteShort(packet,1); // Internet class.
            return packet.ToArray();
        }
    }

    static void WriteShort(Stream stream,int value){stream.WriteByte((byte)(value>>8));stream.WriteByte((byte)value);}

    internal static string ParseAnswer(byte[] packet,string host,int type,int id) {
        try {
            if(Word(packet,0)!=id)return "Чужой ответ";
            int flags=Word(packet,2);
            if((flags&0xf800)!=0x8000 || Word(packet,4)!=1)return "Неверный ответ DNS";
            int offset=12;
            string question=ReadName(packet,ref offset);
            if(!string.Equals(question,host,StringComparison.OrdinalIgnoreCase)||Word(packet,offset)!=type||Word(packet,offset+2)!=1)
                return "Чужой ответ";
            offset+=4;
            if((flags&0x0200)!=0)return "Усечённый ответ";
            int status=flags&15;
            if(status==3)return "NXDOMAIN";
            if(status==2)return "SERVFAIL";
            if(status==5)return "REFUSED";
            if(status!=0)return "Ошибка DNS "+status;

            var addresses=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var aliases=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            int answers=Word(packet,6);
            for(int index=0;index<answers;index++) {
                string name=ReadName(packet,ref offset);
                int dataType=Word(packet,offset);
                int length=Word(packet,offset+8);
                int start=offset+10;
                offset=start+length;
                if(offset>packet.Length)throw new FormatException();
                if(Word(packet,start-8)!=1)continue;
                if(dataType==type&&UsableAddress(packet,start,length,type))addresses.Add(name);
                if(dataType==5) {
                    int aliasOffset=start;
                    string target=ReadName(packet,ref aliasOffset);
                    if(aliasOffset!=offset)throw new FormatException();
                    aliases[name]=target;
                }
            }
            string current=question;
            for(int hop=0;hop<=aliases.Count;hop++){
                if(addresses.Contains(current))return "Ответ";
                string next;
                if(!aliases.TryGetValue(current,out next))break;
                current=next;
            }
            return "Нет адреса";
        } catch(FormatException) {return "Неверный ответ DNS";}
    }

    static int Word(byte[] bytes,int offset) {
        if(offset<0||offset+2>bytes.Length)throw new FormatException();
        return (bytes[offset]<<8)|bytes[offset+1];
    }

    static string ReadName(byte[] bytes,ref int offset) {
        var name=new StringBuilder();
        int pointer=offset;
        bool jumped=false;
        for(int step=0;step<128;step++){
            if(pointer>=bytes.Length)throw new FormatException();
            int length=bytes[pointer++];
            if((length&192)==192){
                if(pointer>=bytes.Length)throw new FormatException();
                int target=((length&63)<<8)|bytes[pointer++];
                if(!jumped)offset=pointer;
                if(target>=pointer-2)throw new FormatException();
                pointer=target;
                jumped=true;
                continue;
            }
            if(length==0){if(!jumped)offset=pointer;return name.ToString();}
            if(length>63||pointer+length>bytes.Length||name.Length+length+1>254)throw new FormatException();
            if(name.Length>0)name.Append('.');
            name.Append(Encoding.ASCII.GetString(bytes,pointer,length));
            pointer+=length;
        }
        throw new FormatException();
    }

    static bool UsableAddress(byte[] packet,int offset,int length,int type) {
        if(type==1&&length==4) {
            int first=packet[offset],second=packet[offset+1];
            return first>0&&first<224&&first!=10&&first!=127&&
                !(first==169&&second==254)&&!(first==172&&second>=16&&second<=31)&&!(first==192&&second==168);
        }
        if(type!=28||length!=16)return false;
        var bytes=new byte[16];
        Buffer.BlockCopy(packet,offset,bytes,0,16);
        var address=new IPAddress(bytes);
        return !IPAddress.IsLoopback(address)&&!address.Equals(IPAddress.IPv6Any)&&
            !address.IsIPv6LinkLocal&&!address.IsIPv6Multicast&&(bytes[0]&0xfe)!=0xfc;
    }
}
