"""Reverse-proxy subpath, weak-network, hard-disconnect, and browse-outage recovery test.

Run python tests/network_recovery.py on Windows. Add --https for a TLS proxy
using an ephemeral certificate authority scoped to the disposable test process.
Add --hls-drop to exercise interrupted HLS segments instead of direct playback.
"""
from __future__ import annotations

from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from urllib import error, parse, request
import http.client
import json
import os
import secrets
import shutil
import socket
import ssl
import subprocess as sp
import sys
import tempfile
import threading
import time

HERE = Path(__file__).resolve().parent
ROOT = next(p for p in HERE.parents if (p / "src/Luma.csproj").exists())
JF = ROOT / ".tools/j2/jellyfin"

HOP_BY_HOP = frozenset(
    {
        "connection",
        "keep-alive",
        "proxy-authenticate",
        "proxy-authorization",
        "te",
        "trailers",
        "transfer-encoding",
        "upgrade",
    }
)
WEAK_LATENCY_S = 0.25
WEAK_RATE_BPS = 350 * 1024  # ~350 KB/s
CHUNK_SIZE = 16384


def free_port() -> int:
    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as s:
        s.bind(("127.0.0.1", 0))
        return s.getsockname()[1]


def rewrite_location(value: str, jf_port: int, proxy_port: int, scheme: str) -> str:
    low = value.lower()
    if value.startswith("/"):
        if low.startswith("/jellyfin/") or low == "/jellyfin":
            return value
        return "/jellyfin" + value
    jf_prefix = f"http://127.0.0.1:{jf_port}"
    if low.startswith(jf_prefix.lower()):
        rest = value[len(jf_prefix) :]
        if not rest:
            return f"{scheme}://127.0.0.1:{proxy_port}/jellyfin/"
        rest_low = rest.lower()
        if rest_low.startswith("/jellyfin/") or rest_low == "/jellyfin":
            return f"{scheme}://127.0.0.1:{proxy_port}{rest}"
        if rest.startswith("/"):
            return f"{scheme}://127.0.0.1:{proxy_port}/jellyfin{rest}"
    return value


class ProxyState:
    def __init__(self, jf_port: int, proxy_port: int) -> None:
        self.jf_port = jf_port
        self.proxy_port = proxy_port
        self.lock = threading.Lock()
        self.mode = "normal"
        self.active_video_sockets: set[socket.socket] = set()
        self.partial_segments: set[socket.socket] = set()
        self.segments_cut = 0
        self.total_requests = 0
        self.video_requests = 0
        self.double_prefix_requests = 0
        self.double_prefix_paths: list[str] = []
        self.non_prefix_requests = 0
        self.non_prefix_paths: list[str] = []
        self.offline_rejected = 0
        self.sockets_killed = 0
        self.bytes_forwarded = 0
        self.by_mode: dict[str, int] = {"normal": 0, "weak": 0, "offline": 0}

    def set_mode(self, new_mode: str) -> int:
        to_kill: list[socket.socket] = []
        with self.lock:
            self.mode = new_mode
            if new_mode == "offline":
                to_kill = list(self.active_video_sockets)
                self.segments_cut += len(self.partial_segments & self.active_video_sockets)
                self.active_video_sockets.clear()
                self.sockets_killed += len(to_kill)
        for sock in to_kill:
            try:
                sock.shutdown(socket.SHUT_RDWR)
            except OSError:
                pass
            try:
                sock.close()
            except OSError:
                pass
        return len(to_kill)

    def snapshot(self) -> dict:
        with self.lock:
            return {
                "mode": self.mode,
                "active_video_sockets": len(self.active_video_sockets),
                "partial_segments": len(self.partial_segments),
                "segments_cut": self.segments_cut,
                "total_requests": self.total_requests,
                "video_requests": self.video_requests,
                "double_prefix_requests": self.double_prefix_requests,
                "double_prefix_paths": list(self.double_prefix_paths),
                "non_prefix_requests": self.non_prefix_requests,
                "non_prefix_paths": list(self.non_prefix_paths),
                "offline_rejected": self.offline_rejected,
                "sockets_killed": self.sockets_killed,
                "bytes_forwarded": self.bytes_forwarded,
                "by_mode": dict(self.by_mode),
            }

    def record_request(self, raw_path: str, is_video: bool) -> str:
        with self.lock:
            current = self.mode
            self.total_requests += 1
            self.by_mode[current] = self.by_mode.get(current, 0) + 1
            if is_video:
                self.video_requests += 1
            if "/jellyfin/jellyfin" in raw_path.lower():
                self.double_prefix_requests += 1
                if len(self.double_prefix_paths) < 20:
                    self.double_prefix_paths.append(raw_path.partition("?")[0])
            return current

    def record_non_prefix(self, raw_path: str) -> None:
        with self.lock:
            self.non_prefix_requests += 1
            if len(self.non_prefix_paths) < 20:
                self.non_prefix_paths.append(raw_path.partition("?")[0])

    def record_offline_reject(self) -> None:
        with self.lock:
            self.offline_rejected += 1

    def add_bytes(self, n: int) -> None:
        with self.lock:
            self.bytes_forwarded += n

    def get_mode(self) -> str:
        with self.lock:
            return self.mode

    def register_video_sockets(self, *socks: socket.socket | None) -> bool:
        with self.lock:
            if self.mode == "offline":
                return False
            for s in socks:
                if s is not None:
                    self.active_video_sockets.add(s)
            return True

    def unregister_video_sockets(self, *socks: socket.socket | None) -> None:
        with self.lock:
            for s in socks:
                if s is not None:
                    self.active_video_sockets.discard(s)
                    self.partial_segments.discard(s)


