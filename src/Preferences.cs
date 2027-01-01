using Avalonia.Automation;
using Avalonia.Controls.Shapes;

namespace Luma;

partial class MainWindow
{
    Action? preferenceBack;
    bool DismissPreferences()
    {
        if(preferenceBack==null)return false;
        preferenceBack();
        return true;
    }

    static Bitmap? cachedPrefLogo;
    static bool prefLogoLoaded;
    static Bitmap? LoadPrefLogo()
    {
        if(prefLogoLoaded)return cachedPrefLogo;
        prefLogoLoaded=true;
        try{
            var path=System.IO.Path.Combine(AppContext.BaseDirectory,"logo.png");
            if(File.Exists(path))cachedPrefLogo=new Bitmap(path);
        }catch{}
        return cachedPrefLogo;
    }

    Control LogoBadge(double size,double radius=8)
    {
        var bmp=LoadPrefLogo();
        Control content=bmp!=null
            ?new Image{Source=bmp,Width=size,Height=size,Stretch=Stretch.UniformToFill}
            :Glyph("server",size*0.56,PrefPrimary);
        return new Border{
            Width=size,Height=size,CornerRadius=new(radius),ClipToBounds=true,
            Background=bmp!=null?Brushes.Transparent:PrefTint(.18),
            BorderBrush=Hairline,BorderThickness=new(bmp!=null?0:1),
            Child=content,VerticalAlignment=VerticalAlignment.Center,
            HorizontalAlignment=HorizontalAlignment.Center
        };
    }

    static TextBlock PrefIcon(string glyph,IBrush color,double size=20)
    {
        var icon=T(glyph,size,color);
        icon.FontFamily="Segoe Fluent Icons, Segoe MDL2 Assets";
        icon.TextAlignment=TextAlignment.Center;
        icon.HorizontalAlignment=HorizontalAlignment.Center;
        return icon;
    }

    IBrush PrefTint(double strength)
    {
        var a=AccentColor;
        var b=Color.Parse(light?"#F5F6F8":"#0B0C0F");
        return new SolidColorBrush(Luma.Theme.Mix(b,a,Math.Clamp(strength,0,1)));
    }

    IBrush PrefPrimary{
        get{
            var c=AccentColor;
            if(!light)return new SolidColorBrush(c);
            double lum=0.2126*(c.R/255.0)+0.7152*(c.G/255.0)+0.0722*(c.B/255.0);
            return new SolidColorBrush(lum>0.58?Luma.Theme.AdjustBrightness(c,0.62):c);
        }
    }

    Button SymbolBtn(string symbol,string name,Action click,double size=18,IBrush? color=null)
    {
        var b=new MotionButton(this){
            Content=Glyph(symbol,size,color??Ink),
            Background=Brushes.Transparent,
            Foreground=color??Ink,
            BorderThickness=new(0),
            Padding=default,
            Width=36,Height=36,
            CornerRadius=new(18),
            HorizontalContentAlignment=HorizontalAlignment.Center,
            VerticalContentAlignment=VerticalAlignment.Center,
            Cursor=new Cursor(StandardCursorType.Hand)
        };
        b.Classes.Add("luma-btn-ghost");
        b.Classes.Add("motion-icon");
        b.Click+=(_,_)=>click();
        ToolTip.SetTip(b,name);
        AutomationProperties.SetName(b,name);
        return b;
    }

    Button PrefAction(string glyph,string name,Action click)
    {
        string? mapped=glyph switch{
            "\uE7B8"=>"cache",
            "\uE712"=>"more_detail",
            "\uE710"=>"plus",
            "\uE7B3"=>"eye",
            "\uE76C"=>"chevron_right",
            _=>null
        };
        var b=new MotionButton(this){
            Content=mapped!=null?Glyph(mapped,18,Ink):PrefIcon(glyph,Ink,18),
            Background=Brushes.Transparent,
            Padding=default,
            HorizontalContentAlignment=HorizontalAlignment.Center,
            VerticalContentAlignment=VerticalAlignment.Center,
            CornerRadius=new(18),
            Width=36,Height=36,
            BorderThickness=new(0),
            Cursor=new Cursor(StandardCursorType.Hand)
        };
        b.Classes.Add("luma-btn-ghost");
        b.Classes.Add("motion-icon");
        b.Click+=(_,_)=>click();
        ToolTip.SetTip(b,name);
        AutomationProperties.SetName(b,name);
        return b;
    }

    Border AmbientBackdrop()=>new(){
        Background=Luma.AmbientColor.CreateAmbientGlow(AccentColor,light),
        IsHitTestVisible=false,
        Opacity=light?0.65:0.85
    };

    Border HairlineDivider(Thickness? margin=null)=>new(){
        Height=1,
        Background=Hairline,
        HorizontalAlignment=HorizontalAlignment.Stretch,
        Margin=margin??default
    };

    void EnableDrag(Control surface)
    {
        surface.PointerPressed+=(_,e)=>{
            if(e.Handled||e.Source!=surface)return;
            TryDragWindow(e);
        };
    }

