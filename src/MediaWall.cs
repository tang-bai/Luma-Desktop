using Avalonia.VisualTree;

namespace Luma;

partial class MainWindow
{
    // Only the canvas extent represents the whole query. Keep controls for the
    // viewport and one extra row on each side, independent of the scroll depth.
    sealed class MediaWall : Canvas
    {
        const int PageSize = 60, RetainedPages = 8;
        const double Gap = 16;
        readonly MainWindow host;
        readonly CancellationToken lifetime;
        readonly TextBlock count;
        readonly Button batch;
        readonly Button status;
        readonly Dictionary<int,Item[]> pages = new();
        readonly LinkedList<int> recent = new();
        // Evicted pages retain only Jellyfin IDs for batch selection, never streams or images.
        readonly SortedDictionary<int,Guid[]> visited = new();
        CancellationTokenSource? preparing;
        readonly Dictionary<int,PosterCard> cards = new();
        readonly Stack<PosterCard> recycled = new();
        readonly Dictionary<int,CancellationTokenSource> requests = new();
        readonly HashSet<int> failed = new();
        readonly DispatcherTimer settle = new(){ Interval=TimeSpan.FromMilliseconds(55) };
        string path = "";
        int columns = 1, first, last, generation;
        int? keyboardTarget;
        double rowHeight = 300, cardWidth = 146;
        bool dense;
        public int Total {get;private set;}
        internal int CachedPages => pages.Count;
        internal int ActiveCards => cards.Count;
        internal int Pending => requests.Count;
        public async Task Downloads(string title)
        {
            if(preparing!=null){preparing.Cancel();return;}
            if(!host.CheckDownloadAccess())return;
            using var cancel=CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            preparing=cancel;
            var previous=ToolTip.GetTip(batch);
            var api=host.Api;
            try{
                var ids=visited.Values.SelectMany(x=>x).Distinct().ToArray();
                var items=new Dictionary<Guid,Item>();
                foreach(var item in pages.Values.SelectMany(x=>x))
                    if(Guid.TryParse(item.Id,out var key))items[key]=item;
                ToolTip.SetTip(batch,"取消整理批量下载列表");
                foreach(var chunk in ids.Where(id=>!items.ContainsKey(id)).Chunk(36)){
                    count.Text=$"正在整理 {items.Count}/{ids.Length} · 再点下载取消";
                    var q="Ids="+string.Join(',',chunk.Select(id=>id.ToString("N")))+"&Limit="+chunk.Length;
                    var result=await api.List(api.Query(q),cancel.Token);
                    cancel.Token.ThrowIfCancellationRequested();
                    foreach(var item in result)
                        if(Guid.TryParse(item.Id,out var key)&&chunk.Contains(key))items[key]=item;
                }
                if(!cancel.IsCancellationRequested)
                    host.PickDownloads(title,ids.Where(items.ContainsKey).Select(id=>items[id]),false);
            }
            catch(OperationCanceledException) when(cancel.IsCancellationRequested){}
            finally{
                if(preparing==cancel){
                    preparing=null;
                    ToolTip.SetTip(batch,previous);
                    if(!lifetime.IsCancellationRequested&&Total>0)count.Text=$"{Total} 项";
                }
            }
        }

        readonly bool history;
        Server.HistoryEntry[]? historyEntries;
        readonly List<int> rowStarts=new();
        readonly Dictionary<int,Control> markers=new();
        readonly Border timeline=new(){Width=2,IsHitTestVisible=false};
        readonly double gutter;
        DateTime? Day(int index)=>historyEntries![index].PlayedAt?.LocalDateTime.Date;
        int RowOf(int index){
            if(!history||rowStarts.Count==0)return index/columns;
            int match=rowStarts.BinarySearch(index);
            return match>=0?match:~match-1;
        }
        int StartOf(int row)=>row<0?0:!history?Math.Min(Total,row*columns):
            row<rowStarts.Count?rowStarts[row]:Total;

