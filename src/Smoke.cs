namespace Luma;

// Restricted to the disposable localhost fixture from tests/local.py.
static class Smoke
{
    public static async Task<int> Run(string[] args)
    {
        var pw=Environment.GetEnvironmentVariable("LUMA_TEST_PASSWORD");
        if (string.IsNullOrWhiteSpace(pw)||args.Length!=2||!Uri.TryCreate(args[1],UriKind.Absolute,out var uri)
            ||uri.Scheme!="http"||uri.Host!="127.0.0.1"||uri.AbsolutePath!="/"||uri.UserInfo+uri.Query+uri.Fragment!="") return 2;
        using var log=new StreamWriter(File.Open("result.log",FileMode.CreateNew,FileAccess.Write)){AutoFlush=true};
        string current="";
        void Step(string what){current=what;log.WriteLine(what);}
        static void Assert(bool b){if (!b) throw new InvalidOperationException();}
        try
        {
            Step("Login");
            var account=await Server.Login(args[1],"LumaSmoke",pw);
            Assert(!JsonSerializer.Serialize(account).Contains(account.Token));
            using var api=new Server(account);
            Step("UserViews");
            Assert((await api.List($"UserViews?userId={api.U}")).Any(i=>i.Name=="Luma"));
            Step("Movie search");
            var movie=(await api.List(api.Query("SearchTerm=Luma&IncludeItemTypes=Movie"))).Single();
            Step("Poster metadata and range labels");
            Assert(movie.MediaStreams?.Any(x=>x.Type=="Video"&&x.Width>0)==true);
            var fixture=PosterInfo.From([new(0,"Video",false,null,null,"hevc",3840,1600,"HDR","DOVIWithHDR10"),new(1,"Audio",false,"TrueHD Atmos",null,"truehd",Language:"zho",Channels:8)]);
            Assert(fixture is {Quality:"4K",Range:"DV",Audio:"Atmos",Languages:"中",Codec:"HEVC"});
            Assert(PosterInfo.From(null).Quality==null);
            Step("Details");
            movie=await api.Detail(movie.Id);
            Assert(movie.RunTimeTicks>3000000000);
            Step("Toggle favorite");
            var fav=$"Users/{api.U}/FavoriteItems/{movie.Id}";
            await api.Send(fav);
            Assert((await api.Detail(movie.Id)).UserData?.IsFavorite==true);
            Assert((await api.List(api.Query("Filters=IsFavorite&IncludeItemTypes=Movie,Series,Episode"))).Any(x=>x.Id==movie.Id));
            await api.Send(fav,delete:true);
            Assert((await api.Detail(movie.Id)).UserData?.IsFavorite==false);
            Step("Resolve direct play");
            var plan=await api.Resolve(movie,0);
            Assert(!plan.Transcode);
            Step("External subtitle present");
            Assert(plan.Source.MediaStreams?.Any(t=>t.IsExternal&&t.Type=="Subtitle")==true);
            async Task Decode(StreamPlan p)
            {
                using var player=new Mpv(IntPtr.Zero,account.Token,true);
                player.Cmd("loadfile",p.Url,"replace","-1","start=0");
                bool loaded=false;
                for(int n=0;n<200;n++){
                    var ev=player.Poll();
                    loaded|=ev.ready;
                    if(ev.end!=null)throw new InvalidOperationException();
                    if(loaded&&player.Num("time-pos")>.2&&player.Num("width")>0){
                        Assert(player.ConsumeFormatChange()&&!player.ConsumeFormatChange());
                        if(p.Transcode)return;
                        Step("MPV format events and numeric properties");
                        int redundant=0;
                        for(int sample=0;sample<6;sample++){
                            await Task.Delay(250);
                            player.Poll();
                            if(player.ConsumeFormatChange())redundant++;
                        }
                        Assert(redundant<=1);
                        player.Cmd("set","aid","no");
                        bool changed=false;
                        for(int attempt=0;attempt<50;attempt++){
                            await Task.Delay(40);
                            player.Poll();
                            changed|=player.ConsumeFormatChange();
                            if(changed&&player.Get("aid")=="no")break;
                            Assert(attempt<49);
                        }
                        player.Cmd("set","aid","auto");
                        Step("Seek and pause");
                        player.Cmd("set","pause","yes");
                        player.Cmd("seek","120","absolute+exact");
                        for(int attempt=0;attempt<100;attempt++){
                            if(player.Get("pause")=="yes"&&Math.Abs(player.Num("time-pos")-120)<1)break;
                            Assert(attempt<99);await Task.Delay(100);
                        }
                        Step("Select server subtitle");
                        var track=p.Source.MediaStreams!.First(t=>t.IsExternal&&t.Type=="Subtitle");
                        var relative=track.DeliveryUrl??$"Videos/{movie.Id}/{p.Source.Id}/Subtitles/{track.Index}/Stream.srt";
                        player.Cmd("sub-add",api.LocalUrl(relative),"select","SRT");
                        for(int attempt=0;attempt<100;attempt++){
                            if(player.Num("sid")>0)return;
                            Assert(attempt<99);await Task.Delay(100);
                        }
                    }
                    await Task.Delay(100);
                }
                throw new TimeoutException();
            }
            Step("libmpv direct playback");
            await Decode(plan);
            Step("Report start, progress and stop");
            const long tick=1200000000;
            await api.Report(movie,plan,0,false,"");
            await api.Report(movie,plan,tick,true,"/Progress");
            await api.Report(movie,plan,tick,true,"/Stopped");
            Step("Resume position persisted");
            for(int n=0;n<10;n++){
                if((await api.Detail(movie.Id)).Start==tick)break;
                Assert(n<9);await Task.Delay(500);
            }
            Step("Continue watching");
            Assert((await api.List($"UserItems/Resume?UserId={api.U}&MediaTypes=Video&Fields={Server.Fields}")).Any(x=>x.Id==movie.Id));
            Step("In-progress history");
            async Task<Item[]> ReadHistory(){
                var ids=await api.HistoryEntries(api.Query(Server.HistoryQuery).Replace("Fields="+Server.Fields,"Fields=UserData"));
                return (await api.HistoryPage(ids,0,60)).Items;
            }
            var history=await ReadHistory();
            Assert(history.Length==1&&history[0].Id==movie.Id&&history[0].Start==tick);
            Step("Home and related");
            Assert((await api.List(api.Query("IncludeItemTypes=Movie,Series&SortBy=DateCreated&SortOrder=Descending&Limit=24"))).Any(x=>x.Id==movie.Id));
            await api.List($"Items/{movie.Id}/Similar?UserId={api.U}&Limit=12&Fields={Server.Fields}");
            Step("Legacy views and resume");
            await api.List($"Users/{api.U}/Views");
            await api.List($"Users/{api.U}/Items/Resume?MediaTypes=Video&Fields={Server.Fields}");
            Step("Watched history");
            string played=$"Users/{api.U}/PlayedItems/{movie.Id}";
            await api.Send(played);
            Assert((await ReadHistory()).Any(x=>x.Id==movie.Id));
            await api.Send(played,delete:true);
            Step("Series, seasons and next episode");
            var series=(await api.List(api.Query("IncludeItemTypes=Series"))).Single();
            var episodes=await api.List($"Shows/{series.Id}/Episodes?UserId={api.U}&Fields={Server.Fields}");
            Assert(episodes.Length==2&&episodes[0].ParentIndexNumber==1&&episodes[0].IndexNumber==1);
            var next=await api.List($"Shows/{series.Id}/Episodes?userId={api.U}&startItemId={episodes[0].Id}&limit=2&fields=Overview");
            Assert(next.Length==2&&next[1].Id==episodes[1].Id);
            Step("Latest episode first in history");
            foreach(var episode in episodes){
                if(episode.Id==episodes[1].Id)await Task.Delay(1100); // Separate second-resolution timestamps.
                var stream=await api.Resolve(episode,0);
                await api.Report(episode,stream,0,false,"");
                await api.Report(episode,stream,tick,true,"/Stopped");
                var recent=await ReadHistory();
                Assert(recent.First().Id==episode.Id&&recent.First().Start==tick);
                if(episode.Id==episodes[0].Id)Assert(!recent.Any(x=>x.Id==episodes[1].Id));
                else Assert(recent[1].Id==episodes[0].Id);
            }
            Step("Resolve forced 2 Mbps HLS");
            var trans=await api.Resolve(movie,2,true);
            Assert(trans.Transcode);
            Step("libmpv HLS playback");
            await Decode(trans);
            Step("Download, pause and reopen");
            var temporary=Path.Combine(Environment.CurrentDirectory,Guid.NewGuid().ToString("N"));
            using(var first=new DownloadQueue(account,temporary)){
                movie=await api.Detail(movie.Id);
                Assert(first.Enqueue(movie));
                Assert(!first.Enqueue(movie));
                first.Pause(movie.Id);
            }
            using(var second=new DownloadQueue(account,temporary)){
                Assert(second.Find(movie.Id)?.State is DownloadState.Paused or DownloadState.Completed);
                second.Resume(movie.Id);
                for(int n=0;n<250&&second.LocalPath(movie.Id)==null;n++){
                    if(second.Find(movie.Id)?.State==DownloadState.Failed)throw new Exception("download");
                    await Task.Delay(100);
                }
                Assert(second.LocalPath(movie.Id)!=null);
                Step("External subtitles on disk");
                for(int n=0;n<210&&second.FetchingExtras(movie.Id);n++)await Task.Delay(100);
                Assert(second.Extras(movie.Id).Subtitles.Length>0);
                second.SavePosition(movie.Id,tick+10000000);
                Step("Sync offline position and preserve favorite");
                await api.Send(fav);
                await second.SyncProgress();
                var fresh=await api.Detail(movie.Id);
                Assert(second.Unsent==0&&fresh.Start==tick+10000000&&fresh.UserData!.IsFavorite);
                Step("Conflict and remote resolution");
                var target=$"UserItems/{movie.Id}/UserData?userId={api.U}";
                second.SavePosition(movie.Id,tick+20000000);
                await api.Send(target,new{PlaybackPositionTicks=tick+30000000,Played=false});
                await second.SyncProgress();
                Assert(second.Conflict(movie.Id)!=null&&(await api.Detail(movie.Id)).Start==tick+30000000);
                await second.SyncProgress(movie.Id,false);
                Assert(second.Unsent==0&&second.Find(movie.Id)?.Item.Start==tick+30000000);
                Step("Conflict and local resolution");
                second.SavePosition(movie.Id,0,true);
                await api.Send(target,new{PlaybackPositionTicks=tick+40000000,Played=false});
                await second.SyncProgress();
                Assert(second.Conflict(movie.Id)!=null);
                await second.SyncProgress(movie.Id,true);
                Assert(second.Unsent==0&&(await api.Detail(movie.Id)).UserData!.Played);
                second.SavePosition(movie.Id,tick);
            }
            Step("Offline play without a usable token");
            using(var third=new DownloadQueue(account with{Secret=""},temporary)){
                await third.SyncProgress();Assert(third.Unsent==1);
                var file=third.LocalPath(movie.Id)!;
                Assert(third.Find(movie.Id)?.Item.Start==tick&&File.Exists(file));
                using(var local=new Mpv(IntPtr.Zero,"",true)){
                    local.Cmd("loadfile",file,"replace","-1","start=120");
                    for(int j=0;j<100&&(local.Num("time-pos")<120||local.Num("width")==0);j++)await Task.Delay(100);
                    Assert(local.Num("width")==320&&local.Num("time-pos")>=120);
                }
                await Task.Delay(400);
                await third.RemoveAsync(movie.Id);
                Assert(!File.Exists(file)&&third.Snapshot().Length==0);
            }
            Step("PASS");return 0;
        }
        catch(Exception ex){
            log.WriteLine($"FAIL at {current}: {ex.GetType().Name} {(ex as HttpRequestException)?.StatusCode}");
            return 1;
        }
    }
}

