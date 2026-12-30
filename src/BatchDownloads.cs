using Avalonia.Automation;
using Avalonia.Platform.Storage;

namespace Luma;

partial class MainWindow
{
    static WrapPanel DownloadToolbar(params Button[] buttons)
    {
        var row=new WrapPanel();
        foreach(var b in buttons){
            b.FontSize=13;b.Padding=new(13,7);b.Margin=new(0,0,7,6);
            row.Children.Add(b);
        }
        return row;
    }

    // Keep the active queue and account stable while moving files or committing a batch.
    // The underlying page can be rebuilt by responsive layout; the modal belongs to frame.
    bool downloadOperationActive;
    async Task DownloadOperation(string title,Func<Action<string>,Task> run)
    {
        if(downloadOperationActive)return;
        downloadOperationActive=true;
        var previous=preferenceBack;
        preferenceBack=()=>{};
        var status=T("正在准备…",14,Dim,false,4);
        var progress=new ProgressBar{IsIndeterminate=true,Height=4,Foreground=Accent,Background=HairlineStrong};
        var box=SurfaceCard(Stack(14,T(title,17,Ink,true),progress,status),14,new(22));
        box.MaxWidth=420;box.Margin=new(18);box.VerticalAlignment=VerticalAlignment.Center;
        var overlay=new Grid{Background=B("#A8000000"),Focusable=true,Children={box}};
        overlay.KeyDown+=(_,e)=>e.Handled=true;
        var old=frame.Children.ToArray();
        var prior=old.Select(c=>c.IsEnabled).ToArray();
        foreach(var c in old)c.IsEnabled=false;
        frame.Children.Add(overlay);EnterView(box);overlay.Focus();
        void HoldOpen(object? sender,WindowClosingEventArgs e){e.Cancel=true;}
        Closing+=HoldOpen;
        try{
            await run(s=>status.Text=s);
        }finally{
            Closing-=HoldOpen;
            frame.Children.Remove(overlay);
            for(var n=0;n<old.Length;n++)old[n].IsEnabled=prior[n];
            preferenceBack=previous;
            downloadOperationActive=false;
        }
    }

