namespace Luma;

partial class MainWindow
{
    readonly static Dictionary<string,string> scoreNames=new(){
        ["bgm"]="Bangumi",["mal"]="MyAnimeList",["rt"]="烂番茄 · 影评人",
        ["pop"]="烂番茄 · 观众",["imdb"]="IMDb",["local"]="Jellyfin 社区"};
    string ScoreKey=>"rating-options:"+Api.Account.Key;
    RatingCache? scoreCache;
    string? scoreAccount;
    RatingCache Scores{
        get{
            if(scoreCache==null||scoreAccount!=ScoreKey){
                scoreAccount=ScoreKey;
                ScoreOptions? prefs=null;
                try{prefs=JsonSerializer.Deserialize<ScoreOptions>(vm.Db.Get(ScoreKey,"{}"));}catch(JsonException){}
                scoreCache=new(vm.Db,prefs??new());
            }
            return scoreCache;
        }
    }

    sealed class ScoreSet(Item item,ScoreOptions options){
        readonly Dictionary<string,MediaScore> remote=new();
        public void Merge(MediaScore[] values){
            foreach(var value in values)
                if(value.Via!="MDBList"||!remote.ContainsKey(value.Source))remote[value.Source]=value;
        }
        public IEnumerable<MediaScore> List(){
            var order=(item.Type=="Series"&&RatingLookup.Anime(item)?options.Anime:options.Film).Split(',');
            foreach(var source in order){
                if(source=="local"&&item.CommunityRating is >0 and <=10)
                    yield return new("local",item.CommunityRating.Value);
                else if(remote.TryGetValue(source,out var score))yield return score;
                else if(source=="rt"&&item.RottenTomatoesScore is int rt)yield return new("rt",rt,"Jellyfin");
            }
        }
    }
    static readonly Geometry SakuraShape=Geometry.Parse(
        "M8,7 C4,5 4.5,1 6.4,0 L8,1.6 L9.6,0 C11.5,1 12,5 8,7 Z "+
        "M9,7.7 C9.5,3.3 13.5,2.5 15.1,4 L14,6 L16,7 C15.6,9.2 11.6,10.6 9,7.7 Z "+
        "M8.6,8.8 C13,8 15.1,11.6 14.1,13.4 L12,13.1 L11.7,15.4 C9.4,15.8 7.1,12.6 8.6,8.8 Z "+
        "M7.4,8.8 C8.9,12.6 6.6,15.8 4.3,15.4 L4,13.1 L1.9,13.4 C0.9,11.6 3,8 7.4,8.8 Z "+
        "M7,7.7 C4.4,10.6 0.4,9.2 0,7 L2,6 L0.9,4 C2.5,2.5 6.5,3.3 7,7.7 Z");
    static Border ScoreBadge(MediaScore score){
        if(score.Source=="rt")return TomatoBadge((int)Math.Round(score.Value));
        var color=score.Source switch{"mal"=>"#A2C4FF","pop"=>"#FFF0BC",_=>"#FFDA71"};
        var badge=Chip($"{score.Label} {score.Number}",color,"#E6101217");
        if(score.Source=="bgm"){
            var flower=new Grid{Width=16,Height=16,VerticalAlignment=VerticalAlignment.Center,Children={
                new Avalonia.Controls.Shapes.Path{Data=SakuraShape,Fill=B("#FF9EC6")},
                new Avalonia.Controls.Shapes.Ellipse{Margin=new(6.5),Fill=B("#FFE6A6")}
            }};
            badge.Child=Row(4,flower,T(score.Number,12,Brushes.White,true));
            badge.CornerRadius=new(6);
        }
        badge.HorizontalAlignment=HorizontalAlignment.Right;
        badge.SetValue(AutomationProperties.NameProperty,scoreNames[score.Source]+" "+score.Number);
        return badge;
    }

