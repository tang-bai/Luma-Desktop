using System.Security.Cryptography;
using System.Text.Json;

namespace Luma;

enum Enhancement { Off, A, B, C, Fsr }

static class ShaderPresets
{
    public const string ManifestHash="3F30A2FA5E20D84C100665C50119B8FD8296E971BFE76B23D4F9796D23B0414B";
    public static string Label(this Enhancement mode)=>mode switch{
        Enhancement.A=>"Anime4K A", Enhancement.B=>"Anime4K B", Enhancement.C=>"Anime4K C",
        Enhancement.Fsr=>"FSR 1.0", _=>"原画"
    };

    public static string[] Files(Enhancement mode){
        if(mode==Enhancement.Off)return [];
        if(mode==Enhancement.Fsr)return ["FSR.glsl"];
        string[] core=mode switch{
            Enhancement.A=>["Restore_CNN_M","Upscale_CNN_x2_M"],
            Enhancement.B=>["Restore_CNN_Soft_M","Upscale_CNN_x2_M"],
            Enhancement.C=>["Upscale_Denoise_CNN_x2_M"],
            _=>throw new ArgumentOutOfRangeException(nameof(mode))
        };
        string[] names=["Clamp_Highlights",..core,"AutoDownscalePre_x2","AutoDownscalePre_x4","Upscale_CNN_x2_S"];
        return names.Select(name=>"Anime4K_"+name+".glsl").ToArray();
    }

    public static string Resolve(string folder,Enhancement mode,string original){
        if(mode==Enhancement.Off)return original;
        if(folder.Contains(';'))throw new InvalidDataException("安装路径含分号");
        var bytes=File.ReadAllBytes(Path.Combine(folder,"SHA256SUMS.txt"));
        if(Convert.ToHexString(SHA256.HashData(bytes))!=ManifestHash)throw new InvalidDataException();
        var manifest=System.Text.Encoding.ASCII.GetString(bytes).Split('\n',StringSplitOptions.RemoveEmptyEntries);
        var paths=new List<string>();
        if(original.Length>0)paths.Add(original);
        foreach(var file in Files(mode)){
            var path=Path.Combine(folder,file);
            using var stream=File.OpenRead(path);
            string hash=Convert.ToHexString(SHA256.HashData(stream));
            if(!manifest.Any(line=>line.TrimEnd()==hash+"  "+file))throw new InvalidDataException();
            paths.Add(path);
        }
        return string.Join(';',paths);
    }
}

readonly record struct VideoTarget(int Width,int Height,int ScreenWidth,int ScreenHeight,string Gamma,string Output,string Decoder){
    public static VideoTarget Read(Mpv p)=>new((int)p.Num("video-params/w"),(int)p.Num("video-params/h"),
        (int)(p.Num("osd-dimensions/w")-p.Num("osd-dimensions/ml")-p.Num("osd-dimensions/mr")),
        (int)(p.Num("osd-dimensions/h")-p.Num("osd-dimensions/mt")-p.Num("osd-dimensions/mb")),
        p.Get("video-params/gamma"),p.Get("current-vo"),p.Get("hwdec-current"));

    public string Block(Enhancement mode){
        if(mode==Enhancement.Off)return "";
        if(Width<=0||Height<=0||ScreenWidth<=0||ScreenHeight<=0)return "等待视频画面";
        if(Output!="gpu-next")return "当前视频输出不支持增强";
        if(Gamma is "pq" or "hlg" or "st428")return "HDR 视频暂用原画";
        if(mode==Enhancement.Fsr&&(long)ScreenWidth*ScreenHeight<=(long)Width*Height)return "当前分辨率无需放大";
        if(mode==Enhancement.C&&(ScreenWidth<=Width*1.2||ScreenHeight<=Height*1.2))return "模式 C 需要超过 1.2 倍放大";
        return "";
    }
}

sealed class VideoEnhancer
{
    readonly Mpv player;
    readonly string folder;
    string? baseline;
    string appliedList="",failure="";
    Enhancement requested;
    ulong pending;
    long sentAt,nextSample,lastCheck;
    double lastDrops,lastFrames;
    int slowWindows;
    bool shaderError;
    public Enhancement Selected {get;private set;}
    public Enhancement Active {get;private set;}
    public string Reason {get;private set;}="";
    public double RenderMs {get;private set;}
    public string Status=>Reason.Length==0?Active.Label():Reason;

