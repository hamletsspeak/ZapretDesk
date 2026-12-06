using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

[DataContract]
sealed class TelegramProxyOptions {
    [DataMember] internal int Port=1443;
    [DataMember] internal bool StartWithDesk;
    [DataMember] internal bool AllowElevatedSession;
    [DataMember] internal bool Fallback=true;
    [DataMember] internal bool MediaHttp2=true;
    [DataMember] internal bool Verbose;
    [DataMember] internal string Secret;
    [DataMember] internal string Domain;
    [DataMember] internal string[] DataCenters;

    [OnDeserializing]
    void Defaults(StreamingContext context) {Port=1443;Fallback=true;MediaHttp2=true;}

    internal TelegramProxyOptions Copy() {return (TelegramProxyOptions)MemberwiseClone();}

    internal static string GenerateSecret() {
        var bytes=new byte[16];
        using(var random=RandomNumberGenerator.Create())random.GetBytes(bytes);
        return BitConverter.ToString(bytes).Replace("-","").ToLowerInvariant();
    }

    internal static bool ValidSecret(string value) {
        return value!=null && Regex.IsMatch(value,@"\A[0-9a-f]{32}\z",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    }

    internal static string[] ParseCenters(string value) {
        var entries=value.Split(new[]{'\r','\n',',',';'},StringSplitOptions.RemoveEmptyEntries)
            .Select(item=>item.Trim()).Where(item=>item.Length>0).ToArray();
        foreach(string entry in entries) {
            var pair=entry.Split(new[]{':'},2);
            int center;
            IPAddress ip;
            if(pair.Length!=2||!int.TryParse(pair[0],out center)||center<1||center>9999||
                !IPAddress.TryParse(pair[1].Trim(),out ip)||ip.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetwork)
                throw new FormatException("Формат адреса дата-центра — номер:IPv4. Например, 4:149.154.167.220.");
        }
        if(entries.Select(entry=>entry.Substring(0,entry.IndexOf(':')).TrimStart('0')).Distinct().Count()!=entries.Length)
            throw new FormatException("Для каждого номера дата-центра укажите один адрес.");
        return entries;
    }

    internal string Link {
        get {return "tg://proxy?server=127.0.0.1&port="+Port.ToString(System.Globalization.CultureInfo.InvariantCulture)+"&secret=dd"+Secret;}
    }

    internal static string ConfigDirectory(string exe) {
        return Path.Combine(Path.GetDirectoryName(exe),"TgWsProxy_data");
    }

    internal void WriteConfig(string exe) {
        if(Port<1024||Port>65535||!ValidSecret(Secret))throw new InvalidOperationException("Проверьте порт и ключ прокси.");
        string directory=ConfigDirectory(exe);
        Directory.CreateDirectory(directory);
        var config=new PortableConfig {
            Port=Port,Secret=Secret.ToLowerInvariant(),Fallback=Fallback,MediaHttp2=MediaHttp2,Verbose=Verbose,
            DomainEnabled=!string.IsNullOrEmpty(Domain),Domains=string.IsNullOrEmpty(Domain)?new string[0]:new[]{Domain},
            DataCenters=DataCenters
        };
        string file=Path.Combine(directory,"config.json");
        string staged=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            using(var stream=File.Open(staged,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                new DataContractJsonSerializer(typeof(PortableConfig)).WriteObject(stream,config);
            if(File.Exists(file))File.Replace(staged,file,null);
            else File.Move(staged,file);
        } finally {if(File.Exists(staged))File.Delete(staged);}
        using(File.Open(Path.Combine(directory,".first_run_done_mtproto"),FileMode.OpenOrCreate)) {}
        using(File.Open(Path.Combine(directory,".ipv6_warned"),FileMode.OpenOrCreate)) {}
    }

    [DataContract]
    sealed class PortableConfig {
        [DataMember(Name="host")] internal string Host="127.0.0.1";
        [DataMember(Name="port")] internal int Port;
        [DataMember(Name="secret")] internal string Secret;
        [DataMember(Name="cfproxy")] internal bool Fallback;
        [DataMember(Name="h2")] internal bool MediaHttp2;
        [DataMember(Name="verbose")] internal bool Verbose;
        [DataMember(Name="check_updates")] internal bool CheckUpdates=false;
        [DataMember(Name="autostart")] internal bool AutoStart=false;
        [DataMember(Name="dc_ip",EmitDefaultValue=false)] internal string[] DataCenters;
        [DataMember(Name="cfproxy_user_domain")] internal string[] Domains;
        [DataMember(Name="cfproxy_user_domain_enabled")] internal bool DomainEnabled;
    }
}


