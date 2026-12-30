namespace Luma;

partial class MainWindow
{
    internal static string DanmuApiRoot(string address,string token){
        var root=DandanClient.Normalize(address);
        token=token.Trim();
        if(token.Length>0){
            if(token.Length>512||token is "." or ".."||token.Any(c=>char.IsWhiteSpace(c)||char.IsControl(c)||"/\\%?#".Contains(c)))
                throw new InvalidDataException("TOKEN 请填写单个路径段，不含斜杠、空格或查询参数。");
            string part="/"+Uri.EscapeDataString(token);
            if(!root.EndsWith(part,StringComparison.Ordinal))root+=part;
        }
        if(DandanClient.Normalize(root)!=root)throw new InvalidDataException("请检查服务地址和 TOKEN。");
        return root;
    }

    void EditDanmuApi(DandanEndpoint? current,Func<DandanEndpoint,bool> save){
        var original=current?.Root;
        var host=original==null?null:new Uri(original).GetLeftPart(UriPartial.Authority);
        var hidden=original!=null&&original!=host;
        TextBox Field(string key,string hint,string? value=null)=>new(){
            Name="DanmuApi"+key,Watermark=hint,Text=value,MinHeight=36,FontSize=14,
            Background=InputBg,Foreground=Ink,BorderBrush=HairlineStrong,CornerRadius=new(6)
        };
        var name=Field("Name","来源名称",current?.Name??"自建 danmu_api");
        name.MaxLength=48;
        var address=Field("Address",hidden?"已保存地址，留空保留":"http://192.168.1.7:9321",hidden?null:host);
        var token=Field("Token","可选，默认配置可留空");
        token.PasswordChar='●';
        var enabled=new CheckBox{Content="启用此来源",IsChecked=current?.Enabled??true};
        var status=T("",13,Dim,false,4);
        status.Name="DanmuApiStatus";
        DandanEndpoint Read(){
            var label=name.Text?.Trim()??"";
            if(label.Length==0||label.Any(char.IsControl))throw new InvalidDataException("请输入来源名称。");
            var url=address.Text?.Trim()??"";
            var key=token.Text?.Trim()??"";
            if(url==""&&hidden){
                if(key!="")throw new InvalidDataException("更换 TOKEN 时，请重新输入服务地址。");
                url=original!;
            }
            var root=DanmuApiRoot(url,key);
            _=new DandanClient(root);
            return new(label,root,Enabled:enabled.IsChecked==true,IsDanmuApi:true);
        }
        CancellationTokenSource? pending=null;
        var test=SecondaryBtn("测试连接",()=>{});
        test.Click+=(_,_)=>_=Probe();
        test.Name="DanmuApiTest";
        void Show(string message,bool error=false){
            status.Foreground=error?StatusDanger:Ink;
            status.Text=message;
            status.BringIntoView();
        }
        void Cancel(){
            pending?.Cancel();
            pending=null;
            test.IsEnabled=true;
            status.Text="";
        }
        async Task Probe(){
            Cancel();
            using var request=new CancellationTokenSource();
            pending=request;
            test.IsEnabled=false;
            try{
                var source=Read();
                Show("正在测试搜索接口…");
                var rows=await new DandanClient(source.Root).Search("测试",request.Token);
                if(!request.IsCancellationRequested)Show($"连接成功，搜索接口返回 {rows.Length} 条结果。");
            }catch(Exception ex){
                if(!request.IsCancellationRequested)Show(DanmakuError(ex),true);
            }finally{if(pending==request){pending=null;test.IsEnabled=true;}}
        }
        address.TextChanged+=(_,_)=>Cancel();
        token.TextChanged+=(_,_)=>Cancel();
        var form=Stack(7,T("来源名称",13,Dim),name,
            T(hidden?"服务地址 · "+host+"（路径已隐藏）":"服务地址",13,Dim,false,2),address,
            T("可直接粘贴含 TOKEN 的 API 地址，此时下方留空。支持反向代理子路径。",12.5,Dim,false,3),
            T("用户 TOKEN",13,Dim),token,
            T("请勿使用 ADMIN_TOKEN。HTTP 会明文传输令牌，公网请使用 HTTPS。测试连接会搜索“测试”。",12.5,Dim,false,4),
            Pair(enabled,test),status);
        form.DetachedFromVisualTree+=(_,_)=>Cancel();
        PrefDialog(current==null?"添加自建 danmu_api":"编辑自建 danmu_api",form,"保存",()=>{},validate:()=>{
            try{
                if(save(Read()))return true;
                Show("保存失败，请检查当前账户和磁盘空间。",true);
            }catch(InvalidDataException ex){Show(ex.Message,true);}
            return false;
        });
        address.Focus();
    }
}
