using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

partial class Program {
    readonly Dictionary<string,StrategyResult> trialResults=new Dictionary<string,StrategyResult>(StringComparer.OrdinalIgnoreCase);
    CancellationTokenSource trialCancellation;
    string trialFolder,trialStatus;
    string[] observedBypass=new string[0];
    Action refreshTrialPanel;
    readonly List<string> trialJournal = new List<string>();
    bool fullTrialActive;
    int trialTotal, trialCompleted, trialJournalRevision;
    enum CatalogOrder { Name, ReverseName, Results }
    CatalogOrder catalogOrder;

    void RecordTrial(string message) {
        trialStatus = message;
        if(fullTrialActive)
            trialJournal.Add(DateTime.Now.ToString("HH:mm:ss") + "   " + message);
        NotifyTrial();
    }

    string[] OrderCatalogByResult(string[] files) {
        var measured = files.Where(trialResults.ContainsKey).Select(file => trialResults[file]).ToArray();
        return StrategyQuality.OrderByMeasurements(measured.Where(StrategyQuality.IsUsable))
            .Select(result => result.File)
            .Concat(files.Where(file => trialResults.ContainsKey(file) && !StrategyQuality.IsUsable(trialResults[file])))
            .Concat(files.Where(file => !trialResults.ContainsKey(file))).ToArray();
    }

    Task TestStrategies(string[] candidates,bool applyBest) {
        return TestStrategies(candidates,applyBest,false);
    }

