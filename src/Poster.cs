using Avalonia.Animation;
using Avalonia.Automation;

namespace Luma;

record PosterInfo(string? Quality,string? Range,string? Audio,string? Languages,string? Codec)
{
    public static PosterInfo From(Track[]? streams){
        var tracks=streams??[];
        var v=tracks.FirstOrDefault(t=>t.Type=="Video");
        var audio=tracks.Where(t=>t.Type=="Audio").OrderByDescending(t=>t.IsDefault).ToArray();
        var a=audio.FirstOrDefault();
        var quality=(v?.Width,v?.Height) switch{
            (>=7600,_) or (_,>=4320)=>"8K",
            (>=3800,_) or (_,>=2160)=>"4K",
            (>=2500,_) or (_,>=1440)=>"1440p",
            (>=1900,_) or (_,>=1080)=>"1080p",
            (>=1280,_) or (_,>=720)=>"720p",
            (_,>0)=>v.Height+"p",_=>null};
        var range=(v?.VideoRangeType??v?.VideoRange)?.ToUpperInvariant() switch{
            string s when s.StartsWith("DOVI")||s.StartsWith("DOLBYVISION")=>"DV",
            "HDR10PLUS"=>"HDR10+","HDR10"=>"HDR10","HDR"=>"HDR","HLG"=>"HLG",_=>null};
        var sound=(a?.DisplayTitle??"").ToUpperInvariant();
        string? format=sound.Contains("ATMOS")?"Atmos":sound.Contains("DTS:X")?"DTS:X":a?.Channels switch{
            8=>"7.1",6=>"5.1",_=>a?.Codec?.ToUpperInvariant() switch{"TRUEHD"=>"TrueHD","DTS"=>"DTS",_=>null}};
        var langs=tracks.Where(t=>t.Type=="Audio").Select(t=>t.Language?.ToLowerInvariant() switch{
            "zh" or "zho" or "chi" or "cmn"=>"中","yue"=>"粤","en" or "eng"=>"英","jpn" or "ja"=>"日",
            "ko" or "kor"=>"韩","fra" or "fre" or "fr"=>"法","spa" or "es"=>"西","ger" or "deu" or "de"=>"德",
            "ru" or "rus"=>"俄","und" or "" or null=>null,var s=>s.ToUpperInvariant()
        }).Where(s=>s!=null).Distinct().Take(3);
        return new(quality,range,format,string.Join(" / ",langs),v?.Codec?.ToUpperInvariant());
    }
}

partial class MainWindow
{
    string PosterMode=>vm.Db.Get("poster:"+Api.Account.Key,AndroidLayout?"标准":"关闭");
    static LinearGradientBrush Shade(string top,string bottom)=>new(){
        StartPoint=new(.5,0,RelativeUnit.Relative),EndPoint=new(.5,1,RelativeUnit.Relative),
        GradientStops=new(){new(Color.Parse(top),0),new(Color.Parse(bottom),1)}};
    static Border Chip(string text,string color="#FFFFFF",string background="#D711131D",string? border=null){
        var label=T(text,10.5,B(color),false,1,FontWeight.SemiBold);
        label.HorizontalAlignment=HorizontalAlignment.Center;
        return new Border{
            Background=B(background),
            BorderBrush=B(border??"#24FFFFFF"),
            BorderThickness=new(1),
            CornerRadius=new(4),
            Padding=new(5,2),
            Child=label,
            IsHitTestVisible=false
        };
    }
    static string Caption(Item i){
        string? duration=i.Type=="Series"&&i.ChildCount>0?i.ChildCount+" 季":i.RunTimeTicks>=600000000?$"{i.RunTimeTicks/600000000} 分钟":null;
        return string.Join(" · ",new[]{i.ProductionYear?.ToString(),i.Genres?.FirstOrDefault(),duration}.Where(x=>!string.IsNullOrEmpty(x)));
    }
    sealed record PosterStyle(
        bool Title=true,bool Subtitle=true,bool Progress=true,bool Watched=true,bool Favorite=true,
        bool Rating=true,bool Quality=true,bool Audio=true,bool AgeRating=true);
    string PosterStyleKey=>"poster-style:"+Api.Account.Key;
    PosterStyle ReadPosterStyle()
    {
        try{return JsonSerializer.Deserialize<PosterStyle>(vm.Db.Get(PosterStyleKey,"{}"))??new();}
        catch(JsonException){return new();}
    }

