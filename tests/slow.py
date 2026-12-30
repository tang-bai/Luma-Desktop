"""Exercise startup controls against a disposable Jellyfin. Run python tests/slow.py."""
from pathlib import Path
import shutil, tempfile, subprocess as sp
ROOT=Path(__file__).resolve().parents[1]
hook=r"""
        Opened+=async(_,_)=>{
            try{
                var account=await Server.Login(Environment.GetCommandLineArgs()[2],"LumaSmoke",Environment.GetEnvironmentVariable("LUMA_TEST_PASSWORD")!);
                vm.Select(account);
                var item=(await Api.List(Api.Query("IncludeItemTypes=Movie"))).Single();
                if(Api.LocalUrl("Videos/a?api_key=secret&x=ok").Contains("secret"))throw new Exception("credential");
                var windows=((IClassicDesktopStyleApplicationLifetime)Application.Current!.ApplicationLifetime!).Windows;
                async Task Wait(Func<bool> condition,string step){
                    for(int i=0;i<300;i++){
                        if(condition())return;
                        await Task.Delay(100);
                    }
                    throw new Exception(step);
                }
                vm.Db.Put("rate:"+account.Key,"2");
                var run=Play(item);
                await Wait(()=>windows.Any(w=>w.Title=="Luma controls"),"overlay");
                var overlay=windows.Single(w=>w.Title=="Luma controls");
                var player=windows.Single(w=>w!=this&&w!=overlay);
                TWidget Find<TWidget>(string name) where TWidget:Control=>
                    Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(overlay).OfType<TWidget>().First(c=>c.Name==name);
                void Click(string name){
                    var b=Find<Button>(name);
                    if(!b.IsEffectivelyVisible||!b.IsEnabled)throw new Exception("unavailable "+name);
                    b.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                }
                var stage=Find<TextBlock>("PlaybackStage");
                var timer=Find<TextBlock>("PlaybackTiming");
                stage.PropertyChanged+=(_,e)=>{if(e.Property==TextBlock.TextProperty)File.AppendAllText("trace.log",stage.Text+"\n");};
                await Wait(()=>stage.Text!.Contains("获取播放信息"),"resolve");
                Click("CancelPlayback");
                await Wait(()=>Api.cancelled,"cancel resolve");
                if(Api.stopped.Count!=0||stage.Text!="已取消播放")throw new Exception("premature delete");
                Click("RetryPlayback");
                await Wait(()=>stage.Text!.Contains("解码")&&Find<Button>("RetryPlayback").IsVisible,"slow HLS");
                if(!timer.Text!.Contains("首帧等待"))throw new Exception("timing");
                if(probe!.Num("cache-secs")!=60||probe.Num("demuxer-max-bytes")!=40*1048576||
                    probe.Num("demuxer-max-back-bytes")!=12*1048576)
                    throw new Exception("HLS buffer limits missing");
                Click("CancelPlayback");
                await Wait(()=>Api.stopped.Count==1,"session cleanup");
                if(Api.started.Count!=1||Api.started[0]!=Api.stopped[0])throw new Exception("wrong session");
                Click("RetryPlayback");
                await Wait(()=>stage.Text!.Contains("解码"),"retry HLS");
                Click("OriginalPlayback");
                await Wait(()=>Api.stopped.Count==2&&!stage.IsEffectivelyVisible&&probe!.Num("time-pos")>.3,"original");
                if(probe!.Num("cache-secs")<=120||probe.Num("demuxer-max-bytes")!=150*1048576||
                    probe.Num("demuxer-max-back-bytes")!=50*1048576)
                    throw new Exception("HLS settings leaked into direct play");
                if(Rate!=0||!Api.started.SequenceEqual(Api.stopped)||Api.started.Distinct().Count()!=2)
                    throw new Exception("session isolation");
                player.Close();await run;
                if(Api.stopped.Count!=2)throw new Exception("direct delete");
                File.WriteAllText("result.log","PASS  Resolve cancellation, delayed HLS startup, retry, HLS limits, restored direct-play cache, session cleanup");
                Environment.Exit(0);
            }catch(Exception e){
                File.WriteAllText("result.log",(File.Exists("trace.log")?File.ReadAllText("trace.log"):"")+e.GetType().Name+" "+(e.GetType()==typeof(Exception)?e.Message:"")+" "+e.StackTrace);
                Environment.Exit(1);
            }
        };
"""
with tempfile.TemporaryDirectory(prefix='slow-',dir=ROOT/'.tools',ignore_cleanup_errors=True) as td:
    tmp=Path(td)
    for p in (ROOT/'src').iterdir():
        if p.is_file(): shutil.copy2(p,tmp/p.name)
    def patch(name,old,new):
        p=tmp/name
        s=p.read_text(encoding='utf-8-sig')
        assert s.count(old)==1,old
        p.write_text(s.replace(old,new),encoding='utf8')
    patch('Luma.csproj','../.tools/mpv/','../mpv/')
    patch("Server.cs",'Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)','Environment.CurrentDirectory')
    patch("App.cs","public MainWindow(){","Mpv? probe;\n    public MainWindow(){")
    patch("App.cs",'Closed+=(_,_)=>{page.Cancel();',hook+'\n        Closed+=(_,_)=>{page.Cancel();')
    # Hold the first PlaybackInfo call, then request real HLS for a low bitrate fixture.
    patch("Server.cs","    public async Task<StreamPlan> Resolve", """
    public List<string> started=new(),stopped=new();
    public bool cancelled;
    public async Task<StreamPlan> Resolve""")
    patch("Server.cs","int limit=mbps", """
        if(!cancelled){
            try{await Task.Delay(60000,ct);}
            finally{cancelled=ct.IsCancellationRequested;}
        }
        force=mbps>0;
        int limit=mbps""")
    patch("Server.cs","return new(LocalUrl(url,trans),", """
        if(trans)started.Add(info!.PlaySessionId!);
        if(!trans&&LocalUrl(url).Contains(Account.Token))throw new Exception("token in URL");
        return new(LocalUrl(url,trans),""")
    patch("Server.cs","deadline.Token).ConfigureAwait(false);","deadline.Token);result.EnsureSuccessStatusCode();stopped.Add(session);")
    patch("Player.cs",'mpv=new(screen.Handle,local?"":api.Account.Token);','mpv=new(screen.Handle,local?"":api.Account.Token);probe=mpv;')
    # Withhold libmpv's startup event only for HLS. Video is decoded by the real native player.
    patch("Player.cs","if(headers&&restarted&&!active)","if(!plan.Transcode&&headers&&restarted&&!active)")
    sp.run([str(ROOT/'.tools/dotnet.exe'),'build',str(tmp),'--source',str(ROOT/'.tools/feed')],check=True)
    exe=tmp/'bin/Debug/net10.0-windows/win-x64/Luma.exe'
    code=(ROOT/'tests/local.py').read_text(encoding='utf8')
    code=code[:code.index('CLIENT=')]+"CLIENT=exe\n"+code[code.index('opener='):]
    exec(compile(code.replace('--verify-local','--slow'),'local-fixture','exec'))