        void ClearTimeline(){
            foreach(var label in markers.Values)Children.Remove(label);
            markers.Clear();
            rowStarts.Clear();
            timeline.Height=0;
        }
        void LayoutTimeline(){
            ClearTimeline();
            for(int i=0;i<Total;i++){
                if(i==0||i-rowStarts[^1]==columns||Day(i)!=Day(i-1))rowStarts.Add(i);
            }
            Height=rowStarts.Count*rowHeight;
            SetLeft(timeline,gutter-21);
            timeline.Height=Math.Max(0,Height-22);
        }
        void ShowDates(){
            foreach(var (index,marker) in markers.ToArray()){
                if(index>=first&&index<last)continue;
                Children.Remove(marker);
                markers.Remove(index);
            }
            var today=DateTime.Today;
            for(int row=RowOf(first);row<rowStarts.Count&&rowStarts[row]<last;row++){
                int index=rowStarts[row];
                var day=Day(index);
                if(markers.ContainsKey(index)||(index>0&&day==Day(index-1)))continue;
                var label=day==null?"未知":day==today?"今天":day==today.AddDays(-1)?"昨天":
                    day.Value.ToString(day.Value.Year==today.Year?"MM/dd":"yyyy/MM/dd");
                var text=T(label,14,day==today?host.Accent:host.Dim,true);
                text.TextAlignment=TextAlignment.Right;
                text.Margin=new(0,0,6,0);
                var dot=new Border{Width=12,Height=12,CornerRadius=new(6),Background=host.Base,
                    BorderBrush=day==today?host.Accent:host.InkMuted,BorderThickness=new(2),
                    VerticalAlignment=VerticalAlignment.Center};
                var marker=Pair(text,dot);
                marker.Width=gutter-14;
                marker.Height=24;
                SetTop(marker,row*rowHeight);
                Children.Add(marker);
                markers.Add(index,marker);
            }
        }
        public MediaWall(MainWindow window,TextBlock label,Button downloads,bool history=false)
        {
            this.history=history;host=window; lifetime=host.page.Token; count=label; batch=downloads;
            // Reserve 86 for yyyy/MM/dd plus the marker inset, dot and text margin.
            gutter=history?118:0;
            if(history){timeline.Background=host.HairlineStrong;Children.Add(timeline);}
            Name="BrowseGrid"; Height=0; dense=host.vm.Db.Get("dense")=="1";
            status=host.SecondaryBtn("重试",Retry);
            status.Name="BrowseMore";status.IsVisible=false;status.ZIndex=5;
            Children.Add(status);
            settle.Tick+=(_,_)=>{settle.Stop();RenderWindow();};
            SizeChanged+=(_,e)=>{if(e.NewSize.Width!=e.PreviousSize.Width)Fit();};
            EffectiveViewportChanged+=(_,_)=>Schedule();
            host.scroll.ScrollChanged+=Scrolled;
            lifetime.Register(()=>{
                host.scroll.ScrollChanged-=Scrolled;
                settle.Stop();
                CancelRequests();
                pages.Clear();cards.Clear();recycled.Clear();
                host.posterStates.Clear();
            });
            AddHandler(KeyDownEvent,MoveFocus,Avalonia.Interactivity.RoutingStrategies.Tunnel);
        }

        void CancelRequests()
        {
            preparing?.Cancel();
            visited.Clear();
            foreach(var source in requests.Values.ToArray())source.Cancel();
            requests.Clear();
        }

        public async Task Reset(string query)
        {
            generation++;
            CancelRequests(); settle.Stop();
            foreach(var card in cards.Values)Children.Remove(card);
            cards.Clear();recycled.Clear();pages.Clear();recent.Clear();failed.Clear();
            host.posterStates.Clear();
            host.pageStyle=host.ReadPosterStyle();
            keyboardTarget=null;
            status.IsVisible=batch.IsVisible=false;
            Total=first=last=0; Height=0;
            path=query;historyEntries=null;
            if(history)ClearTimeline();
            count.Text="正在载入…";
            await Fetch(0);
        }

        public void ChangeDensity()
        {
            dense=!dense;
            host.vm.Db.Put("dense",dense?"1":"0");
            Fit();
        }

        public void Fit()
        {
            if(lifetime.IsCancellationRequested)return;
            double width=Bounds.Width>0?Bounds.Width:Math.Max(200,host.scroll.Viewport.Width-40);
            var oldColumns=columns;
            var top=Top();
            int anchor=StartOf((int)(Math.Max(0,top)/rowHeight));
            double target=history?(dense?203:260):(host.Phone?(dense?104:136):(dense?138:176));
            columns=Math.Max(1,(int)Math.Round((width-gutter+Gap)/target));
            cardWidth=Math.Max(1,Math.Floor((width-gutter+Gap)/columns)-Gap);
            var style=host.pageStyle;
            rowHeight=history?Math.Round(cardWidth*9/16)+(style.Title?34:0)+50:
                Math.Round(cardWidth*1.5)+(style.Title?32:0)+(style.Subtitle?24:0)+18;
            if(history)LayoutTimeline();
            else Height=Math.Ceiling(Total/(double)columns)*rowHeight;
            if(Total>0&&oldColumns!=columns&&top>rowHeight)
                Dispatcher.UIThread.Post(()=>{if(!lifetime.IsCancellationRequested)ScrollTo(anchor);},DispatcherPriority.Loaded);
            foreach(var (index,card) in cards)Position(index,card);
            Schedule();
        }

