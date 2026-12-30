namespace Luma;

partial class MainWindow
{
    void DandanChanged(string account)=>vm.UpdateSources(account,GetDandan(account));
}

partial class LibraryViewModel
{
    public void UpdateSources(string account,DandanConfig config){
        if(Api?.Account.Key==account&&queue!=null)queue.Sources=config;
    }
}

sealed partial class DownloadQueue
{
    readonly object sourceLock=new();
    DandanConfig? sources;
    CancellationTokenSource sourceLifetime=new();
    public DandanConfig? Sources{
        set{
            CancellationTokenSource previous;
            lock(sourceLock){
                sources=value;
                previous=sourceLifetime;
                sourceLifetime=new();
            }
            previous.Cancel();
            previous.Dispose();
        }
    }

    async Task<byte[]> DownloadComments(Item item,CancellationToken token,bool refresh){
        DandanConfig? config;
        CancellationTokenSource request;
        lock(sourceLock){
            config=sources;
            request=CancellationTokenSource.CreateLinkedTokenSource(token,sourceLifetime.Token);
        }
        using(request){
            if(config==null)return await DanmakuSource.Fetch(account,item.Id,request.Token,7).ConfigureAwait(false);
            var result=await DandanResolver.Resolve(account,item,config,false,request.Token,true,refresh).ConfigureAwait(false);
            request.Token.ThrowIfCancellationRequested();
            return result?.Bytes??[];
        }
    }
}

static class DandanResolver
{
    internal sealed record Result(byte[] Bytes,string Source);
    static async Task Validate(byte[] bytes,CancellationToken ct){
        if(bytes.Length==0||await Task.Run(()=>DanmakuCue.Read(bytes,out _,ct).Length,ct)==0)
            throw new InvalidDataException("没有可用弹幕，请尝试其他剧集或来源");
    }
    // Cache failures must not prevent playback of valid network responses.
    static async Task<T?> Optional<T>(Func<Task<T?>> operation) where T:class{
        try{return await operation();}
        catch(Exception e) when(e is Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException){return null;}
    }

    public static async Task<byte[]> Fetch(string account,DandanEndpoint endpoint,DandanMatch match,
        bool related,bool refresh,CancellationToken ct,bool offline=false){
        ct.ThrowIfCancellationRequested();
        if(!refresh&&await Optional(()=>DandanStore.Read(account,endpoint.Root,match.EpisodeId,related)) is {} cached){
            try{await Validate(cached,ct);return cached;}
            catch(Exception) when(!ct.IsCancellationRequested&&!offline){}
        }
        if(offline)throw new InvalidDataException("没有可用的离线弹幕");
        var client=new DandanClient(endpoint.Root,endpoint.AppId,endpoint.Secret);
        var bytes=await client.Comments(match.EpisodeId,related,ct);
        await Validate(bytes,ct);
        ct.ThrowIfCancellationRequested();
        try{await DandanStore.Write(account,endpoint.Root,match.EpisodeId,related,bytes);}
        catch(Exception e) when(e is Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException){}
        return bytes;
    }

    public static async Task<Result?> Resolve(Account account,Item item,DandanConfig config,bool local,
        CancellationToken ct,bool download=false,bool refresh=false){
        Exception? failure=null;
        string key=account.Key;
        bool offline=local||!config.Online;
        foreach(var source in config.Sources.Where(s=>s.Enabled)){
            ct.ThrowIfCancellationRequested();
            try{
                if(source.Root==""){
                    if(local)continue;
                    var raw=await DanmakuSource.Fetch(account,item.Id,ct,download?7:12);
                    await Validate(raw,ct);
                    return new(raw,source.Name);
                }
                var match=config.Remember?await Optional(()=>DandanStore.Find(key,source.Root,item.Id)):null;
                bool remembered=match!=null;
                if(match==null){
                    if(offline)continue;
                    string query=DandanStore.Query(item);
                    if(string.IsNullOrWhiteSpace(query))continue;
                    var client=new DandanClient(source.Root,source.AppId,source.Secret);
                    var anime=DandanStore.ChooseAnime(item,await client.Search(query,ct));
                    var episode=anime==null?null:DandanStore.ChooseEpisode(item,await client.Episodes(anime.Id,ct));
                    if(anime==null||episode==null){
                        failure=new InvalidDataException("无法唯一匹配，请在弹幕面板中搜索并选集");
                        continue;
                    }
                    match=new(anime.Id,anime.Title,episode.Id,episode.Title);
                }
                var bytes=await Fetch(key,source,match,config.Related,refresh&&!offline,ct,offline);
                ct.ThrowIfCancellationRequested();
                if(!remembered&&config.Remember){
                    try{await DandanStore.Remember(key,source.Root,item.Id,match);}
                    catch(Exception e) when(e is Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException){}
                }
                return new(bytes,source.Name+" · "+match.EpisodeTitle);
            }catch(Exception error) when(!ct.IsCancellationRequested){
                if(!local&&(source.Root==""||!offline))failure=error;
            }
        }
        ct.ThrowIfCancellationRequested();
        if(failure is OperationCanceledException)throw new InvalidDataException("获取弹幕超时，请稍后重试");
        if(failure!=null)throw failure;
        return null;
    }
}
