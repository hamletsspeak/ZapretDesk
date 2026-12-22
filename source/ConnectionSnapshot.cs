using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.ServiceProcess;

internal enum ServiceKind { Missing, AccessDenied, Unsupported, External, Verified, Unavailable }

internal sealed class WinwsServiceSnapshot {
    internal string Name, Command, Executable, Version, Profile, StartupText, Error;
    internal ServiceKind Kind;
    internal ServiceControllerStatus? State;
    internal uint Pid;
    internal bool Disabled;

    internal bool CanStart { get { return Kind == ServiceKind.Verified && State == ServiceControllerStatus.Stopped && !Disabled; } }
    internal bool CanStop { get { return Kind == ServiceKind.Verified && State == ServiceControllerStatus.Running; } }
    internal bool CanChangeStartup { get { return Kind == ServiceKind.Verified &&
        (State == ServiceControllerStatus.Stopped || State == ServiceControllerStatus.Running); } }
    internal string StatusText { get {
        switch (Kind) {
            case ServiceKind.Missing: return "Служба не найдена";
            case ServiceKind.AccessDenied: return "Нет доступа";
            case ServiceKind.Unsupported: return "Неподдерживаемая служба";
            case ServiceKind.Unavailable: return "Состояние неизвестно";
        }
        switch (State) {
            case ServiceControllerStatus.Running: return "Активна";
            case ServiceControllerStatus.Stopped: return "Остановлена";
            case ServiceControllerStatus.StartPending: return "Запускается";
            case ServiceControllerStatus.StopPending: return "Останавливается";
            case ServiceControllerStatus.Paused: return "Приостановлена";
            case ServiceControllerStatus.PausePending: return "Приостановка";
            case ServiceControllerStatus.ContinuePending: return "Возобновляется";
            default: return "Состояние неизвестно";
        }
    } }
}

internal sealed class ConnectionSnapshot {
    internal WinwsServiceSnapshot Service;
    internal bool HasExternal, HasManaged, HasService;
    internal int[] Pids;
    internal string Profile, OwnerText, Elapsed;
    internal bool EngineRunning { get { return Pids.Length != 0; } }
    internal bool CanDeploy { get {
        if (Service.Kind == ServiceKind.Missing) return !EngineRunning;
        if (Service.Kind == ServiceKind.External) return Service.State == ServiceControllerStatus.Stopped;
        if (!Service.CanChangeStartup) return false;
        return Service.State == ServiceControllerStatus.Stopped || (!Service.Disabled && !HasExternal && !HasManaged);
    } }

    internal static Process[] Engines() {
        return Process.GetProcessesByName("winws").Concat(Process.GetProcessesByName("winws2")).ToArray();
    }

    internal static ConnectionSnapshot Read(string serviceName, ManagedStrategy managed) {
        var service = ServiceAutomation.Inspect(serviceName);
        var state = new ConnectionSnapshot { Service = service };
        var pids = new List<int>();
        DateTime? oldest = null;
        var engines = Engines();
        try {
            foreach (var engine in engines) {
                int id = engine.Id;
                bool owned = managed != null && managed.Owns(engine);
                bool fromService = service.Pid != 0 && id == (int)service.Pid &&
                    (service.Kind == ServiceKind.Verified || service.Kind == ServiceKind.External);
                if (owned) state.HasManaged = true;
                else if (fromService) state.HasService = true;
                else state.HasExternal = true;
                pids.Add(id);
                try {
                    var started = engine.StartTime.ToUniversalTime();
                    if (!oldest.HasValue || started < oldest.Value) oldest = started;
                } catch (Win32Exception) {} catch (InvalidOperationException) {}
            }
        } finally { foreach (var engine in engines) engine.Dispose(); }
        state.Pids = pids.OrderBy(id => id).ToArray();
        var owners = new List<string>();
        if (state.HasManaged) owners.Add("Профиль Zapret Desk");
        if (state.HasService) owners.Add("Служба " + serviceName);
        if (state.HasExternal) owners.Add("Внешний процесс WinWS");
        state.OwnerText = string.Join(" + ", owners);
        if (owners.Count == 1) {
            if (state.HasManaged) state.Profile = managed.File;
            else if (state.HasService) state.Profile = service.Profile;
        }
        state.Elapsed = "—";
        if (oldest.HasValue) {
            var elapsed = DateTime.UtcNow - oldest.Value;
            state.Elapsed = (elapsed.TotalHours >= 1 ? (int)elapsed.TotalHours + " ч " : "") + elapsed.Minutes + " мин";
        }
        return state;
    }
}
