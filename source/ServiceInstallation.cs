using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

internal static class ServiceDeployment {
    internal static async Task Apply(string name, string home, string catalog, string version, string file,
        bool? installAutomatic, string expectedConfiguration) {
        if (!ValidName(name) || !WinwsProfile.ValidName(file))
            throw new InvalidOperationException("Проверьте системное имя службы и стратегию Flowseal.");
        var package = await ProtectedFlowseal.Get(version, CancellationToken.None).ConfigureAwait(false);
        string data = ProtectedFlowseal.CreateStage("service-data");
        string command;
        try {
            WinwsProfile.PrepareSettings(package, home, catalog, data);
            command = WinwsProfile.Load(package, data, file).ServiceCommand;
            Store(name, command, package, data, file);
        } catch {
            ProtectedFlowseal.RemoveStage(data);
            throw;
        }
        try {
            await ServiceAutomation.Deploy(name, command, installAutomatic, expectedConfiguration).ConfigureAwait(false);
        } catch {
            var registered = ServiceAutomation.Inspect(name);
            if (registered.Kind == ServiceKind.Missing ||
                (!string.IsNullOrEmpty(registered.Command) && registered.Command != command)) {
                ProtectedFlowseal.RemoveStage(RecordPath(name, command));
                ProtectedFlowseal.RemoveStage(data);
            }
            throw;
        }
    }

    internal static bool ValidName(string name) {
        return !string.IsNullOrWhiteSpace(name) && name.Length <= 80 && name == name.Trim() &&
            name.All(c => !char.IsControl(c) && c != '/' && c != '\\');
    }

    static string RecordPath(string service, string command) {
        return Path.Combine(ProtectedFlowseal.Root, "service-" + ServiceAutomation.Target(service, command));
    }

    static void Store(string service, string command, ProtectedFlowseal package, string data, string file) {
        string stage = ProtectedFlowseal.CreateStage("identity");
        try {
            File.WriteAllLines(Path.Combine(stage, "deployment.txt"),
                new[] { package.Version, file, Path.GetFileName(package.DirectoryPath), Path.GetFileName(data) }, Encoding.UTF8);
            ProtectedFlowseal.ProtectTree(stage);
            Directory.Move(stage, RecordPath(service, command));
        } finally { ProtectedFlowseal.RemoveStage(stage); }
    }

    static string[] ReadRecord(string service, string command) {
        if (!ValidName(service) || string.IsNullOrEmpty(command)) return null;
        string folder = RecordPath(service, command);
        if (!Directory.Exists(folder)) return null;
        ProtectedFlowseal.VerifyRoot();
        ProtectedFlowseal.VerifyDirectory(folder);
        string path = Path.Combine(folder, "deployment.txt");
        ProtectedFlowseal.VerifyFile(path);
        string[] fields = File.ReadAllLines(path);
        if (fields.Length != 4 || !ProtectedFlowseal.ValidVersion(fields[0]) || !WinwsProfile.ValidName(fields[1]) ||
            fields[2] != Path.GetFileName(fields[2]) || fields[3] != Path.GetFileName(fields[3]) ||
            !fields[3].StartsWith("service-data-", StringComparison.Ordinal))
            return null;
        return fields;
    }

