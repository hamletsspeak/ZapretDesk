using System;
using System.ServiceProcess;

static partial class DeskTests {
    static void CheckService() {
        const string command = @"C:\Desk\winws.exe --profile=A";
        string expected = ServiceAutomation.Target("zapret", command);
        Require(ServiceAutomation.Target("ZAPRET", command, expected) == expected, "Service name casing");
        var state = new ConnectionSnapshot { HasService = true, Service = new WinwsServiceSnapshot {
            Kind = ServiceKind.Verified, Name = "zapret", Command = command, State = ServiceControllerStatus.Running
        } };
        Require(ServiceAutomation.PauseTarget(state) == expected, "Trial lost the service selected before UAC");
        state.Service.State = ServiceControllerStatus.Stopped;
        Require(ServiceAutomation.PauseTarget(state) == "-", "Trial may pause a service started after confirmation");
        foreach (var target in new[]{Tuple.Create("other", command), Tuple.Create("zapret", command + " --changed")}) {
            try {
                ServiceAutomation.Target(target.Item1, target.Item2, expected);
                throw new Exception("UAC accepted a different service or command");
            } catch (InvalidOperationException) {}
        }

        ServiceAutomation.VerifyDeploymentState(ServiceControllerStatus.Stopped, 0, 0);
        ServiceAutomation.VerifyDeploymentState(ServiceControllerStatus.Running, 42, 42);

        ExpectServiceConflict(ServiceControllerStatus.StartPending, 0, 0);
        ExpectServiceConflict(ServiceControllerStatus.Running, 73, 0);
        ExpectServiceConflict(ServiceControllerStatus.Running, 73, 42);
        ExpectServiceConflict(ServiceControllerStatus.StopPending, 42, 42);
        ExpectServiceConflict(ServiceControllerStatus.Stopped, 0, 42);
    }

    static void ExpectServiceConflict(ServiceControllerStatus state, uint pid, uint expectedPid) {
        try {
            ServiceAutomation.VerifyDeploymentState(state, pid, expectedPid);
        } catch (InvalidOperationException error) {
            Require(error.Message.Contains(state.ToString()), "Missing conflicting service state");
            if (state == ServiceControllerStatus.Running)
                Require(error.Message.Contains("PID " + pid), "Missing unexpected service PID");
            return;
        }
        throw new Exception("Accepted unexpected service state: " + state + ", PID " + pid);
    }
}
