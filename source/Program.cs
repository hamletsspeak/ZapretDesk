using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using System.Threading.Tasks;
using Forms=System.Windows.Forms;

partial class Program {
    readonly DeskCore core;
    internal Program(DeskCore data) { core = data; }
    Window w;
    Forms.NotifyIcon tray;
    DispatcherTimer poll;
    int page;
    bool checking,busy,closeAfterTrial;
    string[] titles={"Подключение","Стратегии","Диагностика","Сетевые инструменты","Служба Windows","Приложение","Обновления","Журнал событий","Telegram","Сеть и DNS"};
    const string ActivationEvent=@"Local\ZapretDesk.ShowWindow";
    [STAThread] public static void Main(string[] args){
        try {
            string resume=ReadResume(args);
            using(var activate=OpenInstance(resume)) {
                if(activate==null)return;
                var app=new Application();
                var desk=new Program(new DeskCore());
                var registration=System.Threading.ThreadPool.RegisterWaitForSingleObject(activate,
                    (state,timedOut)=>app.Dispatcher.BeginInvoke(new Action(desk.Restore)),null,-1,false);
                try {desk.Run(app,resume);} finally {registration.Unregister(null);}
            }
        } catch(Exception error){MessageBox.Show(error.GetBaseException().Message,"Zapret Desk");}
    }

    static System.Threading.EventWaitHandle OpenInstance(string resume) {
        var deadline=Stopwatch.StartNew();
        bool continuing=resume!=null && StrategyTrials.IsElevated();
        do {
            bool first;
            var activate=new System.Threading.EventWaitHandle(false,System.Threading.EventResetMode.AutoReset,ActivationEvent,out first);
            if(first)return activate;
            using(activate) {
                if(!continuing){activate.Set();return null;}
            }
            System.Threading.Thread.Sleep(120);
        } while(deadline.Elapsed<TimeSpan.FromSeconds(10));
        throw new InvalidOperationException("Не удалось продолжить операцию. Закройте прежнее окно Zapret Desk и повторите.");
    }

