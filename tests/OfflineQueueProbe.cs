using System.Net;

namespace Luma;

// Only compiled into the disposable cross-device fixture. A missing file has no
// download endpoint, so seed a completed local entry and keep all sync code real.
sealed partial class DownloadQueue
{
    internal void SeedCompleted(Item item)
    {
        var job=new Job(Stem(item.Id),new(new(item,DownloadState.Completed,1,1,null),null,null));
        File.WriteAllBytes(job.Final,[1]);
        job.Persist();
        jobs.Add(item.Id,job);
    }
}

sealed class QueueTestHandler : DelegatingHandler
{
    internal static string Target="",Mode="";
    internal static int Reads,Writes;
    public QueueTestHandler():base(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false}){}
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
    {
        var uri=request.RequestUri!;
        if(uri.Host!="127.0.0.1")throw new InvalidOperationException("test must stay on loopback");
        if(Target.Length>0&&uri.PathAndQuery.Contains(Target,StringComparison.OrdinalIgnoreCase)){
            if(request.Method==HttpMethod.Post){
                Interlocked.Increment(ref Writes);
                if(Mode!="readback")throw new InvalidOperationException("unexpected upload");
            }
            if(request.Method==HttpMethod.Get&&uri.AbsolutePath=="/Items"){
                int n=Interlocked.Increment(ref Reads);
                var state=new{PlaybackPositionTicks=0L,Played=false};
                var row=new{Id=Target,UserData=state};
                object? page=Mode switch{
                    "wrong-id"=>new{Items=new[]{new{Id=Guid.NewGuid().ToString("N"),UserData=state}}},
                    "duplicate"=>new{Items=new[]{row,row}},
                    "no-state"=>new{Items=new[]{new{Id=Target}}},
                    "incomplete"=>new{Items=new[]{new{Id=Target,UserData=new{Played=false}}}},
                    "invalid"=>new{Items=new[]{new{Id=Target,UserData=new{PlaybackPositionTicks=-1L,Played=false}}}},
                    "readback" when n==2=>new{Items=Array.Empty<object>()},
                    _=>null
                };
                if(page!=null)return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=JsonContent.Create(page)});
            }
        }
        return base.SendAsync(request,token);
    }
}

static class OfflineQueueProbe
{
    public static async Task Run(Account account,Server api,Item movie,Action<string> log)
    {
        if(new Uri(account.Root).Host!="127.0.0.1"||Store.Dir!=Path.Combine(Environment.CurrentDirectory,"LumaDesktop"))
            throw new InvalidOperationException("isolated test required");
        long next=1230000000L;
        foreach(string mode in new[]{"missing","wrong-id","duplicate","no-state","incomplete","invalid"}){
            var dir=Path.Combine(Environment.CurrentDirectory,"sync-"+mode);
            var absent=movie with{Id=Guid.NewGuid().ToString("N"),UserData=new State()};
            QueueTestHandler.Mode=mode;
            QueueTestHandler.Target=absent.Id;
            QueueTestHandler.Reads=QueueTestHandler.Writes=0;
            var valid=await api.Detail(movie.Id);
            using(var queue=new DownloadQueue(account,dir)){
                queue.SeedCompleted(absent);
                queue.SeedCompleted(valid);
                queue.SavePosition(absent.Id,910000000L);
                queue.SavePosition(valid.Id,next);
                if(queue.Unsent!=2)throw new Exception("expected two pending items");
                await queue.SyncProgress();
                var saved=(await api.Detail(valid.Id)).Start;
                if(QueueTestHandler.Reads!=1||QueueTestHandler.Writes!=0||queue.Unsent!=1||saved!=next||
                   queue.Conflict(absent.Id)!=null||!queue.HasRetryableProgress)
                    throw new Exception($"queue {mode} pending={queue.Unsent} next={saved/1e7:F1}s writes={QueueTestHandler.Writes}");
            }
            using(var reopened=new DownloadQueue(account,dir)){
                if(reopened.Unsent!=1||reopened.Find(absent.Id)?.Item.Start!=910000000L||
                   reopened.Find(valid.Id)?.Item.Start!=next)throw new Exception("pending position lost on reopen");
            }
            log($"PASS  Queue {mode} kept 91s without upload, next synced {next/1e7:F0}s, reopened");
            next+=10000000L;
        }
        QueueTestHandler.Mode="readback";
        QueueTestHandler.Target=movie.Id;
        QueueTestHandler.Reads=QueueTestHandler.Writes=0;
        using(var queue=new DownloadQueue(account,Path.Combine(Environment.CurrentDirectory,"sync-readback"))){
            queue.SeedCompleted(await api.Detail(movie.Id));
            queue.SavePosition(movie.Id,next);
            await queue.SyncProgress();
            if(queue.Unsent!=1||QueueTestHandler.Reads!=2||QueueTestHandler.Writes!=1||
                (await api.Detail(movie.Id)).Start!=next)throw new Exception("unconfirmed upload lost");
            await queue.SyncProgress();
            if(queue.Unsent!=0||QueueTestHandler.Reads!=3||QueueTestHandler.Writes!=1)
                throw new Exception("readback retry repeated the upload");
            log("PASS  Queue incomplete readback retained position and confirmed on retry without a second POST");
        }
        QueueTestHandler.Target="";
    }
}
