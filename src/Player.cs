using System.Globalization;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Templates;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace Luma;

// Keep the hit region wider than the rail. Capture the pointer during scrubbing
// and commit exactly once, so dragging never starts a stream of network seeks.
sealed class ScrubBar:Control
{
    public double Maximum=1;
    public Func<double,int,double[]>? Heat;
    double position,buffered;
    public double Value {get=>position;set{if(position==value)return;position=value;InvalidateVisual();}}
    public double Buffered {get=>buffered;set{if(buffered==value)return;buffered=value;InvalidateVisual();}}
    public bool Dragging {get;private set;}
    public event Action<double>? DragValueChanged;
    public event Action<double>? Commit;
    public event Action<double,double>? Preview;
    public event Action? Leave;
    public IBrush Color=Brushes.White;
    public ScrubBar(){
        Height=24;Cursor=new(StandardCursorType.Hand);
        VerticalAlignment=VerticalAlignment.Center;
    }
    const double Pad=8;
    double At(PointerEventArgs e)=>Math.Clamp((e.GetPosition(this).X-Pad)/Math.Max(Bounds.Width-Pad*2,1),0,1);
    protected override void OnPointerEntered(PointerEventArgs e){base.OnPointerEntered(e);InvalidateVisual();}
    protected override void OnPointerPressed(PointerPressedEventArgs e){
        if(!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)return;
        Dragging=true;e.Pointer.Capture(this);Value=At(e)*Maximum;e.Handled=true;
        DragValueChanged?.Invoke(Value);
    }
    protected override void OnPointerMoved(PointerEventArgs e){
        double f=At(e);
        if(Dragging&&Value!=f*Maximum){
            Value=f*Maximum;
            DragValueChanged?.Invoke(Value);
        }
        Preview?.Invoke(f*Maximum,Pad+f*(Bounds.Width-Pad*2));
        InvalidateVisual();
    }
    protected override void OnPointerReleased(PointerReleasedEventArgs e){
        if(!Dragging)return;
        Value=At(e)*Maximum;
        Dragging=false;e.Pointer.Capture(null);Commit?.Invoke(Value);
        e.Handled=true;
    }
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e){Dragging=false;Leave?.Invoke();InvalidateVisual();}
    protected override void OnPointerExited(PointerEventArgs e){Leave?.Invoke();InvalidateVisual();}
    static readonly IBrush Empty=Brush.Parse("#2AFFFFFF"),Cache=Brush.Parse("#55FFFFFF");
    public override void Render(DrawingContext ctx){
        ctx.FillRectangle(Brushes.Transparent,new Rect(Bounds.Size));
        var width=Math.Max(0,Bounds.Width-Pad*2);
        if(width>0&&Heat?.Invoke(Maximum,Math.Clamp((int)(width/3),1,800)) is {Length:>0} heat){
            double step=width/heat.Length;
            for(int i=0;i<heat.Length;i++){
                if(heat[i]<=0)continue;
                double height=1+heat[i]*7;
                ctx.FillRectangle(Cache,new Rect(Pad+i*step,9-height,step*.85,height));
            }
        }
        bool active=Dragging||IsPointerOver;
        double thickness=active?6:4;
        double corner=thickness/2;
        double x=width*Math.Clamp(Value/Maximum,0,1);
        void Segment(IBrush brush,double length){
            if(length>0)ctx.DrawRectangle(brush,null,new Rect(Pad,(Height-thickness)/2,length,thickness),corner,corner);
        }
        Segment(Empty,width);
        Segment(Cache,width*Math.Clamp(Buffered/Maximum,0,1));
        Segment(Color,x);
        double radius=active?7.5:6;
        ctx.DrawEllipse(Brushes.White,null,new Point(x+Pad,Height/2),radius,radius);
    }
}

