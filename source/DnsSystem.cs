using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using Microsoft.Win32;

internal sealed class DnsAdapterInfo {
    internal readonly Guid Id;
    internal readonly string Name;
    internal string ReadError;
    internal readonly string[] CurrentDns;
    internal readonly string[] StaticIpv4, StaticIpv6;
    internal readonly bool HasIpv4,HasIpv6,DefaultRoute;
    internal readonly int Ipv4Index, Ipv6Index;

    internal DnsAdapterInfo(Guid id,string name,string[] current,int ipv4Index,int ipv6Index,bool defaultRoute,
        string[] staticIpv4=null,string[] staticIpv6=null) {
        Id=id;
        Name=name;
        CurrentDns=current;
        Ipv4Index=ipv4Index;
        Ipv6Index=ipv6Index;
        HasIpv4=ipv4Index>0;
        HasIpv6=ipv6Index>0;
        DefaultRoute=defaultRoute;
        StaticIpv4=staticIpv4??new string[0];
        StaticIpv6=staticIpv6??new string[0];
    }

    public override string ToString(){return Name;}
}

internal static class DnsSystem {
    const string RegistryBase=@"SYSTEM\CurrentControlSet\Services\";
    const string InterfacePath=@"\Parameters\Interfaces\";
    static readonly AddressFamily Ipv4=AddressFamily.InterNetwork;
    static readonly AddressFamily Ipv6=AddressFamily.InterNetworkV6;

    internal static DnsAdapterInfo[] ListAdapters() {
        var devices=new List<DnsAdapterInfo>();
        uint route;
        if(GetBestInterface(0x01010101,out route)!=0)route=0;
        foreach(var nic in NetworkInterface.GetAllNetworkInterfaces()) {
            Guid id;
            if(!IsRegularAdapter(nic)||!Guid.TryParse(nic.Id,out id))continue;
            try {
                devices.Add(ReadAdapter(nic,id,route));
            } catch(Exception error) {
                if(!(error is NetworkInformationException || error is IOException || error is UnauthorizedAccessException ||
                    error is ArgumentException || error is System.Security.SecurityException))throw;
                devices.Add(new DnsAdapterInfo(id,nic.Name,new string[0],0,0,false){ReadError=error.Message});
            }
        }
        return devices.OrderByDescending(device=>device.DefaultRoute)
            .ThenByDescending(device=>device.HasIpv4||device.HasIpv6).ThenBy(device=>device.Name).ToArray();
    }

    internal static DnsAdapterInfo ReadAdapter(Guid id) {return ReadAdapter(FindAdapter(id),id,0);}

    static DnsAdapterInfo ReadAdapter(NetworkInterface nic,Guid id,uint defaultRoute) {
        var ip=nic.GetIPProperties();
        bool up=nic.OperationalStatus==OperationalStatus.Up;
        bool ipv4=up && ip.UnicastAddresses.Any(entry=>Usable(entry.Address,Ipv4));
        bool ipv6=up && ip.UnicastAddresses.Any(entry=>Usable(entry.Address,Ipv6)) &&
            ip.GatewayAddresses.Any(entry=>entry.Address.AddressFamily==Ipv6 && !entry.Address.Equals(IPAddress.IPv6Any));
        int index4=ipv4?ip.GetIPv4Properties().Index:0;
        int index6=ipv6?ip.GetIPv6Properties().Index:0;
        return new DnsAdapterInfo(id,nic.Name,ip.DnsAddresses.Select(address=>address.ToString()).ToArray(),
            index4,index6,index4>0 && (uint)index4==defaultRoute,ReadStatic(id,Ipv4),ReadStatic(id,Ipv6));
    }

    static bool IsRegularAdapter(NetworkInterface nic) {
        switch(nic.NetworkInterfaceType) {
            case NetworkInterfaceType.Ethernet:
            case NetworkInterfaceType.Ethernet3Megabit:
            case NetworkInterfaceType.FastEthernetFx:
            case NetworkInterfaceType.FastEthernetT:
            case NetworkInterfaceType.GigabitEthernet:
            case NetworkInterfaceType.Wireless80211:
                return NetworkContext.AdapterMarker(nic.Name+" "+nic.Description)==null;
            default:return false;
        }
    }

