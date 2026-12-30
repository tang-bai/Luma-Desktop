"""Dedicated playback regression. Run python tests/playback.py on Windows."""
from pathlib import Path
import shutil, tempfile, subprocess as sp, os
HERE=Path(__file__).resolve().parent
ROOT=next(p for p in HERE.parents if (p/'src/Luma.csproj').exists())
hook=r"""
        Opened+=async(_,_)=>{
            try{
                var account=await Server.Login(Environment.GetCommandLineArgs()[2],"LumaSmoke",Environment.GetEnvironmentVariable("LUMA_TEST_PASSWORD")!);
                vm.Select(account);
                var episodes=(await Api.List(Api.Query("IncludeItemTypes=Episode&SortBy=IndexNumber"))).OrderBy(i=>i.IndexNumber).ToArray();
                var windows=((IClassicDesktopStyleApplicationLifetime)Application.Current!.ApplicationLifetime!).Windows;
                async Task Wait(Func<bool> condition,string step){
                    for(int i=0;i<220;i++){
                        if(condition())return;
                        await Task.Delay(100);
                    }
                    throw new Exception(step);
                }
                void Log(string s)=>File.AppendAllText("result.log",s+"\n");
                var run=Play(episodes[0]);
                await Wait(()=>probe!=null&&probe.Num("time-pos")>.5,"initial playback");
                Window Dialog()=>windows.Single(w=>w!=this&&w.Title!="Luma controls");
                Window Hud()=>windows.Single(w=>w.Title=="Luma controls");
                void Press(Key key,KeyModifiers modifiers=KeyModifiers.None){
                    var args=new KeyEventArgs{RoutedEvent=KeyDownEvent,Key=key,KeyModifiers=modifiers};
                    Hud().RaiseEvent(args);
                    if(!args.Handled)throw new Exception("unhandled "+key);
                }
                probe!.Cmd("seek","95","absolute+exact");
                await Wait(()=>probe.Num("time-pos")>95,"first seek");
                await Task.Delay(900);
                for(int i=0;i<5;i++)Press(Key.Down);
                await Wait(()=>probe.Num("volume")==75,"volume steps");
                Press(Key.M);
                Dialog().Close();await run;
                var resume=await Api.Detail(episodes[0].Id);
                if(resume.Start<940000000||resume.Start>1060000000)throw new Exception("resume mark "+resume.Start);
                probe=null;
                run=Play(resume);
                await Wait(()=>probe!=null&&probe.Num("time-pos")>94,"resume playback");
                if(probe!.Num("volume")!=75||probe.Get("mute")!="yes")throw new Exception("volume reset on reopen");
                Press(Key.M);
                await Wait(()=>probe.Get("mute")=="no"&&probe.Num("volume")==75,"restore volume after mute");
                Log("PASS  Volume and mute survive reopening");
                Log("PASS  Resume after exit");
                var playback=probe!;
                var player=Dialog();
                void Snapshot(string name){
                    var win=Hud();
                    if(Environment.GetEnvironmentVariable("LUMA_HUD_CAPTURE") is not string path)return;
                    using var bmp=new RenderTargetBitmap(new PixelSize((int)win.Bounds.Width,(int)win.Bounds.Height));
                    bmp.Render(win);bmp.Save(Path.Combine(path,name+".png"));
                }
                player.Width=490;player.Height=420;await Task.Delay(600);
                if(player.ClientSize.Width>520)throw new Exception("minimum width");
                if(Math.Abs(player.ClientSize.Width-Hud().ClientSize.Width)>3)throw new Exception("overlay width");
                var rail=Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(Hud()).OfType<ScrubBar>().First();
                await Wait(()=>rail.IsEnabled,"first frame");
                await Task.Delay(350);
                Snapshot("hud-small");
                Press(Key.Q);await Task.Delay(300);
                var choices=Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(Hud()).OfType<Button>()
                    .Where(b=>b.Name?.StartsWith("Enhance")==true).ToDictionary(b=>b.Name!);
                if(choices.Count!=5)throw new Exception("enhancement menu");
                var initialPath=playback.Get("path");
                var startTime=playback.Num("time-pos");
                var tracks=(playback.Get("aid"),playback.Get("sid"));
                foreach(var mode in new[]{"A","B","C","Fsr","Off","Fsr"}){
                    choices["Enhance"+mode].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    await Wait(()=>enhancementProbe?.Active.ToString()==mode,"enhancement "+mode);
                    await Task.Delay(300);
                    if(mode=="B")Snapshot("hud-enhancement");
                    if(mode=="Off"&&playback.Get("glsl-shaders")!="")throw new Exception("stale shaders");
                    if(playback.Get("path")!=initialPath||tracks!=(playback.Get("aid"),playback.Get("sid"))||playback.Num("time-pos")<startTime)
                        throw new Exception("playback changed when setting shaders");
                }
                Press(Key.Escape);
                Log("PASS  Enhancement HUD, online A/B/C/FSR, original, playback continuity");
                if(rail.Bounds.Width<95)throw new Exception("timeline width "+rail.Bounds.Width);
                Press(Key.F);await Task.Delay(650);
                if(player.WindowState!=WindowState.FullScreen)throw new Exception("fullscreen");
                Snapshot("hud-full");
                Press(Key.Escape);await Task.Delay(650);
                if(player.WindowState==WindowState.FullScreen)throw new Exception("restore");
                Press(Key.Space);await Wait(()=>playback.Get("pause")=="yes","pause");
                Press(Key.Space);await Wait(()=>playback.Get("pause")=="no","resume");
                Press(Key.Add);
                await Wait(()=>playback.Num("speed")==1.25,"faster");
                Press(Key.Subtract);
                await Wait(()=>playback.Num("speed")==1,"normal speed");
                double start=playback.Num("time-pos");
                Press(Key.Right,KeyModifiers.Shift);
                await Wait(()=>playback.Num("time-pos")>start+55,"long seek");
                Press(Key.I);await Task.Delay(250);
                Snapshot("hud-info");Press(Key.Escape);
                Log("PASS  Narrow player, fullscreen, speed, seek and keyboard");
                var displays=player.Screens.All.ToArray();
                if(displays.Length<2)Log("SKIP  A second display is not connected");
                else{
                    double initial=playback.Num("time-pos");
                    foreach(var screen in displays.Take(2).Append(displays[0])){
                        var area=screen.WorkingArea;
                        var expected=screen.Bounds;
                        player.Position=new PixelPoint(area.X+Math.Max(0,(area.Width-(int)(490*screen.Scaling))/2),
                            area.Y+Math.Max(0,(area.Height-(int)(420*screen.Scaling))/2));
                        bool Aligned(){
                            var overlay=Hud();
                            var start=player.PointToScreen(default);
                            var controls=overlay.PointToScreen(default);
                            return player.Screens.ScreenFromWindow(player)?.Bounds==expected
                                &&overlay.Screens.ScreenFromWindow(overlay)?.Bounds==expected
                                &&Math.Abs(player.RenderScaling-screen.Scaling)<.01
                                &&Math.Abs(overlay.RenderScaling-screen.Scaling)<.01
                                &&Math.Abs(start.X-controls.X)<=2&&Math.Abs(start.Y-controls.Y)<=2
                                &&Math.Abs(player.ClientSize.Width*player.RenderScaling-overlay.ClientSize.Width*overlay.RenderScaling)<=2
                                &&Math.Abs(player.ClientSize.Height*player.RenderScaling-overlay.ClientSize.Height*overlay.RenderScaling)<=2;
                        }
                        await Task.Delay(700);await Wait(Aligned,"overlay move "+expected);
                        Log($"PASS  Move to {expected}, display {screen.Scaling:P0}, player {player.RenderScaling:P0}, overlay {Hud().RenderScaling:P0}, aligned within 2px");
                        Press(Key.F11);await Task.Delay(700);
                        await Wait(()=>player.WindowState==WindowState.FullScreen&&Aligned()&&
                            Math.Abs(player.ClientSize.Width*player.RenderScaling-expected.Width)<=2&&
                            Math.Abs(player.ClientSize.Height*player.RenderScaling-expected.Height)<=2,"fullscreen "+expected);
                        Press(Key.Escape);await Task.Delay(700);
                        await Wait(()=>player.WindowState==WindowState.Normal&&Aligned()&&player.ClientSize.Width<520,"restore "+expected);
                        Log("PASS  Fullscreen and restore "+expected);
                    }
                    if(playback.Num("time-pos")<initial+4)throw new Exception("stall while moving");
                    if(displays[0].Scaling==displays[1].Scaling)Log("SKIP  Mixed DPI unavailable: both monitors share the same scaling");
                }
                await Task.Delay(900);
                var beforeFailure=playback.Num("time-pos");
                Log($"Before outage pause={playback.Get("pause")} time={beforeFailure:F1}");
                RecoveryHandler.Armed=true;
                Press(Key.Right);
                await Wait(()=>RecoveryHandler.Failed&&Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(Hud())
                    .OfType<TextBlock>().Any(x=>x.Text?.Contains("进度同步暂时中断")==true),"transient progress failure");
                await Wait(()=>RecoveryHandler.Recovered,"automatic progress retry");
                var position=(await Api.Detail(resume.Id)).Start/1e7;
                Log($"After retry pause={playback.Get("pause")} time={playback.Num("time-pos"):F1}");
                if(position<beforeFailure+9||Math.Abs(playback.Num("time-pos")-position)>5)
                    throw new Exception($"progress stale server={position:F1} client={playback.Num("time-pos"):F1}");
                Log($"PASS  Injected HTTP 503, automatic retry and Jellyfin progress {position:F1}s after {beforeFailure:F1}s");
                double prev=playback.Num("time-pos");
                var seconds=int.Parse(Environment.GetEnvironmentVariable("LUMA_WATCH_SECONDS")??"120");
                for(int n=0;n<seconds;n+=5){
                    await Task.Delay(5000);
                    var now=playback.Num("time-pos");
                    if(now<prev+3)throw new Exception($"stall at {n} time={now:F1}, prev={prev:F1}, pause={playback.Get("pause")}");
                    prev=now;
                }
                Log("PASS  Continuous playback "+seconds+"s");
                playback.Cmd("seek","376","absolute+exact");
                await Wait(()=>playback.Num("time-pos")>=376,"near ending");
                await Wait(()=>player.Title==episodes[1].Title&&playback.Num("time-pos") is >0 and <15,"automatic next episode");
                await Wait(()=>enhancementProbe?.Active==Enhancement.Fsr,"FSR on next episode");
                await Task.Delay(1000);
                player.Close();await run;
                Log("PASS  Automatic next episode");
                probe=null;
                offlineView=true;
                var path=Directory.GetFiles(Path.Combine(Environment.CurrentDirectory,"movies"),"*.mkv").Single();
                var offlineRun=Play(episodes[0] with{UserData=new State()},file:path);
                await Wait(()=>probe!=null&&probe.Num("time-pos")>.5&&enhancementProbe?.Active==Enhancement.Fsr,"offline enhancement");
                if(probe!.Num("time-pos")>10)throw new Exception("offline restart position");
                Dialog().Close();await offlineRun;
                Log("PASS  Offline start from zero and persistent FSR");
                Environment.Exit(0);
            }catch(Exception e){
                File.AppendAllText("result.log",e.GetType().Name+" "+(e.GetType()==typeof(Exception)?e.Message:"")+" "+e.StackTrace);
                Environment.Exit(1);
            }
        };
"""
with tempfile.TemporaryDirectory(prefix='playback-',dir=ROOT/'.tools',ignore_cleanup_errors=True) as td:
    tmp=Path(td)
    shutil.copytree(ROOT/'src/assets',tmp/'assets')
    for p in (ROOT/'src').iterdir():
        if p.is_file(): shutil.copy2(p,tmp/p.name)
    if (HERE/'Player.cs').is_file():shutil.copy2(HERE/'Player.cs',tmp/'Player.cs')
    def patch(name,old,new):
        p=tmp/name
        s=p.read_text(encoding='utf-8-sig')
        assert s.count(old)==1,old
        p.write_text(s.replace(old,new),encoding='utf8')
    patch('Luma.csproj','../.tools/mpv/','../mpv/')
    patch("Server.cs",'Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)','Environment.CurrentDirectory')
    # Inject one HTTP 503 in the disposable fixture. Leave retry logic untouched.
    patch('Server.cs','readonly HttpClient http=new(){Timeout=', 'readonly HttpClient http=new(new RecoveryHandler()){Timeout=')
    (tmp/'RecoveryHandler.cs').write_text("""
namespace Luma;
sealed class RecoveryHandler:DelegatingHandler{
    internal static volatile bool Armed,Failed,Recovered;
    public RecoveryHandler():base(new HttpClientHandler()){}
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage message,CancellationToken token){
        var progress=message.RequestUri!.AbsolutePath.EndsWith("/Sessions/Playing/Progress",StringComparison.OrdinalIgnoreCase);
        if(progress&&Armed){
            Armed=false;Failed=true;
            return new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable);
        }
        var response=await base.SendAsync(message,token);
        if(progress&&Failed&&response.IsSuccessStatusCode)Recovered=true;
        return response;
    }
}
""",encoding='utf8')
    patch("App.cs","public MainWindow(){","Mpv? probe; VideoEnhancer? enhancementProbe;\n    public MainWindow(){")
    patch("Player.cs","enhancer=new VideoEnhancer(mpv,preferred);","enhancer=new VideoEnhancer(mpv,preferred);enhancementProbe=enhancer;")
    patch("App.cs",'Closed+=(_,_)=>{page.Cancel();',hook+'\n        Closed+=(_,_)=>{page.Cancel();')
    patch("Player.cs",'mpv=new(screen.Handle,local?"":api.Account.Token);','mpv=new(screen.Handle,local?"":api.Account.Token);probe=mpv;')
    sp.run([str(ROOT/'.tools/dotnet.exe'),'build',str(tmp),'--source',str(ROOT/'.tools/feed')],check=True)
    exe=tmp/'bin/Debug/net10.0-windows/win-x64/Luma.exe'
    code=(ROOT/'tests/local.py').read_text(encoding='utf8')
    code=code.replace("ROOT=Path(__file__).resolve().parents[1]","")
    code=code[:code.index('CLIENT=')]+"CLIENT=exe\n"+code[code.index('opener='):]
    exec(compile(code.replace('--verify-local','--playback').replace("timeout=90","timeout=200+int(os.getenv('LUMA_WATCH_SECONDS','120'))"),'local-fixture','exec'))
