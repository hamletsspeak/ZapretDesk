using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

partial class Program {
    ManagedStrategy runningStrategy;
    string managedMessage;

    static string ReadResume(string[] args) {
        if(args.Length!=2||args[0]!="--continue"||args[1].Length>1024)return null;
        return args[1];
    }

    bool EnsureAdministrator(string action) {
        if(StrategyTrials.IsElevated())return true;
        string exe=Process.GetCurrentProcess().MainModule.FileName;
        try {
            var start=new ProcessStartInfo(exe,"--continue "+action) {UseShellExecute=true,Verb="runas"};
            using(var process=Process.Start(start)) {
                if(process==null)return false;
            }
            w.Close();
        } catch(Win32Exception error) {
            if(error.NativeErrorCode!=1223)throw;
            managedMessage="Запрос прав администратора отменён.";
            if(action=="start"||action=="stop"||action=="restart"||action.StartsWith("service-")){
                ShowFailure(managedMessage);serviceError=managedMessage;if(page==4)Navigate(4);
            }
            Set("Detail",managedMessage);
        }
        return false;
    }

    static string EncodeProfile(string file) {
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(file));
    }

    async Task ResumeAction(string action) {
        if(string.IsNullOrEmpty(action))return;
        try {
            if(action.StartsWith("dns-",StringComparison.Ordinal)){
                Navigate(9);
                await ResumeDns(action);
                return;
            }
            if(action=="connect") {await AutoConnect();return;}
            if(action=="start"||action=="stop"||action=="restart"||action=="toggle") {
                Navigate(4);
                await ManageService(action,Find<Button>("Switch"));
                return;
            }
            if(action=="service-auto"||action=="service-manual") {
                Navigate(4);
                await ChangeServiceStartup(action=="service-auto");
                return;
            }
            Navigate(1);
            if(action.StartsWith("launch:",StringComparison.Ordinal)){chosen=Encoding.UTF8.GetString(Convert.FromBase64String(action.Substring(7)));await LaunchManaged();return;}
            if(action=="launch") {await LaunchManaged();return;}
            string[] candidates=CatalogProfiles();
            if(action.StartsWith("one:",StringComparison.Ordinal)){
                string name=Encoding.UTF8.GetString(Convert.FromBase64String(action.Substring(4)));
                candidates=candidates.Where(file=>string.Equals(file,name,StringComparison.OrdinalIgnoreCase)).ToArray();
                chosen=candidates.FirstOrDefault();NotifyTrial();
            } else if(action!="all"&&action!="pick")return;
            await TestStrategies(candidates,action=="pick",false,action=="all"||action=="pick");
        } catch(Exception error){DisplayAutomationError(error);}
    }

    string[] CatalogProfiles() {
        string folder=core.Settings.Folder;
        return Directory.Exists(folder)
            ?Directory.GetFiles(folder,"general*.bat").Select(Path.GetFileName).OrderBy(value=>value,StringComparer.OrdinalIgnoreCase).ToArray()
            :new string[0];
    }

    void DisplayAutomationError(Exception error) {
        managedMessage=error.GetBaseException().Message;
        core.Log("[Ошибка] "+managedMessage);
        Set("Detail",managedMessage);
        MessageBox.Show(w,managedMessage,"Zapret Desk",MessageBoxButton.OK,MessageBoxImage.Warning);
    }

    async Task AutoConnect() {
        if(busy||trialCancellation!=null)return;
        if(runningStrategy!=null) {
            var previous=runningStrategy;
            runningStrategy=null;
            Watch(null);
            previous.Dispose();
            managedMessage="Профиль Zapret Desk остановлен.";
            core.Log(managedMessage);
            Refresh();
            return;
        }

        Tuple<string[],NetworkContext> state;
        StrategyResult baseline=null;
        busy=true;
        try {
            state=await Task.Run(()=>Tuple.Create(StrategyTrials.Detect(),NetworkContext.Read()));
            var hold=NetworkHold(state.Item2);
            if(state.Item1.Length==0 && hold==null) {
                managedMessage="Проверяем, нужен ли обход…";
                Set("Detail",managedMessage);
                baseline=await StrategyTrials.Survey(null,core.Sites,CancellationToken.None);
                await Task.Run(()=>VerifySameNetwork(state.Item2));
            }
        } finally {busy=false;}
        if(state.Item1.Length>0) {
            managedMessage="Обход уже работает. Проверяем доступность сайтов.";
            Refresh();
            await CheckSites();
            return;
        }
        var reason=NetworkHold(state.Item2);
        if(reason!=null) {
            managedMessage=reason;
            Refresh();
            if(!state.Item2.Offline)await CheckSites();
            return;
        }
        if(StrategyQuality.IsFullyStable(baseline)) {
            managedMessage="Все проверяемые сайты доступны без запуска профиля.";
            core.Log(managedMessage);
            Refresh();
            await CheckSites();
            return;
        }
        managedMessage=null;
        if(!EnsureAdministrator("connect"))return;
        if(syncing)await WaitForLibrary();
        if(!w.IsLoaded)return;
        if(CatalogProfiles().Length==0)await SyncFlowseal();
        string[] candidates=CatalogProfiles();
        if(candidates.Length==0)throw new InvalidOperationException("Стратегии не загружены. "+syncStatus);
        Navigate(1);
        await TestStrategies(candidates,true,true);
    }

    async Task WaitForLibrary() {
        while(syncing && w.IsLoaded)await Task.Delay(150);
    }

    async Task LaunchManaged() {
        if(busy||syncing||trialCancellation!=null)return;
        string file=chosen??Path.GetFileName(core.ResolveStrategy());
        if(!CatalogProfiles().Contains(file))throw new InvalidOperationException("Стратегия больше не доступна.");
        if(!EnsureAdministrator("launch:"+EncodeProfile(file)))return;
        busy=true;
        var previous=runningStrategy;
        Exception failure=null;
        try {
            bool same=previous!=null && previous.IsRunning &&
                string.Equals(previous.Folder,core.Settings.Folder,StringComparison.OrdinalIgnoreCase) &&
                string.Equals(previous.File,file,StringComparison.OrdinalIgnoreCase);
            if(!same) {
                if(previous!=null) {
                    runningStrategy=null;
                    previous.Dispose();
                    await Task.Delay(650);
                }
                runningStrategy=await StartManaged(core.Settings.Folder,file,CancellationToken.None);
                Watch(null);
                managedMessage=null;
                core.Log("Zapret Desk запустил "+file);
            }
            UpdateOptions(()=>core.Settings.Strategy=file,()=>{});
            Navigate(0);
            await CheckSites();
        } catch(Exception error) {failure=error;}
        try {
            if(failure!=null && previous!=null && runningStrategy==null)await RestoreManaged(previous);
        } finally {busy=false;Refresh();}
        if(failure!=null)throw failure;
    }

    Task<ManagedStrategy> StartManaged(string folder,string file,CancellationToken cancel) {
        string service=core.Settings.Service;
        return Task.Run(()=>ManagedStrategy.Start(core.Home,folder,file,service,cancel));
    }

    async Task RestoreManaged(ManagedStrategy previous) {
        try {
            runningStrategy=await StartManaged(previous.Folder,previous.File,CancellationToken.None);
            core.Log("Восстановлен профиль "+previous.File);
        } catch(Exception error) {
            var message="Восстановить профиль "+previous.File+" не удалось. "+error.GetBaseException().Message;
            core.Log("[Ошибка] "+message);
            MessageBox.Show(w,message,"Zapret Desk",MessageBoxButton.OK,MessageBoxImage.Warning);
        }
    }

    async Task ChangeServiceStartup(bool automatic) {
        if(busy||trialCancellation!=null)return;
        string command=automatic?"service-auto":"service-manual";
        if(!EnsureAdministrator(command))return;
        busy=true;
        try {
            await ServiceAutomation.SetAutomatic(core.Settings.Service,automatic);
            core.Log("Тип запуска службы: "+ServiceAutomation.ReadStartup(core.Settings.Service));
        } finally {busy=false;if(page==4)Navigate(4);Refresh();}
    }
}