    void Login(Account? edit=null)
    {
        Accounts();
        var session=page.Token;
        frame.Children[0].IsHitTestVisible=false;
        frame.Children.Remove(notice);
        preferenceBack=Accounts;
        var dialogBg=light?SurfaceElevated:B("#26292E");
        var edge=light?B("#74777D"):B("#909399");
        TextBox Input(string id,string hint,string? text=null){
            var box=new TextBox{
                Name=id,Text=text,Watermark=hint,Height=52,CornerRadius=new(4),
                Padding=new(14,0),FontSize=15,Background=Brushes.Transparent,BorderBrush=edge,
                BorderThickness=new(1),VerticalContentAlignment=VerticalAlignment.Center
            };
            box.Resources["TextControlBackgroundPointerOver"]=Brushes.Transparent;
            box.Resources["TextControlBackgroundFocused"]=Brushes.Transparent;
            AutomationProperties.SetName(box,hint);
            return box;
        }
        Control Field(Control control,string label){
            var caption=new Border{
                Background=dialogBg,HorizontalAlignment=HorizontalAlignment.Left,
                VerticalAlignment=VerticalAlignment.Top,Margin=new(12,-10,0,0),Padding=new(4,0),
                Child=T(label,12,Dim),IsHitTestVisible=false
            };
            if(control is TextBox box){
                void Update()=>caption.IsVisible=!string.IsNullOrEmpty(box.Text);
                box.TextChanged+=(_,_)=>Update();Update();
            }
            return new Grid{Children={control,caption}};
        }
        var url=Input("ServerHost","服务器地址");
        ToolTip.SetTip(url,"可粘贴完整地址，如 http://192.168.1.10:8096/jellyfin");
        var scheme=new ComboBox{
            Name="ServerProtocol",ItemsSource=new[]{"HTTPS","HTTP"},SelectedIndex=0,
            Height=52,CornerRadius=new(4),FontSize=15,Padding=new(14,0),
            Background=Brushes.Transparent,BorderBrush=edge,BorderThickness=new(1),
            HorizontalAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Center
        };
        AutomationProperties.SetName(scheme,"协议");
        var port=Input("ServerPort","端口","443");
        var path=Input("ServerPath","路径（可选，无则留空）");
        var name=Input("ServerUser","用户名",edit?.Name);
        var password=Input("ServerPassword","密码");
        password.PasswordChar='●';
        password.Padding=new(14,0,44,0);
        Button? eye=null;
        eye=SymbolBtn("eye","显示或隐藏密码",()=>{
            bool reveal=!password.RevealPassword;
            password.RevealPassword=reveal;
            eye!.Content=Glyph(reveal?"eye_off":"eye",17,Dim);
        },17,Dim);
        eye.HorizontalAlignment=HorizontalAlignment.Right;
        eye.VerticalAlignment=VerticalAlignment.Center;
        eye.Margin=new(0,0,5,0);
        var passBox=new Grid{Children={Field(password,"密码"),eye}};
        string Protocol()=>scheme.SelectedIndex==0?"HTTPS":"HTTP";
        void Fill(ServerAddress address){
            scheme.SelectedIndex=address.Protocol=="HTTPS"?0:1;
            url.Text=address.Host;
            port.Text=address.Port;
            path.Text=address.Path;
        }
        void Expand(){
            var value=url.Text?.Trim()??"";
            if(!value.Contains('/')&&!value.Contains(':'))return;
            try{Fill(ServerAddress.Parse(value,Protocol(),port.Text,path.Text));}
            catch(FormatException){} // A partially typed URL can be corrected before submitting.
        }
        scheme.SelectionChanged+=(_,_)=>{
            if(string.IsNullOrWhiteSpace(port.Text)||port.Text==(Protocol()=="HTTPS"?"80":"443"))
                port.Text=Protocol()=="HTTPS"?"443":"80";
        };
        if(edit!=null)Fill(ServerAddress.Parse(edit.Root));
        url.LostFocus+=(_,_)=>Expand();
        var status=T("支持粘贴完整地址",12,Dim,false,2);
        var submit=PrimaryBtn(edit==null?"连接":"保存并登录",()=>{},true);
        submit.Name="ConnectServer";
        submit.Height=40;submit.CornerRadius=new(20);
        submit.Padding=new(22,0);
        async Task SignIn()
        {
            if(!submit.IsEnabled||session.IsCancellationRequested)return;
            ServerAddress target;
            try{target=ServerAddress.Parse(url.Text,Protocol(),port.Text,path.Text);}
            catch(FormatException error){Tell(error.Message);return;}
            Fill(target);
            if(string.IsNullOrWhiteSpace(name.Text)){name.Focus();Tell("请输入用户名");return;}
            submit.IsEnabled=false;status.Text="正在连接服务器…";
            try{
                var account=await Server.Login(target.Root,name.Text,password.Text??"");
                password.Text="";
                if(session.IsCancellationRequested)return;
                vm.Saved.RemoveAll(x=>x.Key==account.Key||x.Key==edit?.Key);
                vm.Saved.Add(account);vm.Save();
                await Connect(account);
            }finally{
                submit.IsEnabled=true;
                status.Text="支持粘贴完整地址";
            }
        }
        submit.Click+=(_,_)=>_=Safe(SignIn);
        foreach(var box in new[]{url,port,path,name,password}){
            box.KeyDown+=(_,e)=>{
                if(e.Key!=Key.Enter)return;
                e.Handled=true;
                if(box==password||box!=name&&!string.IsNullOrWhiteSpace(name.Text)&&!string.IsNullOrEmpty(password.Text))_=Safe(SignIn);
                else if(box==port)path.Focus();
                else if(box==name)password.Focus();
                else name.Focus();
            };
        }
        var cancel=GhostBtn("取消",Accounts);
        cancel.Foreground=PrefPrimary;
        var loginActions=Row(8,cancel,submit);
        loginActions.HorizontalAlignment=HorizontalAlignment.Right;
        var footer=Pair(status,loginActions);
        footer.RowDefinitions=new("Auto,Auto");
        footer.RowSpacing=6;
        footer.Margin=new(0,12,0,0);
        var title=T(edit==null?"添加服务器":"编辑服务器",24,Ink);
        title.Margin=new(0,0,0,14);
        var credentials=new UniformGrid{
            Columns=2,ColumnSpacing=10,RowSpacing=20,Children={Field(name,"用户名"),passBox}
        };
        var connection=Pair(Field(scheme,"协议"),Field(port,"端口"),"*,*");
        connection.ColumnSpacing=10;
        var form=Stack(20,title,Field(url,"服务器地址"),connection,Field(path,"路径"),credentials,footer);
        var card=new Border{
            Background=dialogBg,CornerRadius=new(28),Padding=new(24,26,24,28),MaxWidth=560,
            VerticalAlignment=VerticalAlignment.Center,Child=form
        };
        var scroller=new ScrollViewer{
            Background=B("#60000000"),
            Content=new Border{Padding=new(16,44,16,24),Child=card,Background=Brushes.Transparent}
        };
        scroller.SizeChanged+=(_,_)=>Dispatcher.UIThread.Post(()=>{
            bool small=scroller.Bounds.Width<470;
            Grid.SetColumnSpan(status,small?2:1);
            Grid.SetRow(loginActions,small?1:0);
            Grid.SetColumn(loginActions,small?0:1);
            Grid.SetColumnSpan(loginActions,small?2:1);
            credentials.Columns=small?1:2;
            credentials.Height=small?124:52;
        });
        KeyboardNavigation.SetTabNavigation(scroller,KeyboardNavigationMode.Cycle);
        if(scroller.Content is Control c)EnableDrag(c);
        frame.Children.Add(scroller);
        EnterView(card);
        frame.Children.Add(notice);
        Dispatcher.UIThread.Post(()=>{if(!session.IsCancellationRequested)url.Focus();});
    }