    void Run(Application app,string resume){
                using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Dashboard.xaml")){
#if NET10_0_OR_GREATER
            using(var reader=new StreamReader(stream)){
                string markup=reader.ReadToEnd().Replace("<Window xmlns=", "<ui:FluentWindow xmlns:ui=\"http://schemas.lepo.co/wpfui/2022/xaml\" xmlns=").Replace("</Window>", "</ui:FluentWindow>");
                w=(Window)XamlReader.Parse(markup);
            }
            w.DataContext=new ShellModel();
            Find<TextBlock>("TitleText").SetBinding(TextBlock.TextProperty,new System.Windows.Data.Binding("Heading"));
#else
            w=(Window)XamlReader.Load(stream);
#endif
        }
        LoadIcons();
        w.AddHandler(Button.ClickEvent,new RoutedEventHandler(Click));
        using (var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("ZapretDesk.ico"))
        using (var icon=new System.Drawing.Icon(stream, 32, 32)) {
            tray=new Forms.NotifyIcon {Icon=(System.Drawing.Icon)icon.Clone(),Text="Zapret Desk"};
        }
        tray.BalloonTipClosed+=(s,e)=>{if(w.IsVisible)tray.Visible=false;};
        var menu=new Forms.ContextMenuStrip();
        menu.Items.Add("Открыть Zapret Desk",null,(s,e)=>Restore());
        menu.Items.Add("Автоподключение / остановить",null,async(s,e)=>{
            Restore();
            try{await AutoConnect();}catch(Exception error){DisplayAutomationError(error);}
        });
        menu.Items.Add("Прокси Telegram",null,(s,e)=>{Restore();Navigate(8);});
        menu.Items.Add("Выход",null,(s,e)=>w.Close());
        tray.ContextMenuStrip=menu; tray.DoubleClick+=(s,e)=>Restore();
        w.StateChanged+=(s,e)=>{if(w.WindowState==WindowState.Minimized && core.Settings.Tray){tray.Visible=true;w.Hide();}};
        w.Closing+=(s,e)=>{
            if(trialCancellation!=null){e.Cancel=true;closeAfterTrial=true;trialCancellation.Cancel();}
            else if(busy)e.Cancel=true;
        };
        w.Closed+=(s,e)=>{
            poll.Stop();tray.Dispose();menu.Dispose();
            if(runningStrategy!=null)runningStrategy.Dispose();
            CloseTelegram();
        };
        Theme(); core.Log("Zapret Desk открыт"); Navigate(0);ReadNetworkStatus();
        poll=new DispatcherTimer {Interval=TimeSpan.FromSeconds(4)};
        poll.Tick+=(s,e)=>{if(refreshKit!=null&&page!=3)refreshKit();if(core.Settings.SystemTheme && SystemLight()!=core.Settings.Light)Theme();Refresh();ReadNetworkStatus();MaintainConnection();WatchTelegram();};poll.Start();
        w.Loaded+=async (sender,args)=>{await WarmTelegram();};
        w.Loaded+=async (sender,args)=>{
            if(resume!=null) {
                if(!resume.StartsWith("dns-",StringComparison.Ordinal) && CatalogProfiles().Length==0)await SyncFlowseal();
                await ResumeAction(resume);
            } else if(core.Settings.ConnectOnLaunch) {
                try{await AutoConnect();}catch(Exception error){DisplayAutomationError(error);}
                if(!busy && trialCancellation==null)await SyncFlowseal();
            } else await SyncFlowseal();
        };
        app.Run(w);
    }
    void LoadIcons(){
        using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("ZapretDesk.ico")){
            w.Icon=System.Windows.Media.Imaging.BitmapFrame.Create(stream,System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat,System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
        }
        SetupRetro();
    }
    void Restore(){w.Show();w.WindowState=WindowState.Normal;w.Activate();tray.Visible=false;}
    T Find<T>(string name) where T:class{return (T)w.FindName(name);}
    void Set(string name,string value){Find<TextBlock>(name).Text=value;}
    static SolidColorBrush Brush(string hex){return (SolidColorBrush)new BrushConverter().ConvertFromString(hex);}
    void Theme() {
        if(core.Settings.SystemTheme) core.Settings.Light=SystemLight();
        string[] keys={"Base","Sidebar","Backdrop","Surface","Inset","Active","Ink","Muted","Edge","Blue","Good","SoftGood","Warn","SoftWarn","Link","Hover"};
        string[] dark={"#191C19","#191C19","#191C19","#222820","#292F28","#303B29","#EFF0E3","#AEB5A6","#41483D","#426520","#C2ED78","#273D25","#F29687","#483236","#B6F65B","#292F28"};
        string[] light={"#F2F5FA","#E9EFF6","#F2F5FA","#FFFFFF","#EAF0F7","#D1E5FF","#122238","#475D76","#D4DFEC","#1268D5","#126742","#D9F4E7","#9B351B","#FFECE6","#105EBB","#DBE9FA"};
        for(int i=0;i<keys.Length;i++) w.Resources[keys[i]]=Brush(core.Settings.Light?light[i]:dark[i]);
        w.Resources["InputEdge"]=Brush(core.Settings.Light?"#748497":"#667560");
        PaintTheme();
    }
    string Status() {
        var state=core.ServiceState();
        switch(state) {
            case "Running":return "Активна";
            case "Stopped":return "Остановлена";
            case "StartPending":return "Запускается";
            case "StopPending":return "Останавливается";
            case "Paused":return "Приостановлена";
            case "PausePending":return "Приостановка";
            case "ContinuePending":return "Возобновляется";
            default:return state;
        }
    }

    bool refreshing,refreshRequested,engineFailed;
    async void Refresh() {
        if(refreshing){refreshRequested=true;return;}
        refreshing=true;
        try {
            var snapshot=await Task.Run(()=>{
                var process=core.Engine();
                string state;
                try{state=Status();}catch{state="Недоступна";}
                string[] detected;
                try{detected=StrategyTrials.Detect();}catch{detected=observedBypass;}
                return Tuple.Create(process,state,detected);
            });
            if(!snapshot.Item3.SequenceEqual(observedBypass) && trialCancellation==null){
                observedBypass=snapshot.Item3;
                if(observedBypass.Length>0)core.Log("Обнаружены процессы обхода: "+string.Join(", ",observedBypass));
            }
            var engine=snapshot.Item1;
            string service=snapshot.Item2;
            if(engine.Item1)engineFailed=false;
            else if(!busy&&trialCancellation==null&&runningStrategy!=null&&!runningStrategy.IsRunning)engineFailed=true;
            if(trialCancellation==null && runningStrategy!=null && !engine.Item1 && watchReference==null){
                runningStrategy.Dispose();
                runningStrategy=null;
                core.Log("[Ошибка] WinWS завершился.");
            }
            bool local=runningStrategy!=null && engine.Item1;
            PaintEngine(engine.Item1,service,local?runningStrategy.File:core.Settings.Strategy,engine.Item2);
            if(engineFailed&&!engine.Item1){
                Set("State","Ошибка WinWS");
                Set("Meta","Запущенный профиль неожиданно завершился.");
            }
            Set("Detail",managedMessage??"");
            Find<Button>("AutoConnectButton").IsEnabled=!busy&&trialCancellation==null;
            Set("AutoConnectLabel",local?"Остановить профиль":snapshot.Item3.Length>0?"Проверить активный обход":"Автоподключение");
        } catch(Exception ex) {
            PaintEngine(false,"",null,"—");
            Set("State","Статус неизвестен");
            Find<TextBlock>("State").ToolTip=ex.GetBaseException().Message;
        } finally {
            refreshing=false;
            if(refreshRequested){refreshRequested=false;Refresh();}
        }
    }

    StackPanel Panel {get{return Find<StackPanel>("Page");}}
    void Navigate(int index){
        if(index!=page){Find<ScrollViewer>("ContentScroll").ScrollToTop();Find<ScrollViewer>("ContentScroll").ScrollToLeftEnd();}
        page=index;
        refreshKit=null;refreshTrialPanel=null;
        refreshTelegramPage=null;
        refreshDnsPage=null;
        Navigation(index);
        #if NET10_0_OR_GREATER
        ((ShellModel)w.DataContext).Heading=titles[index];
#else
        Set("TitleText",titles[index]);
#endif
        Set("Subtitle",new[]{"Состояние движка, параметры сети и доступность сайтов.","Каталог Flowseal обновляется автоматически при запуске.","Проверка движка, службы и сети.","Сетевые инструменты Windows.","Управление зарегистрированной службой Windows.","Оформление и поведение приложения.","Релизы сетевого движка и стратегий Flowseal.","Последние 100 событий, начиная с самых новых.","Локальный прокси Flowseal для Telegram Desktop.","Подбор DNS и проверка доступа к ИИ‑сервисам, TikTok и Instagram."}[index]);
        Find<StackPanel>("Dashboard").Visibility=index==0?Visibility.Visible:Visibility.Collapsed;
        var sub=Find<Border>("Sub");sub.Visibility=index==0?Visibility.Collapsed:Visibility.Visible;
        (index==0?(UIElement)Find<StackPanel>("Dashboard"):sub).BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(.55,1,TimeSpan.FromMilliseconds(150)));
        Panel.Children.Clear();
        BuildPage(index);
        if(index==0)Refresh();
    }
    void Open(string target){Process.Start(new ProcessStartInfo(target){UseShellExecute=true});}
    async void Click(object sender,RoutedEventArgs args){
        var b=args.Source as Button;if(b==null || !(b.Tag is string))return;string cmd=(string)b.Tag;
        try{
            if(cmd.StartsWith("tg-",StringComparison.Ordinal)){await TelegramCommand(cmd);return;}
            if(cmd.StartsWith("nav")){Navigate(int.Parse(cmd.Substring(3)));return;}
            if(cmd.StartsWith("url")){Open(core.Sites[int.Parse(cmd.Substring(3))]);return;}
            switch(cmd){
            case "max":w.WindowState=w.WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized;return;
            case "check":await CheckSites();break;
            case "min":w.WindowState=WindowState.Minimized;return;
            case "close":w.Close();return;

            case "tray":UpdateOptions(()=>core.Settings.Tray=!core.Settings.Tray,()=>Navigate(page));break;
            case "saveService":
                if(busy||trialCancellation!=null)return;
                var name=serviceInput.Text.Trim();
                if(name.Length==0||name.Length>80||name.Contains("/")||name.Contains("\\"))
                    throw new ArgumentException("Введите системное имя службы Windows длиной до 80 символов.");
                UpdateOptions(()=>core.Settings.Service=name,()=>Navigate(page));
                break;
            case "profile":await LaunchManaged();break;
            case "autoconnect":await AutoConnect();break;
            case "toggle":
                if(runningStrategy!=null || await Task.Run(()=>core.ServiceState())=="Недоступна")await AutoConnect();
                else await ManageService(cmd,b);
                break;
            case "stop":case "start":case "restart":await ManageService(cmd,b);break;
            case "service-auto":case "service-manual":await ChangeServiceStartup(cmd=="service-auto");break;
            case "flowseal-preferences":
                if(busy||syncing||trialCancellation!=null)return;
                FlowsealPreferencesView.Open(w,core);
                break;
            case "flowseal-menu":
                OpenManager();
                break;
            case "dns":Navigate(9);break;
            case "logs":Open(core.Home);break; case "logfile":Open(core.LogFile);break;
            case "releases":Open("https://github.com/Flowseal/zapret-discord-youtube/releases");break;
            }
            Refresh();
        }catch(Exception ex){string m=ex.GetBaseException().Message;core.Log("[Ошибка] "+m);MessageBox.Show(w,m,"Zapret Desk",MessageBoxButton.OK,MessageBoxImage.Information);}
    }

    async Task ManageService(string command,Button sender) {
        if(busy||trialCancellation!=null)return;
        ShowFailure(null);
        if(!EnsureAdministrator(command))return;
        busy=true;
        sender.IsEnabled=false;
        Find<Button>("Switch").IsEnabled=false;
        servicePending=command=="restart"?"Перезапускаем…":command=="stop"?"Останавливаем…":"Запускаем…";
        Set("SwitchLabel",servicePending);ShowFailure(null);
        try {
            string current=await Task.Run(()=>core.ServiceState());
            if(current=="Недоступна"){
                if(command=="toggle"){Navigate(1);return;}
                throw new InvalidOperationException("Проверьте имя службы Windows. Стратегии, запущенные вручную, останавливаются в своём окне.");
            }
            if(current.EndsWith("Pending",StringComparison.Ordinal))throw new InvalidOperationException("Служба меняет состояние. Дождитесь завершения операции.");
            if(current=="Нет доступа")throw new InvalidOperationException("Windows ограничила доступ к службе.");
            var action=command=="toggle"?(current=="Running"?"stop":"start"):command;
            await core.ServiceAction(action);
            var status=await Task.Run(()=>Status());
            core.Log("Служба: "+status);
        } catch(Exception error){ ShowFailure(error.GetBaseException().Message); if(page==4)serviceError=error.GetBaseException().Message;else if(page!=0)throw; }
        finally {
            servicePending=null;
            busy=false;
            if(sender!=Find<Button>("Switch"))sender.IsEnabled=true;
            Find<Button>("Switch").IsEnabled=false;
            if(page==4)Navigate(4);
            Refresh();
        }
    }

}