sealed class ManagedStrategy : IDisposable {
    public readonly string File,Folder;
    readonly string scratch;
    readonly TrialJob job;

    ManagedStrategy(string file,string folder,string scratch,TrialJob job) {
        File=file;Folder=folder;this.scratch=scratch;this.job=job;
    }

    public bool IsRunning {get{return StrategyTrials.Running(job);}}

    internal static async Task<ManagedStrategy> Start(string home,string folder,string file,string service,CancellationToken cancel) {
        string directory=Path.Combine(home,"managed-"+Guid.NewGuid().ToString("N"));
        TrialJob job=null;
        try {
            StrategyTrials.RequireClear(service);
            StrategyTrials.CopyFiles(folder,directory,cancel);
            StrategyTrials.WriteRunner(directory,file);
            cancel.ThrowIfCancellationRequested();
            StrategyTrials.RequireClear(service);
            job=new TrialJob(directory);
            await StrategyTrials.WaitForEngine(job,cancel).ConfigureAwait(false);
            StrategyTrials.RequireClear(service,job);
            return new ManagedStrategy(file,folder,directory,job);
        } catch {
            if(job!=null)job.Dispose();
            StrategyTrials.RemoveScratch(directory);
            throw;
        }
    }

    public void Dispose() {
        job.Dispose();
        StrategyTrials.RemoveScratch(scratch);
    }
}