    static bool Usable(IPAddress address,AddressFamily family) {
        if(address.AddressFamily!=family||IPAddress.IsLoopback(address))return false;
        if(family==Ipv6)return !address.IsIPv6LinkLocal&&!address.IsIPv6Multicast&&!address.Equals(IPAddress.IPv6Any);
        byte[] bytes=address.GetAddressBytes();
        return !address.Equals(IPAddress.Any)&&!(bytes[0]==169&&bytes[1]==254);
    }

    static string SharedHome {
        get {
            string root=Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            if(string.IsNullOrEmpty(root))throw new IOException("Недоступен общий каталог данных Windows.");
            return Path.Combine(root,"ZapretDesk");
        }
    }

    internal static bool HasBackup(string home,Guid id) {
        try {return ExistingBackup(BackupPath(SharedHome,id),home,id)!=null;}
        catch(IOException){return false;}
        catch(UnauthorizedAccessException){return false;}
    }

    internal static string ExistingBackup(string file,string home,Guid id) {
        if(File.Exists(file))return file;
        // Never delete files through a user-controlled path from the elevated process.
        if(File.Exists(file+".restored"))return null;
        string legacy=BackupPath(home,id);
        return File.Exists(legacy)?legacy:null;
    }

    internal static void Apply(string home,Guid id,string[] ipv4,string[] ipv6,Action preflight,Action verify,
        Func<string,bool> confirmLegacy) {
        var next4=ipv4==null?null:Normalize(ipv4,Ipv4,false);
        var next6=ipv6==null?null:Normalize(ipv6,Ipv6,false);
        if(next4==null&&next6==null)throw new InvalidOperationException("Не выбраны DNS-серверы для адаптера.");
        WithLock(delegate {
            var adapter=FindAdapter(id);
            if(adapter.OperationalStatus!=OperationalStatus.Up)
                throw new InvalidOperationException("Сетевой адаптер отключён. Подключитесь к сети и повторите.");
            string file=BackupPath(SharedHome,id);
            var prior=LoadBackup(file,home,id,confirmLegacy);
            var v4=next4==null?null:OpenFamily(id,Ipv4);
            var v6=next6==null?null:OpenFamily(id,Ipv6);
            string[] old4=v4==null?null:v4.Original;
            string[] old6=v6==null?null:v6.Original;
            preflight();
            bool edit4=next4!=null&&!next4.SequenceEqual(old4);
            bool edit6=next6!=null&&!next6.SequenceEqual(old6);
            if(!edit4&&!edit6){
                VerifyEffective(id,next4,next6);
                verify();
                return;
            }
            var backup=new DnsBackup {
                V4=prior!=null && prior.V4!=null?prior.V4:(edit4?old4:null),
                V6=prior!=null && prior.V6!=null?prior.V6:(edit6?old6:null)
            };
            SaveBackup(file,backup);
            try {
                if(edit4)v4.Set(next4);
                if(edit6)v6.Set(next6);
                Flush();
                VerifyEffective(id,next4,next6);
                verify();
                if(edit4)v4.Check();
                if(edit6)v6.Check();
            } catch(Exception failure) {
                string details;
                if(RestoreSettings(id,edit4?old4:null,edit6?old6:null,out details,v4,v6)) {
                    TryFlush();
                    if(prior==null)File.Delete(file);
                    else SaveBackup(file,prior);
                    throw new InvalidOperationException("Настройка отменена, прежние DNS восстановлены. "+failure.Message,failure);
                }
                throw new InvalidOperationException("Не удалось полностью отменить настройку. Резервная копия сохранена. "+
                    failure.Message+" "+details,failure);
            }
        });
    }

    internal static void Restore(string home,Guid id,Func<string,bool> confirmLegacy) {
        WithLock(delegate {
            FindAdapter(id);
            string file=BackupPath(SharedHome,id);
            var backup=LoadBackup(file,home,id,confirmLegacy);
            if(backup==null)throw new InvalidOperationException("Для этого адаптера нет общей копии DNS. "+
                "Для переноса старой копии откройте Desk в профиле Windows, где она была создана.");
            string details;
            bool restored=RestoreSettings(id,backup.V4,backup.V6,out details);
            TryFlush();
            if(!restored)
                throw new InvalidOperationException("Некоторые настройки DNS не восстановились. Резервная копия сохранена. "+
                    details);
            if(!File.Exists(file+".restored"))CreateProtectedFile(file+".restored");
            File.Delete(file);
        });
    }

