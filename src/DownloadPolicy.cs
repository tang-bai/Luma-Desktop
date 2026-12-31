using Avalonia.Automation;

namespace Luma;

enum DownloadAccess { Unknown, Allowed, Denied }

static class DownloadPolicy
{
    sealed record Policy(bool? EnableContentDownloading);
    sealed record CurrentUser(string? Id,Policy? Policy);

    // A missing policy is not a denial. The authenticated download route is always
    // authoritative, including on servers that do not expose the account policy.
    public static async Task<DownloadAccess> ReadAsync(Server api,CancellationToken token=default)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        try{
            var me=await api.Get<CurrentUser>("Users/Me",timeout.Token);
            if(me.Id!=null&&!string.Equals(me.Id,api.U,StringComparison.OrdinalIgnoreCase)&&
                !(Guid.TryParse(me.Id,out var selected)&&Guid.TryParse(api.U,out var expected)&&selected==expected))
                return DownloadAccess.Unknown;
            return me.Policy?.EnableContentDownloading switch{
                true=>DownloadAccess.Allowed,
                false=>DownloadAccess.Denied,
                null=>DownloadAccess.Unknown
            };
        }catch(Exception e)when(e is HttpRequestException or OperationCanceledException or JsonException or
            ObjectDisposedException or IOException or NotSupportedException||e.GetType()==typeof(Exception)){
            return DownloadAccess.Unknown;
        }
    }
    public const string Disabled="此账户的下载权限已被服务器关闭，请联系管理员。";
    public const string LocalOnly="当前处于离线模式，连接服务器后才能下载或继续任务。";
}

partial class LibraryViewModel
{
    Server? policySession;
    DownloadAccess policy;
    public DownloadAccess DownloadPermission=>policySession==Api?policy:DownloadAccess.Unknown;
    public bool DownloadOffline {get;private set;}
    public Task PendingPolicy {get;private set;}=Task.CompletedTask;
    public void BeginDownloadPolicy(Server api)
    {
        DownloadOffline=false;
        PendingPolicy=LoadDownloadPolicy(api,CancellationToken.None);
    }
    public bool CanDownload=>PendingPolicy.IsCompleted&&!DownloadOffline&&DownloadPermission!=DownloadAccess.Denied;

    public async Task LoadDownloadPolicy(Server api,CancellationToken token)
    {
        var result=await DownloadPolicy.ReadAsync(api,token);
        if(token.IsCancellationRequested||Api!=api)return;
        policySession=api;policy=result;DownloadOffline=false;
        queue?.SetDownloadAccess(result,false);
    }
    public void UseOfflineDownloads()
    {
        policySession=null;policy=DownloadAccess.Unknown;DownloadOffline=true;
        queue?.SetDownloadAccess(policy,true);
    }
}

sealed partial class DownloadQueue
{
    string? blocked;
    bool offlineOnly;
    public void SetDownloadAccess(DownloadAccess access,bool offline)
    {
        lock(gate){
            offlineOnly=offline;
            blocked=offline?DownloadPolicy.LocalOnly:access==DownloadAccess.Denied?DownloadPolicy.Disabled:null;
            if(blocked==null||disposed)return;
            foreach(var job in jobs.Values){
                if(job.Entry.State is DownloadState.Downloading or DownloadState.Queued)
                    job.Entry=job.Entry with{State=DownloadState.Paused,Error=null};
                job.Cancel?.Cancel();
            }
        }
    }
}

partial class MainWindow
{
    bool DownloadAllowed=>!offlineView&&vm.CanDownload;
    string DownloadBlockReason=>!vm.PendingPolicy.IsCompleted?"正在检查下载权限，请稍后再试。":offlineView||vm.DownloadOffline?DownloadPolicy.LocalOnly:DownloadPolicy.Disabled;
    bool CheckDownloadAccess()
    {
        if(DownloadAllowed)return true;
        Tell(DownloadBlockReason);
        return false;
    }
    void DescribeDownloadAction(Button button)
    {
        if(!vm.PendingPolicy.IsCompleted){
            var ct=page.Token;
            button.IsEnabled=false;
            _=Unlock();
            async Task Unlock(){
                await vm.PendingPolicy;
                if(ct.IsCancellationRequested)return;
                button.IsEnabled=true;
                DescribeDownloadAction(button);
            }
            return;
        }
        if(DownloadAllowed)return;
        // Keep icon-only actions operable to announce the specific restriction.
        button.Opacity=.48;
        ToolTip.SetTip(button,DownloadBlockReason);
        AutomationProperties.SetName(button,DownloadBlockReason);
    }
    Control DownloadPermissionStatus()
    {
        var ct=page.Token;
        string message=offlineView?DownloadPolicy.LocalOnly:vm.DownloadPermission switch{
            DownloadAccess.Allowed=>"当前账户允许下载",
            DownloadAccess.Denied=>DownloadPolicy.Disabled+" 已下载的影片仍可播放。",
            _=>"服务器未确认下载权限。仍可尝试下载，结果以服务器响应为准。"
        };
        var text=T(message,13,DownloadAllowed?Dim:StatusWarning,false,5);
        text.Name="DownloadPermission";
        if(offlineView)return text;
        var refresh=GhostBtn("更新权限",()=>{});
        refresh.Name="RefreshDownloadPermission";
        refresh.FontSize=13;refresh.Padding=new(10,6);
        refresh.Click+=(_,_)=>_=Safe(async()=>{
            if(ct.IsCancellationRequested||!refresh.IsEnabled)return;
            refresh.IsEnabled=false;
            try{
                await vm.LoadDownloadPolicy(Api,ct);
                if(!ct.IsCancellationRequested)Go(DownloadPage,false,scroll.Offset);
            }finally{refresh.IsEnabled=true;}
        });
        return Pair(text,refresh);
    }
}
