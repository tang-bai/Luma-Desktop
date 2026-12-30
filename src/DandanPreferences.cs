using System.Security.Cryptography;
using Avalonia.Automation;

namespace Luma;

sealed record DandanEndpoint(string Name,string Root,string AppId="",string Secret="",bool Enabled=true,bool IsDanmuApi=false)
{
    public override string ToString()=>Name;
}
sealed record DandanConfig(DandanEndpoint[] Sources,bool Related=true,bool Remember=true,bool Online=false);

partial class MainWindow
{
    const string DandanOfficial="https://api.dandanplay.net";
    const string DandanKey="dandan-config:";

    internal static DandanConfig ReadDandan(Store db,string account){
        var encrypted=db.Get(DandanKey+account);
        if(encrypted.Length>0){
            try{
                var data=ProtectedData.Unprotect(Convert.FromBase64String(encrypted),
                    Encoding.UTF8.GetBytes(DandanKey+account),DataProtectionScope.CurrentUser);
                try{
                    var value=JsonSerializer.Deserialize<DandanConfig>(data);
                    if(value?.Sources!=null&&value.Sources.All(s=>s?.Root!=null)&&value.Sources.Count(s=>s.Root=="")==1)
                        return value;
                }finally{CryptographicOperations.ZeroMemory(data);}
            }catch(Exception e) when(e is FormatException or JsonException or CryptographicException){}
        }
        return new([new("Jellyfin",""),new("弹弹play 官方",DandanOfficial,Enabled:false)]);
    }

    DandanConfig GetDandan(string account)=>ReadDandan(vm.Db,account);

    internal static void WriteDandan(Store db,string account,DandanConfig config){
        var bytes=JsonSerializer.SerializeToUtf8Bytes(config);
        try{
            var encrypted=ProtectedData.Protect(bytes,Encoding.UTF8.GetBytes(DandanKey+account),DataProtectionScope.CurrentUser);
            db.Put(DandanKey+account,Convert.ToBase64String(encrypted));
        }finally{CryptographicOperations.ZeroMemory(bytes);}
    }

    void DandanWebsite(){
        try{
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://www.dandanplay.com/"){UseShellExecute=true});
        }catch{Tell("无法打开浏览器，请访问 www.dandanplay.com");}
    }

