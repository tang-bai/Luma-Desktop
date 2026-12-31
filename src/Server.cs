global using System.Text.Json;
global using System.Net.Http.Json;
global using System.Text;
using Microsoft.Data.Sqlite;
using System.Security.Cryptography;

namespace Luma;

record Account(string Root,string User,string Name,string Secret,string Device)
{
    [System.Text.Json.Serialization.JsonIgnore] public string Key => Root+"|"+User;
    [System.Text.Json.Serialization.JsonIgnore] public string Token => Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(Secret),null,DataProtectionScope.CurrentUser));
}
class Store : IDisposable
{
    public static readonly string Dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"LumaDesktop");
    readonly SqliteConnection db;
    public Store(){
        Directory.CreateDirectory(Dir);
        db=new(new SqliteConnectionStringBuilder{DataSource=Path.Combine(Dir,"profiles.db")}.ToString());
        db.Open();
        using var cmd=db.CreateCommand();
        cmd.CommandText="CREATE TABLE IF NOT EXISTS settings(k TEXT PRIMARY KEY,v TEXT)";
        cmd.ExecuteNonQuery();
    }
    public string Get(string key,string fallback=""){
        using var c=db.CreateCommand();
        c.CommandText="SELECT v FROM settings WHERE k=$k";
        c.Parameters.AddWithValue("$k",key);
        return c.ExecuteScalar() as string ?? fallback;
    }
    public void Put(string key,string value){
        using var c=db.CreateCommand();
        c.CommandText="INSERT OR REPLACE INTO settings VALUES($k,$v)";
        c.Parameters.AddWithValue("$k",key); c.Parameters.AddWithValue("$v",value);
        c.ExecuteNonQuery();
    }
    public void Dispose()=>db.Dispose();
}
record State(long PlaybackPositionTicks=0,bool IsFavorite=false,bool Played=false,DateTimeOffset? LastPlayedDate=null);
record Person(string Name,string? Role,string? Id=null,string? PrimaryImageTag=null);
record Chapter(string? Name,long StartPositionTicks,string? ImageTag);
record Item(string Id,string Name,string Type,string? Overview,int? ProductionYear,double? CommunityRating,
    long? RunTimeTicks,State? UserData,string? SeriesName,int? IndexNumber,int? ParentIndexNumber,
    string[]? BackdropImageTags,Dictionary<string,string>? ImageTags,string? ParentBackdropItemId,
    string[]? Genres,Person[]? People,string? SeriesId,string? SeasonId, Track[]? MediaStreams=null,string? OfficialRating=null,int? ChildCount=null,string? OriginalTitle=null,string? CollectionType=null, Dictionary<string,string>? ProviderIds=null,Person[]? Studios=null,Chapter[]? Chapters=null)
{
    public int? RottenTomatoesScore
    {
        get
        {
            if (ProviderIds is null) return null;
            foreach (var key in new[] { "RottenTomatoes", "rotten tomatoes", "Tomatometer" })
            {
                if (!ProviderIds.TryGetValue(key, out var raw) || string.IsNullOrWhiteSpace(raw)) continue;
                var value = raw.Trim().TrimEnd('%');
                if (int.TryParse(value, out var score) && score is >= 0 and <= 100) return score;
            }
            return null;
        }
    }
    public long Start => UserData?.PlaybackPositionTicks??0;
    public string Title => Type=="Episode"?$"{SeriesName} · S{ParentIndexNumber:00} E{IndexNumber:00}  {Name}":Name;
    public string Meta => string.Join("   ·   ",new[]{CommunityRating is >0?$"★ {CommunityRating:0.0}":null,
        ProductionYear?.ToString(),RunTimeTicks>0?$"{RunTimeTicks/600000000} 分钟":null,Genres==null?null:string.Join(" / ",Genres.Take(3))}.Where(s=>!string.IsNullOrEmpty(s)));
}
record Page(Item[] Items,int TotalRecordCount);
record Track(int Index,string Type,bool IsExternal,string? DisplayTitle,string? DeliveryUrl,string? Codec,int? Width=null,int? Height=null,string? VideoRange=null,string? VideoRangeType=null,string? Language=null,int? Channels=null,bool IsDefault=false);
record Source(string Id,string? TranscodingUrl,bool SupportsDirectPlay,Track[]? MediaStreams,long? Bitrate);
record Info(Source[] MediaSources,string? PlaySessionId);
record StreamPlan(string Url,Source Source,string? Session,string Method,bool Transcode){
    public override string ToString()=>Method;
}
record ServerDescription(string? ServerName);
class Server : IDisposable
{
    public Account Account {get;}
    readonly HttpClient http=new(){Timeout=TimeSpan.FromSeconds(25)};
    public const string HistoryQuery="IncludeItemTypes=Movie,Episode&SortBy=DatePlayed&SortOrder=Descending";
    public const string Fields="Overview,Genres,ParentId,UserData,MediaStreams,ChildCount,OriginalTitle,ProviderIds";
    public string? Name {get;private set;}
    public async Task ReadName(CancellationToken ct){
        try{Name=(await Get<ServerDescription>("System/Info/Public",ct)).ServerName;}catch(HttpRequestException){}catch(TaskCanceledException){}catch(JsonException){}
    }
    public string U=>Account.User;
    public Server(Account a){
        Account=a;
        http.BaseAddress=new(a.Root);
        http.DefaultRequestHeaders.TryAddWithoutValidation("Authorization",Header(a.Device,a.Token));
    }
    internal static readonly string AppVersion = typeof(Server).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "1.5.4";
    internal static string Header(string device,string? token)=>$"MediaBrowser Client=\"Luma Desktop\", Device=\"Windows\", DeviceId=\"{device}\", Version=\"{AppVersion}\""+(token==null?"":$", Token=\"{token}\"");
    public static async Task<Account> Login(string root,string name,string password){
        if(!Uri.TryCreate(root.Trim().TrimEnd('/')+"/",UriKind.Absolute,out var uri)||uri.Scheme is not ("http" or "https")||uri.UserInfo+uri.Query+uri.Fragment!="")
            throw new Exception("请填写完整的 http:// 或 https:// 服务器地址。");
        using var h=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false}){Timeout=TimeSpan.FromSeconds(15)};
        var device=Guid.NewGuid().ToString("N");
        h.DefaultRequestHeaders.TryAddWithoutValidation("Authorization",Header(device,null));
        using var r=await h.PostAsJsonAsync(new Uri(uri,"Users/AuthenticateByName"),new{Username=name.Trim(),Pw=password});
        r.EnsureSuccessStatusCode();
        var json=await r.Content.ReadFromJsonAsync<JsonElement>();
        var user=json.GetProperty("User");
        var secret=ProtectedData.Protect(Encoding.UTF8.GetBytes(json.GetProperty("AccessToken").GetString()!),null,DataProtectionScope.CurrentUser);
        return new(uri.AbsoluteUri,user.GetProperty("Id").GetString()!,user.GetProperty("Name").GetString()!,Convert.ToBase64String(secret),device);
    }
    public async Task<T> Get<T>(string path,CancellationToken ct=default)=>await http.GetFromJsonAsync<T>(path,ct)??throw new Exception("服务器未返回数据");
    public Task<byte[]> Danmaku(string id,CancellationToken ct)=>DanmakuSource.Fetch(Account,id,ct);
    public async Task<Item[]> List(string path,CancellationToken ct=default)=>(await Get<Page>(path,ct)).Items;
    public string Query(string q)=>$"Items?UserId={U}&Fields={Fields}&Recursive=true&{q}";
    // Jellyfin's IsPlayed flag means completed. A partial play also has a
    // LastPlayedDate, even when it is too short to qualify for Resume.
    public readonly record struct HistoryEntry(string Id,DateTimeOffset? PlayedAt);
    public async Task<HistoryEntry[]> HistoryEntries(string path,CancellationToken ct=default){
        var ids=new List<HistoryEntry>();
        bool newestFirst=path.Contains("SortBy=DatePlayed&SortOrder=Descending",StringComparison.OrdinalIgnoreCase);
        int start=0;
        while(true){
            var page=await Get<Page>($"{path}&EnableImages=false&EnableUserData=true&StartIndex={start}&Limit=500",ct);
            if(page.Items.Length==0)break;
            foreach(var item in page.Items){
                if(item.UserData?.LastPlayedDate!=null||item.Start>0||item.UserData?.Played==true)ids.Add(new(item.Id,item.UserData?.LastPlayedDate));
                else if(newestFirst)return ids.ToArray();
            }
            start+=page.Items.Length;
            if(start>=page.TotalRecordCount)break;
        }
        return ids.ToArray();
    }
    public async Task<Page> HistoryPage(HistoryEntry[] ids,int start,int limit,CancellationToken ct=default){
        var slice=ids.Skip(start).Take(limit).Select(entry=>entry.Id).ToArray();
        if(slice.Length==0)return new([],ids.Length);
        var items=await List($"Items?UserId={U}&Recursive=true&Fields=Genres,UserData,MediaStreams,ChildCount&Ids="+string.Join(',',slice),ct);
        var byId=items.ToDictionary(x=>x.Id);
        // A removed item invalidates offsets. Retry with a fresh history snapshot.
        if(slice.Any(id=>!byId.ContainsKey(id)))throw new InvalidDataException("History changed");
        return new(slice.Select(id=>byId[id]).ToArray(),ids.Length);
    }
    internal static string ItemLookup(string user,string id,string fields="UserData")=>
        $"Items?UserId={Uri.EscapeDataString(user)}&Ids={Uri.EscapeDataString(id)}&Recursive=true&EnableUserData=true&Fields={fields}";
    public async Task<Item> Detail(string id){
        // A Jellyfin library scan can leave the single-item endpoint serving pre-scan
        // progress for the rest of a playback session. An exact ID list reads the
        // persisted user state, including rewinds and the zero position after EOF.
        try{
            var page=await Get<Page>(ItemLookup(U,id,Fields+",People,Studios,ProviderIds,Chapters"));
            if(page.Items is [var item]&&string.Equals(item.Id,id,StringComparison.OrdinalIgnoreCase))return item;
        }catch(HttpRequestException e) when(e.StatusCode is System.Net.HttpStatusCode.BadRequest
            or System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.MethodNotAllowed){}
        return await Get<Item>($"Users/{U}/Items/{Uri.EscapeDataString(id)}");
    }
    public async Task Send(string path,object? data=null,bool delete=false){
        using var response=delete?await http.DeleteAsync(path):await http.PostAsync(path,data==null?null:JsonContent.Create(data));
        response.EnsureSuccessStatusCode();
    }
    public (string Path,string Hash) PictureKey(Item i,bool wide,int width,string? kind=null){
        bool bg=wide&&(i.BackdropImageTags?.Length>0||i.ParentBackdropItemId!=null);
        var id=bg&&!(i.BackdropImageTags?.Length>0)?i.ParentBackdropItemId:i.Id;
        var img=kind??(bg?"Backdrop/0":"Primary");
        var path=$"Items/{id}/Images/{img}?maxWidth={width}&quality=90&format={(img=="Logo"?"Png":"Jpg")}";
        var key=Account.Key+path+(bg?i.BackdropImageTags?.FirstOrDefault():i.ImageTags?.GetValueOrDefault(img));
        string hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        return (path,hash);
    }
    public (string Hash,Task<byte[]> Bytes) RequestPicture(Item i,bool wide,int width,CancellationToken ct,string? kind=null){
        var (path,hash)=PictureKey(i,wide,width,kind);
        return (hash,ArtCacheWorker.Load(http,path,hash,width,ct));
    }
    public Task<byte[]> Picture(Item i,bool wide,int width,CancellationToken ct,string? kind=null){
        return RequestPicture(i,wide,width,ct,kind).Bytes;
    }
    public static bool TransientPlaybackFailure(Exception error)=>error switch{
        OperationCanceledException=>true,
        HttpRequestException {StatusCode:var status} when status!=null=>
            (int)status is 408 or 429 or 500 or 502 or 503 or 504,
        HttpRequestException {HttpRequestError:HttpRequestError.ConnectionError or
            HttpRequestError.NameResolutionError or HttpRequestError.ResponseEnded}=>true,
        _=>false
    };
    public string LocalUrl(string relative,bool hls=false){
        var root=new Uri(Account.Root);
        const string invalid="服务器返回了无效的播放地址";
        if(string.IsNullOrWhiteSpace(relative)||relative.StartsWith("//",StringComparison.Ordinal)
            ||relative.Any(char.IsControl)||relative.Contains('#'))throw new Exception(invalid);
        var path=relative.Split('?',2)[0];
        foreach(var segment in path.Split('/')){
            var value=Uri.UnescapeDataString(segment);
            if(value is "." or ".."||value.IndexOfAny(['/','\\'])>=0||value.Any(char.IsControl)||
                value.Contains("%2e",StringComparison.OrdinalIgnoreCase)||value.Contains("%2f",StringComparison.OrdinalIgnoreCase)||
                value.Contains("%25",StringComparison.OrdinalIgnoreCase)||value.Contains("%5c",StringComparison.OrdinalIgnoreCase))
                throw new Exception(invalid);
        }
        // A proxy may supply a path relative to its prefix, a root-relative path
        // with the prefix already included, or an absolute same-origin URL.
        if(!path.Contains("://",StringComparison.Ordinal)){
            relative=relative.TrimStart('/');
            var prefix=root.AbsolutePath.TrimStart('/');
            if(prefix.Length>0&&relative.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))
                relative=relative[prefix.Length..];
        }
        if(!Uri.TryCreate(root,relative,out var uri)||!root.IsBaseOf(uri)||uri.UserInfo!=""||
            !uri.AbsolutePath.StartsWith(root.AbsolutePath,StringComparison.Ordinal))throw new Exception(invalid);
        // Jellyfin HLS segment requests require the server-issued query credential.
        // Keep it only in the same-origin ephemeral playback URL, never in logs.
        if(hls)return uri.AbsoluteUri;
        var parts=uri.Query.TrimStart('?').Split('&',StringSplitOptions.RemoveEmptyEntries);
        var clean=parts.Where(p=>Uri.UnescapeDataString(p.Split('=',2)[0]).ToLowerInvariant()
            is not ("api_key" or "apikey" or "access_token" or "token" or "x-emby-token" or "x-mediabrowser-token"));
        return new UriBuilder(uri){Query=string.Join("&",clean),Fragment=""}.Uri.AbsoluteUri;
    }
    public async Task StopEncoding(StreamPlan? stream){
        if(stream is not {Transcode:true,Session:string session}||string.IsNullOrWhiteSpace(session)
            ||string.IsNullOrWhiteSpace(Account.Device))return;
        try{
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(3));
            using var result=await http.DeleteAsync("Videos/ActiveEncodings?deviceId="+Uri.EscapeDataString(Account.Device)
                +"&playSessionId="+Uri.EscapeDataString(session),deadline.Token).ConfigureAwait(false);
        }catch(Exception e) when(e is HttpRequestException or OperationCanceledException or ObjectDisposedException){}
    }
    public async Task<StreamPlan> Resolve(Item i,int mbps,bool force=false,CancellationToken ct=default){
        int limit=mbps==0?1000000000:mbps*1000000;
        var profile=new{
            Name="Luma",MaxStreamingBitrate=limit,MaxStaticBitrate=limit,
            DirectPlayProfiles=new[]{new{Type="Video",Container="mkv,mp4,m4v,avi,mov,webm,ts,m2ts,flv,wmv,mpeg,mpg,ogv"}},
            TranscodingProfiles=new[]{new{Type="Video",Context="Streaming",Protocol="hls",Container="ts",VideoCodec="h264",AudioCodec="aac",MaxAudioChannels="2",BreakOnNonKeyFrames=true}},
            SubtitleProfiles=new[]{"srt","ass","ssa","vtt","subrip","pgssub"}.Select(f=>new{Format=f,Method="Embed"}).Concat(new[]{"srt","ass","ssa","vtt","subrip"}.Select(f=>new{Format=f,Method="External"}))};
        using var r=await http.PostAsJsonAsync($"Items/{i.Id}/PlaybackInfo?UserId={U}",new{UserId=U,DeviceProfile=profile,MaxStreamingBitrate=limit,EnableDirectPlay=!force,EnableDirectStream=!force,EnableTranscoding=true,AllowVideoStreamCopy=!force,AllowAudioStreamCopy=true,StartTimeTicks=0},ct);
        r.EnsureSuccessStatusCode();
        var info=await r.Content.ReadFromJsonAsync<Info>(ct);
        var s=info?.MediaSources?.FirstOrDefault()??throw new Exception("该媒体没有可用的播放源");
        bool trans=force||!s.SupportsDirectPlay||s.Bitrate>limit;
        if(trans&&s.TranscodingUrl==null&&(force||s.Bitrate>limit))throw new Exception("服务器未提供转码，请尝试原画或检查转码权限。");
        trans&=s.TranscodingUrl!=null;
        string url=trans?s.TranscodingUrl!:$"Videos/{i.Id}/stream?static=true&mediaSourceId={Uri.EscapeDataString(s.Id)}";
        return new(LocalUrl(url,trans),s with{TranscodingUrl=null},info!.PlaySessionId,trans?"Transcode":"DirectPlay",trans);
    }
    public Task Report(Item i,StreamPlan p,long ticks,bool paused,string suffix)=>Send("Sessions/Playing"+suffix,
        new{ItemId=i.Id,MediaSourceId=p.Source.Id,PlaySessionId=p.Session,PositionTicks=ticks,IsPaused=paused,CanSeek=true,PlayMethod=p.Method});
    public void Dispose()=>http.Dispose();
}








