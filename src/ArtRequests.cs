using System.Buffers;
using SkiaSharp;

namespace Luma;

static partial class ArtCacheWorker
{
    public const int MaxBytes=8*1024*1024;
    const int MaxEntries=512;
    static readonly SemaphoreSlim Slots=new(4,4);
    static readonly object State=new();
    static volatile int lifetimeDays=7;
    static long diskBytes=-1,diskBudget=512L<<20;
    static bool diskEnabled=true;
    static int generation;
    static long memoryBytes,memoryBudget=16L<<20;
    // Only detached images enter this LRU. Taking an image transfers exclusive
    // ownership back to the view, so a trim can never dispose a visible bitmap.
    static readonly LinkedList<IdleImage> Idle=new();
    static readonly Dictionary<(byte[] Source,int Width),LinkedListNode<IdleImage>> BySource=new();
    sealed record IdleImage(byte[] Source,int Width,Bitmap Bitmap,long Size);
    static long idleBytes;
    static Bitmap Take(LinkedListNode<IdleImage> node){
        var entry=node.Value;
        Idle.Remove(node);
        BySource.Remove((entry.Source,entry.Width));
        idleBytes-=entry.Size;
        return entry.Bitmap;
    }
    public static Bitmap? Rent(byte[] source,int width){
        lock(State)return BySource.TryGetValue((source,width),out var node)?Take(node):null;
    }
    public static void Return(string hash,byte[] source,int width,Bitmap bitmap){
        long size=4L*bitmap.PixelSize.Width*bitmap.PixelSize.Height;
        lock(State){
            // A refreshed or cleared compressed entry invalidates even a late return.
            if(Pictures.TryGetValue(hash,out var hit)&&ReferenceEquals(hit.Value.Bytes,source)
                &&size<=memoryBudget/4&&!BySource.ContainsKey((source,width))){
                BySource.Add((source,width),Idle.AddFirst(new IdleImage(source,width,bitmap,size)));
                idleBytes+=size;
                Fit();
                return;
            }
        }
        bitmap.Dispose();
    }
    static readonly Dictionary<string,LinkedListNode<Picture>> Pictures=new();
    static readonly LinkedList<Picture> Recency=new();
    sealed record Picture(string Hash,byte[] Bytes,DateTime Written);
    sealed class Request
    {
        public readonly CancellationTokenSource Cancel=new();
        public Task<byte[]> Result=null!;
        public int Users;
    }
    static readonly Dictionary<(HttpClient Client,string Hash,int Generation),Request> Requests=new();

    public static (long Bytes,int Count) MemoryUsage{
        get{lock(State)return (memoryBytes+idleBytes,Pictures.Count);}
    }
    static void Remove(LinkedListNode<Picture> node){
        for(var image=Idle.Last;image!=null;){
            var previous=image.Previous;
            if(ReferenceEquals(image.Value.Source,node.Value.Bytes))Take(image).Dispose();
            image=previous;
        }
        Recency.Remove(node);
        Pictures.Remove(node.Value.Hash);
        memoryBytes-=node.Value.Bytes.Length;
    }
    static void Fit(){
        while(Idle.Last!=null&&(idleBytes+memoryBytes>memoryBudget||Idle.Count>96))
            Take(Idle.Last).Dispose();
        while((memoryBytes>memoryBudget||Pictures.Count>MaxEntries)&&Recency.Last!=null)Remove(Recency.Last);
    }
    public static void ClearMemory(){
        lock(State){
            generation++;
            while(Idle.Last!=null)Take(Idle.Last).Dispose();
            Pictures.Clear();Recency.Clear();memoryBytes=0;
        }
    }
    public static void Configure(long diskLimit,long memoryLimit,int days,bool useDisk){
        lock(State){
            if(days!=lifetimeDays||useDisk!=diskEnabled)ClearMemory();
            lifetimeDays=days;diskEnabled=useDisk;
            Interlocked.Exchange(ref diskBudget,diskLimit);
            memoryBudget=memoryLimit;
            Fit();
        }
    }
    static void Remember(Picture picture,int epoch){
        lock(State){
            if(epoch!=generation||memoryBudget<picture.Bytes.Length)return;
            if(Pictures.TryGetValue(picture.Hash,out var existing))Remove(existing);
            Pictures.Add(picture.Hash,Recency.AddFirst(picture));
            memoryBytes+=picture.Bytes.Length;
            Fit();
        }
    }

