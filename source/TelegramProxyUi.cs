using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

partial class Program {
    TelegramProxyRuntime telegramProxy;
    TelegramProxyBinary telegramBinary,telegramLastStarted;
    CancellationTokenSource telegramOperation;
    Action refreshTelegramPage;
    string telegramStatus;
    bool telegramClosing,telegramExternal;
    string TelegramHome {get{return Path.Combine(core.Home,"TelegramProxy");}}
    TelegramProxyOptions TelegramSettings {get{return core.Settings.Telegram??new TelegramProxyOptions();}}

    void TelegramPage() {
        var main=Card(Panel,"Локальный прокси MTProto","\uE774");
        var state=Caption("",18,true);
        main.Children.Add(state);
        var version=Note(main,"");
        var feedback=Note(main,"");
        feedback.TextWrapping=TextWrapping.Wrap;
        var actions=Flow(main);
        var start=Btn(actions,"Запустить",true,"tg-start");
        var retry=Btn(actions,"Проверить снова",true);
        retry.Click+=delegate{telegramStatus=null;WatchTelegram();RefreshTelegramPage();};
        var stop=Control(actions,"Остановить","tg-stop");
        var restart=Control(actions,"Перезапустить","tg-restart");
        var connect=Control(actions,"Открыть в Telegram ↗","tg-open");
        var copy=Control(actions,"Скопировать ссылку","tg-copy");
        var session=Control(main,"Запустить в текущем сеансе","tg-session");

        var left=new StackPanel();var right=new StackPanel();
        Pair(Panel,left,right,1,1);
        var settings=Card(left,"Настройки","\uE713");
        var summary=Note(settings,"");
        var edit=Control(settings,"Настроить","tg-settings");
        var tools=Card(right,"Обновления и журнал","\uE895");
        Note(tools,"Модуль загружается из официального релиза Flowseal.");
        var updates=Flow(tools);
        var update=Control(updates,"Проверить обновления","tg-update");
        var log=Control(updates,"Открыть журнал","tg-log");
        Control(updates,"Диагностика","tg-diagnostic");
        Control(updates,"GitHub ↗","tg-github");

        refreshTelegramPage=()=>{
            var proxy=telegramProxy;
            bool waiting=telegramOperation!=null;
            bool missing=proxy!=null&&!proxy.Listener.Available;
            state.Text=proxy==null?(telegramExternal?"Уже работает TG WS Proxy":"Прокси остановлен"):
                missing?(proxy.Listener.Lost?"Прокси потерял локальный порт":"Проверяем локальный порт…"):
                "Прокси работает · 127.0.0.1:"+proxy.Settings.Port;
            if(proxy!=null && proxy.UsesElevatedSession)state.Text+=" · текущий сеанс Windows";
            if(waiting)state.Text="Выполняется операция…";
            version.Text=telegramBinary==null?"Модуль будет загружен при первом запуске.":
                proxy!=null && proxy.Binary.Version!=telegramBinary.Version
                    ?"Работает "+proxy.Binary.Version+" · "+telegramBinary.Version+" готов к запуску"
                    :"Версия "+telegramBinary.Version;
            feedback.Text=telegramStatus??(telegramExternal && proxy==null
                ?"Закройте отдельный TG WS Proxy через его значок в трее, затем запустите прокси здесь."
                :"Откройте ссылку и подтвердите добавление прокси в Telegram Desktop.");
            bool conflict=telegramExternal&&proxy==null&&!waiting;
            state.SetResourceReference(TextBlock.ForegroundProperty,conflict||missing?"Warn":proxy!=null?"Good":"Ink");
            if(conflict)feedback.Text="Закройте отдельный прокси через значок в трее и проверьте снова.";
            else if(missing&&!waiting)feedback.Text="TG WS Proxy не обслуживает 127.0.0.1:"+proxy.Settings.Port+". Дождитесь восстановления или перезапустите прокси.";
            else if(proxy==null&&!waiting&&telegramStatus==null)feedback.Text="Запустите локальный прокси, чтобы подключить Telegram Desktop.";
            retry.Visibility=conflict?Visibility.Visible:Visibility.Collapsed;
            start.Visibility=!waiting&&!conflict&&proxy==null?Visibility.Visible:Visibility.Collapsed;
            stop.Visibility=waiting||proxy!=null?Visibility.Visible:Visibility.Collapsed;
            restart.Visibility=connect.Visibility=copy.Visibility=proxy!=null&&!waiting?Visibility.Visible:Visibility.Collapsed;
            var options=TelegramSettings;
            summary.Text="Порт "+options.Port+" · Автозапуск "+(options.StartWithDesk?"включён":"выключен")+
                "\nCloudflare "+(options.Fallback?"разрешён":"отключён")+" · HTTP/2 "+(options.MediaHttp2?"включён":"выключен");
            session.Visibility=telegramSessionOffer&&proxy==null&&!waiting&&!telegramExternal?Visibility.Visible:Visibility.Collapsed;
            start.IsEnabled=!waiting&&!telegramExternal&&proxy==null;
            stop.Content=waiting?"Отменить":"Остановить";
            stop.IsEnabled=waiting||proxy!=null;
            restart.IsEnabled=!waiting&&proxy!=null;
            connect.IsEnabled=copy.IsEnabled=!waiting&&proxy!=null&&!missing;
            update.IsEnabled=!waiting;
            edit.IsEnabled=!waiting;
            log.IsEnabled=!waiting&&telegramBinary!=null;
        };
        RefreshTelegramPage();
    }

