"""Cross-device progress, resume through a Jellyfin library scan, conflict guard and offline sync."""
from pathlib import Path
import json
import os
import secrets
import shutil
import socket
import subprocess as sp
import tempfile
import time
from urllib import error, request

HERE = Path(__file__).resolve().parent
ROOT = next(p for p in HERE.parents if (p / 'src/Luma.csproj').exists())
JF = ROOT / '.tools/j2/jellyfin'
FFMPEG = JF / 'ffmpeg.exe'

HOOK = r"""
        Opened+=async(_,_)=>{
            void Log(string s)=>File.AppendAllText("result.log",s+"\n");
            try{
                var root=Environment.GetCommandLineArgs()[2];
                var pw=Environment.GetEnvironmentVariable("LUMA_TEST_PASSWORD")!;
                var accountA=await Server.Login(root,"LumaSmoke",pw);
                ConflictHandler.TargetDevice=accountA.Device;
                var accountB=await Server.Login(root,"LumaSmoke",pw);
                using var apiB=new Server(accountB);
                vm.Select(accountA);
                var movie=(await Api.List(Api.Query("IncludeItemTypes=Movie"))).Single();
                var series=(await Api.List(Api.Query("IncludeItemTypes=Series"))).Single();
                var ep=(await Api.List($"Shows/{series.Id}/Episodes?UserId={Api.U}&Fields={Server.Fields}")).First();
                var windows=((IClassicDesktopStyleApplicationLifetime)Application.Current!.ApplicationLifetime!).Windows;
                async Task Wait(Func<bool> condition,string step,int loops=220){
                    for(int i=0;i<loops;i++){
                        if(condition())return;
                        await Task.Delay(100);
                    }
                    throw new Exception(step);
                }
                Window Dialog()=>windows.Single(w=>w!=this&&w.Title!="Luma controls");
                Window Hud()=>windows.Single(w=>w.Title=="Luma controls");

                // Exercise an actual scan in the disposable server, not a timer or a mocked response.
                async Task ScanLibrary(){
                    if(new Uri(root).Host!="127.0.0.1")throw new Exception("disposable Jellyfin required");
                    async Task<JsonElement> TaskState()=>(await apiB.Get<JsonElement>("ScheduledTasks"))
                        .EnumerateArray().Single(t=>t.GetProperty("Key").GetString()=="RefreshLibrary");
                    static string? LastRun(JsonElement task)=>task.TryGetProperty("LastExecutionResult",out var result)
                        &&result.ValueKind==JsonValueKind.Object?result.GetProperty("EndTimeUtc").GetString():null;
                    var before=LastRun(await TaskState());
                    await apiB.Send("Library/Refresh");
                    for(int n=0;n<150;n++){
                        await Task.Delay(200);
                        var task=await TaskState();
                        if(LastRun(task)==null||LastRun(task)==before)continue;
                        if(task.GetProperty("LastExecutionResult").GetProperty("Status").GetString()=="Completed")return;
                        throw new Exception("library scan did not complete successfully");
                    }
                    throw new TimeoutException("library scan");
                }
                // 1) Device B advances to 145s while Device A still holds stale movie (Start=0).
                var planB=await apiB.Resolve(movie,0);
                await apiB.Report(movie,planB,0,false,"");
                await apiB.Report(movie,planB,720000000,false,"/Progress");
                var beforeScan=await Api.Detail(movie.Id);
                if(beforeScan.Start!=720000000)throw new Exception("pre-scan position");
                await ScanLibrary();
                Log("Completed library scan during playback at 72s");
                await apiB.Report(movie,planB,1450000000,true,"/Progress");
                await apiB.Report(movie,planB,1450000000,true,"/Stopped");
                bool deviceBStopped=false;
                for(int i=0;i<220;i++){
                    var resume=await apiB.List($"UserItems/Resume?UserId={apiB.U}&MediaTypes=Video&Fields=UserData");
                    if(resume.Any(i=>i.Id==movie.Id&&i.Start==1450000000)){deviceBStopped=true;break;}
                    await Task.Delay(100);
                }
                if(!deviceBStopped)throw new Exception("Device B stop mark");
                var updated=await Api.Detail(movie.Id);
                if(updated.Start!=1450000000)throw new Exception($"stale detail after scan: expected 145s, got {updated.Start/1e7:F1}s");
                Log("PASS  Detail matches the 145s resume point after a library scan");
                // An unsent change based on the pre-scan position must not replace a newer remote position.
                using(var saved=new DownloadQueue(accountA,Path.Combine(Environment.CurrentDirectory,"before-scan"))){
                    if(!saved.Enqueue(beforeScan))throw new Exception("pre-scan download");
                    await Wait(()=>saved.LocalPath(movie.Id)!=null&&!saved.FetchingExtras(movie.Id),"pre-scan file");
                    saved.SavePosition(movie.Id,900000000);
                    await saved.SyncProgress();
                    var afterSync=(await Api.Detail(movie.Id)).Start;
                    if(afterSync!=1450000000||saved.Conflict(movie.Id)==null||saved.Unsent!=1)
                        throw new Exception($"offline conflict after scan: expected 145s and one conflict, got {afterSync/1e7:F1}s pending={saved.Unsent}");
                    await saved.SyncProgress(movie.Id,false);
                    if(saved.Unsent!=0||saved.Find(movie.Id)?.Item.Start!=1450000000)
                        throw new Exception("use remote after scan");
                    await saved.RemoveAsync(movie.Id);
                    Log("PASS  Offline 90s based on 72s did not overwrite remote 145s after scan");
                }
                if(movie.Start!=0)throw new Exception("test fixture expects stale Start=0");
                probe=null;
                var run1=StartItem(movie);
                await Wait(()=>probe!=null&&probe.Num("time-pos")>143,"resume from Device B");
                Log($"PASS  Device B -> Luma stale-card auto-refresh resumed at {probe!.Num("time-pos"):F1}s");

                // 2) Luma advances to ~185s and closes -> Device B reads ~185s.
                probe!.Cmd("seek","185","absolute+exact");
                await Wait(()=>probe.Num("time-pos")>=185,"seek 185");
                await Task.Delay(700);
                Dialog().Close();await run1;
                var fromB=(await apiB.Detail(movie.Id)).Start/1e7;
                if(fromB<183||fromB>193)throw new Exception($"unexpected server pos for Device B: {fromB:F1}");
                Log($"PASS  Luma -> Device B synced progress {fromB:F1}s");

                // 3) Online outage conflict guard: Luma fails progress report, Device B jumps to 280s,
                // Luma reconnects and must NOT overwrite 280s.
                probe=null;
                var run2=StartItem(movie);
                await Wait(()=>probe!=null&&probe.Num("time-pos")>183,"second resume");
                ConflictHandler.DropProgress=true;
                probe!.Cmd("seek","195","absolute+exact");
                await Wait(()=>probe.Num("time-pos")>=195,"seek 195");
                await Wait(()=>ConflictHandler.Dropped&&Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(Hud())
                    .OfType<TextBlock>().Any(x=>x.Text?.Contains("进度同步暂时中断")==true),"simulated outage",120);
                // Device B watches further to 280s while Luma is offline.
                await apiB.Report(movie,planB,2800000000,true,"/Progress");
                await apiB.Report(movie,planB,2800000000,true,"/Stopped");
                ConflictHandler.DropProgress=false;
                // Trigger another report on Luma -> should detect remote delta > 15s and refuse overwrite.
                probe!.Cmd("seek","200","absolute+exact");
                await Wait(()=>Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(Hud())
                    .OfType<TextBlock>().Any(x=>x.Text?.Contains("其他设备已更新进度")==true),"conflict guard notice",160);
                Dialog().Close();await run2;
                var preserved=(await apiB.Detail(movie.Id)).Start/1e7;
                if(Math.Abs(preserved-280)>2)throw new Exception($"Device B progress overwritten: {preserved:F1}");
                Log($"PASS  Online conflict guard preserved Device B progress at {preserved:F1}s");

                // 4) Offline download sync + conflict resolution + Played state sync.
                var dir=Path.Combine(Environment.CurrentDirectory,"offline-sync");
                using(var queue=new DownloadQueue(accountA,dir)){
                    if(!queue.Enqueue(ep))throw new Exception("enqueue episode");
                    for(int n=0;n<200&&queue.LocalPath(ep.Id)==null;n++)await Task.Delay(100);
                    if(queue.LocalPath(ep.Id)==null)throw new Exception("episode download failed");
                    queue.SavePosition(ep.Id,900000000);
                    await apiB.Send($"UserItems/{ep.Id}/UserData?userId={apiB.U}",new{PlaybackPositionTicks=2100000000L,Played=false});
                    await queue.SyncProgress();
                    if(queue.Conflict(ep.Id)==null)throw new Exception("expected offline conflict");
                    if((await apiB.Detail(ep.Id)).Start!=2100000000L)throw new Exception("conflict overwrote remote");
                    // Resolve with remote
                    await queue.SyncProgress(ep.Id,false);
                    if(queue.Unsent!=0||queue.Find(ep.Id)?.Item.Start!=2100000000L)throw new Exception("resolve remote failed");
                    Log("PASS  Offline conflict detected and resolved with remote (210s)");
                    // Now resolve with local Played=true
                    queue.SavePosition(ep.Id,0,true);
                    await apiB.Send($"UserItems/{ep.Id}/UserData?userId={apiB.U}",new{PlaybackPositionTicks=2400000000L,Played=false});
                    await queue.SyncProgress();
                    if(queue.Conflict(ep.Id)==null)throw new Exception("expected second conflict");
                    await queue.SyncProgress(ep.Id,true);
                    if(queue.Unsent!=0||(await apiB.Detail(ep.Id)).UserData?.Played!=true)throw new Exception("resolve local Played failed");
                    Log("PASS  Offline conflict resolved with local Played=true");
                    await queue.RemoveAsync(ep.Id);
                }
                await OfflineQueueProbe.Run(accountA,Api,movie,Log);
                Environment.Exit(0);
            }catch(Exception e){
                Log("FAIL  "+e.GetType().Name+" "+e.Message+"\n"+e.StackTrace);
                Environment.Exit(1);
            }
        };
"""


