namespace Luma;

partial class MainWindow
{
    Action AddDandanPicker(StackPanel host,Canvas layer,Func<Item> current,string account,Action<string> feedback)
    {
        Button ActionButton(string name,string text,Action? run=null,bool result=false){
            var b=new MotionButton(this){
                Name=name,Content=result?T(text,12.5,B("#F4F5F7"),false,2):text,FontSize=12,
                Background=B("#1AFFFFFF"),Foreground=B("#E5E7EB"),BorderBrush=B("#20FFFFFF"),
                BorderThickness=new(1),CornerRadius=new(7),Padding=new(9,5),
                HorizontalAlignment=result?HorizontalAlignment.Stretch:HorizontalAlignment.Left,
                HorizontalContentAlignment=HorizontalAlignment.Left,Cursor=new Cursor(StandardCursorType.Hand)
            };
            b.Classes.Add("luma-btn");
            if(result)ToolTip.SetTip(b,text);
            if(run!=null)b.Click+=(_,_)=>run();
            return b;
        }
        var options=Stack(6);
        var open=ActionButton("DandanOpen","搜索弹幕");
        var status=T("",12,B("#C6CBD5"),false,3);
        status.Name="DandanStatus";
        options.IsVisible=false;
        bool pickerOpen=false;
        if(host.Children.Count>0&&host.Children[^1] is StackPanel buttonRow&&buttonRow.Orientation==Orientation.Horizontal)
            buttonRow.Children.Add(open);
        else
            host.Children.Add(open);
        host.Children.Add(options);
        CancellationTokenSource? pending=null;
        open.Click+=(_,_)=>Toggle();
        void Cancel(){
            // Only this picker's request owns its linked load. A newer local file
            // or server selection must survive dismissing the search panel.
            var previous=pending;
            pending=null;
            previous?.Cancel();
        }
        void Reset(){
            Cancel();
            pickerOpen=false;
            AnimateReveal(options,false,-4);
            open.Content="搜索弹幕";
        }
        void Toggle(){
            if(pickerOpen){Reset();return;}
            pickerOpen=true;
            open.Content="收起搜索";
            options.Children.Clear();
            status.Text="";
            status.IsVisible=true;
            options.Children.Add(status);
            AnimateReveal(options,true,-4);
            try{Build(GetDandan(account));}
            catch(Exception){status.Text="无法读取来源，请检查设置 → 播放 → 弹幕来源与匹配";}
        }
        void Build(DandanConfig config){
            const int pageSize=8;
            var endpoints=config.Sources.Where(s=>s.Enabled&&!string.IsNullOrWhiteSpace(s.Root)).ToArray();
            if(endpoints.Length==0){
                status.Text="请先到设置 → 播放 → 弹幕来源与匹配，添加并启用弹幕来源。";
                return;
            }
            var item=current();
            string Label(DandanEndpoint source)=>string.IsNullOrWhiteSpace(source.Name)
                ?(Uri.TryCreate(source.Root,UriKind.Absolute,out var uri)?uri.Host:"弹幕来源"):source.Name;
            var selector=new ComboBox{
                Name="DandanSource",ItemsSource=endpoints.Select(Label).ToArray(),SelectedIndex=0,
                HorizontalAlignment=HorizontalAlignment.Stretch,FontSize=12.5,CornerRadius=new(7),Padding=new(9,5)
            };
            var query=new TextBox{
                Name="DandanQuery",Watermark="输入作品名称",Text=DandanStore.Query(item),
                MaxLength=256,CornerRadius=new(7),FontSize=12.5,Padding=new(9,5),Margin=new(0,0,6,0)
            };
            var results=Stack(4);
            var saved=Stack(4);
            var find=ActionButton("DandanSearch","搜索");
            var back=ActionButton("DandanBack","返回作品");
            back.IsVisible=false;
            options.Children.Clear();
            options.Children.Add(Pair(T("弹幕来源",12.5,B("#E5E7EB")),selector,"76,*"));
            options.Children.Add(Pair(query,find));
            options.Children.Add(saved);
            options.Children.Add(status);
            options.Children.Add(results);

            DandanAnime[] works=[];
            DandanEndpoint source=endpoints[0];
            int workPage=0;
            find.Click+=(_,_)=>Search();
            back.Click+=(_,_)=>{Cancel();ShowWorks();};
            void Notice(string text){status.Text=text;status.IsVisible=text.Length!=0;}
            DandanClient Client()=>new(source.Root,source.AppId,source.Secret);
            async Task Run(string progress,Func<CancellationToken,Task> job){
                Cancel();
                using var request=new CancellationTokenSource();
                pending=request;
                Notice(progress);
                try{await job(request.Token);}
                catch(Exception ex) when(!request.IsCancellationRequested){
                    if(current().Id==item.Id)Notice(DanmakuError(ex));
                }
                catch(Exception) when(request.IsCancellationRequested){}
                finally{if(pending==request)pending=null;}
            }
            bool Live(CancellationToken ct)=>!ct.IsCancellationRequested&&current().Id==item.Id;
            void ShowMatch(DandanMatch match,bool remembered){
                saved.Children.Clear();
                saved.Children.Add(T($"{(remembered?"已记住":"本次选择")} · {match.AnimeTitle} · {match.EpisodeTitle}",12,B("#D8DCE5"),false,2));
                var buttons=Row(6,ActionButton("DandanRefresh","刷新弹幕",()=>Load(match,true)));
                if(remembered)buttons.Children.Add(ActionButton("DandanForget","忘记匹配",()=>{
                    _=Run("正在清除匹配…",async ct=>{
                        await DandanStore.Remember(account,source.Root,item.Id,null);
                        if(!Live(ct))return;
                        saved.Children.Clear();
                        Notice("已忘记本片在该来源的匹配");
                    });
                }));
                if(back.Parent is Panel prev)prev.Children.Remove(back);
                buttons.Children.Add(back);
                saved.Children.Add(buttons);
            }
            void SelectSource(){
                if(selector.SelectedIndex<0)return;
                Cancel();
                source=endpoints[selector.SelectedIndex];
                works=[];workPage=0;
                saved.Children.Clear();results.Children.Clear();back.IsVisible=false;
                Notice("");
                if(config.Remember)_=Run("",async ct=>{
                    var match=await DandanStore.Find(account,source.Root,item.Id);
                    if(Live(ct)&&match!=null)ShowMatch(match,true);
                });
            }
            void Load(DandanMatch match,bool refresh){
                _=Run(refresh?"正在刷新弹幕…":"正在加载弹幕…",async ct=>{
                    var selected=source;
                    var title=$"{Label(selected)} · {match.AnimeTitle} · {match.EpisodeTitle}";
                    int count=await LoadExternalDanmaku(layer,token=>DandanResolver.Fetch(account,selected,match,config.Related,refresh,token),title,cancellation:ct);
                    if(!Live(ct))return;
                    if(count==0){Notice("");return;}
                    feedback($"已加载 {count:N0} 条弹幕");
                    ShowMatch(match,false);
                    Notice("");
                    if(!config.Remember)return;
                    try{await DandanStore.Remember(account,selected.Root,item.Id,match);}
                    catch(Exception){if(Live(ct))Notice("弹幕已加载，保存匹配失败");return;}
                    if(Live(ct))ShowMatch(match,true);
                });
            }
            void Page(int total,int number,Func<int,Button> row,Action<int> jump){
                results.Children.Clear();
                int start=number*pageSize;
                if(total>pageSize){
                    var prev=ActionButton("DandanPrev","上一页",()=>jump(number-1));
                    var next=ActionButton("DandanNext","下一页",()=>jump(number+1));
                    prev.IsEnabled=number>0;
                    next.IsEnabled=start+pageSize<total;
                    results.Children.Add(Row(8,prev,T($"{number+1} / {(total+pageSize-1)/pageSize}",12,Brushes.White),next));
                }
                for(int i=start;i<Math.Min(total,start+pageSize);i++)results.Children.Add(row(i));
            }
            void ShowWorks(){
                back.IsVisible=false;
                Notice(works.Length==0?"未找到作品，请调整片名或切换来源":$"找到 {works.Length} 部作品 · 请选择作品");
                Page(works.Length,workPage,i=>{
                    var work=works[i];
                    var meta=string.Join(" · ",new[]{work.Type,work.Year?.ToString()}.Where(s=>!string.IsNullOrWhiteSpace(s)));
                    return ActionButton($"DandanAnime_{work.Id}",meta.Length>0?$"{work.Title} · {meta}":work.Title,()=>Episodes(work),true);
                },page=>{workPage=page;ShowWorks();});
            }
            void Episodes(DandanAnime work){
                if(back.Parent is Panel prev&&prev!=options)prev.Children.Remove(back);
                if(back.Parent==null)options.Children.Insert(options.Children.IndexOf(status),back);
                results.Children.Clear();back.IsVisible=true;
                _=Run("正在获取剧集…",async ct=>{
                    var episodes=await Client().Episodes(work.Id,ct);
                    if(!Live(ct))return;
                    Notice(episodes.Length==0?"该作品暂无剧集":$"{work.Title} · 共 {episodes.Length} 集");
                    void Show(int page)=>Page(episodes.Length,page,i=>{
                        var ep=episodes[i];
                        var caption=ep.Number.Length==0||ep.Number==ep.Title?ep.Title:$"{ep.Number} · {ep.Title}";
                        return ActionButton($"DandanEpisode_{ep.Id}",caption,
                            ()=>Load(new(work.Id,work.Title,ep.Id,caption),false),true);
                    },Show);
                    var recommended=DandanStore.ChooseEpisode(item,episodes);
                    Show(recommended==null?0:Array.IndexOf(episodes,recommended)/pageSize);
                });
            }
            void Search(){
                results.Children.Clear();back.IsVisible=false;workPage=0;
                _=Run("正在搜索作品…",async ct=>{
                    var list=await Client().Search(query.Text??"",ct);
                    if(!Live(ct))return;
                    works=list;ShowWorks();
                });
            }
            query.KeyDown+=(_,e)=>{if(e.Key==Key.Enter){e.Handled=true;Search();}};
            selector.SelectionChanged+=(_,_)=>SelectSource();
            SelectSource();
        }
        return Reset;
    }
}