    void RefreshTelegramPage() {
        if(page==8 && refreshTelegramPage!=null)refreshTelegramPage();
    }

    async Task WarmTelegram() {
        try {
            WatchTelegram();
            telegramBinary=await Task.Run(()=>TelegramProxyRelease.FindVerified(TelegramHome));
            RefreshTelegramPage();
            if(TelegramSettings.StartWithDesk && !telegramClosing)
                await TelegramCommand("tg-start");
        } catch(Exception error){telegramStatus=error.GetBaseException().Message;RefreshTelegramPage();}
    }

    void WatchTelegram() {
        if(telegramOperation==null && telegramProxy==null) {
            bool external=TelegramProxyRuntime.IsExternalRunning();
            if(external!=telegramExternal){if(!external)telegramStatus=null;telegramExternal=external;RefreshTelegramPage();}
        }
        if(telegramProxy!=null && telegramOperation==null) {
            if(telegramProxy.ProcessAlive){CheckTelegramListener();return;}
            telegramProxy.Dispose();
            telegramProxy=null;
            telegramStatus="Процесс TG WS Proxy завершился. Проверьте журнал или попробуйте запустить его снова.";
            core.Log("[Ошибка] Процесс TG WS Proxy завершился.");
            RefreshTelegramPage();
        }
    }

    bool CheckTelegramListener() {
        var listener=telegramProxy.Listener;
        bool owned;
        try {owned=telegramProxy.OwnsListener();}
        catch(System.ComponentModel.Win32Exception){owned=false;}
        if(listener.Record(owned))RefreshTelegramPage();
        return listener.Available;
    }

    void CloseTelegram() {
        telegramClosing=true;
        if(telegramOperation!=null)telegramOperation.Cancel();
        if(telegramProxy!=null)telegramProxy.Dispose();
    }

    void SaveTelegram(TelegramProxyOptions options) {
        var previous=core.Settings.Telegram;
        core.Settings.Telegram=options;
        try {core.Save();}
        catch {core.Settings.Telegram=previous;throw;}
    }