    void DetailScores(Item item,WrapPanel badges,CancellationToken ct){
        var cache=Scores;
        var scores=new ScoreSet(item,cache.Options);
        var tags=badges.Children.ToArray();
        void Render(){
            badges.Children.Clear();
            foreach(var score in scores.List()){
                var text=score.Source switch{"rt" when score.Via=="Jellyfin"=>"影评人","local"=>"★",_=>scoreNames[score.Source]};
                var badge=PillTag($"{text} {score.Number}",score.Source=="local"?RatingGold:Ink,SurfaceHover,Hairline,12);
                badge.Margin=new(0,0,7,4);
                ToolTip.SetTip(badge,score.Via=="MDBList"?"Data via MDBList":score.Via==""?"Jellyfin":score.Via);
                badges.Children.Add(badge);
            }
            foreach(var tag in tags)badges.Children.Add(tag);
        }
        Render();
        if(!offlineView)_=cache.Load(item,values=>{if(!ct.IsCancellationRequested){scores.Merge(values);Render();}},ct);
    }

    void RatingSettings(Action refresh){
        var options=Scores.Options;
        var count=new ComboBox{ItemsSource=new[]{"显示一个","显示两个"},SelectedIndex=options.Count-1};
        var secret=new TextBox{PasswordChar='●',Watermark=options.Secret==""?"可选，输入 MDBList API Key":"已保存，留空保持不变"};
        var remove=new CheckBox{Content="移除已保存的密钥",IsVisible=options.Secret!=""};
        (Control panel,Func<string> read) Editor(string order){
            var ids=order.Split(',',StringSplitOptions.RemoveEmptyEntries).Where(scoreNames.ContainsKey).ToList();
            var enabled=ids.ToHashSet();
            ids.AddRange(scoreNames.Keys.Except(enabled));
            var panel=Stack(3);
            void Render(){
                panel.Children.Clear();
                foreach(var id in ids){
                    var flag=new CheckBox{Content=scoreNames[id],IsChecked=enabled.Contains(id),MinHeight=30};
                    flag.IsCheckedChanged+=(_,_)=>{if(flag.IsChecked==true)enabled.Add(id);else enabled.Remove(id);};
                    void Move(int delta){
                        int i=ids.IndexOf(id);
                        (ids[i],ids[i+delta])=(ids[i+delta],ids[i]);
                        Render();
                    }
                    var up=GhostBtn("↑",()=>Move(-1));
                    var down=GhostBtn("↓",()=>Move(1));
                    up.IsEnabled=id!=ids.First();down.IsEnabled=id!=ids.Last();
                    up.Padding=down.Padding=new(10,3);
                    panel.Children.Add(Pair(flag,Row(4,up,down)));
                }
            }
            Render();
            return(panel,()=>string.Join(',',ids.Where(enabled.Contains)));
        }
        var anime=Editor(options.Anime);
        var film=Editor(options.Film);
        var tabs=new TabControl{ItemsSource=new[]{
            new TabItem{Header="动漫剧集",Content=anime.panel},
            new TabItem{Header="电影和其他",Content=film.panel}},SelectedIndex=0};
        string Last(string id)=>vm.Db.Get("rating-status:"+id,"暂无记录").Replace("TaskCanceledException","连接超时");
        var form=Stack(10,Pair(T("海报右下角",14,Ink,true),count),
            T("按顺序显示可用评分。详情页显示全部已勾选的来源。",12,Dim,false,3),tabs,
            T("动画匹配会向 Bangumi 和 Jikan（MAL）查询片名或条目 ID。取消勾选可关闭对应查询。",12,Dim,false,4),
            T("最近一次在线查询",14,Ink,true),
            T($"Bangumi   {Last("bgm")}\nMyAnimeList   {Last("mal")}\nMDBList   {(options.Secret==""?"未配置":Last("mdb"))}",12,Dim,false,5),
            T("MDBList 个人密钥",14,Ink,true),secret,remove,
            T("可按 IMDb 或 TMDb ID 补充影评人、观众、IMDb 和 MAL 评分。密钥由 Windows 当前用户加密保存。评分缓存 7 天，缺失结果 2 天后重查。",12,Dim,false,5));
        PrefDialog("评分来源与排序",form,"保存",()=>{
            var key=secret.Text?.Trim()??"";
            var updated=new ScoreOptions(anime.read(),film.read(),count.SelectedIndex+1,
                remove.IsChecked==true?"":key==""?options.Secret:ScoreOptions.Protect(key));
            vm.Db.Put(ScoreKey,JsonSerializer.Serialize(updated));
            scoreCache=null;
            refresh();
        });
    }
}
