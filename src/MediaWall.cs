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
        readonly Dictionary<int,Control> cards = new();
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
        string[]? historyIds;
        public MediaWall(MainWindow window,TextBlock label,Button downloads,bool history=false)
        {
            this.history=history;host=window; lifetime=host.page.Token; count=label; batch=downloads;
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
                pages.Clear();cards.Clear();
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
            cards.Clear();pages.Clear();recent.Clear();failed.Clear();
            host.posterStates.Clear();
            host.pageStyle=host.ReadPosterStyle();
            keyboardTarget=null;
            status.IsVisible=batch.IsVisible=false;
            Total=first=last=0; Height=0;
            path=query;historyIds=null;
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
            int anchor=(int)(Math.Max(0,top)/rowHeight)*columns;
            columns=Math.Max(1,(int)Math.Round((width+Gap)/(host.Phone?(dense?104:136):(dense?138:176))));
            cardWidth=Math.Max(1,Math.Floor((width+Gap)/columns)-Gap);
            var style=host.pageStyle;
            rowHeight=Math.Round(cardWidth*1.5)+(style.Title?32:0)+(style.Subtitle?24:0)+18;
            Height=Math.Ceiling(Total/(double)columns)*rowHeight;
            if(Total>0&&oldColumns!=columns&&top>rowHeight)
                Dispatcher.UIThread.Post(()=>{if(!lifetime.IsCancellationRequested)ScrollTo(anchor);},DispatcherPriority.Loaded);
            foreach(var (index,card) in cards)Position(index,card);
            Schedule();
        }

        double Top()=>-(this.TranslatePoint(default,host.scroll)?.Y??0);
        void ScrollTo(int index)
        {
            var view=host.scroll;
            view.Offset=new(0,Math.Max(0,view.Offset.Y-Top()+index/columns*rowHeight));
        }
        void Position(int index,Control card)
        {
            card.Width=cardWidth;
            SetLeft(card,index%columns*(cardWidth+Gap));
            SetTop(card,index/columns*rowHeight);
        }
        void Scrolled(object? sender,ScrollChangedEventArgs e)=>Schedule();
        void Schedule()
        {
            if(lifetime.IsCancellationRequested||Total==0||Bounds.Width<=0)return;
            var top=Top();
            var height=host.scroll.Viewport.Height;
            int start=Math.Clamp(((int)Math.Floor(top/rowHeight)-1)*columns,0,Total);
            int end=Math.Clamp(((int)Math.Ceiling((top+height)/rowHeight)+1)*columns,start,Total);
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
            foreach(var (index,card) in cards.ToArray()){
                if(index>=first&&index<last||card.IsKeyboardFocusWithin)continue;
                Children.Remove(card);cards.Remove(index);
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
                    var card=host.Card(rows[j-offset],history:history);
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
                    if(history&&historyIds==null){
                        var ids=await host.Api.HistoryIds(path,request.Token);
                        if(request.IsCancellationRequested||version!=generation)return;
                        historyIds=ids;
                    }
                    var result=historyIds!=null
                        ?await host.Api.HistoryPage(historyIds,start,PageSize-rows.Count,request.Token)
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
            int next=e.Key switch{
                Key.Left=>i-1, Key.Right=>i+1, Key.Up=>i-columns, Key.Down=>i+columns,
                Key.Home=>0, Key.End=>Total-1, _=>-1
            };
            if(next<0||next>=Total)return;
            e.Handled=true;
            keyboardTarget=next;
            var y=next/columns*rowHeight-Top();
            double overlap=y+rowHeight+(host.AndroidLayout?88:0)-host.scroll.Viewport.Height;
            if(next==0)host.scroll.Offset=default;
            else if(y<0)ScrollTo(next);
            else if(overlap>0)host.scroll.Offset=new(0,host.scroll.Offset.Y+overlap);
            Schedule();
        }
    }
}
