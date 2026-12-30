using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Luma;

sealed record DandanAnime(long Id,string Title,string Type="",int? Year=null);
sealed record DandanEpisode(long Id,string Title,string Number="");

sealed class DandanClient(string root,string appId="",string secret="")
{
    const string Api="/api/v2";
    const string Official="api.dandanplay.net";
    readonly Uri endpoint=Validate(root,appId,secret);
    static readonly HttpClient client=new(new SocketsHttpHandler{
        AllowAutoRedirect=false,UseCookies=false,AutomaticDecompression=DecompressionMethods.All,
        PooledConnectionLifetime=TimeSpan.FromMinutes(5)
    });

    public static string Normalize(string root){
        var text=root.Trim();
        if(text.Length>2048||text.Any(char.IsControl)||text.IndexOfAny(['?','#','\\','@'])>=0||
           !Uri.TryCreate(text,UriKind.Absolute,out var uri)||uri.Scheme is not ("http" or "https")||
           uri.Host.Length==0||uri.UserInfo.Length!=0||!uri.IsWellFormedOriginalString()||
           text.Split('/').Select(Uri.UnescapeDataString).Any(s=>s is "." or ".."||s.IndexOfAny(['/','\\','%'])>=0||s.Any(char.IsControl)))
            throw new InvalidDataException("请输入有效的 HTTP(S) 弹幕服务地址，不含账号、查询参数或片段");
        if(IsOfficial(uri)&&uri.Scheme!="https")throw new InvalidDataException("弹弹play 官方接口需要 HTTPS");
        var value=uri.AbsoluteUri.TrimEnd('/');
        return value.EndsWith(Api,StringComparison.OrdinalIgnoreCase)?value[..^Api.Length].TrimEnd('/'):value;
    }

    static bool IsOfficial(Uri uri)=>uri.IdnHost.TrimEnd('.').Equals(Official,StringComparison.OrdinalIgnoreCase);
    static Uri Validate(string root,string id,string key){
        var uri=new Uri(Normalize(root));
        if(id.Length==0&&key.Length==0&&!IsOfficial(uri))return uri;
        if(id.Length is 0 or >256||key.Length is 0 or >1024||id.Any(c=>c<'!'||c>'~')||key.Any(c=>char.IsControl(c)||char.IsWhiteSpace(c)))
            throw new InvalidDataException("请同时填写有效的 AppId 和 AppSecret");
        if(uri.Scheme!="https"&&!uri.IsLoopback)throw new InvalidDataException("使用签名时请填写 HTTPS 地址");
        return uri;
    }

    static bool CanRedirect(Uri origin,Uri next){
        if(next.Scheme!=origin.Scheme||next.UserInfo.Length!=0||next.Fragment.Length!=0)return false;
        if(next.Authority==origin.Authority)return true;
        return IsOfficial(origin)&&next.IsDefaultPort&&next.IdnHost.EndsWith(".dandanplay.net",StringComparison.OrdinalIgnoreCase);
    }

