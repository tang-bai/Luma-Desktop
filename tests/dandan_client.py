"""Isolated fake DandanPlay v2 API. Never opens the desktop app or its settings."""
import base64
import gzip
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import parse_qs, urlsplit

ROOT = Path(__file__).resolve().parents[1]
DOTNET = ROOT / ".tools/dotnet.exe"
KEY = "fixture-only"
errors = []


class Api(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def do_GET(self):
        try:
            self.respond()
        except (BrokenPipeError, ConnectionResetError, ConnectionAbortedError):
            pass
        except Exception as exc:
            errors.append(repr(exc))
            self.send_error(500)

    def reply(self, code=200, obj=None, **headers):
        body = obj if isinstance(obj, bytes) else json.dumps(obj).encode()
        self.send_response(code)
        for key, value in headers.items():
            self.send_header(key.replace("_", "-"), value)
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def respond(self):
        url = urlsplit(self.path)
        path = url.path.removeprefix("/proxy/test")
        params = parse_qs(url.query)
        assert not any(x in self.headers for x in ("Cookie", "Authorization", "X-AppSecret"))
        assert KEY not in str(self.headers) + self.path
        if path != url.path:
            assert self.headers["X-AppId"] == "mock"
            stamp = self.headers["X-Timestamp"]
            assert abs(time.time() - int(stamp)) < 10
            payload = ("mock" + stamp + path + KEY).encode()
            expected = base64.b64encode(hashlib.sha256(payload).digest()).decode()
            assert self.headers["X-Signature"] == expected
        else:
            assert not any(k in self.headers for k in ("X-AppId", "X-Signature", "X-Timestamp"))
        if path == "/api/v2/search/anime":
            keyword = params["keyword"][0]
            assert len(params) == 1
            if keyword == "forbidden":
                return self.reply(403, KEY)
            if keyword == "busy":
                return self.reply(429)
            if keyword == "business":
                return self.reply(obj=dict(success=False, errorCode=1, errorMessage=KEY))
            if keyword == "broken":
                return self.reply(obj=b"<html/>")
            if keyword == "huge":
                return self.reply(obj=gzip.compress(b"x" * 5000000), Content_Encoding="gzip")
            if keyword == "slow":
                time.sleep(2)
                return self.reply(obj={})
            assert keyword == "天空 & +? #"
            return self.reply(obj=dict(success=True, animes=[
                dict(animeId="1234", animeTitle="天空", typeDescription="电视", startDate="2021-01-02"),
                dict(animeId=1234, animeTitle="duplicate"), {}, None]))
        if path == "/api/v2/bangumi/1234":
            return self.reply(obj=dict(bangumi=dict(episodes=[
                dict(episodeId=9876543210, episodeTitle="剧集", episodeNumber="SP1"),
                dict(episodeId="2", episodeNumber=2)])))
        if path == "/api/v2/comment/9876543210":
            assert params == {"withRelated": ["true"]}
            return self.reply(302, Location="/cache", Set_Cookie="test=value; Path=/")
        if path == "/api/v2/comment/2":
            assert params == {"withRelated": ["false"]}
            return self.reply(obj=dict(comments=[]))
        if path == "/api/v2/comment/3":
            return self.reply(302, Location="http://localhost:%s/cache" % self.server.server_port)
        if path in ("/api/v2/comment/4", "/loop"):
            return self.reply(302, Location="/loop")
        if path == "/cache":
            return self.reply(obj=dict(comments=[{"p": "1.20,1,16777215,42", "m": "弹幕"}]))
        raise AssertionError("unexpected route")


PROGRAM = r"""
using Luma;
using System.Text.Json;
static void Check(bool ok){if(!ok)throw new Exception("check failed");}
static async Task Reject(Func<Task> run,string contains=""){
    try{await run();throw new Exception("unexpected success");}
    catch(InvalidDataException e){Check(e.Message.Contains(contains)&&!e.Message.Contains("fixture-only"));}
}
var root=args[0];
Check(DandanClient.Normalize(root+"/proxy/test/api/v2/")==root+"/proxy/test");
foreach(var input in new[]{"", "file:///x", "https://me@host",root+"/?key=5",root+"/#x",
    root+"/%2e%2e/path",root+"/abc%2fhi",root+"/%252e%252e","http://api.dandanplay.net"})
    await Reject(()=>Task.FromResult(DandanClient.Normalize(input)));
await Reject(()=>Task.FromResult(new DandanClient("https://api.dandanplay.net")));
await Reject(()=>Task.FromResult(new DandanClient(root,"mock")));
await Reject(()=>Task.FromResult(new DandanClient("http://example.org","mock","fixture-only")));
var api=new DandanClient(root+"/proxy/test/api/v2/","mock","fixture-only");
var anon=new DandanClient(root);
foreach(var service in new[]{api,anon}){
    var anime=(await service.Search(" 天空 & +? # ",default)).Single();
    Check(anime==new DandanAnime(1234,"天空","电视",2021));
    var episodes=await service.Episodes(anime.Id,default);
    Check(episodes.Length==2&&episodes[0]==new DandanEpisode(9876543210,"剧集","SP1")&&episodes[1].Number=="2");
    using var json=JsonDocument.Parse(await service.Comments(episodes[0].Id,true,default));
    Check(json.RootElement.GetProperty("comments")[0].GetProperty("m").GetString()=="弹幕");
    using var empty=JsonDocument.Parse(await service.Comments(2,false,default));
    Check(empty.RootElement.GetProperty("comments").GetArrayLength()==0);
}
Console.WriteLine("PASS search, episodes, related comments, signed proxy, anonymous, cookie-free unsigned CDN");
foreach(var (keyword,message) in new[]{("forbidden","验证失败"),("busy","频繁"),("business","权限"),
    ("broken","无法识别"),("huge","4 MB"),("","作品名称")})
    await Reject(()=>api.Search(keyword,default),message);
foreach(var id in new[]{3,4})await Reject(()=>api.Comments(id,true,default),"跳转");
await Reject(()=>api.Episodes(0,default));
using var cancel=new CancellationTokenSource(150);
try{await api.Search("slow",cancel.Token);throw new Exception("cancel failed");}
catch(OperationCanceledException) when(cancel.IsCancellationRequested){}
Console.WriteLine("PASS URL validation, rejection of redirects, error handling, decompression limit, cancellation");
"""


def main():
    with tempfile.TemporaryDirectory(dir=ROOT / ".tools") as tmp:
        work = Path(tmp)
        shutil.copyfile(ROOT / "src/DandanClient.cs", work / "DandanClient.cs")
        (work / "Program.cs").write_text(PROGRAM, encoding="utf8")
        (work / "Probe.csproj").write_text(
            '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework>'
            '<OutputType>Exe</OutputType><ImplicitUsings>enable</ImplicitUsings>'
            '<Nullable>enable</Nullable></PropertyGroup></Project>', encoding="utf8")
        subprocess.run([DOTNET, "build", "--source", ROOT / ".tools/feed", "-warnaserror"],
                       cwd=work, check=True, timeout=60)
        with ThreadingHTTPServer(("127.0.0.1", 0), Api) as server:
            threading.Thread(target=server.serve_forever, daemon=True).start()
            try:
                result = subprocess.run([DOTNET, "bin/Debug/net10.0/Probe.dll",
                                         f"http://127.0.0.1:{server.server_port}"],
                                        cwd=work, timeout=30, env={**os.environ, "NO_PROXY": "*"})
                assert not errors, errors
                result.check_returncode()
            finally:
                server.shutdown()


if __name__ == "__main__":
    main()
