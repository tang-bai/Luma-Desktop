using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Luma;

static class PublicPlaybackProbe
{
    [DllImport("user32",CharSet=CharSet.Unicode)]
    static extern IntPtr CreateWindowEx(int ex,string type,string title,uint style,int x,int y,int w,int h,IntPtr owner,IntPtr menu,IntPtr module,IntPtr data);
    [DllImport("user32")] static extern bool PeekMessage(IntPtr msg,IntPtr hwnd,uint min,uint max,int flags);
    [DllImport("user32")] static extern IntPtr DispatchMessage(IntPtr msg);
    [DllImport("user32")] static extern bool DestroyWindow(IntPtr hwnd);

    // Use only the project's public test login. Never forward it to the sample CDNs.
    static async Task CheckServer()
    {
        const string root="https://demo.jellyfin.org/stable/";
        var login=await Server.Login(root,"demo","");
        using var api=new Server(login);
        try{
            var libraries=await api.List($"UserViews?userId={api.U}");
            var movies=await api.List(api.Query("IncludeItemTypes=Movie&Limit=10"));
            if(libraries.Length==0||movies.Length==0)throw new InvalidDataException();
            var item=await api.Detail(movies[0].Id);
            var plan=await api.Resolve(item,0);
            if(!new Uri(root).IsBaseOf(new Uri(plan.Url))||plan.Transcode||plan.Url.Contains(login.Token))
                throw new InvalidDataException();
            using var http=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false}){Timeout=TimeSpan.FromSeconds(25)};
            using var query=new HttpRequestMessage(HttpMethod.Head,plan.Url);
            query.Headers.Add("X-Emby-Token",login.Token);
            using var response=await http.SendAsync(query,HttpCompletionOption.ResponseHeadersRead);
            response.EnsureSuccessStatusCode();
            if(response.Content.Headers.ContentType?.MediaType?.StartsWith("video/")!=true)
                throw new InvalidDataException();
            Console.WriteLine($"PASS demo login, libraries={libraries.Length}, search={movies.Length}, details, {plan.Method}, media HEAD={(int)response.StatusCode} type={response.Content.Headers.ContentType.MediaType}");

            // Only request MP4 container headers. Do not report progress on the shared demo account.
            if(response.Content.Headers.ContentType.MediaType=="video/mp4"){
                async Task<byte[]> HeaderBytes(int start,int size){
                    using var range=new HttpRequestMessage(HttpMethod.Get,plan.Url);
                    range.Headers.Add("X-Emby-Token",login.Token);
                    range.Headers.Range=new System.Net.Http.Headers.RangeHeaderValue(start,start+size-1);
                    using var part=await http.SendAsync(range,HttpCompletionOption.ResponseHeadersRead);
                    var header=part.Content.Headers.ContentRange;
                    if(part.StatusCode!=System.Net.HttpStatusCode.PartialContent||header?.From!=start||
                        header.To!=start+size-1||header.Length!=response.Content.Headers.ContentLength||
                        part.Content.Headers.ContentLength!=size)
                        throw new InvalidDataException("Unexpected MP4 range");
                    return await part.Content.ReadAsByteArrayAsync();
                }
                var first=await HeaderBytes(0,16);
                int offset=System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(first);
                if(Encoding.ASCII.GetString(first,4,4)!="ftyp"||offset is <16 or >4096)
                    throw new InvalidDataException("Unexpected MP4 header");
                var second=await HeaderBytes(offset,8);
                if(second.Length!=8)throw new InvalidDataException("Missing second MP4 header");
                Console.WriteLine("PASS demo authenticated MP4 header ranges (206 twice, 24 bytes)");
            }
        }finally{
            await api.Send("Sessions/Logout");
        }
    }

    static void CheckVideo(string label,string url,bool seek)
    {
        var handle=CreateWindowEx(0,"STATIC","Luma HTTPS playback",0x80000000,0,0,1280,720,0,0,0,0);
        if(handle==0)throw new InvalidOperationException();
        var msg=Marshal.AllocHGlobal(128);
        try{
            using var player=new Mpv(handle,"");
            player.Cmd("set","mute","yes");
            // An empty token normally means local media. Enable subrequests only
            // for this fixed public test playlist, without sending any user token.
            if(seek)player.Cmd("set","access-references","yes");
            var timer=Stopwatch.StartNew();
            player.Cmd("loadfile",url);
            double first=-1, last=0, target=0;
            bool positioned=false;
            while(timer.Elapsed.TotalSeconds<105){
                while(PeekMessage(msg,0,0,0,1))DispatchMessage(msg);
                var (_,end,restarted)=player.Poll();
                double pos=player.Num("time-pos");
                if(end!=null){
                    if(!seek&&end==0&&first>=0&&last>=2){
                        Console.WriteLine($"PASS {label} natural EOF at {last:F2}s");
                        return;
                    }
                    throw new InvalidOperationException($"media end {end} at {last:F2}s");
                }
                if(first<0&&restarted&&player.Num("width")>0){
                    first=timer.Elapsed.TotalSeconds;
                    if(player.Get("current-vo")!="gpu-next")throw new InvalidOperationException("video output");
                    Console.WriteLine($"{label} first={first:F2}s {player.Num("width")}x{player.Num("height")} {player.Get("video-format")} hw={player.Get("hwdec-current")}");
                }
                if(seek&&first>=0&&target==0&&pos>12){
                    target=90;
                    player.Cmd("seek","90","absolute+exact");
                }else if(target>0&&restarted&&Math.Abs(pos-target)<3){
                    positioned=true;
                }else if(positioned&&pos>=target+10){
                    Console.WriteLine($"PASS {label} play 12s, seek to {target}s and continue to {pos:F2}s, drops={player.Num("frame-drop-count")}");
                    return;
                }
                if(pos>0)last=pos;
                Thread.Sleep(10);
            }
            throw new TimeoutException();
        }finally{
            Marshal.FreeHGlobal(msg);
            DestroyWindow(handle);
        }
    }

    public static async Task<int> Main()
    {
        int failures=0;
        try{await CheckServer();}
        catch(HttpRequestException e){Console.WriteLine($"FAIL demo {e.HttpRequestError} {e.StatusCode}");failures++;}
        catch(Exception e){Console.WriteLine("FAIL demo "+e.GetType().Name);failures++;}
        foreach(var (label,url,seek) in new[]{
            ("MDN MP4","https://developer.mozilla.org/shared-assets/videos/flower.mp4",false),
            ("Apple Bip Bop HLS","https://devstreaming-cdn.apple.com/videos/streaming/examples/bipbop_adv_example_hevc/v6/prog_index.m3u8",true)
        }){
            try{CheckVideo(label,url,seek);}
            catch(Exception e){Console.WriteLine($"FAIL {label} {e.GetType().Name} {e.Message}");failures++;}
        }
        return failures==0?0:1;
    }
}
