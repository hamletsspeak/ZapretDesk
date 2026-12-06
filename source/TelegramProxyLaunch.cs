using System.Threading;
using System.Threading.Tasks;

partial class Program {
    bool telegramSessionOffer,telegramSessionConsent;
    TelegramProxyBinary trustedSessionBinary;

    async Task<TelegramProxyRuntime> StartTelegramProxy(TelegramProxyBinary binary,TelegramProxyOptions options,
        CancellationToken token,bool permitSession) {
        try {
            return await Task.Run(()=>TelegramProxyRuntime.Start(binary,options,token));
        } catch(TelegramTokenException) {
            if(!permitSession)throw;
        }
        token.ThrowIfCancellationRequested();
        telegramStatus="Обычный токен недоступен. Проверяем официальный файл перед запуском в текущем сеансе…";
        RefreshTelegramPage();
        var fresh=trustedSessionBinary;
        if(fresh==null || !string.Equals(fresh.Path,binary.Path,System.StringComparison.OrdinalIgnoreCase)){
            fresh=await TelegramProxyRelease.GetLatestAsync(TelegramHome,token);
            trustedSessionBinary=fresh;
        }
        var proxy=await Task.Run(()=>TelegramProxyRuntime.Start(fresh,options,token,currentWindowsSession:true));
        telegramBinary=fresh;
        return proxy;
    }
}

