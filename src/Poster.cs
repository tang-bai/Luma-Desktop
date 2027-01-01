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
        var label=T(text,11,B(color),false,1,FontWeight.SemiBold);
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
    static Border TomatoBadge(int score){
        var tomato=new Grid{Width=14,Height=14,VerticalAlignment=VerticalAlignment.Center};
        tomato.Children.Add(new Avalonia.Controls.Shapes.Ellipse{Margin=new(0,3,0,0),Fill=B("#FF493E")});
        tomato.Children.Add(new Avalonia.Controls.Shapes.Path{
            Data=Geometry.Parse("M7,3 L9,0 L9,3 L13,3 L9,5 L10,7 L7,5 L3,7 L5,4 L1,3 Z"),
            Fill=B("#93DA65")});
        var badge=new Border{
            Background=B("#E6101217"),CornerRadius=new(6),Padding=new(6,3),
            HorizontalAlignment=HorizontalAlignment.Right,IsHitTestVisible=false,
            Child=Row(4,tomato,T($"{score}%",12,Brushes.White,true))
        };
        badge.SetValue(AutomationProperties.NameProperty,$"影评人好评率 {score}%");
        return badge;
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

    sealed class PosterCard:StackPanel
    {
        public Action<Item,DateTimeOffset?> Rebind=null!;
        public Func<bool> CanRecycle=null!;
    }

    PosterCard Card(Item item,bool wide=false,bool history=false,DateTimeOffset? playedAt=null)
    {
        var api=Api;
        var ct=page.Token;
        var state=PosterStatus(item);
        var style=pageStyle;
        var mode=pageMode;
        var accent=Accent;
        var isLight=light;
        var info=PosterInfo.From(item.MediaStreams);
        var radius=new CornerRadius(Luma.Theme.RadiusMd);

        var cover=new Grid{Height=wide?125:195,Background=Shade("#1C1F28","#0E1015")};
        var fallbackIcon=Glyph("movie",wide?24:26,B("#6B7280"));
        fallbackIcon.Opacity=0.75;
        var fallbackTitle=T(item.Name,wide?14:13,B("#E5E7EB"),true,2);
        fallbackTitle.TextAlignment=TextAlignment.Center;
        var fallbackType=T(item.Type=="Series"?"剧集":item.Type=="Episode"?"单集":"电影",11,B("#9CA3AF"));
        fallbackType.TextAlignment=TextAlignment.Center;
        var fallback=Stack(6,fallbackIcon,fallbackTitle,fallbackType);
        fallback.Margin=new(12);fallback.VerticalAlignment=VerticalAlignment.Center;
        fallback.HorizontalAlignment=HorizontalAlignment.Center;
        cover.Children.Add(fallback);
        bool historyEpisode=history&&item.Type=="Episode";
        Image MakeArt(){
            string? episodeImage=null;
            if(wide&&item.Type=="Episode"&&item.ImageTags is { } tags){
                if(tags.ContainsKey("Primary"))episodeImage="Primary";
                else if(tags.ContainsKey("Thumb"))episodeImage="Thumb";
            }
            if(historyEpisode)episodeImage??="Primary";
            var image=Art(item,wide&&episodeImage==null,wide?720:480,episodeImage);
            if(MotionEnabled){
                image.RenderTransformOrigin=RelativePoint.Center;
                image.RenderTransform=Avalonia.Media.Transformation.TransformOperations.Parse("scale(1)");
                EnsureTransitions(image,new Avalonia.Animation.TransformOperationsTransition{
                    Property=RenderTransformProperty,Duration=TimeSpan.FromMilliseconds(220),
                    Easing=new Avalonia.Animation.Easings.CubicEaseOut()
                });
            }
            return image;
        }
        var coverArt=MakeArt();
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
        var goldBrush=B("#F5C451");
        var favorite=new Border{
            CornerRadius=new(10),Width=20,Height=20,
            Background=B("#D90B0C0F"),BorderBrush=B("#26FFFFFF"),BorderThickness=new(1),
            Child=Glyph("liked",12,goldBrush)
        };
        var watched=new Border{
            CornerRadius=new(8),Width=24,Height=24,
            Background=B("#F5F5F7"),Child=HudIcon("poster_check",11,B("#141416"))
        };
        favorite.SetValue(AutomationProperties.NameProperty,"已收藏");
        watched.SetValue(AutomationProperties.NameProperty,"已观看");
        badges.Children.Add(favorite);
        badges.Children.Add(watched);
        var topLabels=Row(3);
        var cache=Scores;
        var scores=new ScoreSet(item,cache.Options);
        CancellationTokenSource? lookup=null;
        var rating=Stack(3);
        var lowerLabels=Row(3);
        void DrawLabels(){
            topLabels.Children.Clear();rating.Children.Clear();lowerLabels.Children.Clear();
            if(style.Rating)
                foreach(var score in scores.List().Take(cache.Options.Count).Reverse())
                    rating.Children.Add(ScoreBadge(score));
            if(mode=="关闭")return;
            if((!AndroidLayout||mode=="详细")&&style.Quality&&info.Quality!=null)topLabels.Children.Add(Chip(info.Quality,"#F3F4F6","#CC0B0C0F","#24FFFFFF"));
            if(style.Quality&&info.Range!=null)topLabels.Children.Add(Chip(info.Range,"#16120A","#E6F0C55E","#33FFFFFF"));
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
        Control details=meta;
        TextBlock? historyTime=null;
        if(history){
            historyTime=T(playedAt?.ToLocalTime().ToString("HH:mm")??"",13,InkMuted);
            historyTime.Margin=new(6,2,4,0);
            historyTime.IsVisible=playedAt.HasValue;
            details=Pair(meta,historyTime);
        }
        var stack=new PosterCard{Width=wide?230:130,Margin=new(0,0,10,4),Children={box,title,details}};
        stack.SizeChanged+=(_,_)=>{
            if(stack.Bounds.Width<=0)return;
            cover.Height=Math.Round(stack.Bounds.Width*(wide?9d/16:1.5));
            title.FontSize=stack.Bounds.Width<115?15:17;
            meta.FontSize=stack.Bounds.Width<115?13:14;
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

        var menu=new ContextMenu();
        var playGlyph=HudIcon("play_filled",20);
        playGlyph.Margin=new(2,0,0,0);
        var play=GlassButton(playGlyph,"播放",()=>_=Safe(()=>StartItem(Current())),
            48,48,12,B("#BD000000"),B("#ED000000"));
        play.Name="PosterPlay";
        play.HorizontalAlignment=HorizontalAlignment.Center;
        play.VerticalAlignment=VerticalAlignment.Center;

        var check=HudIcon("poster_check",18);
        var heart=HudIcon("liked",19);
        var done=GlassButton(check,"已观看",()=>_=Safe(()=>Toggle(false)),32,32,8);
        var like=GlassButton(heart,"收藏",()=>_=Safe(()=>Toggle(true)),32,32,8);
        var more=GlassButton(HudIcon("poster_more",18),"更多操作",()=>{
            PopulateMenu();
            menu.Open(stack);
        },32,32,8);
        done.Name="PosterWatched";like.Name="PosterFavorite";more.Name="PosterMore";
        var actionsRow=Row(2,done,like,more);
        actionsRow.HorizontalAlignment=HorizontalAlignment.Right;
        actionsRow.VerticalAlignment=VerticalAlignment.Bottom;
        void LayoutActions(){
            var size=cover.Bounds.Size;
            if(size.Width<=0||size.Height<=0)return;
            var actionSize=Math.Clamp(Math.Floor(Math.Min((size.Width-12)/3,size.Height*.25)),22,36);
            foreach(var action in actionsRow.Children)action.Width=action.Height=actionSize;
            actionsRow.Margin=new(0,0,size.Width<140?3:7,10);
            var side=Math.Clamp(Math.Round(Math.Min(size.Width*.38,size.Height*.34)),32,78);
            play.Width=play.Height=side;
            // Keep the hit boxes separate even on compact landscape cards.
            play.Margin=new(0,0,0,Math.Max(0,side+2*(actionSize+13)-size.Height));
            playGlyph.Width=playGlyph.Height=Math.Clamp(Math.Round(side*.34),15,24);
            var icon=Math.Clamp(Math.Round(actionSize*.58),14,21);
            heart.Width=heart.Height=check.Width=check.Height=icon;
        }
        cover.SizeChanged+=(_,_)=>LayoutActions();
        var hover=new Grid{Opacity=0,IsHitTestVisible=false,
            Transitions=MotionEnabled?new Transitions{new DoubleTransition{Property=OpacityProperty,Duration=TimeSpan.FromMilliseconds(140)}}:null};
        hover.Children.Add(new Border{IsHitTestVisible=false,Background=Shade("#79000000","#AD000000")});
        hover.Children.Add(play);
        hover.Children.Add(actionsRow);
        cover.Children.Add(hover);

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
            play.Focusable=like.Focusable=done.Focusable=more.Focusable=on;
            badges.Opacity=remainingBadge.Opacity=on?0:1;
            hover.Opacity=on?1:0;hover.IsHitTestVisible=on;rim.Opacity=on?1:0;bottom.Opacity=on?0:1;
            if(MotionEnabled)coverArt.RenderTransform=Avalonia.Media.Transformation.TransformOperations.Parse(on?"scale(1.03)":"scale(1)");
        }
        Highlight(false);
        bool keyboardFocus=false;
        cover.PointerEntered+=(_,_)=>Highlight(true);
        cover.PointerExited+=(_,_)=>Highlight(keyboardFocus&&cover.IsKeyboardFocusWithin);
        cover.GotFocus+=(_,e)=>keyboardFocus=e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional;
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

        void Update(){
            if(mode!=pageMode||style!=pageStyle){
                mode=pageMode;style=pageStyle;
                StartLookup();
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
            bottom.Margin=new(6,6,6,progress.IsVisible?12:6);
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
            heart.Foreground=user.IsFavorite?goldBrush:Brushes.White;
            check.Foreground=user.Played?accent:Brushes.White;
            like.IsEnabled=done.IsEnabled=!state.Busy;
            Hint(play,PlayLabel());Hint(like,FavoriteLabel());Hint(done,WatchedLabel());
            var details=string.Join("\n",new[]{item.Title,item.Meta,remaining,
                string.Join("   ",scores.List().Where(s=>s.Source!="local").Select(s=>scoreNames[s.Source]+" "+s.Number+(s.Via=="MDBList"?" (Data via MDBList)":""))),
                string.Join("   ",new[]{info.Quality,info.Range,info.Codec,info.Audio,info.Languages}.Where(s=>!string.IsNullOrEmpty(s)))}
                .Where(s=>!string.IsNullOrEmpty(s)));
            ToolTip.SetTip(title,details);
            ToolTip.SetTip(click,style.Title?null:details);
            FitLabels();
        }
        async Task LoadScores(CancellationToken token){
            try{
                await cache.Load(item,values=>{
                    if(token.IsCancellationRequested)return;
                    scores.Merge(values);
                    DrawLabels();
                    Update();
                },token,ct);
            }catch(OperationCanceledException){}
        }
        void StartLookup(){
            lookup?.Cancel();
            lookup?.Dispose();
            lookup=null;
            if(!style.Rating||offlineView||ct.IsCancellationRequested)return;
            lookup=CancellationTokenSource.CreateLinkedTokenSource(ct);
            _=LoadScores(lookup.Token);
        }
        stack.AttachedToVisualTree+=(_,_)=>{state.Changed+=Update;Update();StartLookup();};
        stack.DetachedFromVisualTree+=(_,_)=>{
            state.Changed-=Update;
            lookup?.Cancel();
            lookup?.Dispose();
            lookup=null;
        };

        // Attach the context menu to the entire card, including title and hover actions.
        void PopulateMenu(){
            var actions=new List<Control>();
            void Add(string label,Action run,bool enabled=true){
                var entry=new MenuItem{Header=label,IsEnabled=enabled};
                entry.Click+=(_,_)=>{if(!ct.IsCancellationRequested)run();};
                actions.Add(entry);
            }
            Add("打开详情",()=>OpenItem(Current()));
            if(item.Type is "Movie" or "Episode" or "Video" or "Series" or "Season"){
                if(!DownloadAllowed)Add(!vm.PendingPolicy.IsCompleted?"正在检查下载权限":offlineView?"离线模式不可下载":"此账户无下载权限",()=>{},false);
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
        }
        menu.Opening+=(_,_)=>PopulateMenu();
        stack.ContextMenu=menu;
        // Only rebind detached cards. Busy callbacks and open menus keep their
        // original item, and attachment wires the new state exactly once.
        stack.CanRecycle=()=>!state.Busy&&!menu.IsOpen&&!stack.IsKeyboardFocusWithin
            &&!click.IsPressed&&!play.IsPressed&&!like.IsPressed&&!done.IsPressed&&!more.IsPressed;
        stack.Rebind=(next,date)=>{
            menu.ItemsSource=null;
            item=next;
            scores=new ScoreSet(next,cache.Options);
            state=PosterStatus(next);
            info=PosterInfo.From(next.MediaStreams);
            historyEpisode=history&&next.Type=="Episode";
            if(historyTime!=null){
                historyTime.Text=date?.ToLocalTime().ToString("HH:mm")??"";
                historyTime.IsVisible=date.HasValue;
            }
            fallbackTitle.Text=next.Name;
            fallbackType.Text=next.Type=="Series"?"剧集":next.Type=="Episode"?"单集":"电影";
            click.SetValue(AutomationProperties.NameProperty,next.Title);
            title.Text=CardTitle();
            // A fresh image owns a separate cancellation scope for each binding.
            var previousArt=coverArt;
            coverArt=MakeArt();
            cover.Children[cover.Children.IndexOf(previousArt)]=coverArt;
            keyboardFocus=false;
            Highlight(false);
            DrawLabels();
        };
        return stack;
    }
}