    public VideoEnhancer(Mpv player,Enhancement selected){
        this.player=player;
        folder=Path.Combine(AppContext.BaseDirectory,"assets","a4k");
        Selected=selected;
        player.ShaderError+=()=>{if(requested!=Enhancement.Off)shaderError=true;};
        player.ShaderReply+=(id,ok)=>{
            if(id!=pending)return;
            pending=0;
            if(ok&&requested==Enhancement.Off)baseline=null;
            if(!ok){
                if(requested==Enhancement.Off)Restore();
                else failure="显卡拒绝增强设置";
            }
        };
    }
    public void Choose(Enhancement mode){
        if(mode==Enhancement.Off)Reason="";
        Selected=mode;
        failure="";
        nextSample=0;
    }
    public void Unload(){
        if(requested!=Enhancement.Off)Apply(Enhancement.Off,baseline??"");
        Choose(Selected);
        Reason="";
    }

    void Restore(){
        // One independent property write if mpv rejected or timed out on change-list.
        if(player.RestoreShaders(baseline??""))baseline=null;
        else failure=Reason="恢复原画失败，请重新打开视频";
    }

    void Apply(Enhancement mode,string list){
        Active=Enhancement.Off;
        RenderMs=0;
        shaderError=false;
        requested=mode;
        appliedList=list;
        sentAt=Environment.TickCount64;
        nextSample=lastCheck=slowWindows=0;
        pending=0;
        try{pending=player.SetShaders(list);}
        catch(Exception){
            if(mode==Enhancement.Off)Restore();
            else failure="无法提交增强设置";
        }
    }

    internal static int SlowWindows(int previous,double frames,double dropped,double fps,double renderMs)
        =>frames>0&&fps>0&&renderMs>1000/fps&&dropped>frames*.05?previous+1:0;

    public void Tick(){
        if(Selected==Enhancement.Off&&requested==Enhancement.Off&&pending==0)return;
        long now=Environment.TickCount64;
        if(shaderError)failure="着色器编译失败";
        if(pending!=0&&now-sentAt>5000){
            pending=0;
            if(requested!=Enhancement.Off)failure="画质切换超时";
            else {Restore();return;}
        }
        string block=failure.Length>0?failure:VideoTarget.Read(player).Block(Selected);
        if(block.Length>0||Selected==Enhancement.Off){
            Reason=block;
            if(requested!=Enhancement.Off)Apply(Enhancement.Off,baseline??"");
            return;
        }
        if(requested!=Selected){
            baseline??=player.Get("glsl-shaders");
            try{
                var list=ShaderPresets.Resolve(folder,Selected,baseline);
                Apply(Selected,list);
                Reason="正在应用 "+Selected.Label();
            }catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException){
                failure=Reason="增强资源缺失或校验失败";
                if(requested!=Enhancement.Off)Apply(Enhancement.Off,baseline);
            }
            return;
        }
        if(pending!=0||now<nextSample)return;
        nextSample=now+(Active==Selected?2000:250);
        if(player.Get("pause")=="yes"||player.Get("paused-for-cache")=="yes"||player.Get("seeking")=="yes"){
            sentAt=now;
            lastCheck=slowWindows=0;
            return;
        }
        if(player.Get("glsl-shaders")!=appliedList||!Measure(player.Get("vo-passes"))){
            if(now-sentAt>5000){
                failure=Reason="未检测到增强渲染";
                Apply(Enhancement.Off,baseline??"");
            }
            return;
        }
        sentAt=now;
        Active=requested;
        Reason="";
        double drops=player.Num("frame-drop-count"), frames=player.Num("estimated-frame-number");
        if(lastCheck!=0&&now-lastCheck<8000)return;
        double fps=player.Num("container-fps");
        slowWindows=lastCheck==0?0:SlowWindows(slowWindows,frames-lastFrames,drops-lastDrops,fps,RenderMs);
        lastDrops=drops;lastFrames=frames;lastCheck=now;
        if(slowWindows>=2){
            failure=Reason="渲染持续掉帧，已回退原画";
            Apply(Enhancement.Off,baseline??"");
        }
    }

    bool Measure(string json){
        if(json.Length==0)return false;
        try{
            using var doc=JsonDocument.Parse(json);
            if(!doc.RootElement.TryGetProperty("fresh",out var passes))return false;
            double elapsed=0;
            bool core=false,second=false;
            foreach(var pass in passes.EnumerateArray()){
                string name=pass.GetProperty("desc").GetString()??"";
                if(pass.TryGetProperty("avg",out var avg))elapsed+=avg.GetDouble();
                core|=requested switch{
                    Enhancement.A=>name.Contains("Restore-CNN-(M)"),
                    Enhancement.B=>name.Contains("Restore-CNN-Soft"),
                    Enhancement.C=>name.Contains("Upscale-Denoise-CNN"),
                    Enhancement.Fsr=>name.Contains("(EASU)"),
                    _=>false
                };
                second|=name.Contains("(RCAS)");
            }
            RenderMs=elapsed/1e6;
            return core&&(requested!=Enhancement.Fsr||second);
        }catch(Exception e) when(e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException){
            return false;
        }
    }
}