    static void WithLock(Action change) {
        if(!StrategyTrials.IsElevated())throw new UnauthorizedAccessException("Для изменения DNS нужны права администратора.");
        using(var mutex=new Mutex(false,@"Global\ZapretDesk.DnsChanges")) {
            bool locked;
            try {locked=mutex.WaitOne(TimeSpan.FromSeconds(10));}
            catch(AbandonedMutexException){locked=true;}
            if(!locked)throw new InvalidOperationException("Другая операция DNS ещё не завершена.");
            try {
                ProtectedFlowseal.EnsureDirectory(SharedHome);
                ProtectedFlowseal.EnsureDirectory(Path.Combine(SharedHome,"DnsBackups"));
                change();
            }
            finally {mutex.ReleaseMutex();}
        }
    }

    static NetworkInterface FindAdapter(Guid id) {
        if(id==Guid.Empty)throw new ArgumentException("Неверный идентификатор сетевого адаптера.");
        foreach(var nic in NetworkInterface.GetAllNetworkInterfaces()) {
            Guid candidate;
            if(IsRegularAdapter(nic)&&Guid.TryParse(nic.Id,out candidate)&&id==candidate)return nic;
        }
        throw new InvalidOperationException("Выбранный сетевой адаптер больше недоступен.");
    }

    static string BackupPath(string home,Guid id) {
        return Path.Combine(home,"DnsBackups",id.ToString("N")+".json");
    }

    [DataContract]
    sealed class DnsBackup {
        [DataMember] internal string[] V4;
        [DataMember] internal string[] V6;
    }

    static DnsBackup LoadBackup(string file,string home,Guid id,Func<string,bool> confirmLegacy) {
        string source=ExistingBackup(file,home,id);
        if(source==null)return null;
        bool legacy=source!=file;
        if(legacy) {
            ProtectedFlowseal.CheckAttributes(new DirectoryInfo(home));
            ProtectedFlowseal.CheckAttributes(new DirectoryInfo(Path.GetDirectoryName(source)));
            ProtectedFlowseal.CheckAttributes(new FileInfo(source));
        } else ProtectedFlowseal.VerifyFile(file);
        var data=ReadBackup(source);
        if(legacy) {
            if(!confirmLegacy("IPv4: "+Describe(data.V4)+"\nIPv6: "+Describe(data.V6)))
                throw new InvalidOperationException("Перенос прежней копии DNS отменён.");
            SaveBackup(file,data);
        }
        return data;
    }

    static string Describe(string[] servers) {
        return servers==null?"без изменений":servers.Length==0?"автоматически":string.Join(", ",servers);
    }

    static DnsBackup ReadBackup(string file) {
        using(var stream=File.OpenRead(file)) {
            if(stream.Length>8192)throw new InvalidDataException("Резервная копия DNS повреждена.");
            var data=(DnsBackup)new DataContractJsonSerializer(typeof(DnsBackup)).ReadObject(stream);
            if(data==null||data.V4==null&&data.V6==null)throw new InvalidDataException("Резервная копия DNS пуста.");
            if(data.V4!=null)data.V4=Normalize(data.V4,Ipv4,true);
            if(data.V6!=null)data.V6=Normalize(data.V6,Ipv6,true);
            return data;
        }
    }

