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
    internal readonly bool HasIpv4,HasIpv6,DefaultRoute;

    internal DnsAdapterInfo(Guid id,string name,string[] current,bool ipv4,bool ipv6,bool defaultRoute) {
        Id=id;
        Name=name;
        CurrentDns=current;
        HasIpv4=ipv4;
        HasIpv6=ipv6;
        DefaultRoute=defaultRoute;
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
                var ip=nic.GetIPProperties();
                bool ipv4=ip.UnicastAddresses.Any(entry=>Usable(entry.Address,Ipv4));
                bool ipv6=ip.UnicastAddresses.Any(entry=>Usable(entry.Address,Ipv6)) &&
                    ip.GatewayAddresses.Any(entry=>entry.Address.AddressFamily==Ipv6 && !entry.Address.Equals(IPAddress.IPv6Any));
                bool preferred=route!=0 && ipv4 && (uint)ip.GetIPv4Properties().Index==route;
                devices.Add(new DnsAdapterInfo(id,nic.Name,ip.DnsAddresses.Select(address=>address.ToString()).ToArray(),
                    nic.OperationalStatus==OperationalStatus.Up && ipv4,nic.OperationalStatus==OperationalStatus.Up && ipv6,
                    preferred));
            } catch(NetworkInformationException ex) {
                devices.Add(new DnsAdapterInfo(id,nic.Name,new string[0],false,false,false){ReadError=ex.Message});
            }
        }
        return devices.OrderByDescending(device=>device.DefaultRoute)
            .ThenByDescending(device=>device.HasIpv4||device.HasIpv6).ThenBy(device=>device.Name).ToArray();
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

    internal static bool HasBackup(string home,Guid id) {return File.Exists(BackupPath(home,id));}

    internal static void Apply(string home,Guid id,string[] ipv4,string[] ipv6,Action verify=null) {
        var next4=ipv4==null?null:Normalize(ipv4,Ipv4,false);
        var next6=ipv6==null?null:Normalize(ipv6,Ipv6,false);
        if(next4==null&&next6==null)throw new InvalidOperationException("Не выбраны DNS-серверы для адаптера.");
        WithLock(delegate {
            var adapter=FindAdapter(id);
            if(adapter.OperationalStatus!=OperationalStatus.Up)
                throw new InvalidOperationException("Сетевой адаптер отключён. Подключитесь к сети и повторите.");
            string file=BackupPath(home,id);
            var prior=ReadBackup(file);
            string[] old4=next4==null?null:ReadStatic(id,Ipv4);
            string[] old6=next6==null?null:ReadStatic(id,Ipv6);
            bool edit4=next4!=null&&!next4.SequenceEqual(old4);
            bool edit6=next6!=null&&!next6.SequenceEqual(old6);
            if(!edit4&&!edit6){if(verify!=null)verify();return;}
            var backup=new DnsBackup {
                V4=prior!=null && prior.V4!=null?prior.V4:(edit4?old4:null),
                V6=prior!=null && prior.V6!=null?prior.V6:(edit6?old6:null)
            };
            SaveBackup(file,backup);
            try {
                if(edit4)Set(id,Ipv4,next4);
                if(edit6)Set(id,Ipv6,next6);
                Flush();
                if(verify!=null)verify();
            } catch(Exception failure) {
                var rollback=WriteBoth(id,edit4?old4:null,edit6?old6:null);
                if(rollback.Count==0) {
                    TryFlush();
                    if(prior==null)File.Delete(file);
                    else SaveBackup(file,prior);
                    throw new InvalidOperationException("Настройка отменена, прежние DNS восстановлены. "+failure.Message,failure);
                }
                throw new InvalidOperationException("Не удалось полностью отменить настройку. Резервная копия сохранена. "+
                    failure.Message+" "+string.Join(" ",rollback),failure);
            }
        });
    }

    internal static void Restore(string home,Guid id) {
        WithLock(delegate {
            FindAdapter(id);
            string file=BackupPath(home,id);
            var backup=ReadBackup(file);
            if(backup==null)throw new InvalidOperationException("Для этого адаптера нет сохранённых настроек DNS.");
            var errors=WriteBoth(id,backup.V4,backup.V6);
            TryFlush();
            if(errors.Count!=0)
                throw new InvalidOperationException("Некоторые настройки DNS не восстановились. Резервная копия сохранена. "+
                    string.Join(" ",errors));
            File.Delete(file);
        });
    }

    static void WithLock(Action change) {
        using(var mutex=new Mutex(false,@"Local\ZapretDesk.DnsChanges")) {
            bool locked;
            try {locked=mutex.WaitOne(TimeSpan.FromSeconds(10));}
            catch(AbandonedMutexException){locked=true;}
            if(!locked)throw new InvalidOperationException("Другая операция DNS ещё не завершена.");
            try {change();}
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

    static DnsBackup ReadBackup(string file) {
        if(!File.Exists(file))return null;
        using(var stream=File.OpenRead(file)) {
            if(stream.Length>8192)throw new InvalidDataException("Резервная копия DNS повреждена.");
            var data=(DnsBackup)new DataContractJsonSerializer(typeof(DnsBackup)).ReadObject(stream);
            if(data==null||data.V4==null&&data.V6==null)throw new InvalidDataException("Резервная копия DNS пуста.");
            if(data.V4!=null)data.V4=Normalize(data.V4,Ipv4,true);
            if(data.V6!=null)data.V6=Normalize(data.V6,Ipv6,true);
            return data;
        }
    }

    static void SaveBackup(string file,DnsBackup backup) {
        Directory.CreateDirectory(Path.GetDirectoryName(file));
        string staged=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            using(var stream=File.Create(staged)) {
                new DataContractJsonSerializer(typeof(DnsBackup)).WriteObject(stream,backup);
                stream.Flush(true);
            }
            if(File.Exists(file))File.Replace(staged,file,null);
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

    static List<string> WriteBoth(Guid id,string[] ipv4,string[] ipv6) {
        var errors=new List<string>();
        if(ipv4!=null) {
            try {Set(id,Ipv4,ipv4);}
            catch(Exception error){errors.Add("IPv4: "+error.Message);}
        }
        if(ipv6!=null) {
            try {Set(id,Ipv6,ipv6);}
            catch(Exception error){errors.Add("IPv6: "+error.Message);}
        }
        return errors;
    }

    static void Set(Guid id,AddressFamily family,string[] servers) {
        if(ReadStatic(id,family).SequenceEqual(servers))return;
        try {
            Guid interfaceId=id;
            var settings=new InterfaceDnsSettings {
                Version=1,
                Flags=(family==Ipv6?1UL:0UL)|2UL,
                NameServer=string.Join(",",servers)
            };
            uint code=SetInterfaceDnsSettings(interfaceId,ref settings);
            // Older Windows builds may require the netsh DHCP reset syntax.
            if(code==50||code==87&&servers.Length==0)SetWithNetsh(id,family,servers);
            else if(code!=0)throw new Win32Exception((int)code);
        } catch(EntryPointNotFoundException){SetWithNetsh(id,family,servers);}
        if(!ReadStatic(id,family).SequenceEqual(servers)) {
            if(servers.Length==0)SetWithNetsh(id,family,servers);
            if(!ReadStatic(id,family).SequenceEqual(servers))
                throw new InvalidOperationException("Windows не подтвердила новый список DNS-серверов.");
        }
    }

    static void SetWithNetsh(Guid id,AddressFamily family,string[] servers) {
        var ip=FindAdapter(id).GetIPProperties();
        bool v6=family==Ipv6;
        string index=(v6?ip.GetIPv6Properties().Index:ip.GetIPv4Properties().Index).ToString(CultureInfo.InvariantCulture);
        string prefix="interface "+(v6?"ipv6":"ipv4")+" ";
        string register=Registration(id,family);
        if(servers.Length==0) {
            RunSystem("netsh.exe",prefix+"set dnsservers name="+index+" source=dhcp register="+register);
            return;
        }
        RunSystem("netsh.exe",prefix+"set dnsservers name="+index+" source=static address="+servers[0]+" register="+register+" validate=no");
        for(int i=1;i<servers.Length;i++)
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