    async Task TelegramCommand(string command, TelegramProxyOptions pendingSettings=null) {
        if(command=="tg-stop" && telegramOperation!=null) {
            telegramOperation.Cancel();
            return;
        }
        if(telegramOperation!=null||telegramClosing)return;
        if(command=="tg-github"){Open(TelegramProxyRelease.ReleasesUrl);return;}
        if(command=="tg-copy"||command=="tg-open"){
            if(telegramProxy==null||!CheckTelegramListener())return;
            if(command=="tg-copy"){
                Clipboard.SetText(telegramProxy.Settings.Link);
                telegramStatus="Ссылка скопирована. Откройте её в Telegram Desktop.";
            } else {
                try {Open(telegramProxy.Settings.Link);telegramStatus="Подтвердите добавление прокси в Telegram Desktop.";}
                catch(System.ComponentModel.Win32Exception){telegramStatus="Не найден обработчик ссылок Telegram. Скопируйте ссылку и откройте её в Telegram Desktop.";}
            }
            RefreshTelegramPage();
            return;
        }
        if(command=="tg-log"){TelegramLog();return;}
        if(command=="tg-diagnostic"){await TelegramDiagnostics();return;}
        bool permitSession=(pendingSettings??TelegramSettings).AllowElevatedSession;
        if(command=="tg-session"){
            if(MessageBox.Show(w,"Windows не предоставила обычный токен. Запустить свежий официальный TG WS Proxy с правами текущего сеанса администратора?",
                "TG WS Proxy",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
            permitSession=true;
            command="tg-start";
        }
        if(command=="tg-settings"){
            var next=ShowTelegramSettings(TelegramSettings);
            if(next==null)return;
            if(telegramProxy!=null){
                await TelegramCommand("tg-restart",next);
                return;
            }
            SaveTelegram(next);
            telegramStatus="Настройки сохранены.";
            RefreshTelegramPage();
            return;
        }
        if(telegramProxy==null && command!="tg-update" && command!="tg-stop" && TelegramProxyRuntime.IsExternalRunning()){
            telegramExternal=true;
            telegramStatus="Закройте отдельный TG WS Proxy через его значок в трее, затем запустите прокси здесь.";
            RefreshTelegramPage();
            return;
        }
        var operation=new CancellationTokenSource();
        telegramOperation=operation;
        telegramStatus=null;
        RefreshTelegramPage();
        TelegramProxyRuntime retired=null;
        string failureMessage=null;
        try {
            try {
                if(command=="tg-update"){
                    telegramStatus="Получаем официальный релиз с GitHub…";RefreshTelegramPage();
                    telegramBinary=await TelegramProxyRelease.GetLatestAsync(TelegramHome,operation.Token);
                    telegramStatus=telegramProxy!=null && telegramProxy.Binary.Version!=telegramBinary.Version
                        ?"Обновление готово. Нажмите «Перезапустить», чтобы применить."
                        :"Модуль готов к запуску.";
                    return;
                }
                if(command=="tg-stop"){
                    if(telegramProxy!=null){telegramProxy.Dispose();telegramProxy=null;}
                    telegramStatus="Прокси остановлен.";
                    core.Log("TG WS Proxy остановлен.");
                    return;
                }
                var options=(pendingSettings??TelegramSettings).Copy();
                bool newSecret=!TelegramProxyOptions.ValidSecret(options.Secret);
                if(newSecret)options.Secret=TelegramProxyOptions.GenerateSecret();
                if(telegramProxy==null||command=="tg-restart") {
                    telegramBinary=await Task.Run(()=>TelegramProxyRelease.FindVerified(TelegramHome));
                    operation.Token.ThrowIfCancellationRequested();
                    if(telegramBinary==null) {
                        telegramStatus="Загружаем официальный модуль с GitHub…";RefreshTelegramPage();
                        telegramBinary=await TelegramProxyRelease.GetLatestAsync(TelegramHome,operation.Token);
                    }
                    var previous=telegramProxy;
                    if(previous!=null){
                        operation.Token.ThrowIfCancellationRequested();
                        if(options.Port!=previous.Settings.Port)TelegramProxyRuntime.CheckFreePort(options.Port);
                        retired=previous;
                        previous.Dispose();
                        telegramProxy=null;
                        for(int wait=0;previous.ProcessAlive&&wait<40;wait++)await Task.Delay(100,operation.Token);
                    }
                    telegramStatus="Ожидаем открытия порта 127.0.0.1:"+options.Port+"…";RefreshTelegramPage();
                    var binary=telegramBinary;
                    var runtime=await StartTelegramProxy(binary,options,operation.Token,permitSession);
                    try {
                        operation.Token.ThrowIfCancellationRequested();
                        // Publish the new settings only once the replacement owns its listener.
                        if(pendingSettings!=null||newSecret)SaveTelegram(options);
                    } catch {runtime.Dispose();throw;}
                    telegramProxy=runtime;
                    telegramLastStarted=runtime.Binary;
                    if(runtime.UsesElevatedSession)trustedSessionBinary=runtime.Binary;
                    telegramSessionOffer=false;
                    core.Log("TG WS Proxy "+telegramProxy.Binary.Version+" запущен на локальном порту "+options.Port+".");
                }
                telegramStatus="Порт подтверждён. Доступность переписки и медиа можно проверить в Telegram.";
            } catch(OperationCanceledException){failureMessage=telegramStatus="Операция отменена.";}
            catch(TelegramTokenException error){
                telegramSessionOffer=true;
                failureMessage=error.Message;
                telegramStatus=error.Message+" Можно запустить проверенный релиз в текущем сеансе.";
                core.Log("[Ошибка] TG WS Proxy: "+error.Message);
            }
            catch(Exception error) {
                failureMessage=error.GetBaseException().Message;
                telegramStatus=failureMessage;
                core.Log("[Ошибка] TG WS Proxy: "+telegramStatus);
            }

            if(failureMessage!=null && retired!=null && !telegramClosing) {
                if(operation.IsCancellationRequested){
                    operation.Dispose();
                    telegramOperation=operation=new CancellationTokenSource();
                }
                telegramStatus="Восстанавливаем предыдущие параметры прокси…";
                RefreshTelegramPage();
                try {
                    for(int wait=0;retired.ProcessAlive&&wait<40;wait++)await Task.Delay(100,operation.Token);
                    var restored=await StartTelegramProxy(retired.Binary,retired.Settings,operation.Token,
                        permitSession && retired.UsesElevatedSession && retired.Binary==trustedSessionBinary);
                    if(operation.IsCancellationRequested){restored.Dispose();operation.Token.ThrowIfCancellationRequested();}
                    telegramProxy=restored;
                    telegramSessionOffer=false;
                    telegramStatus=failureMessage+" Восстановлены предыдущие параметры запуска.";
                } catch(Exception error) {telegramStatus=failureMessage+" Восстановление не удалось. "+error.GetBaseException().Message;}
            }
        } finally {
            telegramOperation=null;
            operation.Dispose();
            RefreshTelegramPage();
        }
    }
}






