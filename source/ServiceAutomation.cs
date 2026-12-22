using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

internal static partial class ServiceAutomation {
    const uint QueryConfig = 0x0001, ChangeConfig = 0x0002, QueryStatus = 0x0004;
    const uint Start = 0x0010, Stop = 0x0020;
    const uint Automatic = 2, Manual = 3, Disabled = 4;
    const uint OwnProcess = 0x10, NoChange = 0xffffffff;
    const int ServiceDoesNotExist = 1060, ServiceAlreadyRunning = 1056;
    static readonly TimeSpan TransitionTimeout = TimeSpan.FromSeconds(25);

    internal static WinwsServiceSnapshot Inspect(string serviceName) {
        var result = new WinwsServiceSnapshot { Name = serviceName, Kind = ServiceKind.Unavailable };
        try {
            using (var service = Open(serviceName, QueryConfig | QueryStatus, optional: true)) {
                if (service == null) {
                    result.Kind = ServiceKind.Missing;
                    result.StartupText = "Служба не установлена";
                    return result;
                }
                var status = Status(service);
                result.State = status.State;
                result.Pid = status.Pid;
                var config = Configuration(service, serviceName);
                result.Command = config.BinaryPath;
                result.Executable = BinaryPath(config.BinaryPath);
                result.StartupText = config.Startup == Automatic ? "Автоматически" : config.Startup == Manual ?
                    "Вручную" : config.Startup == Disabled ? "Отключена" : "Системный режим";
                result.Disabled = config.Startup == Disabled;
                if (!IsWinws(config)) {
                    result.Kind = ServiceKind.Unsupported;
                    return result;
                }
                var identity = ServiceDeployment.ReadIdentity(serviceName, config.BinaryPath);
                result.Kind = identity == null ? ServiceKind.External : ServiceKind.Verified;
                if (identity != null) { result.Version = identity.Item1; result.Profile = identity.Item2; }
                else result.Profile = RegisteredFlowsealProfile(serviceName, config.BinaryPath);
            }
        } catch (Win32Exception error) {
            result.Kind = error.NativeErrorCode == 5 ? ServiceKind.AccessDenied : ServiceKind.Unavailable;
            result.Error = error.Message;
        } catch (Exception error) {
            result.Error = error.GetBaseException().Message;
        }
        return result;
    }

