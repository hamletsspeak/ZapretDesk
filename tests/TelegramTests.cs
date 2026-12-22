using System;
using System.IO;

static partial class DeskTests {
    static void CheckTelegram(string home) {
        var folder=Directory.CreateDirectory(Path.Combine(home,"telegram")).FullName;
        var path=Path.Combine(folder,"A.bin");
        File.WriteAllBytes(path,new byte[0]);
        const string empty="e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";
        const string abc="ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";
        var trusted=new TelegramProxyBinary(path,"1.0",empty);
        var update=new TelegramProxyBinary(Path.Combine(folder,"B.bin"),"2.0",abc);
        Require(update.TrustedCopy(trusted)==null,"Unconfirmed update inherited trust");
        var cached=new TelegramProxyBinary(path,"1.0",abc);
        Require(cached.TrustedCopy(null)==null,"Cache alone authorized elevation");
        using(cached.TrustedCopy(trusted).OpenVerified()) {}
        File.WriteAllBytes(path,new byte[]{97,98,99});
        using(cached.OpenVerified()) {}
        try {
            using(cached.TrustedCopy(trusted).OpenVerified()) {}
            throw new InvalidOperationException("Rollback accepted a replaced file and manifest");
        } catch(IOException) {}

        var listener=new TelegramListenerState();
        listener.Record(false);
        Require(!listener.Available&&!listener.Lost,"Link available after a failed port check");
        listener.Record(true);
        listener.Record(false);
        Require(!listener.Lost,"Non-consecutive misses counted as a lost listener");
        listener.Record(false);
        Require(listener.Lost&&!listener.Available,"Persistent port loss ignored");
        listener.Record(true);
        Require(listener.Available&&!listener.Lost,"Recovered listener still blocked");
    }
}
