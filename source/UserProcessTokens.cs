using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

sealed partial class TrialJob {
    const uint SuspendedNoWindow=0x08000004;
    const uint CreateUnicodeEnvironment=0x00000400;
    const uint TokenDuplicate=0x0002, TokenQuery=0x0008, PrimaryTokenAccess=0x000B;
    const int TokenLinkedToken=19, TokenIntegrityLevel=25;
    const int MediumIntegrity=8192;

    static ProcessInfo StartSuspended(string executable,StringBuilder commandLine,string directory,bool limitedUser,bool engine,
        ref StartupInfo startup,out string mode) {
        ProcessInfo result;
        mode=!limitedUser && StrategyTrials.IsElevated()?"Текущий сеанс Windows (администратор)":"Текущий пользователь";
        if(!limitedUser||!StrategyTrials.IsElevated()) {
            IntPtr environment = IntPtr.Zero;
            try {
                uint flags = SuspendedNoWindow;
                if (engine) {
                    string system = Environment.SystemDirectory;
                    string windows = Path.GetDirectoryName(system);
                    environment = Marshal.StringToHGlobalUni("PATH=" + system + "\0SystemRoot=" + windows +
                        "\0WINDIR=" + windows + "\0");
                    flags |= CreateUnicodeEnvironment;
                }
                if(!CreateProcess(executable,commandLine,IntPtr.Zero,IntPtr.Zero,false,flags,
                    environment,directory,ref startup,out result))throw new Win32Exception();
            } finally { if (environment != IntPtr.Zero) Marshal.FreeHGlobal(environment); }
            return result;
        }

        string args=commandLine.ToString();
        var errors=new List<string>();
        SafeFileHandle primary;
        if(!OpenProcessToken(GetCurrentProcess(),TokenQuery|TokenDuplicate,out primary))
            throw new TelegramTokenException("Не удалось прочитать токен процесса Windows. Код "+Marshal.GetLastWin32Error()+".");
        using(primary)
        using(var user=new WindowsIdentity(primary.DangerousGetHandle())) {
            // Prefer a real ordinary token for the same user. Some administrator sessions have no linked token.
            using(var linked=ReadLinkedToken(primary,errors)) {
                if(TryStartUnprivileged(linked,user.User,executable,args,directory,ref startup,"Связанный токен",errors,out result)){
                    mode="Обычный токен Windows";
                    return result;
                }
            }
            using(var desktop=ReadDesktopToken(errors)) {
                if(TryStartUnprivileged(desktop,user.User,executable,args,directory,ref startup,"Токен рабочего стола",errors,out result)){
                    mode="Обычный токен рабочего стола";
                    return result;
                }
            }
        }
        throw new TelegramTokenException("Обычный токен Windows недоступен. "+string.Join("; ",errors)+".");
    }

    static SafeFileHandle ReadLinkedToken(SafeFileHandle primary,List<string> errors) {
        IntPtr raw;
        int returned;
        if(GetTokenInformation(primary,TokenLinkedToken,out raw,IntPtr.Size,out returned)&&raw!=IntPtr.Zero)
            return new SafeFileHandle(raw,true);
        errors.Add("Связанный токен: "+Marshal.GetLastWin32Error());
        return null;
    }

    static SafeFileHandle ReadDesktopToken(List<string> errors) {
        uint desktopPid;
        IntPtr shell=GetShellWindow();
        if(shell==IntPtr.Zero||GetWindowThreadProcessId(shell,out desktopPid)==0) {
            errors.Add("Рабочий стол не найден");
            return null;
        }
        using(var desktop=OpenProcess(0x1000,false,desktopPid)) {
            SafeFileHandle token;
            if(!desktop.IsInvalid&&OpenProcessToken(desktop.DangerousGetHandle(),TokenQuery|TokenDuplicate,out token))
                return token;
            errors.Add("Токен рабочего стола: "+Marshal.GetLastWin32Error());
            return null;
        }
    }