    // The home screen can show the same item in several collections. Only share
    // changes for the current page, and read fresh server data on navigation.
    sealed class PosterState(State state)
    {
        public State Value=state;
        public bool Busy;
        public event Action? Changed;
        public void Notify()=>Changed?.Invoke();
    }
    CancellationToken posterPage;
    readonly Dictionary<string,PosterState> posterStates=new();
    PosterStyle pageStyle=new();
    string pageMode="关闭";
    PosterState PosterStatus(Item item)
    {
        if(posterPage!=page.Token){
            posterPage=page.Token;
            posterStates.Clear();
            pageStyle=ReadPosterStyle();
            pageMode=PosterMode;
        }
        if(!posterStates.TryGetValue(item.Id,out var state))
            posterStates[item.Id]=state=new(item.UserData??new());
        return state;
    }

    static string PosterProgress(long position,long? duration)
    {
        if(position<=0||duration==null||duration<=position)return "";
        var remaining=(long)Math.Ceiling((duration.Value-position)/(double)TimeSpan.TicksPerMinute);
        var percent=Math.Clamp((int)(position*100d/duration.Value),0,99);
        return $"剩余 {remaining} 分钟  ·  已看 {percent}%";
    }

    sealed class FrostedAction
    {
        public required Button Button;
        public Control? Content;
        public IBrush BaseBg=Brushes.Transparent;
        public IBrush HoverBg=Brushes.Transparent;
        public IBrush BaseBorder=Brushes.Transparent;
        public IBrush HoverBorder=Brushes.Transparent;
        public bool PointerOver;
        public Action? Refresh;
        public Action? RefreshContent;

        public void SetContent(Control content){
            if(ReferenceEquals(Content,content))return;
            Content=content;
            RefreshContent?.Invoke();
        }
        public void SetPalette(IBrush bg,IBrush hoverBg,IBrush border,IBrush hoverBorder){
            BaseBg=bg;HoverBg=hoverBg;BaseBorder=border;HoverBorder=hoverBorder;
            Refresh?.Invoke();
        }
    }