        double Top()=>-(this.TranslatePoint(default,host.scroll)?.Y??0);
        void ScrollTo(int index)
        {
            var view=host.scroll;
            view.Offset=new(0,Math.Max(0,view.Offset.Y-Top()+RowOf(index)*rowHeight));
        }
        void Position(int index,Control card)
        {
            card.Width=cardWidth;
            int row=RowOf(index);
            SetLeft(card,gutter+(index-StartOf(row))*(cardWidth+Gap));
            SetTop(card,row*rowHeight);
        }
        void Scrolled(object? sender,ScrollChangedEventArgs e)=>Schedule();
        void Schedule()
        {
            if(lifetime.IsCancellationRequested||Total==0||Bounds.Width<=0)return;
            var top=Top();
            var height=host.scroll.Viewport.Height;
            int start=StartOf((int)Math.Floor(top/rowHeight)-1);
            int end=StartOf((int)Math.Ceiling((top+height)/rowHeight)+1);
            if(start!=first||end!=last){
                first=start;last=end;
                failed.RemoveWhere(offset=>offset+PageSize<=first||offset>=last);
                foreach(var (offset,cts) in requests.ToArray())
                    if(offset+PageSize<=first||offset>=last){requests.Remove(offset);cts.Cancel();}
                if(keyboardTarget is int k&&(k<first||k>=last))keyboardTarget=null;
            }
            if(!settle.IsEnabled)settle.Start();
        }

        void RenderWindow()
        {
            if(lifetime.IsCancellationRequested||Total==0)return;
            if(history)ShowDates();
            foreach(var (index,card) in cards.ToArray()){
                if(index>=first&&index<last||card.IsKeyboardFocusWithin)continue;
                bool reusable=recycled.Count<Math.Min(64,Math.Max(8,last-first))&&card.CanRecycle();
                Children.Remove(card);cards.Remove(index);
                if(reusable)recycled.Push(card);
            }
            bool unavailable=false,loading=false;
            for(int offset=first/PageSize*PageSize;offset<last;offset+=PageSize){
                if(!pages.TryGetValue(offset,out var rows)){
                    if(failed.Contains(offset))unavailable=true;
                    else{
                        loading=true;
                        if(!requests.ContainsKey(offset)&&requests.Count<2)_=Fetch(offset);
                    }
                    continue;
                }
                Touch(offset);
                for(int j=Math.Max(first,offset);j<Math.Min(last,offset+rows.Length);j++){
                    if(cards.ContainsKey(j))continue;
                    var item=rows[j-offset];
                    var playedAt=historyEntries?[j].PlayedAt;
                    if(recycled.TryPop(out var card))card.Rebind(item,playedAt);
                    else card=host.Card(item,wide:history,history:history,playedAt:playedAt);
                    card.Margin=default;
                    card.Tag=j;
                    Position(j,card);
                    cards.Add(j,card);Children.Add(card);
                }
            }
            ShowStatus(unavailable,loading&&cards.Count==0);
            if(keyboardTarget is int next&&cards.TryGetValue(next,out var target)){
                keyboardTarget=null;
                Dispatcher.UIThread.Post(()=>{
                    if(lifetime.IsCancellationRequested||!target.IsAttachedToVisualTree())return;
                    target.GetVisualDescendants().OfType<Button>().FirstOrDefault(b=>b.Name=="PosterOpen")?.Focus(NavigationMethod.Directional);
                    Schedule();
                },DispatcherPriority.Loaded);
            }
        }

