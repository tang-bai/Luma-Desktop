using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace Luma;

enum DownloadState { Queued, Downloading, Paused, Failed, Completed }
sealed record DownloadEntry(Item Item,DownloadState State,long Bytes,long Total,string? Error);

// Every operation uses an account-scoped directory. No server path, title, or Content-Disposition
// filename is used as a local path. Only the official permission-checked download route is used.
sealed partial class DownloadQueue : IDisposable
{
    sealed record Metadata(DownloadEntry Entry,string? Tag,DateTimeOffset? Modified,Pending? Pending=null);
    sealed class Job(string stem,Metadata data)
    {
        public readonly string Stem=stem;
        public string Partial=>Stem+".part";
        public string Final=>Stem+".media";
        public Metadata Data=data;
        public DownloadEntry Entry { get=>Data.Entry; set=>Data=Data with {Entry=value}; }
        public CancellationTokenSource? Cancel;
        public Task? Task;
        public bool Removing;
        public void Persist(){
            var temporary=Stem+".tmp";
            File.WriteAllBytes(temporary,JsonSerializer.SerializeToUtf8Bytes(Data));
            File.Move(temporary,Stem+".json",true);
        }
    }
    readonly object gate=new();
    readonly Dictionary<string,Job> jobs=new(StringComparer.OrdinalIgnoreCase);
    readonly HttpClient client=new(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false}){Timeout=Timeout.InfiniteTimeSpan};
    readonly Account account;
    readonly string directory;
    readonly FileStream lease;
    bool disposed;
    static string Hash(string key)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
    public static string DirectoryFor(Account account)=>Path.Combine(Store.Dir,"offline",Hash(account.Key));
    string Stem(string id)=>Path.Combine(directory,Hash(id.ToLowerInvariant()));
    static bool Valid(Item item)=>item.Type is "Movie" or "Episode" or "Video" && Guid.TryParse(item.Id,out _);

    public DownloadQueue(Account account,string? workingDirectory=null){
        this.account=account;
        directory=workingDirectory==null?DirectoryFor(account):Path.Combine(workingDirectory,Hash(account.Key));
        Directory.CreateDirectory(directory);
        lease=new FileStream(Path.Combine(directory,"queue.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        try{
            client.BaseAddress=new Uri(account.Root);
            foreach(var path in Directory.EnumerateFiles(directory,"*.json").OrderBy(File.GetCreationTimeUtc)){
                try{
                    var data=JsonSerializer.Deserialize<Metadata>(File.ReadAllBytes(path));
                    if(data?.Entry?.Item is not Item item||!Valid(item)||path!=Stem(item.Id)+".json")continue;
                    var job=new Job(Stem(item.Id),data);
                    var final=new FileInfo(job.Final);
                    var part=new FileInfo(job.Partial);
                    var e=job.Entry;
                    if(final.Exists&&final.Length>0&&final.Length==e.Total)
                        job.Entry=e with{State=DownloadState.Completed,Bytes=final.Length,Error=null};
                    else if(e.State==DownloadState.Completed)
                        job.Entry=e with{State=DownloadState.Failed,Bytes=0,Error="离线文件缺失或长度异常，请重试"};
                    else
                        job.Entry=e with{State=e.State==DownloadState.Failed?DownloadState.Failed:DownloadState.Paused,Bytes=part.Exists?part.Length:0};
                    jobs[item.Id]=job;
                }catch(Exception ex) when(ex is IOException or JsonException or UnauthorizedAccessException){
                    // A broken manifest must not prevent other downloads from being opened offline.
                }
            }
        }catch{lease.Dispose();client.Dispose();throw;}
    }
    public DownloadEntry[] Snapshot(){lock(gate)return jobs.Values.Select(j=>j.Entry).ToArray();}
    public DownloadEntry? Find(string id){lock(gate)return jobs.GetValueOrDefault(id)?.Entry;}
    public string? LocalPath(string id){
        lock(gate){
            if(!jobs.TryGetValue(id,out var j)||j.Removing||j.Entry.State!=DownloadState.Completed)return null;
            var file=new FileInfo(j.Final);
            if(file.Exists&&file.Length==j.Entry.Total)return j.Final;
            j.Entry=j.Entry with{State=DownloadState.Failed,Bytes=0,Error="离线文件已丢失，请重试"};
            return null;
        }
    }
    public bool Enqueue(Item item){
        lock(gate){
            ObjectDisposedException.ThrowIf(disposed,this);
            if(blocked!=null)throw new Exception(blocked);
            if(!Valid(item))throw new Exception("请选择单部影片或单集下载");
            if(jobs.ContainsKey(item.Id))return false;
            // Some server versions include signed URLs in track metadata.
            var copy=item with{MediaStreams=item.MediaStreams?.Select(t=>t with{DeliveryUrl=null}).ToArray()};
            var job=new Job(Stem(item.Id),new(new(copy,DownloadState.Queued,0,0,null),null,null));
            job.Persist();jobs.Add(item.Id,job);
            Pump();
            return true;
        }
    }
    public void Pause(string id){
        lock(gate){
            if(disposed||!jobs.TryGetValue(id,out var j)||j.Removing||
                j.Entry.State is not (DownloadState.Downloading or DownloadState.Queued))return;
            j.Entry=j.Entry with{State=DownloadState.Paused,Error=null};
            j.Cancel?.Cancel();
        }
    }
    public void Resume(string id){
        lock(gate){
            if(disposed||blocked!=null||!jobs.TryGetValue(id,out var j)||j.Removing||
                j.Entry.State is not (DownloadState.Paused or DownloadState.Failed))return;
            j.Entry=j.Entry with{State=DownloadState.Queued,Error=null};
            Pump();
        }
    }
    public async Task RemoveAsync(string id){
        Job j;Task? transfer;
        lock(gate){
            if(disposed||!jobs.TryGetValue(id,out var job)||job.Removing)return;
            j=job;j.Removing=true;j.Cancel?.Cancel();transfer=j.Task;
        }
        if(transfer!=null)await transfer.ConfigureAwait(false);
        lock(gate){
            if(disposed)return;
            try{
                DeleteExtras(j.Stem);
                File.Delete(j.Partial);File.Delete(j.Final);
                File.Delete(j.Stem+".tmp");File.Delete(j.Stem+".json");
                jobs.Remove(id);
            }catch{
                j.Removing=false;
                if(j.Entry.State!=DownloadState.Completed)
                    j.Entry=j.Entry with{State=DownloadState.Failed,Error="文件被占用，关闭播放器后重试"};
                throw;
            }
        }
    }
    // Called under gate. A quick pause/resume leaves the replacement queued until
    // the old task closes its stream, so two writers never share a partial file.
    void Pump(){
        if(disposed||blocked!=null)return;
        var slots=2-jobs.Values.Count(j=>j.Task!=null);
        foreach(var job in jobs.Values){
            if(slots<=0)return;
            if(job.Removing||job.Task!=null||job.Entry.State!=DownloadState.Queued)continue;
            var cts=new CancellationTokenSource();
            job.Cancel=cts;
            job.Entry=job.Entry with{State=DownloadState.Downloading,Error=null};
            job.Task=Task.Run(()=>Run(job,cts.Token));
            slots--;
        }
    }
    long attachmentChanges;
    public long AttachmentChanges=>Interlocked.Read(ref attachmentChanges);
    public bool FetchingExtras(string id){
        lock(gate)return jobs.TryGetValue(id,out var job)&&job.Entry.State==DownloadState.Completed&&job.Task!=null;
    }
    public bool RefreshExtras(string id){
        lock(gate){
            if(disposed||blocked!=null||!jobs.TryGetValue(id,out var job)||job.Removing||job.Task!=null||
                job.Entry.State!=DownloadState.Completed||jobs.Values.Count(j=>j.Task!=null)>=2)return false;
            var cts=new CancellationTokenSource();
            job.Cancel=cts;
            job.Task=Task.Run(()=>Run(job,cts.Token,true));
            Interlocked.Increment(ref attachmentChanges);
            return true;
        }
    }
    async Task Run(Job job,CancellationToken ct,bool attachmentsOnly=false){
        string? message=null;
        try{
            if(!attachmentsOnly){
                await Transfer(job,ct).ConfigureAwait(false);
                lock(gate){
                    ct.ThrowIfCancellationRequested();
                    File.Move(job.Partial,job.Final,true);
                    job.Entry=job.Entry with{State=DownloadState.Completed,Error=null};
                    job.Persist();
                }
            }
            // The video is durable before optional requests. A failed plugin or interrupted
            // companion transfer can be retried without repeating the original download.
            await DownloadExtras(job.Entry.Item,job.Stem,ct,attachmentsOnly).ConfigureAwait(false);
        }catch(OperationCanceledException) when(ct.IsCancellationRequested){}
        catch(HttpRequestException ex){
            message=ex.StatusCode switch{
                HttpStatusCode.Unauthorized=>"登录已过期，请重新登录",
                HttpStatusCode.Forbidden=>"此账户无下载权限",
                HttpStatusCode.NotFound=>"找不到原始文件",
                null=>"网络中断，请检查连接后继续",
                _=>$"下载请求失败（HTTP {(int)ex.StatusCode}）"
            };
        }
        catch(OperationCanceledException){message="下载超时，请重试";}
        catch(CryptographicException){message="登录凭据不可用，请重新登录";}
        catch(InvalidDataException){message="服务器未返回有效的原始文件，请重试";}
        catch(UnauthorizedAccessException){message="无法写入下载目录";}
        catch(IOException){message="文件读写失败，请检查网络和剩余空间";}
        catch(Exception){message="下载失败，请重试";}
        finally{
            lock(gate){
                if(!ct.IsCancellationRequested&&message!=null&&job.Entry.State!=DownloadState.Completed)
                    job.Entry=job.Entry with{State=DownloadState.Failed,Error=message};
                job.Task=null;job.Cancel!.Dispose();job.Cancel=null;
                if(job.Entry.State==DownloadState.Completed)Interlocked.Increment(ref attachmentChanges);
                Pump();
            }
        }
    }
    async Task Transfer(Job job,CancellationToken ct){
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        var partial=new FileInfo(job.Partial);
        Metadata data;
        lock(gate)data=job.Data;
        var offset=partial.Exists?partial.Length:0;
        if((data.Tag==null&&data.Modified==null)||offset>=data.Entry.Total)offset=0;
        for(int attempt=0;attempt<2;attempt++){
            timeout.CancelAfter(TimeSpan.FromSeconds(35));
            using var request=new HttpRequestMessage(HttpMethod.Get,$"Items/{Uri.EscapeDataString(data.Entry.Item.Id)}/Download");
            request.Headers.Authorization=new AuthenticationHeaderValue("MediaBrowser",
                $"Client=\"Luma Desktop\", Device=\"Windows\", DeviceId=\"{account.Device}\", Version=\"{Server.AppVersion}\", Token=\"{account.Token}\"");
            if(offset>0){
                request.Headers.Range=new RangeHeaderValue(offset,null);
                request.Headers.IfRange=data.Tag!=null?new RangeConditionHeaderValue(data.Tag):new RangeConditionHeaderValue(data.Modified!.Value);
            }
            using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,timeout.Token).ConfigureAwait(false);
            var headers=response.Content.Headers;
            var tag=response.Headers.ETag is {IsWeak:false} etag?etag.Tag:null;
            var modified=headers.LastModified;
            var range=headers.ContentRange;
            long total;
            if(response.StatusCode==HttpStatusCode.OK){
                // If-Range mismatch or no byte-range support: replace, never append.
                offset=0;total=headers.ContentLength??0;
            }else if(offset>0&&(response.StatusCode is HttpStatusCode.PartialContent or HttpStatusCode.RequestedRangeNotSatisfiable)){
                total=data.Entry.Total;
                if(response.StatusCode!=HttpStatusCode.PartialContent||range?.Unit!="bytes"||range.From!=offset||
                    range.To!=total-1||range.Length!=total||(data.Tag!=null?tag!=data.Tag:modified!=data.Modified)){
                    offset=0;continue;
                }
            }else{
                response.EnsureSuccessStatusCode();
                throw new InvalidDataException();
            }
            string? mime=headers.ContentType?.MediaType;
            if(mime?.StartsWith("text/",StringComparison.OrdinalIgnoreCase)==true||
                mime is "application/json" or "application/xml" or "application/vnd.apple.mpegurl"||headers.ContentEncoding.Count!=0)
                throw new InvalidDataException();
            await using var input=await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            await using var output=new FileStream(job.Partial,offset==0?FileMode.Create:FileMode.Append,
                FileAccess.Write,FileShare.Read,131072,FileOptions.Asynchronous|FileOptions.SequentialScan);
            if(output.Position!=offset)throw new InvalidDataException();
            lock(gate){
                ct.ThrowIfCancellationRequested();
                job.Data=new(job.Entry with{Bytes=offset,Total=total},tag,modified,job.Data.Pending);
                job.Persist();
            }
            var buffer=new byte[131072];
            while(true){
                timeout.CancelAfter(TimeSpan.FromSeconds(35));
                int read=await input.ReadAsync(buffer,timeout.Token).ConfigureAwait(false);
                if(read==0)break;
                if(total>0&&read>total-offset)throw new InvalidDataException();
                await output.WriteAsync(buffer.AsMemory(0,read),ct).ConfigureAwait(false);
                offset+=read;
                lock(gate)job.Entry=job.Entry with{Bytes=offset};
            }
            if(offset==0||total>0&&offset!=total)throw new InvalidDataException();
            await output.FlushAsync(ct).ConfigureAwait(false);
            lock(gate){
                ct.ThrowIfCancellationRequested();
                job.Entry=job.Entry with{Total=offset};
                job.Persist();
            }
            return;
        }
        throw new InvalidDataException();
    }
    public void Dispose(){
        Task[] transfers;
        lock(gate){
            if(disposed)return;
            disposed=true;
            foreach(var j in jobs.Values)j.Cancel?.Cancel();
            transfers=jobs.Values.Select(j=>j.Task).OfType<Task>().ToArray();
        }
        stopSync.Cancel();
        try{Task.WaitAll([..transfers,sync]);}
        finally{stopSync.Dispose();client.Dispose();lease.Dispose();}
    }
}
