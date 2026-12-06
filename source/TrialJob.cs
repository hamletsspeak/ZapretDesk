using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

using System.Text;
using Microsoft.Win32.SafeHandles;

sealed partial class TrialJob : IDisposable {
    readonly SafeFileHandle handle;
    SafeFileHandle child;

    internal readonly int ProcessId;
    internal readonly string SecurityMode;

    public TrialJob(string directory) : this(directory,Path.Combine(Environment.SystemDirectory,"cmd.exe"),"/d /c trial.cmd") {}

    internal TrialJob(string directory,string executable,string arguments,bool limitedUser=false) {
        handle=CreateJobObject(IntPtr.Zero,null);
        if(handle.IsInvalid) throw new Win32Exception();
        try {
            var limits=new ExtendedLimit();
            limits.Basic.Flags=0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
            if(!SetInformationJobObject(handle,9,ref limits,Marshal.SizeOf(typeof(ExtendedLimit)))) throw new Win32Exception();
            var commandLine=new StringBuilder("\""+executable+"\" "+arguments);
            var startup=new StartupInfo {Size=Marshal.SizeOf(typeof(StartupInfo))};
            ProcessInfo proc;
            // Put the shell into the job before it can create the engine process.
            proc=StartSuspended(executable,commandLine,directory,limitedUser,ref startup,out SecurityMode);
            ProcessId=(int)proc.ProcessId;
            child=new SafeFileHandle(proc.Process,true);
            using(var thread=new SafeFileHandle(proc.Thread,true)) {
                if(!AssignProcessToJobObject(handle,child)) {
                    int error=Marshal.GetLastWin32Error();
                    TerminateProcess(child,1);
                    throw new Win32Exception(error);
                }
                if(ResumeThread(thread)==uint.MaxValue) throw new Win32Exception();
            }
        } catch {Dispose();throw;}
    }

    public bool Contains(Process process) {
        bool member;
        try {return IsProcessInJob(process.Handle,handle,out member) && member;}
        catch(InvalidOperationException){return false;}
        catch(Win32Exception){return false;}
    }

    internal uint ExitCode {
        get {
            uint state;
            return child!=null && !child.IsClosed && GetExitCodeProcess(child,out state)?state:0;
        }
    }

    public void Dispose(){handle.Dispose();if(child!=null)child.Dispose();}

    [StructLayout(LayoutKind.Sequential)]
    struct BasicLimit {
        public long ProcessTime,JobTime;
        public uint Flags;
        public UIntPtr MinWorkingSet,MaxWorkingSet;
        public uint ActiveProcesses;
        public UIntPtr Affinity;
        public uint Priority,Scheduling;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct ExtendedLimit {
        public BasicLimit Basic;
        public ulong Reads,Writes,Other,ReadBytes,WriteBytes,OtherBytes;
        public UIntPtr ProcessMemory,JobMemory,PeakProcessMemory,PeakJobMemory;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct StartupInfo {
        public int Size;
        public IntPtr Reserved,Desktop,Title;
        public int X,Y,Width,Height,CharsX,CharsY,Fill,Flags;
        public short Show,ReservedSize;
        public IntPtr ReservedBytes,Input,Output,Error;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct ProcessInfo {
        public IntPtr Process,Thread;
        public uint ProcessId,ThreadId;
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern SafeFileHandle CreateJobObject(IntPtr attributes,string name);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool SetInformationJobObject(SafeFileHandle job,int info,ref ExtendedLimit limits,int size);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool CreateProcess(string app,StringBuilder cmd,IntPtr process,IntPtr thread,bool inherit,uint flags,
        IntPtr environment,string directory,ref StartupInfo startup,out ProcessInfo info);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool AssignProcessToJobObject(SafeFileHandle job,SafeFileHandle process);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern uint ResumeThread(SafeFileHandle thread);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool TerminateProcess(SafeFileHandle process,uint result);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool GetExitCodeProcess(SafeFileHandle process,out uint result);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool IsProcessInJob(IntPtr process,SafeFileHandle job,out bool member);
}




