"""Run image caching tests with a synthetic HTTP handler and disposable profile."""
from pathlib import Path
import shutil
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
CHECK = r'''
using System.Security.Cryptography;
using SkiaSharp;
using Cache=Luma.ArtCacheWorker;
using Op=Luma.ArtCacheWorker.Operation;

namespace Luma;

sealed class Fixture:HttpMessageHandler
{
    public int Requests,Active,Peak;
    public static byte[] Make(int width,int height){
        using var image=new SKBitmap(width,height);
        image.Erase(SKColors.SlateBlue);
        using var data=image.Encode(SKEncodedImageFormat.Png,90);
        return data.ToArray();
    }
    public static readonly byte[] Good=Make(72,108);
    public readonly TaskCompletionSource Started=new(TaskCreationOptions.RunContinuationsAsynchronously);
    public readonly TaskCompletionSource Release=new(TaskCreationOptions.RunContinuationsAsynchronously);
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
        Interlocked.Increment(ref Requests);
        lock(this)Peak=Math.Max(Peak,++Active);
        try{
            string id=request.RequestUri!.Segments[2].Trim('/');
            if(id=="hold"){Started.TrySetResult();await Release.Task.WaitAsync(ct);}
            else await Task.Delay(20,ct);
            HttpContent content=new ByteArrayContent(Good);
            if(id=="large")content.Headers.ContentLength=Cache.MaxBytes+1;
            if(id=="unknown"){
                content=new StreamContent(new MemoryStream(new byte[Cache.MaxBytes+1]));
                content.Headers.ContentLength=null;
            }
            if(id=="corrupt")content=new ByteArrayContent([0,1,2]);
            if(id=="pixels")content=new ByteArrayContent(Make(1800,1800));
            return new(System.Net.HttpStatusCode.OK){Content=content};
        }finally{lock(this)Active--;}
    }
}

static class ArtCheck
{
    static void Check(bool ok,string label){
        if(!ok)throw new InvalidOperationException(label);
    }
    static async Task Main(){
        Directory.CreateDirectory(Store.Dir);
        var secret=Convert.ToBase64String(ProtectedData.Protect("testing"u8.ToArray(),null,DataProtectionScope.CurrentUser));
        var account=new Account("http://127.0.0.1/","mock","mock",secret,"desktop");
        using var api=new Server(account);
        var handler=Server.TestHandler;
        var item=JsonSerializer.Deserialize<Item>("""{"Id":"poster","Name":"demo","Type":"Movie"}""")!;
        Task<byte[]> Get(string id,CancellationToken ct=default)=>api.Picture(item with{Id=id},false,480,ct);
        string directory=Path.Combine(Store.Dir,"art");
        var size=Fixture.Good.Length;
        Cache.Configure(size*10,size*2,7,true);
        using var cts=new CancellationTokenSource();
        var canceled=Get("poster",cts.Token);
        var copies=Enumerable.Range(0,20).Select(_=>Get("poster")).ToArray();
        cts.Cancel();
        try{await canceled;throw new Exception("missed cancellation");}catch(OperationCanceledException){}
        await Task.WhenAll(copies);
        Check(handler.Requests==1&&copies.All(t=>ReferenceEquals(t.Result,copies[0].Result)),"coalesced copies");
        await Get("second");var renewed=await Get("poster");await Get("third");
        Check(ReferenceEquals(renewed,await Get("poster")),"LRU kept active poster");
        Check(Cache.MemoryUsage==(size*2,2),"memory cap");
        Cache.ClearMemory();await Get("poster");
        Check(handler.Requests==3&&Cache.MemoryUsage.Count==1,"disk hit");
        Cache.ClearMemory();
        foreach(var file in Directory.GetFiles(directory,"*.jpg"))File.SetLastWriteTimeUtc(file,DateTime.UtcNow.AddDays(-2));
        Cache.Configure(size*10,0,1,true);
        Check(Cache.Run(Op.Expired).Removed==3,"expiry");
        await Get("poster");
        var path=Directory.GetFiles(directory,"*.jpg").Single();
        File.WriteAllBytes(path,[1,2,3]);
        Check((await Get("poster")).Length==size&&File.ReadAllBytes(path).Length==size,"repair corrupt cache");
        using(var file=File.OpenWrite(path))file.SetLength(Cache.MaxBytes+1);
        Check((await Get("poster")).Length==size&&File.ReadAllBytes(path).Length==size,"repair oversize cache");
        await Task.WhenAll(Enumerable.Range(0,45).Select(n=>Get("item"+n)));
        Check(handler.Peak==4&&handler.Active==0,"concurrency cap");
        Check(Cache.Run(Op.Inspect).Bytes<=size*10,"automatic disk limit");
        var keep=Path.Combine(directory,"other.jpg");
        File.WriteAllText(keep,"not Luma");
        var oldPartial=path+"."+new string('a',32)+".part";
        File.WriteAllText(oldPartial,"old");
        File.SetLastWriteTimeUtc(oldPartial,DateTime.UtcNow.AddDays(-2));
        var active=path+"."+new string('b',32)+".part";
        File.WriteAllText(active,"new");
        Cache.Configure(size*10,size*2,7,true);
        var delayed=Get("hold");
        await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(4));
        Cache.Run(Op.Clear);handler.Release.SetResult();await delayed;
        Check(Cache.Run(Op.Inspect).Count==0&&Cache.MemoryUsage.Count==0,"late write after clear");
        Check(File.Exists(active)&&File.Exists(keep)&&!File.Exists(oldPartial),"file isolation");
        foreach(var bad in new[]{"large","unknown","corrupt","pixels"}){
            try{await Get(bad);throw new Exception("accepted "+bad);}
            catch(InvalidDataException){}
        }
        Check(Cache.Run(Op.Inspect).Count==0&&Cache.MemoryUsage.Count==0,"no bad cache entries");
        Cache.Configure(size*10,0,7,false);
        int before=handler.Requests;
        await Get("uncached");await Get("uncached");
        Check(handler.Requests==before+2&&Cache.Run(Op.Inspect).Count==0&&Cache.MemoryUsage.Count==0,"disable cache");
        Console.WriteLine($"PASS coalescing=21:1 peak={handler.Peak} LRU disk-cap expiry corrupt/oversize repair clear race isolation disable");
    }
}
'''


