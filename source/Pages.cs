using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

partial class Program {
    TextBox serviceInput;
    string strategyQuery = "", journalQuery = "";
    bool favoritesOnly, errorsOnly;
    string releaseNotes;

    static bool SystemLight() {
        var value = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1);
        return Convert.ToInt32(value) != 0;
    }

    TextBlock Caption(string value, double size = 14, bool strong = false) {
        var label = new TextBlock {
            Text = value, FontSize = size, FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal,
            TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, strong ? "Ink" : "Muted");
        return label;
    }

    TextBlock Note(Panel parent, string value) {
        var text = Caption(value);
        text.Margin = new Thickness(0, 0, 0, 10);
        parent.Children.Add(text);
        return text;
    }

    StackPanel Card(Panel parent, string title, string glyph) {
        var body = new StackPanel();
        var border = new Border {
            Child = body, Style = (Style)w.Resources["Card"], Padding = new Thickness(20, 17, 20, 18),
            Margin = new Thickness(0, 0, 0, 14)
        };
        parent.Children.Add(border);
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 13) };
        var icon = Caption(glyph, 18, true);
        icon.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        var tile = new Border { Child = icon, Width = 33, Height = 33, CornerRadius = new CornerRadius(8), Margin = new Thickness(0,0,10,0) };
        tile.SetResourceReference(Border.BackgroundProperty,"Inset");
        head.Children.Add(tile);
        head.Children.Add(Caption(title,18,true));
        body.Children.Add(head);
        return body;
    }

    WrapPanel Flow(Panel parent) {
        var row = new WrapPanel();
        parent.Children.Add(row);
        return row;
    }

    Button Control(Panel parent, string label, string command = null) {
        var b = new Button {
            Content = label, Tag = command, FontSize = 16, MinHeight = 41,
            Margin = new Thickness(0, 3, 7, 3), Padding = new Thickness(14, 6, 14, 6),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center
        };
        if(command=="profile" || command=="saveService" || label=="Проверить сайты" || label=="Найти адреса" || label=="Проверить и обновить"){
            b.Background=Brush("#BFE785");
            b.Foreground=Brush("#182015");
            b.BorderBrush=Brushes.Transparent;
        }
        AutomationProperties.SetName(b,label);
        parent.Children.Add(b);
        return b;
    }

    void Selected(Button b, bool value) {
        b.SetResourceReference(Button.BackgroundProperty, value ? "Active" : "Surface");
        b.FontWeight = value ? FontWeights.SemiBold : FontWeights.Normal;
    }

    TextBox Field(Panel parent, string label, string value, double width = 240) {
        var caption = Caption(label,14,true);
        caption.Margin = new Thickness(0,0,0,4);
        parent.Children.Add(caption);
        var input = new TextBox {
            Text = value, Width = width, Height = 38, FontSize = 14,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalContentAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0,0,8,7)
        };
        parent.SizeChanged+=delegate{input.Width=Math.Min(width,Math.Max(0,parent.ActualWidth-8));};
        AutomationProperties.SetLabeledBy(input,caption);
        parent.Children.Add(input);
        return input;
    }

    Button Work(Panel parent, string label, string working, Func<Task> run, TextBlock feedback = null) {
        var b = Control(parent,label);
        b.Click += async (s,e) => {
            b.IsEnabled = false;
            b.Content = working;
            try {
                await run();
            } catch (Exception ex) {
                string message = ex.GetBaseException().Message;
                core.Log("[Ошибка] " + message);
                if (feedback != null) feedback.Text = message;
                else MessageBox.Show(w,message,"Zapret Desk",MessageBoxButton.OK,MessageBoxImage.Warning);
            } finally {
                b.Content = label;
                b.IsEnabled = true;
            }
        };
        return b;
    }

    void BuildPage(int n) {
        switch (n) {
            case 1: Catalog(); break;
            case 2: Diagnostics(); break;
            case 3: ToolsPage(); break;
            case 4: ServicePage(); break;
            case 5: Preferences(); break;
            case 6: Updates(); break;
            case 7: Journal(); break;
            case 8: TelegramPage(); break;
            case 9: DnsPage(); break;
        }
    }

    async void ReadStatus(TextBlock text, Func<string> read) {
        try {text.Text = await Task.Run(read);}
        catch(Exception ex) {text.Text = ex.GetBaseException().Message;}
    }

    void UpdateOptions(Action edit, Action redraw) {
        var previous=core.Settings.Copy();
        try {
            edit();
            core.Save();
        } catch(Exception ex) {
            core.Settings=previous;
            var message="Не удалось сохранить настройки. "+ex.GetBaseException().Message;
            core.Log("[Ошибка] "+message);
            MessageBox.Show(w,message,"Zapret Desk",MessageBoxButton.OK,MessageBoxImage.Warning);
            return;
        }
        redraw();
    }

    string AppVersion {get{return typeof(Program).Assembly.GetName().Version.ToString(3);}}
    WrapPanel Setting(string name,string hint){
        var left=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
        Txt(left,name,18,true);Txt(left,hint,15,false,"Muted");
        var right=new WrapPanel{VerticalAlignment=VerticalAlignment.Center};
        var holder=new StackPanel();var frame=new Border{Child=holder,BorderThickness=new Thickness(0,0,0,1),Padding=new Thickness(12,9,4,9)};
        frame.SetResourceReference(Border.BorderBrushProperty,"Edge");Panel.Children.Add(frame);
        Pair(holder,left,right,54,46).MinHeight=48;return right;
    }
    void Preferences(){
        var row=Setting("Тема оформления","Цвета интерфейса Zapret Desk");
        string current=core.Settings.SystemTheme?"Системная":core.Settings.Light?"Светлая":"Тёмная";
        foreach(string mode in new[]{"Светлая","Тёмная","Системная"}){
            var b=Btn(row,(mode==current?"✓  ":"")+mode);Selected(b,mode==current);
            if(mode==current)b.SetResourceReference(Button.BorderBrushProperty,"Link");
            b.Click+=delegate{UpdateOptions(()=>{core.Settings.SystemTheme=mode=="Системная";core.Settings.Light=mode=="Светлая";},()=>{Theme();Navigate(5);});};
        }
        var opt=core.Settings;
        Btn(Setting("Сворачивание",opt.Tray?"Скрывать в системный трей":"Оставлять на панели задач"),opt.Tray?"Оставлять на панели":"Скрывать в трей",false,"tray");
        Note(Panel,"Крестик скрывает окно в системный трей. Для полного выхода используйте меню значка Zapret Desk.");
        const string key=@"Software\Microsoft\Windows\CurrentVersion\Run";
        bool enabled=Registry.GetValue(@"HKEY_CURRENT_USER\"+key,"ZapretDesk",null)!=null;
        var auto=Setting("Автозапуск приложения",enabled?"При входе в Windows":"Вручную");
        Work(auto,enabled?"Отключить":"Включить","Сохраняем…",()=>{
            using(var r=Registry.CurrentUser.CreateSubKey(key)){
                if(enabled)r.DeleteValue("ZapretDesk",false);
                else r.SetValue("ZapretDesk","\""+System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName+"\"");
            }
            Navigate(5);return Task.FromResult(0);
        });
        Btn(Setting("Уведомления",opt.Notices?"Показывать итоги проверки в трее":"Отключены"),opt.Notices?"Отключить":"Включить").Click+=delegate{
            UpdateOptions(()=>core.Settings.Notices=!core.Settings.Notices,()=>Navigate(5));};
        Btn(Setting("Автоподключение",opt.ConnectOnLaunch?"Подбирать стратегию при открытии приложения":"Запуск вручную из раздела «Диагностика»"),opt.ConnectOnLaunch?"Отключить":"Включить").Click+=delegate{
            UpdateOptions(()=>core.Settings.ConnectOnLaunch=!core.Settings.ConnectOnLaunch,()=>Navigate(5));};
        Btn(Setting("Данные приложения","Настройки, журнал и загруженные компоненты"),"Открыть папку ↗",false,"logs").ToolTip=core.Home;
        Txt(Panel,"Zapret Desk   /   "+AppVersion,15,false,"Muted").Margin=new Thickness(12,16,0,0);
    }

    static readonly HttpClient releaseClient=new HttpClient {Timeout=TimeSpan.FromSeconds(15)};
    string available;
    bool checkingRelease,showRelease;
    async Task CheckRelease(){
        if(checkingRelease||syncing)return;
        checkingRelease=true;available=null;releaseNotes=null;syncStatus="Проверяем выпуск Flowseal…";
        if(page==6)Navigate(6);
        try{
            using(var request=new HttpRequestMessage(HttpMethod.Get,Flowseal.Api)){
                request.Headers.UserAgent.ParseAdd("ZapretDesk/"+AppVersion);
                using(var response=await releaseClient.SendAsync(request)){
                    response.EnsureSuccessStatusCode();
                    var json=await response.Content.ReadAsByteArrayAsync();
                    using(var reader=System.Runtime.Serialization.Json.JsonReaderWriterFactory.CreateJsonReader(json,System.Xml.XmlDictionaryReaderQuotas.Max)){
                        var doc=System.Xml.Linq.XElement.Load(reader);
                        available=(string)doc.Element("tag_name");
                        if(string.IsNullOrWhiteSpace(available))throw new IOException("Версия выпуска не указана.");
                        releaseNotes=(string)doc.Element("body")??"Описание отсутствует.";
                        syncStatus=available==core.Settings.Release?"Установлен последний выпуск":"Доступна версия "+available;
                    }
                }
            }
        }catch(Exception ex){available=null;syncStatus="Ошибка проверки · "+ex.GetBaseException().Message;}
        finally{checkingRelease=false;if(page==6||page==1)Navigate(page);}
    }
    DeskUpdate deskUpdate;
    string deskUpdateStatus;
    bool checkingDesk,installingDesk;

    async Task CheckDeskUpdate(){
        if(checkingDesk||installingDesk)return;
        checkingDesk=true;
        deskUpdateStatus=null;
        deskUpdate=null;
        Navigate(6);
        try {
            deskUpdate=await DeskUpdate.Check(new Version(AppVersion));
            deskUpdateStatus=deskUpdate==null?"Новых версий нет.":"Доступна версия "+deskUpdate.Version+".";
        } catch(Exception error) {
            deskUpdateStatus="Ошибка проверки: "+error.Message;
        } finally {
            checkingDesk=false;
            if(w.IsLoaded&&page==6)Navigate(6);
        }
    }

    bool CanInstallDesk {
        get {return !busy&&!syncing&&!checkingDesk&&trialCancellation==null&&telegramOperation==null&&!dnsWorking;}
    }

    async Task InstallDeskUpdate(){
        var update=deskUpdate;
        if(update==null||!CanInstallDesk)return;
        if(DeskUpdate.InstallRestriction()!=null){
            OpenDeskRelease(update.Url);
            return;
        }
        if(MessageBox.Show(w,"Скачать и установить Zapret Desk "+update.Version+" с GitHub?\n\n"+
            "Программа заменит текущий EXE и перезапустится. Настройки сохранятся. "+
            "Временный профиль и локальный Telegram-прокси остановятся. Служба Windows продолжит работу.",
            "Обновление Zapret Desk",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        if(!CanInstallDesk)return;
        busy=installingDesk=true;
        deskUpdateStatus="Загружаем обновление и проверяем SHA-256…";
        Navigate(6);
        w.IsEnabled=false;
        try {
            await update.Install();
        } catch(Exception error) {
            deskUpdateStatus="Обновление не установлено. "+error.Message;
            core.Log("[Ошибка] "+deskUpdateStatus);
            deskUpdate=null;
        } finally {
            w.IsEnabled=true;
            busy=installingDesk=false;
        }
        if(deskUpdate!=null)ExitDesk();
        else if(page==6)Navigate(6);
    }

    void OpenDeskRelease(string url){
        try {Open(url);}
        catch(Exception error){DisplayAutomationError(error);}
    }

    void Updates(){
        string restriction=deskUpdate==null?null:DeskUpdate.InstallRestriction();
        string hint="Установлено   "+AppVersion;
        if(deskUpdateStatus!=null)hint+="\n"+deskUpdateStatus;
        if(restriction!=null&&!installingDesk)hint+=" "+restriction;
        var desk=Setting("Zapret Desk",hint);
        string label="Проверить обновления";
        if(checkingDesk)label="Проверяем…";
        else if(installingDesk)label="Устанавливаем…";
        else if(deskUpdate!=null)label=restriction==null?"Установить "+deskUpdate.Version:"Скачать "+deskUpdate.Version+" ↗";
        var deskButton=Btn(desk,label,true);
        AutomationProperties.SetName(deskButton,deskButton.Content+" · Zapret Desk");
        deskButton.Click+=async delegate{
            if(deskUpdate==null)await CheckDeskUpdate();
            else await InstallDeskUpdate();
        };
        var releases=Btn(desk,"GitHub ↗");
        releases.Click+=delegate{OpenDeskRelease(DeskUpdate.Releases);};
        var flow=Setting("Flowseal","Установлено   "+(core.Settings.Release??"—"));
        var check=Btn(flow,checkingRelease?"Проверяем…":"Проверить обновления",true);
        check.Click+=async delegate{await CheckRelease();};
        Btn(flow,"GitHub ↗",false,"releases");
        var details=new StackPanel();var frame=new Border{Child=details,Padding=new Thickness(20,16,20,12),Margin=new Thickness(0,16,0,0),BorderThickness=new Thickness(3,0,0,0)};
        frame.SetResourceReference(Border.BackgroundProperty,"Surface");frame.SetResourceReference(Border.BorderBrushProperty,"Link");Panel.Children.Add(frame);
        Txt(details,"Flowseal   /   "+syncStatus,17,true);
        if(available==null&&!checkingRelease&&!syncing)Txt(details,"Проверка покажет версию и описание выпуска. Установку нужно подтвердить отдельно.",16,false,"Muted").Margin=new Thickness(0,8,0,0);
        var commands=Flow(details);commands.Margin=new Thickness(0,14,0,12);
        Button install=null;
        if(available!=null&&available!=core.Settings.Release){
            var target=available;install=Btn(commands,"Установить "+target,true);
            install.Click+=async delegate{await SyncFlowseal(target);};
        }
        refreshKit=delegate{
            deskButton.IsEnabled=deskUpdate==null?!checkingDesk&&!installingDesk:CanInstallDesk;
            check.IsEnabled=!checkingRelease&&!syncing&&trialCancellation==null&&!busy;
            if(install!=null)install.IsEnabled=check.IsEnabled;
        };
        refreshKit();
        var notes=Txt(details,releaseNotes??"",16);notes.Visibility=showRelease?Visibility.Visible:Visibility.Collapsed;
        if(releaseNotes!=null){
            var toggle=Btn(commands,showRelease?"Скрыть описание":"Что нового в Flowseal "+available+"?");
            toggle.Click+=delegate{showRelease=!showRelease;notes.Visibility=showRelease?Visibility.Visible:Visibility.Collapsed;toggle.Content=showRelease?"Скрыть описание":"Что нового в Flowseal "+available+"?";};
        }
    }
}