def main():
    with tempfile.TemporaryDirectory(prefix='sync-', dir=ROOT / '.tools', ignore_cleanup_errors=True) as td:
        tmp = Path(td)
        for p in (ROOT / 'src').iterdir():
            if p.is_file():
                shutil.copy2(p, tmp / p.name)

        def patch(name, old, new):
            p = tmp / name
            s = p.read_text(encoding='utf-8-sig')
            assert s.count(old) == 1, f'Anchor not unique in {name}: {old}'
            p.write_text(s.replace(old, new), encoding='utf8')

        patch('Luma.csproj', '../.tools/mpv/', '../mpv/')
        patch('Server.cs', 'Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)', 'Environment.CurrentDirectory')
        patch('Server.cs', 'readonly HttpClient http=new(){Timeout=', 'readonly HttpClient http=new(new ConflictHandler()){Timeout=')
        patch('Downloads.cs', 'readonly HttpClient client=new(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false})',
              'readonly HttpClient client=new(new QueueTestHandler())')
        shutil.copy2(HERE / 'OfflineQueueProbe.cs',tmp)
        (tmp / 'ConflictHandler.cs').write_text("""
namespace Luma;
sealed class ConflictHandler:DelegatingHandler{
    internal static volatile bool DropProgress,Dropped;
    internal static string? TargetDevice;
    public ConflictHandler():base(new HttpClientHandler()){}
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage message,CancellationToken token){
        if(DropProgress&&message.RequestUri!.AbsolutePath.EndsWith("/Sessions/Playing/Progress",StringComparison.OrdinalIgnoreCase)
            &&message.Headers.TryGetValues("Authorization",out var auth)&&TargetDevice!=null&&auth.Any(v=>v.Contains(TargetDevice,StringComparison.Ordinal))){
            Dropped=true;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
        }
        return base.SendAsync(message,token);
    }
}
""", encoding='utf8')
        patch('App.cs', 'public MainWindow(){', 'Mpv? probe;\n    public MainWindow(){')
        patch('App.cs', 'Closed+=(_,_)=>{page.Cancel();', HOOK + '\n        Closed+=(_,_)=>{page.Cancel();')
        patch('Player.cs', 'mpv=new(screen.Handle,local?"":api.Account.Token);', 'mpv=new(screen.Handle,local?"":api.Account.Token);probe=mpv;')

        sp.run([str(ROOT / '.tools/dotnet.exe'), 'build', str(tmp), '--source', str(ROOT / '.tools/feed')], check=True)
        exe = tmp / 'bin/Debug/net10.0-windows/win-x64/Luma.exe'
        code = (ROOT / 'tests/local.py').read_text(encoding='utf8')
        code = code[:code.index('CLIENT=')] + 'CLIENT=exe\n' + code[code.index('opener='):]
        ns = dict(globals(), exe=exe)
        exec(compile(code.replace('--verify-local', '--cross-device-sync').replace('timeout=90', 'timeout=180'), 'local-fixture', 'exec'), ns, ns)


if __name__ == '__main__':
    main()
