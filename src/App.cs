global using Avalonia;
global using Avalonia.Controls;
global using Avalonia.Controls.Primitives;
global using Avalonia.Layout;
global using Avalonia.Media;
global using Avalonia.Input;
global using Avalonia.Threading;
global using Avalonia.Styling;
global using Avalonia.Media.Imaging;
global using Avalonia.Automation;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform;
using Avalonia.Themes.Fluent;

namespace Luma;
class App:Application
{
    [STAThread] static int Main(string[] args){
        if(args.Length>0&&args[0]=="--verify-local")return Smoke.Run(args).GetAwaiter().GetResult();
        return AppBuilder.Configure<App>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
    }
    public override void Initialize(){Styles.Add(new FluentTheme());}
    public override void OnFrameworkInitializationCompleted(){
        if(ApplicationLifetime is IClassicDesktopStyleApplicationLifetime d)d.MainWindow=new MainWindow();
        base.OnFrameworkInitializationCompleted();
    }
}
partial class LibraryViewModel
{
    public readonly Store Db=new();
    public List<Account> Saved;
    public Server? Api;
    DownloadQueue? queue;
    public DownloadQueue Downloads{
        get{
            try{return queue??=OpenDownloadQueue();}
            catch(IOException){throw new Exception("下载目录无法访问或正被另一个窗口使用。");}
            catch(UnauthorizedAccessException){throw new Exception("没有权限访问下载目录。");}
        }
    }
    public void StopDownloads(){queue?.Dispose();queue=null;}
    public Item[] Libraries=[];
    public Item? HomePreview;
    public LibraryViewModel(){Saved=JsonSerializer.Deserialize<List<Account>>(Db.Get("accounts","[]"))??[];}
    public void Save()=>Db.Put("accounts",JsonSerializer.Serialize(Saved));
    public void Select(Account? a){
        StopProgressRetry();
        PendingPolicy=Task.CompletedTask;
        HomePreview=null;
        if(Api?.Account!=a)StopDownloads();
        Api?.Dispose();Api=null;Libraries=[];
        Db.Put("active",a?.Key??"");
        if(a!=null)Api=new(a);
    }
}
partial class MainWindow:Window
{
    readonly LibraryViewModel vm=new();
    Server Api=>vm.Api!;
    readonly Grid frame=new();
    readonly Grid titleBar=new();
    readonly Grid floatingBackLayer=new(){IsVisible=false,IsHitTestVisible=true,ZIndex=900};
    readonly Border nav=new(),body=new(),notice=new(){IsVisible=false,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Bottom,Margin=new(20),CornerRadius=new(Luma.Theme.RadiusMd),Padding=new(14,10),BorderThickness=new(1)};
    readonly ScrollViewer scroll=new(){HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
    readonly Stack<(Func<Task> Page,Vector Position)> history=new();
    Func<Task>? current;
    CancellationTokenSource page=new();
    TextBox search=new();
    bool light;
    static IBrush B(string c)=>Brush.Parse(c);

    // Core neutral & semantic tokens backed by Theme.cs
    IBrush Base=>Luma.Theme.Canvas(light);
    IBrush SidebarBg=>Luma.Theme.Sidebar(light);
    IBrush Surface=>Luma.Theme.Surface(light);
    IBrush SurfaceHover=>Luma.Theme.SurfaceHover(light);
    IBrush SurfaceElevated=>Luma.Theme.SurfaceElevated(light);
    IBrush InputBg=>Luma.Theme.Input(light);
    IBrush Hairline=>Luma.Theme.Hairline(light);
    IBrush HairlineStrong=>Luma.Theme.HairlineStrong(light);
    IBrush Ink=>Luma.Theme.InkPrimary(light);
    IBrush Dim=>Luma.Theme.InkSecondary(light);
    IBrush InkMuted=>Luma.Theme.InkMuted(light);
    IBrush RatingGold=>Luma.Theme.RatingGold(light);
    IBrush StatusSuccess=>Luma.Theme.Success(light);
    IBrush StatusWarning=>Luma.Theme.Warning(light);
    IBrush StatusDanger=>Luma.Theme.Danger(light);
    bool AndroidLayout {get;set;}=true;
    bool MotionEnabled {get;set;}
    Color AccentColor {get;set;}
    IBrush Accent {get;set;}=Brushes.White;
    IBrush AccentInk {get;set;}=Brushes.Black;
    BoxShadows CardShadow=>Luma.Theme.CardShadowFor(light);
    BoxShadows ElevatedShadow=>Luma.Theme.ElevatedShadowFor(light);

    public MainWindow(){
        Title="Luma Desktop"; Width=1280;Height=820;MinWidth=380;MinHeight=455;
        Icon=new WindowIcon(System.IO.Path.Combine(AppContext.BaseDirectory,"luma.ico"));
        WindowStartupLocation=WindowStartupLocation.CenterScreen;
        // Luma draws its own title bar so the artwork and hover states are
        // fully controlled by the app instead of Windows managed chrome.
        SystemDecorations=SystemDecorations.None;
        ExtendClientAreaToDecorationsHint=false;
        CanResize=true;
        DataContext=vm;
        Content=frame; ApplyPalette(); BuildTitleBar();
        scroll.PropertyChanged+=(_,e)=>{
            if(e.Property==ContentControl.ContentProperty && scroll.Content is Control view and not ProgressBar)
                EnterView(view,returning ? -12 : 16);
        };
        Opened+=async(_,_)=>await Safe(async()=>{
            TrimArtCache();
            var a=vm.Saved.FirstOrDefault(x=>x.Key==vm.Db.Get("active"));
            if(a==null)Accounts();else await Connect(a);
        });
        KeyDown+=(_,e)=>{
            if(!offlineView&&e.Key==Key.F&&e.KeyModifiers.HasFlag(KeyModifiers.Control)&&preferenceBack==null&&body.Child!=null){if(TopLevel.GetTopLevel(search)==null)Go(SearchPage);else{search.Focus();search.SelectAll();}e.Handled=true;}
            if(e.Key==Key.Escape)Back();
        };
        PointerPressed+=(_,e)=>{
            if(e.GetCurrentPoint(this).Properties.IsXButton1Pressed){Back();return;}
            var pt=e.GetPosition(this);
            var toggleOverlap = (!SidebarCollapsed && pt.Y<=42 && pt.X>=140 && pt.X<=230)
                || (SidebarCollapsed && pt.Y<=42 && pt.X<=68);
            if(toggleOverlap && !IsInteractive(e.Source)){
                ToggleSidebar();
                e.Handled=true;
                return;
            }
            if(e.GetPosition(this).Y<=56)TryDragWindow(e);
        };
        PointerMoved+=(_,e)=>{
            if(sidebarToggleButton==null || sidebarToggleChrome==null)return;
            var pt=e.GetPosition(this);
            var toggleOverlap = (!SidebarCollapsed && pt.Y<=42 && pt.X>=140 && pt.X<=230)
                || (SidebarCollapsed && pt.Y<=42 && pt.X<=68);
            var over = sidebarToggleButton.IsPointerOver || toggleOverlap;
            sidebarToggleChrome.Background = over
                ? (light ? B("#0E000000") : B("#12FFFFFF"))
                : Brushes.Transparent;
        };
        Closed+=(_,_)=>{page.Cancel();vm.StopProgressRetry();vm.StopDownloads();vm.Api?.Dispose();vm.Db.Dispose();};
    }

    void BuildTitleBar()
    {
        titleBar.Height=38;
        titleBar.Background=Brushes.Transparent;
        titleBar.HorizontalAlignment=HorizontalAlignment.Stretch;
        titleBar.VerticalAlignment=VerticalAlignment.Top;
        titleBar.ZIndex=1000;
        Button Caption(string text,string tip,Action click,bool danger=false)
        {
            var button=new Button{
                Content=text,Width=46,Height=38,Padding=new(0),
                Background=Brushes.Transparent,BorderBrush=Brushes.Transparent,
                BorderThickness=new(0),Foreground=Ink,FontSize=16,
                HorizontalContentAlignment=HorizontalAlignment.Center,
                VerticalContentAlignment=VerticalAlignment.Center,
                Cursor=new Cursor(StandardCursorType.Hand)
            };
            ToolTip.SetTip(button,tip);
            button.SetValue(AutomationProperties.NameProperty,tip);
            var normal=Brushes.Transparent;
            var hover=danger?B("#E81123"):SurfaceHover;
            button.PointerEntered+=(_,_)=>button.Background=hover;
            button.PointerExited+=(_,_)=>button.Background=normal;
            button.Click+=(_,_)=>click();
            return button;
        }
        var buttons=Row(0,
            Caption("−","最小化",()=>WindowState=WindowState.Minimized),
            Caption("□","最大化",()=>WindowState=WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized),
            Caption("×","关闭",Close,true));
        buttons.HorizontalAlignment=HorizontalAlignment.Right;
        titleBar.Children.Add(buttons);
        titleBar.PointerPressed+=(_,e)=>{
            var pt=e.GetPosition(this);
            // The custom caption layer overlaps the expanded sidebar header.
            // Forward clicks in that overlap to the sidebar toggle instead of
            // treating them as window-drag gestures.
            var toggleOverlap = (!SidebarCollapsed && pt.Y<=42 && pt.X>=140 && pt.X<=230)
                || (SidebarCollapsed && pt.Y<=42 && pt.X<=68);
            if(toggleOverlap){
                ToggleSidebar();
                e.Handled=true;
                return;
            }
            TryDragWindow(e);
        };
        frame.Children.Add(titleBar);
        frame.Children.Add(floatingBackLayer);
    }

    void ShowFloatingBack(Button button)
    {
        floatingBackLayer.Children.Clear();
        floatingBackLayer.Children.Add(button);
        floatingBackLayer.IsVisible=true;
    }

    void HideFloatingBack()
    {
        floatingBackLayer.IsVisible=false;
        floatingBackLayer.Children.Clear();
    }
    void ApplyTextRendering(Visual root){
        var mode=vm.Db.Get("text-rendering","灰度") switch{
            "次像素"=>TextRenderingMode.SubpixelAntialias,
            "关闭"=>TextRenderingMode.Alias,
            _=>TextRenderingMode.Antialias
        };
        RenderOptions.SetTextRenderingMode(root,mode);
        root.InvalidateVisual();
    }
    const string BundledUiFont = "avares://Luma/assets/fonts/inter#Inter, avares://Luma/assets/fonts/misans#MiSans, Segoe UI, Microsoft YaHei UI";
    void ApplyPalette(){
        FontFamily=new FontFamily(vm.Db.Get("ui-font","自动")=="微软雅黑"
            ?"Microsoft YaHei UI, Segoe UI"
            :BundledUiFont);
        AndroidLayout=vm.Db.Get("layout-mode","安卓布局")!="影院布局";
        FontSize=15;UseLayoutRounding=true;
        ApplyTextRendering(this);
        var mode=vm.Db.Get("theme","深色");
        RequestedThemeVariant=mode=="浅色"?ThemeVariant.Light:mode=="深色"?ThemeVariant.Dark:ThemeVariant.Default;
        light=mode=="浅色"||mode=="跟随系统"&&Application.Current!.ActualThemeVariant==ThemeVariant.Light;
        SetMotionEnabled(vm.Db.Get("page-motion","开启")=="开启");
        AccentColor=Luma.Theme.ParseAccent(vm.Db.Get("accent",Luma.Theme.DefaultAccentHex(light)),light);
        Accent=new SolidColorBrush(AccentColor);
        AccentInk=new SolidColorBrush(Luma.Theme.AccentContrastInk(AccentColor));
        Background=Base;Foreground=Ink;
        Luma.Theme.ApplyTheme(this,light,AccentColor);
        notice.Background=SurfaceElevated;
        notice.BorderBrush=Hairline;
        notice.BoxShadow=ElevatedShadow;
    }
    static TextBlock T(string? text,double size=15,IBrush? color=null,bool bold=false,int lines=1,FontWeight? weight=null){
        var resolved=weight??(bold?(size>=17?FontWeight.SemiBold:FontWeight.Medium):FontWeight.Normal);
        var t=new TextBlock{Text=text,UseLayoutRounding=true,FontSize=size,FontWeight=resolved,TextWrapping=TextWrapping.Wrap,MaxLines=lines,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center};
        if(lines!=1)t.LineHeight=Math.Ceiling(size*1.55);
        if(color!=null)t.Foreground=color;
        return t;
    }
    static StackPanel Stack(double gap,params Control[] children){
        var p=new StackPanel{Spacing=gap};foreach(var child in children)p.Children.Add(child);return p;
    }
    static StackPanel Row(double gap,params Control[] children){var p=Stack(gap,children);p.Orientation=Orientation.Horizontal;return p;}
    static Grid Pair(Control left,Control right,string columns="*,Auto"){
        var g=new Grid{ColumnDefinitions=new(columns)};Grid.SetColumn(right,1);g.Children.Add(left);g.Children.Add(right);return g;
    }
    Border SurfaceCard(Control child,double radius=12,Thickness? padding=null)=>new(){
        Background=Surface,
        BorderBrush=Hairline,
        BorderThickness=new(1),
        CornerRadius=new(radius),
        Padding=padding??new(16),
        BoxShadow=CardShadow,
        Child=child
    };
    Border PillTag(string text,IBrush? fg=null,IBrush? bg=null,IBrush? border=null,double fontSize=12)=>new(){
        Background=bg??SurfaceHover,
        BorderBrush=border??Hairline,
        BorderThickness=new(1),
        CornerRadius=new(6),
        Padding=new(7,2.5),
        VerticalAlignment=VerticalAlignment.Center,
        Child=T(text,fontSize,fg??Dim,true)
    };
    Button Btn(string label,Action action,bool primary=false){
        var b=new MotionButton(this){
            Content=label,
            FontSize=14,
            FontWeight=primary?FontWeight.Medium:FontWeight.Normal,
            Background=primary?Accent:Surface,
            Foreground=primary?AccentInk:Ink,
            BorderBrush=primary?Brushes.Transparent:Hairline,
            BorderThickness=new(primary?0:1),
            CornerRadius=new(Luma.Theme.RadiusSm),
            Padding=new(15,9),
            Cursor=new Cursor(StandardCursorType.Hand),
            VerticalContentAlignment=VerticalAlignment.Center,
            HorizontalContentAlignment=HorizontalAlignment.Center
        };
        b.Classes.Add(primary?"luma-btn-accent":"luma-btn");
        b.Click+=(_,_)=>action();
        return b;
    }
    Button PrimaryBtn(string label,Action action,bool accentStyle=false){
        var bg=accentStyle?Accent:new SolidColorBrush(light?Color.Parse("#111318"):Color.Parse("#F4F5F7"));
        var fg=accentStyle?AccentInk:new SolidColorBrush(light?Colors.White:Color.Parse("#0B0C0F"));
        var b=new MotionButton(this){
            Content=label,
            FontSize=14,
            FontWeight=FontWeight.Medium,
            Background=bg,
            Foreground=fg,
            BorderThickness=new(0),
            CornerRadius=new(Luma.Theme.RadiusSm),
            Padding=new(18,10),
            Cursor=new Cursor(StandardCursorType.Hand),
            VerticalContentAlignment=VerticalAlignment.Center,
            HorizontalContentAlignment=HorizontalAlignment.Center
        };
        b.Classes.Add(accentStyle?"luma-btn-accent":"luma-btn-hero");
        b.Click+=(_,_)=>action();
        return b;
    }
    Button SecondaryBtn(string label,Action action)=>Btn(label,action,false);
    Button GhostBtn(string label,Action action){
        var b=new MotionButton(this){
            Content=label,
            FontSize=14,
            Background=Brushes.Transparent,
            Foreground=Dim,
            BorderThickness=new(0),
            CornerRadius=new(Luma.Theme.RadiusSm),
            Padding=new(12,8),
            Cursor=new Cursor(StandardCursorType.Hand),
            VerticalContentAlignment=VerticalAlignment.Center,
            HorizontalContentAlignment=HorizontalAlignment.Center
        };
        b.Classes.Add("luma-btn-ghost");
        b.Click+=(_,_)=>action();
        return b;
    }
    Button Async(string label,Func<Task> action,bool primary=false)=>Btn(label,()=>_=Safe(action),primary);
    int note;
    async void Tell(string s){
        int id=++note;
        IBrush dotBrush=s.Contains("失败")||s.Contains("无法")||s.Contains("错误")||s.Contains("超时")||s.Contains("失效")||s.Contains("没有权限")
            ?StatusDanger
            :s.Contains("警告")||s.Contains("过期")||s.Contains("暂停")
                ?StatusWarning
                :s.Contains("已")||s.Contains("完成")||s.Contains("成功")
                    ?StatusSuccess
                    :Accent;
        var dot=new Avalonia.Controls.Shapes.Ellipse{Width=7,Height=7,Fill=dotBrush,VerticalAlignment=VerticalAlignment.Center};
        notice.Background=SurfaceElevated;
        notice.BorderBrush=Hairline;
        notice.BoxShadow=ElevatedShadow;
        dot.Margin=new(0,0,10,0);
        notice.Margin=new(16,16,16,shellRoot.Parent!=null&&!isFullPage&&(Phone||AndroidLayout)?96:20);
        notice.MaxWidth=520;
        notice.Child=Pair(dot,T(s,14,Ink,false,3),"Auto,*");
        AnimateToast(notice,true);
        await Task.Delay(5500);if(id==note)AnimateToast(notice,false);
    }
    async Task Safe(Func<Task> f){
        try{await f();}
        catch(OperationCanceledException){if(!page.IsCancellationRequested)Tell("请求超时，请检查网络和服务器地址。");}
        catch(HttpRequestException e){Tell(e.StatusCode switch{System.Net.HttpStatusCode.Unauthorized=>"登录失效或账号密码错误，请重新登录。",System.Net.HttpStatusCode.Forbidden=>"当前账户没有此权限。",null=>"无法连接服务器，请检查网络、地址及证书。",_=>"服务器请求失败 · "+(int)e.StatusCode});}
        catch(Exception e){Tell(e.GetType()==typeof(Exception)?e.Message:"操作失败 · "+e.GetType().Name);}
    }
    void ClearNotice(){
        note++;
        NextMotionGen(notice);
        notice.IsVisible=false;
        notice.Opacity=0;
        notice.RenderTransform=null;
    }
    void Reset(){
        preferenceBack=null;
        page.Cancel();page.Dispose();page=new();ClearNotice();
        HideFloatingBack();
        frame.Children.Clear();
        frame.Children.Add(titleBar);
        frame.Children.Add(floatingBackLayer);
        if(nav.Parent is Panel n)n.Children.Remove(nav);
        if(body.Parent is Panel b)b.Children.Remove(body);
        body.Child=null;nav.Child=null;scroll.Content=null;
    }
    async Task Connect(Account a){
        Accounts();vm.Select(a);var api=Api;var session=page.Token;
        Item[] libs;
        try{
            var readName=api.ReadName(session);
            var views=api.List($"Users/{a.User}/Views",session);
            vm.BeginDownloadPolicy(api);
            await Task.WhenAll(readName,views);
            libs=await views;
        }catch(Exception) when(session.IsCancellationRequested){return;}
        if(api!=vm.Api||session.IsCancellationRequested)return;
        vm.Libraries=libs; Shell();Go(Home);
        vm.StartProgressRetry(api);
        await vm.PendingPolicy;
        if(vm.Api!=api||offlineView||!IsVisible)return;
        try{_=vm.Downloads.SyncProgress();}
        catch(Exception){Tell("离线目录不可用，进度同步已推迟");}
    }
    void Back(){
        if(DismissPreferences())return;
        if(history.TryPop(out var previous))Go(previous.Page,false,previous.Position,backward:true);
        else if(offlineView)Accounts();
    }
    void Go(Func<Task> f,bool push=true,Vector? restore=null,bool backward=false){
        returning=backward;
        HideFloatingBack();
        if(push&&current!=null&&current!=f)history.Push((current,scroll.Offset));
        ClearNotice();
        current=f;FullPage(f==Settings||f==DownloadPage||f==CachePage);page.Cancel();page.Dispose();page=new();scroll.Offset=default;
        scroll.Content=new ProgressBar{IsIndeterminate=true,Height=3,Foreground=Accent};Sidebar();
        var token=page.Token;
        _=Safe(async()=>{try{
            await f();
            if(restore is Vector position&&!token.IsCancellationRequested)
                Dispatcher.UIThread.Post(()=>{if(!token.IsCancellationRequested)scroll.Offset=position;},DispatcherPriority.Loaded);
        }catch{if(token.IsCancellationRequested)return;scroll.Content=Stack(14,T("暂时无法加载",22,Ink,true),Btn("重试",()=>Go(f,false)));throw;}});
    }
    int Rate=>int.Parse(vm.Db.Get("rate:"+Api.Account.Key,"0"));
    ComboBox Quality(Action? change){
        int[] rates=[0,20,10,5,2];
        var c=new ComboBox{ItemsSource=rates.Select(x=>x==0?"原画":x+" Mbps").ToArray(),SelectedIndex=Array.IndexOf(rates,Rate),MinWidth=110,FontSize=14};
        c.SelectionChanged+=(_,_)=>{if(c.SelectedIndex>=0){vm.Db.Put("rate:"+Api.Account.Key,rates[c.SelectedIndex].ToString());change?.Invoke();}};
        return c;
    }
    void ShowPage(StackPanel p){p.Margin=new(20,14,20,AndroidLayout&&!isFullPage?94:32);scroll.Content=p;}
}