    async Task<byte[]> Fetch(string path,string query,bool comments,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(18));
        var token=timeout.Token;
        var limit=(comments?16:4)*1024*1024;
        var url=new Uri(endpoint.AbsoluteUri.TrimEnd('/')+path+query);
        try{
            for(int hop=0;;hop++){
                using var request=new HttpRequestMessage(HttpMethod.Get,url);
                request.Headers.Accept.ParseAdd("application/json");
                request.Headers.UserAgent.ParseAdd("LumaDesktop");
                if(hop==0&&appId.Length>0){
                    // The reverse proxy prefix and query are not part of the upstream API path.
                    var stamp=DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
                    var input=Encoding.UTF8.GetBytes(appId+stamp+path+secret);
                    request.Headers.Add("X-AppId",appId);
                    request.Headers.Add("X-Timestamp",stamp);
                    request.Headers.Add("X-Signature",Convert.ToBase64String(SHA256.HashData(input)));
                    CryptographicOperations.ZeroMemory(input);
                }
                using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
                var code=(int)response.StatusCode;
                if(code is 301 or 302 or 303 or 307 or 308){
                    if(!comments||hop>=3||response.Headers.Location is not {} location||
                       !Uri.TryCreate(url,location,out var next)||!CanRedirect(endpoint,next))
                        throw new InvalidDataException("已阻止不安全或过多的弹幕服务跳转");
                    url=next;
                    continue;
                }
                if(!response.IsSuccessStatusCode)throw new InvalidDataException(code switch{
                    401 or 403=>appId.Length==0?"验证失败，请检查服务地址和用户 TOKEN":"弹弹play 验证失败，请检查 AppId、AppSecret 和系统时间",
                    429=>"弹幕请求过于频繁，请稍后重试",
                    404=>"找不到作品、剧集或接口，请检查弹幕服务地址",
                    _=>$"弹幕服务请求失败（HTTP {code}）"
                });
                if(response.Content.Headers.ContentLength>limit)throw TooLarge();
                await response.Content.LoadIntoBufferAsync(limit,token).ConfigureAwait(false);
                return await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
            }
        }catch(OperationCanceledException) when(!ct.IsCancellationRequested){
            throw new InvalidDataException("弹幕服务请求超时，请稍后重试");
        }catch(HttpRequestException e) when(e.HttpRequestError==HttpRequestError.ConfigurationLimitExceeded){
            throw TooLarge();
        }catch(HttpRequestException){
            throw new InvalidDataException("无法连接弹幕服务，请检查网络、地址或证书");
        }
        InvalidDataException TooLarge()=>new($"弹幕服务响应超过 {limit/1024/1024} MB");
    }

    static InvalidDataException BadData()=>new("弹幕服务返回了无法识别的数据，请检查接口地址");
    static JsonDocument Parse(byte[] bytes){
        JsonDocument doc;
        try{doc=JsonDocument.Parse(bytes);}
        catch(JsonException){throw BadData();}
        var data=doc.RootElement;
        if(data.ValueKind!=JsonValueKind.Object){doc.Dispose();throw BadData();}
        if((data.TryGetProperty("success",out var ok)&&ok.ValueKind==JsonValueKind.False)||
           Text(data,"errorCode") is not ("" or "0")){
            doc.Dispose();
            throw new InvalidDataException("弹幕服务返回错误，请检查请求参数和应用权限");
        }
        return doc;
    }
    static string Text(JsonElement obj,string name)=>obj.ValueKind==JsonValueKind.Object&&
        obj.TryGetProperty(name,out var v)&&v.ValueKind is JsonValueKind.String or JsonValueKind.Number?v.ToString().Trim():"";
    static long Id(JsonElement obj,string name)=>long.TryParse(Text(obj,name),out var id)?id:0;
    static JsonElement[] Rows(JsonElement obj,string name){
        if(obj.ValueKind!=JsonValueKind.Object||!obj.TryGetProperty(name,out var rows))throw BadData();
        if(rows.ValueKind==JsonValueKind.Null)return [];
        if(rows.ValueKind!=JsonValueKind.Array||rows.GetArrayLength()>20000)throw BadData();
        return rows.EnumerateArray().ToArray();
    }

    public async Task<DandanAnime[]> Search(string query,CancellationToken ct){
        query=query.Trim();
        if(query.Length is 0 or >256)throw new InvalidDataException("请输入 1 至 256 个字符的作品名称");
        using var doc=Parse(await Fetch(Api+"/search/anime","?keyword="+Uri.EscapeDataString(query),false,ct).ConfigureAwait(false));
        var result=new List<DandanAnime>();
        foreach(var row in Rows(doc.RootElement,"animes")){
            var id=Id(row,"animeId");
            var title=Text(row,"animeTitle");
            if(id<=0||title.Length==0)continue;
            var type=Text(row,"typeDescription");
            var date=Text(row,"startDate");
            if(date.Length<4)date=Text(row,"year");
            int? year=date.Length>=4&&int.TryParse(date[..4],out var y)&&y>=1000?y:null;
            result.Add(new(id,title,type.Length>0?type:Text(row,"type"),year));
        }
        return result.DistinctBy(a=>a.Id).ToArray();
    }

    public async Task<DandanEpisode[]> Episodes(long animeId,CancellationToken ct){
        if(animeId<=0)throw new InvalidDataException("无效的作品编号");
        using var doc=Parse(await Fetch(Api+"/bangumi/"+animeId,"",false,ct).ConfigureAwait(false));
        if(!doc.RootElement.TryGetProperty("bangumi",out var bangumi))throw BadData();
        var result=new List<DandanEpisode>();
        foreach(var row in Rows(bangumi,"episodes")){
            var id=Id(row,"episodeId");
            if(id<=0)continue;
            var title=Text(row,"episodeTitle");
            var number=Text(row,"episodeNumber");
            result.Add(new(id,title.Length>0?title:number.Length>0?number:$"剧集 {id}",number));
        }
        return result.DistinctBy(e=>e.Id).ToArray();
    }

    public async Task<byte[]> Comments(long episodeId,bool related,CancellationToken ct){
        if(episodeId<=0)throw new InvalidDataException("无效的剧集编号");
        var bytes=await Fetch(Api+"/comment/"+episodeId,related?"?withRelated=true":"?withRelated=false",true,ct).ConfigureAwait(false);
        using var doc=Parse(bytes);
        if(!doc.RootElement.TryGetProperty("comments",out var rows)||rows.ValueKind!=JsonValueKind.Array)throw BadData();
        return bytes;
    }
}
