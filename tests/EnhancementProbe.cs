using System.Diagnostics;
using System.Runtime.InteropServices;
using Luma;

class Probe {
    [DllImport("user32",CharSet=CharSet.Unicode)]
    static extern IntPtr CreateWindowEx(int ex,string type,string title,uint style,int x,int y,int w,int h,IntPtr owner,IntPtr menu,IntPtr module,IntPtr data);
    [DllImport("user32")] static extern bool PeekMessage(IntPtr msg,IntPtr hwnd,uint min,uint max,int flags);
    [DllImport("user32")] static extern IntPtr DispatchMessage(IntPtr msg);
    static readonly IntPtr msg=Marshal.AllocHGlobal(128);
    static void Pump(){
        while(PeekMessage(msg,0,0,0,1))DispatchMessage(msg);
        Thread.Sleep(10);
    }
    static void Exercise(Mpv p,VideoEnhancer e){
        void Until(Func<bool> done,string phase){
            var timer=Stopwatch.StartNew();
            do {
                for(int i=0;i<10;i++)Pump();
                p.Poll();e.Tick();
                if(done())return;
            }while(timer.Elapsed.TotalSeconds<9);
            throw new Exception(phase+" "+e.Status+" "+p.Get("glsl-shaders"));
        }
        var folder=Path.Combine(AppContext.BaseDirectory,"assets","a4k");
        void Select(Enhancement mode){
            var list=ShaderPresets.Resolve(folder,mode,"");
            e.Choose(mode);
            Until(()=>e.Active==mode&&p.Get("glsl-shaders")==list,mode.ToString());
        }
        int slow=VideoEnhancer.SlowWindows(0,200,20,25,70);
        if(slow!=1||VideoEnhancer.SlowWindows(slow,200,20,25,70)!=2||
            VideoEnhancer.SlowWindows(slow,200,0,25,70)!=0||VideoEnhancer.SlowWindows(slow,200,20,25,1)!=0)
            throw new Exception("slow GPU");
        Console.WriteLine("PASS simulated GPU overload and recovery thresholds");
        var initial=p.Num("time-pos");
        for(int round=0;round<4;round++){
            foreach(var mode in new[]{Enhancement.A,Enhancement.B,Enhancement.C,Enhancement.Fsr,Enhancement.Off}){
                Select(mode);
                Select(mode);
                if(p.Num("time-pos")<=initial)throw new Exception("stalled");
                initial=p.Num("time-pos");
                if(round==0){
                    var path=Path.GetFullPath(mode+".png");
                    p.Cmd("screenshot-to-file",path,"window");
                    Until(()=>File.Exists(path)&&new FileInfo(path).Length>10000,"capture "+mode);
                }
            }
        }
        Console.WriteLine("PASS 20 switches, duplicate selection, original restored, screenshots");
        Select(Enhancement.A);
        var file=Path.Combine(folder,"FSR.glsl");
        File.Move(file,file+".tmp");
        e.Choose(Enhancement.Fsr);
        Until(()=>e.Reason.Contains("校验失败")&&p.Get("glsl-shaders")=="","missing shader");
        File.WriteAllText(file,"tampered");
        e.Choose(Enhancement.Fsr);
        Until(()=>e.Reason.Contains("校验失败")&&e.Active==Enhancement.Off,"tampered");
        File.Move(file+".tmp",file,true);
        Select(Enhancement.Fsr);
        Console.WriteLine("PASS missing and altered resources, original recovery, retry");
        var broken=Path.GetFullPath("broken.glsl");
        File.WriteAllText(broken,"//!HOOK MAIN\n//!BIND HOOKED\nvec4 hook() { return broken(; }\n");
        p.SetShaders(broken);
        Until(()=>e.Active==Enhancement.Off&&p.Get("glsl-shaders")=="","compile failure");
        Console.WriteLine("PASS invalid GLSL rollback "+e.Status);
        Select(Enhancement.Off);
        var target=new VideoTarget(1920,1080,1920,1080,"bt.1886","gpu-next","d3d11va");
        if(target.Block(Enhancement.Fsr)==""||target.Block(Enhancement.C)==""||target.Block(Enhancement.A)!=""
            ||(target with{Gamma="hlg"}).Block(Enhancement.A)==""||(target with{Output="null"}).Block(Enhancement.B)=="")
            throw new Exception("target validation");
        var previous=Path.Combine(folder,"Anime4K_Clamp_Highlights.glsl");
        p.SetShaders(previous);
        Until(()=>p.Get("glsl-shaders")==previous,"seed shader");
        var keep=new VideoEnhancer(p,Enhancement.Fsr);
        Until(()=>{keep.Tick();return keep.Active==Enhancement.Fsr;},"append to baseline");
        keep.Choose(Enhancement.Off);
        Until(()=>{keep.Tick();return p.Get("glsl-shaders")==previous;},"restore baseline");
        if(!p.RestoreShaders("")||p.Get("glsl-shaders")!="")throw new Exception("fallback property");
        Console.WriteLine("PASS output gating, HDR, baseline preservation");
    }
    static void Main(string[] args){
        var soak=args.Contains("--soak");
        var modes=Enum.GetValues<Enhancement>();
        var sessions=new List<(Mpv p,VideoEnhancer e,Stopwatch timer)>();
        foreach(var mode in soak?modes:[Enhancement.Off]){
            var hwnd=CreateWindowEx(0,"STATIC","GPU probe",0x80000000,0,0,1280,720,0,0,0,0);
            if(hwnd==0)throw new Exception("window");
            var p=new Mpv(hwnd,"");
            var e=new VideoEnhancer(p,mode);
            sessions.Add((p,e,Stopwatch.StartNew()));
            p.Cmd("loadfile",Path.GetFullPath("long.mp4"));
        }
        var start=Stopwatch.StartNew();
        long sample=0,report=0;
        while(start.Elapsed.TotalSeconds<(soak?610:5)){
            Pump();
            if(start.ElapsedMilliseconds<sample)continue;
            sample+=250;
            foreach(var (p,e,timer) in sessions){
                var (_,end,restarted)=p.Poll();
                if(end!=null)throw new Exception("unexpected EOF");
                if(restarted&&timer.IsRunning){
                    timer.Stop();
                    Console.WriteLine($"{e.Selected} first playback restart {timer.ElapsedMilliseconds} ms");
                }
                if(timer.IsRunning)continue;
                e.Tick();
                if(sample>=report)Console.WriteLine($"{p.Num("time-pos"):F1}s {e.Selected} {e.Status} {p.Get("hwdec-current")} {p.Get("osd-dimensions")} {e.RenderMs:F3}ms drops={p.Num("frame-drop-count")} decodedDrops={p.Num("decoder-frame-drop-count")}");
                if(sample>10000&&e.Active!=e.Selected)throw new Exception(e.Status);
            }
            if(sample>=report){
                Console.WriteLine($"RAM {Environment.WorkingSet/1048576} MiB");
                report=sample+(sample<5000?1000:30000);
            }
        }
        foreach(var (p,e,timer) in sessions){
            if(p.Num("time-pos")<(soak?600:3)||e.Active!=e.Selected)throw new Exception("progress "+e.Status);
            Console.WriteLine($"PASS {e.Selected} {p.Num("time-pos"):F2}s drops={p.Num("frame-drop-count")} decodedDrops={p.Num("decoder-frame-drop-count")}");
            if(!soak)Exercise(p,e);
            p.Dispose();
        }
        for(int i=0;i<50;i++)Pump();
    }
}