    void Accounts()
    {
        offlineView=false;
        Reset();history.Clear();current=null;
        void ReturnHome(){Shell();Go(Home);}
        bool canReturn=vm.Api!=null&&vm.Libraries.Length>0;
        if(canReturn)preferenceBack=ReturnHome;

        var titleRow=Row(8,T("服务器",22,Ink,true));
        if(canReturn){
            var back=SymbolBtn("arrow_back","返回首页",ReturnHome,18,Dim);
            back.Margin=new(-6,0,0,0);
            titleRow.Children.Insert(0,back);
        }
        var cardsGrid=new UniformGrid{Columns=Phone?1:2,VerticalAlignment=VerticalAlignment.Top};
        foreach(var account in vm.Saved){
            var uri=new Uri(account.Root);
            var host=uri.IsDefaultPort?uri.Host:uri.Authority;
            var isCurrent=vm.Api?.Account.Key==account.Key;

            var avatar=new Border{
                CornerRadius=new(20),
                Background=PrefTint(isCurrent?.22:.14),
                BorderBrush=isCurrent?Luma.Theme.WithAlpha(AccentColor,90):Hairline,
                BorderThickness=new(1),
                Width=40,Height=40,
                VerticalAlignment=VerticalAlignment.Center,
                Child=Glyph("server",18,isCurrent?PrefPrimary:Dim)
            };
            var info=Stack(4,T(host,17,Ink,true),T(account.Name+"  ·  "+account.Root,12,Dim));
            ToolTip.SetTip(info,account.Name+"  ·  "+account.Root);

            var menu=new MenuFlyout();
            void Entry(string text,Action action)
            {
                var item=new MenuItem{Header=text};
                item.Click+=(_,_)=>action();
                menu.Items.Add(item);
            }
            Entry("编辑服务器",()=>Login(account));
            Entry("移除账户",()=>PrefDialog("移除账户",T($"移除 {account.Name} 在 {uri.Authority} 的本机登录信息？离线文件将保留，重新登录同一账户后可管理。",14,Dim,false,6),"移除",()=>{
                vm.Saved.Remove(account);vm.Save();
                if(vm.Api?.Account.Key==account.Key)vm.Select(null);
                Accounts();
            }));
            var extra=SymbolBtn("more_detail","更多操作",()=>{},18,Dim);
            extra.Flyout=menu;
            extra.Width=34;extra.Height=34;

            var avatarWrap=new Border{Child=avatar,Margin=new(0,0,12,0),VerticalAlignment=VerticalAlignment.Center};
            var leftContent=Pair(avatarWrap,info,"Auto,*");
            var connect=new MotionButton(this){
                Background=Brushes.Transparent,
                BorderThickness=new(0),
                Padding=new(18,16,18,14),
                HorizontalAlignment=HorizontalAlignment.Stretch,
                HorizontalContentAlignment=HorizontalAlignment.Stretch,
                VerticalContentAlignment=VerticalAlignment.Top,
                CornerRadius=new(12,12,0,0),
                Cursor=new Cursor(StandardCursorType.Hand),
                Content=Pair(leftContent,isCurrent?PillTag("当前",StatusSuccess,Luma.Theme.WithAlpha(Color.Parse("#34D399"),22),Luma.Theme.WithAlpha(Color.Parse("#34D399"),65),11):new Border())
            };
            connect.Classes.Add("luma-btn-ghost");
            connect.Classes.Add("motion-row");
            connect.Click+=(_,_)=>_=Safe(()=>Connect(account));
            AutomationProperties.SetName(connect,"连接 "+account.Root+" "+account.Name);

            var local=SecondaryBtn("离线下载",()=>OpenOffline(account));
            local.Name="OfflineEntry";
            local.Padding=new(12,6);
            local.FontSize=12;
            local.Height=32;

            var footerHint=T("点击连接",12,InkMuted);
            var footer=new Border{
                Padding=new(18,10,12,10),
                Child=Pair(footerHint,Row(6,local,extra))
            };

            var card=new Border{
                Background=Surface,
                BorderBrush=Hairline,
                BorderThickness=new(1),
                CornerRadius=new(12),
                Margin=new(0,0,14,14),
                BoxShadow=CardShadow,
                ClipToBounds=true,
                Child=Stack(0,connect,HairlineDivider(),footer)
            };
            card.PointerEntered+=(_,_)=>{card.BorderBrush=HairlineStrong;card.Background=SurfaceHover;};
            card.PointerExited+=(_,_)=>{card.BorderBrush=Hairline;card.Background=Surface;};
            cardsGrid.Children.Add(card);
        }

        Control content;
        if(vm.Saved.Count>0){
            cardsGrid.Margin=new(24,24,10,84);
            cardsGrid.MaxWidth=1120;
            var scroller=new ScrollViewer{Content=cardsGrid};
            scroller.SizeChanged+=(_,_)=>cardsGrid.Columns=scroller.Bounds.Width<720?1:2;
            content=scroller;
        }else{
            var emptyCta=PrimaryBtn("添加服务器",()=>Login(),true);
            emptyCta.Name="AddServer";emptyCta.Height=40;
            emptyCta.Padding=new(24,0);emptyCta.CornerRadius=new(20);
            emptyCta.HorizontalAlignment=HorizontalAlignment.Center;
            var emptyStack=Stack(30,EmptyServerBox(),emptyCta);
            emptyStack.VerticalAlignment=VerticalAlignment.Center;
            content=emptyStack;
        }
        var add=PrimaryBtn("",()=>Login(),true);
        add.Content=Glyph("plus",20,AccentInk);add.Name="AddServerShortcut";
        add.Width=56;add.Height=56;add.CornerRadius=new(16);add.Padding=default;
        add.HorizontalAlignment=HorizontalAlignment.Right;
        add.VerticalAlignment=VerticalAlignment.Bottom;
        add.Margin=new(0,0,32,32);
        AutomationProperties.SetName(add,"添加服务器");ToolTip.SetTip(add,"添加服务器");
        ServerShell(false,titleRow,new Grid{Children={content,add}});
    }