def make_proxy_handler(state: ProxyState):
    class ReverseProxyHandler(BaseHTTPRequestHandler):
        protocol_version = "HTTP/1.1"

        def log_message(self, format: str, *args) -> None:  # noqa: A002
            pass

        def _send_json(self, code: int, payload: dict) -> None:
            data = json.dumps(payload).encode("utf-8")
            self.send_response(code)
            self.send_header("Content-Type", "application/json")
            self.send_header("Content-Length", str(len(data)))
            self.send_header("Connection", "close")
            self.end_headers()
            self.wfile.write(data)
            self.close_connection = True

        def _send_503(self) -> None:
            state.record_offline_reject()
            try:
                self.send_response(503, "Service Unavailable")
                self.send_header("Content-Type", "text/plain")
                self.send_header("Content-Length", "0")
                self.send_header("Connection", "close")
                self.end_headers()
            except OSError:
                pass
            self.close_connection = True

        def _handle_ctrl(self, parsed: parse.SplitResult) -> None:
            if parsed.path == "/__ctrl/mode":
                qs = parse.parse_qs(parsed.query)
                new_mode = (qs.get("m") or [""])[0]
                if new_mode not in ("normal", "weak", "offline", "hold"):
                    self._send_json(400, {"error": "invalid mode"})
                    return
                killed = state.set_mode(new_mode)
                self._send_json(200, {"mode": new_mode, "killed": killed})
                return
            if parsed.path == "/__ctrl/stats":
                self._send_json(200, state.snapshot())
                return
            self._send_json(404, {"error": "unknown ctrl endpoint"})

        def _read_body(self) -> bytes | None:
            te = self.headers.get("Transfer-Encoding", "").lower()
            if "chunked" in te:
                chunks: list[bytes] = []
                while True:
                    line = self.rfile.readline()
                    if not line:
                        break
                    size = int(line.split(b";", 1)[0].strip(), 16)
                    if size == 0:
                        while True:
                            trailer = self.rfile.readline()
                            if not trailer or trailer in (b"\r\n", b"\n"):
                                break
                        break
                    chunks.append(self.rfile.read(size))
                    self.rfile.read(2)  # trailing CRLF
                return b"".join(chunks)
            cl = self.headers.get("Content-Length")
            if cl is not None:
                length = int(cl)
                return self.rfile.read(length) if length > 0 else b""
            return None

        def _proxy(self) -> None:
            parsed = parse.urlsplit(self.path)
            if parsed.path.startswith("/__ctrl/"):
                self._handle_ctrl(parsed)
                return

            if "/jellyfin/jellyfin" in self.path.lower():
                print(f"PROXY ERROR double prefix: {parsed.path}", flush=True)

            if not (parsed.path == "/jellyfin" or parsed.path.startswith("/jellyfin/")):
                state.record_request(self.path, "/videos/" in parsed.path.lower())
                state.record_non_prefix(self.path)
                print(f"PROXY WARN non-prefixed path: {parsed.path}", flush=True)
                self._send_json(404, {"error": "missing /jellyfin prefix"})
                return

            # Split raw path and query so percent-encoding stays intact.
            raw_path, sep, raw_query = self.path.partition("?")
            stripped = raw_path[len("/jellyfin") :] or "/"
            while stripped.startswith("//"):
                stripped = stripped[1:]
            upstream_path = f"{stripped}{sep}{raw_query}" if sep else stripped
            is_video = "/videos/" in stripped.lower()
            segment = is_video and stripped.lower().endswith((".ts", ".m4s"))

            mode = state.record_request(self.path, is_video)
            if mode == "offline":
                self._send_503()
                return

            if mode == "weak":
                end_wait = time.monotonic() + WEAK_LATENCY_S
                while True:
                    if state.get_mode() == "offline":
                        self._send_503()
                        return
                    rem = end_wait - time.monotonic()
                    if rem <= 0:
                        break
                    time.sleep(min(0.05, rem))

            body = self._read_body()
            conn_tokens = {
                t.strip().lower()
                for t in self.headers.get("Connection", "").split(",")
                if t.strip()
            }
            out_headers: dict[str, str] = {}
            for k, v in self.headers.items():
                kl = k.lower()
                if kl in HOP_BY_HOP or kl in conn_tokens or kl in ("host", "content-length"):
                    continue
                out_headers[k] = v
            if body is not None:
                out_headers["Content-Length"] = str(len(body))
            out_headers["X-Forwarded-Prefix"] = "/jellyfin"
            out_headers["X-Forwarded-Host"] = f"127.0.0.1:{state.proxy_port}"
            out_headers["X-Forwarded-Proto"] = "https" if isinstance(self.connection, ssl.SSLSocket) else "http"
            out_headers["Connection"] = "close"

            conn: http.client.HTTPConnection | None = None
            upstream_sock: socket.socket | None = None
            client_sock = self.connection
            try:
                conn = http.client.HTTPConnection("127.0.0.1", state.jf_port, timeout=30)
                conn.connect()
                upstream_sock = conn.sock
                if is_video and not state.register_video_sockets(client_sock, upstream_sock):
                    self._send_503()
                    return
                if not is_video and state.get_mode() == "offline":
                    self._send_503()
                    return

                conn.putrequest(self.command, upstream_path, skip_accept_encoding=True)
                for k, v in out_headers.items():
                    conn.putheader(k, v)
                conn.endheaders(body)

                resp = conn.getresponse()
                resp_conn_tokens = {
                    t.strip().lower()
                    for t in (resp.getheader("Connection") or "").split(",")
                    if t.strip()
                }
                content_length = resp.getheader("Content-Length")
                no_body = (
                    self.command == "HEAD"
                    or resp.status in (204, 304)
                    or 100 <= resp.status < 200
                )
                use_chunked = (content_length is None) and not no_body

                self.send_response(resp.status, resp.reason)
                for k, v in resp.getheaders():
                    kl = k.lower()
                    if kl in HOP_BY_HOP or kl in resp_conn_tokens:
                        continue
                    if kl == "location":
                        v = rewrite_location(v, state.jf_port, state.proxy_port, out_headers["X-Forwarded-Proto"])
                    self.send_header(k, v)
                if use_chunked:
                    self.send_header("Transfer-Encoding", "chunked")
                self.send_header("Connection", "close")
                self.end_headers()
                self.close_connection = True

                if no_body:
                    return

                start_t = time.monotonic()
                sent = 0
                throttle = mode == "weak" and is_video
                while True:
                    if is_video and state.get_mode() == "offline":
                        break
                    chunk = resp.read(CHUNK_SIZE)
                    if not chunk:
                        if use_chunked:
                            self.wfile.write(b"0\r\n\r\n")
                            self.wfile.flush()
                        break
                    # Leave real segment bytes unsent until the controller cuts the socket.
                    hold = segment and mode == "hold" and 200 <= resp.status < 300 and len(chunk)>1
                    if hold:
                        chunk = chunk[:len(chunk)//2]
                    if use_chunked:
                        self.wfile.write(f"{len(chunk):x}\r\n".encode("ascii"))
                        self.wfile.write(chunk)
                        self.wfile.write(b"\r\n")
                    else:
                        self.wfile.write(chunk)
                    self.wfile.flush()
                    n = len(chunk)
                    sent += n
                    state.add_bytes(n)
                    if hold:
                        with state.lock:
                            state.partial_segments.add(client_sock)
                        while state.get_mode() == "hold":
                            time.sleep(.05)
                        break

                    if throttle:
                        expected = sent / WEAK_RATE_BPS
                        while True:
                            if state.get_mode() == "offline":
                                break
                            delay = expected - (time.monotonic() - start_t)
                            if delay <= 0:
                                break
                            time.sleep(min(0.05, delay))
            except (
                BrokenPipeError,
                ConnectionResetError,
                ConnectionAbortedError,
                TimeoutError,
                OSError,
                http.client.HTTPException,
            ):
                self.close_connection = True
            finally:
                if is_video:
                    state.unregister_video_sockets(client_sock, upstream_sock)
                if conn is not None:
                    try:
                        conn.close()
                    except OSError:
                        pass

        do_GET = _proxy
        do_POST = _proxy
        do_PUT = _proxy
        do_DELETE = _proxy
        do_HEAD = _proxy
        do_OPTIONS = _proxy
        do_PATCH = _proxy

    return ReverseProxyHandler


HOOK = r"""
        Opened+=async(_,_)=>{
            try{
                var args=Environment.GetCommandLineArgs();
                var proxyUrl=args[2];
                var ctrlUrl=args[3];
                var password=Environment.GetEnvironmentVariable("LUMA_TEST_PASSWORD")!;
                using var ctrl=new HttpClient(ctrlUrl.StartsWith("https:")?TestTrust.Handler():new HttpClientHandler{UseProxy=false}){Timeout=TimeSpan.FromSeconds(10)};
                async Task SetMode(string mode){
                    using var r=await ctrl.GetAsync(ctrlUrl+"mode?m="+mode);
                    r.EnsureSuccessStatusCode();
                }
                async Task<JsonElement> GetStats(){
                    using var r=await ctrl.GetAsync(ctrlUrl+"stats");
                    r.EnsureSuccessStatusCode();
                    return await r.Content.ReadFromJsonAsync<JsonElement>();
                }
                void Log(string s)=>File.AppendAllText("result.log",s+"\n");
                async Task Wait(Func<bool> condition,string step,int maxTicks=300){
                    for(int i=0;i<maxTicks;i++){
                        if(condition())return;
                        await Task.Delay(100);
                    }
                    throw new Exception(step);
                }
                bool HasText(Visual root,string needle)=>
                    Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(root)
                        .OfType<TextBlock>().Any(x=>x.Text?.Contains(needle)==true);
                Button? FindBtnByName(Visual root,string name)=>
                    Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(root)
                        .OfType<Button>().FirstOrDefault(b=>b.Name==name);
                Button? FindBtnByContent(Visual root,string text)=>
                    Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(root)
                        .OfType<Button>().FirstOrDefault(b=>b.Content?.ToString()==text);
                var windows=((IClassicDesktopStyleApplicationLifetime)Application.Current!.ApplicationLifetime!).Windows;
                Window Dialog()=>windows.Single(w=>w!=this&&w.Title!="Luma controls");
                Window Hud()=>windows.Single(w=>w.Title=="Luma controls");
                void Press(Key key,KeyModifiers modifiers=KeyModifiers.None){
                    var ev=new KeyEventArgs{RoutedEvent=KeyDownEvent,Key=key,KeyModifiers=modifiers};
                    Hud().RaiseEvent(ev);
                    if(!ev.Handled)throw new Exception("unhandled "+key);
                }
                double ParseClock(){
                    var text=Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(Hud())
                        .OfType<TextBlock>().Select(t=>t.Text)
                        .FirstOrDefault(t=>t!=null&&t.Contains("  /  "));
                    if(text==null)return 0;
                    var left=text.Split("  /  ")[0].Trim();
                    var parts=left.Split(':').Select(int.Parse).ToArray();
                    return parts.Length switch{
                        2=>parts[0]*60+parts[1],
                        3=>parts[0]*3600+parts[1]*60+parts[2],
                        _=>0
                    };
                }
                void AssertNoTokenQuery(string rawUrl){
                    var u=new Uri(rawUrl);
                    foreach(var part in u.Query.TrimStart('?').Split('&',StringSplitOptions.RemoveEmptyEntries)){
                        var key=Uri.UnescapeDataString(part.Split('=',2)[0]).ToLowerInvariant();
                        if(key is "api_key" or "apikey" or "access_token" or "token" or "x-emby-token" or "x-mediabrowser-token")
                            throw new Exception("unexpected token query param: "+key);
                    }
                }
                void AssertProxyPrefix(string rawUrl,string label){
                    if(!rawUrl.StartsWith(proxyUrl,StringComparison.OrdinalIgnoreCase))
                        throw new Exception($"{label} does not start with proxy prefix: {rawUrl.Split('?')[0]}");
                    if(rawUrl.Contains("/jellyfin/jellyfin",StringComparison.OrdinalIgnoreCase))
                        throw new Exception($"{label} contains /jellyfin/jellyfin");
                }

                // 1. Reverse proxy subpath & HLS
                if(proxyUrl.StartsWith("https:")){
                    using var invalid=new HttpClient(new HttpClientHandler{UseProxy=false});
                    try{
                        await invalid.GetAsync(proxyUrl+"System/Info/Public");
                        throw new Exception("accepted untrusted test root");
                    }catch(HttpRequestException e) when(e.HttpRequestError==HttpRequestError.SecureConnectionError){}
                    using var wrongHost=new HttpClient(TestTrust.Handler());
                    try{
                        await wrongHost.GetAsync(proxyUrl.Replace("127.0.0.1","localhost")+"System/Info/Public");
                        throw new Exception("accepted bad hostname");
                    }catch(HttpRequestException e) when(e.HttpRequestError==HttpRequestError.SecureConnectionError){}
                    Log("PASS  TLS rejects untrusted CA and invalid hostname");
                }
                var account=await Server.Login(proxyUrl,"LumaSmoke",password);
                AssertProxyPrefix(account.Root,"account.Root");
                vm.Select(account);
                foreach(var sample in new[]{"Videos/a","/Videos/a","jellyfin/Videos/a","/jellyfin/Videos/a",proxyUrl+"Videos/a"})
                    if(Api.LocalUrl(sample)!=proxyUrl+"Videos/a")throw new Exception("proxy normalization");
                foreach(var bad in new[]{"//example.org/path","https://example.org/path","../api","%2E%2E/secret","Videos/%252e%252e/a","Videos/a%2fb","Videos/a%5Cb","/../other"}){
                    bool rejected=false;
                    try{Api.LocalUrl(bad);}catch{rejected=true;}
                    if(!rejected)throw new Exception("unsafe path accepted");
                }
                Log("PASS  Proxy path normalization and origin restrictions");
                vm.Libraries=await Api.List($"Users/{Api.U}/Views");
                var movie=(await Api.List(Api.Query("IncludeItemTypes=Movie"))).Single();
                movie=await Api.Detail(movie.Id);

                var direct=await Api.Resolve(movie,0);
                if(direct.Transcode)throw new Exception("expected DirectPlay for rate=0");
                AssertProxyPrefix(direct.Url,"direct.Url");
                AssertNoTokenQuery(direct.Url);

                var hls=await Api.Resolve(movie,2,true);
                if(!hls.Transcode)throw new Exception("expected Transcode for forced 2 Mbps HLS");
                AssertProxyPrefix(hls.Url,"hls.Url");
                try{
                    using var hlsPlayer=new Mpv(IntPtr.Zero,account.Token,true);
                    hlsPlayer.Cmd("loadfile",hls.Url,"replace","-1","start=0");
                    bool hlsLoaded=false;
                    bool hlsOk=false;
                    for(int n=0;n<300;n++){
                        var ev=hlsPlayer.Poll();
                        hlsLoaded|=ev.ready;
                        if(ev.end!=null)throw new Exception("HLS proxy decode ended early: "+ev.end);
                        if(hlsLoaded&&hlsPlayer.Num("time-pos")>.2&&hlsPlayer.Num("width")>0){
                            hlsOk=true;
                            break;
                        }
                        await Task.Delay(100);
                    }
                    if(!hlsOk)throw new Exception("HLS proxy decode timed out");
                }finally{
                    await Api.StopEncoding(hls);
                }
                var s1=await GetStats();
                if(s1.GetProperty("double_prefix_requests").GetInt32()!=0)
                    throw new Exception("double prefix detected after step 1");
                Log("PASS  Reverse proxy subpath (/jellyfin/), no direct-play token query, and 2 Mbps HLS decode");

                // 2. Weak network playback
                await SetMode("weak");
                probe=null;
                probePlan=null;
                bool dropHls=args.Contains("--hls-drop");
                vm.Db.Put("video-enhancement:"+account.Key,"Fsr");
                if(dropHls)vm.Db.Put("rate:"+account.Key,"2");
                var run=Play(movie);
                await Wait(()=>probe!=null&&probe.Num("time-pos")>.5,"weak network startup",400);
                if(probePlan==null||probePlan.Transcode!=dropHls)
                    throw new Exception("wrong playback method in weak network");
                var playback=probe!;
                void CheckCache(string stage){
                    var forward=playback.Num("demuxer-max-bytes")/1048576;
                    var back=playback.Num("demuxer-max-back-bytes")/1048576;
                    var seconds=playback.Num("cache-secs");
                    if(forward!=(dropHls?40:150)||back!=(dropHls?12:50)||(dropHls&&seconds!=60))
                        throw new Exception($"wrong {stage} cache limits: {forward}/{back} MiB, {seconds}s");
                    Log($"PASS  {stage} {probePlan?.Method} cache limits {forward}/{back} MiB");
                }
                CheckCache("initial");
                await Wait(()=>playback.Get("vo-passes").Contains("(RCAS)"),"FSR after startup");
                var player=Dialog();
                double weakStart=playback.Num("time-pos");
                var speeds=new List<string>();
                for(int k=0;k<3;k++){
                    await Task.Delay(2000);
                    var retryVis=FindBtnByName(Hud(),"RetryPlayback") is {IsEffectivelyVisible:true};
                    if(retryVis)throw new Exception("unexpected RetryPlayback during weak network");
                    var cs=playback.Num("cache-speed")/1024;
                    speeds.Add($"{cs:F1}KB/s");
                }
                double weakEnd=playback.Num("time-pos");
                if(weakEnd<weakStart+2.5)
                    throw new Exception($"weak network playback stalled: start={weakStart:F2} end={weakEnd:F2}");
                Log($"PASS  Weak network playback advanced {weakStart:F1}s -> {weakEnd:F1}s (cache-speed: {string.Join(", ",speeds)})");

                // 3. Mid-playback hard disconnect & retry recovery
                if(playback.Num("time-pos")<=20){
                    playback.Cmd("seek","22","absolute+exact");
                    await Wait(()=>playback.Num("time-pos")>20,"seek past 20s before disconnect",300);
                }
                await Wait(()=>ParseClock()>=20,"clock sync past 20s before disconnect",50);
                double beforeDrop=playback.Num("time-pos");
                if(dropHls){
                    if(playback.Num("width")<=0)throw new Exception("missing decoded HLS frame");
                    await SetMode("hold");
                    for(int i=0;i<150;i++){
                        if((await GetStats()).GetProperty("partial_segments").GetInt32()>0)break;
                        await Task.Delay(100);
                    }
                }
                await SetMode("offline");
                if(dropHls){
                    if((await GetStats()).GetProperty("segments_cut").GetInt32()<1)
                        throw new Exception("no partial HLS segment was interrupted");
                    Log($"Cut an active HLS segment at {playback.Num("time-pos"):F1}s");
                    Press(Key.Right,KeyModifiers.Shift);
                }else{
                    Press(Key.Right);
                    await Wait(()=>HasText(Hud(),"进度同步暂时中断"),"progress sync interruption warning",150);
                    Log($"Observed progress warning at time={beforeDrop:F1}s");
                    playback.Cmd("seek","260","absolute+exact");
                }
                await Wait(()=>FindBtnByName(Hud(),"RetryPlayback") is {IsEffectivelyVisible:true},
                    "RetryPlayback visible after offline disconnect",450);
                if(probePlan?.Transcode!=dropHls)
                    throw new Exception("player switched playback method on disconnect");
                var stageText=Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(Hud())
                    .OfType<TextBlock>().FirstOrDefault(t=>t.Name=="PlaybackStage")?.Text??"";
                double interruptedClock=ParseClock();
                if(interruptedClock<15)
                    throw new Exception($"interrupted position reset too low: {interruptedClock:F1}s (stage={stageText})");
                Log($"Observed disconnect UI stage='{stageText}' clock={interruptedClock:F1}s method={probePlan?.Method}");

                await SetMode("normal");
                if(!stageText.Contains("重连"))throw new Exception("missing reconnect countdown");
                var interruptedSession=probePlan?.Session;
                await Wait(()=>FindBtnByName(Hud(),"RetryPlayback") is not {IsEffectivelyVisible:true}
                    &&probePlan?.Session!=interruptedSession&&playback.Num("time-pos")>15,"automatic recovery",350);
                if(probePlan?.Transcode!=dropHls)
                    throw new Exception("player switched playback method after retry");
                CheckCache("reconnected");
                double afterRetryStart=playback.Num("time-pos");
                if(Math.Abs(afterRetryStart-interruptedClock)>(dropHls?5:20))
                    throw new Exception($"resumed position mismatch: resumed={afterRetryStart:F1}s interrupted={interruptedClock:F1}s");
                await Task.Delay(3500);
                double afterRetryEnd=playback.Num("time-pos");
                await Wait(()=>playback.Get("vo-passes").Contains("(RCAS)"),"FSR after recovery");
                Log("PASS  FSR active before and after reconnect");
                if(afterRetryEnd<afterRetryStart+1.5)
                    throw new Exception($"playback stalled after retry: start={afterRetryStart:F1}s end={afterRetryEnd:F1}s");
                player.Close();
                await run;
                double serverProgress=(await Api.Detail(movie.Id)).Start/1e7;
                if(serverProgress<15||Math.Abs(serverProgress-afterRetryEnd)>15)
                    throw new Exception($"server progress mismatch: server={serverProgress:F1}s client={afterRetryEnd:F1}s");
                Log($"PASS  Offline disconnect, automatic recovery ({interruptedClock:F1}s -> {afterRetryEnd:F1}s), Jellyfin progress {serverProgress:F1}s");
                if(dropHls){
                    if((await GetStats()).GetProperty("non_prefix_requests").GetInt32()!=0)
                        throw new Exception("prefix bypass");
                    Environment.Exit(0);
                }

                // 4. A cancelled countdown must never run later or regain focus.
                await SetMode("offline");
                probe=null;
                var outage=Play(movie);
                await Wait(()=>probe!=null&&HasText(Hud(),"重连（1/3）"),"retry countdown");
                void Click(string name){
                    var button=FindBtnByName(Hud(),name);
                    if(button is not {IsEffectivelyVisible:true,IsEnabled:true})throw new Exception("unavailable "+name);
                    button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                }
                Click("CancelPlayback");
                await Task.Delay(2500);
                if(!HasText(Hud(),"已取消播放"))throw new Exception("stale retry fired");
                Click("RetryPlayback");
                await Wait(()=>HasText(Hud(),"重连（2/3）"),"retry 2");
                await Wait(()=>HasText(Hud(),"重连（3/3）"),"retry 3");
                await Wait(()=>HasText(Hud(),"多次重连失败"),"retry ceiling");
                if(FindBtnByName(Hud(),"CancelPlayback") is {IsEffectivelyVisible:true})
                    throw new Exception("still reconnecting after limit");
                await SetMode("normal");
                Click("RetryPlayback");
                await Wait(()=>probe!.Num("time-pos")>.5,"manual retry after limit");
                Dialog().Close();await outage;
                Log("PASS  Cancelled countdown, bounded retries (2/4/8 seconds), manual retry after outage");

                // 5. Library UI browse outage & retry recovery
                await SetMode("offline");
                Shell();
                Go(Home);
                await Wait(()=>scroll.Content is Visual v&&HasText(v,"暂时无法加载")&&FindBtnByContent(v,"重试")!=null,
                    "library outage UI (暂时无法加载 + 重试)",200);
                await SetMode("normal");
                var homeRetry=FindBtnByContent((Visual)scroll.Content!,"重试")!;
                homeRetry.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                await Wait(()=>scroll.Content is not ProgressBar
                    &&scroll.Content is Visual v&&!HasText(v,"暂时无法加载"),
                    "library recovery after 重试",250);
                Log("PASS  Library UI outage shows 暂时无法加载/重试 and recovers");

                var finalStats=await GetStats();
                if(finalStats.GetProperty("double_prefix_requests").GetInt32()!=0)
                    throw new Exception("double prefix detected: "+finalStats.ToString());
                if(finalStats.GetProperty("sockets_killed").GetInt32()<1)throw new Exception("no video socket was cut");
                if(finalStats.GetProperty("non_prefix_requests").GetInt32()!=0)throw new Exception("prefix bypass");
                Log("STATS "+finalStats.ToString());
                Environment.Exit(0);
            }catch(Exception e){
                File.AppendAllText("result.log",e.GetType().Name+" "+(e is HttpRequestException?e.InnerException?.Message:e.Message)+"\n"+e.StackTrace+"\n");
                Environment.Exit(1);
            }
        };
"""


def setup_jellyfin(jf_url: str, work: Path, proc: sp.Popen, opener, password: str) -> str:
    token = ""

    def api(path: str, data=None, auth: bool = False):
        head = {
            "Content-Type": "application/json",
            "Authorization": 'MediaBrowser Client="Luma Test", Device="Windows", DeviceId="test-fixture", Version="1"'
            + (f', Token="{token}"' if auth else ""),
        }
        body = None if data is None else json.dumps(data).encode()
        req = request.Request(jf_url + path, body, head)
        try:
            with opener.open(req, timeout=8) as res:
                result = res.read()
                return json.loads(result) if result else None
        except error.HTTPError as ex:
            if ex.code != 503:
                print("status", path.split("?")[0], ex.code, flush=True)
            raise

    info = None
    for _ in range(80):
        if proc.poll() is not None:
            raise RuntimeError("Server stopped")
        try:
            info = api("System/Info/Public")
            if info.get("Version") and not info.get("StartupWizardCompleted", True):
                break
        except (error.URLError, ValueError):
            pass
        time.sleep(1)
    else:
        raise TimeoutError("Startup")
    print("Jellyfin", info["Version"], flush=True)

    api(
        "Startup/Configuration",
        dict(UICulture="en-US", MetadataCountryCode="US", PreferredMetadataLanguage="en"),
    )
    api("Startup/User")
    api("Startup/User", dict(Name="LumaSmoke", Password=password))
    api("Startup/RemoteAccess", dict(EnableRemoteAccess=False, EnableAutomaticPortMapping=False))
    api("Startup/Complete", {})
    login = api("Users/AuthenticateByName", dict(Username="LumaSmoke", Pw=password))
    token = login["AccessToken"]

    movies = work / "movies"
    movies.mkdir()
    video = movies / "Luma Network Test (2025).mkv"
    sp.run(
        [
            str(JF / "ffmpeg.exe"),
            "-v",
            "error",
            "-f",
            "lavfi",
            "-i",
            "testsrc2=size=320x180:rate=8",
            "-f",
            "lavfi",
            "-i",
            "anullsrc=r=16000:cl=mono",
            "-t",
            "380",
            "-c:v",
            "libx264",
            "-preset",
            "ultrafast",
            "-threads",
            "2",
            "-g",
            "16",
            "-c:a",
            "aac",
            str(video),
        ],
        check=True,
    )
    video.with_suffix(".en.srt").write_text(
        "1\n00:00:00,100 --> 00:00:03,000\nLuma Network Test\n", encoding="utf-8"
    )
    opts = dict(
        EnableInternetProviders=False,
        EnableRealtimeMonitor=False,
        EnableChapterImageExtraction=False,
        DisabledLocalMetadataReaders=[],
        TypeOptions=[dict(Type="Movie", MetadataFetchers=[], ImageFetchers=[])],
        PathInfos=[dict(Path=str(movies))],
    )
    api("Library/VirtualFolders?name=Luma&collectionType=movies&refreshLibrary=true", dict(LibraryOptions=opts), True)
    api("Library/Refresh", {}, True)
    for n in range(80):
        rows = api("Items?Recursive=true&IncludeItemTypes=Movie", auth=True)["Items"]
        if rows and rows[0].get("RunTimeTicks", 0) > 0:
            break
        if n == 10:
            api("Library/Refresh", {}, True)
        time.sleep(1)
    else:
        raise TimeoutError("Scanning")
    print("Fixture ready", flush=True)
    return token


def make_tls_fixture(tmp: Path) -> ssl.SSLContext:
    # Ephemeral keys only. No installation in any user or system certificate store.
    sp.run(["pwsh","-NoProfile","-NonInteractive","-Command", r"""
using namespace System.Security.Cryptography
using namespace System.Security.Cryptography.X509Certificates
$ErrorActionPreference = "Stop"
$issuer=[RSA]::Create(2048)
$root=[CertificateRequest]::new('CN=Luma loopback test CA',$issuer,[HashAlgorithmName]::SHA256,[RSASignaturePadding]::Pkcs1)
$root.CertificateExtensions.Add([X509BasicConstraintsExtension]::new($true,$false,0,$true))
$root.CertificateExtensions.Add([X509KeyUsageExtension]::new([X509KeyUsageFlags]::KeyCertSign,$true))
$now=[DateTimeOffset]::UtcNow
$ca=$root.CreateSelfSigned($now.AddDays(-1),$now.AddDays(2))
$key=[RSA]::Create(2048)
$request=[CertificateRequest]::new('CN=127.0.0.1',$key,[HashAlgorithmName]::SHA256,[RSASignaturePadding]::Pkcs1)
$san=[SubjectAlternativeNameBuilder]::new()
$san.AddIpAddress([System.Net.IPAddress]::Loopback)
$request.CertificateExtensions.Add($san.Build())
$request.CertificateExtensions.Add([X509BasicConstraintsExtension]::new($false,$false,0,$true))
$cert=$request.Create($ca,$now.AddHours(-1),$now.AddDays(1),[byte[]](1,2,3,4))
[IO.File]::WriteAllText('ca.pem',$ca.ExportCertificatePem())
[IO.File]::WriteAllText('server.pem',$cert.ExportCertificatePem())
[IO.File]::WriteAllText('server.key',$key.ExportPkcs8PrivateKeyPem())
"""], cwd=tmp,check=True)
    context=ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    context.load_cert_chain(tmp/'server.pem',tmp/'server.key')
    return context


def build_instrumented_client(tmp: Path, secure: bool) -> Path:
    shutil.copytree(ROOT / "src/assets", tmp / "assets")
    for p in (ROOT / "src").iterdir():
        if p.is_file():
            shutil.copy2(p, tmp / p.name)
    if (HERE / "Player.cs").is_file():
        shutil.copy2(HERE / "Player.cs", tmp / "Player.cs")

    def patch(name: str, old: str, new: str) -> None:
        p = tmp / name
        s = p.read_text(encoding="utf-8-sig")
        assert s.count(old) == 1, f"{name}: expected 1 match for {old!r}, found {s.count(old)}"
        p.write_text(s.replace(old, new), encoding="utf-8")

    (tmp/'TestTrust.cs').write_text(r"""
using System.Security.Cryptography.X509Certificates;
namespace Luma;
static class TestTrust{
    public static SocketsHttpHandler Handler(){
        var handler=new SocketsHttpHandler{UseProxy=false,AllowAutoRedirect=false};
        // The isolated local CA has no CRL server. Chain and hostname checks remain active.
        var roots=new X509ChainPolicy{TrustMode=X509ChainTrustMode.CustomRootTrust,RevocationMode=X509RevocationMode.NoCheck};
        roots.CustomTrustStore.Add(X509Certificate2.CreateFromPem(File.ReadAllText(Environment.GetEnvironmentVariable("LUMA_CA")!)));
        handler.SslOptions.CertificateChainPolicy=roots;
        return handler;
    }
}
""",encoding="utf8")
    if secure:
        patch("Server.cs","readonly HttpClient http=new(){Timeout=","readonly HttpClient http=new(TestTrust.Handler()){Timeout=")
        patch("Server.cs","new HttpClientHandler{AllowAutoRedirect=false}","TestTrust.Handler()")
        patch("Mpv.cs",'Opt("tls-verify","yes");','Opt("tls-verify","yes");Opt("tls-ca-file",Environment.GetEnvironmentVariable("LUMA_CA")!);')
    patch("Luma.csproj", "../.tools/mpv/", "../mpv/")
    patch(
        "Server.cs",
        "Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)",
        "Environment.CurrentDirectory",
    )
    patch("App.cs", "public MainWindow(){", "Mpv? probe;\n    StreamPlan? probePlan;\n    public MainWindow(){")
    patch("App.cs", "Closed+=(_,_)=>{page.Cancel();", HOOK + "\n        Closed+=(_,_)=>{page.Cancel();")
    patch(
        "Player.cs",
        'mpv=new(screen.Handle,local?"":api.Account.Token);',
        'mpv=new(screen.Handle,local?"":api.Account.Token);probe=mpv;',
    )
    patch("Player.cs", "plan=source;", "plan=source;probePlan=source;")
    if "--hls-drop" in sys.argv:
        # Force only initial playback. Reconnect must retain the chosen mode on its own.
        patch("Player.cs", "_=Load();return;", "_=Load(force:true);return;")

    sp.run([str(ROOT / ".tools/dotnet.exe"), "build", str(tmp), "--source", str(ROOT / ".tools/feed")], check=True)
    return tmp / "bin/Debug/net10.0-windows/win-x64/Luma.exe"


def main() -> int:
    opener = request.build_opener(request.ProxyHandler({}))
    password = secrets.token_urlsafe(18)
    jf_port = free_port()
    proxy_port = free_port()
    jf_url = f"http://127.0.0.1:{jf_port}/"
    secure = "--https" in sys.argv
    scheme = "https" if secure else "http"
    proxy_url = f"{scheme}://127.0.0.1:{proxy_port}/jellyfin/"
    ctrl_url = f"{scheme}://127.0.0.1:{proxy_port}/__ctrl/"

    state = ProxyState(jf_port, proxy_port)

    class DaemonThreadingHTTPServer(ThreadingHTTPServer):
        daemon_threads = True
        allow_reuse_address = True

        def handle_error(self, request, client_address):
            # Negative TLS checks deliberately abort these connections.
            if not isinstance(sys.exception(), ssl.SSLError):
                super().handle_error(request, client_address)

    with tempfile.TemporaryDirectory(prefix="network-recovery-", dir=ROOT / ".tools", ignore_cleanup_errors=True) as td:
        tmp = Path(td)
        exe = build_instrumented_client(tmp,secure)
        proxy = DaemonThreadingHTTPServer(("127.0.0.1", proxy_port), make_proxy_handler(state))
        if secure:
            context=make_tls_fixture(tmp)
            proxy.socket=context.wrap_socket(proxy.socket,server_side=True)
        proxy_thread = threading.Thread(target=proxy.serve_forever, daemon=True)
        proxy_thread.start()
        try:
            with tempfile.TemporaryDirectory(prefix="luma-net-", ignore_cleanup_errors=True) as d:
                work = Path(d)
                config = work / "config"
                config.mkdir()
                (config / "network.xml").write_text(
                    f"""<NetworkConfiguration>
    <InternalHttpPort>{jf_port}</InternalHttpPort><PublicHttpPort>{jf_port}</PublicHttpPort>
    <EnableIPv4>true</EnableIPv4><EnableIPv6>false</EnableIPv6>
    <EnableRemoteAccess>false</EnableRemoteAccess><AutoDiscovery>false</AutoDiscovery>
    <EnableUPnP>false</EnableUPnP><EnableHttps>false</EnableHttps>
    <LocalNetworkAddresses><string>127.0.0.1</string></LocalNetworkAddresses>
    </NetworkConfiguration>""",
                    encoding="utf-8",
                )
                token = ""
                with (work / "jf.log").open("wb") as log:
                    proc = sp.Popen(
                        [
                            str(JF / "jellyfin.exe"),
                            "--datadir",
                            d,
                            "--configdir",
                            str(config),
                            "--ffmpeg",
                            str(JF / "ffmpeg.exe"),
                            "--nowebclient",
                            "--nonetchange",
                        ],
                        cwd=work,
                        stdout=log,
                        stderr=log,
                        creationflags=sp.CREATE_NO_WINDOW,
                    )
                    try:
                        token = setup_jellyfin(jf_url, work, proc, opener, password)
                        print(f"Proxy listening on {proxy_url} -> {jf_url}", flush=True)
                        test = sp.run(
                            [str(exe), "--network-recovery", proxy_url, ctrl_url, *sys.argv[1:]],
                            cwd=work,
                            env={
                                **os.environ,
                                "LUMA_TEST_PASSWORD": password,
                                "LUMA_CA": str(tmp/"ca.pem"),
                                "DOTNET_ROOT": str(ROOT / ".tools"),
                            },
                            timeout=240,
                        )
                        result_log = work / "result.log"
                        if result_log.exists():
                            print(result_log.read_text(encoding="utf-8"), flush=True)
                        stats = state.snapshot()
                        print("Proxy stats:", json.dumps(stats), flush=True)
                        if stats["double_prefix_requests"] != 0:
                            print("FAIL  Detected /jellyfin/jellyfin requests!", flush=True)
                            return 1
                        test.check_returncode()
                        return 0
                    finally:
                        if token:
                            try:
                                req = request.Request(
                                    jf_url + "System/Shutdown",
                                    b"{}",
                                    {
                                        "Content-Type": "application/json",
                                        "Authorization": f'MediaBrowser Client="Luma Test", Device="Windows", DeviceId="test-fixture", Version="1", Token="{token}"',
                                    },
                                )
                                opener.open(req, timeout=4).read()
                            except Exception:
                                pass
                        try:
                            proc.wait(timeout=4)
                        except sp.TimeoutExpired:
                            proc.kill()
                            proc.wait()
        finally:
            proxy.shutdown()
            proxy.server_close()
            proxy_thread.join(timeout=3)


if __name__ == "__main__":
    sys.exit(main())