    async Task TestStrategies(string[] candidates,bool applyBest,bool connect,bool showJournal=false,string trialTarget=null) {
        if(trialCancellation!=null||busy||syncing)return;
        if(candidates.Length==0){trialStatus="В каталоге нет подходящих профилей.";NotifyTrial();return;}
        string action=connect?"connect":applyBest?"pick":!showJournal&&candidates.Length==1?"one:"+EncodeProfile(candidates[0]):"all";
        if(!connect) {
            if(trialTarget==null)trialTarget=ServiceAutomation.PauseTarget(connectionState);
            action="trial:"+trialTarget+":"+action;
        }

        if(showJournal){
            trialJournal.Clear();
            trialJournalRevision++;
            fullTrialActive = true;
            trialTotal = candidates.Length;
            trialCompleted = 0;
        }
        NetworkContext network = null;
        busy=true;
        RecordTrial("Проверяем параметры сети…");
        try {network=await Task.Run(()=>NetworkContext.Read());}
        catch(Exception error) {
            trialStatus="Не удалось проверить параметры сети. "+error.GetBaseException().Message;
            core.Log("[Ошибка] "+trialStatus);
        } finally {busy=false;}
        if(network==null){
            RecordTrial(trialStatus);
            fullTrialActive=false;
            return;
        }
        string hold=NetworkHold(network);
        if(hold!=null){
            RecordTrial(hold);
            fullTrialActive=false;
            Refresh();
            return;
        }
        if(!ContinueTrialAsAdministrator(action))return;

        var source=new CancellationTokenSource();
        trialCancellation=source;
        var previous=runningStrategy;
        var oldReference=watchReference;
        bool restore=previous!=null && previous.IsRunning;
        string folder=core.Settings.Folder,version=core.Settings.Release,service=core.Settings.Service;
        if(!string.Equals(folder,trialFolder,StringComparison.OrdinalIgnoreCase))trialResults.Clear();
        trialFolder=folder;
        if(showJournal){
            foreach(string file in candidates)trialResults.Remove(file);
        }
        RecordTrial("Проверяем запущенные процессы…");
        Refresh();

        try {
            source.Token.ThrowIfCancellationRequested();
            if(previous!=null) {
                runningStrategy=null;
                Watch(null);
                await previous.StopAndWait();
                source.Token.ThrowIfCancellationRequested();
            }
            string last=core.Settings.LastWorkingStrategy;
            if(string.Equals(folder,core.Settings.LastWorkingFolder,StringComparison.OrdinalIgnoreCase) &&
                string.Equals(network.Fingerprint,core.Settings.LastWorkingNetwork,StringComparison.Ordinal) &&
                candidates.Contains(last,StringComparer.OrdinalIgnoreCase))
                candidates=candidates.OrderBy(file=>!string.Equals(file,last,StringComparison.OrdinalIgnoreCase)).ToArray();

            Action<string,int,StrategyResult,bool> progress = (file,index,result,retest) => w.Dispatcher.Invoke(new Action(() => {
                string name = Path.GetFileNameWithoutExtension(file);
                if(result==null) {
                    if(!retest)trialResults.Remove(file);
                    RecordTrial(retest ? "Перепроверяем " + name :
                        (index+1) + " / " + candidates.Length + " · Проверяем " + name);
                } else {
                    trialResults[file]=result;
                    if(showJournal&&!retest)trialCompleted=index;
                    string outcome = result.Error == null ? result.Summary : "Ошибка · " + result.Error;
                    RecordTrial(name + (retest ? " · Повторная проверка · " : " · ") + outcome);
                }
            }));
            Action<string> stages = message => w.Dispatcher.Invoke(new Action(() => RecordTrial(message)));
            var token=source.Token;
            Action verify=()=>VerifySameNetwork(network);
            StrategyEvaluation evaluation=null;
            Func<Task> runner=async ()=>{
                evaluation=await StrategyEvaluation.Compare(core.Home,folder,version,service,candidates,core.Sites,
                    progress,stages,verify,token,applyBest).ConfigureAwait(false);
            };
            await Task.Run(()=>connect?runner():ServiceAutomation.RunWithServicePaused(service,trialTarget,runner,token));
            token.ThrowIfCancellationRequested();
            var best=evaluation.Qualified.FirstOrDefault();
            if(best==null) {
                if(evaluation.KeepDirectConnection(connect)){restore=false;engineFailed=false;}
                trialStatus=StrategyQuality.IsFullyStable(evaluation.Baseline)
                    ?"Без тестового профиля все сайты доступны. Переключение не нужно."
                    :"Устойчивого улучшения не найдено. Результаты отдельных тестов видны в каталоге.";
                StrategyResult single;
                if(candidates.Length==1 && trialResults.TryGetValue(candidates[0],out single) && single.Error!=null)
                    trialStatus=single.Error;
            } else if(applyBest) {
                if(connect){
                    var verified=await StartQualified(evaluation,folder,verify,token);
                    if(verified==null)throw new InvalidOperationException("При повторном запуске улучшение не подтвердилось.");
                    if(token.IsCancellationRequested){
                        using(verified.Item1)await verified.Item1.StopAndWait();
                        token.ThrowIfCancellationRequested();
                    }
                    runningStrategy=verified.Item1;
                    best=verified.Item2;
                    Watch(best);
                }
                var old=core.Settings.Copy();
                core.Settings.Strategy=best.File;
                core.Settings.LastWorkingStrategy=best.File;
                core.Settings.LastWorkingFolder=folder;
                core.Settings.LastWorkingNetwork=network.Fingerprint;
                Exception saveError=null;
                try {core.Save();}catch(Exception error) {saveError=error;}
                if(saveError!=null) {
                    core.Settings=old;
                    if(connect && runningStrategy!=null) {
                        var rejected=runningStrategy;
                        runningStrategy=null;
                        Watch(null);
                        using(rejected)await rejected.StopAndWait();
                    }
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(saveError).Throw();
                }
                chosen=best.File;
                trialStatus=(connect?"Запущена ":"Выбрана ")+Path.GetFileNameWithoutExtension(best.File)+" · "+best.Summary;
            } else {
                trialStatus=(candidates.Length==1?"Результат: ":"Лучший результат: ")+Path.GetFileNameWithoutExtension(best.File)+" · "+best.Summary;
            }
            if(showJournal&&trialCompleted>0)catalogOrder=CatalogOrder.Results;
            core.Log("Стратегии: "+trialStatus);
        } catch(OperationCanceledException) {
            trialStatus="Проверка отменена. Готовые результаты остались в каталоге.";
        } catch(Exception error) {
            trialStatus=error.GetBaseException().Message;
            core.Log("[Ошибка] Проверка стратегий: "+trialStatus);
        }
        try {
            if(restore && runningStrategy==null && !closeAfterTrial) {
                if(fullTrialActive){
                    string summary=trialStatus;
                    RecordTrial("Восстанавливаем предыдущий профиль…");
                    trialStatus=summary;
                }
                var current=await Task.Run(()=>NetworkContext.Read());
                if(NetworkHold(current)==null && string.Equals(network.Fingerprint,current.Fingerprint,StringComparison.Ordinal))
                    await RestoreManaged(previous,oldReference);
                else core.Log("Предыдущий профиль не запущен после смены сети.");
            }
        } catch(Exception error) {
            trialStatus += " Не удалось восстановить предыдущий профиль: " + error.GetBaseException().Message;
            core.Log("[Ошибка] " + trialStatus);
        } finally {
            if(previous!=null && previous!=runningStrategy)previous.Dispose();
            trialCancellation=null;
            source.Dispose();
            RecordTrial(trialStatus);
            fullTrialActive=false;
        }
        if(runningStrategy==null)Watch(null);
        if(closeAfterTrial){ExitDesk();return;}
        if(connect) {
            managedMessage=runningStrategy!=null?null:trialStatus;
            if(runningStrategy!=null && !probingConnection) {
                Navigate(0);
                await CheckSites();
            }
        }
        NotifyTrial();
        Refresh();
    }

    bool ContinueTrialAsAdministrator(string action) {
        try {
            if(EnsureAdministrator(action))return true;
            if(w.IsLoaded)RecordTrial("Проверка не запущена. Требуются права администратора.");
        } catch(Exception error) {
            RecordTrial("Не удалось начать проверку: " + error.GetBaseException().Message);
            core.Log("[Ошибка] " + trialStatus);
        }
        fullTrialActive=false;
        return false;
    }

    void NotifyTrial() {
        if(page==1 && refreshTrialPanel!=null)refreshTrialPanel();
    }
}










