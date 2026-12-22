using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

sealed class TelegramListenerState {
    int misses;
    internal bool Available {get{return misses==0;}}
    internal bool Lost {get{return misses==2;}}

    internal bool Record(bool owned) {
        int previous=misses;
        misses=owned?0:Math.Min(2,misses+1);
        return misses!=previous;
    }
}

sealed class TelegramProxyRuntime : IDisposable {
    readonly TrialJob job;
    FileStream verifiedFile;
    internal readonly TelegramProxyBinary Binary;
    internal readonly TelegramProxyOptions Settings;
    internal readonly TelegramListenerState Listener=new TelegramListenerState();
    internal string SecurityMode {get{return job.SecurityMode;}}

    TelegramProxyRuntime(TrialJob job,TelegramProxyBinary binary,TelegramProxyOptions options) {
        this.job=job;Binary=binary;Settings=options;
    }

    internal static async Task<TelegramProxyRuntime> Start(TelegramProxyBinary binary,TelegramProxyOptions options,CancellationToken cancel,bool currentWindowsSession=false) {
        cancel.ThrowIfCancellationRequested();
        if(IsExternalRunning())throw new InvalidOperationException("TG WS Proxy уже запущен отдельно. Закройте его через значок в трее.");
        CheckFreePort(options.Port);
        options.WriteConfig(binary.Path);
        var verified=binary.OpenVerified();
        TrialJob job;
        try {job=new TrialJob(Path.GetDirectoryName(binary.Path),binary.Path,"--portable",limitedUser:!currentWindowsSession);}
        catch {verified.Dispose();throw;}
        var runtime=new TelegramProxyRuntime(job,binary,options){verifiedFile=verified};
        try {
            var timer=Stopwatch.StartNew();
            while(timer.Elapsed<TimeSpan.FromSeconds(30)) {
                cancel.ThrowIfCancellationRequested();
                if(runtime.OwnsListener())return runtime;
                if(!runtime.ProcessAlive) {
                    var code=job.ExitCode;
                    if(!currentWindowsSession && StrategyTrials.IsElevated() && (code==0xc0000142||code==0xc0000022))
                        throw new TelegramTokenException("Windows не запустила прокси с обычным токеном (0x"+code.ToString("X8")+").");
                    throw new IOException("TG WS Proxy завершился до открытия порта (0x"+code.ToString("X8")+").");
                }
                await Task.Delay(250,cancel).ConfigureAwait(false);
            }
            throw new TimeoutException("TG WS Proxy не открыл локальный порт за 30 секунд.");
        } catch {runtime.Dispose();throw;}
    }

    internal static bool IsExternalRunning() {
        try {
            Mutex existing;
            if(!Mutex.TryOpenExisting(@"Local\TgWsProxy_SingleInstance",out existing))return false;
            using(existing)return true;
        } catch(UnauthorizedAccessException){return true;}
    }

    internal static void CheckFreePort(int port) {
        var listener=new TcpListener(IPAddress.Loopback,port);
        try {listener.ExclusiveAddressUse=true;listener.Start();}
        catch(SocketException error) {throw new IOException("Локальный порт "+port+" недоступен. Выберите другой порт.",error);}
        finally {listener.Stop();}
    }

    internal bool UsesElevatedSession {get{return SecurityMode.Contains("(администратор)");}}

    internal bool ProcessAlive {
        get {
            try {using(var process=Process.GetProcessById(job.ProcessId))return !process.HasExited;}
            catch(ArgumentException){return false;}
            catch(InvalidOperationException){return false;}
        }
    }

    internal bool OwnsListener() {
        int pid=ListenerPid(Settings.Port);
        if(pid==0)return false;
        try {using(var process=Process.GetProcessById(pid))return job.Contains(process);}
        catch(ArgumentException){return false;}
    }

    static int ListenerPid(int port) {
        int packedPort=(port>>8)|((port&255)<<8);
        int size=0;
        GetExtendedTcpTable(IntPtr.Zero,ref size,false,2,3,0);
        for(int attempt=0;attempt<3&&size>=4;attempt++) {
            IntPtr buffer=Marshal.AllocHGlobal(size);
            int capacity=size;
            try {
                uint status=GetExtendedTcpTable(buffer,ref size,false,2,3,0);
                if(status==122)continue;
                if(status!=0)throw new Win32Exception((int)status);
                int rows=Math.Min(Marshal.ReadInt32(buffer),(capacity-4)/24);
                for(int index=0;index<rows;index++) {
                    int offset=4+24*index;
                    int address=Marshal.ReadInt32(buffer,offset+4);
                    if(address==0x0100007f && (Marshal.ReadInt32(buffer,offset+8)&65535)==packedPort)
                        return Marshal.ReadInt32(buffer,offset+20);
                }
                return 0;
            } finally {Marshal.FreeHGlobal(buffer);}
        }
        return 0;
    }

    [DllImport("iphlpapi.dll")]
    static extern uint GetExtendedTcpTable(IntPtr table,ref int size,[MarshalAs(UnmanagedType.Bool)] bool sort,int family,int tableClass,uint reserved);

    public void Dispose() {job.Dispose();if(verifiedFile!=null)verifiedFile.Dispose();}
}