    Control DownloadLocation()
    {
        var token=page.Token;
        var currentFolder=DownloadFolder;
        var path=T(currentFolder,13,Dim,false,3);
        path.Name="DownloadFolderPath";
        ToolTip.SetTip(path,currentFolder);
        async Task Migrate(string? destination)
        {
            if(token.IsCancellationRequested||downloadOperationActive)return;
            string message;
            try{
                await DownloadOperation("正在迁移下载目录",async update=>{
                    update("正在暂停当前账户的下载任务并移动离线文件。请保持磁盘连接。");
                    await ChangeDownloadFolder(destination);
                });
                message="已更改下载目录，已暂停的任务可手动继续。";
            }catch(Exception e){
                message=e.GetType()==typeof(Exception)?e.Message:
                    "无法迁移下载目录，请检查原磁盘连接、目标权限、剩余空间及目录冲突。";
            }
            if(current==DownloadPage)Go(DownloadPage,false);
            Tell(message);
        }
        void Confirm(string? destination)
        {
            if(token.IsCancellationRequested)return;
            string target=destination??Path.Combine(Store.Dir,"offline");
            if(string.Equals(Path.TrimEndingDirectorySeparator(target),Path.TrimEndingDirectorySeparator(currentFolder),StringComparison.OrdinalIgnoreCase)){
                Tell("当前已在使用此目录。");return;
            }
            var content=Stack(10,T("目标目录",13,Dim),T(target,14,Ink,true,4),
                T("仅迁移当前账户的离线文件和任务。将自动暂停下载，完成后请手动继续。",14,Dim,false,5),
                T("账户数据保存在独立子目录中。如该子目录已有文件，将停止迁移，避免覆盖。原磁盘断开时请先恢复连接。",13,Dim,false,6));
            PrefDialog("更改下载目录",content,"迁移",()=>_=Safe(()=>Migrate(destination)));
        }
        var choose=SecondaryBtn("选择目录",()=>_=Safe(async()=>{
            var folder=(await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions{
                Title="选择下载文件夹",AllowMultiple=false
            })).FirstOrDefault();
            if(folder==null||token.IsCancellationRequested)return;
            using(folder){
                if(folder.TryGetLocalPath() is not string destination){Tell("请选择可访问的本地文件夹。");return;}
                Confirm(destination);
            }
        }));
        choose.Name="ChooseDownloadFolder";
        var restore=GhostBtn("恢复默认",()=>Confirm(null));
        restore.Name="ResetDownloadFolder";
        restore.IsEnabled=!string.Equals(Path.TrimEndingDirectorySeparator(currentFolder),Path.Combine(Store.Dir,"offline"),StringComparison.OrdinalIgnoreCase);
        var buttons=DownloadToolbar(choose,restore);
        var label=Stack(5,T("下载目录",15,Ink,true),path);
        label.Margin=new(0,0,12,0);
        return SurfaceCard(Phone?Stack(10,label,buttons):Pair(label,buttons),12,new(17,13));
    }

    void OpenSeriesDownloads(Item series)
    {
        if(!CheckDownloadAccess())return;
        var token=page.Token;
        _=Safe(async()=>{
            var episodes=await Episodes(series);
            if(!token.IsCancellationRequested)PickDownloads(series.Name,episodes,true);
        });
    }

    void PickDownloads(string title,IEnumerable<Item> candidates,bool series,int? season=null)
    {
        if(!CheckDownloadAccess())return;
        var items=candidates.Where(i=>i.Type is "Movie" or "Episode" or "Video")
            .DistinctBy(i=>i.Id,StringComparer.OrdinalIgnoreCase).ToArray();
        if(items.Length==0){Tell(series?"没有可下载的剧集。":"请在剧集详情页选择要下载的季或单集。");return;}
        var selected=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Go(()=>DownloadSelection(title,items,series,season,selected));
    }

    void ManageDownloads()
    {
        var queue=vm.Downloads.Snapshot();
        if(queue.Length==0){Tell("当前没有下载任务。");return;}
        var selected=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Go(()=>DownloadSelection("批量管理",queue.Select(x=>x.Item).Reverse().ToArray(),false,null,selected,true));
    }

    async Task ApplyDownloadSelection(Item[] items,string operation,DownloadQueue queue)
    {
        if(items.Length==0||downloadOperationActive)return;
        if(operation is not ("暂停" or "删除")&&!CheckDownloadAccess())return;
        int applied=0,skipped=0,failed=0;
        await DownloadOperation(operation,async update=>{
            for(int i=0;i<items.Length;i++){
                var item=items[i];
                if(i%8==0||i==items.Length-1){
                    update($"处理第 {i+1} / {items.Length} 项\n{item.Title}");
                    await Dispatcher.UIThread.InvokeAsync(()=>{},DispatcherPriority.Background);
                }
                try{
                    var state=queue.Find(item.Id)?.State;
                    if(operation=="加入下载"){
                        if(state!=null||!await Task.Run(()=>queue.Enqueue(item))){skipped++;continue;}
                    }else if(operation=="删除"){
                        if(state==null){skipped++;continue;}
                        await queue.RemoveAsync(item.Id);
                    }else if(operation=="暂停"){
                        if(state is not (DownloadState.Queued or DownloadState.Downloading)){skipped++;continue;}
                        queue.Pause(item.Id);
                    }else{
                        if(state is not (DownloadState.Paused or DownloadState.Failed)){skipped++;continue;}
                        queue.Resume(item.Id);
                    }
                    applied++;
                }catch(Exception){failed++;}
            }
        });
        // The previous view was the poster wall, series details or download manager.
        if(operation=="加入下载")Go(DownloadPage,false);
        else Back();
        string result=$"{operation} {applied} 项";
        if(skipped>0)result+=$"  ·  跳过 {skipped} 项";
        if(failed>0)result+=$"  ·  失败 {failed} 项，请检查存储权限或空间";
        Tell(result);
    }

    Task DownloadSelection(string title,Item[] items,bool series,int? initialSeason,HashSet<string> selected,bool manage=false)
    {
        FullPage(true);
        var token=page.Token;
        var queue=vm.Downloads;
        var seasons=items.Select(i=>i.ParentIndexNumber).Distinct().Order().ToArray();
        var seasonPicker=new ComboBox{
            Name="DownloadSeasonPicker",MinWidth=124,IsVisible=series,
            ItemsSource=seasons.Select(n=>n switch{0=>"特别篇",null=>"未分季",_=>$"第 {n} 季"}).ToArray(),
            SelectedIndex=Math.Max(0,Array.IndexOf(seasons,initialSeason))
        };
        var count=T("",14,PrefPrimary,true);count.Name="DownloadSelectionCount";
        var summary=T(!DownloadAllowed?DownloadBlockReason:manage?"选择任务后批量暂停、继续、重试或删除。":
            series?"切换季时保留选择。已有下载任务将自动跳过。":
            "选择当前列表已加载的电影或单集。整部剧集可在详情页选集下载。",13,Dim,false,4);
        var list=Stack(6);
        var rows=new ScrollViewer{Content=list,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        var actions=new List<Button>();
        var checks=new Dictionary<string,CheckBox>();
        Item[] visible=[];
        bool changing=false;
        bool Available(Item i)=>manage?queue.Find(i.Id)!=null:queue.Find(i.Id)==null;
        void Count(){
            count.Text=$"已选 {selected.Count} / {items.Length} 项";
            foreach(var button in actions)button.IsEnabled=selected.Count>0&&
                (DownloadAllowed||button.Name is "BatchPause" or "BatchDelete");
        }
        void SelectItems(IEnumerable<Item> targets,bool clear=false){
            changing=true;
            if(clear)selected.Clear();
            else foreach(var i in targets.Where(Available))selected.Add(i.Id);
            foreach(var check in checks)check.Value.IsChecked=selected.Contains(check.Key);
            changing=false;Count();
        }
        static string Status(DownloadState? state)=>state switch{
            DownloadState.Downloading=>"下载中",DownloadState.Queued=>"排队中",DownloadState.Completed=>"已下载",
            DownloadState.Paused=>"已暂停",DownloadState.Failed=>"下载失败",_=>""
        };
        const int pageSize=60;
        int pageIndex=0;
        var next=SecondaryBtn("下一页",()=>{});
        var previous=SecondaryBtn("上一页",()=>{});
        var pageNumber=T("",13,Dim);
        var pager=Row(10,previous,pageNumber,next);
        pager.HorizontalAlignment=HorizontalAlignment.Center;
        next.Click+=(_,_)=>{pageIndex++;Render();};
        previous.Click+=(_,_)=>{pageIndex--;Render();};
        void Render(){
            list.Children.Clear();checks.Clear();
            visible=series?items.Where(i=>i.ParentIndexNumber==seasons[seasonPicker.SelectedIndex]).ToArray():items;
            int pages=Math.Max(1,(visible.Length+pageSize-1)/pageSize);
            pageIndex=Math.Clamp(pageIndex,0,pages-1);
            previous.IsEnabled=pageIndex>0;
            next.IsEnabled=pageIndex+1<pages;
            pageNumber.Text=$"{pageIndex+1} / {pages}";
            pager.IsVisible=pages>1;
            rows.Offset=default;
            foreach(var item in visible.Skip(pageIndex*pageSize).Take(pageSize)){
                var entry=queue.Find(item.Id);
                var check=new CheckBox{
                    Name="DownloadSelectionItem",IsChecked=selected.Contains(item.Id),IsEnabled=Available(item),
                    VerticalAlignment=VerticalAlignment.Center,Margin=new(4,0,10,0),
                    Width=18,Height=18,MinWidth=18,MinHeight=18,Padding=default
                };
                check.Template=new Avalonia.Controls.Templates.FuncControlTemplate<CheckBox>((ctrl,_)=>{
                    var mark=new Avalonia.Controls.Shapes.Path{
                        Data=Geometry.Parse("M 1.4,5.4 L 4.4,8.4 L 10.6,2.0 L 9.3,0.7 L 4.4,5.8 L 2.7,4.1 Z"),
                        Fill=AccentInk,
                        Stretch=Stretch.Uniform,Width=11,Height=9,
                        HorizontalAlignment=HorizontalAlignment.Center,
                        VerticalAlignment=VerticalAlignment.Center,
                        IsHitTestVisible=false
                    };
                    var box=new Border{
                        Width=18,Height=18,CornerRadius=new(5),BorderThickness=new(1),
                        VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center,
                        Child=mark
                    };
                    void Paint(){
                        bool on=ctrl.IsChecked==true;
                        box.Background=on?Accent:InputBg;
                        box.BorderBrush=on?Accent:HairlineStrong;
                        box.Opacity=ctrl.IsEnabled?1:0.42;
                        mark.Opacity=on?1:0;
                    }
                    ctrl.PropertyChanged+=(_,e)=>{
                        if(e.Property==ToggleButton.IsCheckedProperty||e.Property==InputElement.IsEnabledProperty)Paint();
                    };
                    Paint();
                    return box;
                });
                var label=series?(item.IndexNumber is int ep?$"第 {ep} 集   ":"")+item.Name:item.Title;
                AutomationProperties.SetName(check,label);
                var extra=entry!=null?Status(entry.State)+(entry.Bytes>0?"  ·  "+ArtSize(entry.Bytes):""):
                    string.Join("  ·  ",new[]{item.UserData?.Played==true?"已看":null,
                        item.RunTimeTicks>0?$"{Math.Ceiling(item.RunTimeTicks.Value/(double)TimeSpan.TicksPerMinute)} 分钟":null}
                        .Where(s=>s!=null));
                var caption=Stack(3,T(label,14.5,Ink,true,2));
                if(!string.IsNullOrEmpty(extra))caption.Children.Add(T(extra,12.5,Dim));
                caption.Margin=new(2,6,4,6);
                caption.VerticalAlignment=VerticalAlignment.Center;
                var rowHit=Flat(Pair(check,caption,"Auto,*"),()=>{
                    if(check.IsEnabled)check.IsChecked=check.IsChecked!=true;
                },label);
                rowHit.HorizontalAlignment=HorizontalAlignment.Stretch;
                check.IsCheckedChanged+=(_,_)=>{
                    if(changing)return;
                    if(check.IsChecked==true)selected.Add(item.Id);else selected.Remove(item.Id);
                    Count();
                };
                checks[item.Id]=check;
                list.Children.Add(SurfaceCard(rowHit,9,new(10,3)));
            }
            Count();
        }
        void Apply(string operation){
            if(token.IsCancellationRequested||downloadOperationActive)return;
            var batch=items.Where(i=>selected.Contains(i.Id)).ToArray();
            if(batch.Length==0)return;
            void Run(){if(!token.IsCancellationRequested)_=Safe(()=>ApplyDownloadSelection(batch,operation,queue));}
            if(operation=="删除")
                PrefDialog($"删除 {batch.Length} 项下载",T("将移除选中的离线文件、未完成任务和本机播放进度。服务器原文件不受影响。",14,Dim,false,5),"删除",Run);
            else Run();
        }
        foreach(string text in manage?new[]{"暂停","继续 / 重试","删除"}:new[]{"加入下载"}){
            var action=text=="加入下载"?PrimaryBtn(text,()=>Apply(text)):SecondaryBtn(text,()=>Apply(text));
            action.Name=text switch{"暂停"=>"BatchPause","继续 / 重试"=>"BatchResume","删除"=>"BatchDelete",_=>"CommitDownloads"};
            if(text=="删除")action.Foreground=StatusDanger;
            actions.Add(action);
        }
        var selectAll=SecondaryBtn(series?"全剧":"全选",()=>SelectItems(items));
        selectAll.Name="DownloadSelectAll";
        var selectSeason=SecondaryBtn("本季全选",()=>SelectItems(visible));
        selectSeason.Name="DownloadSelectSeason";selectSeason.IsVisible=series;
        var unseen=GhostBtn(manage?"仅失败":"仅未看",()=>{
            SelectItems([],true);
            SelectItems(manage?items.Where(i=>queue.Find(i.Id)?.State==DownloadState.Failed):items.Where(i=>i.UserData?.Played!=true));
        });
        unseen.Name="DownloadSelectUnseen";
        var clear=GhostBtn("清除选择",()=>SelectItems([],true));clear.Name="DownloadSelectNone";
        seasonPicker.SelectionChanged+=(_,_)=>{if(seasonPicker.SelectedIndex>=0){pageIndex=0;Render();}};
        var tools=DownloadToolbar(selectSeason,selectAll,unseen,clear);
        var buttons=DownloadToolbar(actions.ToArray());
        Control actionBar=Phone?Stack(6,tools,buttons):Pair(tools,buttons);
        var top=Stack(10,Header(manage?title:"选择下载  ·  "+title),summary,
            Pair(count,seasonPicker),actionBar);
        Render();

        // Keep the commit button reachable even in long seasons.
        double vMargin=Phone?54:42;
        var layout=new Grid{RowDefinitions=new("Auto,*,Auto"),MaxWidth=900,Margin=new(20,Phone?38:26,20,16)};
        var header=new ScrollViewer{Content=top,MaxHeight=Math.Max(180,Bounds.Height*.58)};
        Grid.SetRow(rows,1);Grid.SetRow(pager,2);layout.Children.Add(header);layout.Children.Add(rows);layout.Children.Add(pager);
        layout.Height=Math.Max(300,scroll.Viewport.Height-vMargin);
        void Fit(object? sender,SizeChangedEventArgs args){
            layout.Height=Math.Max(300,scroll.Bounds.Height-vMargin);
            header.MaxHeight=Math.Max(180,args.NewSize.Height*.58);
        }
        layout.AttachedToVisualTree+=(_,_)=>{scroll.SizeChanged+=Fit;layout.Height=Math.Max(300,scroll.Bounds.Height-vMargin);};
        layout.DetachedFromVisualTree+=(_,_)=>scroll.SizeChanged-=Fit;
        scroll.Content=layout;
        return Task.CompletedTask;
    }
}
