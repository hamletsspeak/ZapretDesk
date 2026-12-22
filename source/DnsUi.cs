using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

partial class Program {
    DnsAdapterInfo[] dnsAdapters=new DnsAdapterInfo[0];
    Guid dnsAdapterId;
    bool dnsWorking,dnsReading;
    string dnsMessage,dnsReadError;
    DnsAccessResult[] dnsAccess;
    Action refreshDnsPage;

    bool serviceLookup;
    bool CanChangeDns {get{return !dnsWorking&&!dnsReading&&!serviceLookup&&!busy&&trialCancellation==null&&dnsReadError==null;}}
    string lookupNote;
    void DnsPage() {
        var settings=new StackPanel();var right=new StackPanel();Pair(Panel,settings,right);
        Txt(settings,"DNS сетевого адаптера",24,true);
        var label=Txt(settings,"Сетевой адаптер",16);label.Margin=new Thickness(0,20,0,8);
        var adapters=new ComboBox{MinHeight=42,Padding=new Thickness(10,6,10,6),FontSize=16};
        adapters.Style=(Style)w.Resources["DnsAdapterCombo"];
        AutomationProperties.SetLabeledBy(adapters,label);settings.Children.Add(adapters);
        Txt(settings,"Текущие DNS-серверы",16,false,"Muted").Margin=new Thickness(0,20,0,9);
        var current=new StackPanel();current.SetResourceReference(StackPanel.BackgroundProperty,"Surface");settings.Children.Add(current);
        var actions=Flow(settings);actions.Margin=new Thickness(0,24,0,14);
        var select=Btn(actions,"Подобрать DNS",true);
        var restore=Btn(actions,"Вернуть прежний DNS");
        var preview=new StackPanel();settings.Children.Add(preview);
        var operation=Txt(settings,"",15,false,"Muted");
        var tests=Box(right,"adapter","Доступность сервисов");
        Txt(tests,"Проверка по HTTPS для ИИ-сервисов, TikTok и Instagram.",16,false,"Muted").Margin=new Thickness(0,6,0,20);
        var check=Btn(tests,"Проверить сервисы");
        var progress=Txt(tests,"",15,false,"Muted");
        var list=new StackPanel();tests.Children.Add(list);
        bool updating=false;
        Button apply=null;
        refreshKit=delegate{
            var selected=SelectedDnsAdapter();
            bool ready=CanChangeDns&&selected!=null&&selected.ReadError==null;
            select.IsEnabled=ready&&(selected.HasIpv4||selected.HasIpv6);
            restore.IsEnabled=ready&&DnsSystem.HasBackup(core.Home,selected.Id);
            if(apply!=null)apply.IsEnabled=ready;
        };

        refreshDnsPage=()=>{
            var selected=SelectedDnsAdapter();
            if(!ReferenceEquals(adapters.ItemsSource,dnsAdapters)||adapters.SelectedItem!=selected){
                updating=true;
                adapters.ItemsSource=dnsAdapters;
                adapters.SelectedItem=selected;
                updating=false;
            }
            adapters.ToolTip=selected==null?null:selected.Name;
            adapters.IsEnabled=!dnsWorking&&!dnsReading&&dnsAdapters.Length>0;
            check.IsEnabled=!dnsWorking&&!serviceLookup;
            progress.Text=lookupNote??"";
            check.Content=serviceLookup?"Проверяем…":"Проверить сервисы";
            current.Children.Clear();
            if(selected!=null&&selected.ReadError!=null)Txt(current,"Ошибка чтения DNS · "+selected.ReadError,16,false,"Warn");
            else if(dnsReading||selected==null||dnsReadError!=null)
                Txt(current,dnsReading?"Читаем параметры Windows…":dnsReadError??"Нет доступных адаптеров");
            else{
                foreach(var address in selected.CurrentDns)Address(current,address);
                foreach(bool six in new[]{false,true})if(!selected.CurrentDns.Any(a=>a.Contains(":")==six))
                    Txt(current,(six?"  IPv6":"  IPv4")+"        Не назначено",16,false,"Muted").Margin=new Thickness(0,9,0,9);
            }
            preview.Children.Clear();
            apply=null;
            if(proposal!=null&&(selected==null||selected.ReadError!=null||DnsSnapshot(selected)!=proposalSnapshot)){
                proposal=null;
                dnsMessage="Параметры адаптера изменились. Повторите подбор DNS.";
            }
            actions.Visibility=proposal==null?Visibility.Visible:Visibility.Collapsed;
            if(proposal!=null){
                Txt(preview,"Предлагается для "+selected.Name+" · "+proposal.Name,18,true).Margin=new Thickness(0,12,0,6);
                foreach(bool six in new[]{false,true}){
                    var addresses=six?proposal.IPv6:proposal.IPv4;
                    Txt(preview,(six?"IPv6    ":"IPv4    ")+((six?selected.HasIpv6:selected.HasIpv4)?string.Join("   ·   ",addresses):"Без изменений"),16);
                }
                var confirm=Flow(preview);confirm.Margin=new Thickness(0,12,0,10);
                apply=Btn(confirm,"Применить DNS",true);
                apply.Click+=async delegate{await ConfirmDns();};
                Btn(confirm,"Отмена").Click+=delegate{proposal=null;dnsMessage="Изменения отменены.";NotifyDnsPage();};
            }
            refreshKit();
            operation.Text=dnsMessage??"Изменения применяются только после подтверждения. Исходные параметры можно восстановить.";
            list.Children.Clear();
            if(dnsAccess!=null){
                DnsResultRow(list,"Сервис","Системный DNS","HTTPS",true);
                foreach(var result in dnsAccess)DnsResultRow(list,result.Name,result.Dns,result.Https,false);
            }
        };
        adapters.SelectionChanged+=(sender,args)=>{
            if(updating)return;
            var selected=adapters.SelectedItem as DnsAdapterInfo;
            if(selected==null)return;
            proposal=null;dnsAdapterId=selected.Id;
            dnsMessage=null;
            NotifyDnsPage();
        };
        select.Click+=async (sender,args)=>await FindAndApplyDns();
        restore.Click+=async (sender,args)=>await RestoreDns();
        check.Click+=async (sender,args)=>await CheckDnsServices();
        NotifyDnsPage();
        if(!dnsWorking)LoadDnsAdapters();
    }

