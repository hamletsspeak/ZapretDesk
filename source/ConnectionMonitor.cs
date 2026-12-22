using System;

using System.Linq;
using System.Threading;
using System.Threading.Tasks;

partial class Program {
    NetworkContext displayedNetwork;
    DateTime nextNetworkRead;
    bool readingNetwork,probingConnection;
    StrategyResult watchReference;
    int reducedChecks;
    DateTime nextWatch, nextRecovery;

    async void ReadNetworkStatus() {
        if(readingNetwork||DateTime.UtcNow<nextNetworkRead)return;
        readingNetwork=true;
        try {
            displayedNetwork=await Task.Run(()=>NetworkContext.Read());
            string label=displayedNetwork.Offline?"Сеть недоступна":
                displayedNetwork.VpnActive?"VPN / TUN активен":
                displayedNetwork.ProxyActive?"Настроен прокси":
                displayedNetwork.TunnelPossible?"Возможен VPN / TUN":"Сетевой маршрут найден";
            Set("NetworkBadge",label);
            var view=Find<System.Windows.Controls.TextBlock>("NetworkBadge");
            view.ToolTip=string.Join("\n",displayedNetwork.Report);
            view.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty,
                displayedNetwork.VpnActive||displayedNetwork.ProxyActive||displayedNetwork.Offline?"Warn":"Muted");
        } catch(Exception error) {Set("NetworkBadge","Состояние сети неизвестно");core.Log("[Ошибка] "+error.GetBaseException().Message);}
        finally {readingNetwork=false;nextNetworkRead=DateTime.UtcNow.AddSeconds(12);}
    }

    async void MaintainConnection() {
        var engine=runningStrategy;
        if(watchReference==null||engine==null||probingConnection||busy||syncing||trialCancellation!=null||
            DateTime.UtcNow<nextWatch)return;
        probingConnection=true;
        nextWatch=DateTime.UtcNow.AddSeconds(45);
        try {
            var network=await Task.Run(()=>NetworkContext.Read());
            if(engine!=runningStrategy||NetworkHold(network)!=null)return;
            bool lost=!engine.IsRunning;
            if(!lost) {
                var checkedSites=await StrategyTrials.Survey(engine.File,core.Sites,CancellationToken.None);
                if(engine!=runningStrategy)return;
                bool reduced=Enumerable.Range(0,checkedSites.Sites).Any(i=>watchReference.SuccessfulBySite[i]==watchReference.Attempts &&
                    checkedSites.SuccessfulBySite[i]==0);
                reducedChecks=reduced?reducedChecks+1:0;
            }
            if(engine!=runningStrategy||busy||syncing||trialCancellation!=null||DateTime.UtcNow<nextRecovery||
                (!lost&&reducedChecks<2))return;

            reducedChecks=0;
            nextRecovery=DateTime.UtcNow.AddMinutes(10);
            managedMessage=lost?"Движок завершился. Перепроверяем профили…":"Доступность ухудшилась. Перепроверяем профили…";
            core.Log(managedMessage);
            ShowConnectionDetail(managedMessage);
            await TestStrategies(CatalogProfiles(),true,true);
        } catch(Exception error){core.Log("[Ошибка] Автовосстановление: "+error.GetBaseException().Message);}
        finally {probingConnection=false;}
    }

    void Watch(StrategyResult verified) {
        watchReference=verified;
        reducedChecks=0;
        nextWatch=DateTime.UtcNow.AddSeconds(45);
    }
}