    internal static Tuple<string,string> ReadIdentity(string service, string command) {
        try {
            var record = ReadRecord(service, command);
            return record == null ? null : Tuple.Create(record[0], record[1]);
        } catch (IOException) { return null; }
        catch (InvalidDataException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    internal static void VerifyPackageForCommand(string service, string command) {
        var record = ReadRecord(service, command);
        if (record == null) throw new InvalidOperationException("Установка службы не подтверждена в Zapret Desk.");
        var package = ProtectedFlowseal.Open(Path.Combine(ProtectedFlowseal.Root, record[2]), record[0]);
        string data = Path.Combine(ProtectedFlowseal.Root, record[3]);
        ProtectedFlowseal.VerifyDirectory(data);
        foreach (var directory in Directory.GetDirectories(data)) {
            ProtectedFlowseal.VerifyDirectory(directory);
            foreach (var file in Directory.GetFiles(directory)) ProtectedFlowseal.VerifyFile(file);
        }
        string expected = WinwsProfile.Load(package, data, record[1]).ServiceCommand;
        if (!string.Equals(expected, command, StringComparison.Ordinal))
            throw new InvalidDataException("Параметры запуска службы изменились. Примените стратегию к службе повторно.");
    }
}

internal static partial class ServiceAutomation {
    internal static async Task Deploy(string name, string command, bool? installAutomatic, string expectedConfiguration) {
        const uint createServiceAccess = 2, deleteAccess = 0x10000;
        const uint deployAccess = QueryConfig | QueryStatus | Start;
        ServiceDeployment.VerifyPackageForCommand(name, command);
        if (installAutomatic.HasValue) {
            StrategyTrials.RequireClear(name);
            using (var scm = OpenSCManager(null, null, 1 | createServiceAccess)) {
                if (scm.IsInvalid) throw new Win32Exception();
                uint startup = installAutomatic.Value ? Automatic : Manual;
                using (var service = CreateService(scm, name, name, deployAccess | deleteAccess, OwnProcess,
                    startup, 1, command,
                    null, IntPtr.Zero, null, null, null)) {
                    if (service.IsInvalid) throw new Win32Exception();
                    Exception failure;
                    try {
                        await StartDeployment(service, name, command, startup).ConfigureAwait(false);
                        return;
                    } catch (Exception error) { failure = error; }
                    try {
                        VerifyDeployment(service, name, command, startup);
                        if (!DeleteService(service)) throw new Win32Exception();
                    } catch (Exception rollback) {
                        throw new InvalidOperationException("Установка службы прервана. " + failure.Message +
                            " Не удалось удалить новую службу. " + rollback.Message, new AggregateException(failure, rollback));
                    }
                    ExceptionDispatchInfo.Capture(failure).Throw();
                }
            }
            return;
        }

        using (var service = Open(name, deployAccess | ChangeConfig | Stop)) {
            var old = Configuration(service, name);
            VerifyWinws(name, old);
            if (ProtectedFlowseal.HashText(old.BinaryPath) != expectedConfiguration)
                throw new InvalidOperationException("Конфигурация службы изменилась. Откройте настройки службы повторно.");
            var oldStatus = Status(service);
            bool running = oldStatus.State == ServiceControllerStatus.Running;
            if (!running && oldStatus.State != ServiceControllerStatus.Stopped)
                throw new InvalidOperationException("Дождитесь устойчивого состояния службы.");
            if (running) {
                if (old.Startup == Disabled)
                    throw new InvalidOperationException("Перезапуск службы отключён. Сначала измените тип запуска.");
                if (ServiceDeployment.ReadIdentity(name, old.BinaryPath) == null)
                    throw new InvalidOperationException("Остановите внешнюю службу в «Службах Windows» перед переносом в Zapret Desk.");
                ServiceDeployment.VerifyPackageForCommand(name, old.BinaryPath);
            }
            bool stopRequested = false, changed = false;
            Exception failure;
            try {
                if (running) {
                    using (var process = VerifyRunningEngine(oldStatus.Pid, old.BinaryPath)) {
                        VerifyNoConflicts(name, process.ProcessName + " (PID " + oldStatus.Pid + ")");
                        VerifyDeployment(service, name, old.BinaryPath, old.Startup, oldStatus.Pid);
                        ServiceControlStatus ignored;
                        if (!ControlService(service, 1, out ignored)) throw new Win32Exception();
                        stopRequested = true;
                        await WaitFor(service, ServiceControllerStatus.Stopped, CancellationToken.None).ConfigureAwait(false);
                        await WaitForProcessExit(process, CancellationToken.None).ConfigureAwait(false);
                    }
                }
                VerifyDeployment(service, name, old.BinaryPath, old.Startup);
                if (!ChangeServiceConfig(service, NoChange, NoChange, NoChange, command,
                    null, IntPtr.Zero, null, null, null, null)) throw new Win32Exception();
                changed = true;
                VerifyDeployment(service, name, command, old.Startup);
                if (running) {
                    await StartDeployment(service, name, command, old.Startup).ConfigureAwait(false);
                }
                return;
            } catch (Exception error) {
                if (!stopRequested && !changed) throw;
                failure = error;
            }
            string recovery = "Не удалось подтвердить прежнюю конфигурацию и остановку службы.";
            try {
                // A matching executable can belong to another launch with different arguments.
                if (changed) {
                    recovery = "Откат прерван до возврата прежней команды запуска.";
                    VerifyDeployment(service, name, command, old.Startup);
                    if (!ChangeServiceConfig(service, NoChange, NoChange, NoChange, old.BinaryPath,
                        null, IntPtr.Zero, null, null, null, null)) throw new Win32Exception();
                    recovery = "Прежняя команда записана, но проверить результат отката не удалось.";
                }
                VerifyDeployment(service, name, old.BinaryPath, old.Startup);
                if (running) {
                    recovery = "Прежняя конфигурация подтверждена, но не удалось подтвердить запуск службы.";
                    await StartDeployment(service, name, old.BinaryPath, old.Startup).ConfigureAwait(false);
                }
            } catch (Exception rollback) {
                throw new InvalidOperationException("Обновление службы прервано. " + failure.Message + " " +
                    recovery + (rollback.Message == failure.Message ? "" : " " + rollback.Message),
                    new AggregateException(failure, rollback));
            }
            throw new InvalidOperationException((changed ? "Прежняя конфигурация службы восстановлена. " :
                "Служба снова запущена с прежней конфигурацией. ") + failure.Message, failure);
        }
    }

    static void VerifyDeployment(ServiceHandle service, string name, string command, uint startup, uint expectedPid = 0) {
        var config = Configuration(service, name);
        if (config.ServiceType != OwnProcess || config.Startup != startup || config.BinaryPath != command)
            throw new InvalidOperationException("Конфигурация службы изменилась во время операции.");
        var status = Status(service);
        VerifyDeploymentState(status.State, status.Pid, expectedPid);
    }

    internal static void VerifyDeploymentState(ServiceControllerStatus state, uint pid, uint expectedPid) {
        if (expectedPid == 0 ? state == ServiceControllerStatus.Stopped :
            state == ServiceControllerStatus.Running && pid == expectedPid) return;
        string expected = expectedPid == 0 ? "остановленная служба" : "работающая служба с PID " + expectedPid;
        throw new InvalidOperationException("Конфликт: ожидалась " + expected + ". Текущее состояние: " + state +
            (state == ServiceControllerStatus.Running ? " (PID " + pid + ")" : "") + ".");
    }

    static async Task StartDeployment(ServiceHandle service, string name, string command, uint startup) {
        ServiceDeployment.VerifyPackageForCommand(name, command);
        StrategyTrials.RequireClear(name);
        VerifyDeployment(service, name, command, startup);
        if (!StartService(service, 0, IntPtr.Zero)) {
            int error = Marshal.GetLastWin32Error();
            if (error == ServiceAlreadyRunning)
                throw new InvalidOperationException("Конфликт: службу уже запустили во время операции.");
            throw new Win32Exception(error);
        }
        var current = await WaitForStartup(service).ConfigureAwait(false);
        if (current.State == ServiceControllerStatus.StartPending)
            throw new System.TimeoutException("Windows не подтвердила запуск службы за 25 секунд.");
        if (current.State != ServiceControllerStatus.Running)
            throw new InvalidOperationException("Запуск службы не подтверждён. Состояние: " + current.State +
                (current.Win32Exit == 0 ? "" : ". Код Windows: " + current.Win32Exit) + ".");
        using (VerifyRunningEngine(current.Pid, command))
            VerifyDeployment(service, name, command, startup, current.Pid);
    }

    static async Task<ServiceProcessStatus> WaitForStartup(ServiceHandle service) {
        var deadline = Stopwatch.StartNew();
        var current = Status(service);
        while (current.State == ServiceControllerStatus.StartPending && deadline.Elapsed < TransitionTimeout) {
            await Task.Delay(150).ConfigureAwait(false);
            current = Status(service);
        }
        return current;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern ServiceHandle CreateService(ServiceHandle scm, string name, string display, uint access, uint type, uint startup,
        uint error, string command, string group, IntPtr tag, string dependencies, string login, string password);
    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool DeleteService(ServiceHandle service);
}
