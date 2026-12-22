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
            ExitDesk();
        } catch(Win32Exception error) {
            if(error.NativeErrorCode!=1223)throw;
            managedMessage="Запрос прав администратора отменён.";
            if(action.StartsWith("service:",StringComparison.Ordinal)){
                ShowFailure(managedMessage);serviceError=managedMessage;if(page==4)Navigate(4);
            }
            ShowConnectionDetail(managedMessage);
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
            if(action.StartsWith("service:",StringComparison.Ordinal)) {
                var parts=action.Split(':');
                if(parts.Length!=3 || !StrategyTrials.IsElevated())
                    throw new InvalidOperationException("Не удалось подтвердить команду службы.");
                Navigate(4);
                switch(parts[1]){
                    case "start":case "stop":case "restart":
                        await ManageService(parts[1],Find<Button>("Switch"),parts[2]);break;
                    case "service-auto":case "service-manual":
                        await ChangeServiceStartup(parts[1]=="service-auto",parts[2]);break;
                    default:throw new InvalidOperationException("Неизвестная команда службы.");
                }
                return;
            }
            string trialTarget=null;
            if(action.StartsWith("trial:",StringComparison.Ordinal)){
                var parts=action.Split(new[]{':'},3);
                if(parts.Length!=3||!StrategyTrials.IsElevated())return;
                trialTarget=parts[1];
                action=parts[2];
                if(action!="all"&&action!="pick"&&!action.StartsWith("one:",StringComparison.Ordinal))return;
            } else if(action!="launch"&&!action.StartsWith("launch:",StringComparison.Ordinal))return;
            if(CatalogProfiles().Length==0)await SyncFlowseal();
            Navigate(1);
            if(action.StartsWith("launch:",StringComparison.Ordinal)){chosen=Encoding.UTF8.GetString(Convert.FromBase64String(action.Substring(7)));await LaunchManaged();return;}
            if(action=="launch") {await LaunchManaged();return;}
            string[] candidates=CatalogProfiles();
            if(action.StartsWith("one:",StringComparison.Ordinal)){
                string name=Encoding.UTF8.GetString(Convert.FromBase64String(action.Substring(4)));
                candidates=candidates.Where(file=>string.Equals(file,name,StringComparison.OrdinalIgnoreCase)).ToArray();
                chosen=candidates.FirstOrDefault();NotifyTrial();
            } else if(action!="all"&&action!="pick")return;
            await TestStrategies(candidates,action=="pick",false,action=="all"||action=="pick",trialTarget);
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
        ShowConnectionDetail(managedMessage);
        MessageBox.Show(w,managedMessage,"Zapret Desk",MessageBoxButton.OK,MessageBoxImage.Warning);
    }

    async Task AutoConnect() {
        if(busy||trialCancellation!=null)return;
        if(runningStrategy!=null) {
            var previous=runningStrategy;
            bool alive=previous.IsRunning;
            runningStrategy=null;
            Watch(null);
            previous.Dispose();
            if(alive){
                managedMessage="Профиль Zapret Desk остановлен.";
                core.Log(managedMessage);
                Refresh();
                return;
            }
        }

        Tuple<string[],NetworkContext> state;
        StrategyResult baseline=null;
        busy=true;
        Find<Button>("AutoConnectButton").IsEnabled=false;
        try {
            string serviceName=core.Settings.Service;
            state=await Task.Run(()=>{
                var detected=StrategyTrials.Detect();
                if(detected.Length==0 && ConnectionSnapshot.Read(serviceName,null).EngineRunning)
                    detected=new[]{"WinWS"};
                return Tuple.Create(detected,NetworkContext.Read());
            });
            var hold=NetworkHold(state.Item2);
            if(state.Item1.Length==0 && hold==null) {
                managedMessage="Проверяем, нужен ли обход…";
                ShowConnectionDetail(managedMessage);
                baseline=await StrategyTrials.Survey(null,core.Sites,CancellationToken.None);
                await Task.Run(()=>VerifySameNetwork(state.Item2));
            }
        } finally {busy=false;Refresh();}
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
            engineFailed=false;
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
        if(!CatalogProfiles().Contains(file,StringComparer.OrdinalIgnoreCase))throw new InvalidOperationException("Стратегия больше не доступна.");
        if(!EnsureAdministrator("launch:"+EncodeProfile(file)))return;
        busy=true;
        var previous=runningStrategy;
        var oldReference=watchReference;
        bool restore=previous!=null && previous.IsRunning;
        Exception failure=null;
        try {
            if(previous!=null) {
                runningStrategy=null;
                Watch(null);
                await previous.StopAndWait();
            }
            // An explicit launch must pick up list and filter edits even for the same file.
            runningStrategy=await StartManaged(core.Settings.Folder,file,CancellationToken.None);
            Watch(null);
            managedMessage=null;
            core.Log("Zapret Desk запустил "+file);
            UpdateOptions(()=>core.Settings.Strategy=file,()=>{});
            Navigate(0);
            await CheckSites();
        } catch(Exception error) {failure=error;}
        try {
            if(failure!=null && restore && runningStrategy==null)await RestoreManaged(previous,oldReference);
        } finally {
            if(previous!=null)previous.Dispose();
            busy=false;Refresh();
        }
        if(failure!=null)throw failure;
    }

    Task<ManagedStrategy> StartManaged(string folder,string file,CancellationToken cancel) {
        string service=core.Settings.Service;
        string release=core.Settings.Release;
        return Task.Run(()=>ManagedStrategy.Start(core.Home,folder,release,file,service,cancel));
    }

    async Task RestoreManaged(ManagedStrategy previous,StrategyResult reference) {
        try {
            string service=core.Settings.Service;
            runningStrategy=await Task.Run(()=>previous.Restart(service));
            Watch(reference);
            core.Log("Восстановлен профиль "+previous.File);
        } catch(Exception error) {
            var message="Восстановить профиль "+previous.File+" не удалось. "+error.GetBaseException().Message;
            core.Log("[Ошибка] "+message);
            MessageBox.Show(w,message,"Zapret Desk",MessageBoxButton.OK,MessageBoxImage.Warning);
        }
    }

    async Task ChangeServiceStartup(bool automatic,string expected=null) {
        if(busy||trialCancellation!=null)return;
        string command=automatic?"service-auto":"service-manual";
        string name=core.Settings.Service;
        if(expected==null){
            var service=connectionState==null?null:connectionState.Service;
            if(service==null||service.Name!=name||!service.CanChangeStartup)
                throw new InvalidOperationException("Дождитесь проверки службы Windows.");
            expected=ServiceAutomation.Target(name,service.Command);
            if(!EnsureAdministrator("service:"+command+":"+expected))return;
        }
        busy=true;
        try {
            await ServiceAutomation.SetAutomatic(name,automatic,expected);
            core.Log("Тип запуска службы: "+ServiceAutomation.ReadStartup(name));
        } finally {busy=false;if(page==4)Navigate(4);Refresh();}
    }
}

