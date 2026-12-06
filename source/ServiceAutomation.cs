using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

internal static class ServiceAutomation {
    const uint QueryConfig = 0x0001, ChangeConfig = 0x0002, QueryStatus = 0x0004;
    const uint Start = 0x0010, Stop = 0x0020;
    const uint Automatic = 2, Manual = 3, Disabled = 4;
    const uint OwnProcess = 0x10, NoChange = 0xffffffff;
    const int ServiceDoesNotExist = 1060, ServiceAlreadyRunning = 1056;
    static readonly TimeSpan TransitionTimeout = TimeSpan.FromSeconds(25);

    internal static string ReadStartup(string serviceName) {
        using (var service = Open(serviceName, QueryConfig, optional: true)) {
            if (service == null) return "Служба не установлена";
            switch (Configuration(service,serviceName).Startup) {
                case Automatic: return "Автоматически";
                case Manual: return "Вручную";
                case Disabled: return "Отключена";
                default: return "Системный режим";
            }
        }
    }

    internal static Task SetAutomatic(string serviceName, bool automatic) {
        return Task.Run(() => {
            using (var service = Open(serviceName, QueryConfig | ChangeConfig | QueryStatus)) {
                var config = Configuration(service,serviceName);
                VerifyWinws(serviceName, config);
                var status = Status(service);
                if (status.State != ServiceControllerStatus.Stopped && status.State != ServiceControllerStatus.Running)
                    throw new InvalidOperationException("Служба меняет состояние. Дождитесь завершения операции.");
                uint desired = automatic ? Automatic : Manual;
                if (config.Startup == desired) return;
                if (!ChangeServiceConfig(service, NoChange, desired, NoChange,
                    null, null, IntPtr.Zero, null, null, null, null))
                    throw new Win32Exception();
                if (Configuration(service,serviceName).Startup != desired)
                    throw new InvalidOperationException("Windows не подтвердила новый тип запуска.");
            }
        });
    }

    internal static Task RunWithServicePaused(string serviceName, Func<Task> run, CancellationToken token) {
        return Task.Run(async () => {
            token.ThrowIfCancellationRequested();
            using (var service = Open(serviceName, QueryConfig | QueryStatus, optional: true)) {
                if (service == null || Status(service).State == ServiceControllerStatus.Stopped) {
                    await run().ConfigureAwait(false);
                    return;
                }
            }

            using (var service = Open(serviceName, QueryConfig | QueryStatus | Stop | Start)) {
                var config = Configuration(service,serviceName);
                var state = Status(service);
                VerifyWinws(serviceName, config);
                if (state.State != ServiceControllerStatus.Running || config.Startup == Disabled)
                    throw new InvalidOperationException("Дождитесь устойчивого состояния службы перед сравнением стратегий.");
                using (var process = VerifyRunningEngine(state.Pid, config.BinaryPath)) {
                    VerifyNoConflicts(serviceName, process.ProcessName + " (PID " + state.Pid + ")");
                    token.ThrowIfCancellationRequested();
                    if (Status(service).Pid != state.Pid)
                        throw new InvalidOperationException("Процесс службы изменился. Запустите проверку повторно.");

                    ServiceControlStatus ignored;
                    if (!ControlService(service, 1, out ignored))
                        throw new Win32Exception();
                    Exception operationError = null;
                    try {
                        await WaitFor(service, ServiceControllerStatus.Stopped, token).ConfigureAwait(false);
                        await WaitForProcessExit(process, token).ConfigureAwait(false);
                        await run().ConfigureAwait(false);
                    } catch (Exception error) {
                        operationError = error;
                        throw;
                    } finally {
                        try {
                            Restore(service,serviceName,config.BinaryPath).GetAwaiter().GetResult();
                        } catch (Exception error) {
                            string details = operationError == null || operationError is OperationCanceledException
                                ? ""
                                : " Во время проверки: " + operationError.GetBaseException().Message;
                            throw new InvalidOperationException("Не удалось восстановить службу " + serviceName + ". " +
                                error.GetBaseException().Message + details);
                        }
                    }
                }
            }
        });
    }