    static string RegisteredFlowsealProfile(string name, string command) {
        // The upstream manager records the profile basename in the service key.
        // This is a display hint for that service and never authorizes control.
        try {
            using (var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + name)) {
                if (key == null) return null;
                string image = key.GetValue("ImagePath", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                string profile = key.GetValue("zapret-discord-youtube", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                return MatchRegisteredProfile(command, image, profile);
            }
        } catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        catch (System.Security.SecurityException) { return null; }
    }

    internal static string MatchRegisteredProfile(string command, string image, string profile) {
        if (string.IsNullOrEmpty(profile) || !string.Equals(command, image, StringComparison.Ordinal)) return null;
        if (!profile.EndsWith(".bat", StringComparison.OrdinalIgnoreCase)) profile += ".bat";
        return WinwsProfile.ValidName(profile) ? profile : null;
    }

    internal static string ReadStartup(string serviceName) {
        var snapshot = Inspect(serviceName);
        return snapshot.StartupText ?? snapshot.StatusText;
    }

    // The elevated process may read a different user's settings. Bind the request to both name and command.
    internal static string Target(string name, string command, string expected = null) {
        if (!ServiceDeployment.ValidName(name) || string.IsNullOrWhiteSpace(command))
            throw new InvalidOperationException("Не удалось подтвердить службу Windows.");
        string target = ProtectedFlowseal.HashText(name.ToUpperInvariant() + "\n" + command);
        if (expected != null && target != expected)
            throw new InvalidOperationException("Служба или её конфигурация изменилась. Подтвердите команду повторно.");
        return target;
    }

    static ServiceConfiguration VerifiedConfiguration(ServiceHandle service, string serviceName, string expected = null) {
        var config = Configuration(service, serviceName);
        VerifyWinws(serviceName, config);
        if (expected != null) Target(serviceName, config.BinaryPath, expected);
        if (ServiceDeployment.ReadIdentity(serviceName, config.BinaryPath) == null)
            throw new InvalidOperationException("Конфигурация службы не подтверждена. Возьмите её под управление в настройках.");
        return config;
    }

    internal static Task Control(string serviceName, string action, string expected = null) {
        if (action != "start" && action != "stop" && action != "restart")
            throw new ArgumentOutOfRangeException("action");
        uint rights = QueryConfig | QueryStatus;
        if (action != "stop") rights |= Start;
        if (action != "start") rights |= Stop;
        return Task.Run(async () => {
            using (var service = Open(serviceName, rights)) {
                var config = VerifiedConfiguration(service, serviceName, expected);
                var status = Status(service);
                if (status.State != ServiceControllerStatus.Running && status.State != ServiceControllerStatus.Stopped)
                    throw new InvalidOperationException("Дождитесь устойчивого состояния службы.");
                if (action != "stop" && config.Startup == Disabled)
                    throw new InvalidOperationException("Служба отключена. Сначала измените тип запуска.");
                if (status.State == ServiceControllerStatus.Running && action != "start") {
                    using (var engine = VerifyRunningEngine(status.Pid, config.BinaryPath)) {
                        if (action == "restart") {
                            ServiceDeployment.VerifyPackageForCommand(serviceName, config.BinaryPath);
                            EnsureNoOtherEngine(status.Pid);
                        }
                        if (status.Pid != Status(service).Pid)
                            throw new InvalidOperationException("Процесс службы изменился. Повторите команду.");
                        if (VerifiedConfiguration(service, serviceName).BinaryPath != config.BinaryPath)
                            throw new InvalidOperationException("Конфигурация службы изменилась перед остановкой.");
                        ServiceControlStatus ignored;
                        if (!ControlService(service, 1, out ignored)) throw new Win32Exception();
                        await WaitFor(service, ServiceControllerStatus.Stopped, CancellationToken.None).ConfigureAwait(false);
                        await WaitForProcessExit(engine, CancellationToken.None).ConfigureAwait(false);
                    }
                }
                if (action != "stop" && Status(service).State != ServiceControllerStatus.Running) {
                    StartVerified(service, serviceName, config.BinaryPath);
                    await WaitFor(service, ServiceControllerStatus.Running, CancellationToken.None).ConfigureAwait(false);
                }
                if (action != "stop") {
                    var current = VerifiedConfiguration(service, serviceName, expected);
                    using (VerifyRunningEngine(Status(service).Pid, current.BinaryPath)) {}
                }
            }
        });
    }

    static void EnsureNoOtherEngine(uint allowedPid) {
        var processes = ConnectionSnapshot.Engines();
        try {
            var other = processes.FirstOrDefault(process => process.Id != (int)allowedPid);
            if (other != null) throw new InvalidOperationException("Запуск блокирует WinWS (PID " + other.Id +
                "). Остановите его в приложении, где он запущен.");
        } finally { foreach (var process in processes) process.Dispose(); }
    }

    static void StartVerified(ServiceHandle service, string serviceName, string command) {
        var config = VerifiedConfiguration(service, serviceName);
        if (config.BinaryPath != command) throw new InvalidOperationException("Конфигурация службы изменилась перед запуском.");
        ServiceDeployment.VerifyPackageForCommand(serviceName, config.BinaryPath);
        if (!string.Equals(config.BinaryPath, VerifiedConfiguration(service, serviceName).BinaryPath, StringComparison.Ordinal))
            throw new InvalidOperationException("Конфигурация службы изменилась во время проверки.");
        EnsureNoOtherEngine(0);
        if (!StartService(service, 0, IntPtr.Zero)) {
            int error = Marshal.GetLastWin32Error();
            if (error != ServiceAlreadyRunning) throw new Win32Exception(error);
        }
    }

    internal static Task SetAutomatic(string serviceName, bool automatic, string expected) {
        return Task.Run(() => {
            using (var service = Open(serviceName, QueryConfig | ChangeConfig | QueryStatus)) {
                var config = VerifiedConfiguration(service,serviceName,expected);
                var status = Status(service);
                if (status.State != ServiceControllerStatus.Stopped && status.State != ServiceControllerStatus.Running)
                    throw new InvalidOperationException("Служба меняет состояние. Дождитесь завершения операции.");
                uint desired = automatic ? Automatic : Manual;
                if (config.Startup == desired) return;
                if (status.State == ServiceControllerStatus.Running)
                    using (VerifyRunningEngine(status.Pid, config.BinaryPath)) {}
                VerifiedConfiguration(service, serviceName, expected);
                if (!ChangeServiceConfig(service, NoChange, desired, NoChange,
                    null, null, IntPtr.Zero, null, null, null, null))
                    throw new Win32Exception();
                if (Configuration(service,serviceName).Startup != desired)
                    throw new InvalidOperationException("Windows не подтвердила новый тип запуска.");
            }
        });
    }

    internal static string PauseTarget(ConnectionSnapshot snapshot) {
        // A trial started without a running service must never stop one that appeared during UAC.
        if (snapshot == null || !snapshot.HasService || !snapshot.Service.CanStop || snapshot.Service.Disabled)
            return "-";
        return Target(snapshot.Service.Name, snapshot.Service.Command);
    }

    internal static Task RunWithServicePaused(string serviceName, string expected, Func<Task> run, CancellationToken token) {
        return Task.Run(async () => {
            token.ThrowIfCancellationRequested();
            using (var service = Open(serviceName, QueryConfig | QueryStatus, optional: true)) {
                if (service == null || Status(service).State == ServiceControllerStatus.Stopped) {
                    await run().ConfigureAwait(false);
                    return;
                }
            }

            using (var service = Open(serviceName, QueryConfig | QueryStatus | Stop | Start)) {
                var config = VerifiedConfiguration(service,serviceName,expected);
                var state = Status(service);
                if (state.State != ServiceControllerStatus.Running || config.Startup == Disabled)
                    throw new InvalidOperationException("Дождитесь устойчивого состояния службы перед сравнением стратегий.");
                ServiceDeployment.VerifyPackageForCommand(serviceName, config.BinaryPath);
                using (var process = VerifyRunningEngine(state.Pid, config.BinaryPath)) {
                    VerifyNoConflicts(serviceName, process.ProcessName + " (PID " + state.Pid + ")");
                    token.ThrowIfCancellationRequested();
                    if (Status(service).Pid != state.Pid)
                        throw new InvalidOperationException("Процесс службы изменился. Запустите проверку повторно.");

                    var current = VerifiedConfiguration(service, serviceName);
                    if (current.BinaryPath != config.BinaryPath || current.Startup == Disabled)
                        throw new InvalidOperationException("Конфигурация службы изменилась перед проверкой.");
                    ServiceControlStatus ignored;
                    if (!ControlService(service, 1, out ignored))
                        throw new Win32Exception();
                    Exception operationError = null;
                    try {
                        // Once SCM has accepted Stop, cancellation must not race the old PID on restore.
                        await WaitFor(service, ServiceControllerStatus.Stopped, CancellationToken.None).ConfigureAwait(false);
                        await WaitForProcessExit(process, CancellationToken.None).ConfigureAwait(false);
                        token.ThrowIfCancellationRequested();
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

    sealed class ObservedServiceProcess : IDisposable {
        internal SafeWaitHandle Handle;
        internal string ProcessName;
        internal bool HasExited {
            get {
                uint result = WaitForSingleObject(Handle, 0);
                if (result == uint.MaxValue) throw new Win32Exception();
                return result == 0;
            }
        }
        public void Dispose() { Handle.Dispose(); }
    }

    static ObservedServiceProcess VerifyRunningEngine(uint pid, string binaryPath) {
        if (pid == 0) throw new InvalidOperationException("Windows не сообщила PID службы.");
        const uint queryImageAndSynchronize = 0x1000 | 0x100000;
        var process = new ObservedServiceProcess { Handle = OpenProcess(queryImageAndSynchronize, false, pid) };
        try {
            if (process.Handle.IsInvalid) throw new Win32Exception();
            int capacity = 32768;
            var actual = new StringBuilder(capacity);
            if (!QueryFullProcessImageName(process.Handle, 0, actual, ref capacity)) throw new Win32Exception();
            string expected = Environment.ExpandEnvironmentVariables(BinaryPath(binaryPath));
            if (!string.Equals(actual.ToString(), expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Движок службы не совпадает с запущенным процессом.");
            if (process.HasExited)
                throw new InvalidOperationException("Процесс службы завершился. Запустите проверку повторно.");
            process.ProcessName = Path.GetFileNameWithoutExtension(expected);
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
        if (status.State == ServiceControllerStatus.StopPending)
            await WaitFor(service, ServiceControllerStatus.Stopped, CancellationToken.None).ConfigureAwait(false);
        status = Status(service);
        if (status.State == ServiceControllerStatus.Stopped) {
            if (!string.Equals(Configuration(service,serviceName).BinaryPath, previousBinaryPath, StringComparison.Ordinal))
                throw new InvalidOperationException("Конфигурация службы изменилась во время проверки.");
            StartVerified(service, serviceName, previousBinaryPath);
        }
        await WaitFor(service, ServiceControllerStatus.Running, CancellationToken.None).ConfigureAwait(false);
        if (VerifiedConfiguration(service, serviceName).BinaryPath != previousBinaryPath)
            throw new InvalidOperationException("Конфигурация службы изменилась во время восстановления.");
        using (VerifyRunningEngine(Status(service).Pid, previousBinaryPath)) {}
    }

    static async Task WaitFor(ServiceHandle service, ServiceControllerStatus target, CancellationToken token) {
        var duration = Stopwatch.StartNew();
        while (Status(service).State != target) {
            if (duration.Elapsed >= TransitionTimeout)
                throw new System.TimeoutException("Windows не подтвердила смену состояния службы за 25 секунд.");
            await Task.Delay(150, token).ConfigureAwait(false);
        }
    }

    static async Task WaitForProcessExit(ObservedServiceProcess process, CancellationToken token) {
        var duration = Stopwatch.StartNew();
        while (!process.HasExited) {
            if (duration.Elapsed >= TransitionTimeout)
                throw new System.TimeoutException("После остановки службы остался процесс WinWS.");
            await Task.Delay(150, token).ConfigureAwait(false);
        }
    }

    static bool IsWinws(ServiceConfiguration config) {
        string path = Environment.ExpandEnvironmentVariables(BinaryPath(config.BinaryPath));
        if (config.ServiceType != OwnProcess || path.Length < 4 || path[1] != ':' || path[2] != Path.DirectorySeparatorChar)
            return false;
        if (path.IndexOf(' ') >= 0 && !config.BinaryPath.TrimStart().StartsWith("\"", StringComparison.Ordinal))
            return false;
        string binary = Path.GetFileName(path);
        return string.Equals(binary, "winws.exe", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(binary, "winws2.exe", StringComparison.OrdinalIgnoreCase);
    }

    static void VerifyWinws(string serviceName, ServiceConfiguration config) {
        if (!IsWinws(config))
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
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern SafeWaitHandle OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool QueryFullProcessImageName(SafeWaitHandle process, uint flags, StringBuilder image, ref int length);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern uint WaitForSingleObject(SafeWaitHandle handle, uint timeout);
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

