using System.Net.Http.Headers;
using System.Text.Json;
using System.Text;

namespace Luma;

sealed record OfflineSubtitle(string Path,string Title,string Language,bool IsDefault);
sealed record OfflineExtras(OfflineSubtitle[] Subtitles,string? DanmakuPath,string Summary)
{
    // Preserve a selected embedded track unless an external default was explicitly marked.
    public void Attach(Mpv mpv)
    {
        var preferred=Subtitles.FirstOrDefault(x=>x.IsDefault);
        if(preferred==null&&mpv.Num("sid")<=0)preferred=Subtitles.FirstOrDefault();
        foreach(var track in Subtitles)
            mpv.Cmd("sub-add",track.Path,track==preferred?"select":"auto",track.Title,track.Language);
    }
}

sealed partial class DownloadQueue
{
    const int ExtraTrackLimit=16;
    const int SubtitleLimit=8*1024*1024;
    const int DanmakuLimit=DanmakuSource.Limit;
    sealed record SavedTrack(int Index,string Format,string Title,string Language,bool IsDefault);
    sealed record ExtraManifest(SavedTrack[] Tracks,int Requested,bool Unknown,string? Danmaku,int Comments,bool DanmakuFailed);
    static string? SubtitleFormat(string? codec)=>codec?.ToLowerInvariant() switch {
        "ass"=>"ass","ssa"=>"ssa","vtt" or "webvtt"=>"vtt","srt" or "subrip" or "text"=>"srt",_=>null
    };
    static string TrackFile(string dir,int index,string format)=>Path.Combine(dir,$"track-{index}.{format}");
    static string CleanLabel(string? label,string fallback,int max){
        if(string.IsNullOrWhiteSpace(label)||label.Contains("://")||label.Contains("token=",StringComparison.OrdinalIgnoreCase)
            ||label.Contains("api_key=",StringComparison.OrdinalIgnoreCase)||label.Length>max)return fallback;
        return string.Concat(label.Where(c=>!char.IsControl(c))).Trim();
    }