    static Process VerifyRunningEngine(uint pid, string binaryPath) {
        if (pid == 0) throw new InvalidOperationException("Windows не сообщила PID службы.");
        var process = Process.GetProcessById((int)pid);
        try {
            string expected = Environment.ExpandEnvironmentVariables(BinaryPath(binaryPath));
            if (!string.Equals(process.MainModule.FileName, expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Движок службы не совпадает с запущенным процессом.");
            // Hold the original kernel process handle across Windows reusing the numeric PID.
            if (process.Handle == IntPtr.Zero || process.HasExited)
                throw new InvalidOperationException("Процесс службы завершился. Запустите проверку повторно.");
            return process;
        } catch { process.Dispose(); throw; }
    }

    static void VerifyNoConflicts(string serviceName, string owned) {
        var foreign = StrategyTrials.Detect().Where(process =>
            !string.Equals(process, owned, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (foreign.Length != 0)
            throw new InvalidOperationException("Обнаружены сторонние процессы обхода: " + string.Join(", ", foreign) + ".");

        if (!string.Equals(serviceName, "zapret", StringComparison.OrdinalIgnoreCase)) {
            using (var other = Open("zapret", QueryStatus, optional: true)) {
                if (other != null && Status(other).State != ServiceControllerStatus.Stopped)
                    throw new InvalidOperationException("Одновременно работает другая служба zapret.");
            }
        }
    }

    static async Task Restore(ServiceHandle service,string serviceName,string previousBinaryPath) {
        var status = Status(service);
        if (status.State == ServiceControllerStatus.Running) return;
        if (status.State == ServiceControllerStatus.StopPending)
            await WaitFor(service, ServiceControllerStatus.Stopped, CancellationToken.None).ConfigureAwait(false);
        status = Status(service);
        if (status.State == ServiceControllerStatus.Stopped) {
            if (!string.Equals(Configuration(service,serviceName).BinaryPath, previousBinaryPath, StringComparison.Ordinal))
                throw new InvalidOperationException("Конфигурация службы изменилась во время проверки.");
            if (!StartService(service, 0, IntPtr.Zero)) {
                int error = Marshal.GetLastWin32Error();
                if (error != ServiceAlreadyRunning) throw new Win32Exception(error);
            }
        }
        await WaitFor(service, ServiceControllerStatus.Running, CancellationToken.None).ConfigureAwait(false);
    }

    static async Task WaitFor(ServiceHandle service, ServiceControllerStatus target, CancellationToken token) {
        var duration = Stopwatch.StartNew();
        while (Status(service).State != target) {
            if (duration.Elapsed >= TransitionTimeout)
                throw new System.TimeoutException("Windows не подтвердила смену состояния службы за 25 секунд.");
            await Task.Delay(150, token).ConfigureAwait(false);
        }
    }

    static async Task WaitForProcessExit(Process process, CancellationToken token) {
        var duration = Stopwatch.StartNew();
        while (!process.HasExited) {
            if (duration.Elapsed >= TransitionTimeout)
                throw new System.TimeoutException("После остановки службы остался процесс WinWS.");
            await Task.Delay(150, token).ConfigureAwait(false);
        }
    }

    static void VerifyWinws(string serviceName, ServiceConfiguration config) {
        string binary = BinaryName(config.BinaryPath);
        if ((config.ServiceType & OwnProcess) == 0 ||
            !(string.Equals(binary, "winws.exe", StringComparison.OrdinalIgnoreCase) ||
              string.Equals(binary, "winws2.exe", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Служба " + serviceName + " не запускает WinWS напрямую.");
    }

    internal static string BinaryName(string command) {
        return Path.GetFileName(BinaryPath(command));
    }

    static string BinaryPath(string command) {
        // Quoted SCM paths are unambiguous. For unquoted paths keep the full
        // path to the executable, including spaces, without parsing arguments.
        var executable = Regex.Match(command ?? "", @"^\s*(?:""([^""]+)""|([^""]+?\.exe)(?=\s|$))",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!executable.Success) return "";
        return executable.Groups[1].Success ? executable.Groups[1].Value : executable.Groups[2].Value;
    }

    static ServiceHandle Open(string name, uint access, bool optional = false) {
        using (var scm = OpenSCManager(null, null, 1)) {
            if (scm.IsInvalid) throw new Win32Exception();
            var service = OpenService(scm, name, access);
            if (!service.IsInvalid) return service;
            int error = Marshal.GetLastWin32Error();
            service.Dispose();
            if (optional && error == ServiceDoesNotExist) return null;
            throw new Win32Exception(error);
        }
    }

    sealed class ServiceConfiguration {
        internal uint Startup, ServiceType;
        internal string BinaryPath;
    }

    static ServiceConfiguration Configuration(ServiceHandle service,string serviceName) {
        uint bytes;
        QueryServiceConfig(service, IntPtr.Zero, 0, out bytes);
        if(bytes==0)return ConfigurationFallback(serviceName,Marshal.GetLastWin32Error());
        IntPtr storage = Marshal.AllocHGlobal((int)bytes);
        try {
            if(!QueryServiceConfig(service,storage,bytes,out bytes))
                return ConfigurationFallback(serviceName,Marshal.GetLastWin32Error());
            var native = (NativeConfig)Marshal.PtrToStructure(storage, typeof(NativeConfig));
            return new ServiceConfiguration { Startup = native.Startup, ServiceType = native.ServiceType,
                BinaryPath = Marshal.PtrToStringUni(native.BinaryPath) };
        } finally { Marshal.FreeHGlobal(storage); }
    }

    static ServiceConfiguration ConfigurationFallback(string serviceName,int error) {
        // Some WinWS service definitions return malformed data through QueryServiceConfig.
        if(error!=1734 && error!=1783)throw new Win32Exception(error);
        using(var key=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\"+serviceName)) {
            if(key==null)throw new Win32Exception(error);
            var startup=key.GetValue("Start");
            var type=key.GetValue("Type");
            var path=key.GetValue("ImagePath") as string;
            if(!(startup is int)||!(type is int)||string.IsNullOrWhiteSpace(path))throw new Win32Exception(error);
            return new ServiceConfiguration {Startup=(uint)(int)startup,ServiceType=(uint)(int)type,BinaryPath=path};
        }
    }

    static ServiceProcessStatus Status(ServiceHandle service) {
        ServiceProcessStatus status;
        int bytes;
        if (!QueryServiceStatusEx(service, 0, out status, Marshal.SizeOf(typeof(ServiceProcessStatus)), out bytes))
            throw new Win32Exception();
        return status;
    }

    sealed class ServiceHandle : SafeHandleZeroOrMinusOneIsInvalid {
        ServiceHandle() : base(true) {}
        protected override bool ReleaseHandle() { return CloseServiceHandle(handle); }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct NativeConfig {
        public uint ServiceType, Startup, ErrorControl;
        public IntPtr BinaryPath, LoadGroup;
        public uint Tag;
        public IntPtr Dependencies, StartName, Display;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ServiceProcessStatus {
        public uint Type;
        public ServiceControllerStatus State;
        public uint Accepted, Win32Exit, ServiceExit, Checkpoint, WaitHint, Pid, Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ServiceControlStatus {
        public uint Type, State, Accepted, Win32Exit, ServiceExit, Checkpoint, WaitHint;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern ServiceHandle OpenSCManager(string machine, string database, uint access);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern ServiceHandle OpenService(ServiceHandle scm, string name, uint access);
    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool CloseServiceHandle(IntPtr handle);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool QueryServiceConfig(ServiceHandle service, IntPtr buffer, uint size, out uint bytes);
    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool QueryServiceStatusEx(ServiceHandle service, int level, out ServiceProcessStatus status,
        int size, out int bytes);
    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool ControlService(ServiceHandle service, uint control, out ServiceControlStatus result);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool StartService(ServiceHandle service, uint count, IntPtr arguments);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool ChangeServiceConfig(ServiceHandle service, uint type, uint startup, uint error,
        string binary, string group, IntPtr tag, string dependencies, string login, string password, string display);
}

