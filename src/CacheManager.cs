namespace Luma;

// Art is shared by all local accounts. Only files produced by Server.Picture
// directly below the dedicated art directory are eligible for eviction.
static partial class ArtCacheWorker
{
    public enum Operation { Inspect, Expired, Clear, Trim }
    public readonly record struct Summary(long Bytes,int Count,long ExpiredBytes,int ExpiredCount,
        long Released,int Removed,int Failed);
    readonly record struct Entry(FileInfo File,long Bytes,DateTime Written,bool Expired);
    static readonly object Gate=new();

    static bool Hex(ReadOnlySpan<char> text)
    {
        foreach(var c in text)if(!Uri.IsHexDigit(c))return false;
        return true;
    }

    static bool Eligible(string name,out bool partial)
    {
        partial=false;
        if(name.Length is not (68 or 106)||!Hex(name.AsSpan(0,64))||
            !name.AsSpan(64,4).SequenceEqual(".jpg"))return false;
        if(name.Length==68)return true;
        partial=true;
        return name[68]=='.'&&Hex(name.AsSpan(69,32))&&name.EndsWith(".part",StringComparison.Ordinal);
    }

    static bool Link(FileSystemInfo entry)=>(entry.Attributes&FileAttributes.ReparsePoint)!=0;
    public static Summary Run(Operation operation,long capacity=0)
    {
        lock(Gate){
            var root=new DirectoryInfo(Store.Dir);
            var art=new DirectoryInfo(Path.Combine(root.FullName,"art"));
            if(operation==Operation.Clear){
                ClearMemory();
                AmbientColor.ClearCache();
            }
            if(!art.Exists){diskBytes=0;return default;}
            if(Link(root)||Link(art))throw new IOException("缓存目录是链接，已停止清理。");

            long bytes=0,expiredBytes=0,released=0;
            int expiredCount=0,removed=0,failed=0;
            var now=DateTime.UtcNow;
            var entries=new List<Entry>();
            foreach(var file in art.EnumerateFiles("*",SearchOption.TopDirectoryOnly)){
                if(!Eligible(file.Name,out bool partial))continue;
                try{
                    if(Link(file))continue;
                    var modified=file.LastWriteTimeUtc;
                    // Server.Picture uses atomic renames. Ignore in-progress writes.
                    if(partial&&modified>now.AddDays(-1))continue;
                    var expired=partial||modified<=now.AddDays(-lifetimeDays)||file.Length is 0 or > MaxBytes;
                    long length=file.Length;
                    if(expired){expiredBytes+=length;expiredCount++;}
                    bytes+=length;
                    entries.Add(new(file,length,modified,expired));
                }catch(IOException){failed++;}
                catch(UnauthorizedAccessException){failed++;}
            }

            if(operation!=Operation.Inspect&&(operation!=Operation.Trim||capacity>0)){
                // Remove stale partial files first, then oldest completed images.
                foreach(var entry in entries.OrderByDescending(x=>x.Expired).ThenBy(x=>x.Written)){
                    if(operation==Operation.Expired&&!entry.Expired)break;
                    if(operation==Operation.Trim&&!entry.Expired&&bytes<=capacity)break;
                    try{
                        var file=entry.File;
                        file.Refresh();
                        if(!file.Exists||Link(file)||file.LastWriteTimeUtc!=entry.Written||file.Length!=entry.Bytes){
                            failed++;continue;
                        }
                        root.Refresh();art.Refresh();
                        if(Link(root)||Link(art)){failed++;break;}
                        file.Delete();
                        removed++;released+=entry.Bytes;bytes-=entry.Bytes;
                        if(entry.Expired){expiredCount--;expiredBytes-=entry.Bytes;}
                    }catch(IOException){failed++;}
                    catch(UnauthorizedAccessException){failed++;}
                }
            }
            diskBytes=bytes;
            return new(bytes,entries.Count-removed,expiredBytes,expiredCount,released,removed,failed);
        }
    }
}

partial class MainWindow
{
    const string ArtLimitKey="art-limit-mib";
    static readonly int[] ArtLimits=[128,256,512,1024,2048,0];
    int ArtLimit=>int.TryParse(vm.Db.Get(ArtLimitKey),out int value)&&ArtLimits.Contains(value)?value:512;
    static readonly int[] MemoryLimits=[0,8,16,32,64];
    static readonly int[] Lifetimes=[1,3,7,14,30];
    int SavedLimit(string key,int[] values,int fallback)=>
        int.TryParse(vm.Db.Get(key),out var n)&&values.Contains(n)?n:fallback;
    int MemoryLimit=>SavedLimit("art-memory-mib",MemoryLimits,16);
    int Lifetime=>SavedLimit("art-days",Lifetimes,7);
    bool DiskCache=>vm.Db.Get("art-disk","1")!="0";
    void ApplyArtSettings()=>ArtCacheWorker.Configure(ArtLimit*1048576L,MemoryLimit*1048576L,Lifetime,DiskCache);
    DispatcherTimer? artTimer;
    bool artTrimming;