    // Each viewport has its own cancellation. Abort the common transfer only when
    // every consumer has left. Never share an active transport between sessions.
    public static async Task<byte[]> Load(HttpClient client,string path,string hash,int width,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        Request request;
        (HttpClient,string,int) key;
        lock(State){
            if(Pictures.TryGetValue(hash,out var cached)){
                Recency.Remove(cached);Recency.AddFirst(cached);
                if(cached.Value.Written>DateTime.UtcNow.AddDays(-lifetimeDays))return cached.Value.Bytes;
                Remove(cached);
            }
            key=(client,hash,generation);
            if(!Requests.TryGetValue(key,out request!)){
                request=new();
                var epoch=generation;
                var persist=diskEnabled;
                request.Result=Task.Run(()=>Fetch(client,path,hash,width,epoch,persist,request.Cancel.Token));
                Requests.Add(key,request);
            }
            request.Users++;
        }
        try{return await request.Result.WaitAsync(ct).ConfigureAwait(false);}
        finally{
            bool last;
            lock(State){
                last=--request.Users==0;
                if(last)Requests.Remove(key);
            }
            if(last){
                if(!request.Result.IsCompleted)request.Cancel.Cancel();
                _=request.Result.ContinueWith(t=>{
                    _=t.Exception;
                    request.Cancel.Dispose();
                },CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
            }
        }
    }

    // Check encoded and decoded size before the UI allocates a full bitmap.
    // Also bound very narrow images, which DecodeToWidth could otherwise upscale.
    static void Validate(byte[] bytes,int width){
        using var stream=new MemoryStream(bytes,false);
        using var codec=SKCodec.Create(stream);
        if(codec==null)throw new InvalidDataException("无效图片");
        int w=codec.Info.Width,h=codec.Info.Height;
        long pixels=width<=720?2_000_000:8_500_000;
        if(w is <=0 or >8192||h is <=0 or >8192||(long)w*h>pixels||h>w*8||w>h*40||
            (width<=720&&(long)width*width*h>pixels*w))
            throw new InvalidDataException("图片尺寸过大");
    }
    static async Task<byte[]> Read(Stream input,long? length,CancellationToken token){
        if(length is <=0 or >MaxBytes)throw new InvalidDataException("图片文件大小不符合要求");
        if(length is long size){
            var buffer=new byte[(int)size];
            await input.ReadExactlyAsync(buffer,token).ConfigureAwait(false);
            return buffer;
        }
        byte[] scratch=ArrayPool<byte>.Shared.Rent(65536);
        try{
            using var output=new MemoryStream();
            while(true){
                int n=await input.ReadAsync(scratch.AsMemory(0,Math.Min(scratch.Length,MaxBytes+1-(int)output.Length)),token).ConfigureAwait(false);
                if(n==0)return output.ToArray();
                if(n+output.Length>MaxBytes)throw new InvalidDataException("图片文件过大");
                output.Write(scratch,0,n);
            }
        }finally{ArrayPool<byte>.Shared.Return(scratch);}
    }
    static bool SafeDirectory(DirectoryInfo folder){
        return folder.Exists&&!Link(folder)&&folder.Parent is {} parent&&!Link(parent);
    }
    static async Task<byte[]> Fetch(HttpClient client,string path,string hash,int width,int epoch,bool persist,CancellationToken ct){
        await Slots.WaitAsync(ct).ConfigureAwait(false);
        try{
            var folder=new DirectoryInfo(Path.Combine(Store.Dir,"art"));
            var file=new FileInfo(Path.Combine(folder.FullName,hash+".jpg"));
            if(persist){
                try{
                    if(SafeDirectory(folder)&&file.Exists&&!Link(file)&&file.LastWriteTimeUtc>DateTime.UtcNow.AddDays(-lifetimeDays)){
                        using var input=new FileStream(file.FullName,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete,4096,true);
                        var hit=await Read(input,input.Length,ct).ConfigureAwait(false);
                        ct.ThrowIfCancellationRequested();
                        Validate(hit,width);
                        Remember(new(hash,hit,file.LastWriteTimeUtc),epoch);
                        return hit;
                    }
                }catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidDataException){}
            }
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(25));
            using var response=await client.GetAsync(path,HttpCompletionOption.ResponseHeadersRead,timeout.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            using var stream=await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            var bytes=await Read(stream,response.Content.Headers.ContentLength,timeout.Token).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            Validate(bytes,width);
            if(persist){
                try{await StoreFile(folder,file,bytes,epoch,ct).ConfigureAwait(false);}
                catch(Exception e)when(e is IOException or UnauthorizedAccessException){}
            }
            Remember(new(hash,bytes,DateTime.UtcNow),epoch);
            return bytes;
        }finally{Slots.Release();}
    }
    static async Task StoreFile(DirectoryInfo folder,FileInfo file,byte[] bytes,int epoch,CancellationToken token){
        var root=new DirectoryInfo(Store.Dir);
        if(root.Exists&&Link(root))return;
        folder.Create();folder.Refresh();
        if(!SafeDirectory(folder))return;
        string temp=file.FullName+"."+Guid.NewGuid().ToString("N")+".part";
        try{
            await File.WriteAllBytesAsync(temp,bytes,token).ConfigureAwait(false);
            lock(Gate){
                token.ThrowIfCancellationRequested();
                if(epoch!=Volatile.Read(ref generation))return;
                folder.Refresh();file.Refresh();
                if(!SafeDirectory(folder)||file.Exists&&Link(file))return;
                long budget=Interlocked.Read(ref diskBudget);
                long previous=file.Exists?file.Length:0;
                File.Move(temp,file.FullName,true);
                if(diskBytes>=0)diskBytes+=bytes.Length-previous;
                if(budget>0&&(diskBytes<0||diskBytes>budget)){
                    // Leave some headroom so a full library does not trigger a scan on every poster.
                    Run(Operation.Trim,budget-budget/10);
                }
            }
        }finally{
            try{File.Delete(temp);}
            catch(Exception e)when(e is IOException or UnauthorizedAccessException){}
        }
    }
}
