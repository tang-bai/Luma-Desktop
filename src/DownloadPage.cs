using Avalonia.Automation;

namespace Luma;

partial class MainWindow
{
    bool offlineView;
    void OpenOffline(Account account)
    {
        // Cancelling the connection page also prevents a late login taking over this view.
        Shell();
        vm.Select(account);
        offlineView=true;
        vm.UseOfflineDownloads();
        Go(DownloadPage,false);
    }
    void QueueDownload(Item item)
    {
        if(!CheckDownloadAccess())return;
        _=Safe(()=>{
            if(!vm.Downloads.Enqueue(item))Go(DownloadPage);
            else Tell($"已加入下载队列  ·  {item.Title}");
            return Task.CompletedTask;
        });
    }
    async Task PlayDownload(string id,bool restart=false)
    {
        var library=vm.Downloads;
        var path=library.LocalPath(id);
        if(path==null||library.Find(id)?.Item is not Item item)throw new Exception("文件不可用，请重试下载。");
        if(restart)item=item with{UserData=new State()};
        await Play(item,file:path);
    }
    async Task DownloadPage()
    {
        var ct=page.Token;
        await vm.PendingPolicy;
        if(ct.IsCancellationRequested)return;
        FullPage(true);
        var header=Header("离线下载",SymbolBtn("cache","管理图片缓存",()=>Go(CachePage),18,Dim));
        header.Margin=new(header.Margin.Left,header.Margin.Top,header.Margin.Right,8);

        DownloadQueue library;
        try{library=vm.Downloads;}
        catch(Exception error){
            var errCard=SurfaceCard(Stack(12,
                Row(8,Glyph("info",18,StatusDanger),T("无法打开离线下载",16,Ink,true)),
                T(error.Message,14,Dim,false,4),
                SecondaryBtn("重试",()=>Go(DownloadPage,false))),12,new(20));
            var errBody=Stack(14,header,errCard,DownloadLocation(),
                T("下载磁盘已断开时，请先恢复连接并重试。",13,Dim,false,2));errBody.MaxWidth=900;
            ShowPage(errBody);
            return;
        }

        var total=T("0 / 0 已完成",24,Ink,true);
        var disk=T("",13,Dim,false,2);
        var overallBar=new ProgressBar{
            Minimum=0,Maximum=100,Height=4,MinWidth=0,
            CornerRadius=new(2),
            Foreground=Accent,
            Background=HairlineStrong,
            IsVisible=false
        };
        var pauseAll=SecondaryBtn("全部暂停",()=>{foreach(var e in library.Snapshot())library.Pause(e.Item.Id);});
        var resumeAll=SecondaryBtn("全部继续",()=>{
            if(!CheckDownloadAccess())return;
            foreach(var e in library.Snapshot().Where(x=>x.State==DownloadState.Paused))library.Resume(e.Item.Id);
        });
        resumeAll.Name="ResumeAllDownloads";
        foreach(var b in new[]{pauseAll,resumeAll}){b.FontSize=13;b.Padding=new(14,7);}

        var hostBadge=PillTag($"{Api.Account.Name}  ·  {new Uri(Api.Account.Root).Authority}",
            PrefPrimary,PrefTint(.14),Luma.Theme.WithAlpha(AccentColor,65),12);
        hostBadge.HorizontalAlignment=HorizontalAlignment.Left;
        var retryFailed=SecondaryBtn("重试失败项",()=>{
            if(!CheckDownloadAccess())return;
            foreach(var e in library.Snapshot().Where(x=>x.State==DownloadState.Failed))library.Resume(e.Item.Id);
        });
        retryFailed.Name="RetryFailedDownloads";
        var manage=SecondaryBtn("批量管理",ManageDownloads);
        manage.Name="ManageDownloads";
        async Task SyncNow(string? id=null,bool local=false){
            if(offlineView||ct.IsCancellationRequested)return;
            await library.SyncProgress(id,local);
            if(!ct.IsCancellationRequested)Tell(library.Unsent==0?"离线进度已同步":$"仍有 {library.Unsent} 项待同步，请检查网络或处理进度冲突");
        }
        var synchronize=SecondaryBtn("同步进度",()=>_=Safe(()=>SyncNow()));
        synchronize.Name="SyncDownloads";
        synchronize.IsVisible=!offlineView;
        var tools=DownloadToolbar(pauseAll,resumeAll,retryFailed,manage,synchronize);
        var summary=SurfaceCard(Stack(12,hostBadge,DownloadPermissionStatus(),total,overallBar,disk,tools),12,new(18));

        var list=Stack(10);
        var tip=T("可从媒体库批量下载电影，或在剧集详情页选择季和单集。登录后自动同步离线进度。若出现冲突，请在影片的更多菜单中选择。",13,InkMuted,false,3);
        tip.Margin=new(4,0,0,0);
        tip.IsVisible=DownloadAllowed;
        var pageBody=Stack(14,header,summary,DownloadLocation(),tip,list);pageBody.MaxWidth=900;
        ShowPage(pageBody);

        DownloadEntry[]? last=null;
        long lastAttachments=-1;
        var widgets=new Dictionary<string,Action<DownloadEntry>>();
        Control CardFor(DownloadEntry e)
        {
            var id=e.Item.Id;
            var label=T("",13,Dim,false,3);
            var name=T(e.Item.Title,16,Ink,true,2);
            var progress=new ProgressBar{
                Height=4,MinWidth=0,Maximum=100,
                CornerRadius=new(2),
                Foreground=Accent,
                Background=HairlineStrong
            };
            var statusChip=new Border{
                CornerRadius=new(6),
                BorderThickness=new(1),
                Padding=new(8,3),
                VerticalAlignment=VerticalAlignment.Center
            };
            var statusText=T("",12,Ink,true);
            statusChip.Child=statusText;

            var action=PrimaryBtn("",()=>_=Safe(async()=>{
                switch(library.Find(id)?.State){
                    case DownloadState.Completed:await PlayDownload(id);break;
                    case DownloadState.Downloading:case DownloadState.Queued:library.Pause(id);break;
                    default:if(CheckDownloadAccess())library.Resume(id);break;
                }
            }));
            action.Name="DownloadAction";
            action.FontSize=13;
            action.Padding=new(16,7);
            action.MinWidth=76;

            var more=SymbolBtn("more_detail","更多下载操作",()=>{},18,Dim);
            more.Name="DownloadMore";
            more.Width=34;more.Height=34;
            more.Click+=(_,_)=>{
                bool complete=library.Find(id)?.State==DownloadState.Completed;
                var choices=new List<(string,Action)>();
                if(complete)choices.Add(("从头播放",()=>_=Safe(()=>PlayDownload(id,true))));
                if(!offlineView&&library.Conflict(id) is {} difference){
                    void Resolve(bool local)=>PrefDialog("选择观看进度",T(difference,14,Dim,false,3),
                        local?"采用本机进度":"采用服务器进度",()=>_=Safe(()=>SyncNow(id,local)));
                    choices.Add(("采用本机进度",()=>Resolve(true)));
                    choices.Add(("采用服务器进度",()=>Resolve(false)));
                }
                if(complete&&DownloadAllowed&&!library.FetchingExtras(id))
                    choices.Add(("补充离线字幕和弹幕",()=>{
                        if(!library.RefreshExtras(id))Tell("下载队列繁忙，请稍后重试");
                    }));
                if(!offlineView)choices.Add(("查看详情",()=>OpenItem(e.Item)));
                string remove=complete?"删除离线文件":"取消下载";
                choices.Add((remove,()=>PrefDialog(remove,
                    T($"移除《{e.Item.Title}》在本机的下载和离线进度？服务器原文件不受影响。",14,Dim,false,6),
                    "移除",()=>_=Safe(()=>library.RemoveAsync(id)))));
                Menu(more,choices.ToArray());
            };

            string? extrasSummary=null;
            long extrasVersion=-1;
            widgets[id]=entry=>{
                bool completed=entry.State==DownloadState.Completed;
                (string status,string caption,IBrush fg,Color tint,IBrush barBrush)=entry.State switch{
                    DownloadState.Completed=>("已下载",entry.Item.Start>0?"继续播放":"播放",StatusSuccess,Color.Parse(light?"#059669":"#34D399"),StatusSuccess),
                    DownloadState.Downloading=>("下载中","暂停",PrefPrimary,AccentColor,Accent),
                    DownloadState.Queued=>("排队中","暂停",PrefPrimary,AccentColor,Accent),
                    DownloadState.Paused=>("已暂停","继续",StatusWarning,Color.Parse(light?"#D97706":"#FBBF24"),StatusWarning),
                    _=>("下载失败","重试",StatusDanger,Color.Parse(light?"#DC2626":"#F87171"),StatusDanger)
                };
                statusText.Text=status;
                statusText.Foreground=fg;
                statusChip.Background=Luma.Theme.WithAlpha(tint,light?(byte)22:(byte)28);
                statusChip.BorderBrush=Luma.Theme.WithAlpha(tint,light?(byte)60:(byte)72);
                action.Content=caption;
                action.IsEnabled=DownloadAllowed||entry.State is not (DownloadState.Paused or DownloadState.Failed);
                AutomationProperties.SetName(action,caption+" "+entry.Item.Title);
                progress.IsVisible=!completed;
                progress.Foreground=barBrush;
                progress.IsIndeterminate=entry.Total<=0&&entry.State==DownloadState.Downloading;
                progress.Value=entry.Total>0?Math.Min(100,entry.Bytes*100d/entry.Total):0;
                string size=ArtSize(entry.Bytes);
                if(!completed&&entry.Total>0)size+=$" / {ArtSize(entry.Total)}   ·   {progress.Value:0}%";
                if(completed&&entry.Item.Start>0)size+=$"   ·   已看 {(int)TimeSpan.FromTicks(entry.Item.Start).TotalMinutes} 分钟";
                if(completed){
                    var version=library.AttachmentChanges;
                    if(extrasSummary==null||version!=extrasVersion){
                        extrasSummary=library.FetchingExtras(id)?"正在获取字幕和弹幕":library.Extras(id).Summary;
                        extrasVersion=version;
                    }
                    size+="   ·   "+extrasSummary+library.ProgressLabel(id);
                }
                label.Text=entry.Error==null?size:size+"   ·   "+entry.Error;
                label.Foreground=entry.Error==null?Dim:StatusDanger;
            };

            name.Margin=new(0,0,10,0);
            var titleRow=Pair(name,statusChip,"*,Auto");
            var info=Stack(6,titleRow,label,progress);
            info.Margin=new(0,0,Phone?0:16,0);
            var buttons=Row(6,action,more);
            buttons.VerticalAlignment=VerticalAlignment.Center;
            Control row=Phone?Stack(10,info,Pair(new Border(),buttons)):Pair(info,buttons);
            return SurfaceCard(row,12,new(16,14));
        }

        void Refresh()
        {
            if(ct.IsCancellationRequested)return;
            var entries=library.Snapshot();
            var changes=library.AttachmentChanges+library.SyncChanges;
            if(last!=null&&last.SequenceEqual(entries)&&lastAttachments==changes)return;
            lastAttachments=changes;
            int finished=entries.Count(e=>e.State==DownloadState.Completed);
            total.Text=$"{finished} / {entries.Length} 已完成";
            long knownTotal=entries.Sum(e=>e.Total>0?e.Total:e.Bytes);
            long downloaded=entries.Sum(e=>e.Bytes);
            overallBar.IsVisible=entries.Length>0;
            bool unknown=entries.Any(e=>e.Total<=0);
            overallBar.IsIndeterminate=unknown&&entries.Any(e=>e.State==DownloadState.Downloading);
            overallBar.Value=unknown?100d*finished/Math.Max(1,entries.Length):knownTotal>0?Math.Min(100,downloaded*100d/knownTotal):0;
            retryFailed.IsEnabled=DownloadAllowed&&entries.Any(e=>e.State==DownloadState.Failed);
            manage.IsEnabled=entries.Length>0;
            var stats=unknown||knownTotal==0?ArtSize(downloaded):$"{ArtSize(downloaded)} / {ArtSize(knownTotal)}  ·  {overallBar.Value:0}%";
            disk.Text=$"已下载 {stats}  ·  进行中 {entries.Count(e=>e.State==DownloadState.Downloading)}  ·  失败 {entries.Count(e=>e.State==DownloadState.Failed)}";
            pauseAll.IsEnabled=entries.Any(e=>e.State is DownloadState.Downloading or DownloadState.Queued);
            resumeAll.IsEnabled=DownloadAllowed&&entries.Any(e=>e.State==DownloadState.Paused);
            if(last==null||!last.Select(e=>e.Item.Id).SequenceEqual(entries.Select(e=>e.Item.Id))){
                widgets.Clear();list.Children.Clear();
                foreach(var entry in entries.Reverse())list.Children.Add(CardFor(entry));
                if(entries.Length==0){
                    var emptyStack=Stack(10,
                        Glyph("download",32,InkMuted),
                        T("还没有下载任务",16,Ink,true),
                        T(DownloadAllowed?"在影片详情页点击下载图标即可离线保存":"已保存的影片会显示在这里",13,Dim));
                    foreach(var c in emptyStack.Children)c.HorizontalAlignment=HorizontalAlignment.Center;
                    list.Children.Add(SurfaceCard(emptyStack,12,new(28,36)));
                }
            }
            foreach(var e in entries)widgets[e.Item.Id](e);
            last=entries;
        }
        var refresh=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(450)};
        refresh.Tick+=(_,_)=>Refresh();
        ct.Register(refresh.Stop);
        Refresh();refresh.Start();
    }
}
