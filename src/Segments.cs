namespace Luma;

partial class MainWindow
{
    sealed record SkipPreferences(string Mode="提示",int IntroSeconds=0,int OutroSeconds=0);
    static string SegmentKey(Account account)=>"segments:"+account.Key;
    SkipPreferences ReadSegments(Account account)
    {
        try{
            var prefs=JsonSerializer.Deserialize<SkipPreferences>(vm.Db.Get(SegmentKey(account),"{}"));
            if(prefs is { Mode:"自动" or "提示" or "关闭", IntroSeconds:>=0 and <=3600, OutroSeconds:>=0 and <=3600 })
                return prefs;
        }catch(JsonException){}
        return new();
    }
    string SegmentSummary {
        get{
            var prefs=ReadSegments(Api.Account);
            if(prefs.Mode=="关闭")return "关闭";
            string fallback=prefs.IntroSeconds+prefs.OutroSeconds==0?"仅使用服务器标记":
                $"剧集未标记时，片头 {prefs.IntroSeconds} 秒，片尾 {prefs.OutroSeconds} 秒";
            return $"{prefs.Mode}  ·  {fallback}";
        }
    }

    (Control form,Action save,Action reset) SegmentEditor(bool player)
    {
        var account=Api.Account;
        var prefs=ReadSegments(account);
        var mode=new ComboBox{
            Name="SegmentMode",ItemsSource=new[]{"关闭","提示","自动"},SelectedItem=prefs.Mode,
            Width=132,CornerRadius=new(7),Padding=new(10,5),FontSize=player?13:14
        };
        NumericUpDown Seconds(string name,int value)=>new(){
            Name=name,Minimum=0,Maximum=3600,Increment=5,Value=value,
            FormatString="0",ClipValueToMinMax=true,Width=132,FontSize=player?13:14,
            CornerRadius=new(7),HorizontalContentAlignment=HorizontalAlignment.Center
        };
        var intro=Seconds("IntroSeconds",prefs.IntroSeconds);
        var outro=Seconds("OutroSeconds",prefs.OutroSeconds);
        void Update()=>intro.IsEnabled=outro.IsEnabled=mode.SelectedItem as string!="关闭";
        mode.SelectionChanged+=(_,_)=>Update();Update();
        var text=player?B("#E5E7EB"):Ink;
        var hint=player?B("#9CA3AF"):Dim;
        var form=Stack(10,
            Pair(T("跳过方式",player?13:14,text),mode),
            Pair(T("片头（秒）",player?13:14,text),intro),
            Pair(T("片尾（秒）",player?13:14,text),outro),
            T("优先使用 Jellyfin 标记。剧集缺少对应标记时使用固定秒数，0 表示不跳过。",player?12:12.5,hint,false,4));
        void Save(){
            int Value(NumericUpDown field)=>(int)Math.Clamp(decimal.Round(field.Value??0),0,3600);
            var settings=new SkipPreferences(mode.SelectedItem as string??"提示",Value(intro),Value(outro));
            vm.Db.Put(SegmentKey(account),JsonSerializer.Serialize(settings));
        }
        void ResetFields(){mode.SelectedItem="提示";intro.Value=outro.Value=0;}
        return (form,Save,ResetFields);
    }

    void SegmentSettings(Action refresh)
    {
        var editor=SegmentEditor(false);
        PrefDialog("跳过片头片尾",editor.form,"保存",()=>{editor.save();refresh();},editor.reset);
    }