partial class MainWindow
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern bool GetSystemPowerStatus(out BatteryStatus data);
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct BatteryStatus
    {
        public byte AC, Flags, Percent, Saver;
        public uint Remaining, Full;
    }

    static readonly Dictionary<string,Geometry> HudShapes=new();
    static Geometry HudSymbol(string name){
        if(!HudShapes.TryGetValue(name,out var data)){
            data=Geometry.Parse(SymbolPath(name));
            HudShapes.Add(name,data);
        }
        return data;
    }
    static PathIcon HudIcon(string name,double size,IBrush? foreground=null)=>new(){
        Data=HudSymbol(name),Width=size,Height=size,
        Foreground=foreground??Brushes.White,
        VerticalAlignment=VerticalAlignment.Center,
        HorizontalAlignment=HorizontalAlignment.Center
    };
    enum GlassKind { Icon, Text, Row }
    Button GlassButton(Control? content,string tip,Action click,double width=34,double height=34,
        double radius=8,IBrush? idleBg=null,IBrush? hoverBg=null,IBrush? border=null,double borderWidth=0,bool shadow=false,
        GlassKind kind=GlassKind.Icon){
        var rest=idleBg??Brushes.Transparent;
        var over=hoverBg??B("#22FFFFFF");
        var press=B("#32FFFFFF");
        var b=new MotionButton(this){
            Content=content,Width=width,Height=height,
            Background=rest,Foreground=Brushes.White,
            BorderBrush=border??Brushes.Transparent,BorderThickness=new(borderWidth),
            CornerRadius=new(radius),Padding=new(0),
            Cursor=new Cursor(StandardCursorType.Hand),
            HorizontalContentAlignment=HorizontalAlignment.Center,
            VerticalContentAlignment=VerticalAlignment.Center
        };
        b.Template=new FuncControlTemplate<Button>((button,scope)=>{
            var chrome=new Border{
                CornerRadius=button.CornerRadius,
                Background=button.Background,
                BorderBrush=button.BorderBrush,
                BorderThickness=button.BorderThickness,
                Padding=button.Padding,
                BoxShadow=shadow?Luma.Theme.ElevatedShadow:default,
                Child=new ContentPresenter{
                    Name="GlassContent",
                    Content=button.Content,
                    ContentTemplate=button.ContentTemplate,
                    Background=Brushes.Transparent,
                    BorderThickness=new(0),
                    Foreground=button.Foreground,
                    FontSize=button.FontSize,
                    FontWeight=button.FontWeight,
                    HorizontalAlignment=button.HorizontalContentAlignment,
                    VerticalAlignment=button.VerticalContentAlignment
                }
            };
            void UpdateBackground(){
                chrome.Background=!button.IsEffectivelyEnabled ? button.Background
                    : button.IsPressed ? press : button.IsPointerOver ? over : button.Background;
            }
            UpdateBackground();
            AnimateButton(button,chrome,icon:kind==GlassKind.Icon,scale:kind!=GlassKind.Row);
            button.PropertyChanged+=(_,e)=>{
                var presenter=(ContentPresenter)chrome.Child!;
                if(e.Property==Button.ContentProperty)presenter.Content=button.Content;
                else if(e.Property==Button.ForegroundProperty)presenter.Foreground=button.Foreground;
                else if(e.Property==Button.FontSizeProperty)presenter.FontSize=button.FontSize;
                else if(e.Property==Button.FontWeightProperty)presenter.FontWeight=button.FontWeight;
                else if(e.Property==Button.BackgroundProperty||e.Property==Button.IsPointerOverProperty||
                    e.Property==Button.IsPressedProperty||e.Property==Button.IsEffectivelyEnabledProperty)UpdateBackground();
                else if(e.Property==Button.BorderBrushProperty)chrome.BorderBrush=button.BorderBrush;
                else if(e.Property==Button.BorderThicknessProperty)chrome.BorderThickness=button.BorderThickness;
                else if(e.Property==Button.PaddingProperty)chrome.Padding=button.Padding;
                else if(e.Property==Button.CornerRadiusProperty)chrome.CornerRadius=button.CornerRadius;
            };
            return chrome;
        });
        b.Click+=(_,_)=>click();
        ToolTip.SetTip(b,tip);
        b.SetValue(Avalonia.Automation.AutomationProperties.NameProperty,tip);
        return b;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern uint GetDoubleClickTime();
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);
    static void EnsureOverlayAbove(Window owner, Window overlay){
        if(!overlay.IsVisible)return;
        var plH=owner.TryGetPlatformHandle()?.Handle??IntPtr.Zero;
        var ovH=overlay.TryGetPlatformHandle()?.Handle??IntPtr.Zero;
        if(plH==IntPtr.Zero||ovH==IntPtr.Zero)return;
        var above=GetWindow(plH,3); // GW_HWNDPREV
        if(above==ovH)return;
        for(var (i,cur)=(0,above);i<512&&cur!=IntPtr.Zero;i++,cur=GetWindow(cur,3))
            if(cur==ovH)return;
        SetWindowPos(ovH,above,0,0,0,0,0x0213); // SWP_NOSIZE|SWP_NOMOVE|SWP_NOACTIVATE|SWP_NOOWNERZORDER
    }
    bool playing;
    public async Task Play(Item i, Item? next=null,string? file=null)
    {
        if(playing)return;
        playing=true;
        try{await PlayerDialog(i,next,file);}
        finally{
            playing=false;
            if(current!=null&&IsVisible)Go(current,false);
        }
    }

    async Task PlayerDialog(Item item,Item? next,string? file)
    {
        bool local=file!=null;
        var library=local?vm.Downloads:null;
        var offlineExtras=library?.Extras(item.Id);
        var api=Api;
        var window=new Window{
            SystemDecorations=SystemDecorations.None,
            Title=item.Title,Icon=Icon,Width=Math.Max(850,Bounds.Width-64),Height=Math.Max(510,Bounds.Height-48),
            MinWidth=480,MinHeight=350,Background=Brushes.Black,Foreground=Brushes.White,FontFamily=FontFamily,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,RequestedThemeVariant=ThemeVariant.Dark
        };
        var screen=new VideoHost();
        // A Win32 child HWND is always above the Avalonia scene. Keep controls in
        // an owned, transparent client-sized window to preserve native video output.
        var overlay=new Window{
            Title="Luma controls",ShowInTaskbar=false,ShowActivated=false,
            CanResize=false,SystemDecorations=SystemDecorations.None,
            Background=Brushes.Transparent,TransparencyLevelHint=[WindowTransparencyLevel.Transparent],
            Foreground=Brushes.White,FontFamily=FontFamily,RequestedThemeVariant=ThemeVariant.Dark
        };
        ApplyTextRendering(window);
        ApplyTextRendering(overlay);
        Luma.Theme.ApplyTheme(overlay,false,AccentColor);

        var glass=B("#9912141B");
        var glassRim=B("#20FFFFFF");
        var status=T("正在连接媒体服务器…",18,Brushes.White,true);
        var format=T("",12,B("#D1D5DB"),false,4);
        var clock=T("00:00  /  00:00",16,Brushes.White,false,1,FontWeight.SemiBold);
        var timeline=new ScrubBar{Name="PlaybackTimeline",IsEnabled=false,Color=Accent};
        string volumeKey=PlayerKey("volume"),muteKey=PlayerKey("mute");
        int gain=int.TryParse(vm.Db.Get(volumeKey),out var saved)&&saved is >=0 and <=100?saved:100;
        bool muted=vm.Db.Get(muteKey)=="yes";
        int savedGain=gain;
        bool savedMute=muted;
        var level=new ScrubBar{Name="PlaybackVolume",Maximum=100,Value=muted?0:gain,Width=88,Color=Brushes.White};
        var marker=T("",15,B("#0B0C0F"),false,1,FontWeight.SemiBold);
        var hint=new Border{
            Background=B("#F4F5F7"),Child=marker,CornerRadius=new(6),Padding=new(8,3),
            BoxShadow=Luma.Theme.ElevatedShadow,IsVisible=false,
            IsHitTestVisible=false,HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Center
        };
        bool locked=false;
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(250)};
        Mpv? mpv=null;
        VideoEnhancer? enhancer=null;
        string enhancementKey="video-enhancement:"+api.Account.Key;
        if(!Enum.TryParse<Enhancement>(vm.Db.Get(enhancementKey,"Off"),out var preferred)||!Enum.IsDefined(preferred))
            preferred=Enhancement.Off;
        bool? shownBuffering=null;
        StreamPlan? plan=null;
        long ticks=item.Start;
        bool active=false,busy=false,closed=false,paused=false,offline=false,conflict=false;
        long previousServerTicks=ticks;
        DateTime lastReport=DateTime.MinValue;
        var serial=new SemaphoreSlim(1,1);
        Task pending=Task.CompletedTask;
        WindowState lastWindow=WindowState.Normal;
        DateTime lastInput=DateTime.UtcNow;

        // Only serialize progress from this dialog. A failed connection must not overwrite
        // another client's newer progress when connectivity returns.
        async Task Sync(Item media,StreamPlan source,long pos,bool pause,string suffix)
        {
            await serial.WaitAsync();
            try{
                if(conflict)return;
                if(offline){
                    var remote=(await api.Detail(media.Id)).Start;
                    if(Math.Abs(remote-previousServerTicks)>TimeSpan.TicksPerSecond*15){
                        status.Text="其他设备已更新进度，本次不再覆盖";
                        conflict=true;return;
                    }
                }
                await api.Report(media,source,pos,pause,suffix);
                previousServerTicks=pos;
                offline=false;
            }catch{
                offline=true;
                shownBuffering=null;
                status.Text="进度同步暂时中断，稍后自动重试";
            }finally{serial.Release();}
        }
        Task Report(string suffix="/Progress"){
            if(!active||plan==null)return pending;
            lastReport=DateTime.UtcNow;
            if(local){
                try{
                    if(suffix!="")library!.SavePosition(item.Id,ticks,ticks/1e7>=timeline.Maximum-.5);
                    if(suffix=="/Stopped"&&!offlineView)_=library!.SyncProgress();
                }
                catch(Exception e) when(e is IOException or UnauthorizedAccessException){status.Text="无法保存离线进度";}
                return Task.CompletedTask;
            }
            return pending=Sync(item,plan,ticks,paused,suffix);
        }
        void Full(){
            lastInput=DateTime.UtcNow;
            if(window.WindowState==WindowState.FullScreen)window.WindowState=lastWindow;
            else{lastWindow=window.WindowState;window.WindowState=WindowState.FullScreen;}
        }
        static string Seconds(double v)=>v.ToString("0.###",CultureInfo.InvariantCulture);
        static string Duration(double v){
            var t=TimeSpan.FromSeconds(Math.Clamp(v,0,359999));
            return (t.TotalHours>=1?$"{(int)t.TotalHours:00}:":"")+$"{t.Minutes:00}:{t.Seconds:00}";
        }
        void Change(string key,string value)=>mpv?.Cmd("set",key,value);
        void Seek(double position){
            if(!active||mpv==null)return;
            position=Math.Clamp(position,0,timeline.Maximum);
            ticks=(long)(position*TimeSpan.TicksPerSecond);
            timeline.Value=position;
            clock.Text=Duration(position)+"  /  "+Duration(timeline.Maximum);
            mpv.Cmd("seek",Seconds(position),"absolute+exact");
            _=Report();
        }
        static Border HairDivider(double height=14)=>new(){
            Width=1,Height=height,Background=B("#22FFFFFF"),
            VerticalAlignment=VerticalAlignment.Center,Margin=new(3,0)
        };
        var skips=new SegmentController(this,api,Seek);
        var comments=new Canvas{Name="Comments",ClipToBounds=true,IsHitTestVisible=false,Margin=new(0,66,0,0)};
        var toastText=T("",13,B("#F3F4F6"),false,2);
        var toast=new Border{
            Child=toastText,Background=B("#EB14171F"),BorderBrush=B("#22FFFFFF"),BorderThickness=new(1),
            Padding=new(14,8),CornerRadius=new(10),BoxShadow=Luma.Theme.ElevatedShadow,
            HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Bottom,
            Margin=new(0,0,0,108),MaxWidth=380,IsVisible=false,IsHitTestVisible=false
        };
        DateTime toastEnd=DateTime.MinValue;
        Border? volumeToast=null;
        void Feedback(string message){
            toastText.Text=message;
            if(volumeToast!=null&&!level.Dragging)volumeToast.IsVisible=false;
            AnimateToast(toast,true);toastEnd=DateTime.UtcNow.AddSeconds(3);
        }
        timeline.Heat=(duration,buckets)=>DanmakuHeat(comments,duration,buckets);
        Action resetPicker=()=>{};
        var danmaku=DanmakuSettings(overlay,comments,
            ()=>active&&mpv!=null?mpv.Num("time-pos"):double.NaN,Feedback,local?null:ct=>api.Danmaku(item.Id,ct),
            host=>resetPicker=AddDandanPicker(host,comments,()=>item,api.Account.Key,Feedback));
        async Task AutoComments(){
            var media=item;
            try{
                if(local&&offlineExtras?.DanmakuPath is string path){
                    await LoadDanmaku(comments,path);
                    return;
                }
                var config=GetDandan(api.Account.Key);
                DandanResolver.Result? result=null;
                int count=await LoadExternalDanmaku(comments,async ct=>{
                    result=await DandanResolver.Resolve(api.Account,media,config,local,ct);
                    return result?.Bytes??throw new OperationCanceledException();
                },"自动匹配",false);
                if(count>0&&!closed&&media.Id==item.Id&&result!=null)SetDanmakuSource(comments,result.Source);
            }
            catch(OperationCanceledException){}
            catch(Exception error){if(!closed)Feedback(local?"无法读取本地弹幕":DanmakuError(error));}
        }
        var advanced=PlaybackOptions(Change);
        string? loadedId=null;

        var playShape=HudSymbol("play_filled");
        var pauseShape=HudSymbol("pause_filled");
        var face=new PathIcon{
            Data=pauseShape,Width=28,Height=28,Foreground=Brushes.White,
            HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center
        };
        var pauseButton=GlassButton(face,"播放 / 暂停   Space",()=>mpv?.Cmd("cycle","pause"),
            width:64,height:64,radius:32,idleBg:B("#B812141B"),hoverBg:B("#CC1E222D"),
            border:B("#40FFFFFF"),borderWidth:1,shadow:false);
        var previous=GlassButton(HudIcon("replay_10",24),"快退 10 秒   ←",()=>Seek(ticks/1e7-10),
            width:48,height:48,radius:24,idleBg:B("#6612141B"),hoverBg:B("#AA1E222D"),
            border:B("#24FFFFFF"),borderWidth:1);
        var forward=GlassButton(HudIcon("forward_10",24),"快进 10 秒   →",()=>Seek(ticks/1e7+10),
            width:48,height:48,radius:24,idleBg:B("#6612141B"),hoverBg:B("#AA1E222D"),
            border:B("#24FFFFFF"),borderWidth:1);

        var volumeIcon=HudIcon(level.Value==0?"mute":"volume",17);
        var fullIcon=HudIcon("fullscreen",17);
        var fullscreen=GlassButton(fullIcon,"切换全屏   F",Full,34,34,8);
        var backButton=GlassButton(HudIcon("arrow_back",18),"返回媒体库   Esc",()=>window.Close(),34,34,8);
        var retry=new MotionButton(this){
            Content="重试",FontSize=12,FontWeight=FontWeight.Medium,
            Background=B("#F4F5F7"),Foreground=B("#0B0C0F"),
            CornerRadius=new(7),Padding=new(12,5),BorderThickness=new(0),
            Cursor=new Cursor(StandardCursorType.Hand),IsVisible=false
        };
        retry.Classes.Add("luma-btn-hero");
        var quality=Quality(null);
        var nextButton=GlassButton(HudIcon("skip",16),"下一集   N",()=>{},32,32,7);
        retry.Name="RetryPlayback";
        quality.Name="PlaybackQuality";
        var stage=T("",18,Brushes.White,true,2);stage.Name="PlaybackStage";
        var timing=T("",13,B("#D1D5DB"));timing.Name="PlaybackTiming";
        var history=T("",12,B("#D1D5DB"),false,3);
        var cancel=GlassButton(T("取消",13,Brushes.White),"取消等待",()=>{},62,32,7,B("#20FFFFFF"),kind:GlassKind.Text);
        cancel.Name="CancelPlayback";
        var original=GlassButton(T("切回原画",13,Brushes.White),"切回原画",()=>{},92,32,7,B("#20FFFFFF"),kind:GlassKind.Text);
        original.Name="OriginalPlayback";
        original.IsVisible=false;
        var actions=Row(10,cancel,original,retry);
        actions.HorizontalAlignment=HorizontalAlignment.Center;
        stage.HorizontalAlignment=timing.HorizontalAlignment=HorizontalAlignment.Center;
        var loading=new Border{
            Background=B("#EE151720"),BorderBrush=glassRim,BorderThickness=new(1),CornerRadius=new(16),
            Padding=new(28,20),MaxWidth=480,MinWidth=340,IsVisible=false,
            HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,
            Child=Stack(14,stage,timing,actions)
        };
        CancellationTokenSource? request=null;
        Task cleanup=Task.CompletedTask;
        var watch=new System.Diagnostics.Stopwatch();
        TimeSpan? resolved=null;
        bool headers=false,forced=false;
        int reconnects=0;
        long stableSince=0,bufferingSince=0;
        bool resumePaused=false;
        const int maxReconnects=3;
        void Recover(){
            if(reconnects>=maxReconnects){
                Fail("多次重连失败，可从当前位置重试");return;
            }
            if(active)resumePaused=paused;
            _=Load(force:forced,recover:true);
        }
        void ShowTime(){
            var info=resolved??watch.Elapsed;
            var frame=watch.Elapsed-info;
            timing.Text=local?$"本地打开  {watch.Elapsed.TotalSeconds:0.0} 秒":
                $"播放信息  {info.TotalSeconds:0.0} 秒"+(resolved!=null?$"    ·    首帧等待  {frame.TotalSeconds:0.0} 秒":"");
            history.Text=timing.Text;
        }
        void Release(){
            request?.Cancel();request?.Dispose();request=null;
            if(plan!=null){
                _=Report("/Stopped");
                if(plan.Transcode)cleanup=Task.WhenAll(cleanup,api.StopEncoding(plan));
                plan=null;
                enhancer?.Unload();
                mpv?.Stop();
            }
            active=false;busy=false;timeline.IsEnabled=false;
        }
        void Fail(string reason){
            watch.Stop();ShowTime();Release();
            stage.Text=reason;loading.IsVisible=true;cancel.IsVisible=false;
            retry.IsVisible=true;quality.IsEnabled=true;
        }
        cancel.Click+=(_,_)=>Fail("已取消播放");
        original.Click+=(_,_)=>{
            if(quality.SelectedIndex!=0)quality.SelectedIndex=0;
            else _=Load();
        };
        retry.Click+=(_,_)=>_=Load(force:forced);
        quality.SelectionChanged+=(_,_)=>_=Load();
        nextButton.Click+=(_,_)=>_=Advance();
        nextButton.IsVisible=!local&&item.Type=="Episode";
        async Task FindNext(Item media){
            try{
                if(media.SeriesId==null)return;
                var episodes=await api.List($"Shows/{media.SeriesId}/Episodes?userId={api.U}&startItemId={media.Id}&limit=2&fields=Overview");
                if(item.Id==media.Id&&!closed){
                    int index=Array.FindIndex(episodes,x=>x.Id==media.Id);
                    next=index>=0?episodes.ElementAtOrDefault(index+1):null;
                    nextButton.IsEnabled=next!=null;
                }
            }catch{if(item.Id==media.Id)nextButton.IsEnabled=false;}
        }
        async Task Advance(){
            if(next!=null&&!busy)await Load(next);
        }
        async Task Load(Item? replacement=null,bool force=false,bool recover=false){
            if(closed||mpv==null)return;
            Release();
            if(!recover){reconnects=0;resumePaused=false;}
            bufferingSince=0;
            request=new CancellationTokenSource();
            var token=request.Token;
            busy=true;quality.IsEnabled=false;retry.IsVisible=false;
            forced=force;headers=false;resolved=null;watch.Restart();
            loading.IsVisible=cancel.IsVisible=true;
            original.IsVisible=!local&&(Rate!=0||force);
            stage.Text=local?"正在打开本地文件…":"正在获取播放信息…";
            ShowTime();
            try{
                if(recover){
                    int delay=2<<reconnects++;
                    watch.Reset();
                    retry.IsVisible=true;
                    timing.Text=$"保留播放位置  {Duration(ticks/1e7)}";
                    for(int remaining=delay;remaining>0;remaining--){
                        stage.Text=$"网络中断，{remaining} 秒后重连（{reconnects}/{maxReconnects}）";
                        await Task.Delay(1000,token);
                    }
                    stage.Text="正在重新连接服务器…";
                    watch.Restart();ShowTime();
                }
                format.Text="";
                shownBuffering=null;
                if(replacement!=null){
                    item=replacement;next=null;ticks=item.Start;
                    window.Title=item.Title;
                    previousServerTicks=ticks;offline=false;conflict=false;
                }
                if(loadedId!=item.Id){
                    if(loadedId!=null){resetPicker();ClearDanmaku(comments);}
                    loadedId=item.Id;
                    _=skips.Load(item,local);
                    if((local&&offlineExtras?.DanmakuPath!=null)||vm.Db.Get("danmu-auto:"+api.Account.Key,"关闭")=="开启")_=AutoComments();
                }
                nextButton.IsEnabled=next!=null;
                if(!local&&item.Type=="Episode"&&next==null)_=FindNext(item);
                status.Text=item.Title;
                var source=local?new StreamPlan(file!,new Source(item.Id,null,true,[],null),null,"Local",false)
                          :await api.Resolve(item,Rate,force,token);
                if(token.IsCancellationRequested||closed)return;
                resolved=watch.Elapsed;
                plan=source;
                original.IsVisible=source.Transcode&&(Rate!=0||force);
                mpv.Poll();
                Change("pause",resumePaused?"yes":"no");
                var loadOptions="start="+Seconds(ticks/1e7);
                // Limit HLS read-ahead per file. mpv restores direct-play defaults on the next load.
                if(plan.Transcode)loadOptions+=",cache-secs=60,demuxer-max-bytes=40MiB,demuxer-max-back-bytes=12MiB";
                mpv.Cmd("loadfile",plan.Url,"replace","-1",loadOptions);
                stage.Text=local?"正在打开本地文件…":plan.Transcode?"正在等待服务器转码…":"正在读取原画…";
            }catch(Exception e){
                if(token.IsCancellationRequested)return;
                if(!local&&Server.TransientPlaybackFailure(e)){Recover();return;}
                Fail(e is HttpRequestException {HttpRequestError:HttpRequestError.SecureConnectionError}
                    ?"无法建立安全连接，请检查服务器证书":"无法打开媒体，请检查登录状态或转码权限");
            }finally{if(!token.IsCancellationRequested){busy=false;quality.IsEnabled=true;}}
        }
        var popover=new Border{
            Name="PlaybackMenu",
            CornerRadius=new(14),Padding=new(14),
            Background=B("#EB14171F"),BorderBrush=B("#22FFFFFF"),BorderThickness=new(1),
            BoxShadow=Luma.Theme.ElevatedShadow,
            IsVisible=false,HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Top,
            Margin=new Thickness(18,70,20,0)
        };

        bool dismissing=false;
        void Dismiss(){
            resetPicker();
            dismissing=true;
            AnimatePopover(popover,false,()=>{popover.Child=null;dismissing=false;});
            lastInput=DateTime.UtcNow;
        }
        void ShowSheet(Control body,bool fromFooter=false){
            resetPicker();
            if(!dismissing&&popover.IsVisible&&popover.Child==body){Dismiss();return;}
            dismissing=false;
            AnimateToast(toast,false);
            popover.VerticalAlignment=fromFooter?VerticalAlignment.Bottom:VerticalAlignment.Top;
            popover.Child=body;
            AnimatePopover(popover,true);
        }
        void AddChoice(StackPanel list,string label,Action select,bool selected=false){
            var mark=T(selected?"✓":"",14,Accent);
            mark.Width=22;
            var row=Pair(mark,T(label,13,selected?Accent:Brushes.White),"Auto,*");
            var choice=GlassButton(row,label,()=>{Dismiss();select();},
                double.NaN,34,7,selected?B("#1FFFFFFF"):Brushes.Transparent,kind:GlassKind.Row);
            choice.HorizontalAlignment=choice.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            choice.Padding=new(8,0);
            list.Children.Add(choice);
        }
        void ShowChoices(Button sender,StackPanel list,double width){
            if(!dismissing&&popover.Child is ScrollViewer menu&&menu.Tag==sender){Dismiss();return;}
            ShowSheet(new ScrollViewer{
                Tag=sender,Content=list,Width=width,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled
            },true);
        }
        void Tracks(Button sender,bool subs)
        {
            if(mpv==null||plan==null)return;
            string key=subs?"sid":"aid";
            var choices=Stack(2);
            void Option(string label,Action select,bool selected=false)=>AddChoice(choices,label,select,selected);
            if(subs)Option("关闭字幕",()=>Change(key,"no"),mpv.Get(key)=="no");
            for(int j=0;j<mpv.Num("track-list/count");j++){
                var path=$"track-list/{j}/";
                if(mpv.Get(path+"type")!=(subs?"sub":"audio"))continue;
                string id=mpv.Get(path+"id");
                var selected=mpv.Get(path+"selected")=="yes";
                var title=mpv.Get(path+"title");
                if(title.Contains("://"))title="";
                Option($"{id}   {mpv.Get(path+"lang")}   {title}  {mpv.Get(path+"codec")}",()=>Change(key,id),selected);
            }
            if(subs){
                foreach(var track in plan.Source.MediaStreams??[]){
                    if(!track.IsExternal||track.Type!="Subtitle")continue;
                    var ext=track.Codec switch{"ass"=>"ass","ssa"=>"ssa","vtt"=>"vtt",_=>"srt"};
                    Option("服务器 · "+(track.DisplayTitle??track.Index.ToString()),()=>_=Safe(async()=>{
                        var relative=track.DeliveryUrl??$"Videos/{item.Id}/{plan.Source.Id}/Subtitles/{track.Index}/Stream.{ext}";
                        mpv.Cmd("sub-add",api.LocalUrl(relative),"select",track.DisplayTitle??"外挂字幕");
                        await Task.CompletedTask;
                    }));
                }
                Option("载入本地字幕…",()=>_=Safe(async()=>{
                    var paths=await overlay.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions{
                        Title="选择字幕",FileTypeFilter=[new FilePickerFileType("字幕文件"){Patterns=["*.srt","*.ssa","*.ass","*.vtt","*.sub","*.sup"]}]});
                    if(paths.FirstOrDefault()?.TryGetLocalPath() is string file)mpv.Cmd("sub-add",file,"select");
                }));
                Option("字幕大小、延迟与样式…",()=>OpenOptions(0,true));
            }
            if(choices.Children.Count==0)Option("无可用音轨",()=>{});
            ShowChoices(sender,choices,300);
        }
        var audio=GlassButton(HudIcon("audio",17),"切换音轨",()=>{},32,32,7);
        var subtitle=GlassButton(HudIcon("subtitles",17),"字幕与延迟",()=>{},32,32,7);

        var battery=T("",12,B("#D1D5DB"));
        var timeOfDay=T("",12,B("#D1D5DB"));
        var network=T("",12,B("#D1D5DB"));
        var decodeLabel=T("HW",12,B("#E5E7EB"),false,1,FontWeight.SemiBold);

        double speed=1;
        var speedLabel=T("1.0×",15,B("#E5E7EB"),false,1,FontWeight.SemiBold);
        void SpeedTo(double value){
            speed=Math.Clamp(value,.25,3);
            speedLabel.Text=speed.ToString("0.0#",CultureInfo.InvariantCulture)+"×";
            speedLabel.Foreground=Math.Abs(speed-1)<.001?B("#E5E7EB"):Accent;
            Change("speed",Seconds(speed));
        }
        double[] speedPresets=[0.5,0.75,1.0,1.25,1.5,2.0,3.0];
        var speedButton=GlassButton(speedLabel,"倍速播放（双击恢复 1.0×）",()=>{},
            width:double.NaN,height:28,radius:7,idleBg:B("#14FFFFFF"),hoverBg:B("#26FFFFFF"),
            border:B("#1CFFFFFF"),borderWidth:1,kind:GlassKind.Text);
        speedButton.MinWidth=46;
        speedButton.Padding=new(8,0);
        speedButton.Name="PlaybackSpeed";
        audio.Name="PlaybackAudio";
        subtitle.Name="PlaybackSubtitle";
        speedButton.Click+=(_,_)=>{
            var items=Stack(2);
            foreach(var preset in speedPresets){
                bool isCurrent=Math.Abs(speed-preset)<.01;
                var label=preset.ToString("0.0#",CultureInfo.InvariantCulture)+"×";
                AddChoice(items,label,()=>SpeedTo(preset),isCurrent);
            }
            ShowChoices(speedButton,items,98);
        };
        speedButton.DoubleTapped+=(_,e)=>{SpeedTo(1);e.Handled=true;};

        var surface=new Grid{Background=B("#01000000")};
        var panel=new Grid();
        var buttons=new Grid();
        var backdrop=new Border{
            Background=new LinearGradientBrush{
                StartPoint=new(0,0,RelativeUnit.Relative),EndPoint=new(0,1,RelativeUnit.Relative),
                GradientStops=new(){
                    new(Color.Parse("#88000000"),0),
                    new(Color.Parse("#00000000"),.22),
                    new(Color.Parse("#00000000"),.68),
                    new(Color.Parse("#A6000000"),1)}
            }
        };
        var chapters=Stack(2);
        var chapterScroller=new ScrollViewer{Content=chapters,Width=264,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        var chapterButton=GlassButton(HudIcon("chapters",18),"章节",()=>{},34,34,8);
        chapterButton.Name="Chapters";
        chapterButton.Click+=(_,_)=>{
            if(mpv==null)return;
            chapters.Children.Clear();
            int count=(int)mpv.Num("chapters");
            for(int j=0;j<count;j++){
                var pos=mpv.Num($"chapter-list/{j}/time");
                var label=mpv.Get($"chapter-list/{j}/title");
                if(string.IsNullOrWhiteSpace(label))label=$"章节 {j+1:00}";
                bool isCurrent=j==mpv.Num("chapter");
                var stamp=T(Duration(pos),12,isCurrent?Accent:B("#9CA3AF"),false,1,FontWeight.Medium);
                stamp.MinWidth=48;
                var nameText=T(label,13,isCurrent?Brushes.White:B("#D1D5DB"),false,1,isCurrent?FontWeight.Medium:FontWeight.Normal);
                var jump=GlassButton(Pair(stamp,nameText,"Auto,*"),label,()=>{Dismiss();Seek(pos);},
                    width:double.NaN,height:double.NaN,radius:8,
                    idleBg:isCurrent?B("#1FFFFFFF"):Brushes.Transparent,hoverBg:B("#24FFFFFF"),kind:GlassKind.Row);
                jump.HorizontalAlignment=HorizontalAlignment.Stretch;
                jump.HorizontalContentAlignment=HorizontalAlignment.Stretch;
                jump.Padding=new(10,8);
                chapters.Children.Add(jump);
            }
            if(count==0){
                var empty=T("当前视频没有章节标记",13,B("#9CA3AF"));
                empty.Margin=new(8,10);
                chapters.Children.Add(empty);
            }
            ShowSheet(chapterScroller);
        };
        var detail=Stack(10,T("播放信息",14,Brushes.White,true),format,history,
            T("快捷操作",14,Brushes.White,true),
            T("单击 / 空格   播放暂停    ·    双击 / F   全屏\n← →   跳 10 秒    ·    Shift + ← →   跳 1 分钟\n滚轮 / ↑ ↓   音量    ·    M   静音    ·    N   下一集\n+ / −   倍速    ·    P   设置    ·    D   弹幕",12,B("#D1D5DB"),false,8));
        var detailScroll=new ScrollViewer{Content=detail,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        detail.Width=304;
        var infoButton=GlassButton(HudIcon("info",17),"播放信息",()=>ShowSheet(detailScroll),34,34,8);
        var settings=Stack(10,T("播放画质",14,Brushes.White,true),quality);
        quality.HorizontalAlignment=HorizontalAlignment.Stretch;
        settings.Width=206;
        var qualityButton=GlassButton(decodeLabel,"清晰度与码率",()=>ShowSheet(settings),
            width:double.NaN,height:30,radius:7,idleBg:B("#12FFFFFF"),hoverBg:B("#24FFFFFF"),
            border:B("#1CFFFFFF"),borderWidth:1,kind:GlassKind.Text);
        qualityButton.MinWidth=38;qualityButton.Padding=new(8,0);
        qualityButton.IsVisible=!local;

        var enhancementLabel=T("增强",12,Brushes.White,true);
        var enhancementStatus=T("",12,B("#BFC9D9"),false,3);
        enhancementStatus.Name="EnhancementStatus";
        var enhancementList=Stack(4);
        var enhancementSheet=new ScrollViewer{
            Width=258,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
            Content=Stack(10,T("画质增强",14,Brushes.White,true),enhancementList,enhancementStatus)
        };
        var enhancementButton=GlassButton(enhancementLabel,"画质增强   Q",()=>ShowSheet(enhancementSheet),
            56,36,18,glass,B("#38FFFFFF"),glassRim,1,kind:GlassKind.Text);
        enhancementButton.Name="PlaybackEnhancement";
        var marks=new Dictionary<Enhancement,TextBlock>();
        void RefreshEnhancement(){
            foreach(var (mode,mark) in marks)mark.Text=mode==preferred?"✓":"";
            var current=active?enhancer?.Active??Enhancement.Off:Enhancement.Off;
            enhancementLabel.Text=current switch{
                Enhancement.Fsr=>"FSR",Enhancement.Off=>"增强",_=>"A4K "+current
            };
            enhancementLabel.Foreground=current==Enhancement.Off?Brushes.White:Accent;
            var reason=active?enhancer?.Reason:"等待视频画面";
            enhancementStatus.Text="当前画面  ·  "+current.Label()+
                (!string.IsNullOrEmpty(reason)?"\n"+reason:current!=Enhancement.Off?$"  ·  {enhancer!.RenderMs:F2} ms":"");
        }
        foreach(var mode in Enum.GetValues<Enhancement>()){
            var mark=T("",14,Accent,true);
            mark.Width=22;
            marks.Add(mode,mark);
            string note=mode switch{
                Enhancement.A=>"线条修复",Enhancement.B=>"柔和修复",Enhancement.C=>"降噪放大",
                Enhancement.Fsr=>"通用超分",_=>"关闭增强"
            };
            var row=Pair(Row(3,mark,T(mode.Label(),13,Brushes.White,true)),T(note,12,B("#BFC9D9")),"*,Auto");
            var choice=GlassButton(row,mode.Label()+" · "+note,()=>{
                preferred=mode;
                enhancer?.Choose(mode);
                if(active)enhancer?.Tick();
                RefreshEnhancement();
                try{vm.Db.Put(enhancementKey,mode.ToString());}
                catch(Exception){Feedback("画质偏好保存失败，仅本次生效");}
            },double.NaN,38,8,B("#0EFFFFFF"),kind:GlassKind.Row);
            choice.Name="Enhance"+mode;
            choice.HorizontalAlignment=choice.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            choice.Padding=new(10,0);
            enhancementList.Children.Add(choice);
        }
        RefreshEnhancement();

        var lockIcon=HudIcon("unlock",18);
        var lockButton=GlassButton(lockIcon,"锁定 / 解锁控制面板",()=>{},
            width:40,height:40,radius:20,idleBg:B("#9912141B"),hoverBg:B("#CC1E222D"),
            border:B("#24FFFFFF"),borderWidth:1);
        lockButton.HorizontalAlignment=HorizontalAlignment.Left;
        lockButton.Margin=new(20,0,0,0);
        lockButton.Click+=(_,_)=>{
            locked=!locked;Dismiss();
            buttons.IsVisible=!locked;backdrop.IsVisible=!locked;
            lockIcon.Data=HudSymbol(locked?"lock":"unlock");
        };

        // macOS / iOS-style segmented control inside the popover drawer
        var optionsBody=new Border();
        var optionsTabsGrid=new Grid{ColumnDefinitions=new("*,*,*")};
        var optionsTabs=new Border{
            Background=B("#14FFFFFF"),CornerRadius=new(9),Padding=new(3),
            Margin=new(0,0,0,12),Child=optionsTabsGrid
        };
        var optionsSheet=new Grid{RowDefinitions=new("Auto,*"),Width=348,Children={optionsTabs,optionsBody}};
        Grid.SetRow(optionsBody,1);
        var tabLabels=new[]{"播放设置","弹幕","跳过片段"};
        var tabButtons=new Button[tabLabels.Length];
        void SelectTab(int index,bool animate=true){
            if(index!=1)resetPicker();
            optionsBody.Child=index switch{
                1=>danmaku,
                2=>new ScrollViewer{Content=SegmentOptions(()=>{Dismiss();_=skips.Load(item,local);}),HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled},
                _=>advanced
            };
            for(int i=0;i<tabButtons.Length;i++){
                bool activeTab=i==index;
                tabButtons[i].Background=activeTab?B("#2B303D"):Brushes.Transparent;
                tabButtons[i].BorderBrush=activeTab?B("#1FFFFFFF"):Brushes.Transparent;
                tabButtons[i].Foreground=activeTab?Brushes.White:B("#9CA3AF");
                tabButtons[i].FontWeight=activeTab?FontWeight.SemiBold:FontWeight.Normal;
            }
            if(animate)EnterView(optionsBody,6);
        }
        for(int i=0;i<tabLabels.Length;i++){
            int idx=i;
            var txt=tabLabels[i];
            var tab=GlassButton(new TextBlock{
                Text=txt,FontSize=12,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center
            },txt,()=>{SelectTab(idx);},
                width:double.NaN,height:30,radius:7,idleBg:Brushes.Transparent,hoverBg:B("#12FFFFFF"),borderWidth:1,kind:GlassKind.Row);
            tab.Name="OptionsTab"+i;
            tab.Margin=new(1,0);
            tab.HorizontalAlignment=HorizontalAlignment.Stretch;
            tab.HorizontalContentAlignment=HorizontalAlignment.Center;
            tab.Padding=new(6,0);
            tab.PropertyChanged+=(_,e)=>{
                if(e.Property==Button.ForegroundProperty&&tab.Content is TextBlock tb)tb.Foreground=tab.Foreground;
                else if(e.Property==Button.FontWeightProperty&&tab.Content is TextBlock tb2)tb2.FontWeight=tab.FontWeight;
            };
            Grid.SetColumn(tab,i);
            optionsTabsGrid.Children.Add(tab);
            tabButtons[i]=tab;
        }
        void OpenOptions(int index,bool fromFooter=false){
            bool opening=dismissing||popover.Child!=optionsSheet||!popover.IsVisible;
            if(opening)ShowSheet(optionsSheet,fromFooter||index==1);
            else if(fromFooter||index==1)popover.VerticalAlignment=VerticalAlignment.Bottom;
            SelectTab(index,!opening);
        }
        audio.Click+=(_,_)=>Tracks(audio,false);
        subtitle.Click+=(_,_)=>Tracks(subtitle,true);
        var gear=GlassButton(HudIcon("settings",17),"播放设置与跳过片段   P",()=>{
            if(!dismissing&&popover.Child==optionsSheet)Dismiss();else OpenOptions(0);
        },34,34,8);
        gear.Name="PlaybackOptions";

        var danmuBadgeText=T("弹",14,B("#D1D5DB"),false,1,FontWeight.SemiBold);
        var danmuBadge=new Border{
            BorderBrush=B("#B3FFFFFF"),BorderThickness=new(1.2),CornerRadius=new(5),
            Padding=new(4,0.5),VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center,
            Child=danmuBadgeText
        };
        void UpdateDanmuBadge(){
            bool on=(comments.Tag as CommentSession)?.Switch.IsChecked==true;
            danmuBadge.BorderBrush=on?Accent:B("#B3FFFFFF");
            danmuBadgeText.Foreground=on?Accent:B("#D1D5DB");
        }
        if(comments.Tag is CommentSession dmSession)
            dmSession.Switch.IsCheckedChanged+=(_,_)=>UpdateDanmuBadge();
        UpdateDanmuBadge();
        var danmuButton=GlassButton(danmuBadge,"弹幕   D",()=>{
            if(!dismissing&&popover.Child==optionsSheet&&optionsBody.Child==danmaku)Dismiss();else OpenOptions(1);
        },34,32,7);
        danmuButton.Name="Danmaku";

        var batteryGlyph=new TextBlock{
            Text="\uE83F",FontFamily="Segoe Fluent Icons, Segoe MDL2 Assets",FontSize=13,
            Foreground=B("#D1D5DB"),VerticalAlignment=VerticalAlignment.Center
        };
        var batteryGroup=Row(4,batteryGlyph,battery);
        batteryGroup.VerticalAlignment=VerticalAlignment.Center;
        var metrics=Row(10,batteryGroup,timeOfDay,network);
        metrics.VerticalAlignment=VerticalAlignment.Center;
        var heading=T(item.SeriesName??item.Name,19,Brushes.White,true);
        heading.Name="PlaybackTitle";
        var topLeft=Pair(backButton,heading,"Auto,*");
        heading.Margin=new(12,0);
        var topRight=Row(7,metrics,enhancementButton,qualityButton,fullscreen,chapterButton,infoButton,gear);
        metrics.Margin=new(0,0,8,0);
        foreach(var button in new[]{backButton,qualityButton,fullscreen,chapterButton,infoButton,gear,nextButton}){
            button.Background=glass;button.CornerRadius=new(20);
            button.Height=button.Width=40;button.Padding=new(0);
        }
        fullscreen.Name="PlaybackFullscreen";
        infoButton.Name="PlaybackInfo";
        var header=Pair(topLeft,topRight);
        header.VerticalAlignment=VerticalAlignment.Top;
        header.Margin=new(20,18,20,0);

        var central=Row(52,previous,pauseButton,forward);
        central.HorizontalAlignment=HorizontalAlignment.Center;
        central.VerticalAlignment=VerticalAlignment.Center;

        var volumeValue=T("",16,Brushes.White,false,1,FontWeight.SemiBold);
        volumeValue.TextAlignment=TextAlignment.Center;
        volumeToast=new Border{
            Name="PlaybackVolumeHint",Child=volumeValue,CornerRadius=new(8),
            Width=64,Height=32,
            Background=B("#EB14171F"),BorderBrush=B("#22FFFFFF"),BorderThickness=new(1),
            BoxShadow=Luma.Theme.ElevatedShadow,IsVisible=false,IsHitTestVisible=false
        };
        DateTime hideVolume=DateTime.MinValue;
        void SaveVolume(){
            try{
                if(gain!=savedGain){vm.Db.Put(volumeKey,gain.ToString(CultureInfo.InvariantCulture));savedGain=gain;}
                if(muted!=savedMute){vm.Db.Put(muteKey,muted?"yes":"no");savedMute=muted;}
            }catch(Exception){if(!closed)Feedback("音量保存失败，仅本次生效");}
        }
        void ShowVolume(){
            level.Value=muted?0:gain;
            volumeIcon.Data=HudSymbol(level.Value==0?"mute":"volume");
            volumeValue.Text=$"{level.Value:0}%";
            if(toast.IsVisible)AnimateToast(toast,false);
            volumeToast.IsVisible=true;hideVolume=DateTime.UtcNow.AddMilliseconds(950);
        }
        void SetVolume(double value){
            if(mpv==null||locked)return;
            int target=(int)Math.Clamp(Math.Round(value,MidpointRounding.AwayFromZero),0,100);
            if(target!=gain)Change("volume",Seconds(target));
            if(muted)Change("mute","no");
            gain=target;muted=false;
            ShowVolume();
        }
        void ToggleMute(){
            if(mpv==null||locked)return;
            muted=!muted;
            Change("mute",muted?"yes":"no");
            ShowVolume();
            SaveVolume();
        }
        var volume=GlassButton(volumeIcon,"静音   M",ToggleMute,32,32,7);
        void Sound(int by){
            if(mpv==null||locked)return;
            lastInput=DateTime.UtcNow;
            if(muted&&by<0)return;
            SetVolume((muted?0:gain)+by);
        }

        var volumeGroup=Pair(volume,level,"Auto,Auto");
        var volumeAnchor=new Canvas{
            HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,
            IsHitTestVisible=false,Children={volumeToast}
        };
        Canvas.SetLeft(volumeToast,-volumeToast.Width/2);
        volumeGroup.Children.Add(volumeAnchor);
        var rightDeck=Row(4,volumeGroup,HairDivider(16),speedButton,audio,subtitle,danmuButton);
        rightDeck.VerticalAlignment=VerticalAlignment.Center;
        var rail=new Grid{ColumnDefinitions=new("Auto,*,Auto"),RowDefinitions=new("Auto,Auto"),Children={clock,timeline,rightDeck}};
        Grid.SetColumn(timeline,1);Grid.SetColumn(rightDeck,2);
        rightDeck.HorizontalAlignment=HorizontalAlignment.Right;
        bool? compact=null;
        void LayoutRail(bool small){
            if(compact==small)return;
            compact=small;
            Grid.SetRow(clock,small?1:0);
            Grid.SetRow(rightDeck,small?1:0);
            Grid.SetColumn(timeline,small?0:1);
            Grid.SetColumnSpan(timeline,small?3:1);
            Canvas.SetTop(volumeToast,-volumeToast.Height-29-(small?timeline.Height:0));
            timeline.Margin=new Thickness(0,0,small?0:14,0);
        }
        clock.Margin=new(0,0,14,0);
        timeline.Margin=new(0,0,14,0);
        level.Margin=new(4,0,4,0);
        var bar=new Border{
            Background=glass,BorderBrush=glassRim,BorderThickness=new(1),
            CornerRadius=new(12),Padding=new(16,6),
            BoxShadow=Luma.Theme.ElevatedShadow,Child=rail
        };
        var titleLine=Pair(nextButton,status,"Auto,*");
        titleLine.MinHeight=32;titleLine.Margin=new(4,0,4,0);
        status.Margin=new(8,0,0,0);
        var footer=Stack(8,new Grid{Children={titleLine,hint}},bar);
        footer.Margin=new(20,0,20,18);footer.VerticalAlignment=VerticalAlignment.Bottom;

        void StepSpeed(double step){
            SpeedTo(speed+step);
            Feedback("播放速度  "+speedLabel.Text);
        }
        var upSpeed=GlassButton(T("+",19,Brushes.White),"加速   +",()=>StepSpeed(.25),36,36,18,glass);
        var downSpeed=GlassButton(T("−",19,Brushes.White),"减速   −",()=>StepSpeed(-.25),36,36,18,glass);
        var speedHint=T("1.0×",13,Brushes.White,true);
        speedHint.HorizontalAlignment=HorizontalAlignment.Center;
        var sideSpeed=Stack(9,downSpeed,speedHint,upSpeed);
        sideSpeed.VerticalAlignment=VerticalAlignment.Center;
        sideSpeed.HorizontalAlignment=HorizontalAlignment.Right;
        sideSpeed.Margin=new(0,0,20,0);
        buttons.Children.Add(header);buttons.Children.Add(central);buttons.Children.Add(sideSpeed);
        buttons.Children.Add(loading);
        buttons.Children.Add(footer);buttons.Children.Add(popover);
        panel.Children.Add(backdrop);panel.Children.Add(buttons);panel.Children.Add(lockButton);
        surface.Children.Add(comments);
        surface.Children.Add(panel);
        surface.Children.Add(skips.Button);
        surface.Children.Add(toast);
        // Keep window controls independent of playback HUD fading and locking.
        var minimize=GlassButton(T("−",18,Brushes.White),"最小化",
            ()=>window.WindowState=WindowState.Minimized,42,28,6,glass,B("#A0444850"));
        var maximizeIcon=HudIcon("window_maximize",12);
        var maximize=GlassButton(maximizeIcon,"最大化",
            ()=>window.WindowState=window.WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized,
            42,28,6,glass,B("#A0444850"));
        var captionFullscreen=GlassButton(HudIcon("fullscreen",14),"全屏   F",Full,42,28,6,glass,B("#A0444850"));
        var close=GlassButton(T("×",18,Brushes.White),"关闭",window.Close,42,28,6,glass,B("#E81123"));
        minimize.Name="PlaybackMinimize";
        maximize.Name="PlaybackMaximize";
        captionFullscreen.Name="PlaybackCaptionFullscreen";
        close.Name="PlaybackClose";
        var caption=Row(3,minimize,maximize,captionFullscreen,close);
        caption.HorizontalAlignment=HorizontalAlignment.Right;
        caption.Margin=new(0,4,6,0);
        caption.IsVisible=false;
        var topEdge=new Grid{
            Height=32,VerticalAlignment=VerticalAlignment.Top,Background=Brushes.Transparent
        };
        topEdge.Children.Add(caption);
        topEdge.PointerEntered+=(_,_)=>caption.IsVisible=true;
        topEdge.PointerExited+=(_,_)=>caption.IsVisible=false;
        topEdge.PointerPressed+=(_,e)=>{
            if(e.Source!=topEdge||!e.GetCurrentPoint(topEdge).Properties.IsLeftButtonPressed)return;
            e.Handled=true;
            if(e.ClickCount==2)Full();
            else window.BeginMoveDrag(e);
        };
        // The transparent overlay receives edge hits before the video window.
        var resizeHandles=new Grid();
        void ResizeHandle(WindowEdge edge,StandardCursorType cursor,HorizontalAlignment x,VerticalAlignment y){
            var handle=new Border{
                HorizontalAlignment=x,VerticalAlignment=y,Background=Brushes.Transparent,
                Width=x==HorizontalAlignment.Stretch?double.NaN:5,
                Height=y==VerticalAlignment.Stretch?double.NaN:5,Cursor=new Cursor(cursor)
            };
            handle.PointerPressed+=(_,e)=>{
                if(!e.GetCurrentPoint(handle).Properties.IsLeftButtonPressed)return;
                e.Handled=true;
                window.BeginResizeDrag(edge,e);
            };
            if(y==VerticalAlignment.Top){
                handle.Height=4;
                topEdge.Children.Add(handle);
            }else resizeHandles.Children.Add(handle);
        }
        ResizeHandle(WindowEdge.North,StandardCursorType.SizeNorthSouth,HorizontalAlignment.Stretch,VerticalAlignment.Top);
        ResizeHandle(WindowEdge.NorthWest,StandardCursorType.TopLeftCorner,HorizontalAlignment.Left,VerticalAlignment.Top);
        ResizeHandle(WindowEdge.NorthEast,StandardCursorType.TopRightCorner,HorizontalAlignment.Right,VerticalAlignment.Top);
        ResizeHandle(WindowEdge.West,StandardCursorType.SizeWestEast,HorizontalAlignment.Left,VerticalAlignment.Stretch);
        ResizeHandle(WindowEdge.East,StandardCursorType.SizeWestEast,HorizontalAlignment.Right,VerticalAlignment.Stretch);
        ResizeHandle(WindowEdge.South,StandardCursorType.SizeNorthSouth,HorizontalAlignment.Stretch,VerticalAlignment.Bottom);
        ResizeHandle(WindowEdge.SouthWest,StandardCursorType.BottomLeftCorner,HorizontalAlignment.Left,VerticalAlignment.Bottom);
        ResizeHandle(WindowEdge.SouthEast,StandardCursorType.BottomRightCorner,HorizontalAlignment.Right,VerticalAlignment.Bottom);
        surface.Children.Add(resizeHandles);
        surface.Children.Add(topEdge);
        window.PropertyChanged+=(_,e)=>{
            if(e.Property!=Window.WindowStateProperty)return;
            bool maximized=window.WindowState==WindowState.Maximized;
            var tip=maximized?"还原":"最大化";
            fullIcon.Data=HudSymbol(window.WindowState==WindowState.FullScreen?"fullscreen_exit":"fullscreen");
            maximizeIcon.Data=HudSymbol(maximized?"window_restore":"window_maximize");
            ToolTip.SetTip(maximize,tip);
            maximize.SetValue(Avalonia.Automation.AutomationProperties.NameProperty,tip);
            caption.IsVisible=topEdge.IsPointerOver;
            topEdge.IsVisible=window.WindowState!=WindowState.FullScreen;
            resizeHandles.IsVisible=window.WindowState==WindowState.Normal;
        };
        overlay.Content=surface;

        DateTime lastMetrics=DateTime.MinValue;
        void UpdateMetrics(){
            if(mpv==null||(DateTime.UtcNow-lastMetrics).TotalSeconds<.6)return;
            lastMetrics=DateTime.UtcNow;
            bool hasBattery=GetSystemPowerStatus(out var power)&&power.Percent<=100&&(power.Flags&128)==0;
            batteryGroup.IsVisible=hasBattery;
            if(hasBattery){
                battery.Text=power.Percent+"%";
                batteryGlyph.Text=char.ConvertFromUtf32(0xE850+power.Percent/10);
            }
            timeOfDay.Text=DateTime.Now.ToString("HH:mm:ss");
            var rate=mpv.Num("cache-speed")/1024;
            network.Text=rate>=1024?$"{rate/1024:0.00} MB/s":$"{rate:0.00} KB/s";
        }
        bool? shownPause=null;
        long nextBufferRead=0;
        (long Position,long Duration) clockStamp=(-1,-1);
        void OnTick(){
            if(closed)return;
            heading.Text=item.SeriesName??item.Name;
            speedHint.Text=speedLabel.Text;
            if(watch.IsRunning){
                ShowTime();
                var elapsed=watch.Elapsed-(resolved??TimeSpan.Zero);
                if(elapsed.TotalSeconds>=8)retry.IsVisible=true;
                if(resolved!=null&&elapsed.TotalSeconds>=90){Fail("首帧等待超时，可重试或调整画质");return;}
            }
            if(busy)return;
            if(mpv==null){
                if(screen.Handle==0)return;
                mpv=new(screen.Handle,local?"":api.Account.Token);
                Change("volume",Seconds(gain));
                Change("mute",muted?"yes":"no");
                enhancer=new VideoEnhancer(mpv,preferred);
                if(local)mpv.Cmd("set","sub-auto","no");
                mpv.Mouse+=action=>{
                    switch(action){
                        case "luma-full":Full();break;
                        case "luma-up":Sound(5);break;
                        case "luma-down":Sound(-5);break;
                        case "luma-exit":Dispatcher.UIThread.Post(()=>window.Close());break;
                    }
                };
                _=Load();return;
            }
            var (ready,end,restarted)=mpv.Poll();
            if(plan==null)return;
            if(ready&&!active){
                headers=true;stage.Text="正在解码首帧…";
                if(offlineExtras!=null){
                    try{offlineExtras.Attach(mpv);}
                    catch(Exception){Feedback("外挂字幕加载失败，可手动选择本地字幕");}
                }
            }
            if(headers&&restarted&&!active){
                watch.Stop();ShowTime();loading.IsVisible=retry.IsVisible=false;
                active=true;paused=resumePaused;stableSince=Environment.TickCount64;
                if(reconnects>0)Feedback("已重新连接，从 "+Duration(ticks/1e7)+" 继续播放");
                lastInput=DateTime.UtcNow;
                SpeedTo(speed);
                ApplyPlaybackOptions(Change);
                timeline.Maximum=Math.Max(1,Math.Max(mpv.Num("duration"),(item.RunTimeTicks??0)/1e7));
                timeline.IsEnabled=true;
                _=Report("");
            }
            if(end==4||(!active&&end==0)){
                if(!local&&(active||reconnects>0)){Recover();return;}
                if(!active&&!local&&plan is {Transcode:false}){_=Load(force:true);return;}
                Fail(local?"离线文件无法播放，请重新下载":active?"网络连接中断，可以从当前位置重试":"视频读取失败，请检查网络或切换清晰度");return;
            }
            if(!active)return;
            enhancer?.Tick();
            RefreshEnhancement();
            if(end==0){
                if(timeline.Maximum>ticks/1e7+Math.Clamp(timeline.Maximum*.02,1,5)){
                    timeline.Value=ticks/1e7;
                    clock.Text=Duration(timeline.Value)+"  /  "+Duration(timeline.Maximum);
                    if(!local)Recover();
                    else Fail("离线文件提前结束，请检查文件");
                    return;
                }else{
                    ticks=(long)(timeline.Maximum*1e7);
                    if(next!=null){_=Advance();return;}
                    status.Text="播放结束";
                }
                window.Close();
                return;
            }
            double duration=mpv.Num("duration");
            if(duration>0)timeline.Maximum=duration;
            if(!timeline.Dragging&&mpv.TryNumber("time-pos",out var time)&&time>=0){
                ticks=(long)(time*1e7);timeline.Value=time;
            }
            long now=Environment.TickCount64;
            if(now>=nextBufferRead||restarted){
                nextBufferRead=now+500;
                timeline.Buffered=ticks/1e7+mpv.Num("demuxer-cache-duration");
            }
            var stamp=((long)timeline.Value,(long)timeline.Maximum);
            if(clockStamp!=stamp){
                clockStamp=stamp;
                clock.Text=Duration(timeline.Value)+"  /  "+Duration(timeline.Maximum);
            }
            var nowPaused=mpv.Get("pause")=="yes";
            bool buffering=!local&&mpv.Get("paused-for-cache")=="yes";
            if(!local){
                if(!nowPaused&&!timeline.Dragging&&buffering){
                    stableSince=now;
                    if(bufferingSince==0)bufferingSince=now;
                    if(now-bufferingSince>=20000){Recover();return;}
                }else{
                    bufferingSince=0;
                    if(nowPaused)stableSince=now;
                    if(now-stableSince>=30000)reconnects=0;
                }
            }
            if(nowPaused!=paused||(pending.IsCompleted&&(DateTime.UtcNow-lastReport).TotalSeconds>=10)){
                paused=nowPaused;_=Report();
            }
            if(shownPause!=paused){
                shownPause=paused;
                face.Data=paused?playShape:pauseShape;
                // Shift the triangle's visual center without changing the button layout.
                face.RenderTransform=paused?new TranslateTransform(3,0):null;
            }
            if(offline||conflict)shownBuffering=null;
            else{
                if(shownBuffering!=buffering){
                    shownBuffering=buffering;
                    status.Text=(local?"离线  ·  ":"")+(item.Type=="Episode"?
                        $"S{item.ParentIndexNumber:00} E{item.IndexNumber:00}    {item.Name}":
                        (item.ProductionYear is int year?$"({year})  ":"")+item.Title)+(buffering?"  ·  缓冲中…":"");
                }
                if(!mpv.ConsumeFormatChange()&&!string.IsNullOrEmpty(format.Text))return;
                string mode=local?"离线播放":plan?.Transcode==true?"转码":"原画直放";
                var codec=mpv.Get("video-format").ToUpperInvariant();
                var gamma=mpv.Get("video-params/gamma").ToLowerInvariant();
                var hdr=gamma switch{"pq"=>"HDR10","hlg"=>"HLG",_=>""};
                var sound=mpv.Get("audio-codec-name").ToUpperInvariant();
                var channels=(int)mpv.Num("audio-params/channel-count") switch{8=>"7.1",6=>"5.1",2=>"2.0",1=>"1.0",_=>""};
                var audioLang=mpv.Get("current-tracks/audio/lang");
                var audioInfo=string.Join(" ",new[]{sound,channels,string.IsNullOrWhiteSpace(audioLang)||audioLang=="und"?"":$"({audioLang})"}.Where(x=>x.Length>0));
                var resolution=mpv.Num("height")>0?$"{mpv.Get("width")} × {mpv.Get("height")}":"";
                var hw=mpv.Get("hwdec-current");
                var decode=hw is "" or "no"?"软件解码":"硬件解码";
                decodeLabel.Text=hw is "" or "no"?"SW":"HW";
                format.Text=string.Join("  ·  ",new[]{mode,resolution,codec,hdr,audioInfo,decode}.Where(x=>x.Length>0));
            }
        }
        timeline.Commit+=Seek;
        timeline.Preview+=(position,x)=>{
            hint.IsVisible=true;
            marker.Text=Duration(position);
            var point=timeline.TranslatePoint(new Point(x,0),footer);
            hint.Measure(Size.Infinity);
            var width=hint.DesiredSize.Width-hint.Margin.Left;
            hint.Margin=new Thickness(Math.Clamp((point?.X??x)-width/2,0,Math.Max(0,footer.Bounds.Width-width)),0,0,0);
        };
        timeline.Leave+=()=>{hint.IsVisible=false;};
        level.DragValueChanged+=SetVolume;
        level.Commit+=v=>{SetVolume(v);SaveVolume();};
        bool? hudShown=true;
        void Wake(){
            lastInput=DateTime.UtcNow;
            if(hudShown!=true){hudShown=true;AnimateHudFade(panel,true);}
            surface.Cursor=Cursor.Default;
        }
        void KeyPress(object? sender,KeyEventArgs e){
            Wake();
            if(quality.IsDropDownOpen)return;
            if(popover.Child==optionsSheet&&e.Key!=Key.Escape){
                if(e.Key==Key.P||e.Key==Key.D){
                    if(e.Source is TextBox)return;
                    if(e.Key==Key.P&&optionsBody.Child!=advanced)SelectTab(0);
                    else if(e.Key==Key.D&&optionsBody.Child!=danmaku)SelectTab(1);
                    else Dismiss();
                    e.Handled=true;
                }
                return;
            }
            if(locked&&e.Key!=Key.Escape)return;
            switch(e.Key){
                case Key.P:OpenOptions(0);break;
                case Key.D:OpenOptions(1);break;
                case Key.F:case Key.F11:case Key.Enter when e.KeyModifiers==KeyModifiers.Alt:Full();break;
                case Key.I:ShowSheet(detailScroll);break;
                case Key.Q:ShowSheet(enhancementSheet);break;
                case Key.C:Tracks(subtitle,true);break;
                case Key.Add:case Key.OemPlus:StepSpeed(.25);break;
                case Key.Subtract:case Key.OemMinus:StepSpeed(-.25);break;
                case Key.Home:Seek(0);break;
                case Key.End:Seek(timeline.Maximum-5);break;
                case Key.Escape:
                    if(popover.IsVisible)Dismiss();
                    else if(window.WindowState==WindowState.FullScreen)Full();
                    else window.Close();
                    break;
                case Key.M:ToggleMute();break;
                case Key.N:_=Advance();break;
                case Key.Space:mpv?.Cmd("cycle","pause");break;
                case Key.Left:Seek(ticks/1e7-(e.KeyModifiers.HasFlag(KeyModifiers.Shift)?60:10));break;
                case Key.Right:Seek(ticks/1e7+(e.KeyModifiers.HasFlag(KeyModifiers.Shift)?60:10));break;
                case Key.Up:Sound(5);break;
                case Key.Down:Sound(-5);break;
                default:return;
            }
            e.Handled=true;
        }
        foreach(var target in new[]{window,overlay}){
            target.AddHandler(KeyDownEvent,KeyPress,RoutingStrategies.Tunnel);
            target.PointerWheelChanged+=(_,e)=>{
                if(locked||popover.IsVisible)return;
                if(e.Delta.Y==0)return;
                if(e.KeyModifiers.HasFlag(KeyModifiers.Control))StepSpeed(e.Delta.Y>0?.25:-.25);
                else Sound(e.Delta.Y>0?5:-5);
                e.Handled=true;
            };
            target.PointerPressed+=(_,e)=>{
                if(e.GetCurrentPoint(target).Properties.IsXButton1Pressed)window.Close();
            };
        }
        var clickTimer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(GetDoubleClickTime())};
        clickTimer.Tick+=(_,_)=>{
            clickTimer.Stop();
            if(active&&!closed&&!locked&&!popover.IsVisible)mpv?.Cmd("cycle","pause");
        };
        surface.AddHandler(PointerMovedEvent,(_,_)=>Wake(),RoutingStrategies.Tunnel,true);
        surface.AddHandler(PointerPressedEvent,(_,e)=>{
            Wake();
            clickTimer.Stop();
            if(e.Source!=backdrop&&e.Source!=surface)return;
            if(popover.IsVisible){Dismiss();return;}
            if(locked)return;
            var mouse=e.GetCurrentPoint(surface).Properties;
            if(mouse.IsRightButtonPressed){OpenOptions(0);return;}
            if(!mouse.IsLeftButtonPressed)return;
            if(e.ClickCount==2)Full();
            else if(e.ClickCount==1&&active)clickTimer.Start();
        },RoutingStrategies.Tunnel,true);
        var hiddenCursor=new Cursor(StandardCursorType.None);
        void Align(){
            if(closed||!window.IsVisible||window.WindowState==WindowState.Minimized)return;
            var pos=window.PointToScreen(default);
            if(overlay.Position!=pos)overlay.Position=pos;
            var size=window.ClientSize;
            if(size.Width<1||size.Height<1)return;
            // During a monitor handoff the owner and the overlay can receive
            // WM_DPICHANGED in different frames. Match their physical extents.
            var ratio=window.RenderScaling/overlay.RenderScaling;
            if(overlay.Width!=size.Width*ratio)overlay.Width=size.Width*ratio;
            if(overlay.Height!=size.Height*ratio)overlay.Height=size.Height*ratio;
            EnsureOverlayAbove(window,overlay);
            LayoutRail(size.Width<750);
            skips.Button.Margin=new(0,0,32,size.Width<750?140:118);
            metrics.IsVisible=size.Width>=900;
            sideSpeed.IsVisible=!popover.IsVisible&&!loading.IsVisible&&size.Width>=740&&size.Height>=440;
            status.IsVisible=size.Height>=405;
            titleLine.IsVisible=size.Height>=405;
            footer.IsVisible=true;
            var large=size.Width>=1700&&size.Height>=900;
            heading.FontSize=size.Width<740?15:large?25:19;
            pauseButton.Width=pauseButton.Height=large?84:64;
            pauseButton.CornerRadius=new(large?42:32);
            previous.Width=previous.Height=forward.Width=forward.Height=large?60:48;
            previous.CornerRadius=forward.CornerRadius=new(large?30:24);
            face.Width=face.Height=large?34:28;
            clock.FontSize=large?19:size.Width<560?14:16;
            speedLabel.FontSize=large?17:15;
            var headerTop=topEdge.IsVisible?topEdge.Height+4:large?30:18;
            header.Margin=new(large?36:20,headerTop,large?36:20,0);
            footer.Margin=new(large?36:20,0,large?36:20,large?30:18);
            var footerGap=footer.Margin.Bottom+bar.Bounds.Height+8;
            popover.Margin=new(18,headerTop+52,footer.Margin.Right,footerGap);
            comments.Margin=new(0,headerTop+48,0,0);
            double maxDrawer=Math.Max(0,size.Height-popover.Margin.Top-footerGap);
            popover.MaxHeight=maxDrawer;
            optionsSheet.MaxHeight=Math.Max(180,maxDrawer-28);
            detailScroll.MaxHeight=Math.Max(140,maxDrawer-28);
            enhancementSheet.MaxHeight=Math.Max(160,maxDrawer-28);
            level.IsVisible=size.Width>=1020;
            Grid.SetColumn(volumeAnchor,level.IsVisible?1:0);
            central.IsVisible=!loading.IsVisible&&(!popover.IsVisible||size.Width>=1220);
            central.Spacing=Math.Clamp(size.Width*.06,36,72);
            chapterScroller.MaxHeight=Math.Max(140,maxDrawer-28);
            status.FontSize=Math.Clamp(size.Width*.017,16,24);
        }
        window.ScalingChanged+=(_,_)=>Align();
        overlay.ScalingChanged+=(_,_)=>Align();
        window.PositionChanged+=(_,_)=>Align();
        window.SizeChanged+=(_,_)=>Align();
        window.Activated+=(_,_)=>Align();
        overlay.Opened+=(_,_)=>Align();
        window.PointerMoved+=(_,_)=>Wake();
        timer.Tick+=(_,_)=>{
            try{
                Align();OnTick();UpdateMetrics();
                if(closed)return;
                skips.Tick(ticks/1e7,timeline.Maximum,active&&!busy&&!timeline.Dragging&&!popover.IsVisible&&!locked,paused);
                if(DateTime.UtcNow>=toastEnd)AnimateToast(toast,false);
                if(!level.Dragging&&hideVolume!=DateTime.MinValue&&DateTime.UtcNow>=hideVolume){
                    volumeToast.IsVisible=false;hideVolume=DateTime.MinValue;
                    SaveVolume();
                }
                bool show=paused||!active||busy||timeline.Dragging||level.Dragging||
                    footer.IsPointerOver||header.IsPointerOver||topEdge.IsPointerOver||
                    central.IsPointerOver||sideSpeed.IsPointerOver||popover.IsVisible||(DateTime.UtcNow-lastInput).TotalSeconds<4;
                if(hudShown!=show){hudShown=show;AnimateHudFade(panel,show);}
                surface.Cursor=show?Cursor.Default:hiddenCursor;
            }catch{
                timer.Stop();hudShown=true;AnimateHudFade(panel,true);
                status.Text="播放组件初始化或运行失败，请检查 libmpv 安装。";
            }
        };
        window.Content=screen;
        window.Opened+=(_,_)=>{
            Align();overlay.Show(window);Align();timer.Start();
        };
        overlay.Closed+=(_,_)=>{if(!closed)Dispatcher.UIThread.Post(()=>{if(!closed)window.Close();});};
        window.Closing+=(_,_)=>{
            closed=true;clickTimer.Stop();timer.Stop();Release();
            SaveVolume();
            skips.Dispose();resetPicker();ClearDanmaku(comments);
            mpv?.Dispose();
        };
        await window.ShowDialog(this);
        hiddenCursor.Dispose();
        await Task.WhenAny(Task.WhenAll(pending,cleanup),Task.Delay(3000));
    }
}