sealed class ManagedStrategy : IDisposable {
    public readonly string File,Version;
    string scratch;
    readonly TrialJob job;

    ManagedStrategy(string file,string version,string scratch,TrialJob job) {
        File=file;Version=version;this.scratch=scratch;this.job=job;
    }

    public bool IsRunning {get{return StrategyTrials.Running(job);}}
    internal bool Owns(Process process) {return process.Id==job.ProcessId&&job.Contains(process);}
    internal Task StopAndWait() {return Task.Run(()=>job.StopAndWait());}

    internal static async Task<ManagedStrategy> Start(string home,string folder,string version,string file,string service,CancellationToken cancel) {
        StrategyTrials.RequireClear(service);
        var package=await ProtectedFlowseal.Get(version,cancel).ConfigureAwait(false);
        string directory=ProtectedFlowseal.CreateStage("managed");
        try {
            WinwsProfile.PrepareSettings(package,home,folder,directory);
            return await Launch(package,directory,file,service,cancel).ConfigureAwait(false);
        } catch {
            ProtectedFlowseal.RemoveStage(directory);
            throw;
        }
    }

    internal async Task<ManagedStrategy> Restart(string service) {
        var package=await ProtectedFlowseal.Get(Version,CancellationToken.None).ConfigureAwait(false);
        ProtectedFlowseal.VerifyDirectory(scratch);
        var restored=await Launch(package,scratch,File,service,CancellationToken.None).ConfigureAwait(false);
        scratch=null; // Ownership of the original settings moves to the restored process.
        return restored;
    }

    static async Task<ManagedStrategy> Launch(ProtectedFlowseal package,string directory,string file,string service,CancellationToken cancel) {
        var profile=WinwsProfile.Load(package,directory,file);
        cancel.ThrowIfCancellationRequested();
        StrategyTrials.RequireClear(service);
        var job=new TrialJob(profile.WorkingDirectory,profile.Executable,profile.Arguments,engine:true);
        try {
            await StrategyTrials.WaitForEngine(job,cancel).ConfigureAwait(false);
            StrategyTrials.RequireClear(service,job);
            return new ManagedStrategy(file,package.Version,directory,job);
        } catch {
            using(job)job.StopAndWait();
            throw;
        }
    }

    public void Dispose() {
        job.Dispose();
        if(scratch!=null)ProtectedFlowseal.RemoveStage(scratch);
    }
}