    // Derive all file names locally. Never interpret a server or manifest field as a path or a URL.
    public OfflineExtras Extras(string id){
        var dir=Stem(id)+".extras";
        try{
            if(Directory.Exists(dir)&&(File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0)
                return new([],null,"附件目录无效");
            var file=new FileInfo(Path.Combine(dir,"index"));
            if(!file.Exists||file.Length>128*1024||file.Attributes.HasFlag(FileAttributes.ReparsePoint))return new([],null,"未缓存附件");
            var saved=JsonSerializer.Deserialize<ExtraManifest>(File.ReadAllBytes(file.FullName));
            if(saved?.Tracks==null||saved.Tracks.Length>ExtraTrackLimit)return new([],null,"附件信息无效");
            List<OfflineSubtitle> tracks=[];
            foreach(var t in saved.Tracks){
                if(t==null||t.Index<0||SubtitleFormat(t.Format) is not string format)continue;
                var path=TrackFile(dir,t.Index,format);
                if(new FileInfo(path) is not {Exists:true,Length:>0 and <=SubtitleLimit}||
                    File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))continue;
                tracks.Add(new(path,CleanLabel(t.Title,"外挂字幕",120),CleanLabel(t.Language,"und",16),t.IsDefault));
            }
            string? comments=null;
            if(saved.Danmaku is "xml" or "json"){
                var path=Path.Combine(dir,"danmaku."+saved.Danmaku);
                if(new FileInfo(path) is {Exists:true,Length:>0 and <=DanmakuLimit}&&
                    !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))comments=path;
            }
            var captions=saved.Unknown?"字幕未获取":saved.Requested==0?"无外挂字幕":
                saved.Requested==tracks.Count?$"外挂字幕 {tracks.Count} 轨":$"外挂字幕 {tracks.Count}/{saved.Requested} 轨";
            var danmaku=comments!=null?$"弹幕 {saved.Comments:N0} 条":
                saved.DanmakuFailed||saved.Danmaku!=null?"弹幕未获取":"无弹幕";
            return new(tracks.ToArray(),comments,captions+"  ·  "+danmaku);
        }catch(Exception ex) when(ex is IOException or JsonException or UnauthorizedAccessException){
            return new([],null,"附件暂不可用");
        }
    }

    static void DeleteExtras(string stem){
        var dir=stem+".extras";
        if(!Directory.Exists(dir))return;
        if((File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0)throw new IOException("离线附件目录无效");
        foreach(var file in Directory.EnumerateFiles(dir)){
            var name=Path.GetFileName(file);
            if(name is "index" or "index.tmp" or "danmaku.xml" or "danmaku.json" or "danmaku.xml.tmp" or "danmaku.json.tmp"
                ||name.StartsWith("track-",StringComparison.Ordinal)&&int.TryParse(name.Split('.')[0].AsSpan(6),out _))
                File.Delete(file);
        }
        if(!Directory.EnumerateFileSystemEntries(dir).Any())Directory.Delete(dir);
    }

    async Task<byte[]> ExtraBytes(string relative,int limit,CancellationToken ct){
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(7));
        using var request=new HttpRequestMessage(HttpMethod.Get,relative);
        request.Headers.Authorization=new AuthenticationHeaderValue("MediaBrowser",
            $"Client=\"Luma Desktop\", Device=\"Windows\", DeviceId=\"{account.Device}\", Version=\"{Server.AppVersion}\", Token=\"{account.Token}\"");
        using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,timeout.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if(response.Content.Headers.ContentType?.MediaType=="text/html")throw new InvalidDataException();
        await response.Content.LoadIntoBufferAsync(limit,timeout.Token).ConfigureAwait(false);
        return await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false);
    }
    static async Task WriteExtra(string file,byte[] bytes,CancellationToken ct){
        var temp=file+".tmp";
        File.Delete(temp);
        await using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None,81920,true))
            await output.WriteAsync(bytes,ct).ConfigureAwait(false);
        File.Move(temp,file,true);
    }

    // Extras have a bounded time and disk budget. A missing plugin, an unsupported
    // subtitle format or a timeout must not turn a complete video into a failed download.
    async Task DownloadExtras(Item item,string stem,CancellationToken ct,bool refresh=false){
        if(!Valid(item)||stem!=Stem(item.Id))return;
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(18));
        var token=deadline.Token;
        string dir=stem+".extras";
        try{
            Directory.CreateDirectory(dir);
            if(File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint))return;
            var index=new FileInfo(Path.Combine(dir,"index"));
            ExtraManifest? existing=null;
            if(index.Exists&&index.Length<128*1024&&!index.Attributes.HasFlag(FileAttributes.ReparsePoint)){
                try{existing=JsonSerializer.Deserialize<ExtraManifest>(File.ReadAllBytes(index.FullName));}
                catch(JsonException){}
            }
            var streams=item.MediaStreams;
            if(streams==null||refresh){
                try{
                    var bytes=await ExtraBytes($"Users/{Uri.EscapeDataString(account.User)}/Items/{item.Id}",2*1024*1024,token).ConfigureAwait(false);
                    streams=JsonSerializer.Deserialize<Item>(bytes,JsonSerializerOptions.Web)?.MediaStreams;
                }catch(Exception) when(!ct.IsCancellationRequested){}
            }
            var requested=(streams??[]).Where(t=>t.IsExternal&&t.Type=="Subtitle"&&t.Index>=0)
                .OrderByDescending(t=>t.IsDefault).DistinctBy(t=>t.Index).ToArray();
            List<SavedTrack> tracks=[];
            int budget=32*1024*1024;
            foreach(var track in requested.Where(t=>SubtitleFormat(t.Codec)!=null).Take(ExtraTrackLimit)){
                if(token.IsCancellationRequested||budget<=0)break;
                var format=SubtitleFormat(track.Codec)!;
                try{
                    // The download route returns the primary media source. Ignore any
                    // signed DeliveryUrl and use the local Jellyfin subtitle route only.
                    var raw=await ExtraBytes($"Videos/{item.Id}/{item.Id}/Subtitles/{track.Index}/Stream.{format}",
                        Math.Min(SubtitleLimit,budget),token).ConfigureAwait(false);
                    budget-=raw.Length;
                    var text=Encoding.UTF8.GetString(raw);
                    if(format is "ass" or "ssa"?!text.Contains("Dialogue:",StringComparison.OrdinalIgnoreCase):!text.Contains("-->"))continue;
                    await WriteExtra(TrackFile(dir,track.Index,format),raw,token).ConfigureAwait(false);
                    tracks.Add(new(track.Index,format,CleanLabel(track.DisplayTitle,$"外挂字幕 {track.Index}",120),
                        CleanLabel(track.Language,"und",16),track.IsDefault));
                }catch(Exception) when(!ct.IsCancellationRequested){}
            }
            int count=0;
            string? type=null;
            bool unavailable=false;
            try{
                var raw=await DownloadComments(item,token,refresh).ConfigureAwait(false);
                if(raw.Length>0){
                    count=DanmakuCue.Read(raw,out var xml,token).Length;
                    string ext=xml?"xml":"json";
                    await WriteExtra(Path.Combine(dir,"danmaku."+ext),raw,token).ConfigureAwait(false);
                    type=ext;
                }
            }catch(HttpRequestException ex) when(ex.StatusCode==System.Net.HttpStatusCode.NotFound){unavailable=true;}
            catch(Exception) when(!ct.IsCancellationRequested){unavailable=true;}
            if(existing?.Tracks!=null){
                foreach(var old in existing.Tracks.Take(ExtraTrackLimit)){
                    if(old==null||old.Index<0||tracks.Count>=ExtraTrackLimit||tracks.Any(t=>t.Index==old.Index))continue;
                    if(SubtitleFormat(old.Format) is string format&&File.Exists(TrackFile(dir,old.Index,format)))tracks.Add(old);
                }
                if(type==null&&existing.Danmaku is "xml" or "json"){
                    type=existing.Danmaku;count=existing.Comments;
                }
            }
            var manifest=new ExtraManifest(tracks.ToArray(),Math.Max(tracks.Count,requested.Length),streams==null&&tracks.Count==0,type,count,unavailable);
            await WriteExtra(Path.Combine(dir,"index"),JsonSerializer.SerializeToUtf8Bytes(manifest),ct).ConfigureAwait(false);
        }catch(Exception){ct.ThrowIfCancellationRequested();}
        ct.ThrowIfCancellationRequested();
    }
}
