using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Luma;

record ScoreOptions(string Anime="bgm,mal,rt,pop,imdb,local",string Film="rt,pop,imdb,local,bgm,mal",
    int Count=2,string Secret=""){
    public string Key(){
        if(Secret=="")return "";
        try{return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(Secret),null,DataProtectionScope.CurrentUser));}
        catch(Exception e) when(e is FormatException or CryptographicException){return "";}
    }
    public static string Protect(string key)=>key==""?"":Convert.ToBase64String(
        ProtectedData.Protect(Encoding.UTF8.GetBytes(key),null,DataProtectionScope.CurrentUser));
}

record MediaScore(string Source,double Value,string Via="",string? Alias=null,string? Original=null){
    public string Number=>Source is "rt" or "pop"?$"{Value:0}%":Value.ToString("0.0",CultureInfo.InvariantCulture);
    public string Label=>Source switch{"bgm"=>"BGM","mal"=>"MAL","imdb"=>"IMDb","pop"=>"🍿","rt"=>"🍅",_=>"★"};
}

static class RatingLookup
{
    static readonly HttpClient http=new(new HttpClientHandler{AllowAutoRedirect=false}){
        Timeout=TimeSpan.FromSeconds(12),MaxResponseContentBufferSize=2000000};
    static RatingLookup()=>http.DefaultRequestHeaders.UserAgent.ParseAdd($"LumaDesktop/{Server.AppVersion} (Windows; personal Jellyfin client)");
    public static bool Anime(Item item)=>item.Genres?.Any(g=>g is "动画" or "动画片" or "動漫" or "动漫" or "動畫" ||
        g.Equals("Animation",StringComparison.OrdinalIgnoreCase)||g.Equals("Anime",StringComparison.OrdinalIgnoreCase))==true
        || Id(item,"Bangumi","Bgm","MyAnimeList","Mal")!=null;
    public static string? Id(Item item,params string[] keys)=>item.ProviderIds?.FirstOrDefault(
        p=>keys.Contains(p.Key,StringComparer.OrdinalIgnoreCase)&&Regex.IsMatch(p.Value??"","^(tt)?[0-9]+$")).Value;
    static string Norm(string s)=>string.Concat(s.Normalize(NormalizationForm.FormKC).Where(char.IsLetterOrDigit)).ToUpperInvariant();
    static string Text(JsonNode? node)=>node?.ToString()??"";
    static double Number(JsonNode? node)=>double.TryParse(Text(node),NumberStyles.Float,CultureInfo.InvariantCulture,out var n)?n:-1;

