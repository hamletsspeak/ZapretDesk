using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Runtime.Serialization.Json;
using System.Xml;
using System.Xml.Linq;

internal static class TelegramTools {
    const int FirstPort=1024, LastPort=65535;
    const int ProbeRange=40;
    const int ConfigLimit=65536;

    internal static string StandardConfigPath {
        get {return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"TgWsProxy","config.json");}
    }

    internal static string DiagnosePort(int port) {
        ValidatePort(port);
        try {
            TelegramProxyRuntime.CheckFreePort(port);
            return "Порт "+port+" свободен для запуска на 127.0.0.1.";
        } catch(IOException error) {
            var socket=error.InnerException as SocketException;
            if(socket==null)throw;
            if(socket.SocketErrorCode==SocketError.AddressAlreadyInUse)
                return "Порт "+port+" уже занят. Можно подобрать другой локальный порт.";
            if(socket.SocketErrorCode==SocketError.AccessDenied)
                return "Windows ограничивает привязку к порту "+port+". Можно подобрать другой локальный порт.";
            return "Windows не разрешила открыть порт "+port+" ("+socket.SocketErrorCode+").";
        }
    }

    internal static int FindFreePort(int preferredPort) {
        ValidatePort(preferredPort);
        int start=Math.Min(preferredPort,LastPort-ProbeRange+1);
        for(int candidate=preferredPort;candidate<start+ProbeRange;candidate++) {
            if(CanBind(candidate))return candidate;
        }
        for(int candidate=preferredPort-1;candidate>=start;candidate--) {
            if(CanBind(candidate))return candidate;
        }
        throw new IOException("Рядом с портом "+preferredPort+" нет свободного локального порта.");
    }

    static bool CanBind(int port) {
        try {
            TelegramProxyRuntime.CheckFreePort(port);
            return true;
        } catch(IOException error) {
            var socket=error.InnerException as SocketException;
            if(socket!=null && (socket.SocketErrorCode==SocketError.AddressAlreadyInUse||
                socket.SocketErrorCode==SocketError.AccessDenied))return false;
            throw;
        }
    }

    static void ValidatePort(int port) {
        if(port<FirstPort||port>LastPort)throw new FormatException("Укажите порт от 1024 до 65535.");
    }

    internal static TelegramProxyOptions ImportSettings(string file,TelegramProxyOptions current) {
        XElement data;
        try {
            using(var input=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)) {
                if(input.Length==0||input.Length>ConfigLimit)
                    throw new FormatException("Выберите непустой config.json TG WS Proxy размером до 64 КБ.");
                int length=(int)input.Length;
                byte[] json=new byte[length];
                int offset=0;
                while(offset<length) {
                    int read=input.Read(json,offset,length-offset);
                    if(read==0)throw new IOException("Файл изменился во время импорта. Повторите попытку.");
                    offset+=read;
                }
                int bom=length>=3&&json[0]==0xef&&json[1]==0xbb&&json[2]==0xbf?3:0;
                var quotas=new XmlDictionaryReaderQuotas {
                    MaxDepth=12,MaxStringContentLength=ConfigLimit,MaxArrayLength=ConfigLimit,
                    MaxBytesPerRead=4096,MaxNameTableCharCount=8192
                };
                using(var reader=JsonReaderWriterFactory.CreateJsonReader(json,bom,length-bom,quotas))data=XElement.Load(reader);
            }
        } catch(XmlException) {
            throw new FormatException("Файл не удалось прочитать как JSON настроек TG WS Proxy.");
        }
        if((string)data.Attribute("type")!="object" || (data.Element("port")==null&&data.Element("secret")==null))
            throw new FormatException("В файле отсутствуют настройки порта и ключа TG WS Proxy.");

        var options=(current??new TelegramProxyOptions()).Copy();
        var port=data.Element("port");
        if(port!=null) {
            int value;
            if(!int.TryParse(port.Value,NumberStyles.None,CultureInfo.InvariantCulture,out value))
                throw new FormatException("Файл содержит неверный порт TG WS Proxy.");
            ValidatePort(value);
            options.Port=value;
        }
        var secret=data.Element("secret");
        if(secret!=null) {
            string value=secret.Value.Trim().ToLowerInvariant();
            if(value.Length==34&&value.StartsWith("dd",StringComparison.Ordinal))value=value.Substring(2);
            if(!TelegramProxyOptions.ValidSecret(value))
                throw new FormatException("Файл содержит неверный MTProto-ключ.");
            options.Secret=value;
        }
        options.Fallback=BoolSetting(data,"cfproxy",options.Fallback);
        options.MediaHttp2=BoolSetting(data,"h2",options.MediaHttp2);
        options.Verbose=BoolSetting(data,"verbose",options.Verbose);
        var domain=data.Element("cfproxy_user_domain");
        if(!BoolSetting(data,"cfproxy_user_domain_enabled",true))options.Domain="";
        else if(domain!=null)options.Domain=ReadDomain(domain);
        var centers=data.Element("dc_ip");
        if(centers!=null) {
            if((string)centers.Attribute("type")=="null")options.DataCenters=null;
            else options.DataCenters=TelegramProxyOptions.ParseCenters(string.Join(",",Values(centers)));
        }
        return options;
    }

    static bool BoolSetting(XElement data,string key,bool fallback) {
        var node=data.Element(key);
        if(node==null)return fallback;
        bool value;
        if(!bool.TryParse(node.Value,out value))throw new FormatException("Недопустимое значение параметра "+key+".");
        return value;
    }

    static System.Collections.Generic.IEnumerable<string> Values(XElement node) {
        return node.HasElements?node.Elements().Select(item=>item.Value):new[]{node.Value};
    }

    static string ReadDomain(XElement node) {
        string domain=Values(node).Select(value=>value.Trim()).FirstOrDefault(value=>value.Length>0);
        if(string.IsNullOrEmpty(domain))return "";
        try {
            domain=new IdnMapping().GetAscii(domain).ToLowerInvariant();
            if(domain.Length<=253&&domain.IndexOf('.')>0&&Uri.CheckHostName(domain)==UriHostNameType.Dns)return domain;
        } catch(ArgumentException) {}
        throw new FormatException("Файл содержит неверное доменное имя Cloudflare.");
    }
}

