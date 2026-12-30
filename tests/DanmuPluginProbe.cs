using System.Net;
using System.Runtime.InteropServices;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.VisualTree;

namespace Luma;

// Compiled only into the temporary integration-test build.
partial class MainWindow
{
    Mpv? pluginPlayer;

    static int VisiblePixels(Canvas layer)
    {
        int width=(int)layer.Bounds.Width,height=(int)layer.Bounds.Height;
        using var shot=new RenderTargetBitmap(new PixelSize(width,height));
        shot.Render(layer);
        int size=checked(width*height*4);
        var buffer=Marshal.AllocHGlobal(size);
        try{
            shot.CopyPixels(new PixelRect(0,0,width,height),buffer,size,width*4);
            var pixels=new int[width*height];
            Marshal.Copy(buffer,pixels,0,pixels.Length);
            return pixels.Count(pixel=>(pixel>>>24)>0);
        }finally{Marshal.FreeHGlobal(buffer);}
    }

    async Task CheckPlugin()
    {
        void Log(string message)=>File.AppendAllText("plugin-result.log",message+"\n");
        async Task Wait(Func<bool> ready,string action){
            for(int i=0;i<160;i++){
                if(ready())return;
                await Task.Delay(100);
            }
            throw new TimeoutException(action);
        }
        try{
            var args=Environment.GetCommandLineArgs();
            var root=new Uri(args[1]);
            if(!root.IsLoopback||root.Host!="127.0.0.1")throw new InvalidOperationException("fixture only");
            bool missing=args[2]=="missing";
            var account=await Server.Login(root.AbsoluteUri,"LumaSmoke",Environment.GetEnvironmentVariable("LUMA_TEST_PASSWORD")!);
            vm.Select(account);
            vm.Db.Put("danmu-auto:"+account.Key,"开启");
            var movie=(await Api.List(Api.Query("IncludeItemTypes=Movie"))).Single();
            using var http=new HttpClient(new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false}){BaseAddress=root};
            http.DefaultRequestHeaders.TryAddWithoutValidation("Authorization",Server.Header(account.Device,account.Token));
            var expected=missing?Array.Empty<byte>():File.ReadAllBytes(Directory.GetFiles("movies","*.xml").Single());
            foreach(var route in new[]{$"api/danmu/{movie.Id}/raw",$"plugin/danmu/raw/{movie.Id}"}){
                using var response=await http.GetAsync(route);
                var content=await response.Content.ReadAsByteArrayAsync();
                if(missing?response.StatusCode!=HttpStatusCode.NotFound:
                    response.StatusCode!=HttpStatusCode.OK||!expected.SequenceEqual(content))
                    throw new InvalidDataException("unexpected plugin response");
                Log($"PASS {route.Split('/')[0]} HTTP {(int)response.StatusCode}");
            }
            if(missing){
                try{
                    await Api.Danmaku(movie.Id,CancellationToken.None);
                    throw new InvalidDataException("expected a missing sidecar");
                }catch(HttpRequestException e)when(e.StatusCode==HttpStatusCode.NotFound){}
            }else{
                var bytes=await Api.Danmaku(movie.Id,CancellationToken.None);
                var cues=DanmakuCue.Read(bytes,out var xml);
                if(!xml||!bytes.SequenceEqual(expected)||cues.Length<50||!cues.SequenceEqual(cues.OrderBy(c=>c.Time)))
                    throw new InvalidDataException("unexpected XML");
                Log($"PASS Danmu XML bytes={bytes.Length} cues={cues.Length} distinctTimes={cues.Select(c=>c.Time).Distinct().Count()}");
            }
            var run=Play(movie with{UserData=null});
            await Wait(()=>pluginPlayer?.Num("time-pos")>1,"video startup");
            var player=pluginPlayer!;
            var windows=((IClassicDesktopStyleApplicationLifetime)Application.Current!.ApplicationLifetime!).Windows;
            var overlay=windows.Single(w=>w.Title=="Luma controls");
            var layer=overlay.GetVisualDescendants().OfType<Canvas>().Single(c=>c.Name=="Comments");
            double Position()=>player.Num("time-pos");
            if(missing){
                var initial=Position();
                await Wait(()=>Position()>initial+3,"continued playback without comments");
                if(layer.Children.Count!=0||DanmakuHeat(layer,380,200).Length!=0)throw new Exception("stale comments");
                Log("PASS video advanced after real 404, no stale labels or heat map");
            }else{
                await Wait(()=>Position()>4&&layer.Children.Count>0,"automatic comment loading");
                var heat=DanmakuHeat(layer,380,200);
                if(heat.Length!=200||!heat.Any(x=>x>0))throw new Exception("heat map");
                var initial=layer.Children.Cast<CommentLabel>().ToDictionary(c=>c,c=>c.Motion.X);
                await Wait(()=>layer.Children.Cast<CommentLabel>().Any(c=>initial.TryGetValue(c,out double x)&&Math.Abs(x-c.Motion.X)>10),"scroll");
                player.Cmd("set","pause","yes");
                await Wait(()=>player.Get("pause")=="yes","pause");
                await Task.Delay(300);
                var paused=Position();
                var fixedLabels=layer.Children.Cast<CommentLabel>().Select(c=>(c,c.Motion.X)).ToArray();
                int visible=VisiblePixels(layer);
                await Task.Delay(650);
                if(visible==0||Math.Abs(Position()-paused)>.01||!fixedLabels.SequenceEqual(layer.Children.Cast<CommentLabel>().Select(c=>(c,c.Motion.X))))
                    throw new Exception("pause or rendering");
                player.Cmd("seek","90","absolute+exact");
                await Wait(()=>Math.Abs(Position()-90)<1&&layer.Children.Count>0&&fixedLabels.All(pair=>!layer.Children.Contains(pair.c)),"seek reset");
                await Task.Delay(150);
                int afterSeek=VisiblePixels(layer);
                if(afterSeek==0)throw new Exception("no visible comments after seek");
                player.Cmd("set","pause","no");
                await Wait(()=>Position()>92,"resume");
                ClearDanmaku(layer);
                if(layer.Children.Count!=0||VisiblePixels(layer)!=0||DanmakuHeat(layer,380,200).Length!=0)
                    throw new Exception("layer did not clear");
                Log($"PASS auto-load, motion, pause, seek, resume, clear, heat={heat.Length} visiblePixels={visible} afterSeek={afterSeek}");
            }
            windows.Single(w=>w!=this&&w!=overlay).Close();
            await run;
            await Api.Send("Sessions/Logout");
            Environment.Exit(0);
        }catch(Exception e){
            Log($"FAIL {e.GetType().Name} {e.Message}\n{e.StackTrace}");
            Environment.Exit(1);
        }
    }
}