    public static MediaScore? Match(Item item,JsonArray rows,bool mal,string[] aliases,bool byId=false){
        var names=aliases.Select(Norm).Where(s=>s.Length>0).ToHashSet();
        MediaScore? found=null;
        foreach(var row in rows.OfType<JsonObject>()){
            var kind=Text(row[mal?"type":"platform"]);
            if((item.Type=="Movie")!=(kind is "Movie" or "剧场版" or "劇場版"))continue;
            var date=Text(mal?row["aired"]?["from"]:row["date"]);
            if(!byId && (item.ProductionYear==null||!date.StartsWith($"{item.ProductionYear}-",StringComparison.Ordinal)))continue;
            var cn=Text(row["name_cn"]);
            var original=Text(row[mal?"title_japanese":"name"]);
            var candidates=new List<string>{cn,original,Text(row["title"]),Text(row["title_english"])};
            if(row["titles"] is JsonArray titles)candidates.AddRange(titles.Select(t=>Text(t?["title"])));
            if(!byId&&!candidates.Any(x=>names.Contains(Norm(x))))continue;
            var value=Number(mal?row["score"]:row["rating"]?["score"]);
            if(value is not (>0 and <=10))continue;
            if(found!=null)return null;
            found=new(mal?"mal":"bgm",value,mal?"Jikan":"Bangumi",cn,original);
        }
        return found;
    }
    public static MediaScore[] ParseList(JsonNode root){
        if(root["ratings"] is not JsonArray ratings)throw new JsonException();
        var result=new List<MediaScore>();
        foreach(var r in ratings.OfType<JsonObject>()){
            var source=Text(r["source"]) switch{
                "tomatoes" or "rtomatoes"=>"rt","popcorn" or "tomatoesaudience" or "rtaudience"=>"pop",
                "imdb"=>"imdb","myanimelist"=>"mal",_=>null};
            if(source==null)continue;
            var n=Number(r["value"]);
            if(n<0)n=Number(r["score"])/(source is "rt" or "pop"?1:10);
            if(source is "rt" or "pop"? n is >=0 and <=100:n is >0 and <=10)
                result.Add(new(source,n,"MDBList"));
        }
        return result.ToArray();
    }
    static async Task<JsonNode> Request(string url,CancellationToken token,object? body=null){
        using var response=body==null?await http.GetAsync(url,token):await http.PostAsJsonAsync(url,body,token);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonNode>(token)??throw new JsonException();
    }
    public static async Task<MediaScore[]> Query(Item item,string service,string key,string? alias,CancellationToken token){
        if(service=="mdb"){
            var imdb=Id(item,"Imdb");
            var provider=imdb?.StartsWith("tt")==true?"imdb":"tmdb";
            var id=provider=="imdb"?imdb:Id(item,"Tmdb");
            if(id==null)return [];
            var kind=item.Type=="Movie"?"movie":"show";
            return ParseList(await Request($"https://api.mdblist.com/{provider}/{kind}/{id}/?apikey={Uri.EscapeDataString(key)}",token));
        }
        bool mal=service=="mal";
        var direct=mal?Id(item,"Mal","MyAnimeList"):Id(item,"Bangumi","Bgm");
        string[] names=[item.Name,item.OriginalTitle??"",alias??""];
        if(direct==null&&item.ProductionYear==null)return [];
        var searches=mal?names.Reverse():names;
        foreach(var name in searches.Where(n=>!string.IsNullOrWhiteSpace(n)).Distinct().Take(direct==null?2:1)){
            JsonArray rows;
            if(direct!=null){
                var one=await Request(mal?$"https://api.jikan.moe/v4/anime/{direct}":$"https://api.bgm.tv/v0/subjects/{direct}",token);
                rows=new JsonArray(mal?one["data"]?.DeepClone():one);
            }else{
                var root=mal?await Request($"https://api.jikan.moe/v4/anime?q={Uri.EscapeDataString(name)}&limit=12",token)
                    :await Request("https://api.bgm.tv/v0/search/subjects?limit=12",token,new{keyword=name,filter=new{type=new[]{2}}});
                rows=root["data"] as JsonArray??throw new JsonException();
            }
            if(Match(item,rows,mal,names,direct!=null) is {} score)return [score];
            await Task.Delay(mal?1150:400,token);
        }
        return [];
    }
}

