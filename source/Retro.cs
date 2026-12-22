using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using Forms=System.Windows.Forms;

partial class Program {
    string servicePending;
    bool lit;
    readonly int[] roots={0,1,2,5};
    readonly string[] sections={"Подключение","Стратегии","Диагностика","Настройки"};
    Button[] tabs=new Button[4];
    static BitmapSource Sprite(string id){
        using(var s=Assembly.GetExecutingAssembly().GetManifestResourceStream(id+".png"))
            return BitmapFrame.Create(s,BitmapCreateOptions.None,BitmapCacheOption.OnLoad);
    }
    ContextMenu RetroMenu(Button anchor, double minWidth){
        var menu = new ContextMenu { MinWidth = minWidth, PlacementTarget = anchor };
        menu.Resources.MergedDictionaries.Add(w.Resources);
        menu.Style = (Style)w.Resources["RetroMenu"];
        anchor.ContextMenu = menu;
        anchor.Click += delegate {
            menu.MinWidth = Math.Max(minWidth, anchor.ActualWidth);
            menu.IsOpen = true;
        };
        return menu;
    }

    void SetupRetro(){
        Find<Image>("BrandLogo").Source=Sprite("brand");
        Find<Image>("Terminal").Source=Sprite("terminal");
        var dir=Path.Combine(Path.GetTempPath(),"ZapretDesk-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string file=Path.Combine(dir,"ZapretPixel.ttf");
        using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("ZapretPixel.ttf"))
        using(var output=File.Create(file))stream.CopyTo(output);
        w.Closed+=delegate{try{File.Delete(file);Directory.Delete(dir);}catch(IOException){}catch(UnauthorizedAccessException){}};
        var font=new FontFamily(new Uri(dir+Path.DirectorySeparatorChar),"./#Zapret Pixel");
        foreach(var id in new[]{"Brand","State"}){
            var block=Find<TextBlock>(id);block.FontFamily=font;block.FontWeight=FontWeights.Normal;
        }
        var menu=Find<Button>("MenuButton");
        var list=RetroMenu(menu,180);
        for(int i=0;i<4;i++){
            int n=i;
            var b=tabs[i]=new Button{Content=sections[i],Tag="nav"+roots[i],Background=Brushes.Transparent,
                BorderThickness=new Thickness(0,0,0,4),FontWeight=FontWeights.SemiBold,Padding=new Thickness(6,0,6,0)};
            Find<StackPanel>("Tabs").Children.Add(b);
            b.PreviewKeyDown+=(s,e)=>{
                if(e.Key!=Key.Right&&e.Key!=Key.Left)return;
                int j=(n+(e.Key==Key.Right?1:3))%4;Navigate(roots[j]);tabs[j].Focus();e.Handled=true;
            };
            var item=new MenuItem{Header=sections[i]};
            item.Click+=delegate{Navigate(roots[n]);w.Dispatcher.BeginInvoke(new Action(()=>Find<TextBlock>(n==0?"State":"TitleText").Focus()));};
            list.Items.Add(item);
        }
        MakeTable();
        var hero=Find<Grid>("Hero");
        hero.SizeChanged+=delegate{
            double x=hero.ActualWidth,y=hero.ActualHeight;
            var shape=new StreamGeometry();
            using(var g=shape.Open()){
                g.BeginFigure(new Point(12,0),true,true);
                g.PolyLineTo(new[]{new Point(x-12,0),new Point(x-12,6),new Point(x-6,6),new Point(x-6,12),new Point(x,12),new Point(x,y-12),new Point(x-6,y-12),new Point(x-6,y-6),new Point(x-12,y-6),new Point(x-12,y),new Point(12,y),new Point(12,y-6),new Point(6,y-6),new Point(6,y-12),new Point(0,y-12),new Point(0,12),new Point(6,12),new Point(6,6),new Point(12,6)},true,false);
            }
            hero.Clip=shape;
        };
        w.ContentRendered+=delegate{ResizeRetro();};
        Find<Grid>("Navigation").SizeChanged+=delegate{ResizeRetro();};
        w.StateChanged+=delegate{
            var maximize=Find<Button>("cap1");
            bool maximized=w.WindowState==WindowState.Maximized;
            maximize.Content=maximized?"\uE923":"\uE922";
            AutomationProperties.SetName(maximize,maximized?"Восстановить":"Развернуть");
        };
        ResizeRetro();
    }
    void LayoutSub(double width){
        var subnav=Find<WrapPanel>("Secondary");
        Grid.SetRow(subnav,width<1060?1:0);subnav.HorizontalAlignment=width<1060?HorizontalAlignment.Left:HorizontalAlignment.Right;
        Find<TextBlock>("TitleText").FontSize=width<640?27:36;
    }
    void Navigation(int index){
        LayoutSub(Find<Grid>("Navigation").ActualWidth);
        int group=index<2?index:index==2||index==3||index==7?2:3;
        for(int i=0;i<4;i++){
            tabs[i].SetResourceReference(Button.ForegroundProperty,i==group?"Ink":"Muted");
            if(i==group)tabs[i].SetResourceReference(Button.BorderBrushProperty,"Link");
            else tabs[i].BorderBrush=Brushes.Transparent;
        }
        Find<Button>("MenuButton").Content=sections[group]+"  ▾";
        var secondary=Find<WrapPanel>("Secondary");
        secondary.Children.Clear();
        Find<TextBlock>("Subtitle").Visibility=Visibility.Collapsed;
        if(group==2||group==3){
            foreach(int id in group==2?new[]{2,3,7}:new[]{4,9,6,5,8}){
                string label=id==2?"Обзор":id==3?"Инструменты":id==7?"Журнал":id==4?"Служба":id==9?"Сеть и DNS":id==5?"Приложение":titles[id];
                var tab=Control(secondary,label,"nav"+id);
                bool current=index==id;
                Selected(tab,current);tab.Margin=new Thickness(0);tab.FontSize=15;
                tab.BorderThickness=new Thickness(0,0,0,3);tab.SetResourceReference(Button.BorderBrushProperty,current?"Link":"Surface");
                if(current)tab.SetResourceReference(Button.ForegroundProperty,"Good");
            }
            
        }
    }
    void PaintTheme(){
        foreach(var row in rows)row.Logo.OpacityMask=new ImageBrush(row.Source);
        foreach(var row in rows)row.Logo.SetResourceReference(Border.BackgroundProperty,"Ink");
        InkPanel();
    }
    void InkPanel(){
        var ink=lit?Brush("#182015"):(Brush)w.Resources["Ink"];
        foreach(string id in new[]{"State","Meta","Kicker","SwitchLabel","ServiceReading","ServiceMark","Failure"})Find<TextBlock>(id).Foreground=ink;
        Find<Button>("Switch").BorderBrush=ink;
        var card=Find<Border>("HeroCard");
        card.Background=lit?Brush("#BFE785"):(Brush)w.Resources["Surface"];
        card.BorderBrush=lit?card.Background:(Brush)w.Resources["Edge"];
    }
    void ShowFailure(string text){
        Set("Failure",text??"");Find<TextBlock>("Failure").Visibility=string.IsNullOrEmpty(text)?Visibility.Collapsed:Visibility.Visible;
        if(!string.IsNullOrEmpty(text))core.Log("[Ошибка] "+text);
    }
    void ShowConnectionDetail(string message){
        var detail=Find<TextBlock>("Detail");
        detail.Text=message??"";
        detail.Visibility=string.IsNullOrWhiteSpace(message)?Visibility.Collapsed:Visibility.Visible;
    }
    void PaintEngine(ConnectionSnapshot state){
        bool running=state!=null && state.EngineRunning;
        lit=running;InkPanel();Find<TextBlock>("State").ToolTip=null;
        Set("State",state==null?"Статус неизвестен":running?"WinWS работает":"WinWS остановлен");
        string profile=running&&!string.IsNullOrWhiteSpace(state.Profile)?Path.GetFileNameWithoutExtension(state.Profile):null;
        Set("Meta",running?state.OwnerText+"   ·   "+(profile==null?"Профиль не определён":"Активная стратегия: "+profile)+
            "   ·   В работе: "+state.Elapsed:"Активная стратегия: —");
        var connect=Find<Button>("AutoConnectButton");
        bool managed=state!=null&&state.HasManaged;
        connect.Visibility=managed||(!running&&observedBypass.Length==0)?Visibility.Visible:Visibility.Collapsed;
        connect.IsEnabled=state!=null&&!busy&&trialCancellation==null&&!checking&&!syncing;
        Set("AutoConnectLabel",managed?"Остановить профиль":"Автоподключение");
        var service=state==null?null:state.Service;
        bool stop=service!=null && service.CanStop, start=service!=null && service.CanStart;
        var b=Find<Button>("Switch");
        Set("ServiceReading","Служба Windows · "+(service==null?"нет данных":service.StatusText.ToLowerInvariant()));
        b.Tag=stop?"stop":start?"start":"nav4";
        b.IsEnabled=servicePending==null&&!busy&&trialCancellation==null&&!(start&&state.HasExternal);
        b.ToolTip=start&&state.HasExternal?"Остановите внешний процесс WinWS в приложении, где он запущен.":null;
        Set("SwitchLabel",servicePending??(stop?"Остановить службу":start?(state.HasManaged?"Переключиться на службу":"Запустить службу"):"Управление службой"));
        Find<TextBlock>("ServiceMark").FontFamily=new FontFamily(stop?"Segoe UI Symbol":"Segoe MDL2 Assets");
        Set("ServiceMark",stop?"\u25A0":start?"\uE768":"\uE713");
        ResizeRetro();
    }
    void ResizeRetro(){
        double width=Find<Grid>("Navigation").ActualWidth;if(width<=0)width=1200;
        bool small=width<640;
        double edge=small?16:width<900?24:32;
        Find<StackPanel>("Body").Margin=new Thickness(edge,20,edge,24);
        Find<Grid>("Navigation").Margin=new Thickness(0);
        LayoutSub(width);
        var strip=Find<StackPanel>("Tabs");strip.Margin=new Thickness(edge,0,0,0);
        strip.Visibility=small?Visibility.Collapsed:Visibility.Visible;
        var menu=Find<Button>("MenuButton");menu.Visibility=small?Visibility.Visible:Visibility.Collapsed;menu.Margin=new Thickness(edge,3,0,3);
        foreach(var b in tabs){b.FontSize=width<760?16:21;b.Margin=new Thickness(0,0,width<820?8:51,0);}
        Find<TextBlock>("Brand").FontSize=width<480?18:32;
        Find<Image>("BrandLogo").Margin=width<480?new Thickness(8,0,6,0):new Thickness(28,0,16,0);
        int scale=!lit||width<900?0:width<1120?2:3;
        var art=Find<Image>("Terminal");art.Visibility=scale>0?Visibility.Visible:Visibility.Collapsed;
        art.Width=130*scale;art.Height=66*scale;
        Find<StackPanel>("Info").Margin=new Thickness(width<900?edge:44,12,scale==0?edge:scale*130+16,14);
        
        Find<TextBlock>("State").FontSize=small?30:width<900?36:width<1120?40:46;
        Find<TextBlock>("State").LineHeight=small?38:width<900?44:width<1120?48:56;
        Find<TextBlock>("Meta").FontSize=small?16:20;
        Find<TextBlock>("SwitchLabel").FontSize=small?16:19;
        DockPanel.SetDock(Find<Button>("AutoConnectButton"),small?Dock.Bottom:Dock.Right);
        Find<TextBlock>("ReachTitle").FontSize=small?21:28;
        Find<TextBlock>("CheckSummary").FontSize=small?14:18;
        var check=Find<Button>("CheckButton");
        Grid.SetRow(check,small?1:0);check.HorizontalAlignment=small?HorizontalAlignment.Left:HorizontalAlignment.Right;
        check.Margin=new Thickness(0,small?8:0,0,0);
        Find<StackPanel>("SummaryBox").Margin=new Thickness(0,0,small?0:224,0);
        header.Resize(small);foreach(var row in rows)row.Resize(small);
    }
    class SiteLine {
        public Grid Grid=new Grid{MinHeight=41};
        public Border Logo=new Border{VerticalAlignment=VerticalAlignment.Center};
        public BitmapSource Source;
        public TextBlock Name=new TextBlock{TextWrapping=TextWrapping.Wrap};
        public TextBlock Status=new TextBlock{TextWrapping=TextWrapping.Wrap};
        public TextBlock Time=new TextBlock{TextWrapping=TextWrapping.Wrap,HorizontalAlignment=HorizontalAlignment.Right};
        public TextBlock Mark=new TextBlock{FontFamily=new FontFamily("Segoe MDL2 Assets")};
        public void Resize(bool compact){
            int pad=compact?8:16;
            Grid.Margin=new Thickness(pad,0,pad,0);
            Name.FontWeight=Status.FontWeight=Time.FontWeight=FontWeights.Medium;
            Logo.Width=Logo.Height=compact?20:32;
            Logo.Margin=new Thickness(0,0,compact?5:pad,0);
            foreach(var t in new[]{Name,Status,Time,Mark})t.FontSize=compact?16:20;
            Grid.ColumnDefinitions[1].Width=compact?new GridLength(128):new GridLength(39.5,GridUnitType.Star);
            Grid.ColumnDefinitions[2].Width=compact?new GridLength(69):new GridLength(20,GridUnitType.Star);
        }
    }
    SiteLine[] rows;
    SiteLine header;
    void MakeTable(){
        rows=new SiteLine[core.Sites.Length];
        string[] names={"YouTube","Discord","Telegram","X (Twitter)","Reddit"};
        for(int i=-1;i<rows.Length;i++){
            var r=new SiteLine();
            var grid=r.Grid;
            foreach(double k in new[]{40.5,39.5,20})grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(k,GridUnitType.Star)});
            var cell=new DockPanel();grid.Children.Add(cell);
            var result=new DockPanel();Grid.SetColumn(result,1);grid.Children.Add(result);
            result.Children.Add(r.Mark);result.Children.Add(r.Status);
            Grid.SetColumn(r.Time,2);grid.Children.Add(r.Time);
            if(i<0){
                header=r;cell.Children.Add(r.Name);r.Name.Text="Сервис";r.Status.Text="Состояние";r.Time.Text="Отклик";
                foreach(var t in new[]{r.Name,r.Status,r.Time})t.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
            }else{
                rows[i]=r;r.Name.Text=i<5?names[i]:new Uri(core.Sites[i]).Host;
                if(i<5)r.Source=Sprite(new[]{"youtube","discord","telegram","x","reddit"}[i]);
                RenderOptions.SetBitmapScalingMode(r.Logo,BitmapScalingMode.NearestNeighbor);
                cell.Children.Add(r.Logo);
                var link=new Button{Tag="url"+i,Background=Brushes.Transparent,BorderBrush=Brushes.Transparent,Content=r.Name,
                    HorizontalAlignment=HorizontalAlignment.Left,Padding=new Thickness(1),ToolTip=core.Sites[i]};
                AutomationProperties.SetName(link,r.Name.Text);
                Action underline=()=>r.Name.TextDecorations=link.IsMouseOver||link.IsKeyboardFocused?TextDecorations.Underline:null;
                link.MouseEnter+=delegate{underline();};link.MouseLeave+=delegate{underline();};
                link.GotKeyboardFocus+=delegate{underline();};link.LostKeyboardFocus+=delegate{underline();};
                cell.Children.Add(link);Result(i,"—","—",null);
            }
            var line=new Border{Child=grid,BorderThickness=new Thickness(0,0,0,1)};
            line.SetResourceReference(Border.BorderBrushProperty,"Edge");
            Find<StackPanel>("Results").Children.Add(line);
        }
        if(rows.Length==0){Set("CheckSummary","Нет сервисов для проверки");Find<Button>("CheckButton").IsEnabled=false;}
    }
    void Result(int i,string value,string time,bool? ok){
        var r=rows[i];bool timeout=value=="Тайм-аут";
        r.Status.Text=value;r.Time.Text=time;
        r.Mark.Background=ok==true?Brush("#B6F65B"):Brushes.Transparent;
        r.Mark.Text=ok==null?"":ok.Value?"\uE73E":timeout?"\uE7BA":"\uE711";
        r.Mark.Margin=new Thickness(0,0,ok==null?0:12,0);
        foreach(var t in new[]{r.Mark,r.Status}){
            if(t==r.Mark&&ok==true)t.Foreground=Brush("#182015");
            else if(timeout)t.SetResourceReference(TextBlock.ForegroundProperty,"Caution");
            else t.SetResourceReference(TextBlock.ForegroundProperty,ok==null?"Muted":ok.Value?"Good":"Warn");
        }
    }
    Tuple<string,string,bool>[] previous;
    string completedAt;
    async Task CheckSites(){
        if(checking||rows.Length==0)return;
        checking=true;
        var check=Find<Button>("CheckButton");
        bool hadFocus=check.IsKeyboardFocused;
        bool moved=false;
        KeyboardFocusChangedEventHandler track=(o,e)=>{if(e.NewFocus!=null&&e.NewFocus!=check)moved=true;};
        check.IsEnabled=false;Find<Button>("AutoConnectButton").IsEnabled=false;
        w.PreviewGotKeyboardFocus+=track;Set("CheckLabel","Проверяем…");
        var batch=new Tuple<string,string,bool>[rows.Length];
        int finished=0;
        try{
            Set("CheckSummary","Проверяем доступность…");
            for(int i=0;i<rows.Length;i++)Result(i,"Проверяется…","—",null);
            await Task.WhenAll(Enumerable.Range(0,rows.Length).Select(async i=>{
                var item=batch[i]=await core.Check(i);
                Result(i,item.Item1,item.Item2,item.Item3);
                Set("CheckSummary","Проверено "+(++finished)+" из "+rows.Length);
            }));
            previous=batch;completedAt=DateTime.Now.ToString("HH:mm:ss");
            string summary="Доступны "+batch.Count(x=>x.Item3)+" из "+batch.Length;
            Set("CheckSummary",summary+"  ·  "+completedAt);
            core.Log(summary);
            if(core.Settings.Notices&&tray!=null){tray.Visible=true;tray.ShowBalloonTip(3000,"Zapret Desk",summary,Forms.ToolTipIcon.Info);}
        }catch(Exception ex){
            for(int i=0;i<rows.Length;i++){
                if(previous==null)Result(i,"—","—",null);
                else Result(i,previous[i].Item1,previous[i].Item2,previous[i].Item3);
            }
            Set("CheckSummary","Не удалось выполнить проверку. "+ex.GetBaseException().Message+(previous==null?"":" · Данные на "+completedAt));
        }finally{
            checking=false;check.IsEnabled=true;Set("CheckLabel","Проверить сайты");
            Find<Button>("AutoConnectButton").IsEnabled=connectionState!=null&&!busy&&trialCancellation==null&&!syncing;
            w.PreviewGotKeyboardFocus-=track;
            if(page==0&&hadFocus&&!moved)check.Focus();
            var block=Find<TextBlock>("CheckSummary");
            AutomationProperties.SetLiveSetting(block,AutomationLiveSetting.Polite);
            var peer=UIElementAutomationPeer.CreatePeerForElement(block);
            if(peer!=null)peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            AutomationProperties.SetLiveSetting(block,AutomationLiveSetting.Off);
        }
    }
}