    void TrimArtCache()
    {
        if(artTimer==null){
            ApplyArtSettings();
            artTimer=new DispatcherTimer{Interval=TimeSpan.FromMinutes(15)};
            artTimer.Tick+=(_,_)=>TrimArtCache();
            Closed+=(_,_)=>artTimer.Stop();
            artTimer.Start();
        }
        if(artTrimming||ArtLimit==0)return;
        long limit=ArtLimit*1024L*1024;
        artTrimming=true;
        _=Trim();
        async Task Trim(){
            try{await Task.Run(()=>ArtCacheWorker.Run(ArtCacheWorker.Operation.Trim,limit));}
            catch(IOException){}
            catch(UnauthorizedAccessException){}
            finally{artTrimming=false;}
        }
    }

    static string ArtSize(long bytes)=>bytes switch{
        >=1073741824=>$"{bytes/1073741824d:0.##} GB",
        >=1048576=>$"{bytes/1048576d:0.##} MB",
        >=1024=>$"{bytes/1024d:0.##} KB",
        _=>$"{bytes} B"
    };

    async Task CachePage()
    {
        FullPage(true);
        var ct=page.Token;

        var total=T("正在统计…",28,Ink,true);
        var stats=T("",13.5,Dim,false,3);
        var meter=new ProgressBar{
            Minimum=0,Maximum=100,Height=4,MinWidth=0,
            CornerRadius=new(2),
            Foreground=Accent,
            Background=HairlineStrong,
            IsVisible=false
        };
        var summary=SurfaceCard(Stack(12,
            Row(8,Glyph("cache",16,PrefPrimary),T("本机图片缓存",13,Dim,true)),
            total,
            meter,
            stats),12,new(22,20));

        var message=T("",13.5,Dim,false,3);
        var capacity=new ComboBox{
            Name="ArtCacheLimit",
            ItemsSource=ArtLimits.Select(v=>v switch{
                0=>"关闭自动清理",>=1024=>$"{v/1024} GB",_=>$"{v} MB"}).ToArray(),
            SelectedIndex=Array.IndexOf(ArtLimits,ArtLimit),
            MinWidth=124,
            FontSize=13.5
        };
        var hint=T("",12.5,InkMuted,false,4);
        var memoryInfo=T("",13,Dim,false,3);
        var release=SecondaryBtn("释放内存缓存",()=>{});
        release.Name="ClearMemoryArt";
        void MemoryStats(){
            var usage=ArtCacheWorker.MemoryUsage;
            memoryInfo.Text=$"已缓存 {usage.Count} 张图片  ·  {ArtSize(usage.Bytes)}";
            release.IsEnabled=usage.Count>0;
        }
        release.Click+=(_,_)=>{ArtCacheWorker.ClearMemory();AmbientColor.ClearCache();MemoryStats();};
        var memory=new ComboBox{
            Name="ArtMemoryLimit",MinWidth=124,
            ItemsSource=MemoryLimits.Select(v=>v==0?"关闭":$"{v} MB").ToArray(),
            SelectedIndex=Array.IndexOf(MemoryLimits,MemoryLimit)
        };
        var days=new ComboBox{
            Name="ArtLifetime",MinWidth=124,
            ItemsSource=Lifetimes.Select(v=>$"{v} 天").ToArray(),
            SelectedIndex=Array.IndexOf(Lifetimes,Lifetime)
        };
        var disk=new ToggleSwitch{Name="UseDiskArt",IsChecked=DiskCache,OnContent="开启",OffContent="关闭"};
        var expired=SecondaryBtn("清理过期图片",()=>{});
        expired.Name="ClearExpiredArt";
        expired.FontSize=13.5;
        expired.Padding=new(14,8);

        var dangerColor=light?Color.Parse("#DC2626"):Color.Parse("#F87171");
        var dangerRestBg=Luma.Theme.WithAlpha(dangerColor,light?(byte)18:(byte)24);
        var dangerHoverBg=Luma.Theme.WithAlpha(dangerColor,light?(byte)30:(byte)42);
        var clear=new MotionButton(this){
            Name="ClearAllArt",
            Content="清空图片缓存",
            FontSize=13.5,
            FontWeight=FontWeight.Medium,
            Foreground=StatusDanger,
            Background=dangerRestBg,
            BorderBrush=Luma.Theme.WithAlpha(dangerColor,light?(byte)65:(byte)72),
            BorderThickness=new(1),
            CornerRadius=new(Luma.Theme.RadiusSm),
            Padding=new(14,8),
            Cursor=new Cursor(StandardCursorType.Hand),
            VerticalContentAlignment=VerticalAlignment.Center,
            HorizontalContentAlignment=HorizontalAlignment.Center,
            Template=new Avalonia.Controls.Templates.FuncControlTemplate<Button>((button,_)=>{
                var chrome=new Border{
                    Background=button.Background,
                    BorderBrush=button.BorderBrush,
                    BorderThickness=button.BorderThickness,
                    CornerRadius=button.CornerRadius,
                    Padding=button.Padding,
                    Opacity=button.IsEnabled?1:0.55,
                    Child=new Avalonia.Controls.Presenters.ContentPresenter{
                        Name="ClearContent",
                        Content=button.Content,
                        Background=Brushes.Transparent,
                        BorderThickness=new(0),
                        Foreground=button.Foreground,
                        FontSize=button.FontSize,
                        FontWeight=button.FontWeight,
                        HorizontalAlignment=button.HorizontalContentAlignment,
                        VerticalAlignment=button.VerticalContentAlignment
                    }
                };
                button.PropertyChanged+=(_,e)=>{
                    var presenter=(Avalonia.Controls.Presenters.ContentPresenter)chrome.Child!;
                    if(e.Property==Button.ContentProperty)presenter.Content=button.Content;
                    else if(e.Property==Button.ForegroundProperty)presenter.Foreground=button.Foreground;
                    else if(e.Property==Button.BackgroundProperty&&!button.IsPointerOver)chrome.Background=button.Background;
                    else if(e.Property==Button.BorderBrushProperty)chrome.BorderBrush=button.BorderBrush;
                    else if(e.Property==InputElement.IsEnabledProperty)chrome.Opacity=button.IsEnabled?1:0.55;
                };
                button.PointerEntered+=(_,_)=>{if(button.IsEnabled)chrome.Background=dangerHoverBg;};
                button.PointerExited+=(_,_)=>chrome.Background=button.Background;
                AnimateButton(button,chrome,icon:false);
                return chrome;
            })
        };

        var refresh=IconBtn("refresh","刷新统计",()=>{});
        refresh.Name="RefreshArtCache";

        var actions=new WrapPanel();
        foreach(var button in new[]{expired,clear}){
            button.Margin=new(0,0,10,6);
            actions.Children.Add(button);
        }

        bool busy=false;
        async Task Update(ArtCacheWorker.Operation operation)
        {
            if(ct.IsCancellationRequested||busy)return;
            busy=true;
            expired.IsEnabled=clear.IsEnabled=capacity.IsEnabled=refresh.IsEnabled=days.IsEnabled=disk.IsEnabled=false;
            message.Text=operation==ArtCacheWorker.Operation.Inspect?"":"正在清理…";
            message.IsVisible=message.Text!="";
            int limit=ArtLimit;
            hint.Text=limit==0?"已关闭自动清理，仍可手动释放空间。":
                "超过上限后优先清理过期和最早写入的图片，预留约 10% 空间。启动时及每 15 分钟检查一次。";
            try{
                long max=limit*1024L*1024;
                var result=await Task.Run(()=>ArtCacheWorker.Run(operation,max));
                if(ct.IsCancellationRequested)return;
                MemoryStats();
                total.Text=ArtSize(result.Bytes);
                stats.Text=$"共 {result.Count} 个文件   ·   已过期 {result.ExpiredCount} 个（{ArtSize(result.ExpiredBytes)}）";
                meter.IsVisible=max>0;
                meter.Value=max>0?Math.Min(100,100d*result.Bytes/max):0;
                expired.IsEnabled=result.ExpiredCount>0;
                clear.IsEnabled=result.Count>0||ArtCacheWorker.MemoryUsage.Count>0;
                message.Text=operation switch{
                    ArtCacheWorker.Operation.Inspect=>"",
                    ArtCacheWorker.Operation.Trim when limit==0=>"已关闭自动清理",
                    _=>$"已清理 {result.Removed} 个文件，释放 {ArtSize(result.Released)}"
                };
                if(result.Failed>0)message.Text+=$"  ·  有 {result.Failed} 个文件无法处理，请稍后刷新。";
                message.IsVisible=message.Text!="";
            }catch(Exception e)when(e is IOException or UnauthorizedAccessException){
                total.Text="暂时无法读取";
                stats.Text="请确认图片缓存目录可访问，并且不是目录链接。";
                meter.IsVisible=false;message.Text="";message.IsVisible=false;
            }finally{
                busy=false;capacity.IsEnabled=refresh.IsEnabled=days.IsEnabled=disk.IsEnabled=true;
            }
        }
        refresh.Click+=(_,_)=>_=Update(ArtCacheWorker.Operation.Inspect);
        expired.Click+=(_,_)=>_=Update(ArtCacheWorker.Operation.Expired);
        clear.Click+=(_,_)=>PrefDialog("清空图片缓存",
            T("将清空这台电脑上所有 Luma 账户的缓存图片。再次浏览时会重新加载。已下载的视频、账户和观看进度均保留。",14,Dim,false,6),
            "清空",()=>_=Update(ArtCacheWorker.Operation.Clear));
        capacity.SelectionChanged+=(_,_)=>{
            if(ct.IsCancellationRequested||capacity.SelectedIndex<0||busy)return;
            int value=ArtLimits[capacity.SelectedIndex];
            if(value==ArtLimit)return;
            vm.Db.Put(ArtLimitKey,value.ToString());
            ApplyArtSettings();
            _=Update(ArtCacheWorker.Operation.Trim);
        };
        memory.SelectionChanged+=(_,_)=>{
            if(ct.IsCancellationRequested||memory.SelectedIndex<0)return;
            vm.Db.Put("art-memory-mib",MemoryLimits[memory.SelectedIndex].ToString());
            ApplyArtSettings();MemoryStats();
        };
        days.SelectionChanged+=(_,_)=>{
            if(ct.IsCancellationRequested||days.SelectedIndex<0||busy)return;
            vm.Db.Put("art-days",Lifetimes[days.SelectedIndex].ToString());
            ApplyArtSettings();
            _=Update(ArtLimit>0?ArtCacheWorker.Operation.Trim:ArtCacheWorker.Operation.Inspect);
        };
        disk.IsCheckedChanged+=(_,_)=>{
            if(ct.IsCancellationRequested||busy||DiskCache==(disk.IsChecked==true))return;
            vm.Db.Put("art-disk",disk.IsChecked==true?"1":"0");
            ApplyArtSettings();MemoryStats();
        };

        var controlsCard=SurfaceCard(Stack(0,
            new Border{Padding=new(20,16),Child=Pair(Stack(4,T("磁盘缓存",14.5,Ink,true),
                T("关闭后不再从磁盘加载或保存图片。已有文件仍可清理。",12.5,InkMuted,false,4)),disk)},
            HairlineDivider(),
            new Border{Padding=new(20,16),Child=Pair(Stack(4,T("图片有效期",14.5,Ink,true),
                T("从写入时开始计算，过期后重新请求。",12.5,InkMuted,false,3)),days)},
            HairlineDivider(),
            new Border{
                Padding=new(20,16),
                Child=Pair(Stack(4,T("自动清理上限",14.5,Ink,weight:FontWeight.Medium),hint),capacity)
            },
            HairlineDivider(),
            new Border{
                Padding=new(20,16),
                Child=Stack(12,
                    Stack(4,
                        T("手动清理",14.5,Ink,weight:FontWeight.Medium),
                        T("清空时会移除本机所有账户的磁盘和内存图片缓存，保留已下载视频。",12.5,InkMuted,false,4)),
                    actions,
                    message)
            }),12,new(0));

        var header=Header("图片缓存",refresh);
        header.Margin=new(header.Margin.Left,header.Margin.Top,header.Margin.Right,8);
        var memoryCard=SurfaceCard(Stack(10,
            Pair(Stack(4,T("图片内存缓存",14.5,Ink,true),memoryInfo),memory),
            T("保留最近浏览的压缩图片，减少回滚时的读取。此上限不包括界面已解码的图片和播放器。",12.5,InkMuted,false,4),
            release),12,new(20,16));
        MemoryStats();
        var content=Stack(16,header,summary,controlsCard,memoryCard);
        content.MaxWidth=800;
        ShowPage(content);
        await Update(ArtCacheWorker.Operation.Inspect);
    }
}