// All cache access and completion callbacks run on the window's dispatcher.
sealed class RatingCache(Store db,ScoreOptions options){
    record Entry(DateTimeOffset Until,MediaScore[] Scores);
    readonly Dictionary<string,Task<MediaScore[]>> pending=new();
    readonly Dictionary<string,DateTimeOffset> blocked=new();
    readonly Dictionary<string,SemaphoreSlim> gates=new(){{"mal",new(1)},{"bgm",new(3)},{"mdb",new(1)}};
    readonly string key=options.Key();
    public ScoreOptions Options=>options;
    // A detached card stops waiting. Once a request starts, the page owns it.
    public async Task Load(Item item,Action<MediaScore[]> update,CancellationToken ct,
        CancellationToken? pageToken=null,bool preload=false){
        if(item.Type is not ("Series" or "Movie"))return;
        bool anime=RatingLookup.Anime(item);
        var order=(anime&&item.Type=="Series"?options.Anime:options.Film).Split(',');
        async Task<MediaScore[]> Fetch(string service,string? alias=null){
            if(ct.IsCancellationRequested)return [];
            var signature=JsonSerializer.Serialize(new{service,item.Type,item.Name,item.OriginalTitle,item.ProductionYear,item.ProviderIds,alias});
            var id="rating-v1:"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(signature)));
            Entry? old=null;
            try{old=JsonSerializer.Deserialize<Entry>(db.Get(id,"null"));}catch(JsonException){}
            if(old?.Scores.Length>0)update(old.Scores);
            if(old?.Until>DateTimeOffset.UtcNow)return old.Scores;
            if(!pending.TryGetValue(id,out var work)){
                pending[id]=work=Refresh(service,id,alias,old);
            }
            try{
                var scores=await work.WaitAsync(ct);
                if(!ct.IsCancellationRequested&&scores.Length>0)update(scores);
                return scores;
            }catch(OperationCanceledException) when(!ct.IsCancellationRequested){
                // A recycled card owned the previous request. Retry for the live card.
                return await Fetch(service,alias);
            }catch(OperationCanceledException){return [];}
        }
        async Task<MediaScore[]> Refresh(string service,string id,string? alias,Entry? old){
            var lifetime=pageToken??ct;
            await Task.Yield();
            var gate=gates[service];
            try{
                await gate.WaitAsync(ct);
                try{
                    if(blocked.GetValueOrDefault(service)>DateTimeOffset.UtcNow)return old?.Scores??[];
                    var scores=await RatingLookup.Query(item,service,key,alias,lifetime);
                    lifetime.ThrowIfCancellationRequested();
                    db.Put(id,JsonSerializer.Serialize(new Entry(DateTimeOffset.UtcNow.AddDays(scores.Length>0?7:2),scores)));
                    db.Put("rating-status:"+service,$"{DateTime.Now:MM-dd HH:mm} "+(scores.Length>0?"已获取评分":"未匹配到评分"));
                    return scores;
                }catch(Exception ex) when(ex is HttpRequestException or JsonException or InvalidOperationException or TaskCanceledException){
                    lifetime.ThrowIfCancellationRequested();
                    if(!lifetime.IsCancellationRequested){
                        var status=(ex as HttpRequestException)?.StatusCode;
                        var reason=status switch{
                            System.Net.HttpStatusCode.Unauthorized=>"请检查密钥",
                            System.Net.HttpStatusCode.TooManyRequests=>"请求频繁，稍后再试",
                            _=>ex is TaskCanceledException?"连接超时":status?.ToString()??"查询失败"};
                        db.Put("rating-status:"+service,$"{DateTime.Now:MM-dd HH:mm} {reason}");
                        if(status is System.Net.HttpStatusCode.TooManyRequests or System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden || service=="mal"&&ex is TaskCanceledException)
                            blocked[service]=DateTimeOffset.UtcNow.AddMinutes(2);
                    }
                    return old?.Scores??[];
                }finally{
                    // Complete subscribers immediately, while pacing the next request.
                    if(!lifetime.IsCancellationRequested&&blocked.GetValueOrDefault(service)<=DateTimeOffset.UtcNow)
                        _=ReleaseLater(gate,service switch{"mal"=>1150,"bgm"=>1000,_=>350});
                    else gate.Release();
                }
            }finally{pending.Remove(id);}
        }
        async Task Animation(){
            if(!anime)return;
            var bgm=order.Contains("bgm")?await Fetch("bgm"):[];
            if(!preload&&order.Contains("mal"))await Fetch("mal",bgm.FirstOrDefault()?.Original);
        }
        var list=!preload&&key!=""&&order.Any(s=>s is "rt" or "pop" or "imdb" or "mal")&&RatingLookup.Id(item,"Imdb","Tmdb")!=null
            ?Fetch("mdb"):Task.FromResult(Array.Empty<MediaScore>());
        await Task.WhenAll(Animation(),list);
    }
    static async Task ReleaseLater(SemaphoreSlim gate,int milliseconds){
        await Task.Delay(milliseconds);
        gate.Release();
    }

    // Two background workers leave the third Bangumi slot for visible posters.
    // Keep only a lightweight page in memory and never spend MDBList quota here.
    public async Task Preload(Server api,string parent,CancellationToken ct){
        if(!Options.Anime.Split(',').Contains("bgm"))return;
        var path=$"Items?UserId={api.U}&ParentId={Uri.EscapeDataString(parent)}&Recursive=true"+
            "&IncludeItemTypes=Series&Fields=Genres,OriginalTitle,ProviderIds&EnableImages=false"+
            "&EnableUserData=false&SortBy=SortName&SortOrder=Ascending&Limit=100";
        try{
            await Task.Delay(650,ct);
            int start=0;
            while(!ct.IsCancellationRequested){
                var batch=await api.Get<Page>($"{path}&StartIndex={start}",ct);
                if(batch.Items.Length==0)return;
                int next=0;
                async Task Worker(){
                    while(next<batch.Items.Length){
                        ct.ThrowIfCancellationRequested();
                        if(blocked.TryGetValue("bgm",out var until)&&until>DateTimeOffset.UtcNow){
                            var wait=until-DateTimeOffset.UtcNow;
                            if(wait>TimeSpan.Zero)await Task.Delay(wait,ct);
                            continue;
                        }
                        var item=batch.Items[next++];
                        await Load(item,static _=>{},ct,preload:true);
                        if(next%10==0)await Task.Yield();
                    }
                }
                await Task.WhenAll(Worker(),Worker());
                start+=batch.Items.Length;
                if(start>=batch.TotalRecordCount)return;
            }
        }catch(OperationCanceledException){}
        catch(Exception e) when(e is HttpRequestException or JsonException or IOException){
            if(!ct.IsCancellationRequested)db.Put("rating-status:bgm","预加载中断，浏览时继续查询");
        }
    }
}
