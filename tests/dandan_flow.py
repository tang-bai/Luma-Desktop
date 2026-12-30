"""Exercise the actual resolver, HTTP clients, parser and SQLite store against loopback only."""
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
from pathlib import Path
import shutil
import subprocess
import tempfile
import threading
from urllib.parse import parse_qs, urlsplit

ROOT = Path(__file__).resolve().parents[1]


class Fixture(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def reply(self, body, status=200):
        data = body if isinstance(body, bytes) else json.dumps(body).encode()
        self.send_response(status)
        self.send_header('Content-Length', str(len(data)))
        self.send_header('Content-Type', 'application/json')
        self.end_headers()
        self.wfile.write(data)

    def do_GET(self):
        try:
            self.respond()
        except (BrokenPipeError, ConnectionResetError, ConnectionAbortedError):
            pass
        except Exception as error:
            self.server.errors.append(str(error) or repr(error))
            self.send_error(500)

    def respond(self):
        url = urlsplit(self.path)
        params = parse_qs(url.query)
        if url.path == '/checkpoint':
            events = self.server.events[:]
            self.server.events.clear()
            return self.reply(events)
        if url.path.startswith('/jellyfin/'):
            assert 'test-jellyfin-token' in self.headers.get('Authorization', '')
            assert 'X-AppId' not in self.headers
            assert url.path == '/jellyfin/api/danmu/private-item/raw'
            self.server.events.append('jellyfin')
            return self.reply(b'<i><d p="3,1,25,16777215">plugin</d></i>')
        # The third-party source must not receive any server credentials or item identifiers.
        request = str(self.headers) + self.path
        for secret in ('test-jellyfin-token', 'private-user', 'private-item', 'private-device',
                       'private-name', 'private-app-secret', 'Authorization:', 'Cookie:'):
            assert secret not in request, 'unexpected private information sent'
        _, source, path = url.path.split('/', 2)
        assert source in ('first', 'backup', 'bad', 'empty', 'invalid', 'ambiguous', 'slow', 'fail')
        if source == 'first':
            assert self.headers.get('X-AppId') == 'mock-app' and self.headers.get('X-Signature')
        else:
            assert not self.headers.get('X-AppId')
        if path == 'api/v2/search/anime':
            assert params == {'keyword': ['漫游 & 故事']}
            self.server.events.append(source + '.search')
            if source == 'fail':
                return self.reply({}, 503)
            if source == 'slow':
                (self.server.work / 'started').touch()
                self.server.release.wait(8)
            rows = [dict(animeId=11, animeTitle='漫游 & 故事 第二季', year=2024),
                    dict(animeId=12, animeTitle='漫游 & 故事', year=2024)]
            if source == 'ambiguous':
                rows.append(dict(animeId=13, animeTitle='漫游 & 故事 第二季', year=2024))
            return self.reply(dict(animes=rows))
        if path == 'api/v2/bangumi/11':
            assert not params
            self.server.events.append(source + '.list')
            return self.reply(dict(bangumi=dict(episodes=[
                dict(episodeId=33, episodeTitle='特别篇', episodeNumber='SP03'),
                dict(episodeId=34, episodeTitle='第3话', episodeNumber='3'),
                dict(episodeId=35, episodeTitle='第4话', episodeNumber='4')])))
        assert path in ('api/v2/comment/34', 'api/v2/comment/35')
        flag = params['withRelated'][0]
        assert flag in ('true', 'false') and len(params) == 1
        episode = path.rsplit('/', 1)[1]
        event = f'{source}.{episode}.{flag}'
        self.server.events.append(event)
        if source == 'bad':
            return self.reply(b'<html>login required</html>')
        if source == 'invalid':
            return self.reply(dict(comments=[dict(p='NaN,1,16777215,1', m='invalid')]))
        if source == 'empty':
            return self.reply(dict(comments=[]))
        return self.reply(dict(comments=[dict(p='2.5,1,16777215,1', m=event)]))


PROGRAM = r'''
using System.Security.Cryptography;
namespace Luma;

static class FlowTest
{
    static void Check(bool ok,string step){
        if(!ok)throw new InvalidOperationException(step);
    }
    public static async Task Main(string[] args){
        string url=args[0];
        using var monitor=new HttpClient();
        async Task Expect(params string[] events){
            var seen=await monitor.GetFromJsonAsync<string[]>(url+"/checkpoint");
            Check(seen!=null&&events.SequenceEqual(seen),"Expected ["+string.Join(",",events)+"] saw ["+string.Join(",",seen??[])+"]");
        }
        var token=ProtectedData.Protect("test-jellyfin-token"u8.ToArray(),null,DataProtectionScope.CurrentUser);
        var account=new Account(url+"/jellyfin/","private-user","private-name",Convert.ToBase64String(token),"private-device");
        var item=JsonSerializer.Deserialize<Item>("""{"Id":"private-item","Type":"Episode","Name":"private-title","SeriesName":"漫游 & 故事","ParentIndexNumber":2,"IndexNumber":3,"ProductionYear":2024}""")!;
        var key=account.Key;
        var jf=new DandanEndpoint(Name:"服务器",Root:"");
        var first=new DandanEndpoint(Name:"首选",Root:url+"/first",AppId:"mock-app",Secret:"private-app-secret");
        DandanEndpoint Endpoint(string name)=>new(Name:name,Root:url+"/"+name);
        var backup=Endpoint("backup");
        var config=new DandanConfig(Sources:[first,backup,jf],Related:true,Remember:true,Online:true);
        Task<DandanResolver.Result?> Resolve(DandanConfig cfg,bool local=false,bool refresh=false,CancellationToken token=default,bool download=false)
            =>DandanResolver.Resolve(account,item,cfg,local,token,download:download,refresh:refresh);
        static string Text(DandanResolver.Result? value)=>DanmakuCue.Read(value!.Bytes,out _).Single().Text;
        var privateMode=config with{Online=false};
        Check(await Resolve(privateMode with{Sources=[first,backup]})==null,"no third-party consent");
        Check(await Resolve(config,local:true)==null,"cold offline");
        Check(await Resolve(config with{Sources=[first with{Enabled=false}]})==null,"disabled");
        await Expect();
        Check(Text(await Resolve(privateMode))=="plugin","Jellyfin still usable");
        Check(Text(await Resolve(config with{Sources=[jf,first]}))=="plugin","server priority");
        await Expect("jellyfin","jellyfin");

        var auto=await Resolve(config);
        Check(Text(auto)=="first.34.true"&&auto!.Source.Contains("首选")&&auto.Source.Contains("第3话"),"auto match");
        await Expect("first.search","first.list","first.34.true");
        Check((await DandanStore.Find(key,first.Root,item.Id))?.EpisodeId==34,"remembered auto match");
        Check(Text(await Resolve(config))=="first.34.true","cache hit");
        Check(Text(await Resolve(config,local:true,refresh:true))=="first.34.true","offline ignores refresh");
        Check(Text(await Resolve(privateMode))=="first.34.true","consent off permits cached data");
        await Expect();
        Check(Text(await Resolve(config,refresh:true))=="first.34.true","refresh uses match");
        Check(Text(await Resolve(config with{Related=false},download:true))=="first.34.false","separate related cache");
        Check(Text(await Resolve(config with{Related=false},local:true))=="first.34.false","offline related");
        await Expect("first.34.true","first.34.false");
        Check((await DandanStore.Stats(key)).Count==2,"related variants");
        await DandanStore.Remember(key,first.Root,item.Id,new(11,"手动选择",35,"第4话"));
        Check(Text(await Resolve(config))=="first.35.true","manual override");
        Check(Text(await Resolve(config with{Remember=false}))=="first.34.true","ignore remembered match");
        Check((await DandanStore.Find(key,first.Root,item.Id))?.EpisodeId==35,"do not overwrite while disabled");
        await Expect("first.35.true","first.search","first.list");
        await DandanStore.Write(key,first.Root,35,true,"{}"u8.ToArray());
        Check(await Resolve(config,local:true)==null,"corrupt offline");
        Check(Text(await Resolve(config))=="first.35.true","repair corrupt cache");
        await Expect("first.35.true");

        await DandanStore.Clear(key,true);
        foreach(var name in new[]{"empty","invalid","bad"}){
            try{await Resolve(config with{Sources=[Endpoint(name)]});throw new Exception("accepted invalid data");}
            catch(InvalidDataException){}
            Check(await DandanStore.Stats(key)==(0,0,0),"invalid response persisted");
            await Expect(name+".search",name+".list",name+".34.true");
        }
        var fallback=config with{Sources=[first with{Enabled=false},Endpoint("fail"),Endpoint("ambiguous"),Endpoint("invalid"),backup,jf]};
        Check(Text(await Resolve(fallback))=="backup.34.true","ordered fallback");
        await Expect("fail.search","ambiguous.search","invalid.search","invalid.list","invalid.34.true",
            "backup.search","backup.list","backup.34.true");
        Check((await DandanStore.Stats(key)).Matches==1,"only successful source remembered");
        Check(Text(await Resolve(config,local:true))=="backup.34.true","offline source fallback");
        await Expect();
        await DandanStore.Clear(key,true);
        var noMemory=config with{Remember=false};
        Check(Text(await Resolve(noMemory))=="first.34.true"&&(await DandanStore.Stats(key)).Matches==0,"opt out of match storage");
        Check(await Resolve(noMemory,local:true)==null,"no remembered item");
        await Expect("first.search","first.list","first.34.true");
        await DandanStore.Clear(key,true);
        using var cancel=new CancellationTokenSource();
        var pending=Resolve(config with{Sources=[Endpoint("slow"),backup,jf]},token:cancel.Token);
        for(int n=0;n<200&&!File.Exists("started");n++)await Task.Delay(20);
        Check(File.Exists("started"),"slow request not received");
        cancel.Cancel();
        try{await pending.WaitAsync(TimeSpan.FromSeconds(3));throw new Exception("ignored cancellation");}
        catch(OperationCanceledException){}
        try{await Resolve(config,token:cancel.Token);throw new Exception("ignored pre-cancel");}
        catch(OperationCanceledException){}
        await Expect("slow.search");
        Check(await DandanStore.Stats(key)==(0,0,0),"cancellation populated cache");
        Console.WriteLine("PASS automatic match, priority, fallback, privacy, offline, cache, refresh, related, manual override, invalid data, cancellation");
    }
}
'''


def run():
    with tempfile.TemporaryDirectory(dir=ROOT / '.tools', ignore_cleanup_errors=True) as tmp, \
            ThreadingHTTPServer(('127.0.0.1', 0), Fixture) as server:
        work = Path(tmp)
        for file in (ROOT / 'src').iterdir():
            if file.is_file():
                shutil.copyfile(file, work / file.name)

        def patch(name, old, new):
            file = work / name
            data = file.read_text(encoding='utf-8-sig')
            assert data.count(old) == 1, name
            file.write_text(data.replace(old, new), encoding='utf-8')

        patch('Server.cs', 'Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)',
              'AppContext.BaseDirectory')
        patch('Luma.csproj', '../.tools/mpv/', '../mpv/')
        patch('Luma.csproj', '<OutputType>WinExe</OutputType>',
              '<OutputType>Exe</OutputType><StartupObject>Luma.FlowTest</StartupObject>')
        (work / 'FlowTest.cs').write_text(PROGRAM, encoding='utf-8')
        server.events, server.errors, server.work = [], [], work
        server.release = threading.Event()
        threading.Thread(target=server.serve_forever, daemon=True).start()
        try:
            subprocess.run([ROOT / '.tools/dotnet.exe', 'build', work, '--self-contained',
                            '-p:NuGetAudit=false', '-p:UseSharedCompilation=false'], cwd=ROOT, check=True, timeout=90)
            subprocess.run([work/'bin/Debug/net10.0-windows/win-x64/Luma.exe',
                            f'http://127.0.0.1:{server.server_port}'], cwd=work, check=True, timeout=35)
        finally:
            server.release.set()
            server.shutdown()
            assert not server.errors, server.errors
        assert not server.events, server.events


if __name__ == '__main__':
    run()