    Control Card(Item item,bool wide=false,bool history=false)
    {
        var api=Api;
        var ct=page.Token;
        var state=PosterStatus(item);
        var style=pageStyle;
        var mode=pageMode;
        var accentColor=AccentColor;
        var accent=Accent;
        var accentInk=AccentInk;
        var isLight=light;
        var info=PosterInfo.From(item.MediaStreams);
        var radius=new CornerRadius(Luma.Theme.RadiusMd);

        var cover=new Grid{Height=wide?125:195,Background=Shade("#1C1F28","#0E1015")};
        var fallbackIcon=Glyph("movie",wide?24:26,B("#6B7280"));
        fallbackIcon.Opacity=0.75;
        var fallbackTitle=T(item.Name,wide?14:13.5,B("#E5E7EB"),true,2);
        fallbackTitle.TextAlignment=TextAlignment.Center;
        var fallbackType=T(item.Type=="Series"?"剧集":item.Type=="Episode"?"单集":"电影",11,B("#9CA3AF"));
        fallbackType.TextAlignment=TextAlignment.Center;
        var fallback=Stack(6,fallbackIcon,fallbackTitle,fallbackType);
        fallback.Margin=new(12);fallback.VerticalAlignment=VerticalAlignment.Center;
        fallback.HorizontalAlignment=HorizontalAlignment.Center;
        cover.Children.Add(fallback);
        // A wide episode card should show its own still before the series backdrop.
        string? episodeImage=null;
        if(wide && item.Type=="Episode" && item.ImageTags is { } tags){
            if(tags.ContainsKey("Primary"))episodeImage="Primary";
            else if(tags.ContainsKey("Thumb"))episodeImage="Thumb";
        }
        bool historyEpisode=history&&item.Type=="Episode";
        var coverArt=Art(item,wide && episodeImage==null,wide?720:480,episodeImage,historyEpisode:historyEpisode);
        if(MotionEnabled){
            coverArt.RenderTransformOrigin=RelativePoint.Center;
            coverArt.RenderTransform=Avalonia.Media.Transformation.TransformOperations.Parse("scale(1)");
            EnsureTransitions(coverArt,new Avalonia.Animation.TransformOperationsTransition{
                Property=RenderTransformProperty,Duration=TimeSpan.FromMilliseconds(220),
                Easing=new Avalonia.Animation.Easings.CubicEaseOut()
            });
        }
        cover.Children.Add(coverArt);
        cover.Children.Add(new Border{Background=Shade("#00000000","#4D000000"),IsHitTestVisible=false});

        Item Current()=>item with{UserData=state.Value};
        var click=new Button{Background=Brushes.Transparent,BorderThickness=new(0),Padding=new(0),
            HorizontalAlignment=HorizontalAlignment.Stretch,VerticalAlignment=VerticalAlignment.Stretch,
            Cursor=new Cursor(StandardCursorType.Hand),Template=new Avalonia.Controls.Templates.FuncControlTemplate<Button>((_,_)=>new Border{Background=Brushes.Transparent})};
        click.SetValue(AutomationProperties.NameProperty,item.Title);
        click.Name="PosterOpen";
        click.FocusAdorner=null;
        click.Click+=(_,_)=>OpenItem(Current());
        cover.Children.Add(click);

        var badges=Row(4);
        Border StatusIcon(string path,IBrush fg,string label){
            var icon=new Border{
                CornerRadius=new(10),
                Width=20,Height=20,
                Background=B("#D90B0C0F"),
                BorderBrush=B("#26FFFFFF"),
                BorderThickness=new(1),
                Child=Glyph(path,11.5,fg)
            };
            icon.SetValue(AutomationProperties.NameProperty,label);
            badges.Children.Add(icon);
            return icon;
        }
        var goldBrush=B("#F5C451");
        var favorite=StatusIcon("liked",goldBrush,"已收藏");
        var watched=StatusIcon("done_detail",accent,"已观看");
        var topLabels=Row(3);
        var rating=Row(3);
        var lowerLabels=Row(3);
        void DrawLabels(){
            topLabels.Children.Clear();rating.Children.Clear();lowerLabels.Children.Clear();
            if(mode=="关闭")return;
            if((!AndroidLayout||mode=="详细")&&style.Quality&&info.Quality!=null)topLabels.Children.Add(Chip(info.Quality,"#F3F4F6","#CC0B0C0F","#24FFFFFF"));
            if(style.Quality&&info.Range!=null)topLabels.Children.Add(Chip(info.Range,"#16120A","#E6F0C55E","#33FFFFFF"));
            if(style.Rating&&item.CommunityRating>0)rating.Children.Add(Chip($"★ {item.CommunityRating:0.0}","#F5C451","#CC0B0C0F","#40F5C451"));
            if(mode=="详细"){
                if(style.Audio&&info.Audio!=null)topLabels.Children.Add(Chip(info.Audio,"#64B8AE","#CC0B0C0F","#3364B8AE"));
                if(style.Audio&&!string.IsNullOrEmpty(info.Languages))lowerLabels.Children.Add(Chip(info.Languages,"#E5E7EB","#CC0B0C0F","#24FFFFFF"));
                if(style.AgeRating&&item.OfficialRating?.Length is >0 and <=7)lowerLabels.Children.Add(Chip(item.OfficialRating,"#E5E7EB","#CC0B0C0F","#24FFFFFF"));
            }
        }
        DrawLabels();
        var top=Pair(topLabels,badges);top.VerticalAlignment=VerticalAlignment.Top;top.Margin=new(6);top.IsHitTestVisible=false;
        var bottom=Pair(lowerLabels,rating);bottom.VerticalAlignment=VerticalAlignment.Bottom;bottom.Margin=new(6,6,6,12);bottom.IsHitTestVisible=false;
        bottom.Transitions=MotionEnabled?new Transitions{new DoubleTransition{Property=OpacityProperty,Duration=TimeSpan.FromMilliseconds(140)}}:null;
        cover.Children.Add(top);cover.Children.Add(bottom);
        // Always reserve measured space for the status and rating before allocating
        // optional media tags, even at the smallest compact-grid size.
        static void FitRow(StackPanel labels,StackPanel pinned,double available){
            pinned.Measure(Size.Infinity);
            available-=pinned.DesiredSize.Width+3;
            foreach(var child in labels.Children){
                child.IsVisible=true;child.Measure(Size.Infinity);
                child.IsVisible=available>=child.DesiredSize.Width;
                if(child.IsVisible)available-=child.DesiredSize.Width+3;
            }
        }
        void FitLabels(){
            if(cover.Bounds.Width<=0)return;
            FitRow(topLabels,badges,cover.Bounds.Width-12);
            FitRow(lowerLabels,rating,cover.Bounds.Width-12);
        }
        cover.SizeChanged+=(_,_)=>FitLabels();

        var progress=new ProgressBar{
            Height=3,MinWidth=0,Minimum=0,Maximum=100,CornerRadius=new(2),
            Background=B("#66FFFFFF"),Foreground=accent,
            VerticalAlignment=VerticalAlignment.Bottom,IsHitTestVisible=false,
            Margin=new(7,0,7,6)
        };
        cover.Children.Add(progress);
        var remainingBadge=PillTag("",B("#F3F4F6"),B("#CC0B0C0F"),B("#26FFFFFF"),11);
        remainingBadge.CornerRadius=new(4);
        remainingBadge.Padding=new(6,2);
        remainingBadge.HorizontalAlignment=HorizontalAlignment.Left;
        remainingBadge.VerticalAlignment=VerticalAlignment.Bottom;
        remainingBadge.Margin=new(6,0,0,12);remainingBadge.IsHitTestVisible=false;
        if(AndroidLayout&&wide)cover.Children.Add(remainingBadge);

        string CardTitle()=>historyEpisode&&style.Subtitle&&item.IndexNumber!=null&&!string.IsNullOrWhiteSpace(item.SeriesName)
            ?item.SeriesName:item.Title;
        var title=T(CardTitle(),16,Ink,true);
        title.Margin=new(4,7,4,0);title.TextAlignment=TextAlignment.Left;title.IsVisible=style.Title;
        var meta=T("",14,Dim);
        meta.Margin=new(4,2,4,0);meta.TextAlignment=TextAlignment.Left;
        if(AndroidLayout)title.TextAlignment=meta.TextAlignment=TextAlignment.Center;
        var box=new Border{CornerRadius=radius,ClipToBounds=true,Child=cover};
        var stack=Stack(0,box,title,meta);stack.Width=wide?230:130;stack.Margin=new(0,0,10,4);
        stack.SizeChanged+=(_,_)=>{
            if(stack.Bounds.Width<=0)return;
            cover.Height=Math.Round(stack.Bounds.Width*(wide?9d/16:1.5));
            title.FontSize=stack.Bounds.Width<115?15:17;
            meta.FontSize=stack.Bounds.Width<115?13:14.5;
        };

        async Task Toggle(bool isFavorite){
            if(state.Busy||ct.IsCancellationRequested)return;
            state.Busy=true;state.Notify();
            try{
                var now=state.Value;
                var remove=isFavorite?now.IsFavorite:now.Played;
                await api.Send($"Users/{api.U}/{(isFavorite?"FavoriteItems":"PlayedItems")}/{item.Id}",null,remove);
                state.Value=isFavorite?now with{IsFavorite=!remove}:now with{Played=!remove,PlaybackPositionTicks=0};
            }finally{
                state.Busy=false;
                if(!ct.IsCancellationRequested)state.Notify();
            }
        }

        FrostedAction GlassBtn(double size,Func<Task> action){
            var holder=new FrostedAction{Button=new Button()};
            var btn=new MotionButton(this){
                Width=size,Height=size,CornerRadius=new(size/2),Padding=default,
                Background=Brushes.Transparent,BorderThickness=new(0),
                Cursor=new Cursor(StandardCursorType.Hand),
                HorizontalContentAlignment=HorizontalAlignment.Center,
                VerticalContentAlignment=VerticalAlignment.Center,
                Template=new Avalonia.Controls.Templates.FuncControlTemplate<Button>((ctrl,_)=>{
                    var surface=new Border{
                        CornerRadius=new(size/2),
                        BorderThickness=new(1),
                    };
                    void ApplyVisual(){
                        surface.Background=holder.PointerOver&&ctrl.IsEnabled?holder.HoverBg:holder.BaseBg;
                        surface.BorderBrush=holder.PointerOver&&ctrl.IsEnabled?holder.HoverBorder:holder.BaseBorder;
                        surface.Opacity=ctrl.IsEnabled?1:0.55;
                    }
                    void SyncContent(){
                        var next=holder.Content;
                        if(!ReferenceEquals(surface.Child,next))surface.Child=next;
                    }
                    void OnProp(object? _,AvaloniaPropertyChangedEventArgs e){
                        if(e.Property==InputElement.IsEnabledProperty)ApplyVisual();
                    }
                    void OnEnter(object? _,PointerEventArgs __){holder.PointerOver=true;ApplyVisual();}
                    void OnExit(object? _,PointerEventArgs __){holder.PointerOver=false;ApplyVisual();}
                    holder.Refresh=ApplyVisual;
                    holder.RefreshContent=SyncContent;
                    surface.AttachedToVisualTree+=(_,_)=>{
                        ctrl.PropertyChanged+=OnProp;
                        ctrl.PointerEntered+=OnEnter;
                        ctrl.PointerExited+=OnExit;
                        holder.Refresh=ApplyVisual;
                        holder.RefreshContent=SyncContent;
                        SyncContent();
                        ApplyVisual();
                    };
                    surface.DetachedFromVisualTree+=(_,_)=>{
                        ctrl.PropertyChanged-=OnProp;
                        ctrl.PointerEntered-=OnEnter;
                        ctrl.PointerExited-=OnExit;
                        holder.PointerOver=false;
                        if(holder.Refresh==ApplyVisual)holder.Refresh=null;
                        if(holder.RefreshContent==SyncContent)holder.RefreshContent=null;
                        surface.Child=null;
                    };
                    SyncContent();
                    ApplyVisual();
                    AnimateButton(ctrl,surface,icon:true);
                    return surface;
                })
            };
            holder.Button=btn;
            btn.Click+=(_,_)=>_=Safe(action);
            return holder;
        }

        var playGlass=GlassBtn(44,()=>StartItem(Current()));
        var play=playGlass.Button;
        var playGlyph=Glyph("play_filled",20,Brushes.White);
        playGlyph.Margin=new(2,0,0,0);
        playGlass.SetContent(playGlyph);
        playGlass.SetPalette(B("#BF101218"),B("#DD1B1F29"),B("#40FFFFFF"),B("#6BFFFFFF"));

        var likeGlass=GlassBtn(28,()=>Toggle(true));
        var doneGlass=GlassBtn(28,()=>Toggle(false));
        var like=likeGlass.Button;
        var done=doneGlass.Button;

        var controls=wide?Row(10,like,play,done):Stack(10,play,Row(8,like,done));
        play.HorizontalAlignment=HorizontalAlignment.Center;
        controls.HorizontalAlignment=HorizontalAlignment.Center;controls.VerticalAlignment=VerticalAlignment.Center;
        if(!wide)controls.Margin=new(0,12,0,0);
        var hover=new Grid{Opacity=0,IsHitTestVisible=false,
            Transitions=MotionEnabled?new Transitions{new DoubleTransition{Property=OpacityProperty,Duration=TimeSpan.FromMilliseconds(140)}}:null};
        hover.Children.Add(new Border{IsHitTestVisible=false,Background=Shade("#18000000","#7A000000")});
        hover.Children.Add(controls);cover.Children.Add(hover);

        var frameBorder=new Border{
            CornerRadius=radius,BorderThickness=new(1),
            BorderBrush=isLight?B("#14000000"):B("#1AFFFFFF"),
            IsHitTestVisible=false
        };
        cover.Children.Add(frameBorder);
        var rim=new Border{
            CornerRadius=radius,BorderThickness=new(1),
            BorderBrush=isLight?B("#55000000"):B("#66FFFFFF"),
            Opacity=0,IsHitTestVisible=false,
            Transitions=MotionEnabled?new Transitions{new DoubleTransition{Property=OpacityProperty,Duration=TimeSpan.FromMilliseconds(140)}}:null
        };
        cover.Children.Add(rim);

        void Highlight(bool on){
            play.Focusable=like.Focusable=done.Focusable=on;
            hover.Opacity=on?1:0;hover.IsHitTestVisible=on;rim.Opacity=on?1:0;bottom.Opacity=on?0:1;
            if(MotionEnabled)coverArt.RenderTransform=Avalonia.Media.Transformation.TransformOperations.Parse(on?"scale(1.03)":"scale(1)");
        }
        Highlight(false);
        cover.PointerEntered+=(_,_)=>Highlight(true);
        cover.PointerExited+=(_,_)=>Highlight(cover.IsKeyboardFocusWithin);
        click.GotFocus+=(_,e)=>{
            if(e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional){
                rim.BorderBrush=Accent;rim.BorderThickness=new(3);
                Highlight(true);
            }
        };
        click.LostFocus+=(_,_)=>{
            rim.BorderBrush=isLight?B("#55000000"):B("#66FFFFFF");
            rim.BorderThickness=new(1);
        };
        cover.LostFocus+=(_,_)=>Dispatcher.UIThread.Post(()=>{if(!cover.IsKeyboardFocusWithin&&!cover.IsPointerOver)Highlight(false);});

        static void Hint(Button target,string text){
            ToolTip.SetTip(target,text);target.SetValue(AutomationProperties.NameProperty,text);
        }
        string FavoriteLabel()=>state.Value.IsFavorite?"取消收藏":"添加收藏";
        string WatchedLabel()=>state.Value.Played?"标为未观看":"标为已观看";
        string PlayLabel()=>state.Value.PlaybackPositionTicks>0?"继续播放":"立即播放";

        var inactiveBg=B("#B8101218");
        var inactiveHoverBg=B("#D91C202A");
        var inactiveBorder=B("#33FFFFFF");
        var inactiveHoverBorder=B("#59FFFFFF");
        var favActiveBg=B("#CC1A160D");
        var favActiveHoverBg=B("#E0262013");
        var favActiveBorder=B("#80F5C451");
        var favActiveHoverBorder=B("#B3F5C451");
        var doneActiveBg=Luma.Theme.WithAlpha(accentColor,225);
        var doneActiveHoverBg=Luma.Theme.WithAlpha(accentColor,245);
        var doneActiveBorder=B("#40FFFFFF");
        var doneActiveHoverBorder=B("#66FFFFFF");

        void Update(){
            if(mode!=pageMode||style!=pageStyle){
                mode=pageMode;style=pageStyle;
                title.Text=CardTitle();
                title.IsVisible=style.Title;
                DrawLabels();
            }
            var user=state.Value;
            var remaining=PosterProgress(user.PlaybackPositionTicks,item.RunTimeTicks);
            favorite.IsVisible=style.Favorite&&user.IsFavorite;
            watched.IsVisible=style.Watched&&user.Played;
            progress.IsVisible=style.Progress&&remaining.Length>0;
            if(progress.IsVisible)progress.Value=100d*user.PlaybackPositionTicks/item.RunTimeTicks!.Value;
            var caption=mode=="关闭"?item.ProductionYear?.ToString()??"":Caption(item);
            if(AndroidLayout&&wide){
                remainingBadge.IsVisible=progress.IsVisible;
                if(progress.IsVisible){
                    var time=TimeSpan.FromTicks(item.RunTimeTicks!.Value-user.PlaybackPositionTicks);
                    ((TextBlock)remainingBadge.Child!).Text=$"剩余 {(int)time.TotalMinutes}分{time.Seconds}秒";
                    lowerLabels.IsVisible=false;
                }else lowerLabels.IsVisible=true;
            }
            meta.Text=AndroidLayout&&mode!="详细"?item.ProductionYear?.ToString()??"":
                wide&&progress.IsVisible?remaining:caption;
            if(historyEpisode&&item.IndexNumber is int number){
                var season=item.ParentIndexNumber is int s?$"S{s:00} ":"";
                meta.Text=$"{season}E{number:00}  {item.Name}";
            }
            meta.IsVisible=style.Subtitle&&!string.IsNullOrWhiteSpace(meta.Text);
            likeGlass.SetContent(Glyph(user.IsFavorite?"liked":"unlike_detail",14.5,user.IsFavorite?goldBrush:Brushes.White));
            doneGlass.SetContent(Glyph("done_detail",15,user.Played?accentInk:Brushes.White));
            if(user.IsFavorite)likeGlass.SetPalette(favActiveBg,favActiveHoverBg,favActiveBorder,favActiveHoverBorder);
            else likeGlass.SetPalette(inactiveBg,inactiveHoverBg,inactiveBorder,inactiveHoverBorder);
            if(user.Played)doneGlass.SetPalette(doneActiveBg,doneActiveHoverBg,doneActiveBorder,doneActiveHoverBorder);
            else doneGlass.SetPalette(inactiveBg,inactiveHoverBg,inactiveBorder,inactiveHoverBorder);
            like.IsEnabled=done.IsEnabled=!state.Busy;
            Hint(play,PlayLabel());Hint(like,FavoriteLabel());Hint(done,WatchedLabel());
            var details=string.Join("\n",new[]{item.Title,item.Meta,remaining,
                string.Join("   ",new[]{info.Quality,info.Range,info.Codec,info.Audio,info.Languages}.Where(s=>!string.IsNullOrEmpty(s)))}
                .Where(s=>!string.IsNullOrEmpty(s)));
            ToolTip.SetTip(title,details);
            ToolTip.SetTip(click,style.Title?null:details);
            FitLabels();
        }
        stack.AttachedToVisualTree+=(_,_)=>{state.Changed+=Update;Update();};
        stack.DetachedFromVisualTree+=(_,_)=>state.Changed-=Update;

        // Attach the context menu to the entire card, including title and hover actions.
        var menu=new ContextMenu();
        menu.Opening+=(_,_)=>{
            var actions=new List<Control>();
            void Add(string label,Action run,bool enabled=true){
                var entry=new MenuItem{Header=label,IsEnabled=enabled};
                entry.Click+=(_,_)=>{if(!ct.IsCancellationRequested)run();};
                actions.Add(entry);
            }
            Add("打开详情",()=>OpenItem(Current()));
            if(item.Type is "Movie" or "Episode" or "Video" or "Series" or "Season"){
                if(!DownloadAllowed)Add(offlineView?"离线模式不可下载":"此账户无下载权限",()=>{},false);
                else if(item.Type is "Series" or "Season")Add("选集下载",()=>OpenSeriesDownloads(Current()));
                else Add("下载原文件",()=>QueueDownload(Current()));
            }
            Add(PlayLabel(),()=>_=Safe(()=>StartItem(Current())));
            if(item.Type is "Movie" or "Episode"&&state.Value.PlaybackPositionTicks>0)
                Add("从头播放",()=>_=Safe(()=>Play(item with{UserData=state.Value with{PlaybackPositionTicks=0}})));
            if(item.Type=="Episode"&&!string.IsNullOrEmpty(item.SeriesId))
                Add("打开所属剧集",()=>_=Safe(async()=>{
                    var parent=await api.Detail(item.SeriesId);
                    if(!ct.IsCancellationRequested)OpenItem(parent);
                }));
            actions.Add(new Separator());
            Add(FavoriteLabel(),()=>_=Safe(()=>Toggle(true)),!state.Busy);
            Add(WatchedLabel(),()=>_=Safe(()=>Toggle(false)),!state.Busy);
            Add("复制片名",()=>_=Safe(async()=>{
                if(Clipboard!=null)await Clipboard.SetTextAsync(item.Title);
            }));
            actions.Add(new Separator());
            Add("海报样式",()=>PosterSettings(()=>{
                if(ct.IsCancellationRequested)return;
                pageMode=PosterMode;pageStyle=ReadPosterStyle();
                foreach(var entry in posterStates.Values)entry.Notify();
                if(scroll.Content is StackPanel panel)panel.Children.OfType<MediaWall>().FirstOrDefault()?.Fit();
            }));
            menu.ItemsSource=actions;
        };
        stack.ContextMenu=menu;
        return stack;
    }
}
