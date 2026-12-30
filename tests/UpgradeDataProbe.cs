using System.Security.Cryptography;

namespace Luma;

static class UpgradeDataProbe
{
    static void Require(bool condition,string label)
    {
        if(!condition)throw new InvalidDataException(label);
    }

    public static async Task Main(string[] args)
    {
        if(args.Length!=3||!Uri.TryCreate(args[2],UriKind.Absolute,out var uri)||
            uri.Host!="127.0.0.1"||uri.Scheme!="http"||uri.PathAndQuery!="/"||uri.UserInfo!="")
            throw new ArgumentException("Disposable Jellyfin required");
        Require(Path.GetFullPath(Store.Dir)==Path.Combine(Environment.CurrentDirectory,"LumaDesktop"),"test profile");
        string stage=args[0],old=args[1];
        bool seed=stage=="seed";
        bool hasEnhancement=Version.Parse(old)>=new Version(1,5,0);
        if(seed)Require(Server.AppVersion==old,"fixture version");
        const long position=1230000000;
        const string endpoint="https://fixture.invalid/danmu-test";
        var sample=Encoding.UTF8.GetBytes("""{"comments":[{"p":"1.2,1,16777215,1","m":"迁移验证"}]}""");
        var source=new DandanEndpoint("验收来源",endpoint,IsDanmuApi:true);
        var match=new DandanMatch(101,"测试作品",1234,"第 1 集");
        using var db=new Store();
        if(seed){
            var login=await Server.Login(args[2],"LumaSmoke",Environment.GetEnvironmentVariable("LUMA_TEST_PASSWORD")!);
            db.Put("accounts",JsonSerializer.Serialize(new[]{login}));
            db.Put("active",login.Key);
            db.Put("layout-mode","影院布局");
            db.Put("page-motion","关闭");
            if(hasEnhancement)db.Put("video-enhancement:"+login.Key,"Fsr");
            MainWindow.WriteDandan(db,login.Key,new DandanConfig([new("Jellyfin",""),source]));
        }
        var account=JsonSerializer.Deserialize<Account[]>(db.Get("accounts"))!.Single();
        Require(account.Root==uri.AbsoluteUri&&account.Key==db.Get("active")&&account.Token.Length>0,"DPAPI + active login");
        Require(db.Get("page-motion")=="关闭"&&db.Get("layout-mode")=="影院布局","settings");
        Require(db.Get("video-enhancement:"+account.Key,"Off")==(hasEnhancement?"Fsr":"Off"),"quality");
        var sources=MainWindow.ReadDandan(db,account.Key);
        Require(sources.Sources.Contains(source)&&!sources.Online,"encrypted sources");
        using var api=new Server(account);
        var movie=(await api.List(api.Query("IncludeItemTypes=Movie"))).Single();
        using var queue=new DownloadQueue(account);
        if(seed){
            await DandanStore.Remember(account.Key,endpoint,movie.Id,match);
            await DandanStore.Write(account.Key,endpoint,1234,true,sample);
            Require(queue.Enqueue(await api.Detail(movie.Id)),"queue");
            for(int i=0;i<450;i++){
                if(queue.LocalPath(movie.Id)!=null&&!queue.FetchingExtras(movie.Id)&&
                    queue.Extras(movie.Id).Subtitles.Length>0)break;
                await Task.Delay(100);
            }
            queue.SavePosition(movie.Id,position);
        }
        Require(await DandanStore.Find(account.Key,endpoint,movie.Id)==match,"remembered episode");
        var bytes=await DandanStore.Read(account.Key,endpoint,1234,true);
        Require(bytes!=null&&sample.SequenceEqual(bytes)&&DanmakuCue.Read(bytes,out _).Length==1,"cache");
        Require(queue.Snapshot().Length==1&&queue.Find(movie.Id)?.Item.Start==position,"download + position");
        string path=queue.LocalPath(movie.Id)??throw new InvalidDataException("offline file");
        var original=Directory.GetFiles("movies","*.mkv").Single();
        Require(SHA256.HashData(File.ReadAllBytes(path)).SequenceEqual(SHA256.HashData(File.ReadAllBytes(original))),"file hash");
        var sub=queue.Extras(movie.Id).Subtitles.Single();
        Require(File.ReadAllText(sub.Path).Contains("Luma Test"),"subtitle");
        if(stage!="reopen")Require(queue.Unsent==1,"unsent offline progress");
        if(stage=="verify")await queue.SyncProgress();
        if(!seed)Require(queue.Unsent==0&&(await api.Detail(movie.Id)).Start==position,"sync and persistent state");
        Console.WriteLine($"PASS {stage} v{Server.AppVersion} login, preferences, danmu profile + cache, offline file hash, SRT, progress=123s, pending={queue.Unsent}");
    }
}
