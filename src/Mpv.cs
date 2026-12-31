using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Platform;

namespace Luma;
sealed class VideoHost:NativeControlHost
{
    [DllImport("user32",CharSet=CharSet.Unicode)]
    static extern IntPtr CreateWindowEx(int ex,string type,string? title,uint style,int x,int y,int w,int h,IntPtr owner,IntPtr menu,IntPtr module,IntPtr data);
    [DllImport("user32")] static extern bool DestroyWindow(IntPtr hwnd);
    public IntPtr Handle;
    protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent){
        Handle=CreateWindowEx(0,"STATIC",null,0x56000000,0,0,1,1,parent.Handle,0,0,0);
        return new PlatformHandle(Handle,"HWND");
    }
    protected override void DestroyNativeControlCore(IPlatformHandle control){DestroyWindow(control.Handle);Handle=0;}
}
sealed class Mpv:IDisposable
{
    const string D="libmpv-2.dll";
    [DllImport(D)] static extern IntPtr mpv_create();
    [DllImport(D)] static extern int mpv_initialize(IntPtr h);
    [DllImport(D)] static extern void mpv_terminate_destroy(IntPtr h);
    [DllImport(D)] static extern int mpv_set_option_string(IntPtr h,string k,string v);
    [DllImport(D)] static extern IntPtr mpv_get_property_string(IntPtr h,string name);
    [DllImport(D)] static extern int mpv_get_property(IntPtr h,string name,int format,out double value);
    [DllImport(D)] static extern int mpv_observe_property(IntPtr h,ulong id,string name,int format);
    [DllImport(D)] static extern void mpv_free(IntPtr p);
    [DllImport(D)] static extern int mpv_command_async(IntPtr h,ulong id,IntPtr[] args);
    [DllImport(D)] static extern IntPtr mpv_wait_event(IntPtr h,double timeout);
    [DllImport(D)] static extern int mpv_request_log_messages(IntPtr h,string level);
    [DllImport(D)] static extern int mpv_set_property_string(IntPtr h,string name,[MarshalAs(UnmanagedType.LPUTF8Str)]string value);
    public bool RestoreShaders(string list)=>h!=0&&mpv_set_property_string(h,"glsl-shaders",list)>=0;
    ulong shaderId=1UL<<63;
    public event Action<ulong,bool>? ShaderReply;
    public event Action? ShaderError;
    public ulong SetShaders(string list){
        Send(++shaderId,["change-list","glsl-shaders",list.Length==0?"clr":"set",list]);
        return shaderId;
    }
    IntPtr h;
    public event Action<string>? Mouse;
    // Poll drains all notifications together. Refresh at most once per batch.
    bool formatDirty=true,observeFailed;
    public bool ConsumeFormatChange(){
        bool changed=formatDirty||observeFailed;
        formatDirty=false;
        return changed;
    }
    public Mpv(IntPtr hwnd,string token,bool audioOnlyTest=false){
        h=mpv_create();
        if(h==0)throw new Exception("无法创建播放器");
        try{
        void Opt(string k,string v){if(mpv_set_option_string(h,k,v)<0)throw new Exception("播放器配置失败 "+k);}
        Opt("config","no"); Opt("load-scripts","no"); Opt("ytdl","no"); Opt("idle","yes");
        Opt("tls-verify","yes"); Opt("network-timeout","60");
        Opt("terminal","no");Opt("msg-level","all=no");
        if(token.Length>0){
            Opt("http-header-fields","X-Emby-Token: "+token);
            Opt("cache","yes");
            Opt("demuxer-max-bytes","150MiB");
            Opt("demuxer-max-back-bytes","50MiB");
            // Keep range retries bounded. A non-seekable source must be reopened
            // through PlaybackInfo, never silently restarted from byte zero.
            Opt("stream-lavf-o","reconnect=1,reconnect_streamed=0,reconnect_delay_max=5");
        }
        else Opt("access-references","no");
        if(audioOnlyTest){Opt("vo","null");Opt("ao","null");}
        else{
            Opt("wid",((uint)hwnd.ToInt64()).ToString());Opt("vo","gpu-next");Opt("gpu-api","d3d11");
            Opt("target-colorspace-hint","auto");Opt("tone-mapping","auto");
            Opt("hwdec","auto-safe");Opt("input-default-bindings","no");Opt("input-vo-keyboard","no");
        }
        if(mpv_initialize(h)<0)throw new Exception("播放器初始化失败");
        foreach(var property in new[]{"video-format","video-params/gamma","width","height","hwdec-current",
            "audio-codec-name","audio-params/channel-count","current-tracks/audio/lang","aid"})
            if(mpv_observe_property(h,1,property,1)<0)observeFailed=true; // MPV_FORMAT_STRING filters unchanged values
        if(!audioOnlyTest){
            mpv_request_log_messages(h,"warn");
            Cmd("define-section","luma","MBTN_LEFT_DBL script-message luma-full\nWHEEL_UP script-message luma-up\nWHEEL_DOWN script-message luma-down\nMBTN_BACK script-message luma-exit","force");
            Cmd("enable-section","luma");
        }
        } catch {Dispose();throw;}
    }
    public void Cmd(params string[] args)=>Send(0,args);
    ulong loadId;
    bool waitingForStop;
    public void Stop(){
        // Suppress queued events from the previous load until mpv acknowledges stop.
        Send(++loadId,["stop"]);
        waitingForStop=true;
    }
    void Send(ulong id,string[] args){
        if(h==0)return;
        var a=args.Select(Marshal.StringToCoTaskMemUTF8).Append(IntPtr.Zero).ToArray();
        try{if(mpv_command_async(h,id,a)<0)throw new Exception("无效的播放操作");}
        finally{foreach(var p in a)Marshal.FreeCoTaskMem(p);}
    }
    public string Get(string k){
        if(h==0)return "";
        var p=mpv_get_property_string(h,k);
        if(p==0)return "";
        try{return Marshal.PtrToStringUTF8(p)??"";}finally{mpv_free(p);}
    }
    public bool TryNumber(string name,out double value){
        value=0;
        return h!=0&&mpv_get_property(h,name,5,out value)>=0&&double.IsFinite(value); // MPV_FORMAT_DOUBLE
    }
    public double Num(string k)=>TryNumber(k,out var value)?value:0;
    public (bool ready,int? end,bool restarted) Poll(){
        bool ready=false,restarted=false;int? end=null;
        while(h!=0){
            var e=mpv_wait_event(h,0);
            int code=Marshal.ReadInt32(e);
            if(code==0)break;
            if(code==5){
                ulong id=unchecked((ulong)Marshal.ReadInt64(e,8));
                if(id==loadId)waitingForStop=false;
                if(id>>63!=0)ShaderReply?.Invoke(id,Marshal.ReadInt32(e,4)>=0);
            }
            if(code==2&&ShaderError!=null){
                var data=Marshal.ReadIntPtr(e,16);
                var source=Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(data))??"";
                if(source.StartsWith("vo/")||source.Contains("libplacebo")){
                    var message=Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(data,16))??"";
                    if(new[]{"shader","glsl","spir-v","hook"}.Any(x=>message.Contains(x,StringComparison.OrdinalIgnoreCase))
                        &&new[]{"fail","error","invalid","could not","unable"}.Any(x=>message.Contains(x,StringComparison.OrdinalIgnoreCase)))
                        ShaderError.Invoke();
                }
            }
            if(waitingForStop&&code!=16)continue;
            // FILE_LOADED, VIDEO/AUDIO_RECONFIG, PROPERTY_CHANGE, QUEUE_OVERFLOW
            if(code is 8 or 17 or 18 or 22 or 24)formatDirty=true;
            if(code==6){ready=false;end=null;restarted=false;}
            if(code==8){ready=true;end=null;}
            if(code==21)restarted=true;
            if(code==7)end=Marshal.ReadInt32(Marshal.ReadIntPtr(e,16));
            if(code==16){
                var data=Marshal.ReadIntPtr(e,16);
                if(Marshal.ReadInt32(data)>0){
                    var args=Marshal.ReadIntPtr(data,8);
                    Mouse?.Invoke(Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(args))??"");
                }
            }
        }
        return (ready,end,restarted);
    }
    public void Dispose(){var old=h;h=0;if(old!=0)_=Task.Run(()=>mpv_terminate_destroy(old));}
}