def run():
    with tempfile.TemporaryDirectory(dir=ROOT / '.tools', ignore_cleanup_errors=True) as tmp:
        work = Path(tmp)
        for name in ('*.cs', 'app.manifest', 'logo.png', 'luma.ico', 'packages.lock.json', 'Luma.csproj'):
            for source in (ROOT / 'src').glob(name):
                shutil.copyfile(source, work / source.name)
        def replace(name, old, new):
            file = work / name
            data = file.read_text(encoding='utf-8-sig')
            assert data.count(old) == 1, name
            file.write_text(data.replace(old, new), encoding='utf-8')
        replace('Server.cs', 'Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)',
                'AppContext.BaseDirectory')
        replace('Server.cs', 'readonly HttpClient http=new(){Timeout=',
                'internal static readonly Fixture TestHandler=new(); readonly HttpClient http=new(TestHandler){Timeout=')
        replace('Luma.csproj', '../.tools/mpv/', '../mpv/')
        replace('Luma.csproj', '<OutputType>WinExe</OutputType>',
                '<OutputType>Exe</OutputType><StartupObject>Luma.ArtCheck</StartupObject>')
        (work / 'ArtCheck.cs').write_text(CHECK, encoding='utf-8')
        subprocess.run([ROOT / '.tools/dotnet.exe', 'run', '--project', work / 'Luma.csproj',
                        '-p:NuGetAudit=false', '-p:UseSharedCompilation=false', '--self-contained'],
                       cwd=ROOT, check=True, timeout=100)


if __name__ == '__main__':
    run()