    async Task DandanPreferences(){
        FullPage(true);
        var ct=page.Token;
        string account=Api.Account.Key;
        var config=GetDandan(account);
        var list=Stack(0);
        var stats=T("正在统计…",13,Dim,false,3);
        bool Save(DandanConfig next){
            if(ct.IsCancellationRequested)return false;
            try{WriteDandan(vm.Db,account,next);}
            catch(Exception e) when(e is CryptographicException or Microsoft.Data.Sqlite.SqliteException){
                Tell("无法加密或保存弹幕设置，请检查本机账户和磁盘空间");return false;
            }
            config=next;
            DandanChanged(account);
            return true;
        }
        bool Sources(IEnumerable<DandanEndpoint> values){
            if(!Save(config with{Sources=values.ToArray()}))return false;
            Render();
            return true;
        }
        void SelfHosted(int index){
            EditDanmuApi(index<0?null:config.Sources[index],source=>{
                if(config.Sources.Where((_,i)=>i!=index).Any(s=>s.Root==source.Root||s.Name.Equals(source.Name,StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("地址或名称已被其他来源使用。");
                var entries=config.Sources.ToList();
                if(index<0)entries.Add(source);else entries[index]=source;
                return Sources(entries);
            });
        }
        void Edit(int index,bool enable=false){
            if(index>=0&&config.Sources[index].IsDanmuApi){SelfHosted(index);return;}
            var current=index<0?null:config.Sources[index];
            TextBox Input(string id,string label,string? text=null){
                var field=new TextBox{Name=id,Watermark=label,Text=text,MinHeight=38,FontSize=14,
                    Background=InputBg,Foreground=Ink,BorderBrush=HairlineStrong,CornerRadius=new(6)};
                AutomationProperties.SetName(field,label);
                return field;
            }
            var name=Input("DandanName","来源名称",current?.Name);
            name.MaxLength=48;
            var root=Input("DandanRoot","https://example.org/proxy",current?.Root);
            var id=Input("DandanAppId","AppId",current?.AppId);
            var secret=Input("DandanSecret",current?.Secret.Length>0?"留空保留现有密钥":"AppSecret");
            secret.PasswordChar='●';
            var enabled=new CheckBox{Name="DandanEnabled",IsChecked=enable||(current?.Enabled??true),Content="启用此来源"};
            var error=T("",13,StatusDanger,false,4);
            var form=Stack(9,T("名称",13,Dim),name,T("服务地址",13,Dim),root,
                T("兼容接口可匿名使用。官方接口需要开发者凭证。",12.5,Dim,false,3),
                id,secret,T("凭证由当前 Windows 用户加密保存。更换地址或 AppId 后需重新输入密钥。清空两项可改用匿名接口。",12.5,Dim,false,5),
                enabled,error);
            bool Submit(){
                try{
                    var label=name.Text?.Trim()??"";
                    if(label.Length==0||label.Any(char.IsControl))throw new InvalidDataException("请输入来源名称");
                    var url=DandanClient.Normalize(root.Text??"");
                    var app=id.Text?.Trim()??"";
                    var key=secret.Text?.Trim()??"";
                    if(key==""&&app!=""&&current?.Root==url&&current.AppId==app)key=current.Secret;
                    bool active=enabled.IsChecked==true;
                    if(active||app!=""||key!="")_=new DandanClient(url,app,key);
                    if(config.Sources.Where((_,i)=>i!=index).Any(s=>s.Root==url||s.Name.Equals(label,StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidDataException("地址或名称已被其他来源使用");
                    var entries=config.Sources.ToList();
                    var source=new DandanEndpoint(label,url,app,key,active);
                    if(index<0)entries.Add(source);else entries[index]=source;
                    if(!Sources(entries)){error.Text="无法保存弹幕设置";return false;}
                    secret.Text="";
                    return true;
                }catch(InvalidDataException ex){error.Text=ex.Message;error.BringIntoView();return false;}
            }
            PrefDialog(index<0?"添加弹幕来源":"编辑弹幕来源",form,"保存",()=>{},validate:Submit);
            (enable?id:name).Focus();
        }
        ToggleSwitch Switch(string key,string label,bool value,Func<bool,bool> change){
            var toggle=new ToggleSwitch{Name=key,IsChecked=value,OnContent="开启",OffContent="关闭"};
            AutomationProperties.SetName(toggle,label);
            var last=value;
            toggle.IsCheckedChanged+=(_,_)=>{
                var next=toggle.IsChecked==true;
                if(next==last)return;
                if(change(next))last=next;else toggle.IsChecked=last;
            };
            return toggle;
        }
        void Render(){
            list.Children.Clear();
            for(int i=0;i<config.Sources.Length;i++){
                int index=i;
                var source=config.Sources[i];
                bool local=source.Root=="";
                void Move(int shift){
                    var entries=config.Sources.ToArray();
                    var target=index+shift;
                    (entries[target],entries[index])=(entries[index],entries[target]);
                    Sources(entries);
                }
                var up=PrefAction("\uE74A","上移 "+source.Name,()=>Move(-1));
                var down=PrefAction("\uE74B","下移 "+source.Name,()=>Move(1));
                up.IsEnabled=index>0;
                down.IsEnabled=index+1<config.Sources.Length;
                var toggle=Switch("DandanSource"+index,source.Name,source.Enabled,on=>{
                    if(on&&!local){
                        try{_=new DandanClient(source.Root,source.AppId,source.Secret);}
                        catch(InvalidDataException){Edit(index,true);return false;}
                    }
                    return Sources(config.Sources.Select((s,j)=>j==index?s with{Enabled=on}:s));
                });
                var actions=Row(3,up,down);
                if(!local){
                    actions.Children.Add(PrefAction("\uE70F","编辑 "+source.Name,()=>Edit(index)));
                    actions.Children.Add(PrefAction("\uE74D","删除 "+source.Name,()=>PrefDialog("删除弹幕来源",
                        T($"删除“{source.Name}”及其保存的凭证？已有缓存和匹配记录将保留。",14,Dim,false,5),
                        "删除",()=>Sources(config.Sources.Where((_,j)=>j!=index)))));
                }
                var label=Stack(4,T($"{index+1}    {source.Name}",15,Ink,true),
                    T(local?"当前服务器 · 需要 Danmu 插件":source.IsDanmuApi?"danmu_api · "+new Uri(source.Root).GetLeftPart(UriPartial.Authority):source.Root,12.5,Dim,false,2));
                if(index>0)list.Children.Add(HairlineDivider());
                Control controls=Phone?Stack(4,Pair(label,toggle),actions):Pair(label,Row(12,actions,toggle));
                list.Children.Add(new Border{Padding=new(16,12),Child=controls});
            }
        }
        Control Option(string key,string title,string hint,bool value,Func<bool,DandanConfig> update)=>
            new Border{Padding=new(16,14),Child=Pair(Stack(4,T(title,14.5,Ink,true),T(hint,12.5,Dim,false,4)),
                Switch(key,title,value,on=>Save(update(on))))};
        async Task Stats(){
            try{
                var data=await DandanStore.Stats(account);
                if(!ct.IsCancellationRequested)stats.Text=$"{data.Count} 份弹幕  ·  {ArtSize(data.Bytes)}  ·  {data.Matches} 条匹配记录";
            }catch{stats.Text="暂时无法读取弹幕缓存";}
        }
        void Clear(bool matches){
            var what=matches?"缓存与匹配记录":"弹幕缓存";
            PrefDialog("清空"+what,T($"要清空当前账户的{what}吗？不影响已下载的视频和本地弹幕文件。",14,Dim,false,4),"清空",()=>_=Safe(async()=>{
                DandanChanged(account);
                await DandanStore.Clear(account,matches);
                if(ct.IsCancellationRequested)return;
                await Stats();
                Tell("已清空"+what);
            }));
        }
        Render();
        var add=SecondaryBtn("添加来源",()=>Edit(-1));
        add.Name="AddDandanSource";
        var header=Header("弹幕来源与匹配",add);
        var self=SecondaryBtn("添加自建 danmu_api",()=>SelfHosted(-1));
        self.Name="AddDanmuApi";
        var options=Stack(0,
            Option("DandanOnline","允许自动在线匹配","开启后，播放自动载入或下载附件时可向外部来源发送片名。关闭后仍可手动搜索。",config.Online,on=>config with{Online=on}),
            HairlineDivider(),
            Option("DandanRelated","包含关联弹幕","向兼容接口请求与剧集关联的第三方弹幕。",config.Related,on=>config with{Related=on}),
            HairlineDivider(),
            Option("DandanRemember","记住剧集匹配","在本机保存匹配关系。关闭后已有记录将保留。",config.Remember,on=>config with{Remember=on}));
        var clean=SecondaryBtn("清空缓存",()=>Clear(false));
        var forget=GhostBtn("清空缓存与匹配记录",()=>Clear(true));
        var storage=Stack(10,T("本机弹幕缓存",15,Ink,true),stats,Phone?Stack(6,clean,forget):Row(8,clean,forget));
        var credit=GhostBtn("弹弹play 开放弹幕网络  ↗",DandanWebsite);
        var body=Stack(14,header,T("按从上到下的顺序尝试已启用的来源。设置仅适用于当前服务器账户。",13,Dim,false,3),
            SurfaceCard(list,12,new(0)),self,SurfaceCard(options,12,new(0)),SurfaceCard(storage,12,new(16)),credit);
        body.MaxWidth=800;
        ShowPage(body);
        await Stats();
    }
}
