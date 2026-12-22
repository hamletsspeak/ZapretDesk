using System;
using System.Linq;
using System.IO;
using System.Net;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Automation;
using System.Windows.Input;
using Microsoft.Win32;

partial class Program {
    Action refreshKit;
    string chosen,serviceError,serviceDraft,domain="",lookupStatus;
    IPAddress[] found;
    int lookupId;
    bool looking,launching;
    TextBlock Txt(Panel p,string text,double size=17,bool bold=false,string color="Ink"){
        var t=Caption(text,size,bold);t.SetResourceReference(TextBlock.ForegroundProperty,color);
        p.Children.Add(t);return t;
    }
    Button Btn(Panel p,string name,bool primary=false,string tag=null){
        var b=Control(p,name,tag);b.FontSize=16;b.MinHeight=41;b.Padding=new Thickness(17,5,17,5);
        b.Margin=new Thickness(0,0,9,0);b.Background=primary?Brush("#BFE785"):Brushes.Transparent;
        if(primary){b.Foreground=Brush("#182015");b.BorderBrush=Brushes.Transparent;b.FontWeight=FontWeights.SemiBold;}
        return b;
    }
    TextBox Input(Panel p,string value,string hint){
        var b=new TextBox{Text=value,MinHeight=42,FontSize=16,VerticalContentAlignment=VerticalAlignment.Center,ToolTip=hint};
        if(hint.StartsWith("Найти"))b.Tag=""+hint;AutomationProperties.SetName(b,hint);p.Children.Add(b);return b;
    }
    Grid Pair(Panel parent,UIElement left,UIElement right,double first=670,double second=434,bool flip=false){
        var g=new Grid();parent.Children.Add(g);
        g.ColumnDefinitions.Add(new ColumnDefinition());g.ColumnDefinitions.Add(new ColumnDefinition());
        g.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});g.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        g.Children.Add(left);g.Children.Add(right);
        Action layout=()=>{
            bool stack=Find<Grid>("Navigation").ActualWidth<840;
            g.ColumnDefinitions[0].Width=new GridLength(stack?1:first,GridUnitType.Star);
            g.ColumnDefinitions[1].Width=new GridLength(stack?0:second,GridUnitType.Star);
            Grid.SetColumn(right,stack?0:1);Grid.SetRow(left,stack&&flip?1:0);Grid.SetRow(right,stack&&!flip?1:0);
            ((FrameworkElement)left).Margin=stack?new Thickness(0,flip?22:0,0,0):new Thickness(0,0,19,0);
            ((FrameworkElement)right).Margin=stack?new Thickness(0,flip?0:22,0,0):new Thickness(13,0,0,0);
            KeyboardNavigation.SetTabIndex(left,stack&&flip?1:0);KeyboardNavigation.SetTabIndex(right,stack&&flip?0:1);
        };
        g.SizeChanged+=delegate{layout();};layout();return g;
    }
    StackPanel Box(Panel p,string icon,string title,bool lime=false){
        var inner=new StackPanel();
        var frame=new Border{Child=inner,Padding=new Thickness(22,16,22,20),BorderThickness=new Thickness(0,1,0,0)};
        p.Children.Add(frame);
        if(lime){frame.Background=Brush("#BFE785");frame.CornerRadius=new CornerRadius(10);}
        else{frame.SetResourceReference(Border.BackgroundProperty,"Surface");frame.SetResourceReference(Border.BorderBrushProperty,"Link");}
        var top=new DockPanel{MinHeight=lime?75:64};inner.Children.Add(top);
        var image=new Image{Source=Sprite(icon),Width=lime?114:84,Height=lime?85:64,Stretch=Stretch.Uniform};
        RenderOptions.SetBitmapScalingMode(image,BitmapScalingMode.NearestNeighbor);
        DockPanel.SetDock(image,Dock.Right);top.Children.Add(image);
        var label=Txt(top,title,lime?13:22,true);
        if(lime){label.Foreground=Brush("#182015");label.VerticalAlignment=VerticalAlignment.Top;}
        return inner;
    }
    DockPanel Line(Panel p,int height=48){
        var line=new DockPanel{MinHeight=height};
        var b=new Border{Child=line,BorderThickness=new Thickness(0,0,0,1),Padding=new Thickness(10,0,8,0)};
        b.SetResourceReference(Border.BorderBrushProperty,"Edge");p.Children.Add(b);return line;
    }
    void Address(Panel p,string address){
        var line=Line(p,43);
        Txt(line,address.Contains(":")?"IPv6":"IPv4",15,false,"Muted").Width=78;
        var a=Input(line,address,"IP-адрес");a.IsReadOnly=true;a.Background=Brushes.Transparent;a.BorderThickness=new Thickness(0);
        a.FontFamily=new FontFamily("Consolas");a.TextWrapping=TextWrapping.Wrap;a.Padding=new Thickness(0,3,0,3);
    }
    void ToolsPage(){
        var l=new StackPanel();var r=new StackPanel();Pair(Panel,l,r);
        Txt(l,"Поиск IP-адреса",24,true);
        Txt(l,"Доменное имя",16).Margin=new Thickness(0,21,0,8);
        var inputs=new DockPanel();l.Children.Add(inputs);
        var go=Btn(inputs,"Найти адреса",true);go.Margin=new Thickness(10,0,0,0);DockPanel.SetDock(go,Dock.Right);
        var field=Input(inputs,domain,"Доменное имя");
        field.SizeChanged+=delegate{field.Tag=field.ActualWidth<220?"example.com":"Например, example.com";};
        var output=new StackPanel{Margin=new Thickness(0,24,0,0)};l.Children.Add(output);
        Action render=()=>{
            go.IsEnabled=!looking&&!string.IsNullOrWhiteSpace(domain);go.Content=looking?"Ищем…":"Найти адреса";
            output.Children.Clear();
            if(found!=null&&found.Length>0){
                var head=Line(output,42);var count=Txt(head,"Всего "+found.Length,16,false,"Muted");DockPanel.SetDock(count,Dock.Right);
                Txt(head,"Найденные адреса",21,true);
                foreach(var ip in found)Address(output,ip.ToString());
            }else Txt(output,lookupStatus??"",16,false,"Muted");
        };
        refreshKit=render;
        field.TextChanged+=delegate{domain=field.Text;lookupId++;looking=false;found=null;lookupStatus=null;render();};
        go.Click+=async delegate{
            if(looking)return;
            var host=domain.Trim();int id=++lookupId;found=null;
            if(Uri.CheckHostName(host)==UriHostNameType.Unknown){lookupStatus="Введите только домен, например example.com, без https:// и пути.";render();return;}
            looking=true;lookupStatus="Запрашиваем DNS…";render();
            try{
                var answer=await Dns.GetHostAddressesAsync(host);
                if(id!=lookupId)return;
                found=answer;lookupStatus=answer.Length==0?"Адреса не найдены":null;
            }catch(Exception ex){if(id==lookupId)lookupStatus=ex.GetBaseException().Message;}
            finally{if(id==lookupId){looking=false;if(page==3&&refreshKit!=null)refreshKit();}}
        };
        field.KeyDown+=(s,e)=>{if(e.Key==Key.Enter&&go.IsEnabled){e.Handled=true;go.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}};
        render();
        var box=Box(r,"folder","Файлы и Flowseal");
        foreach(bool logs in new[]{true,false}){
            var row=Line(box,56);var arrow=Txt(row,"↗",21,false,"Good");DockPanel.SetDock(arrow,Dock.Right);
            var b=Btn(row,logs?"Открыть папку журнала":"Служба Flowseal");b.HorizontalAlignment=HorizontalAlignment.Stretch;
            b.HorizontalContentAlignment=HorizontalAlignment.Left;b.BorderThickness=new Thickness(0);b.Padding=new Thickness(0);
            var error=Txt(box,"",15,false,"Warn");error.Visibility=Visibility.Collapsed;
            b.Click+=delegate{
                error.Visibility=Visibility.Collapsed;
                try{if(logs)Open(core.Home);else OpenManager();}
                catch(Exception ex){error.Text=ex.GetBaseException().Message;error.Visibility=Visibility.Visible;}
            };
        }
    }
    void OpenManager(){
        Navigate(4);
        Refresh();
    }
    void Catalog(){
        string[] files;
        try{files=CatalogProfiles().OrderBy(f=>System.Text.RegularExpressions.Regex.Replace(f,@"\d+",m=>m.Value.PadLeft(10,'0')),StringComparer.OrdinalIgnoreCase).ToArray();}
        catch(Exception ex){Txt(Panel,ex.Message);return;}
        chosen=files.FirstOrDefault(f=>string.Equals(f,chosen??core.Settings.Strategy,StringComparison.OrdinalIgnoreCase));
        var bar=Find<WrapPanel>("Secondary");
        Txt(bar,"Flowseal "+(core.Settings.Release??"—"),15,false,"Muted").Margin=new Thickness(0,0,18,0);
        var more=Btn(bar,"Действия каталога  ▾");more.Margin=new Thickness(0);
        var menu=RetroMenu(more,248);
        var all=new MenuItem{Header="Проверить все стратегии"};var auto=new MenuItem{Header="Автоподбор"};
        var prefs=new MenuItem{Header="Списки и игровой фильтр"};
        foreach(var m in new[]{all,auto,prefs})menu.Items.Add(m);

        var l=new StackPanel();var r=new StackPanel();Pair(Panel,l,r,670,434,true);
        var count=Txt(l,"Каталог",23,true);
        var filters=new DockPanel{Margin=new Thickness(0,12,0,16)};l.Children.Add(filters);
        var favOnly=Btn(filters,"☆  Избранные");var sort=Btn(filters,"А → Я  ▾");
        var sortMenu=RetroMenu(sort,218);
        var orderByName=new MenuItem{Header="По имени · А → Я"};
        var orderByReverseName=new MenuItem{Header="По имени · Я → А"};
        var orderByResults=new MenuItem{Header="Сначала лучшие результаты"};
        foreach(var item in new[]{orderByName,orderByReverseName,orderByResults})sortMenu.Items.Add(item);
        AutomationProperties.SetName(sort,"Сортировка стратегий");
        foreach(var b in new[]{favOnly,sort}){DockPanel.SetDock(b,Dock.Right);b.Margin=new Thickness(6,0,0,0);b.Padding=new Thickness(10,3,10,3);}
        var search=Input(filters,strategyQuery,"Найти стратегию");
        filters.SizeChanged+=delegate{favOnly.Content=filters.ActualWidth<400?"☆":"☆  Избранные";};
        var list=new StackPanel();var scroller=new ScrollViewer{Content=list,Height=315,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        l.Children.Add(scroller);var shown=Txt(l,"",15,false,"Muted");shown.Margin=new Thickness(0,10,0,0);
        var refreshJournal=BuildTrialJournal(r);
        var lcd=Box(r,"disks","ВЫБРАННАЯ СТРАТЕГИЯ",true);var name=Txt(lcd,"",27);
        name.FontFamily=new FontFamily("Consolas");name.Foreground=Brush("#182015");
        var working=Txt(r,"",16,true,"Muted");working.Margin=new Thickness(0,10,0,0);
        var controls=Flow(r);controls.Margin=new Thickness(0,12,0,6);
        var launch=Btn(controls,"▶  Запустить",true);var test=Btn(controls,"Тест стратегии");var cancel=Btn(controls,"Отменить");
        var info=Caption("",16);
        var testHint=Txt(r,"",16,false,"Muted");
        testHint.Margin=new Thickness(0,3,0,8);
        r.Children.Add(info);
        string activeFile=null;
        Action updateControls=()=>{
            var state=connectionState;
            bool running=state!=null&&state.EngineRunning;
            bool blocked=running&&(state.HasExternal||state.HasService);
            bool canPause=blocked&&!state.HasExternal&&state.Service.CanStop&&!state.Service.Disabled;
            bool locked=busy||trialCancellation!=null||syncing||launching;
            working.SetResourceReference(TextBlock.ForegroundProperty,running?"Good":"Muted");
            working.Text=state==null?"Состояние WinWS неизвестно":!running?"Нет активной стратегии":
                state.OwnerText+" · "+(string.IsNullOrEmpty(state.Profile)?"Профиль не определён":Path.GetFileNameWithoutExtension(state.Profile));
            testHint.Text=state==null?"Дождитесь проверки состояния WinWS.":
                canPause?"На время теста Zapret Desk остановит службу и затем запустит её снова. Для ручного запуска остановите службу.":
                blocked?"Перед запуском или тестом остановите "+(state.HasExternal?"внешний процесс WinWS.":"службу Windows."):
                running?"На время теста Zapret Desk остановит работающий профиль.":"";
            launch.IsEnabled=chosen!=null&&state!=null&&!locked&&!blocked;
            bool canTest=state!=null&&!locked&&(!blocked||canPause);
            test.IsEnabled=chosen!=null&&canTest;
            all.IsEnabled=auto.IsEnabled=files.Length>0&&canTest;
            prefs.IsEnabled=files.Length>0&&!locked;
        };
        Func<string> currentFile=()=>{
            var state=connectionState;
            if(state==null||!state.EngineRunning||string.IsNullOrEmpty(state.Profile))return null;
            var version=state.HasService?state.Service.Version:runningStrategy==null?null:runningStrategy.Version;
            return version!=null&&version==core.Settings.Release?state.Profile:null;
        };
        Action draw=null;
        draw=()=>{
            bool locked=busy||trialCancellation!=null||syncing||launching;
            var favorites=new System.Collections.Generic.HashSet<string>(core.Settings.Favorites??new string[0],StringComparer.OrdinalIgnoreCase);
            var selection=(Border)lcd.Parent;
            var head=(DockPanel)lcd.Children[0];var kicker=(TextBlock)head.Children[1];
            bool empty=chosen==null;
            testHint.Visibility=empty?Visibility.Collapsed:Visibility.Visible;
            selection.Background=empty?(Brush)w.Resources["Surface"]:Brush("#BFE785");
            selection.CornerRadius=new CornerRadius(3);
            name.Foreground=kicker.Foreground=empty?(Brush)w.Resources["Ink"]:Brush("#182015");
            kicker.Visibility=empty?Visibility.Collapsed:Visibility.Visible;
            var sprite=(Image)head.Children[0];sprite.Opacity=empty?.8:1;
            sprite.Width=empty?78:114;sprite.Height=empty?62:85;
            if(empty){kicker.Visibility=Visibility.Visible;kicker.Text="КАТАЛОГ FLOWSEAL";kicker.Foreground=(Brush)w.Resources["Muted"];}
            else kicker.Text="ВЫБРАННАЯ СТРАТЕГИЯ";
            name.FontSize=empty?19:27;name.Text=empty?"Выберите стратегию в списке":Path.GetFileNameWithoutExtension(chosen);
            activeFile=currentFile();
            updateControls();
            launch.Content=launching?"Запускаем…":"▶  Запустить";
            test.Content=trialCancellation!=null?"Тестируем…":"Тест стратегии";
            cancel.Visibility=trialCancellation!=null&&!fullTrialActive?Visibility.Visible:Visibility.Collapsed;
            info.Text=syncing?syncStatus:trialStatus??(files.Length==0?syncStatus:"");
            info.ToolTip=null;
            StrategyResult result;
            if(!launching&&chosen!=null&&trialFolder==core.Settings.Folder&&trialResults.TryGetValue(chosen,out result)&&!locked){
                var detail=name.Text+" · "+(result.Error??result.Summary);
                if(!info.Text.Contains(detail))info.Text=(info.Text.Length>0?info.Text+"\n":"")+detail;
                info.ToolTip=result.Error??result.Details;
            }
            Selected(favOnly,favoritesOnly);
            bool currentResults = string.Equals(trialFolder,core.Settings.Folder,StringComparison.OrdinalIgnoreCase);
            bool canRank = currentResults && trialResults.Count > 0;
            orderByResults.IsEnabled=canRank;
            bool ranked=canRank&&catalogOrder==CatalogOrder.Results&&!(fullTrialActive&&trialCancellation!=null);
            sort.Content=ranked?"По результату  ▾":catalogOrder==CatalogOrder.ReverseName?"Я → А  ▾":"А → Я  ▾";
            var rankedFiles=ranked?OrderCatalogByResult(files):null;
            var matches=(rankedFiles??files).Where(f=>Path.GetFileNameWithoutExtension(f).IndexOf(strategyQuery,StringComparison.OrdinalIgnoreCase)>=0&&(!favoritesOnly||favorites.Contains(f))).ToArray();
            if(!ranked&&catalogOrder==CatalogOrder.ReverseName)Array.Reverse(matches);
            refreshJournal();
            count.Text="Каталог  "+files.Length;shown.Text="Найдено "+matches.Length+" из "+files.Length;
            list.Children.Clear();
            foreach(string file in matches){
                var line=Line(list,44);bool active=chosen==file;
                if(active){line.SetResourceReference(System.Windows.Controls.Panel.BackgroundProperty,"Active");var frame=(Border)line.Parent;frame.BorderThickness=new Thickness(3,0,0,1);frame.SetResourceReference(Border.BorderBrushProperty,"Link");}
                var star=Btn(line,favorites.Contains(file)?"★":"☆");DockPanel.SetDock(star,Dock.Right);
                star.FontSize=21;star.Padding=new Thickness(7,0,7,0);star.BorderThickness=new Thickness(0);
                AutomationProperties.SetName(star,(favorites.Contains(file)?"Убрать из избранного ":"В избранное ")+file);
                star.Click+=delegate{UpdateOptions(()=>core.Settings.Favorites=(favorites.Contains(file)?favorites.Where(x=>!string.Equals(x,file,StringComparison.OrdinalIgnoreCase)):favorites.Concat(new[]{file})).ToArray(),draw);};
                result=null;
                if(currentResults)trialResults.TryGetValue(file,out result);
                var pick=Btn(line,"");
                var label=new StackPanel();
                var prefix=ranked&&result!=null?(Array.IndexOf(rankedFiles,file)+1).ToString("00")+"  ·  ":"";
                Txt(label,prefix+Path.GetFileNameWithoutExtension(file)+(string.Equals(activeFile,file,StringComparison.OrdinalIgnoreCase)?"   ·   Работает":""),16,true);
                if(result!=null)Txt(label,result.Summary,13,false,result.Error==null?"Muted":"Warn");
                else if(ranked)Txt(label,"Без результата",13,false,"Muted");
                pick.Content=label;pick.BorderThickness=new Thickness(0);
                pick.Padding=new Thickness(6,2,6,2);pick.HorizontalAlignment=HorizontalAlignment.Stretch;pick.HorizontalContentAlignment=HorizontalAlignment.Left;
                AutomationProperties.SetName(pick,result==null?file:file+" · "+result.Summary);
                if(result!=null)pick.ToolTip=result.Error??result.Details;
                pick.Click+=delegate{chosen=file;draw();};
            }
            if(matches.Length==0){
                Txt(list,syncing?"Загрузка каталога…":files.Length==0?"Каталог пуст":"Ничего не найдено");
                if(files.Length>0)Btn(list,"Сбросить фильтры").Click+=delegate{favoritesOnly=false;search.Clear();draw();};
            }
        };
        search.TextChanged+=delegate{strategyQuery=search.Text;scroller.ScrollToTop();draw();};
        favOnly.Click+=delegate{favoritesOnly=!favoritesOnly;draw();};
        Action<CatalogOrder> order=mode=>{catalogOrder=mode;scroller.ScrollToTop();draw();};
        orderByName.Click+=delegate{order(CatalogOrder.Name);};
        orderByReverseName.Click+=delegate{order(CatalogOrder.ReverseName);};
        orderByResults.Click+=delegate{order(CatalogOrder.Results);};
        all.Click+=async delegate{scroller.ScrollToTop();await TestStrategies(files,false,false,true);scroller.ScrollToTop();};
        auto.Click+=async delegate{scroller.ScrollToTop();await TestStrategies(files,true,false,true);scroller.ScrollToTop();};
        prefs.Click+=delegate{try{FlowsealPreferencesView.Open(w,core);}catch(Exception ex){info.Text=ex.Message;}};
        cancel.Click+=delegate{if(trialCancellation!=null)trialCancellation.Cancel();};
        test.Click+=async delegate{await TestStrategies(new[]{chosen},false);};
        launch.Click+=async delegate{
            launching=true;draw();
            try{await LaunchManaged();}catch(Exception ex){trialStatus=ex.GetBaseException().Message;core.Log("[Ошибка] "+trialStatus);}
            finally{launching=false;if(refreshTrialPanel!=null)refreshTrialPanel();}
        };
        serviceSnapshotChanged=delegate{if(currentFile()!=activeFile)draw();else updateControls();};
        refreshTrialPanel=draw;draw();
    }
    Action BuildTrialJournal(Panel parent){
        var body=new StackPanel();
        var frame=new Border {
            Child=body, Padding=new Thickness(14,10,14,12), Margin=new Thickness(0,0,0,16),
            BorderThickness=new Thickness(1), CornerRadius=new CornerRadius(3)
        };
        frame.SetResourceReference(Border.BackgroundProperty,"Surface");
        frame.SetResourceReference(Border.BorderBrushProperty,"Edge");
        parent.Children.Add(frame);

        var heading=new DockPanel();
        body.Children.Add(heading);
        var stop=Btn(heading,"Отменить");
        stop.Margin=new Thickness(0);stop.MinHeight=29;stop.FontSize=14;
        stop.Padding=new Thickness(8,3,8,3);
        DockPanel.SetDock(stop,Dock.Right);
        stop.Click+=delegate{if(trialCancellation!=null){trialCancellation.Cancel();stop.IsEnabled=false;}};
        Txt(heading,"Журнал проверки",19,true);
        var summary=Txt(body,"",14,false,"Muted");
        summary.Margin=new Thickness(0,4,0,8);
        var progress=new ProgressBar { Height=4, Margin=new Thickness(0,0,0,8) };
        progress.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty,"Link");
        progress.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty,"Inset");
        AutomationProperties.SetName(progress,"Проверенные стратегии");
        body.Children.Add(progress);
        var log=new StackPanel();
        var scroll=new ScrollViewer {
            Content=log, MaxHeight=164, VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled
        };
        AutomationProperties.SetName(scroll,"Журнал проверки стратегий");
        body.Children.Add(scroll);
        int rendered=0, revision=-1;
        return ()=>{
            frame.Visibility=trialJournal.Count==0?Visibility.Collapsed:Visibility.Visible;
            summary.Text="Проверено "+trialCompleted+" из "+trialTotal;
            progress.Maximum=Math.Max(1,trialTotal);
            progress.Value=trialCompleted;
            stop.Visibility=fullTrialActive&&trialCancellation!=null?Visibility.Visible:Visibility.Collapsed;
            stop.IsEnabled=trialCancellation!=null&&!trialCancellation.IsCancellationRequested;
            bool reset=revision!=trialJournalRevision;
            if(reset){log.Children.Clear();rendered=0;revision=trialJournalRevision;}
            bool follow=reset||scroll.ScrollableHeight-scroll.VerticalOffset<8;
            while(rendered<trialJournal.Count){
                Txt(log,trialJournal[rendered++],14).Margin=new Thickness(0,0,4,4);
            }
            if(follow)scroll.ScrollToEnd();
        };
    }

    bool healthBusy;
    string healthSummary="Ещё не запускали",reportTime;
    async Task ScanHealth(){
        if(healthBusy||trialCancellation!=null)return;
        healthBusy=true;healthSummary="Проверяем компоненты и сайты…";
        if(page==2)refreshKit();
        try{
            var machine=Task.Run(()=>ReadEnvironment());
            var checks=Task.WhenAll(core.Sites.Select(async (site,i)=>{
                var a=await core.Check(i);
                return Tuple.Create(a.Item3,new Uri(site).Host+" · "+a.Item1+" "+a.Item2);
            }));
            await Task.WhenAll(machine,checks);
            reportTime=DateTime.Now.ToString("HH:mm:ss");
            healthSummary="Доступны "+checks.Result.Count(x=>x.Item1)+" из "+checks.Result.Length+" сайтов · "+reportTime;
            lastHealthReport=string.Join("\n",machine.Result.Concat(checks.Result.Select(x=>x.Item2)));
            core.Log("Полная диагностика завершена. "+healthSummary);
        }catch(Exception ex){healthSummary=ex.GetBaseException().Message+(reportTime==null?"":" · Отчёт на "+reportTime);}
        finally{healthBusy=false;if(page==2&&refreshKit!=null)refreshKit();}
    }
    void Diagnostics(){
        var box=new DockPanel();var frame=new Border{Child=box,Padding=new Thickness(18),MinHeight=132,BorderThickness=new Thickness(3,0,0,0)};
        frame.SetResourceReference(Border.BackgroundProperty,"Surface");frame.SetResourceReference(Border.BorderBrushProperty,"Link");Panel.Children.Add(frame);
        var actions=new StackPanel();DockPanel.SetDock(actions,Dock.Right);box.Children.Add(actions);
        var run=Btn(actions,"▶  Проверить всё",true);var copy=Btn(actions,"Скопировать отчёт");copy.Margin=new Thickness(0,8,0,0);
        var picture=new Border{Background=Brush("#BFE785"),CornerRadius=new CornerRadius(8),Width=110,Height=90,Margin=new Thickness(0,0,24,0),Child=new Image{Source=Sprite("scope"),Margin=new Thickness(9)}};
        RenderOptions.SetBitmapScalingMode(picture,BitmapScalingMode.NearestNeighbor);box.Children.Add(picture);
        var intro=new StackPanel();box.Children.Add(intro);
        box.SizeChanged+=delegate{picture.Visibility=box.ActualWidth<640?Visibility.Collapsed:Visibility.Visible;DockPanel.SetDock(actions,box.ActualWidth<450?Dock.Bottom:Dock.Right);};
        Txt(intro,"Полная диагностика",24,true);
        var summary=Txt(intro,healthSummary,17);summary.Margin=new Thickness(0,5,0,4);
        Txt(intro,"VPN, прокси, служба, DNS и доступность пяти сайтов",15,false,"Muted");
        var head=Line(Panel,64);head.Margin=new Thickness(0,7,0,0);
        var active=Btn(head,"Проверить активный обход");DockPanel.SetDock(active,Dock.Right);
        Txt(head,"Текущая конфигурация",22,true);
        head.SizeChanged+=delegate{DockPanel.SetDock(active,head.ActualWidth<560?Dock.Bottom:Dock.Right);};
        var cells=new TextBlock[4];
        string[] labels={"Движок WinWS","Служба Windows","Виртуальный интерфейс","DNS-серверы"};
        for(int i=0;i<4;i++){
            var row=Line(Panel,51);var key=Txt(row,labels[i],16,false,"Muted");
            row.SizeChanged+=delegate{key.Width=Math.Min(350,row.ActualWidth*.35);};
            cells[i]=Txt(row,"Читаем…",17);
        }
        var message=Txt(Panel,"",15,false,"Muted");
        var extra=Flow(Panel);extra.Margin=new Thickness(0,9,0,0);
        var details=Btn(actions,"Открыть отчёт");details.Margin=new Thickness(0,6,0,0);
        var manage=Btn(extra,"Автоподключение",false,"autoconnect");
        var content=Txt(Panel,"",15);Panel.Children.Remove(content);Panel.Children.Insert(1,content);content.Visibility=Visibility.Collapsed;
        details.Click+=delegate{bool show=content.Visibility!=Visibility.Visible;content.Visibility=show?Visibility.Visible:Visibility.Collapsed;details.Content=show?"Скрыть отчёт":"Открыть отчёт";};
        active.Click+=async delegate{
            if(checking)return;active.IsEnabled=false;message.Text="Проверяем доступность пяти сайтов…";
            try{await CheckSites();active.Content="Проверить активный обход";message.Text=Find<TextBlock>("CheckSummary").Text;}
            catch(Exception ex){message.Text=ex.Message;}finally{active.IsEnabled=true;}
        };
        run.Click+=async delegate{await ScanHealth();};
        copy.Click+=delegate{try{Clipboard.SetText(lastHealthReport);message.Text="Отчёт скопирован";}catch(Exception ex){message.Text=ex.Message;}};
        bool reading=false;
        refreshKit=async ()=>{
            summary.Text=healthSummary;run.IsEnabled=!healthBusy&&trialCancellation==null;run.Content=healthBusy?"Проверяем…":"▶  Проверить всё";
            copy.Visibility=details.Visibility=!healthBusy&&lastHealthReport!=null?Visibility.Visible:Visibility.Collapsed;
            copy.IsEnabled=details.IsEnabled=!healthBusy&&lastHealthReport!=null;
            if(healthBusy){content.Visibility=Visibility.Collapsed;details.Content="Открыть отчёт";}content.Text=lastHealthReport??"";
            manage.IsEnabled=!busy&&trialCancellation==null;
            bool managed=connectionState!=null&&connectionState.HasManaged;
            manage.Visibility=managed||observedBypass.Length==0?Visibility.Visible:Visibility.Collapsed;
            manage.Content=managed?"Остановить профиль":"Автоподключение";
            active.IsEnabled=!checking&&!busy&&trialCancellation==null;
            active.Content=checking?"Проверяем…":"Проверить активный обход";
            if(reading)return;reading=true;
            try{
                var data=await Task.Run(()=>new[]{
                    Reading(()=>{var ids=StrategyTrials.Detect().Where(x=>x.StartsWith("winws",StringComparison.OrdinalIgnoreCase)).ToArray();
                        return core.Engine().Item1?"✓   Работает     "+(ids.Length==0?"PID —":string.Join(", ",ids)):"Остановлен   ·   PID —";}),
                    Reading(Status),Reading(()=>{var n=NetworkContext.Read();return n.VpnActive?"◇   VPN / TUN активен":n.TunnelPossible?"◇   Возможен VPN / TUN":"Не обнаружен";}),Reading(()=>core.Dns())});
                for(int i=0;i<4;i++){
                    cells[i].Text=data[i]=="Активна"?"✓   Активна":data[i];
                    if(data[i].StartsWith("◇"))cells[i].SetResourceReference(TextBlock.ForegroundProperty,"Caution");
                    else cells[i].SetResourceReference(TextBlock.ForegroundProperty,cells[i].Text.StartsWith("✓")?"Good":"Ink");
                }
            }finally{reading=false;}
        };refreshKit();
    }
    static string Reading(Func<string> read){
        try{var v=read();return string.IsNullOrWhiteSpace(v)?"Нет данных":v;}catch(Exception ex){return "Нет данных · "+ex.GetBaseException().Message;}
    }
    void Journal(){
        var tools=new WrapPanel();Panel.Children.Add(tools);
        var search=Input(tools,journalQuery,"Найти в журнале");search.Width=285;
        var filter=new CheckBox{Content="Только ошибки",IsChecked=errorsOnly,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(20,8,25,8),FontSize=16};
        filter.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty,"Ink");tools.Children.Add(filter);
        var export=Btn(tools,"Экспорт…");var open=Btn(tools,"↗  Открыть файл");
        tools.SizeChanged+=delegate{export.Margin=new Thickness(Math.Max(0,tools.ActualWidth-search.ActualWidth-filter.ActualWidth-open.ActualWidth-export.ActualWidth-66),0,9,0);};
        var feedback=Txt(Panel,"",15,false,"Muted");
        var table=new StackPanel();
        var headers=new System.Collections.Generic.List<Border>();
        table.SizeChanged+=delegate{
            foreach(var header in headers)header.Visibility=table.ActualWidth<560?Visibility.Collapsed:Visibility.Visible;
        };
        var history=new ScrollViewer{Content=table,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        Panel.Children.Add(history);
        Action fit=()=>history.Height=Math.Max(140,Find<ScrollViewer>("ContentScroll").ActualHeight-80-Find<Grid>("PageHead").ActualHeight-tools.ActualHeight-feedback.ActualHeight);
        SizeChangedEventHandler resizeHistory=delegate{fit();};
        var viewport=Find<ScrollViewer>("ContentScroll");
        history.Loaded+=delegate{viewport.SizeChanged+=resizeHistory;fit();};
        history.Unloaded+=delegate{viewport.SizeChanged-=resizeHistory;};
        history.SizeChanged+=delegate{fit();};tools.SizeChanged+=delegate{fit();};feedback.SizeChanged+=delegate{fit();};fit();
        Func<string,bool> error=x=>DeskCore.EventMessage(x).StartsWith("[Ошибка]",StringComparison.OrdinalIgnoreCase);
        Func<string,bool> match=x=>(!errorsOnly||error(x))&&x.IndexOf(journalQuery,StringComparison.OrdinalIgnoreCase)>=0;
        string[] previousLines=null;
        int previousCount=-1;
        var cache=new System.Collections.Generic.Dictionary<string,DockPanel>();
        Action draw=null;
        draw=()=>{
            var indices=Enumerable.Range(0,Math.Min(100,core.Events.Count)).Where(k=>match(core.Events[k])).ToArray();
            var lines=indices.Select(k=>core.Events[k]).ToArray();
            if(previousLines!=null&&previousCount==core.Events.Count&&previousLines.SequenceEqual(lines))return;
            previousCount=core.Events.Count;
            var scroll=history;double offset=scroll.VerticalOffset;
            var anchor=table.Children.OfType<Border>().FirstOrDefault(x=>x.TranslatePoint(new Point(),scroll).Y>=0);
            double y=anchor==null?0:anchor.TranslatePoint(new Point(),scroll).Y;
            previousLines=lines;table.Children.Clear();headers.Clear();string last=null;
            var used=new System.Collections.Generic.Dictionary<string,DockPanel>();
            for(int i=0;i<lines.Length;i++){
                string line=lines[i];bool valid=DeskCore.HasEventTime(line);
                string date=valid?line.Substring(0,5):"Без даты";
                if(last!=date){
                    DateTime stamp;string title=date;
                    if(DateTime.TryParseExact(date+"."+DateTime.Now.Year,"dd.MM.yyyy",null,System.Globalization.DateTimeStyles.None,out stamp)){
                        if(stamp>DateTime.Today)stamp=stamp.AddYears(-1);
                        title=stamp.ToString("d MMMM yyyy",new System.Globalization.CultureInfo("ru-RU"));
                    }
                    var group=Line(table,55);if(i==0){var total=Txt(group,lines.Length+" из "+core.Events.Count,15,false,"Muted");DockPanel.SetDock(total,Dock.Right);}
                    Txt(group,title,21,true);last=date;
                    var header=Line(table,36);header.SetResourceReference(System.Windows.Controls.Panel.BackgroundProperty,"Inset");
                    Txt(header,"Время",15).Width=140;Txt(header,"Уровень",15).Width=110;Txt(header,"Событие",15);
                    var frame=(Border)header.Parent;
                    headers.Add(frame);
                    frame.Visibility=table.ActualWidth<560?Visibility.Collapsed:Visibility.Visible;
                }
                int first=i;
                DateTime stamp1,stamp2;
                while(valid&&i+1<lines.Length&&DeskCore.HasEventTime(lines[i+1])&&lines[i+1].Substring(0,5)==date&&
                    lines[i+1].Substring(14)==line.Substring(14)&&error(lines[i+1])==error(line)&&
                    indices[i+1]==indices[i]+1&&
                    DateTime.TryParse(line.Substring(6,8),out stamp1)&&DateTime.TryParse(lines[i+1].Substring(6,8),out stamp2)&&
                    Math.Abs((stamp1-stamp2).TotalMinutes)<=5)i++;
                string id=string.Join("\n",lines.Skip(first).Take(i-first+1));while(used.ContainsKey(id))id+=" ";
                DockPanel row;
                if(cache.TryGetValue(id,out row))table.Children.Add((Border)row.Parent);
                else{
                    row=Line(table,42);
                    var metadata=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
                    row.Children.Add(metadata);
                    row.SizeChanged+=delegate{DockPanel.SetDock(metadata,row.ActualWidth<542?Dock.Top:Dock.Left);};
                    if(i>first){
                        var timeline=new StackPanel{Width=140};metadata.Children.Add(timeline);
                        var toggle=Btn(timeline,"▸  ×"+(i-first+1));toggle.Padding=new Thickness(5,0,5,0);toggle.MinHeight=28;
                        Txt(timeline,lines[i].Substring(6,8)+" – "+line.Substring(6,8),13,false,"Muted");
                        var times=Txt(timeline,string.Join("\n",lines.Skip(first).Take(i-first+1).Select(x=>x.Substring(6,8))),14);
                        times.Visibility=Visibility.Collapsed;var amount=i-first+1;
                        toggle.Click+=delegate{bool show=times.Visibility!=Visibility.Visible;times.Visibility=show?Visibility.Visible:Visibility.Collapsed;toggle.Content=(show?"▾":"▸")+"  ×"+amount;};
                    }else Txt(metadata,valid?line.Substring(6,8):"—",16).Width=140;
                    Txt(metadata,error(line)?"■  Ошибка":"▪  Инфо",15,false,error(line)?"Warn":"Muted").Width=110;
                    var msg=Input(row,DeskCore.EventMessage(line),"Сообщение");
                    msg.IsReadOnly=true;msg.BorderThickness=new Thickness(0);msg.Background=Brushes.Transparent;
                    msg.TextWrapping=TextWrapping.Wrap;msg.Padding=new Thickness(0,4,0,4);
                }
                used[id]=row;
            }
            cache=used;
            if(lines.Length==0){
                Txt(table,core.Events.Count==0?"Журнал пуст":"События не найдены",20);
                if(core.Events.Count>0)Btn(table,"Сбросить фильтры").Click+=delegate{filter.IsChecked=errorsOnly=false;search.Clear();draw();};
            }
            if(offset>0&&anchor!=null&&table.Children.Contains(anchor)){table.UpdateLayout();scroll.ScrollToVerticalOffset(offset+anchor.TranslatePoint(new Point(),scroll).Y-y);}
        };
        search.TextChanged+=delegate{journalQuery=search.Text;draw();};filter.Click+=delegate{errorsOnly=filter.IsChecked==true;draw();};
        export.Click+=async delegate{
            var lines=core.Events.Take(100).Where(match).ToArray();var save=new SaveFileDialog{FileName="ZapretDesk.log",Filter="Журнал событий|*.log",Title="Экспорт отфильтрованных событий · "+lines.Length};
            try{if(save.ShowDialog(w)!=true)return;export.IsEnabled=false;string path=save.FileName;
                await Task.Run(()=>File.WriteAllLines(path,lines));feedback.Text="Сохранено событий: "+lines.Length;}
            catch(Exception ex){feedback.Text=ex.Message;}finally{export.IsEnabled=true;if(page==7)export.Focus();}
        };
        open.Click+=delegate{try{Open(core.LogFile);}catch(Exception ex){feedback.Text=ex.Message;}};
        refreshKit=draw;draw();
    }
    void ServicePage(){
        var hero=new DockPanel();var surface=new Border{Child=hero,Padding=new Thickness(24,14,20,14),MinHeight=134,CornerRadius=new CornerRadius(10)};
        Panel.Children.Add(surface);
        var actions=Flow(hero);DockPanel.SetDock(actions,Dock.Right);actions.VerticalAlignment=VerticalAlignment.Center;
        var restart=Btn(actions,"↻   Перезапустить",false,"restart");var stop=Btn(actions,"■   Остановить",false,"stop");var start=Btn(actions,"▶   Запустить",true,"start");
        var words=new StackPanel();var badge=new Border{Child=words,Padding=new Thickness(20,10,20,10),CornerRadius=new CornerRadius(3),HorizontalAlignment=HorizontalAlignment.Left,MinWidth=246};hero.Children.Add(badge);
        var label=Txt(words,"СОСТОЯНИЕ СЛУЖБЫ",13,true);var state=Txt(words,"Проверяем…",40);state.FontFamily=Find<TextBlock>("State").FontFamily;
        var identity=Txt(words,core.Settings.Service,16);
        var recovery=new StackPanel{Margin=new Thickness(0,12,0,4)};
        Panel.Children.Add(recovery);
        var recoveryHint=Txt(recovery,"",16,false,"Muted");
        var recoveryActions=Flow(recovery);
        recoveryActions.Margin=new Thickness(0,8,0,0);
        var deploy=Btn(recoveryActions,"Установить службу",true);
        var updates=Btn(recoveryActions,"Обновления ›",false,"nav6");
        var versionInfo=Txt(recovery,"",15,false,"Muted");
        hero.SizeChanged+=delegate{
            bool stacked=hero.ActualWidth<760;
            DockPanel.SetDock(actions,stacked?Dock.Bottom:Dock.Right);
            actions.Margin=stacked?new Thickness(0,10,0,0):new Thickness(0);
            state.FontSize=hero.ActualWidth<520?26:36;
        };
        var heading=Line(Panel,72);heading.Margin=new Thickness(0,10,0,0);
        var services=Btn(heading,"Открыть службы Windows ↗");services.BorderThickness=new Thickness(0);DockPanel.SetDock(services,Dock.Right);
        Txt(heading,"Параметры службы",23,true);
        heading.SizeChanged+=delegate{DockPanel.SetDock(services,heading.ActualWidth<560?Dock.Bottom:Dock.Right);};
        var info=Txt(Panel,serviceError??"",16,false,"Warn");
        services.Click+=delegate{try{Open("services.msc");}catch(Exception ex){info.Text=ex.Message;}};
        var names=new StackPanel();Txt(names,"Системное имя",17,true);Txt(names,"Имя зарегистрированной службы Windows.",15,false,"Muted");
        var form=new WrapPanel();serviceInput=Input(form,serviceDraft??core.Settings.Service,"Системное имя");var input=serviceInput;
        input.Width=218;input.Margin=new Thickness(0,0,10,0);var save=Btn(form,"Сохранить");
        var nameRow=Pair(Panel,names,form,42,58);nameRow.MinHeight=88;names.VerticalAlignment=form.VerticalAlignment=VerticalAlignment.Center;
        var mode=new StackPanel();Txt(mode,"Тип запуска",17,true);var modeHint=Txt(mode,"Читаем параметры Windows…",15,false,"Muted");
        var options=new WrapPanel();var automatic=Btn(options,"Автоматически");var manual=Btn(options,"Вручную");
        var typeRow=Pair(Panel,mode,options,42,58);typeRow.MinHeight=88;mode.VerticalAlignment=options.VerticalAlignment=VerticalAlignment.Center;
        string startup="";
        Action draw=()=>{
            var snapshot=connectionState;
            var service=snapshot==null?null:snapshot.Service;
            if(service!=null && service.Name!=core.Settings.Service)service=null;
            bool running=service!=null && service.State==System.ServiceProcess.ServiceControllerStatus.Running;
            bool missing=service!=null && service.Kind==ServiceKind.Missing;
            bool external=service!=null && service.Kind==ServiceKind.External;
            bool verified=service!=null && service.Kind==ServiceKind.Verified;
            bool locked=busy||syncing||trialCancellation!=null||servicePending!=null;
            bool catalogReady=ProtectedFlowseal.ValidVersion(core.Settings.Release)&&Directory.Exists(core.Settings.Folder);
            string profile=chosen??core.Settings.Strategy;
            bool selected=catalogReady&&WinwsProfile.ValidName(profile)&&File.Exists(Path.Combine(core.Settings.Folder,profile));
            state.Text=servicePending??(service==null?"Проверяем…":service.StatusText);
            startup=service==null?"":service.StartupText??"";
            deploy.Visibility=missing||external||verified?Visibility.Visible:Visibility.Collapsed;
            deploy.Content=missing?"Установить службу":external?"Взять под управление":"Применить к службе";
            deploy.IsEnabled=selected&&!locked&&service!=null&&snapshot.CanDeploy;
            updates.Visibility=catalogReady?Visibility.Collapsed:Visibility.Visible;
            recoveryHint.Text=missing?"Установка запустит службу с выбранной стратегией.":
                external?"Служба установлена отдельно. Для управления можно применить проверенный пакет Desk.":
                verified?"Профиль и настройки каталога вступают в силу после применения к службе.":
                service==null?"":service.Error??"";
            if(deploy.Visibility==Visibility.Visible&&!selected)
                recoveryHint.Text=catalogReady?"Выберите стратегию в каталоге Flowseal.":"Загрузите каталог Flowseal в разделе «Обновления».";
            if(missing&&snapshot.EngineRunning)
                recoveryHint.Text="Перед установкой службы остановите работающий WinWS.";
            else if(external&&running)
                recoveryHint.Text="Перед передачей под управление остановите внешнюю службу в «Службах Windows».";
            else if(verified&&snapshot.HasExternal)
                recoveryHint.Text="Обнаружен сторонний WinWS. Остановите его перед запуском или перезапуском службы.";
            else if(verified&&running&&service.Disabled)
                recoveryHint.Text="Для перезапуска или обновления сначала измените тип запуска службы.";
            recoveryHint.Visibility=string.IsNullOrEmpty(recoveryHint.Text)?Visibility.Collapsed:Visibility.Visible;
            versionInfo.Text="Каталог Flowseal · "+(core.Settings.Release??"—")+"    Служба · "+
                (service==null||service.Version==null?"—":service.Version+" / "+Path.GetFileNameWithoutExtension(service.Profile));
            if(service!=null&&!string.IsNullOrEmpty(service.Executable))versionInfo.Text+="\n"+service.Executable;
            bool active=running&&(verified||external);
            surface.Background=(Brush)w.Resources["Surface"];badge.Background=active?Brush("#BFE785"):(Brush)w.Resources["Inset"];
            foreach(var t in new[]{label,state,identity})t.Foreground=active?Brush("#182015"):(Brush)w.Resources["Ink"];
            restart.Background=Brushes.Transparent;stop.SetResourceReference(Button.ForegroundProperty,"Ink");stop.SetResourceReference(Button.BorderBrushProperty,"InputEdge");
            restart.Visibility=stop.Visibility=service!=null&&service.CanStop?Visibility.Visible:Visibility.Collapsed;
            start.Visibility=service!=null&&service.CanStart?Visibility.Visible:Visibility.Collapsed;
            start.Content=snapshot!=null&&snapshot.HasManaged?"Переключиться на службу":"▶   Запустить";
            actions.IsEnabled=!locked;
            start.IsEnabled=service!=null&&service.CanStart&&!snapshot.HasExternal;
            restart.IsEnabled=service!=null&&service.CanStop&&!service.Disabled&&!snapshot.HasExternal;
            options.IsEnabled=!locked&&service!=null&&service.CanChangeStartup;
            var value=input.Text.Trim();save.IsEnabled=!locked&&ServiceDeployment.ValidName(value)&&value!=core.Settings.Service;
            input.IsEnabled=!locked;
            Selected(automatic,startup=="Автоматически");Selected(manual,startup=="Вручную");
            automatic.Content=startup=="Автоматически"?"✓  Автоматически":"Автоматически";
            manual.Content=startup=="Вручную"?"✓  Вручную":"Вручную";
            automatic.SetResourceReference(Button.BorderBrushProperty,startup=="Автоматически"?"Link":"Edge");
            manual.SetResourceReference(Button.BorderBrushProperty,startup=="Вручную"?"Link":"Edge");
            modeHint.Text=startup=="Автоматически"||startup=="Вручную"?"":service==null?"Читаем параметры Windows…":startup==""?service.StatusText:startup;modeHint.Visibility=modeHint.Text==""?Visibility.Collapsed:Visibility.Visible;
        };
        deploy.Click+=async delegate{
            try{await RequestServiceDeployment();}
            catch(Exception error){info.Text=serviceError=error.Message;core.Log("[Ошибка] "+serviceError);}
        };
        input.TextChanged+=delegate{serviceDraft=input.Text;draw();};
        save.Click+=delegate{string pending=input.Text.Trim();UpdateOptions(()=>core.Settings.Service=pending,()=>{serviceDraft=serviceError=null;Navigate(4);});};
        foreach(var btn in new[]{restart,start,stop})btn.Click+=delegate{serviceError=null;info.Text="";w.Dispatcher.BeginInvoke(draw);};
        foreach(var btn in new[]{automatic,manual})btn.Click+=async delegate{
            if((btn==automatic&&startup=="Автоматически")||(btn==manual&&startup=="Вручную"))return;
            serviceError=null;options.IsEnabled=actions.IsEnabled=save.IsEnabled=false;
            try{await ChangeServiceStartup(btn==automatic);}
            catch(Exception ex){serviceError=ex.GetBaseException().Message;if(page==4)Navigate(4);}
            finally{if(page==4&&refreshKit!=null)refreshKit();}
        };
        serviceSnapshotChanged=delegate{draw();};
        refreshKit=draw;draw();
    }
}








