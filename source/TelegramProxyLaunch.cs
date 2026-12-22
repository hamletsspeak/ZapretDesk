using System.Threading;
using System.Threading.Tasks;

partial class Program {
    bool telegramSessionOffer;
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
        var fresh=binary.TrustedCopy(trustedSessionBinary);
        if(fresh==null)fresh=await TelegramProxyRelease.GetLatestAsync(TelegramHome,token);
        var proxy=await Task.Run(()=>TelegramProxyRuntime.Start(fresh,options,token,currentWindowsSession:true));
        telegramBinary=fresh;
        return proxy;
    }
}