    static void CreateProtectedFile(string file) {
        using(File.Open(file,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {}
        ProtectedFlowseal.ProtectFile(new FileInfo(file),false);
        ProtectedFlowseal.VerifyFile(file);
    }

    static void SaveBackup(string file,DnsBackup backup) {
        string staged=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            CreateProtectedFile(staged);
            using(var stream=File.Open(staged,FileMode.Open,FileAccess.Write,FileShare.None)) {
                new DataContractJsonSerializer(typeof(DnsBackup)).WriteObject(stream,backup);
                stream.Flush(true);
            }
            if(File.Exists(file)) {
                ProtectedFlowseal.VerifyFile(file);
                File.Replace(staged,file,null);
            }
            else File.Move(staged,file);
        } finally {if(File.Exists(staged))File.Delete(staged);}
    }

    static string RegistryPath(Guid id,AddressFamily family) {
        return RegistryBase+(family==Ipv6?"Tcpip6":"Tcpip")+InterfacePath+id.ToString("B");
    }

    static string[] ReadStatic(Guid id,AddressFamily family) {
        using(var key=Registry.LocalMachine.OpenSubKey(RegistryPath(id,family))) {
            var value=key==null?null:key.GetValue("NameServer");
            if(value==null)return new string[0];
            var entries=value as string[];
            if(entries==null) {
                var list=value as string;
                if(list==null)throw new InvalidDataException("Windows сообщила неподдерживаемый формат DNS.");
                entries=list.Split(new[]{' ',',',';','\t','\n','\r'},StringSplitOptions.RemoveEmptyEntries);
            }
            return Normalize(entries,family,true);
        }
    }

    static string[] Normalize(string[] entries,AddressFamily family,bool allowEmpty) {
        if(entries.Length>32||entries.Length==0&&!allowEmpty)throw new ArgumentException("Укажите хотя бы один DNS-сервер для выбранного протокола.");
        var servers=new List<string>();
        foreach(var entry in entries) {
            IPAddress address;
            if(!IPAddress.TryParse(entry,out address)||address.AddressFamily!=family||
                address.Equals(IPAddress.Any)||address.Equals(IPAddress.IPv6Any))
                throw new ArgumentException("Некорректный адрес DNS-сервера для выбранного протокола.");
            servers.Add(address.ToString());
        }
        return servers.ToArray();
    }

    static void VerifyEffective(Guid id,string[] next4,string[] next6) {
        var timer=Stopwatch.StartNew();
        bool matches4,matches6;
        do {
            var adapter=ReadAdapter(id);
            var addresses=adapter.CurrentDns.Select(IPAddress.Parse).ToArray();
            matches4=MatchesEffective(addresses,Ipv4,next4) &&
                (next4==null || adapter.HasIpv4 && next4.SequenceEqual(adapter.StaticIpv4));
            matches6=MatchesEffective(addresses,Ipv6,next6) &&
                (next6==null || adapter.HasIpv6 && next6.SequenceEqual(adapter.StaticIpv6));
            if(matches4 && matches6)return;
            Thread.Sleep(150);
        } while(timer.Elapsed<TimeSpan.FromSeconds(3));
        string family=matches4?"IPv6":matches6?"IPv4":"IPv4 и IPv6";
        throw new InvalidOperationException("Windows не подтвердила активные DNS выбранного адаптера для "+family+".");
    }

    static bool MatchesEffective(IPAddress[] current,AddressFamily family,string[] expected) {
        return expected==null || expected.SequenceEqual(current.Where(address=>address.AddressFamily==family)
            .Select(address=>address.ToString()));
    }

    internal static bool RestoreSettings(Guid id,string[] ipv4,string[] ipv6,out string details,
        FamilyChange changed4=null,FamilyChange changed6=null) {
        var results=new List<string>();
        bool v4=RestoreFamily(id,Ipv4,ipv4,"IPv4",results,changed4);
        bool v6=RestoreFamily(id,Ipv6,ipv6,"IPv6",results,changed6);
        details=string.Join(" ",results);
        return v4 && v6;
    }

    static bool RestoreFamily(Guid id,AddressFamily family,string[] servers,string label,List<string> results,FamilyChange change) {
        if(servers==null)return true;
        try {
            (change??OpenFamily(id,family)).Set(servers);
            results.Add(label+" восстановлен.");
            return true;
        } catch(Exception error) {
            results.Add(label+" не восстановлен. "+error.Message);
            return false;
        }
    }

    internal sealed class FamilyChange {
        readonly Func<string[]> read;
        readonly Func<string[],uint> write;
        readonly Action<string[],int> netsh;
        internal readonly string[] Original;
        string[] confirmed;

        internal FamilyChange(Func<string[]> read,Func<string[],uint> write,Action<string[],int> netsh) {
            this.read=read;
            this.write=write;
            this.netsh=netsh;
            Original=confirmed=read();
        }

        internal void Check() {
            if(!read().SequenceEqual(confirmed))
                throw new InvalidOperationException("DNS изменён извне. Проверьте адреса перед ручным восстановлением.");
        }

        bool Confirm(string[] expected) {
            if(!read().SequenceEqual(expected))return false;
            confirmed=expected;
            return true;
        }

        internal void Set(string[] servers) {
            Check();
            if(confirmed.SequenceEqual(servers))return;
            uint code;
            try {code=write(servers);}
            catch(EntryPointNotFoundException){code=50;}
            if(code==0) {
                if(Confirm(servers))return;
                if(servers.Length!=0)throw new InvalidOperationException("Windows не подтвердила новый список DNS-серверов.");
            } else if(code!=50 && !(code==87 && servers.Length==0))throw new Win32Exception((int)code);

            // Each successful netsh command commits a separate, reversible prefix.
            for(int i=0;i<Math.Max(1,servers.Length);i++) {
                Check();
                netsh(servers,i);
                if(!Confirm(servers.Take(i+1).ToArray()))
                    throw new InvalidOperationException("Windows не подтвердила изменение DNS через netsh.");
            }
        }
    }

    static FamilyChange OpenFamily(Guid id,AddressFamily family) {
        return new FamilyChange(()=>ReadStatic(id,family),servers=>{
            var settings=new InterfaceDnsSettings {
                Version=1,
                Flags=(family==Ipv6?1UL:0UL)|2UL,
                NameServer=string.Join(",",servers)
            };
            return SetInterfaceDnsSettings(id,ref settings);
        },(servers,i)=>SetWithNetsh(id,family,servers,i));
    }

    static void SetWithNetsh(Guid id,AddressFamily family,string[] servers,int i) {
        var ip=FindAdapter(id).GetIPProperties();
        bool v6=family==Ipv6;
        string index=(v6?ip.GetIPv6Properties().Index:ip.GetIPv4Properties().Index).ToString(CultureInfo.InvariantCulture);
        string prefix="interface "+(v6?"ipv6":"ipv4")+" ";
        if(i==0) {
            string source=servers.Length==0?"dhcp":"static address="+servers[0];
            RunSystem("netsh.exe",prefix+"set dnsservers name="+index+" source="+source+" register="+
                Registration(id,family)+(servers.Length==0?"":" validate=no"));
            return;
        }
        RunSystem("netsh.exe",prefix+"add dnsservers name="+index+" address="+servers[i]+
            " index="+(i+1).ToString(CultureInfo.InvariantCulture)+" validate=no");
    }

    static string Registration(Guid id,AddressFamily family) {
        using(var key=Registry.LocalMachine.OpenSubKey(RegistryPath(id,family))) {
            if(key==null)return "primary";
            if(object.Equals(key.GetValue("RegistrationEnabled"),0))return "none";
            return object.Equals(key.GetValue("RegisterAdapterName"),1)?"both":"primary";
        }
    }

    static void Flush(){RunSystem("ipconfig.exe","/flushdns");}
    static void TryFlush(){try{Flush();}catch(IOException){}catch(Win32Exception){}}

    static void RunSystem(string file,string args) {
        var start=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,file),args) {
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,RedirectStandardOutput=true
        };
        using(var process=Process.Start(start)) {
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            if(!process.WaitForExit(10000)) {
                try {process.Kill();}
                catch(InvalidOperationException){}
                throw new IOException("Windows не завершила обновление DNS вовремя.");
            }
            if(process.ExitCode!=0)throw new IOException("Windows отклонила операцию DNS (код "+process.ExitCode+").");
        }
    }

    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct InterfaceDnsSettings {
        internal uint Version;
        internal ulong Flags;
        [MarshalAs(UnmanagedType.LPWStr)] internal string Domain,NameServer,SearchList;
        internal uint RegistrationEnabled,RegisterAdapterName,EnableLlmnr,QueryAdapterName;
        [MarshalAs(UnmanagedType.LPWStr)] internal string ProfileNameServer;
    }

    [DllImport("iphlpapi.dll")]
    static extern uint GetBestInterface(uint address,out uint index);
    [DllImport("iphlpapi.dll")]
    static extern uint SetInterfaceDnsSettings(Guid interfaceId,ref InterfaceDnsSettings settings);
}

