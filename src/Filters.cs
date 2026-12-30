using Avalonia.Automation;
using System.Runtime.CompilerServices;

namespace Luma;

partial class MainWindow
{
    // A history entry owns its selection, including trips into details and back.
    // Do not carry account-dependent choices to an unrelated query or server.
    readonly ConditionalWeakTable<Func<Task>,BrowseSelection> browseSelections=new();
    sealed class BrowseSelection
    {
        public string Key="";
        public bool Expanded;
        public string[] Years=[],Genres=[];
        public bool Loaded;
        public FilterValues Values=new();
    }
    sealed record FilterValues(string Kind="",string Year="",string Genre="",int Rating=0,
        int Played=0,int Favorite=0,int Sort=0,int Direction=0);
    static readonly string[] sortKeys=["SortName","DateCreated","CommunityRating","PremiereDate","ProductionYear","Runtime","PlayCount","DatePlayed"];
    static readonly string[] sortNames=["名称","加入时间","评分","上映日期","出品年份","时长","播放次数","观看时间"];

    sealed class BrowseQuery(string source)
    {
        readonly Dictionary<string,string> fields=source.Split('&',StringSplitOptions.RemoveEmptyEntries)
            .Select(x=>x.Split('=',2)).Where(x=>x.Length==2)
            .ToDictionary(pair=>pair[0],pair=>pair[1],StringComparer.OrdinalIgnoreCase);
        public string Field(string key)=>Uri.UnescapeDataString(fields.GetValueOrDefault(key,""));
        public string[] Kinds=>Field("IncludeItemTypes").Split(',',StringSplitOptions.RemoveEmptyEntries);
        public bool FixedGenre=>Field("Genres")!=""||Field("GenreIds")!="";
        public bool FixedFavorite=>Field("Filters").Contains("IsFavorite",StringComparison.OrdinalIgnoreCase)||Field("IsFavorite")!="";
        public bool FixedPlayed=>Field("IsPlayed")!=""||Field("Filters").Contains("Played",StringComparison.OrdinalIgnoreCase);
        public FilterValues Defaults=>new(Sort:Math.Max(0,Array.IndexOf(sortKeys,Field("SortBy"))),
            Direction:Field("SortOrder")=="Descending"?1:0);
        public string Facets(string user,string endpoint){
            var scope=fields.Where(x=>x.Key.Equals("ParentId",StringComparison.OrdinalIgnoreCase)||x.Key.Equals("IncludeItemTypes",StringComparison.OrdinalIgnoreCase));
            return $"{endpoint}?UserId={user}&Recursive=true&"+string.Join('&',scope.Select(x=>x.Key+"="+x.Value));
        }
        public string Build(FilterValues v){
            var q=new Dictionary<string,string>(fields,StringComparer.OrdinalIgnoreCase);
            if(v.Kind!=""&&Kinds.Contains(v.Kind))q["IncludeItemTypes"]=v.Kind;
            if(v.Year!="")q["Years"]=Uri.EscapeDataString(v.Year);
            if(!FixedGenre&&v.Genre!="")q["Genres"]=Uri.EscapeDataString(v.Genre);
            if(v.Rating>0)q["MinCommunityRating"]=v.Rating.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if(!FixedPlayed&&v.Played>0)q["IsPlayed"]=v.Played==2?"true":"false";
            if(!FixedFavorite&&v.Favorite>0)q["IsFavorite"]=v.Favorite==1?"true":"false";
            q["SortBy"]=sortKeys[v.Sort];
            q["SortOrder"]=v.Direction==0?"Ascending":"Descending";
            return string.Join('&',q.Select(x=>x.Key+"="+x.Value));
        }
    }

