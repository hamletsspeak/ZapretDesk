using System;
using System.IO;
using System.Linq;
using System.ServiceProcess;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

partial class Program {
    string lastHealthReport;

    string[] ReadEnvironment() {
        string bfe;
        try {using(var service=new ServiceController("BFE"))bfe=service.Status==ServiceControllerStatus.Running?"работает":"остановлена";}
        catch(InvalidOperationException){bfe="недоступна";}
        catch(System.ComponentModel.Win32Exception){bfe="нет доступа";}
        string folder=core.Settings.Folder??"";
        var engines=StrategyTrials.Detect();
        var dns=core.Dns();
        var network=NetworkContext.Read();
        return new[]{
            "Права администратора · "+(StrategyTrials.IsElevated()?"есть":"нет"),
            "Служба фильтрации BFE · "+bfe,
            "Служба "+core.Settings.Service+" · "+Status(),
            "Библиотека Flowseal · "+(Directory.Exists(folder)?(core.Settings.Release??"версия неизвестна"):"не загружена"),
            "WinDivert · "+(folder.Length>0 && File.Exists(Path.Combine(folder,"bin","WinDivert64.sys"))?"файл драйвера найден":"файл драйвера не найден"),
            "Процессы обхода · "+(engines.Length>0?string.Join(", ",engines):"не обнаружены"),
            "DNS · "+(dns.Length==0?"серверы не найдены":dns)
        }.Concat(network.Report).ToArray();
    }
}



