namespace Luma;

partial class LibraryViewModel
{
    // The network adapter can remain connected while Jellyfin itself is unavailable.
    // Only arm this timer after authenticated views have loaded. Offline-only mode
    // calls Select without StartProgressRetry and never attempts a background upload.
    DispatcherTimer? progressRetry;
    public void StopProgressRetry(){
        progressRetry?.Stop();
        progressRetry=null;
    }
    public void StartProgressRetry(Server session){
        StopProgressRetry();
        var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(30)};
        progressRetry=timer;
        bool busy=false;
        timer.Tick+=async(_,_)=>{
            if(busy||progressRetry!=timer||Api!=session||queue is not {} library)return;
            if(!library.HasRetryableProgress){timer.Interval=TimeSpan.FromSeconds(30);return;}
            busy=true;
            try{
                await library.SyncProgress();
                if(progressRetry==timer&&queue==library)
                    timer.Interval=TimeSpan.FromSeconds(library.HasRetryableProgress?Math.Min(120,timer.Interval.TotalSeconds*2):30);
            }finally{busy=false;}
        };
        timer.Start();
    }
}

sealed partial class DownloadQueue
{
    sealed record PointOfPlay(long PlaybackPositionTicks,bool Played)
    {
        public static PointOfPlay From(Item item)=>new(item.Start,item.UserData?.Played??false);
        public static PointOfPlay? FromLookup(JsonElement page,string id){
            // Missing items also return HTTP 200. Keep their pending changes and
            // let the next download sync. Never treat absent state as position zero.
            if(page.ValueKind!=JsonValueKind.Object||!page.TryGetProperty("Items",out var items)||
               items.ValueKind!=JsonValueKind.Array||items.GetArrayLength()!=1)return null;
            var item=items[0];
            if(item.ValueKind!=JsonValueKind.Object||!item.TryGetProperty("Id",out var key)||
               key.ValueKind!=JsonValueKind.String||!string.Equals(key.GetString(),id,StringComparison.OrdinalIgnoreCase)||
               !item.TryGetProperty("UserData",out var data)||data.ValueKind!=JsonValueKind.Object||
               !data.TryGetProperty("PlaybackPositionTicks",out var pos)||pos.ValueKind!=JsonValueKind.Number||
               !pos.TryGetInt64(out var ticks)||ticks<0||!data.TryGetProperty("Played",out var played)||
               played.ValueKind is not (JsonValueKind.True or JsonValueKind.False))return null;
            return new(ticks,played.GetBoolean());
        }
        public string Label=>Played?"已看完":TimeSpan.FromTicks(PlaybackPositionTicks).ToString(@"hh\:mm\:ss");
    }
    sealed record Pending(PointOfPlay Baseline,DateTime Watched,PointOfPlay? Conflict=null);
    readonly CancellationTokenSource stopSync=new();
    Task sync=Task.CompletedTask;
    long changes;
    public long SyncChanges=>Interlocked.Read(ref changes);
    public string ProgressLabel(string id){
        lock(gate){
            var p=jobs.GetValueOrDefault(id)?.Data.Pending;
            return p==null?"":p.Conflict==null?"  ·  待同步":"  ·  进度冲突，请在更多菜单选择";
        }
    }
    public string? Conflict(string id){
        lock(gate){
            var j=jobs.GetValueOrDefault(id);
            return j?.Data.Pending?.Conflict is {} other?$"本机 {PointOfPlay.From(j.Entry.Item).Label}，服务器 {other.Label}":null;
        }
    }
    public bool HasRetryableProgress {get{lock(gate)return !disposed&&jobs.Values.Any(j=>!j.Removing&&j.Data.Pending is {Conflict:null});}}
    public int Unsent {get{lock(gate)return jobs.Values.Count(j=>j.Data.Pending!=null);}}
    void Commit(Job job,Metadata data){
        var old=job.Data;
        job.Data=data;
        try{job.Persist();Interlocked.Increment(ref changes);}
        catch{job.Data=old;throw;}
    }
    void SetProgress(Job j,PointOfPlay point,Pending? pending){
        var item=j.Entry.Item;
        var state=(item.UserData??new State()) with{PlaybackPositionTicks=point.PlaybackPositionTicks,Played=point.Played};
        Commit(j,j.Data with{Entry=j.Entry with{Item=item with{UserData=state}},Pending=pending});
    }
    public void SavePosition(string id,long ticks,bool finished=false){
        lock(gate){
            if(disposed||!jobs.TryGetValue(id,out var j)||j.Removing)return;
            var point=new PointOfPlay(finished?0:Math.Max(0,ticks),finished);
            var previous=PointOfPlay.From(j.Entry.Item);
            if(previous==point)return;
            var p=j.Data.Pending;
            SetProgress(j,point,new(p?.Baseline??previous,DateTime.UtcNow,p?.Conflict));
        }
    }
    public Task SyncProgress(string? id=null,bool useLocal=false){
        lock(gate){
            if(disposed||offlineOnly)return Task.CompletedTask;
            if(!sync.IsCompleted)return sync;
            var todo=jobs.Values.Where(j=>!j.Removing&&j.Data.Pending!=null&&
                (id==null?j.Data.Pending.Conflict==null:j.Entry.Item.Id==id)).ToArray();
            if(todo.Length==0)return Task.CompletedTask;
            return sync=Task.Run(async()=>{
                foreach(var j in todo){
                    if(stopSync.IsCancellationRequested)break;
                    try{await SyncOne(j,id!=null,useLocal);}
                    catch(HttpRequestException ex) when(ex.StatusCode==System.Net.HttpStatusCode.NotFound){continue;}
                    catch(Exception){break;} // Preserve unsent changes across outages and expired sessions.
                }
            });
        }
    }
    async Task SyncOne(Job j,bool resolve,bool useLocal){
        Metadata data;
        lock(gate){
            if(disposed||j.Removing||j.Data.Pending==null)return;
            data=j.Data;
        }
        var pending=data.Pending!;
        var item=data.Entry.Item;
        var writePath=$"UserItems/{item.Id}/UserData?userId={Uri.EscapeDataString(account.User)}";
        var readPath=Server.ItemLookup(account.User,item.Id);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stopSync.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        async Task<PointOfPlay?> Request(bool post){
            lock(gate)if(offlineOnly)throw new OperationCanceledException();
            using var request=new HttpRequestMessage(post?HttpMethod.Post:HttpMethod.Get,post?writePath:readPath);
            request.Headers.TryAddWithoutValidation("Authorization",Server.Header(account.Device,account.Token));
            if(post)request.Content=JsonContent.Create(new{PlaybackPositionTicks=item.Start,Played=item.UserData!.Played,LastPlayedDate=pending.Watched});
            using var response=await client.SendAsync(request,timeout.Token);
            response.EnsureSuccessStatusCode();
            if(post)return PointOfPlay.From(item);
            // A stale single-item UserData GET after a server scan could make a newer
            // remote position look unchanged. Never upload on an ambiguous read.
            var page=await response.Content.ReadFromJsonAsync<JsonElement>(timeout.Token);
            return PointOfPlay.FromLookup(page,item.Id);
        }
        var remote=await Request(false);
        if(remote==null)return;
        var local=PointOfPlay.From(item);
        lock(gate){
            if(disposed||j.Removing||j.Data.Pending!=pending)return;
            if(remote==local||(resolve&&!useLocal&&pending.Conflict==remote)){
                SetProgress(j,remote,null);return;
            }
            if(remote!=(resolve?pending.Conflict:pending.Baseline)){
                Commit(j,j.Data with{Pending=pending with{Conflict=remote}});return;
            }
        }
        await Request(true);
        var verified=await Request(false);
        if(verified==null)return;
        lock(gate){
            if(disposed||j.Removing||j.Data.Pending is not {} current)return;
            if(verified!=local)Commit(j,j.Data with{Pending=current with{Conflict=verified}});
            else if(current==pending)SetProgress(j,local,null);
            else Commit(j,j.Data with{Pending=current with{Baseline=local,Conflict=null}});
        }
    }
}
