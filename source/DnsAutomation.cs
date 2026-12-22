using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

partial class Program {
    PublicDnsProvider proposal;
    string proposalNetwork,proposalSnapshot;

    static string HashDnsState(string text) {
        using(var sha=System.Security.Cryptography.SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(text))).Replace("-","");
    }

    static string DnsSnapshot(DnsAdapterInfo a){
        return HashDnsState(a.Id+"|"+a.Ipv4Index+"|"+a.Ipv6Index+"|"+string.Join(",",a.CurrentDns)+
            "|"+string.Join(",",a.StaticIpv4)+"|"+string.Join(",",a.StaticIpv6));
    }

    sealed class DnsSelection {
        internal readonly DnsAdapterInfo Adapter;
        internal readonly DnsProbeRoutes Routes;
        internal readonly string Network, Snapshot;

        internal DnsSelection(Guid id) {
            var context=DnsDirectConnection();
            Adapter=DnsSystem.ReadAdapter(id);
            if(!Adapter.HasIpv4&&!Adapter.HasIpv6)
                throw new InvalidOperationException("Проверка на этом адаптере недоступна.");
            Routes=DnsProbes.ReadRoutes(Adapter);
            Network=HashDnsState(context.Fingerprint+"|"+Routes.Signature);
            Snapshot=DnsSnapshot(Adapter);
        }

        internal Task<DnsProbeResult[][]> Probe(PublicDnsProvider[] providers) {
            return Task.WhenAll(ProbeFamily(Adapter.HasIpv4,false,providers),ProbeFamily(Adapter.HasIpv6,true,providers));
        }

        Task<DnsProbeResult[]> ProbeFamily(bool supported,bool ipv6,PublicDnsProvider[] providers) {
            return supported?DnsProbes.Run(Routes,providers,ipv6,CancellationToken.None):Task.FromResult(new DnsProbeResult[0]);
        }

        internal void Verify(string network,string snapshot) {
            if(Network!=network || Snapshot!=snapshot)
                throw new InvalidOperationException("Параметры выбранного адаптера или маршрут изменились. Повторите подбор DNS.");
        }
    }

    async Task FindAndApplyDns() {
        var adapter=SelectedDnsAdapter();
        if(!CanChangeDns||adapter==null||adapter.ReadError!=null)return;
        dnsWorking=true;
        dnsMessage="Сравниваем публичные DNS по ответам для выбранных сервисов…";
        NotifyDnsPage();
        PublicDnsProvider selected=null;
        DnsSelection original=null;
        try {
            original=await Task.Run(()=>new DnsSelection(adapter.Id));
            original.Verify(original.Network,DnsSnapshot(adapter));
            var results=await original.Probe(DnsProbes.Providers);
            var v4=results[0];
            var v6=results[1];
            var usable=(original.Adapter.HasIpv4?v4:v6).FirstOrDefault(row=>FullDnsCoverage(row)&&
                (!original.Adapter.HasIpv4||!original.Adapter.HasIpv6||v6.Any(other=>other.Provider.Id==row.Provider.Id&&FullDnsCoverage(other))));
            string comparison=string.Join(" · ",new[]{FormatDnsResults(v4,"IPv4"),FormatDnsResults(v6,"IPv6")}.Where(value=>value.Length>0));
            if(usable==null){
                dnsMessage=v4.Concat(v6).All(row=>row.RouteUnavailable)
                    ?"Проверка на этом адаптере недоступна."
                    :"Полный результат не подтверждён ни у одного DNS. Параметры адаптера сохранены.";
                if(comparison.Length>0)dnsMessage+=" "+comparison;
                return;
            }
            var current=await Task.Run(()=>new DnsSelection(adapter.Id));
            current.Verify(original.Network,original.Snapshot);
            selected=usable.Provider;
        } catch(Exception error){DnsFailure(error);}
        finally {dnsWorking=false;NotifyDnsPage();}
        if(selected==null||adapter.Id!=dnsAdapterId)return;
        proposal=selected;proposalNetwork=original.Network;proposalSnapshot=original.Snapshot;
        dnsMessage=null;NotifyDnsPage();
    }
    async Task ConfirmDns(){
        var adapter=SelectedDnsAdapter();var selected=proposal;var fingerprint=proposalNetwork;
        if(!CanChangeDns||selected==null||adapter==null||adapter.ReadError!=null||DnsSnapshot(adapter)!=proposalSnapshot)return;
        try {
            if(!EnsureAdministrator("dns-apply:"+adapter.Id.ToString("N")+":"+selected.Id+":"+fingerprint+":"+proposalSnapshot)){
                dnsMessage="Для применения DNS нужно подтвердить запрос прав Windows.";
                NotifyDnsPage();
                return;
            }
            proposal=null;
            await ApplyDns(adapter.Id,selected,fingerprint,proposalSnapshot);
        } catch(Exception error){DnsFailure(error);}
    }

    static bool FullDnsCoverage(DnsProbeResult result) {
        return !result.RouteUnavailable&&result.Total>0&&result.UdpResolved==result.Total&&
            result.SecondaryResolved==result.Total&&result.Resolved==result.Total;
    }

    static string FormatDnsResults(DnsProbeResult[] results,string family) {
        if(results.Length==0)return "";
        if(results.All(result=>result.RouteUnavailable))return family+" · Проверка на этом адаптере недоступна";
        return family+" · "+string.Join(", ",results.Select(result=>result.Provider.Name+" "+
            (result.RouteUnavailable?"привязка недоступна":result.UdpResolved+"/"+result.Total+" DNS, "+
                result.Resolved+"/"+result.Total+" "+DnsProbes.EncryptedProtocol+
                (result.UdpResolved>0&&result.UdpMedianMilliseconds>=0?" ("+result.UdpMedianMilliseconds+" мс)":""))));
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
        dnsAccess=null;lookupNote=null;
        dnsMessage="Применяем "+provider.Name+" и проверяем ответы на выбранном адаптере…";
        NotifyDnsPage();
        try {
            await Task.Run(()=>{
                var before=new DnsSelection(id);
                before.Verify(fingerprint,snapshot);
                DnsSystem.Apply(core.Home,id,before.Adapter.HasIpv4?provider.IPv4:null,before.Adapter.HasIpv6?provider.IPv6:null,
                    ()=>new DnsSelection(id).Verify(fingerprint,snapshot),
                    ()=>VerifyAppliedDns(id,before,provider),ConfirmLegacyDns);
            });
            core.Log("DNS изменён: "+provider.Name+".");
            dnsMessage="Подтверждён "+provider.Name+" на выбранном адаптере."+
                (DnsSystem.HasBackup(core.Home,id)?" Можно восстановить прежние параметры.":"");
            try {
                dnsAccess=await DnsAccessCheck.Check(CancellationToken.None);
                lookupNote="Проверка сервисов завершена.";
            } catch(Exception error){
                lookupNote="Не удалось проверить сервисы после настройки DNS. "+error.GetBaseException().Message;
                core.Log("[Ошибка] "+lookupNote);
            }
        } catch(Exception error){DnsFailure(error);}
        finally {busy=false;dnsWorking=false;NotifyDnsPage();Refresh();LoadDnsAdapters();}
    }

    static void VerifyAppliedDns(Guid id,DnsSelection before,PublicDnsProvider provider) {
        var after=new DnsSelection(id);
        if(after.Routes.Signature!=before.Routes.Signature ||
            after.Adapter.Ipv4Index!=before.Adapter.Ipv4Index || after.Adapter.Ipv6Index!=before.Adapter.Ipv6Index)
            throw new InvalidOperationException("Маршрут выбранного адаптера изменился во время применения DNS.");
        var measured=after.Probe(new[]{provider}).GetAwaiter().GetResult();
        for(int i=0;i<measured.Length;i++) {
            if(measured[i].Length>0 && !FullDnsCoverage(measured[i][0]))
                throw new InvalidOperationException("Не удалось подтвердить ответы новых DNS через выбранный адаптер по "+
                    (i==0?"IPv4":"IPv6")+".");
        }
        new DnsSelection(id).Verify(after.Network,after.Snapshot);
    }

    bool ConfirmLegacyDns(string addresses) {
        return w.Dispatcher.Invoke(()=>MessageBox.Show(w,
            "Перенести прежнюю копию DNS из профиля "+Environment.UserName+
            " в общее хранилище для восстановления на этом компьютере?\n\n"+addresses,
            "Резервная копия DNS",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes);
    }

    async Task RestoreDns() {
        var adapter=SelectedDnsAdapter();
        if(!CanChangeDns||adapter==null||adapter.ReadError!=null)return;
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
        dnsAccess=null;lookupNote=null;
        dnsMessage="Восстанавливаем прежние параметры DNS…";
        NotifyDnsPage();
        try {
            await Task.Run(()=>DnsSystem.Restore(core.Home,id,ConfirmLegacyDns));
            dnsMessage="Прежние параметры DNS восстановлены.";
            core.Log("Восстановлены прежние параметры DNS.");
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




