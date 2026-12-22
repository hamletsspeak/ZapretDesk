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
    bool checking,busy,closeAfterTrial,exitRequested,endingSession;
    string[] titles={"Подключение","Стратегии","Диагностика","Сетевые инструменты","Служба Windows","Приложение","Обновления","Журнал событий","Telegram","Сеть и DNS"};
    const string ActivationEvent=@"Local\ZapretDesk.ShowWindow";
    [STAThread] public static void Main(string[] args){
        try {
#if NET10_0_OR_GREATER
            Forms.Application.SetHighDpiMode(Forms.HighDpiMode.PerMonitorV2);
#endif
            if(args.Length==2&&args[0]=="--deploy-service"){
                Environment.ExitCode=RunServiceDeployment(args[1]);
                return;
            }
            string resume=ReadResume(args);
            Guid updateId=Guid.Empty;
            Program desk=null;
            if(args.Length==2&&args[0]=="--after-update"){
                if(StrategyTrials.IsElevated()||!Guid.TryParseExact(args[1],"N",out updateId)||updateId==Guid.Empty)return;
                desk=PrepareUpdatedWindow(updateId,new DeskCore());
            }
            using(var activate=OpenInstance(resume,desk!=null)) {
                if(activate==null)return;
                var app=Application.Current??new Application();
                if(desk==null)desk=new Program(new DeskCore());
                var registration=System.Threading.ThreadPool.RegisterWaitForSingleObject(activate,
                    (state,timedOut)=>app.Dispatcher.BeginInvoke(new Action(desk.Restore)),null,-1,false);
                try {desk.Run(app,resume,updateId);} finally {registration.Unregister(null);}
            }
        } catch(Exception error){MessageBox.Show(error.GetBaseException().Message,"Zapret Desk");}
    }

    internal static Program PrepareUpdatedWindow(Guid id,DeskCore data) {
        using(var ready=System.Threading.EventWaitHandle.OpenExisting(DeskUpdate.ReadyEvent(id))){
            new Application();
            var desk=new Program(data);
            desk.LoadWindow();
            ready.Set();
            return desk;
        }
    }

    static System.Threading.EventWaitHandle OpenInstance(string resume,bool updated) {
        var deadline=Stopwatch.StartNew();
        bool continuing=updated || (resume!=null && StrategyTrials.IsElevated());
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

    void LoadWindow(){
        using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Dashboard.xaml")){
#if NET10_0_OR_GREATER
            using(var reader=new StreamReader(stream)){
                string markup=reader.ReadToEnd().Replace("<Window xmlns=", "<ui:FluentWindow xmlns:ui=\"clr-namespace:Wpf.Ui.Controls;assembly=Wpf.Ui\" xmlns=").Replace("</Window>", "</ui:FluentWindow>");
                w=(Window)XamlReader.Parse(markup);
            }
            w.DataContext=new ShellModel();
            Find<TextBlock>("TitleText").SetBinding(TextBlock.TextProperty,new System.Windows.Data.Binding("Heading"));
#else
            w=(Window)XamlReader.Load(stream);
#endif
        }
        LoadIcons();
    }
    void Run(Application app,string resume,Guid updateId){
        if(w==null)LoadWindow();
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
        menu.Items.Add("Выход из Zapret Desk",null,(s,e)=>ExitDesk());
        tray.ContextMenuStrip=menu; tray.DoubleClick+=(s,e)=>Restore();
        app.SessionEnding+=(s,e)=>endingSession=true;
        w.StateChanged+=(s,e)=>{if(w.WindowState==WindowState.Minimized && core.Settings.Tray)HideToTray();};
        w.Closing+=(s,e)=>{
            if(endingSession)return;
            if(!exitRequested){e.Cancel=true;HideToTray();return;}
            exitRequested=false;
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
        RoutedEventHandler startup=null;
        startup=async (sender,args)=>{
            w.Loaded-=startup;
            if(updateId!=Guid.Empty)await DeskUpdate.RemoveBackup(updateId);
            await Task.WhenAll(WarmTelegram(),StartConnectionUi(resume));
        };
        w.Loaded+=startup;
        app.Run(w);
    }
    async Task StartConnectionUi(string resume){
        if(resume!=null) {await ResumeAction(resume);return;}
        if(core.Settings.ConnectOnLaunch) {
            try{await AutoConnect();}catch(Exception error){DisplayAutomationError(error);}
        }
        if(w.IsLoaded&&!busy&&trialCancellation==null)await SyncFlowseal();
    }
    void LoadIcons(){
        using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("ZapretDesk.ico")){
            w.Icon=System.Windows.Media.Imaging.BitmapFrame.Create(stream,System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat,System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
        }
        SetupRetro();
    }
    void HideToTray(){tray.Visible=true;w.Hide();}
    void ExitDesk(){exitRequested=true;w.Close();}
    void Restore(){w.Show();if(w.WindowState==WindowState.Minimized)w.WindowState=WindowState.Normal;w.Activate();tray.Visible=false;}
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
        w.Resources["Caution"]=Brush(core.Settings.Light?"#865400":"#F4BE65");
        PaintTheme();
    }
    string Status() {
        return ServiceAutomation.Inspect(core.Settings.Service).StatusText;
    }

    ConnectionSnapshot connectionState;
    Action<ConnectionSnapshot> serviceSnapshotChanged;
    bool refreshing,refreshRequested,engineFailed;
    async void Refresh() {
        if(refreshing){refreshRequested=true;return;}
        refreshing=true;
        try {
            string serviceName=core.Settings.Service;
            var managed=runningStrategy;
            var snapshot=await Task.Run(()=>{
                var connection=ConnectionSnapshot.Read(serviceName,managed);
                string[] detected;
                try{detected=StrategyTrials.Detect();}catch{detected=observedBypass;}
                return Tuple.Create(connection,detected);
            });
            if(managed!=runningStrategy || serviceName!=core.Settings.Service){refreshRequested=true;return;}
            if(!snapshot.Item2.SequenceEqual(observedBypass) && trialCancellation==null){
                observedBypass=snapshot.Item2;
                if(observedBypass.Length>0)core.Log("Обнаружены процессы обхода: "+string.Join(", ",observedBypass));
            }
            var state=connectionState=snapshot.Item1;
            if(state.EngineRunning)engineFailed=false;
            if(!busy&&trialCancellation==null&&runningStrategy!=null&&!state.HasManaged&&!runningStrategy.IsRunning){
                engineFailed=true;
                if(watchReference==null){
                    runningStrategy.Dispose();
                    runningStrategy=null;
                    core.Log("[Ошибка] WinWS завершился.");
                }
            }
            PaintEngine(state);
            if(serviceSnapshotChanged!=null)serviceSnapshotChanged(state);
            if(engineFailed&&!state.EngineRunning){
                Set("State","Ошибка WinWS");
                Set("Meta","Запущенный профиль неожиданно завершился.");
            }
            ShowConnectionDetail(managedMessage);
        } catch(Exception ex) {
            connectionState=null;
            PaintEngine(null);
            if(serviceSnapshotChanged!=null)serviceSnapshotChanged(null);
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
        serviceSnapshotChanged=null;
        refreshTelegramPage=null;
        refreshDnsPage=null;
        Navigation(index);
        #if NET10_0_OR_GREATER
        ((ShellModel)w.DataContext).Heading=titles[index];
#else
        Set("TitleText",titles[index]);
#endif
        Set("Subtitle",new[]{"Состояние движка, параметры сети и доступность сайтов.","Каталог Flowseal обновляется автоматически при запуске.","Проверка движка, службы и сети.","Сетевые инструменты Windows.","Управление зарегистрированной службой Windows.","Оформление и поведение приложения.","Обновления Zapret Desk и каталога Flowseal.","Последние 100 событий, начиная с самых новых.","Локальный прокси Flowseal для Telegram Desktop.","Подбор DNS и проверка доступа к ИИ‑сервисам, TikTok и Instagram."}[index]);
        Find<StackPanel>("Dashboard").Visibility=index==0?Visibility.Visible:Visibility.Collapsed;
        var sub=Find<Border>("Sub");sub.Visibility=index==0?Visibility.Collapsed:Visibility.Visible;
        (index==0?(UIElement)Find<StackPanel>("Dashboard"):sub).BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(.55,1,TimeSpan.FromMilliseconds(150)));
        Panel.Children.Clear();
        BuildPage(index);
        if(index==0||index==4)Refresh();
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
            case "autoconnect":
                try{await AutoConnect();}catch(Exception error){DisplayAutomationError(error);}
                break;
            case "toggle":await ManageService(cmd,b);break;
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

    async Task ManageService(string command,Button sender,string expected=null) {
        if(busy||trialCancellation!=null)return;
        ShowFailure(null);
        busy=true;
        sender.IsEnabled=false;
        Find<Button>("Switch").IsEnabled=false;
        string serviceName=core.Settings.Service;
        var previous=runningStrategy;
        bool restoreProfile=false;
        var oldReference=watchReference;
        try {
            string message=null;
            try {
                var before=await Task.Run(()=>ConnectionSnapshot.Read(serviceName,previous));
                var current=before.Service;
                if(current.Kind!=ServiceKind.Verified)
                    throw new InvalidOperationException(current.Kind==ServiceKind.External?
                        "Для управления внешней службой подтвердите её в настройках.":current.Error??current.StatusText);
                var action=command=="toggle"?(current.CanStop?"stop":"start"):command;
                var target=ServiceAutomation.Target(serviceName,current.Command,expected);
                // Elevation closes this window. Release its close guard during the synchronous handoff.
                busy=false;
                try { if(!EnsureAdministrator("service:"+action+":"+target))return; } finally {busy=true;}
                if(action!="stop"&&before.HasExternal)
                    throw new InvalidOperationException("Обнаружен внешний процесс WinWS. Остановите его в приложении, где он запущен.");
                if(!current.CanChangeStartup || (action!="stop"&&current.Disabled))
                    throw new InvalidOperationException("Текущее состояние или тип запуска службы не позволяет выполнить команду.");
                if(action!="stop"&&before.HasManaged){
                    if(MessageBox.Show(w,"Остановить работающий профиль Zapret Desk и запустить службу "+serviceName+"?",
                        "Переключиться на службу",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                    if(!previous.IsRunning)throw new InvalidOperationException("Процесс профиля изменился. Повторите команду.");
                    runningStrategy=null;
                    Watch(null);
                    restoreProfile=true;
                    await previous.StopAndWait();
                }
                servicePending=action=="restart"?"Перезапускаем…":action=="stop"?"Останавливаем…":"Запускаем…";
                Set("SwitchLabel",servicePending);
                await ServiceAutomation.Control(serviceName,action,target);
                restoreProfile=false;
                var after=await Task.Run(()=>ConnectionSnapshot.Read(serviceName,runningStrategy));
                core.Log("Служба: "+after.Service.StatusText);
                connectionState=after;
                PaintEngine(after);
                if(serviceSnapshotChanged!=null)serviceSnapshotChanged(after);
            } catch(Exception error){message=error.GetBaseException().Message;}
            if(message!=null){
                if(restoreProfile){
                    await RestoreManaged(previous,oldReference);
                    message+=runningStrategy==null?" Восстановить предыдущий профиль не удалось.":" Предыдущий профиль восстановлен.";
                }
                ShowFailure(message);
                if(page==4)serviceError=message;
            }
        }
        finally {
            if(previous!=null && previous!=runningStrategy)previous.Dispose();
            servicePending=null;
            busy=false;
            if(w.IsLoaded){
                if(sender!=Find<Button>("Switch"))sender.IsEnabled=true;
                Find<Button>("Switch").IsEnabled=false;
                if(page==4)Navigate(4);
                Refresh();
            }
        }
    }

}







