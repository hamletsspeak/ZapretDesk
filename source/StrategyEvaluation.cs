using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

sealed class StrategyEvaluation {
    public StrategyResult Baseline;
    public StrategyResult[] Qualified=new StrategyResult[0];

    internal static async Task<StrategyEvaluation> Compare(string root,string folder,string service,string[] files,string[] sites,
        Action<string,int,StrategyResult,bool> report,Action<string> stage,Action verifyNetwork,
        CancellationToken token,bool skipIfHealthy) {
        verifyNetwork();
        StrategyTrials.RequireClear(service);
        stage("Измеряем доступность без тестового профиля…");
        var before=await StrategyTrials.Survey(null,sites,token).ConfigureAwait(false);
        verifyNetwork();
        var evaluation=new StrategyEvaluation {Baseline=before};
        if(skipIfHealthy && StrategyQuality.IsFullyStable(before))return evaluation;

        var results=new List<StrategyResult>();
        await StrategyTrials.Run(root,folder,service,files,sites,(file,index,result)=>{
            if(result!=null)results.Add(result);
            report(file,index,result,false);
        },token,checkNetwork:verifyNetwork).ConfigureAwait(false);

        stage("Повторяем исходную проверку…");
        StrategyTrials.RequireClear(service);
        var after=await StrategyTrials.Survey(null,sites,token).ConfigureAwait(false);
        verifyNetwork();
        StrategyTrials.RequireClear(service);
        evaluation.Baseline=StrategyQuality.Combine(before,after);
        var finalists=StrategyQuality.Rank(evaluation.Baseline,results)
            .Take(3).ToArray();
        if(finalists.Length==0)return evaluation;

        stage("Перепроверяем лучшие профили…");
        var confirmed=new List<StrategyResult>();
        await StrategyTrials.Run(root,folder,service,finalists.Select(result=>result.File).ToArray(),sites,
            (file,index,result)=>{
                if(result==null){report(file,index,null,true);return;}
                var first=finalists.First(item=>item.File==file);
                var combined=StrategyQuality.Combine(first,result);
                if(combined!=null) {
                    confirmed.Add(combined);
                    report(file,index,combined,true);
                } else report(file,index,result,true);
            },token,checkNetwork:verifyNetwork).ConfigureAwait(false);
        evaluation.Qualified=StrategyQuality.Rank(evaluation.Baseline,confirmed);
        return evaluation;
    }
}


