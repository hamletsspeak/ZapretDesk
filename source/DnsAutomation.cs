using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

partial class Program {
    PublicDnsProvider proposal;
    string proposalNetwork,proposalSnapshot;
    static string DnsSnapshot(DnsAdapterInfo a){
        using(var sha=System.Security.Cryptography.SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(a.Id+"|"+a.HasIpv4+"|"+a.HasIpv6+"|"+string.Join(",",a.CurrentDns)))).Replace("-","");
    }
    async Task FindAndApplyDns() {
        var adapter=SelectedDnsAdapter();
        if(adapter==null||dnsWorking||busy||trialCancellation!=null)return;
        dnsWorking=true;
        dnsMessage="Сравниваем публичные DNS по ответам для выбранных сервисов…";
        NotifyDnsPage();
        PublicDnsProvider selected=null;
        string fingerprint=null;
        try {
            var original=await Task.Run(()=>DnsDirectConnection());
            var v4Task=adapter.HasIpv4?DnsProbes.Run(CancellationToken.None,false):Task.FromResult(new DnsProbeResult[0]);
            var v6Task=adapter.HasIpv6?DnsProbes.Run(CancellationToken.None,true):Task.FromResult(new DnsProbeResult[0]);
            await Task.WhenAll(v4Task,v6Task);
            var v4=v4Task.Result;
            var v6=v6Task.Result;
            var usable=(adapter.HasIpv4?v4:v6).FirstOrDefault(row=>FullDnsCoverage(row)&&
                (!adapter.HasIpv4||!adapter.HasIpv6||v6.Any(other=>other.Provider.Id==row.Provider.Id&&FullDnsCoverage(other))));
            string comparison=string.Join(" · ",new[]{FormatDnsResults(v4,"IPv4"),FormatDnsResults(v6,"IPv6")}.Where(value=>value.Length>0));
            if(usable==null){
                dnsMessage="Полный результат не подтверждён ни у одного DNS. Параметры адаптера сохранены.";
                if(comparison.Length>0)dnsMessage+=" "+comparison;
                return;
            }
                        var current=await Task.Run(()=>DnsDirectConnection());
            if(!string.Equals(original.Fingerprint,current.Fingerprint,StringComparison.Ordinal))
                throw new InvalidOperationException("Сеть изменилась во время подбора. Повторите проверку.");
            selected=usable.Provider;
            fingerprint=original.Fingerprint;
            dnsMessage=comparison;
        } catch(Exception error){DnsFailure(error);}
        finally {dnsWorking=false;NotifyDnsPage();}
        if(selected==null||adapter.Id!=dnsAdapterId)return;
        proposal=selected;proposalNetwork=fingerprint;proposalSnapshot=DnsSnapshot(adapter);
        dnsMessage=null;NotifyDnsPage();
    }
    async Task ConfirmDns(){
        var adapter=SelectedDnsAdapter();var selected=proposal;var fingerprint=proposalNetwork;
        if(dnsWorking||busy||selected==null||adapter==null||DnsSnapshot(adapter)!=proposalSnapshot)return;
        proposal=null;
        try {
            if(!EnsureAdministrator("dns-apply:"+adapter.Id.ToString("N")+":"+selected.Id+":"+fingerprint+":"+proposalSnapshot)){
                dnsMessage="Для применения DNS нужно подтвердить запрос прав Windows.";
                NotifyDnsPage();
                return;
            }
            await ApplyDns(adapter.Id,selected,fingerprint,proposalSnapshot);
        } catch(Exception error){DnsFailure(error);}
    }

    static bool FullDnsCoverage(DnsProbeResult result) {
        return result.Total>0&&result.UdpResolved==result.Total&&result.SecondaryResolved==result.Total&&result.Resolved==result.Total;
    }

    static string FormatDnsResults(DnsProbeResult[] results,string family) {
        if(results.Length==0)return "";
        return family+" · "+string.Join(", ",results.Select(result=>
            result.Provider.Name+" "+result.UdpResolved+"/"+result.Total+
            (result.UdpResolved>0&&result.UdpMedianMilliseconds>=0?" ("+result.UdpMedianMilliseconds+" мс)":"")));
    }
    static NetworkContext DnsDirectConnection() {
        var network=NetworkContext.Read();
        if(network.Offline)throw new InvalidOperationException("Windows не видит маршрут в интернет.");
        if(network.VpnActive)throw new InvalidOperationException("Обнаружен активный VPN. Отключите его перед подбором DNS для прямого подключения.");
        if(network.ProxyActive)throw new InvalidOperationException("Настроен прокси Windows. Подбор для прямого подключения доступен при отключённом прокси.");
        if(string.IsNullOrEmpty(network.Fingerprint))
            throw new InvalidOperationException("Windows не сообщила параметры текущей сети.");
        return network;
    }

    async Task ApplyDns(Guid id,PublicDnsProvider provider,string fingerprint,string snapshot) {
        if(busy||dnsWorking||trialCancellation!=null)return;
        busy=true;
        dnsWorking=true;
        dnsAdapterId=id;
        dnsMessage="Применяем "+provider.Name+" и проверяем ответы Windows…";
        NotifyDnsPage();
        try {
            var original=await Task.Run(()=>DnsDirectConnection());
            if(!string.Equals(original.Fingerprint,fingerprint,StringComparison.Ordinal))
                throw new InvalidOperationException("Сеть изменилась после подбора. Повторите проверку DNS.");
            var before=await DnsAccessCheck.SystemResolution(CancellationToken.None);
            await Task.Run(()=>{
                var current= DnsDirectConnection();
                if(!string.Equals(original.Fingerprint,current.Fingerprint,StringComparison.Ordinal))
                    throw new InvalidOperationException("Сеть изменилась перед применением DNS. Повторите подбор.");
                var adapter=DnsSystem.ListAdapters().FirstOrDefault(item=>item.Id==id);
                if(adapter==null)throw new InvalidOperationException("Выбранный сетевой адаптер больше недоступен.");
                if(DnsSnapshot(adapter)!=snapshot)throw new InvalidOperationException("Адреса адаптера изменились. Повторите подбор DNS.");
                DnsSystem.Apply(core.Home,id,adapter.HasIpv4?provider.IPv4:null,adapter.HasIpv6?provider.IPv6:null,()=>{
                    DnsDirectConnection();
                    var after=DnsAccessCheck.SystemResolution(CancellationToken.None).GetAwaiter().GetResult();
                    string reason=DnsAccessCheck.Regression(before,after);
                    if(reason!=null)throw new InvalidOperationException(reason);
                });
            });
            core.Log("DNS изменён: "+provider.Name+".");
            dnsMessage="Применён "+provider.Name+". Можно восстановить прежние параметры.";
            await ReadDnsAdapters();
            try {dnsAccess=await DnsAccessCheck.Check(CancellationToken.None);}
            catch(Exception error){core.Log("[Ошибка] Проверка сервисов после настройки DNS: "+error.GetBaseException().Message);}
        } catch(Exception error){DnsFailure(error);}
        finally {busy=false;dnsWorking=false;NotifyDnsPage();Refresh();LoadDnsAdapters();}
    }

    async Task RestoreDns() {
        var adapter=SelectedDnsAdapter();
        if(adapter==null||busy||dnsWorking||trialCancellation!=null)return;
        try {
            if(!EnsureAdministrator("dns-restore:"+adapter.Id.ToString("N"))){
                dnsMessage="Для восстановления DNS нужно подтвердить запрос прав Windows.";
                NotifyDnsPage();
                return;
            }
            await RestoreDns(adapter.Id);
        } catch(Exception error){DnsFailure(error);}
    }

    async Task RestoreDns(Guid id) {
        if(busy||dnsWorking||trialCancellation!=null)return;
        busy=true;
        dnsWorking=true;
        dnsAdapterId=id;
        dnsMessage="Восстанавливаем прежние параметры DNS…";
        NotifyDnsPage();
        try {
            await Task.Run(()=>DnsSystem.Restore(core.Home,id));
            dnsMessage="Прежние параметры DNS восстановлены.";
            dnsAccess=null;
            core.Log("Восстановлены прежние параметры DNS.");
            await ReadDnsAdapters();
        } catch(Exception error){DnsFailure(error);}
        finally {busy=false;dnsWorking=false;NotifyDnsPage();Refresh();LoadDnsAdapters();}
    }

    async Task ResumeDns(string action) {
        var parts=action.Split(':');
        Guid id;
        if(parts.Length<2||!Guid.TryParseExact(parts[1],"N",out id))
            throw new InvalidOperationException("Неверный сетевой адаптер.");
        if(parts[0]=="dns-restore"&&parts.Length==2){await RestoreDns(id);return;}
        if(parts[0]=="dns-apply"&&parts.Length==5&&parts[4].Length==64&&parts[4].All(Uri.IsHexDigit)&&parts[3].Length==64&&parts[3].All(Uri.IsHexDigit)){
            var provider=DnsProbes.Providers.FirstOrDefault(entry=>entry.Id==parts[2]);
            if(provider!=null){await ApplyDns(id,provider,parts[3],parts[4]);return;}
        }
        throw new InvalidOperationException("Неизвестная операция DNS.");
    }
}