    Control EmptyServerBox()
    {
        var box=new Grid{Width=90,Height=76,HorizontalAlignment=HorizontalAlignment.Center};
        void Face(string color,string points)=>box.Children.Add(new Avalonia.Controls.Shapes.Path{
            Data=Geometry.Parse(points),Fill=B(color),Stretch=Stretch.None,
            HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top
        });
        Face(light?"#B8BFCC":"#CCD1D9","M13 31 L45 39 45 75 13 62Z");
        Face(light?"#DCE1E8":"#F2F3F6","M45 39 L77 31 77 62 45 75Z");
        Face(light?"#D0D6DF":"#EBEDF2","M0 13 L32 0 45 6 58 0 90 13 77 20 90 27 58 46 45 39 32 46 0 27 13 20Z");
        Face(light?"#AEBACB":"#C6CDD8","M13 20 L45 6 77 20 45 39Z");
        Face("#747983","M39 13 A4 4 0 1 0 39 13.1Z M46 13 A3 3 0 1 0 46 13.1Z M38 19 L39 18 44 24 43 25Z");
        return box;
    }

    bool serverShellShown;
    void ServerShell(bool settings,Control title,Control content)
    {
        void OpenSettings(){
            if(vm.Api!=null&&vm.Libraries.Length>0){Shell();Go(Settings,false);}
            else GuestSettings();
        }
        Button Tab(string label,string symbol,bool selected,Action click){
            var icon=new Border{
                Background=selected?PrefTint(.29):Brushes.Transparent,
                Width=56,Height=32,CornerRadius=new(16),Child=symbol=="media"?new PathIcon{
                    Width=20,Height=20,Foreground=selected?Ink:Dim,
                    Data=Geometry.Parse("M4 0 H20 V16 H4Z M6 2 V14 H18 V2Z M9 4 L15 8 9 12Z M0 4 H2 V18 H16 V20 H0 Z")
                }:Glyph(symbol,21,selected?Ink:Dim)
            };
            var text=T(label,12,selected?Ink:Dim,true);
            text.HorizontalAlignment=HorizontalAlignment.Center;
            var button=GhostBtn("",click);
            button.Classes.Add("motion-row");
            button.Padding=new(0,4);button.Width=72;
            button.Content=Stack(5,icon,text);
            button.HorizontalContentAlignment=HorizontalAlignment.Center;
            AutomationProperties.SetName(button,label);
            return button;
        }
        var rail=Stack(2,Tab("媒体库","media",!settings,Accounts),Tab("设置","settings",settings,OpenSettings));
        rail.Margin=new(4,38,4,0);
        var header=new Border{Background=light?Surface:B("#1E2125"),Padding=new(18,38,16,14),Child=title};
        WireDrag(header);
        var pane=new Grid{RowDefinitions=new("Auto,*"),Children={header,content}};
        Grid.SetRow(content,1);
        var root=Pair(rail,pane,"Auto,*");
        root.Background=light?Base:B("#111418");
        EnableDrag(root);
        frame.Children.Add(root);
        if(serverShellShown)EnterView(pane);
        serverShellShown=true;
        frame.Children.Add(notice);
    }

    void GuestSettings()
    {
        Reset();history.Clear();current=null;
        preferenceBack=Accounts;
        var panel=Stack(0);
        panel.Margin=new(18,0,18,32);
        panel.MaxWidth=980;
        var view=new ScrollViewer{Content=panel};
        void Refresh(){
            var pos=view.Offset;
            ApplyPalette();
            panel.Children.Clear();
            AddSettings(panel,Refresh,false);
            Dispatcher.UIThread.Post(()=>view.Offset=pos,DispatcherPriority.Loaded);
        }
        AddSettings(panel,Refresh,false);
        ServerShell(true,T("设置",22,Ink,true),view);
    }


