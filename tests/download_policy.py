"""Run the production permission reader and queue against a loopback server and disposable profile."""
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
import shutil
import subprocess
import tempfile
import threading

ROOT = Path(__file__).resolve().parents[1]
allowed = b'{"Policy":{"EnableContentDownloading":true}}'
denied = b'{"Id":"aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa","Policy":{"EnableContentDownloading":false}}'
cases = [allowed, b'{}', b'{"Policy":{}}', b'{"Policy":{"EnableContentDownloading":null}}',
         b'{"Id":"other","Policy":{"EnableContentDownloading":false}}', b'{', b'null',
         404, 500, denied, allowed]
requests = []


class Fixture(BaseHTTPRequestHandler):
    def do_GET(self):
        requests.append(self.path)
        status, body = 400, b''
        if self.path == '/prefix/Users/Me' and cases:
            result = cases.pop(0)
            if isinstance(result, int):
                status = result
            else:
                status, body = 200, result
        self.send_response(status)
        self.send_header('Content-Type', 'application/json')
        self.send_header('Content-Length', str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    do_POST = do_GET


CHECK = r'''
using System.Security.Cryptography;
namespace Luma;
static class PermissionCheck {
    static void Assert(bool ok,string description){
        if(!ok)throw new InvalidOperationException(description);
    }
    static async Task Main(string[] args){
        var secret=Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes("test"),null,DataProtectionScope.CurrentUser));
        var account=new Account(args[0],new string('a',32),"test",secret,"unit");
        var local=JsonSerializer.Deserialize<Item>("""{"Id":"11111111111111111111111111111111","Name":"fixture","Type":"Movie"}""")!;
        var dir=DownloadQueue.DirectoryFor(account);
        Directory.CreateDirectory(dir);
        string Stem(Item i)=>Path.Combine(dir,Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(i.Id))));
        File.WriteAllBytes(Stem(local)+".media",[1,2,3]);
        File.WriteAllText(Stem(local)+".json",JsonSerializer.Serialize(new{Entry=new DownloadEntry(local,DownloadState.Completed,3,3,null)}));
        var paused=local with {Id=new string('2',32)};
        File.WriteAllText(Stem(paused)+".json",JsonSerializer.Serialize(new{Entry=new DownloadEntry(paused,DownloadState.Paused,0,0,null)}));
        var vm=new LibraryViewModel();
        vm.Select(account);
        async Task Expect(DownloadAccess expected){
            await vm.LoadDownloadPolicy(vm.Api!,default);
            Assert(vm.DownloadPermission==expected && vm.CanDownload==(expected!=DownloadAccess.Denied),"permission "+expected);
        }
        await Expect(DownloadAccess.Allowed);
        var queue=vm.Downloads;
        async Task Attempt(char id){
            var item=local with {Id=new string(id,32)};
            Assert(queue.Enqueue(item),"enqueue");
            for(int n=0;n<200 && queue.Find(item.Id)?.State!=DownloadState.Failed;n++)await Task.Delay(25);
            Assert(queue.Find(item.Id)?.Error=="下载请求失败（HTTP 400）","preserve HTTP 400");
        }
        await Attempt('3');
        for(int i=0;i<8;i++)await Expect(DownloadAccess.Unknown);
        await Attempt('4');
        void Blocked(string reason){
            Assert(!vm.CanDownload,"blocked");
            try{queue.Enqueue(local with{Id=new string('5',32)});throw new InvalidOperationException("enqueue accepted");}
            catch(Exception e)when(e.Message==reason){}
            queue.Resume(new string('4',32));
            queue.Resume(paused.Id);
            Assert(queue.Find(new string('4',32))?.State==DownloadState.Failed,"retry");
            Assert(queue.Find(paused.Id)?.State==DownloadState.Paused,"resume");
            Assert(!queue.RefreshExtras(local.Id),"extras");
            Assert(File.Exists(queue.LocalPath(local.Id)),"keep local playback");
        }
        await Expect(DownloadAccess.Denied);
        Blocked(DownloadPolicy.Disabled);
        await vm.LoadDownloadPolicy(vm.Api!,new CancellationToken(true));
        Blocked(DownloadPolicy.Disabled);
        vm.UseOfflineDownloads();
        Blocked(DownloadPolicy.LocalOnly);
        queue.SavePosition(local.Id,100);
        await queue.SyncProgress();
        Assert(queue.Unsent==1,"offline sync");
        await queue.RemoveAsync(local.Id);
        Assert(queue.Find(local.Id)==null && !File.Exists(Stem(local)+".media"),"local deletion");
        await Expect(DownloadAccess.Allowed);
        var previous=vm.Api!;
        vm.Select(account with {User="other"});
        await vm.LoadDownloadPolicy(previous,default);
        Assert(vm.DownloadPermission==DownloadAccess.Unknown && vm.CanDownload,"new account");
        vm.StopDownloads();
        vm.Api?.Dispose();
        vm.Db.Dispose();
    }
}
'''


def run():
    with tempfile.TemporaryDirectory(dir=ROOT / '.tools',ignore_cleanup_errors=True) as tmp, ThreadingHTTPServer(('127.0.0.1', 0), Fixture) as server:
        work = Path(tmp)
        for name in ('*.cs', 'app.manifest', 'logo.png', 'luma.ico', 'packages.lock.json', 'Luma.csproj'):
            for source in (ROOT / 'src').glob(name):
                shutil.copyfile(source, work / source.name)
        def replace(name, old, new):
            file = work / name
            data = file.read_text(encoding='utf-8-sig')
            assert data.count(old) == 1, name
            file.write_text(data.replace(old, new), encoding='utf-8')
        replace('Server.cs', 'Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"LumaDesktop")',
                'Path.Combine(AppContext.BaseDirectory,"profile")')
        replace('Luma.csproj', '../.tools/mpv/', '../mpv/')
        replace('Luma.csproj', '<OutputType>WinExe</OutputType>', '<OutputType>Exe</OutputType><StartupObject>Luma.PermissionCheck</StartupObject>')
        (work / 'PermissionCheck.cs').write_text(CHECK, encoding='utf-8')
        threading.Thread(target=server.serve_forever, daemon=True).start()
        try:
            subprocess.run([ROOT / '.tools/dotnet.exe', 'run', '--project', work / 'Luma.csproj',
                            '-p:NuGetAudit=false', '-p:UseSharedCompilation=false', '--self-contained',
                            '--', f'http://127.0.0.1:{server.server_port}/prefix/'], cwd=ROOT, check=True, timeout=100)
        finally:
            server.shutdown()
        assert not cases
        assert [r for r in requests if r != '/prefix/Users/Me'] == [
            '/prefix/Items/' + digit * 32 + '/Download' for digit in '34'
        ], requests
        print('PASS allowed, denied, unknown, HTTP 400, offline, local file access, account isolation')


if __name__ == '__main__':
    run()