    void DnsResultRow(StackPanel parent,string service,string resolution,string https,bool header) {
        var line=new Grid();
        string[] labels={service,resolution,https};
        for(int i=0;i<labels.Length;i++){
            line.ColumnDefinitions.Add(new ColumnDefinition());
            var cell=Caption(labels[i],14,header||i==0);
            cell.Margin=new Thickness(9,0,9,0);
            Grid.SetColumn(cell,i);
            line.Children.Add(cell);
        }
        var border=new Border{Child=line,Padding=new Thickness(0,5,0,5),
            BorderThickness=new Thickness(0,0,0,1)};
        border.SetResourceReference(Border.BorderBrushProperty,"Edge");
        if(header)border.SetResourceReference(Border.BackgroundProperty,"Inset");
        parent.Children.Add(border);
    }
    DnsAdapterInfo SelectedDnsAdapter() {
        return dnsAdapters.FirstOrDefault(adapter=>adapter.Id==dnsAdapterId);
    }

    void NotifyDnsPage() {
        if(page==9&&refreshDnsPage!=null)refreshDnsPage();
    }

    async void LoadDnsAdapters() {
        if(dnsReading)return;
        dnsReading=true;
        NotifyDnsPage();
        try {await ReadDnsAdapters();dnsReadError=null;}
        catch(Exception error){dnsReadError="Ошибка чтения DNS · "+error.GetBaseException().Message;proposal=null;DnsFailure(error);}
        finally {dnsReading=false;NotifyDnsPage();}
    }

    async Task ReadDnsAdapters() {
        dnsAdapters=await Task.Run(()=>DnsSystem.ListAdapters().Where(adapter=>
            adapter.ReadError!=null||adapter.HasIpv4||adapter.HasIpv6||DnsSystem.HasBackup(core.Home,adapter.Id)).ToArray());
        if(!dnsAdapters.Any(adapter=>adapter.Id==dnsAdapterId)){
            var active=dnsAdapters.FirstOrDefault(adapter=>adapter.DefaultRoute)??dnsAdapters.FirstOrDefault();
            dnsAdapterId=active==null?Guid.Empty:active.Id;
        }
    }

    void DnsFailure(Exception error) {
        dnsMessage=error.Message;
        core.Log("[Ошибка] DNS: "+dnsMessage);
        NotifyDnsPage();
    }

    async Task CheckDnsServices() {
        if(dnsWorking||serviceLookup)return;
        serviceLookup=true;dnsAccess=null;
        lookupNote="Проверяем системный DNS и ответы сайтов…";
        NotifyDnsPage();
        try {
            dnsAccess=await DnsAccessCheck.Check(CancellationToken.None);
            lookupNote="Проверка сервисов завершена.";
        } catch(Exception error){lookupNote=error.GetBaseException().Message;}
        finally {serviceLookup=false;NotifyDnsPage();}
    }
}