    void PrefDialog(string title,Control content,string confirm,Action accept,Action? reset=null,Func<bool>? validate=null)
    {
        var previous=preferenceBack;
        var overlay=new Grid{Background=B("#A8000000")};
        KeyboardNavigation.SetTabNavigation(overlay,KeyboardNavigationMode.Cycle);
        overlay.KeyDown+=(_,e)=>{
            if(e.Key==Key.F&&e.KeyModifiers.HasFlag(KeyModifiers.Control))e.Handled=true;
        };
        Border dialog=null!;
        void CloseDialog()
        {
            if(overlay.Tag is "closing")return;
            overlay.Tag="closing";
            preferenceBack=previous;
            ExitDialog(frame,overlay,dialog);
        }
        preferenceBack=CloseDialog;

        bool destructive=confirm is "移除" or "清空" or "退出" or "删除";
        var cancelBtn=GhostBtn("取消",CloseDialog);
        cancelBtn.FontSize=14;
        cancelBtn.Padding=new(14,8);

        Button confirmBtn;
        if(destructive){
            var dangerColor=light?Color.Parse("#DC2626"):Color.Parse("#EF4444");
            var dangerRest=new SolidColorBrush(dangerColor);
            var dangerHover=new SolidColorBrush(Luma.Theme.Mix(dangerColor,Colors.White,0.12));
            confirmBtn=new MotionButton(this){
                Content=confirm,
                FontSize=14,
                FontWeight=FontWeight.Medium,
                Background=dangerRest,
                Foreground=Brushes.White,
                BorderThickness=new(0),
                CornerRadius=new(Luma.Theme.RadiusSm),
                Padding=new(16,8),
                Cursor=new Cursor(StandardCursorType.Hand),
                VerticalContentAlignment=VerticalAlignment.Center,
                HorizontalContentAlignment=HorizontalAlignment.Center,
                Template=new Avalonia.Controls.Templates.FuncControlTemplate<Button>((button,_)=>{
                    var chrome=new Border{
                        Background=dangerRest,
                        CornerRadius=button.CornerRadius,
                        Padding=button.Padding,
                        Child=new Avalonia.Controls.Presenters.ContentPresenter{
                            Name="DangerContent",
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
                    button.PointerEntered+=(_,_)=>chrome.Background=dangerHover;
                    button.PointerExited+=(_,_)=>chrome.Background=dangerRest;
                    AnimateButton(button,chrome,icon:false);
                    return chrome;
                })
            };
            confirmBtn.Click+=(_,_)=>{CloseDialog();accept();};
        }else{
            confirmBtn=PrimaryBtn(confirm,()=>{if(validate?.Invoke()==false)return;CloseDialog();accept();});
            confirmBtn.FontSize=14;
            confirmBtn.Padding=new(18,8);
        }

        var rightActions=Row(8,cancelBtn,confirmBtn);
        Control footerContent;
        if(reset!=null){
            var resetBtn=GhostBtn("默认",reset);
            resetBtn.FontSize=14;
            resetBtn.Padding=new(10,8);
            footerContent=Pair(resetBtn,rightActions);
        }else{
            rightActions.HorizontalAlignment=HorizontalAlignment.Right;
            footerContent=rightActions;
        }

        var dialogHeader=new Border{
            Padding=new(24,20,24,14),
            Child=T(title,18,Ink,true)
        };
        var dialogBody=new ScrollViewer{
            MaxHeight=520,
            Content=new Border{Padding=new(24,0,24,18),Child=content}
        };
        var dialogFooter=new Border{
            Padding=new(20,12,20,14),
            Child=footerContent
        };

        var layout=new Grid{RowDefinitions=new("Auto,*,Auto,Auto"),Children={dialogHeader,dialogBody,dialogFooter}};
        Grid.SetRow(dialogBody,1);
        var divider=HairlineDivider();
        layout.Children.Add(divider);
        Grid.SetRow(divider,2);
        Grid.SetRow(dialogFooter,3);
        dialog=new Border{
            Background=SurfaceElevated,
            BorderBrush=Hairline,
            BorderThickness=new(1),
            CornerRadius=new(Luma.Theme.RadiusLg),
            MaxWidth=392,
            Margin=new(20),
            BoxShadow=ElevatedShadow,
            VerticalAlignment=VerticalAlignment.Center,
            HorizontalAlignment=HorizontalAlignment.Stretch,
            ClipToBounds=true,
            Child=layout
        };
        overlay.Children.Add(dialog);
        overlay.PointerPressed+=(_,e)=>{if(e.Source==overlay){CloseDialog();e.Handled=true;}};
        frame.Children.Add(overlay);
        EnterDialog(overlay,dialog);
        cancelBtn.Focus();
    }

    void ChooseAccent(Action refresh)
    {
        var palette=Luma.Theme.CinemaAccents;
        var defaultHex=Luma.Theme.DefaultAccentHex(light);
        var selected=vm.Db.Get("accent",defaultHex);
        var selectedLabel=T("",13,Dim);
        var swatches=new UniformGrid{Columns=5,Rows=4,HorizontalAlignment=HorizontalAlignment.Center};
        var rings=new List<Border>();
        var checks=new List<Control>();
        void UpdateSelection(string value){
            selected=value;
            string name=value;
            for(int k=0;k<palette.Length;k++){
                bool match=string.Equals(palette[k].Hex,value,StringComparison.OrdinalIgnoreCase);
                checks[k].IsVisible=match;
                rings[k].BorderBrush=match?Ink:Brushes.Transparent;
                if(match)name=$"{palette[k].Name}  ·  {palette[k].Hex}";
            }
            selectedLabel.Text=name;
        }
        for(int n=0;n<palette.Length;n++){
            var (hex,name)=palette[n];
            var col=Color.Parse(hex);
            var check=Glyph("done_detail",18,new SolidColorBrush(Luma.Theme.AccentContrastInk(col)));
            check.IsVisible=false;
            checks.Add(check);
            var swatch=new Button{
                Content=null,
                Padding=default,
                Width=36,Height=36,
                CornerRadius=new(18),
                Background=new SolidColorBrush(col),
                BorderBrush=Hairline,
                BorderThickness=new(1),
                HorizontalContentAlignment=HorizontalAlignment.Center,
                VerticalContentAlignment=VerticalAlignment.Center,
                HorizontalAlignment=HorizontalAlignment.Center,
                VerticalAlignment=VerticalAlignment.Center,
                Cursor=new Cursor(StandardCursorType.Hand),
                Template=new Avalonia.Controls.Templates.FuncControlTemplate<Button>((button,_)=>new Border{
                    CornerRadius=new(18),
                    Background=button.Background,
                    BorderBrush=button.BorderBrush,
                    BorderThickness=new(1),
                    Child=check
                })
            };
            swatch.Click+=(_,_)=>UpdateSelection(hex);
            ToolTip.SetTip(swatch,name);
            AutomationProperties.SetName(swatch,name);
            var ring=new Border{
                Width=46,Height=46,
                CornerRadius=new(23),
                BorderThickness=new(2),
                BorderBrush=Brushes.Transparent,
                Margin=new(5),
                HorizontalAlignment=HorizontalAlignment.Center,
                VerticalAlignment=VerticalAlignment.Center,
                Child=swatch
            };
            rings.Add(ring);
            swatches.Children.Add(ring);
        }
        UpdateSelection(selected);
        var caption=new Border{
            Background=InputBg,
            BorderBrush=Hairline,
            BorderThickness=new(1),
            CornerRadius=new(8),
            Padding=new(12,8),
            Child=Pair(T("当前选择",13,InkMuted),selectedLabel)
        };
        var bodyContent=Stack(14,swatches,caption);
        PrefDialog("主题色",bodyContent,"确定",()=>{vm.Db.Put("accent",selected);refresh();},()=>UpdateSelection(defaultHex));
    }

    void PosterSettings(Action refresh)
    {
        var prefs=ReadPosterStyle();
        var key=PosterStyleKey;
        var modeKey="poster:"+Api.Account.Key;
        var mode=new ComboBox{
            ItemsSource=new[]{"关闭","标准","详细"},
            SelectedItem=PosterMode,
            MinWidth=104,
            FontSize=14,
            Name="PosterMode"
        };
        CheckBox Flag(string text,bool value)=>new(){Content=text,IsChecked=value,FontSize=14,MinHeight=32};
        var title=Flag("片名",prefs.Title);
        var subtitle=Flag("年份与副标题",prefs.Subtitle);
        var progress=Flag("播放进度",prefs.Progress);
        var watched=Flag("已看角标",prefs.Watched);
        var favorite=Flag("收藏角标",prefs.Favorite);
        var rating=Flag("评分",prefs.Rating);
        var quality=Flag("画质与 HDR",prefs.Quality);
        var audio=Flag("音轨与语言",prefs.Audio);
        var age=Flag("内容分级",prefs.AgeRating);
        UniformGrid Group(params CheckBox[] flags){
            var group=new UniformGrid{Columns=Phone?1:2};
            foreach(var flag in flags)group.Children.Add(flag);
            return group;
        }
        Border SubCard(Control child)=>new(){
            Background=InputBg,
            BorderBrush=Hairline,
            BorderThickness=new(1),
            CornerRadius=new(10),
            Padding=new(14,10),
            Child=child
        };
        var form=Stack(12,
            SubCard(Stack(6,T("海报信息",13,Dim,true),Group(title,subtitle,progress,watched,favorite))),
            SubCard(Stack(10,
                Pair(T("媒体标签",14,Ink,true),mode),
                HairlineDivider(),
                Group(rating,quality,audio,age))),
            T("详细模式可显示音轨和分级。空间不足时优先保留观看状态和评分。",13,InkMuted,false,4));
        void Enable(){
            quality.IsEnabled=mode.SelectedIndex>0;
            audio.IsEnabled=age.IsEnabled=mode.SelectedIndex==2;
        }
        Enable();mode.SelectionChanged+=(_,_)=>Enable();
        void Defaults(){
            foreach(var flag in new[]{title,subtitle,progress,watched,favorite,rating,quality,audio,age})flag.IsChecked=true;
            mode.SelectedIndex=0;
        }
        PrefDialog("海报样式",form,"保存",()=>{
            vm.Db.Put(modeKey,mode.SelectedItem as string??"关闭");
            vm.Db.Put(key,JsonSerializer.Serialize(new PosterStyle(title.IsChecked==true,subtitle.IsChecked==true,
                progress.IsChecked==true,watched.IsChecked==true,favorite.IsChecked==true,rating.IsChecked==true,
                quality.IsChecked==true,audio.IsChecked==true,age.IsChecked==true)));
            refresh();
        },Defaults);
    }

    Task Settings()
    {
        Sidebar("设置");
        var header=Header("设置");
        header.Margin=new(header.Margin.Left,header.Margin.Top,header.Margin.Right,12);

        var avatar=new Border{
            Width=44,Height=44,CornerRadius=new(22),
            Background=PrefTint(.18),
            BorderBrush=Hairline,BorderThickness=new(1),
            Child=Glyph("user",20,PrefPrimary)
        };
        avatar.Margin=new(0,0,14,0);
        var switchBtn=SecondaryBtn("切换服务器",Accounts);
        switchBtn.FontSize=14;
        switchBtn.Padding=new(16,8);
        var accountCard=SurfaceCard(
            Pair(Pair(avatar,Stack(3,T(Api.Account.Name,17,Ink,true),T(Api.Account.Root,13,Dim)),"Auto,*"),switchBtn),
            12,new(18,14));

        var p=Stack(0,header,accountCard);
        p.MaxWidth=840;

        void Refresh()
        {
            var position=scroll.Offset;
            var saved=history.ToArray();
            ApplyPalette();Shell();
            foreach(var f in saved.Reverse())history.Push(f);
            Go(Settings,false);
            Dispatcher.UIThread.Post(()=>{if(current==Settings)scroll.Offset=position;},DispatcherPriority.Loaded);
        }

        AddSettings(p,Refresh,true);
        ShowPage(p);return Task.CompletedTask;
    }

    void AddSettings(StackPanel p,Action Refresh,bool connected)
    {
        StackPanel? sectionRows=null;

        void Section(string s)
        {
            var label=T(s,13,InkMuted,true);
            label.Margin=new(6,20,0,8);
            p.Children.Add(label);
            sectionRows=Stack(0);
            var card=SurfaceCard(sectionRows,12,new(0));
            card.ClipToBounds=true;
            p.Children.Add(card);
        }

        void Setting(string symbol,string text,Control trailing,Action? clicked=null,string? description=null,bool danger=false)
        {
            var host=sectionRows??p;
            if(sectionRows!=null&&sectionRows.Children.Count>0){
                var sep=HairlineDivider();
                sep.Margin=new(66,0,18,0);
                sectionRows.Children.Add(sep);
            }
            var iconColor=danger?StatusDanger:Ink;
            var iconBadge=new Border{
                Width=34,Height=34,CornerRadius=new(9),Margin=new(0,0,14,0),
                Background=danger?Luma.Theme.WithAlpha(Color.Parse("#EF4444"),light?(byte)20:(byte)28):(light?B("#0A000000"):B("#0EFFFFFF")),
                VerticalAlignment=VerticalAlignment.Center,
                Child=Glyph(symbol,17,iconColor)
            };
            var labelStack=Stack(3,T(text,15,danger?StatusDanger:Ink,weight:FontWeight.Medium));
            if(description!=null)labelStack.Children.Add(T(description,13,Dim,false,3));
            var line=Pair(Pair(iconBadge,labelStack,"Auto,*"),trailing);
            line.MinHeight=36;

            if(clicked==null){
                host.Children.Add(new Border{Padding=new(18,14),Child=line});
            }else{
                var rowBorder=new Border{Background=Brushes.Transparent,Padding=new(18,14),Child=line};
                var row=new Button{
                    Content=null,
                    Background=Brushes.Transparent,
                    BorderThickness=new(0),
                    Padding=default,
                    CornerRadius=default,
                    HorizontalAlignment=HorizontalAlignment.Stretch,
                    HorizontalContentAlignment=HorizontalAlignment.Stretch,
                    VerticalContentAlignment=VerticalAlignment.Stretch,
                    Cursor=new Cursor(StandardCursorType.Hand),
                    Template=new Avalonia.Controls.Templates.FuncControlTemplate<Button>((_,_)=>rowBorder)
                };
                row.PointerEntered+=(_,_)=>rowBorder.Background=SurfaceHover;
                row.PointerExited+=(_,_)=>rowBorder.Background=Brushes.Transparent;
                row.Click+=(_,_)=>clicked();
                AutomationProperties.SetName(row,text);
                host.Children.Add(row);
            }
        }

        ComboBox Options(string[] values,string currentValue,string key)
        {
            var choice=new ComboBox{ItemsSource=values,SelectedItem=currentValue,MinWidth=132,FontSize=14};
            choice.SelectionChanged+=(_,_)=>{
                if(choice.SelectedItem is string value&&vm.Db.Get(key)!=value){
                    vm.Db.Put(key,value);
                    if(connected&&key=="danmu-auto:"+Api.Account.Key)DandanChanged(Api.Account.Key);
                    Refresh();
                }
            };
            return choice;
        }

        Control Chevron()=>Glyph("chevron_right",15,InkMuted);

        Section("外观");
        Setting("emby_home","界面布局",Options(["安卓布局","影院布局"],vm.Db.Get("layout-mode","安卓布局"),"layout-mode"),null,
            "安卓布局优先展示媒体库，影院布局使用轮播大图和侧栏。");
        var swatchDot=new Border{
            Width=22,Height=22,CornerRadius=new(11),
            Background=Accent,
            BorderBrush=HairlineStrong,BorderThickness=new(1)
        };
        Setting("palette","主题色",Row(10,T(vm.Db.Get("accent",Luma.Theme.DefaultAccentHex(light)).ToUpperInvariant(),13,InkMuted),swatchDot,Chevron()),()=>ChooseAccent(Refresh));
        Setting("moon","夜间模式",Options(["跟随系统","浅色","深色"],vm.Db.Get("theme","深色"),"theme"));
        Setting("font","界面字体",Options(["自动","微软雅黑"],vm.Db.Get("ui-font","自动"),"ui-font"),null,
            "自动优先使用内置 Inter + MiSans 静态字重字体，也可切换为系统微软雅黑。");
        Setting("font","字体抗锯齿",Options(["灰度","次像素","关闭"],vm.Db.Get("text-rendering","灰度"),"text-rendering"),null,
            "灰度可减少彩边，关闭后笔画边缘更硬。");

        Setting("speed","页面动效",Options(["开启","关闭"],vm.Db.Get("page-motion","开启"),"page-motion"),null,
            "控制页面切换、弹窗动效和首页自动轮播，关闭后仍可手动切换。");
        if(connected){
            Section("海报墙");
            Setting("poster","评分来源与排序",Chevron(),()=>RatingSettings(Refresh),
                "Bangumi、MyAnimeList、烂番茄和 IMDb，可按内容类型分别排序。");
            Setting("poster","海报样式",Chevron(),()=>PosterSettings(Refresh),
                "自定义片名、播放进度、角标和媒体标签。也可以右键点击海报调整。");

            Section("播放");
            var q=Quality(null);q.MinWidth=132;
            Setting("speed","默认清晰度",q);
            Setting("skip","跳过片头片尾",Chevron(),()=>SegmentSettings(Refresh),SegmentSummary);
            Setting("danmaku","自动载入弹幕",Options(["关闭","开启"],vm.Db.Get("danmu-auto:"+Api.Account.Key,"关闭"),"danmu-auto:"+Api.Account.Key),null,
                "按来源优先级加载。仍可在播放器中手动导入本地弹幕。");
            Setting("danmaku","弹幕来源与匹配",Chevron(),()=>Go(DandanPreferences),
                "管理 Jellyfin、弹弹play 和兼容接口，调整顺序或清理缓存。");
            Setting("keyboard","播放快捷键",Chevron(),()=>PrefDialog("播放快捷键",
                Stack(8,
                    Pair(T("空格",14,Ink,true),T("暂停或继续",14,Dim)),
                    Pair(T("← / →",14,Ink,true),T("快退或快进 10 秒",14,Dim)),
                    Pair(T("↑ / ↓",14,Ink,true),T("调节音量",14,Dim)),
                    Pair(T("M",14,Ink,true),T("静音",14,Dim)),
                    Pair(T("F",14,Ink,true),T("全屏",14,Dim)),
                    Pair(T("N",14,Ink,true),T("下一集",14,Dim)),
                    Pair(T("D",14,Ink,true),T("弹幕面板",14,Dim)),
                    Pair(T("P",14,Ink,true),T("播放设置",14,Dim)),
                    Pair(T("Esc",14,Ink,true),T("返回",14,Dim))),"知道了",()=>{}));

            Section("下载与存储");
            Setting("download","离线下载",Chevron(),()=>Go(DownloadPage),"管理下载任务和已保存的影片");
            Setting("cache","图片缓存",Chevron(),()=>Go(CachePage),"查看占用空间，设置自动清理上限");

            Section("账户");
            Setting("server","服务器管理",Chevron(),Accounts,Api.Account.Name+"  ·  "+Api.Account.Root);
            Setting("logout","退出当前账户",Chevron(),()=>PrefDialog("退出当前账户",
                T($"退出 {Api.Account.Name} 并移除此账户的本机登录信息？已下载文件会保留。",14,Dim,false,5),"退出",()=>_=Safe(async()=>{
                    var api=Api;
                    try{await api.Send("Sessions/Logout");}
                    catch(HttpRequestException){}catch(TaskCanceledException){}
                    if(vm.Api!=api)return;
                    vm.Saved.Remove(api.Account);vm.Save();vm.Select(null);Accounts();
                })),danger:true);

        }
        Section("关于");
        Setting("info","Luma Desktop",T(Server.AppVersion,14,InkMuted));
        Setting("danmaku","弹弹play 开放弹幕网络",Chevron(),DandanWebsite,"感谢弹弹play 提供弹幕服务  ·  www.dandanplay.com");
        Setting("chapters","第三方许可与分发声明",Chevron(),ShowLicensesDialog,
            "查看本应用授权、libmpv / FFmpeg / .NET 等组件清单与源码获取方式");

    }

    void ShowLicensesDialog()
    {
        var baseDir = AppContext.BaseDirectory;
        var thirdPartyPath = System.IO.Path.Combine(baseDir, "THIRD-PARTY.md");
        var licensesDir = System.IO.Path.Combine(baseDir, "licenses");
        string contentText;
        try
        {
            contentText = File.Exists(thirdPartyPath)
                ? File.ReadAllText(thirdPartyPath, Encoding.UTF8)
                : $"Luma Desktop {Server.AppVersion}\n\n本应用源代码采用 MIT 许可；包含 libmpv-2.dll 的完整二进制发行包遵循 GNU GPL v3。\n第三方许可与源码获取说明请参见安装目录下的 THIRD-PARTY.md、SOURCE-OFFER.md 与 licenses 文件夹。";
        }
        catch (IOException)
        {
            contentText = "无法读取 THIRD-PARTY.md，请直接打开应用目录下的 licenses 文件夹查看。";
        }
        var bodyBox = new TextBox
        {
            Text = contentText,
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 13,
            Background = InputBg,
            Foreground = Ink,
            BorderBrush = Hairline,
            BorderThickness = new(1),
            CornerRadius = new(8),
            Padding = new(12, 10),
            MinHeight = 260,
            MaxHeight = 420
        };
        PrefDialog("第三方许可与分发声明", bodyBox, "打开许可目录", () =>
        {
            var target = Directory.Exists(licensesDir) ? licensesDir : baseDir;
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true });
            }
            catch (Exception)
            {
                Tell("无法自动打开目录：" + target);
            }
        });
    }
}