    Control SegmentOptions(Action saved)
    {
        var editor=SegmentEditor(true);
        var commit=new MotionButton(this){
            Name="SaveSegments",Content="保存",
            FontSize=12,FontWeight=FontWeight.Medium,
            Background=B("#F4F5F7"),Foreground=B("#0B0C0F"),
            BorderThickness=new(0),CornerRadius=new(7),Padding=new(14,5),
            Cursor=new Cursor(StandardCursorType.Hand)
        };
        commit.Classes.Add("luma-btn-hero");
        commit.Click+=(_,_)=>{editor.save();saved();};
        var divider=new Border{Height=1,Background=B("#14FFFFFF"),Margin=new(0,2,0,2)};
        var panel=Stack(10,Pair(T("跳过片头片尾",13.5,Brushes.White,true),commit),divider,editor.form);
        panel.Width=312;
        panel.Margin=new(2,0,4,4);
        return panel;
    }

    // Jellyfin uses 100 ns ticks. Keep server markers separate from the per-account
    // episode fallback so a missing outro never replaces a valid intro (or vice versa).
    internal sealed record MediaMarker(string Type,long StartTicks,long EndTicks);
    sealed record Markers(MediaMarker[]? Items);
    internal readonly record struct SegmentRange(string Type,double Start,double End);
    internal static SegmentRange[] SegmentRanges(MediaMarker[] markers,bool episode,double duration,int intro,int outro)
    {
        if(!double.IsFinite(duration)||duration<=1)return [];
        List<SegmentRange> ranges=[];
        foreach(var m in markers){
            if(m is not {Type:"Intro" or "Outro"}||m.StartTicks<0||m.EndTicks<=m.StartTicks)continue;
            var start=m.StartTicks/(double)TimeSpan.TicksPerSecond;
            var end=Math.Min(duration,m.EndTicks/(double)TimeSpan.TicksPerSecond);
            if(end<=start||end-start>=duration||m.Type=="Intro"&&end>=duration)continue;
            ranges.Add(new(m.Type,start,end));
        }
        if(episode){
            bool addIntro=intro>0&&intro<duration&&!ranges.Any(x=>x.Type=="Intro");
            bool addOutro=outro>0&&outro<duration&&!ranges.Any(x=>x.Type=="Outro");
            // A short special or trailer may be shorter than the configured skips.
            if(!(addIntro&&addOutro&&intro+outro>=duration)){
                if(addIntro&&ranges.All(x=>x.Start>intro))ranges.Add(new("Intro",0,intro));
                if(addOutro&&ranges.All(x=>x.End<duration-outro))ranges.Add(new("Outro",duration-outro,duration));
            }
        }
        return ranges.Distinct().OrderBy(x=>x.Start).ToArray();
    }

    sealed class SegmentController : IDisposable
    {
        readonly MainWindow owner;
        readonly Server api;
        readonly Action<double> seek;
        readonly HashSet<(string,double)> handled=[];
        CancellationTokenSource? loading;
        SkipPreferences settings=new();
        MediaMarker[]? markers;
        SegmentRange[] ranges=[];
        double lastDuration;
        bool episode;
        string? id;
        SegmentRange? offered;
        public Button Button {get;}