        void ShowStatus(bool error,bool loading)
        {
            status.IsVisible=error||loading;
            if(!status.IsVisible)return;
            status.Content=error?"加载失败，重试":"正在载入…";
            status.IsEnabled=error;
            SetLeft(status,Math.Max(0,(Bounds.Width-144)/2));
            SetTop(status,Math.Clamp(Top()+80,0,Math.Max(0,Height-50)));
        }
        void Retry()
        {
            failed.Clear();
            if(history||Total==0)_=Reset(path);
            else RenderWindow();
        }
        void Touch(int offset)
        {
            recent.Remove(offset);recent.AddLast(offset);
        }
        void Trim()
        {
            foreach(int offset in recent.ToArray()){
                if(pages.Count<=RetainedPages)break;
                if(offset<last&&offset+PageSize>first)continue;
                recent.Remove(offset);
                foreach(var item in pages[offset])
                    if(host.posterStates.TryGetValue(item.Id,out var state)&&!state.Busy)
                        host.posterStates.Remove(item.Id);
                pages.Remove(offset);
            }
            batch.IsVisible=visited.Count!=0;
        }
        async Task Fetch(int offset)
        {
            int version=generation;
            using var request=CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            requests.Add(offset,request);
            try{
                var rows=new List<Item>(PageSize);
                int total;
                do{
                    int start=offset+rows.Count;
                    if(history&&historyEntries==null){
                        var ids=await host.Api.HistoryEntries(path,request.Token);
                        if(request.IsCancellationRequested||version!=generation)return;
                        historyEntries=ids;
                    }
                    var result=historyEntries!=null
                        ?await host.Api.HistoryPage(historyEntries,start,PageSize-rows.Count,request.Token)
                        :await host.Api.Get<Page>($"{path}&StartIndex={start}&Limit={PageSize-rows.Count}",request.Token);
                    if(request.IsCancellationRequested||version!=generation)return;
                    total=Math.Max(0,result.TotalRecordCount);
                    if(result.Items.Length==0&&start<total)throw new InvalidDataException("空分页");
                    rows.AddRange(result.Items);
                }while(rows.Count<PageSize&&offset+rows.Count<total);
                bool changed=Total!=total;
                Total=total;
                if(offset<Total){
                    pages[offset]=rows.ToArray();
                    Touch(offset);
                    var ids=rows.Where(i=>i.Type is "Episode" or "Movie" or "Video")
                        .Select(i=>Guid.TryParse(i.Id,out var id)?id:Guid.Empty).Where(id=>id!=Guid.Empty).ToArray();
                    if(ids.Length>0)visited[offset]=ids;
                    else visited.Remove(offset);
                }
                Trim();
                if(preparing==null)count.Text=Total==0?"没有找到相关内容":$"{Total} 项";
                if(changed||offset==0)Fit();
                Schedule();
            }
            catch(Exception) when(request.IsCancellationRequested||version!=generation){}
            catch(Exception ex){
                if(ex is HttpRequestException{StatusCode:System.Net.HttpStatusCode.Unauthorized})
                    host.Tell("登录已失效，请重新登录。");
                else if(ex is HttpRequestException{StatusCode:System.Net.HttpStatusCode.Forbidden})
                    host.Tell("当前账户没有访问此媒体库的权限。");
                failed.Add(offset);
                if(Total==0){Height=110;count.Text="加载失败";}
                ShowStatus(true,false);
            }
            finally{
                if(requests.GetValueOrDefault(offset)==request)requests.Remove(offset);
            }
        }

        void MoveFocus(object? sender,KeyEventArgs e)
        {
            if(e.Source is not Button {Name:"PosterOpen"} button||e.KeyModifiers!=KeyModifiers.None)return;
            if(button.GetVisualAncestors().OfType<Control>().FirstOrDefault(c=>c.Parent==this)?.Tag is not int i)return;
            int Vertical(int delta){
                if(!history)return i+delta*columns;
                int row=RowOf(i),target=row+delta;
                if(target<0||target>=rowStarts.Count)return -1;
                return Math.Min(StartOf(target)+i-StartOf(row),StartOf(target+1)-1);
            }
            int next=e.Key switch{
                Key.Left=>i-1, Key.Right=>i+1, Key.Up=>Vertical(-1), Key.Down=>Vertical(1),
                Key.Home=>0, Key.End=>Total-1, _=>-1
            };
            if(next<0||next>=Total)return;
            e.Handled=true;
            keyboardTarget=next;
            var y=RowOf(next)*rowHeight-Top();
            double overlap=y+rowHeight+(host.AndroidLayout?88:0)-host.scroll.Viewport.Height;
            if(next==0)host.scroll.Offset=default;
            else if(y<0)ScrollTo(next);
            else if(overlap>0)host.scroll.Offset=new(0,host.scroll.Offset.Y+overlap);
            Schedule();
        }
    }
}
