using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;

partial class Program {
    async Task RequestServiceDeployment() {
        if (busy || syncing || trialCancellation != null) return;
        var service = connectionState == null ? null : connectionState.Service;
        if (service == null || service.Name != core.Settings.Service)
            throw new InvalidOperationException("Дождитесь проверки службы Windows.");
        if (!connectionState.CanDeploy)
            throw new InvalidOperationException("Текущее состояние WinWS или службы не позволяет применить настройки.");
        string version = core.Settings.Release;
        string file = chosen ?? core.Settings.Strategy;
        if (!ProtectedFlowseal.ValidVersion(version) || !WinwsProfile.ValidName(file) ||
            !File.Exists(Path.Combine(core.Settings.Folder, file)))
            throw new InvalidOperationException("Выберите стратегию в каталоге Flowseal.");
        string profile = Path.GetFileNameWithoutExtension(file);
        string action;
        if (service.Kind == ServiceKind.Missing) {
            var result = MessageBox.Show(w, "Установить и запустить «" + service.Name + "» со стратегией " + profile +
                "?\n\nДа — запускать автоматически при загрузке Windows.\nНет — запускать вручную.\nОтмена — вернуться без установки.",
                "Установка службы Flowseal", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (result == MessageBoxResult.Cancel) return;
            action = "deploy:" + (result == MessageBoxResult.Yes ? "auto" : "manual") + ":-";
        } else {
            if (service.Kind != ServiceKind.External && service.Kind != ServiceKind.Verified)
                throw new InvalidOperationException("Эта служба не поддерживает обновление из Zapret Desk.");
            string message = "Применить к «" + service.Name + "» выпуск " + version + " и стратегию " + profile + "?";
            if (service.Kind == ServiceKind.External)
                message += "\n\nТекущий файл: " + service.Executable + "\nСлужба перейдёт под управление Zapret Desk.";
            if (MessageBox.Show(w, message, "Применение настроек службы", MessageBoxButton.OKCancel, MessageBoxImage.Question)
                != MessageBoxResult.OK) return;
            action = "deploy:update:" + ProtectedFlowseal.HashText(service.Command);
        }
        action += ":" + EncodeProfile(service.Name) + ":" + EncodeProfile(version) + ":" + EncodeProfile(file);
        busy = true;
        serviceError = null;
        servicePending = service.Kind == ServiceKind.Missing ? "Устанавливаем службу…" : "Применяем настройки…";
        if (refreshKit != null) refreshKit();
        try {
            if (StrategyTrials.IsElevated()) {
                await Task.Run(() => ExecuteServiceDeployment(core, action));
            } else {
                string executable;
                using (var current = Process.GetCurrentProcess()) executable = current.MainModule.FileName;
                var start = new ProcessStartInfo(executable, "--deploy-service " + action) { Verb = "runas", UseShellExecute = true };
                using (var process = Process.Start(start)) {
                    if (process == null) throw new InvalidOperationException("Не удалось запустить установщик службы.");
                    int result = await Task.Run(() => { process.WaitForExit(); return process.ExitCode; });
                    if (result != 0) throw new InvalidOperationException("Применение настроек службы завершилось ошибкой.");
                }
            }
            core.Log("Служба " + service.Name + " · Flowseal " + version + " / " + Path.GetFileNameWithoutExtension(file));
        } catch (Win32Exception error) {
            serviceError = error.NativeErrorCode == 1223 ? "Запрос прав администратора отменён." : error.Message;
            core.Log("[Ошибка] Установка службы: " + serviceError);
        } catch (Exception error) {
            serviceError = error.Message;
            core.Log("[Ошибка] Установка службы: " + serviceError);
        } finally {
            busy = false;
            servicePending = null;
            if (page == 4) Navigate(4);
            Refresh();
        }
    }

    static int RunServiceDeployment(string action) {
        try {
            if (!StrategyTrials.IsElevated()) throw new InvalidOperationException("Для установки службы требуются права администратора.");
            ExecuteServiceDeployment(new DeskCore(), action).GetAwaiter().GetResult();
            return 0;
        } catch (Exception error) {
            MessageBox.Show(error.Message, "Установка службы Flowseal", MessageBoxButton.OK, MessageBoxImage.Warning);
            return 1;
        }
    }

    static Task ExecuteServiceDeployment(DeskCore data, string action) {
        var parts = action.Split(':');
        if (action.Length > 1024 || parts.Length != 6 || parts[0] != "deploy" ||
            (parts[1] != "auto" && parts[1] != "manual" && parts[1] != "update"))
            throw new InvalidOperationException("Недопустимая операция установки службы.");
        string name = DecodeDeploymentField(parts[3]);
        string version = DecodeDeploymentField(parts[4]);
        string file = DecodeDeploymentField(parts[5]);
        if (data.Settings.Release != version || data.Settings.Service != name)
            throw new InvalidOperationException("Каталог или имя службы изменились. Подтвердите операцию повторно.");
        bool? automatic = parts[1] == "update" ? (bool?)null : parts[1] == "auto";
        return ServiceDeployment.Apply(name, data.Home, data.Settings.Folder, version, file, automatic, parts[2]);
    }

    static string DecodeDeploymentField(string token) {
        return System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(token));
    }
}