        public SegmentController(MainWindow owner,Server api,Action<double> seek)
        {
            this.owner=owner;this.api=api;this.seek=seek;
            Button=new MotionButton(owner){
                Name="SkipSegment",Content="跳过片头",IsVisible=false,
                HorizontalAlignment=HorizontalAlignment.Right,
                VerticalAlignment=VerticalAlignment.Bottom,
                Margin=new(0,0,32,118),Padding=new(18,9),
                FontSize=13.5,FontWeight=FontWeight.SemiBold,
                Background=B("#F4F5F7"),Foreground=B("#0B0C0F"),
                BorderBrush=B("#38FFFFFF"),BorderThickness=new(1),
                CornerRadius=new(8),Cursor=new Cursor(StandardCursorType.Hand)
            };
            Button.Template=new Avalonia.Controls.Templates.FuncControlTemplate<Button>((button,_)=>{
                var chrome=new Border{
                    Background=button.Background,
                    BorderBrush=button.BorderBrush,
                    BorderThickness=button.BorderThickness,
                    CornerRadius=button.CornerRadius,
                    Padding=button.Padding,
                    BoxShadow=Luma.Theme.ElevatedShadow,
                    Child=new Avalonia.Controls.Presenters.ContentPresenter{
                        Name="SkipContent",
                        Content=button.Content,
                        Background=Brushes.Transparent,
                        BorderThickness=new(0),
                        Foreground=button.Foreground,
                        FontSize=button.FontSize,
                        FontWeight=button.FontWeight,
                        HorizontalAlignment=HorizontalAlignment.Center,
                        VerticalAlignment=VerticalAlignment.Center
                    }
                };
                button.PropertyChanged+=(_,e)=>{
                    var presenter=(Avalonia.Controls.Presenters.ContentPresenter)chrome.Child!;
                    if(e.Property==Button.ContentProperty)presenter.Content=button.Content;
                    else if(e.Property==Button.ForegroundProperty)presenter.Foreground=button.Foreground;
                };
                owner.AnimateButton(button,chrome,icon:false);
                button.PropertyChanged+=(_,e)=>{
                    if(e.Property==InputElement.IsPointerOverProperty||e.Property==Button.IsPressedProperty||e.Property==InputElement.IsEffectivelyEnabledProperty)
                        chrome.Background=!button.IsEffectivelyEnabled?button.Background:button.IsPressed?B("#DFE2E8"):button.IsPointerOver?Brushes.White:button.Background;
                };
                return chrome;
            });
            Button.Click+=(_,_)=>{if(offered is {} target)Skip(target);};
        }
        public async Task Load(Item item,bool local=false)
        {
            Dispose();
            var prefs=owner.ReadSegments(api.Account);
            if(id!=item.Id||prefs!=settings)handled.Clear();
            id=item.Id;settings=prefs;
            if(settings.Mode=="关闭")return;
            episode=item.Type=="Episode";
            if(local){markers=[];return;}
            var request=loading=new CancellationTokenSource(TimeSpan.FromSeconds(4));
            MediaMarker[] data=[];
            try{
                var result=await api.Get<Markers>($"MediaSegments/{Uri.EscapeDataString(item.Id)}",request.Token);
                data=result.Items??[];
            }
            catch(Exception e) when(e is HttpRequestException or OperationCanceledException or JsonException or ObjectDisposedException || e.GetType()==typeof(Exception)){
                // Older servers may not implement this endpoint. Playback must remain available.
            }
            if(request==loading)markers=data;
        }
        void Hide(){
            offered=null;
            owner.AnimateToast(Button,false);
        }
        void Skip(SegmentRange range)
        {
            Hide();
            // Don't auto-skip a second time if the viewer deliberately rewinds.
            handled.Add((range.Type,range.Start));
            seek(Math.Min(range.End,lastDuration-.2));
        }
        public void Tick(double time,double duration,bool enabled,bool paused)
        {
            if(!enabled||markers==null||!double.IsFinite(time)||!double.IsFinite(duration)||duration<=1){
                Hide();return;
            }
            if(Math.Abs(duration-lastDuration)>.05){
                lastDuration=duration;
                ranges=SegmentRanges(markers,episode,duration,settings.IntroSeconds,settings.OutroSeconds);
            }
            foreach(var range in ranges){
                if(time<range.Start||time>=range.End-.25||
                    handled.Any(h=>h.Item1==range.Type&&Math.Abs(h.Item2-range.Start)<.5))continue;
                if(settings.Mode=="自动"){
                    if(!paused)Skip(range);
                    return;
                }
                if(offered!=range){
                    offered=range;
                    Button.Content=range.Type=="Intro"?"跳过片头":"跳过片尾";
                    owner.AnimateToast(Button,true);
                }
                return;
            }
            Hide();
        }
        public void Dispose()
        {
            loading?.Cancel();loading?.Dispose();loading=null;
            Hide();markers=null;lastDuration=0;ranges=[];
        }
    }
}
