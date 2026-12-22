using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;

partial class Program {
    Window TelegramDialog(string title,int width,int height) {
        var dialog=new Window {Owner=w,Title=title,Width=width,Height=height,ShowInTaskbar=false,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,FontFamily=w.FontFamily,FontSize=14,
            MinWidth=360,MinHeight=340,Icon=w.Icon};
        dialog.Resources.MergedDictionaries.Add(w.Resources);
        dialog.SetResourceReference(Window.BackgroundProperty,"Base");
        dialog.SetResourceReference(Window.ForegroundProperty,"Ink");
        return dialog;
    }

    CheckBox TelegramCheck(Panel target,string title,bool value) {
        var check=new CheckBox {Content=Caption(title,14),IsChecked=value,Margin=new Thickness(0,0,0,10)};
        System.Windows.Automation.AutomationProperties.SetName(check,title);
        check.SetResourceReference(CheckBox.ForegroundProperty,"Ink");
        target.Children.Add(check);
        return check;
    }

    TelegramProxyOptions ShowTelegramSettings(TelegramProxyOptions options) {
        TelegramProxyOptions saved=null;
        var dialog=TelegramDialog("Настройки TG WS Proxy",700,625);
        var root=new DockPanel {Margin=new Thickness(22)};
        dialog.Content=root;
        var bottom=new StackPanel();
        DockPanel.SetDock(bottom,Dock.Bottom);root.Children.Add(bottom);
        var error=Note(bottom,"");
        error.Visibility=Visibility.Collapsed;
        error.SetResourceReference(TextBlock.ForegroundProperty,"Warn");
        var commands=Flow(bottom);
        var apply=Control(commands,telegramProxy!=null?"Сохранить и перезапустить":"Сохранить");
        apply.Background=Brush("#BFE785");
        apply.Foreground=Brush("#182015");
        Control(commands,"Отмена").IsCancel=true;

        var fields=new StackPanel {Margin=new Thickness(0,0,8,8)};
        root.Children.Add(new ScrollViewer {Content=fields,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        fields.Children.Add(Caption("Настройки TG WS Proxy",25,true));
        Note(fields,"Прокси принимает подключения только с этого компьютера.");
        var network=Card(fields,"Подключение","\uE701");
        var port=Field(network,"Локальный порт",options.Port.ToString(CultureInfo.InvariantCulture),140);
        var startup=TelegramCheck(network,"Запускать вместе с Zapret Desk",options.StartWithDesk);
        var currentSession=TelegramCheck(network,"Разрешить текущие права Windows, если обычный токен недоступен",options.AllowElevatedSession);
        var portActions=Flow(network);
        var findPort=Control(portActions,"Найти свободный порт");
        var import=Control(portActions,"Импортировать config.json");
        var verbose=TelegramCheck(network,"Подробный журнал",options.Verbose);
        var secretRow=Flow(network);
        bool renew=false;
        var key=Control(secretRow,"Обновить ключ");
        var keyNote=Caption("После обновления ключа добавьте прокси в Telegram снова.",13);
        keyNote.Margin=new Thickness(4,0,0,0);
        secretRow.Children.Add(keyNote);
        key.Click+=(s,e)=>{renew=true;key.Content="Ключ будет обновлён";key.IsEnabled=false;};

        var advanced=Card(fields,"Маршрутизация","\uE774");
        var fallback=TelegramCheck(advanced,"Резервный маршрут Cloudflare",options.Fallback);
        var http2=TelegramCheck(advanced,"HTTP/2 для медиа через Cloudflare",options.MediaHttp2);
        var domain=Field(advanced,"Свой домен Cloudflare (необязательно)",options.Domain??"",320);
        var centers=Field(advanced,"Адреса дата-центров (номер:IPv4 через запятую)",options.DataCenters==null?
            "":string.Join(", ",options.DataCenters),400);
        var useDefaults=TelegramCheck(advanced,"Использовать адреса дата-центров Flowseal",options.DataCenters==null);
        centers.IsEnabled=useDefaults.IsChecked!=true;
        useDefaults.Checked+=(s,e)=>centers.IsEnabled=false;
        useDefaults.Unchecked+=(s,e)=>centers.IsEnabled=true;

        findPort.Click+=async(s,e)=>{
            int number;
            if(!int.TryParse(port.Text.Trim(),out number))number=1443;
            findPort.IsEnabled=false;
            try {port.Text=(await System.Threading.Tasks.Task.Run(()=>TelegramTools.FindFreePort(number))).ToString(CultureInfo.InvariantCulture);}
            catch(Exception failure){error.Text=failure.GetBaseException().Message;error.Visibility=Visibility.Visible;}
            finally {findPort.IsEnabled=true;}
        };
        import.Click+=(s,e)=>{
            var select=new Microsoft.Win32.OpenFileDialog {Filter="Конфигурация TG WS Proxy|*.json",FileName="config.json"};
            var standard=TelegramTools.StandardConfigPath;
            if(File.Exists(standard))select.InitialDirectory=Path.GetDirectoryName(standard);
            if(select.ShowDialog(dialog)!=true)return;
            try {
                options=TelegramTools.ImportSettings(select.FileName,options);
                port.Text=options.Port.ToString(CultureInfo.InvariantCulture);
                fallback.IsChecked=options.Fallback;http2.IsChecked=options.MediaHttp2;verbose.IsChecked=options.Verbose;
                domain.Text=options.Domain??"";
                centers.Text=options.DataCenters==null?"":string.Join(", ",options.DataCenters);
                useDefaults.IsChecked=options.DataCenters==null;
                error.Text="Настройки импортированы. Нажмите «Сохранить», чтобы применить.";
                error.Visibility=Visibility.Visible;
            } catch(Exception failure){error.Text=failure.GetBaseException().Message;error.Visibility=Visibility.Visible;}
        };
        apply.Click+=(s,e)=>{
            try {
                int number;
                if(!int.TryParse(port.Text.Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out number)||number<1024||number>65535)
                    throw new FormatException("Укажите порт от 1024 до 65535.");
                string host=domain.Text.Trim();
                if(host.Length>0) {
                    host=new IdnMapping().GetAscii(host).ToLowerInvariant();
                    if(Uri.CheckHostName(host)!=UriHostNameType.Dns||!host.Contains(".")||host.Length>253)
                        throw new FormatException("Введите доменное имя без схемы, порта или пути.");
                }
                saved=new TelegramProxyOptions {
                    Port=number,StartWithDesk=startup.IsChecked==true,Verbose=verbose.IsChecked==true,
                    AllowElevatedSession=currentSession.IsChecked==true,
                    Fallback=fallback.IsChecked==true,MediaHttp2=http2.IsChecked==true,Domain=host,
                    Secret=renew||!TelegramProxyOptions.ValidSecret(options.Secret)?TelegramProxyOptions.GenerateSecret():options.Secret,
                    DataCenters=useDefaults.IsChecked==true?null:TelegramProxyOptions.ParseCenters(centers.Text.Trim())
                };
                dialog.DialogResult=true;
            } catch(Exception failure) {error.Text=failure.GetBaseException().Message;error.Visibility=Visibility.Visible;}
        };
        return dialog.ShowDialog()==true?saved:null;
    }

    async System.Threading.Tasks.Task TelegramDiagnostics() {
        var local=telegramProxy;
        string previousMessage=telegramStatus;
        string version=telegramBinary==null?"не загружен":telegramBinary.Version;
        int port=local==null?TelegramSettings.Port:local.Settings.Port;
        string report=await System.Threading.Tasks.Task.Run(()=>{
            string address="Адрес · 127.0.0.1:"+port;
            string state=local!=null&&local.OwnsListener()?"Порт обслуживает TG WS Proxy из Zapret Desk."
                :TelegramTools.DiagnosePort(port);
            string process=local==null?(TelegramProxyRuntime.IsExternalRunning()?"Работает отдельный TG WS Proxy.":"Дочерний процесс не запущен.")
                :"Запуск · "+local.SecurityMode;
            return address+"\n"+state+"\n"+process+"\nВерсия · "+version+"\nРежим Zapret Desk · "+
                (StrategyTrials.IsElevated()?"Администратор":"Обычный пользователь")+
                (string.IsNullOrEmpty(previousMessage)?"":"\nПоследнее сообщение · "+previousMessage);
        });
        var dialog=TelegramDialog("Диагностика TG WS Proxy",640,390);
        var panel=new StackPanel {Margin=new Thickness(22)};
        dialog.Content=new ScrollViewer {Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        panel.Children.Add(Caption("Диагностика TG WS Proxy",23,true));
        var detail=Note(panel,report);
        detail.TextWrapping=TextWrapping.Wrap;
        var copy=Control(panel,"Скопировать отчёт");
        copy.Click+=(s,e)=>{
            try {Clipboard.SetText(report);copy.Content="Скопировано";}
            catch(System.Runtime.InteropServices.ExternalException){copy.Content="Буфер обмена занят. Повторить";}
        };
        Control(panel,"Закрыть").IsCancel=true;
        dialog.ShowDialog();
    }

    void TelegramLog() {
        var binary=telegramProxy==null?(telegramLastStarted??telegramBinary):telegramProxy.Binary;
        if(binary==null)return;
        string file=Path.Combine(TelegramProxyOptions.ConfigDirectory(binary.Path),"proxy.log");
        string text="Журнал появится после запуска прокси.";
        if(File.Exists(file)) {
            using(var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)) {
                bool truncated=stream.Length>131072;
                if(truncated)stream.Seek(-131072,SeekOrigin.End);
                using(var reader=new StreamReader(stream,Encoding.UTF8)) {
                    if(truncated)reader.ReadLine();
                    text=reader.ReadToEnd();
                }
            }
            text=Regex.Replace(text,@"(?<![0-9a-f])(?:dd)?[0-9a-f]{32}(?![0-9a-f])","[ключ скрыт]",RegexOptions.IgnoreCase);
        }
        var dialog=TelegramDialog("Журнал TG WS Proxy",770,530);
        var log=new TextBox {Text=text,IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto,FontFamily=new System.Windows.Media.FontFamily("Consolas"),
            Margin=new Thickness(18),Padding=new Thickness(8)};
        log.Style=null;
        log.SetResourceReference(TextBox.ForegroundProperty,"Ink");
        log.SetResourceReference(TextBox.BackgroundProperty,"Surface");
        dialog.Content=log;
        dialog.ShowDialog();
    }
}