    Control FilterPanel(BrowseQuery query,BrowseSelection state,TextBlock count,Func<Task> refresh,CancellationToken ct)
    {
        var kinds=query.Kinds;
        var defaults=query.Defaults;
        static string KindName(string k)=>k switch{"Movie"=>"电影","Series"=>"电视剧","Episode"=>"单集","Video"=>"视频",_=>k};
        var fields=new UniformGrid{Columns=Phone?2:4};
        ComboBox Choice(string name,string caption,string[] choices){
            var box=new ComboBox{
                Name="Filter"+name,ItemsSource=choices,SelectedIndex=0,
                HorizontalAlignment=HorizontalAlignment.Stretch,
                HorizontalContentAlignment=HorizontalAlignment.Stretch,
                FontSize=13.5,MaxDropDownHeight=260
            };
            box.SetValue(AutomationProperties.NameProperty,caption);
            var label=T(caption,12.5,Dim,true);label.Margin=new(2,0,0,0);
            var field=Stack(5,label,box);field.Margin=new(6,4,6,8);
            fields.Children.Add(field);return box;
        }
        var kind=Choice("Type","类型",kinds.Length>1?["全部类型",..kinds.Select(KindName)]:[KindName(kinds.FirstOrDefault()??"全部类型")]);
        kind.IsEnabled=kinds.Length>1;
        var year=Choice("Year","年份",["全部年份"]);
        var genre=Choice("Genre","题材",[query.FixedGenre?query.Field("Genres"):"全部题材"]);
        var rating=Choice("Rating","最低评分",["不限","5 分及以上","6 分及以上","7 分及以上","8 分及以上","9 分及以上"]);
        var played=Choice("Played","观看状态",query.FixedPlayed?[query.Field("IsPlayed")=="false"?"未观看":"已观看"]:["全部","未观看","已观看"]);
        var favorite=Choice("Favorite","收藏状态",query.FixedFavorite?["已收藏"]:["全部","已收藏","未收藏"]);
        played.IsEnabled=!query.FixedPlayed;favorite.IsEnabled=!query.FixedFavorite;
        var sort=Choice("Order","排序方式",sortNames);
        var direction=Choice("Direction","排序方向",["升序","降序"]);
        sort.SelectionChanged+=(_,_)=>direction.SelectedIndex=sort.SelectedIndex==0?0:1;
        void Restore(){
            var v=state.Values;
            kind.SelectedIndex=kinds.Length>1?Array.IndexOf(kinds,v.Kind)+1:0;
            year.ItemsSource=new[]{"全部年份"}.Concat(state.Years).ToArray();
            year.SelectedIndex=Array.IndexOf(state.Years,v.Year)+1;
            year.IsEnabled=state.Years.Length>0;
            if(!query.FixedGenre){
                genre.ItemsSource=new[]{"全部题材"}.Concat(state.Genres).ToArray();
                genre.SelectedIndex=Array.IndexOf(state.Genres,v.Genre)+1;
            }
            genre.IsEnabled=!query.FixedGenre&&state.Genres.Length>0;
            rating.SelectedIndex=Math.Max(0,v.Rating-4);
            played.SelectedIndex=v.Played;favorite.SelectedIndex=v.Favorite;
            sort.SelectedIndex=v.Sort;direction.SelectedIndex=v.Direction;
        }
        var toggle=new MotionButton(this){
            Name="AdvancedFilters",
            Padding=new(12,7),
            CornerRadius=new(Luma.Theme.RadiusSm),
            BorderThickness=new(1),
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
                    Child=new Avalonia.Controls.Presenters.ContentPresenter{
                        Name="FilterToggleContent",
                        Content=button.Content,
                        Background=Brushes.Transparent,
                        BorderThickness=new(0),
                        Foreground=button.Foreground,
                        HorizontalAlignment=button.HorizontalContentAlignment,
                        VerticalAlignment=button.VerticalContentAlignment
                    }
                };
                button.PropertyChanged+=(_,e)=>{
                    var presenter=(Avalonia.Controls.Presenters.ContentPresenter)chrome.Child!;
                    if(e.Property==Button.ContentProperty)presenter.Content=button.Content;
                    else if(e.Property==Button.ForegroundProperty)presenter.Foreground=button.Foreground;
                    else if(e.Property==Button.BackgroundProperty)chrome.Background=button.Background;
                    else if(e.Property==Button.BorderBrushProperty&&!button.IsPointerOver)chrome.BorderBrush=button.BorderBrush;
                    else if(e.Property==Button.PaddingProperty)chrome.Padding=button.Padding;
                    else if(e.Property==Button.CornerRadiusProperty)chrome.CornerRadius=button.CornerRadius;
                };
                button.PointerEntered+=(_,_)=>chrome.BorderBrush=HairlineStrong;
                button.PointerExited+=(_,_)=>chrome.BorderBrush=button.BorderBrush;
                AnimateButton(button,chrome,icon:false);
                return chrome;
            })
        };
        var summaryChips=new WrapPanel{Margin=new(0,2,0,0)};
        var status=T("",12.5,InkMuted,false,2);
        status.Margin=new(6,0,0,0);
        var apply=PrimaryBtn("应用筛选",()=>{});
        apply.Name="ApplyFilters";
        apply.FontSize=13.5;apply.Padding=new(16,8);
        var reset=GhostBtn("重置",()=>{});
        reset.Name="ResetFilters";
        reset.FontSize=13.5;reset.Padding=new(12,8);
        var actions=Row(8,reset,apply);actions.HorizontalAlignment=HorizontalAlignment.Right;
        var sheet=SurfaceCard(Stack(10,fields,status,HairlineDivider(new(0,2,0,2)),actions),12,new(12,14,12,12));

        var tabs=new WrapPanel();
        var labels=new List<Border>();
        var choices=new List<(string Label,FilterValues Value)>{("全部",defaults)};
        if(!query.FixedPlayed){
            choices.Add(("未看",defaults with{Played=1}));
            choices.Add(("已看",defaults with{Played=2}));
        }
        if(!query.FixedFavorite)choices.Add(("收藏",defaults with{Favorite=1}));
        choices.Add(("高分",defaults with{Rating=8}));
        if(AndroidLayout)foreach(var choice in choices){
            var label=new Border{Padding=new(12,8),BorderThickness=new(0,0,0,3)};
            labels.Add(label);
            var button=Flat(label,()=>Submit(choice.Value),
                choice.Label=="高分"?"评分至少 8 分":choice.Label);
            button.Name="QuickFilter"+tabs.Children.Count;

            tabs.Children.Add(button);
        }
        void UpdateBar(){
            var v=state.Values;
            for(int i=0;i<tabs.Children.Count;i++){
                var b=labels[i];
                bool selected=v==choices[i].Value;
                b.BorderBrush=selected?PrefPrimary:Brushes.Transparent;
                b.Child=T(choices[i].Label,15,selected?PrefPrimary:Ink,selected);
            }
            var tags=new List<string>();
            if(v.Kind!="")tags.Add(KindName(v.Kind));
            if(v.Year!="")tags.Add(v.Year);
            if(v.Genre!="")tags.Add(v.Genre);
            if(v.Rating>0)tags.Add($"≥ {v.Rating} 分");
            if(v.Played>0)tags.Add(v.Played==1?"未观看":"已观看");
            if(v.Favorite>0)tags.Add(v.Favorite==1?"已收藏":"未收藏");
            if(v.Sort!=defaults.Sort||v.Direction!=defaults.Direction)tags.Add(sortNames[v.Sort]+(v.Direction==1?" ↓":" ↑"));

            summaryChips.Children.Clear();
            foreach(var tag in tags){
                var chip=PillTag(tag,PrefPrimary,PrefTint(.14),Luma.Theme.WithAlpha(AccentColor,65),11.5);
                chip.Margin=new(0,0,6,6);
                summaryChips.Children.Add(chip);
            }
            summaryChips.IsVisible=tags.Count>0&&!state.Expanded;
            if(sheet.IsLoaded)AnimateReveal(sheet,state.Expanded,-6);
            else{sheet.IsVisible=state.Expanded;sheet.Opacity=state.Expanded?1:0;}

            bool active=state.Expanded||tags.Count>0;
            var fg=active?PrefPrimary:Ink;
            toggle.Background=active?PrefTint(.14):Surface;
            toggle.BorderBrush=active?Luma.Theme.WithAlpha(AccentColor,110):Hairline;
            toggle.Foreground=fg;
            toggle.Content=Row(7,Glyph("filter",14,fg),T(state.Expanded?"收起筛选":tags.Count>0?$"筛选 · {tags.Count}":"筛选与排序",13.5,fg,active));
        }
        long request=0;
        async Task Expand(){
            if(state.Loaded||!state.Expanded)return;
            var id=++request;
            status.IsVisible=true;status.Text="正在读取年份和题材…";
            try{
                var yearRequest=Api.List(query.Facets(Api.U,"Years"),ct);
                var genreRequest=Api.Get<JsonElement>(query.Facets(Api.U,"Items/Filters2"),ct);
                await Task.WhenAll(yearRequest,genreRequest);
                var facets=await genreRequest;
                if(ct.IsCancellationRequested||request!=id)return;
                IEnumerable<string> Options(string field){
                    if(!facets.TryGetProperty(field,out var values)||values.ValueKind!=JsonValueKind.Array)yield break;
                    foreach(var v in values.EnumerateArray()){
                        var name=v.ValueKind==JsonValueKind.Object&&v.TryGetProperty("Name",out var n)?n.GetString():v.ToString();
                        if(!string.IsNullOrWhiteSpace(name))yield return name;
                    }
                }
                state.Years=(await yearRequest).Select(y=>y.Name).Where(s=>int.TryParse(s,out _)).Distinct().OrderDescending().ToArray();
                state.Genres=Options("Genres").Distinct().Order().ToArray();
                state.Loaded=true;
                year.ItemsSource=new[]{"全部年份"}.Concat(state.Years).ToArray();
                year.SelectedIndex=0;year.IsEnabled=state.Years.Length>0;
                if(!query.FixedGenre){
                    genre.ItemsSource=new[]{"全部题材"}.Concat(state.Genres).ToArray();
                    genre.SelectedIndex=0;genre.IsEnabled=state.Genres.Length>0;
                }
                status.IsVisible=false;
            }catch(Exception ex) when(ex is HttpRequestException or TaskCanceledException or JsonException){
                if(ct.IsCancellationRequested||id!=request)return;
                status.Text="暂时无法获取年份和题材。收起后重新展开即可重试。";
            }
        }
        toggle.Click+=(_,_)=>{
            state.Expanded=!state.Expanded;Restore();UpdateBar();_=Safe(Expand);
        };
        void Submit(FilterValues values){
            state.Values=values;state.Expanded=false;Restore();UpdateBar();
            scroll.Offset=default;_=Safe(refresh);
        }
        reset.Click+=(_,_)=>Submit(defaults);
        apply.Click+=(_,_)=>Submit(new(
            kind.SelectedIndex>0?kinds[kind.SelectedIndex-1]:"",
            year.SelectedIndex>0?state.Years[year.SelectedIndex-1]:"",
            genre.SelectedIndex>0?state.Genres[genre.SelectedIndex-1]:"",
            rating.SelectedIndex>0?rating.SelectedIndex+4:0,
            played.SelectedIndex,favorite.SelectedIndex,sort.SelectedIndex,direction.SelectedIndex));
        Restore();UpdateBar();_=Safe(Expand);
        var layout=Stack(10,Pair(count,toggle),summaryChips,sheet);
        if(AndroidLayout)layout.Children.Insert(0,tabs);
        layout.SizeChanged+=(_,_)=>fields.Columns=layout.Bounds.Width<640?2:4;
        return layout;
    }
}