    static bool IsOrdinaryToken(SafeFileHandle token,SecurityIdentifier owner) {
        using(var identity=new WindowsIdentity(token.DangerousGetHandle())) {
            if(!owner.Equals(identity.User)||new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))return false;
        }
        int bytes;
        ReadTokenInformation(token,TokenIntegrityLevel,IntPtr.Zero,0,out bytes);
        if(bytes<=0||bytes>4096)return false;
        IntPtr label=Marshal.AllocHGlobal(bytes);
        try {
            if(!ReadTokenInformation(token,TokenIntegrityLevel,label,bytes,out bytes))return false;
            var integrity=new SecurityIdentifier(Marshal.ReadIntPtr(label)).Value;
            int level;
            return integrity.StartsWith("S-1-16-",StringComparison.Ordinal) &&
                int.TryParse(integrity.Substring(7),out level) && level<=MediumIntegrity;
        } finally {Marshal.FreeHGlobal(label);}
    }

    static bool TryStartUnprivileged(SafeFileHandle token,SecurityIdentifier owner,string executable,string args,string directory,
        ref StartupInfo startup,string method,List<string> errors,out ProcessInfo result) {
        result=new ProcessInfo();
        if(token==null||token.IsInvalid)return false;
        bool ordinary;
        try {ordinary=IsOrdinaryToken(token,owner);}
        catch(System.Security.SecurityException){ordinary=false;}
        catch(ArgumentException){ordinary=false;}
        if(!ordinary){
            errors.Add(method+": требуется тот же пользователь без повышения прав");
            return false;
        }
        SafeFileHandle primary;
        if(!DuplicateTokenEx(token,PrimaryTokenAccess,IntPtr.Zero,2,1,out primary)){
            errors.Add(method+": "+Marshal.GetLastWin32Error());
            return false;
        }
        using(primary) {
            IntPtr environment;
            if(!CreateEnvironmentBlock(out environment,primary,false))environment=IntPtr.Zero;
            try {
                if(CreateProcessAsUserW(primary,executable,new StringBuilder(args),IntPtr.Zero,IntPtr.Zero,false,SuspendedNoWindow|CreateUnicodeEnvironment,
                    environment,directory,ref startup,out result))return true;
                int first=Marshal.GetLastWin32Error();
                if(CreateProcessWithTokenW(primary,0,executable,new StringBuilder(args),SuspendedNoWindow|CreateUnicodeEnvironment,environment,
                    directory,ref startup,out result))return true;
                errors.Add(method+": "+first+"/"+Marshal.GetLastWin32Error());
            } finally {if(environment!=IntPtr.Zero)DestroyEnvironmentBlock(environment);}
            return false;
        }
    }

    [DllImport("userenv.dll",SetLastError=true)]
    static extern bool CreateEnvironmentBlock(out IntPtr environment,SafeFileHandle token,bool inherit);
    [DllImport("userenv.dll")]
    static extern bool DestroyEnvironmentBlock(IntPtr environment);
    [DllImport("kernel32.dll")]
    static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern SafeFileHandle OpenProcess(uint access,bool inherit,uint pid);
    [DllImport("user32.dll")]
    static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr window,out uint process);
    [DllImport("advapi32.dll",SetLastError=true)]
    static extern bool OpenProcessToken(IntPtr process,uint access,out SafeFileHandle token);
    [DllImport("advapi32.dll",SetLastError=true)]
    static extern bool GetTokenInformation(SafeFileHandle token,int info,out IntPtr value,int size,out int returned);
    [DllImport("advapi32.dll",EntryPoint="GetTokenInformation",SetLastError=true)]
    static extern bool ReadTokenInformation(SafeFileHandle token,int info,IntPtr value,int size,out int returned);
    [DllImport("advapi32.dll",SetLastError=true)]
    static extern bool DuplicateTokenEx(SafeFileHandle token,uint access,IntPtr attrs,int impersonation,int type,
        out SafeFileHandle result);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    static extern bool CreateProcessWithTokenW(SafeFileHandle token,uint logon,string app,StringBuilder cmd,uint flags,
        IntPtr environment,string directory,ref StartupInfo startup,out ProcessInfo info);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    static extern bool CreateProcessAsUserW(SafeFileHandle token,string app,StringBuilder cmd,IntPtr process,IntPtr thread,
        bool inherit,uint flags,IntPtr environment,string directory,ref StartupInfo startup,out ProcessInfo info);
}




sealed class TelegramTokenException : InvalidOperationException {
    internal TelegramTokenException(string message):base(message){}
}
