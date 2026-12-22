using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

partial class Program {
    async Task<Tuple<ManagedStrategy,StrategyResult>> StartQualified(StrategyEvaluation evaluation,string folder,
        Action verifyNetwork,CancellationToken cancel) {
        foreach(var candidate in evaluation.Qualified) {
            cancel.ThrowIfCancellationRequested();
            await Task.Run(verifyNetwork).ConfigureAwait(true);
            trialStatus="Проверяем после запуска: "+Path.GetFileNameWithoutExtension(candidate.File);
            NotifyTrial();
            ManagedStrategy engine=null;
            Exception failure=null;
            try {
                engine=await StartManaged(folder,candidate.File,cancel);
                var actual=await StrategyTrials.Survey(candidate.File,core.Sites,cancel);
                await Task.Run(verifyNetwork).ConfigureAwait(true);
                bool preserved=Enumerable.Range(0,candidate.Sites).All(index=>
                    candidate.SuccessfulBySite[index]!=candidate.Attempts||actual.SuccessfulBySite[index]==actual.Attempts);
                if(engine.IsRunning && preserved && StrategyQuality.Improves(evaluation.Baseline,actual)) {
                    return Tuple.Create(engine,StrategyQuality.Combine(candidate,actual));
                }
                core.Log("При запуске результат "+candidate.File+" не подтвердился.");
            } catch(InvalidDataException error) {
                core.Log("[Ошибка] "+candidate.File+" · "+error.Message);
            } catch(Exception error) {failure=error;}
            if(engine!=null)using(engine)await engine.StopAndWait();
            if(failure!=null)System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
        return null;
    }

    static string NetworkHold(NetworkContext network) {
        if(network.Offline)return "Нет активного сетевого подключения.";
        if(network.VpnActive)return "Обнаружен активный VPN. Можно проверить текущее подключение; автоподбор доступен без VPN.";
        if(network.ProxyActive)return "Настроен системный прокси. Проверка сайтов использует его; автоподбор доступен при прямом подключении.";
        if(string.IsNullOrEmpty(network.Fingerprint))return "Windows не сообщила параметры текущей сети.";
        return null;
    }

    static void VerifySameNetwork(NetworkContext original) {
        var current=NetworkContext.Read();
        string reason=NetworkHold(current);
        if(reason!=null)throw new InvalidOperationException(reason);
        if(!string.Equals(original.Fingerprint,current.Fingerprint,StringComparison.Ordinal))
            throw new InvalidOperationException("Сеть изменилась во время теста. Запустите проверку стратегии повторно.");
    }
}

