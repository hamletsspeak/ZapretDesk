using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

sealed class StrategyResult {
    public readonly string File;
    public readonly int Passed, Complete, Sites;
    public readonly long Median;
    public readonly string Details, Error;
    public readonly int[] SuccessfulBySite;
    public readonly int Attempts;

    public StrategyResult(string file,int passed,int complete,int sites,long median,string details,string error=null,int[] successfulBySite=null,int attempts=2) {
        File=file;Passed=passed;Complete=complete;Sites=sites;Median=median;Details=details;Error=error;
        SuccessfulBySite=successfulBySite;Attempts=attempts;
    }

    public string Summary {
        get {return Error!=null?"Ошибка":Complete+"/"+Sites+" стабильно"+(Passed>0?" · "+Median+" мс":"");}
    }
}

static class StrategyTrials {
    static readonly HashSet<string> Known=new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
        "winws","winws2","zapret","zapret2","zapret-winws","goodbyedpi","byedpi","ciadpi","spoofdpi",
        "dpitunnel","powertunnel","green-tunnel"
    };

    internal static string[] Detect(TrialJob job=null) {
        var found=new List<string>();
        foreach(var running in Process.GetProcesses()) {
            using(running) {
                try {
                    string name=running.ProcessName;
                    if(Known.Contains(name) && (job==null||!job.Contains(running))) found.Add(name+" (PID "+running.Id+")");
                } catch(InvalidOperationException) {}
                catch(System.ComponentModel.Win32Exception) {}
            }
        }
        return found.OrderBy(value=>value).ToArray();
    }

    internal static bool IsElevated() {
        using(var user=WindowsIdentity.GetCurrent())
            return new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator);
    }

    internal static void RequireClear(string configuredService,TrialJob job=null) {
        var found=Detect(job);
        if(found.Length>0)throw new InvalidOperationException("Обнаружен другой процесс обхода: "+string.Join(", ",found)+
            ". Для сравнения остановите его в приложении, где он запущен.");
        var services=ServiceController.GetServices();
        try {
            foreach(var service in services.Where(s=>s.ServiceName.Equals("zapret",StringComparison.OrdinalIgnoreCase) ||
                s.ServiceName.Equals(configuredService,StringComparison.OrdinalIgnoreCase))) {
                if(service.Status!=ServiceControllerStatus.Stopped)
                    throw new InvalidOperationException("Остановите службу "+service.ServiceName+" перед проверкой.");
            }
        } finally {foreach(var service in services) service.Dispose();}
    }

    // Use the published engine arguments and settings readers, without running the setup and update commands.
    internal static string MakeRunner(string profile) {
        string raw=File.ReadAllText(profile);
        var start=Regex.Match(raw,@"(?im)^\s*start[ \t]+""[^""\r\n]*""[ \t]+(?:/min[ \t]+)?(?<command>""%BIN%winws2?\.exe""[ \t]+[^\r\n]+)");
        if(!start.Success)throw new InvalidDataException("Формат этой стратегии не поддерживается.");
        string command=raw.Substring(start.Groups["command"].Index).Trim();
        if(command.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries).Skip(1)
            .Any(line=>!line.TrimStart().StartsWith("--",StringComparison.Ordinal) &&
                !string.Equals(line.Trim(),"%YoutubeWSProfile% ^",StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("В стратегии есть дополнительные команды запуска.");
        string[] readers={"load_game_filter","load_youtube_ws","load_user_lists"};
        var setup=readers.Where(reader=>Regex.IsMatch(raw,@"(?im)^\s*call[ \t]+service\.bat[ \t]+"+reader+@"\s*$"))
            .Select(reader=>"call \"%~dp0service.bat\" "+reader);
        return "@echo off\r\nsetlocal DisableDelayedExpansion\r\n"+string.Join("\r\n",setup)+
            "\r\nset \"BIN=%~dp0bin\\\"\r\nset \"LISTS=%~dp0lists\\\"\r\nset \"LUA=%~dp0lua\\\"\r\ncd /d \"%BIN%\"\r\n"+command+"\r\n";
    }

    internal static void CopyFiles(string source,string target,CancellationToken cancel) {
        Directory.CreateDirectory(target);
        foreach(var file in Directory.EnumerateFiles(source)) {
            cancel.ThrowIfCancellationRequested();
            if((File.GetAttributes(file)&FileAttributes.ReparsePoint)==0)
                File.Copy(file,Path.Combine(target,Path.GetFileName(file)));
        }
        foreach(var directory in Directory.EnumerateDirectories(source)) {
            if((File.GetAttributes(directory)&FileAttributes.ReparsePoint)==0)
                CopyFiles(directory,Path.Combine(target,Path.GetFileName(directory)),cancel);
        }
    }

    internal static async Task Run(string root,string folder,string service,string[] files,string[] sites,
        Action<string,int,StrategyResult> report,CancellationToken cancel,Action checkNetwork=null) {
        RequireClear(service);
        if(!IsElevated())throw new InvalidOperationException("Для запуска WinWS откройте Zapret Desk от имени администратора.");
        string scratch=Path.Combine(root,"trial-"+Guid.NewGuid().ToString("N"));
        try {
            CopyFiles(folder,scratch,cancel);
            for(int i=0;i<files.Length;i++) {
                cancel.ThrowIfCancellationRequested();
                if(checkNetwork!=null)checkNetwork();
                RequireClear(service);
                string file=files[i];
                report(file,i,null);
                StrategyResult result;
                try {result=await Measure(scratch,file,service,sites,cancel).ConfigureAwait(false);}
                catch(InvalidDataException ex){result=new StrategyResult(file,0,0,sites.Length,0,null,ex.Message);}
                report(file,i+1,result);
                if(checkNetwork!=null)checkNetwork();

            }
        } finally {RemoveScratch(scratch);}
    }

    internal static void RemoveScratch(string path) {
        try {if(Directory.Exists(path))Directory.Delete(path,true);}
        catch(IOException){} catch(UnauthorizedAccessException){}
    }

    internal static void WriteRunner(string directory,string file) {
        if(file!=Path.GetFileName(file)||!file.StartsWith("general",StringComparison.OrdinalIgnoreCase)||
            !file.EndsWith(".bat",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Недопустимое имя стратегии.");
        File.WriteAllText(Path.Combine(directory,"trial.cmd"),MakeRunner(Path.Combine(directory,file)),new UTF8Encoding(false));
    }

    internal static async Task WaitForEngine(TrialJob job,CancellationToken cancel) {
        var deadline=Stopwatch.StartNew();
        while(!Running(job)&&deadline.Elapsed<TimeSpan.FromSeconds(4)) {
            await Task.Delay(150,cancel).ConfigureAwait(false);
        }
        if(!Running(job))throw new InvalidDataException("WinWS не запустился.");
    }

    static async Task<StrategyResult> Measure(string scratch,string file,string service,string[] sites,CancellationToken cancel) {
        WriteRunner(scratch,file);
        StrategyResult result;
        using(var job=new TrialJob(scratch)) {
            await WaitForEngine(job,cancel).ConfigureAwait(false);
            await Task.Delay(350,cancel).ConfigureAwait(false);
            RequireClear(service,job);
            result=await Survey(file,sites,cancel).ConfigureAwait(false);
            RequireClear(service,job);
            if(!Running(job))return new StrategyResult(file,0,0,sites.Length,0,null,"WinWS завершился во время проверки.");
                    }
        await Task.Delay(650,cancel).ConfigureAwait(false);
        return result;
    }

    internal static bool Running(TrialJob job) {
        foreach(var name in new[]{"winws","winws2"}) {
            var processes=Process.GetProcessesByName(name);
            try {if(processes.Any(job.Contains))return true;}
            finally {foreach(var process in processes) process.Dispose();}
        }
        return false;
    }

    internal static async Task<StrategyResult> Survey(string file,string[] sites,CancellationToken cancel) {
        var first=await HttpChecks.Round(sites,cancel).ConfigureAwait(false);
        var second=await HttpChecks.Round(sites,cancel).ConfigureAwait(false);
        var hits=Enumerable.Range(0,sites.Length).Select(i=>(first[i].Item1?1:0)+(second[i].Item1?1:0)).ToArray();
        var times=first.Concat(second).Where(test=>test.Item1).Select(test=>test.Item2).OrderBy(value=>value).ToArray();
        string details=string.Join("\n",sites.Select((site,i)=>new Uri(site).Host+" — "+Describe(first[i])+" / "+Describe(second[i])));
        long median=times.Length==0?0:(times[(times.Length-1)/2]+times[times.Length/2])/2;
        return new StrategyResult(file,times.Length,hits.Count(value=>value==2),sites.Length,median,details,
            successfulBySite:hits);
    }

    static string Describe(Tuple<bool,long,string> check) {
        return check.Item1?check.Item2+" мс":check.Item3;
    }
}

