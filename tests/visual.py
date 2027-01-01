"""Windows QA with Python/Pillow, .tools/j2 Jellyfin and a temporary build.
No interaction with the desktop or the installed app. Run python tests/visual.py."""
from pathlib import Path
import base64, io
import shutil, random, math, tempfile, subprocess as sp, os, time
from PIL import Image, ImageDraw, ImageFont, ImageColor

ROOT=Path(__file__).resolve().parents[1]
OUT=Path(os.environ.get('LUMA_PREVIEW_DIR', ROOT/'dist/preview'))
OUT.mkdir(parents=True,exist_ok=True)
titles=[
('逐光之海','AFTER THE TIDE','科幻','10244a 347488 ffd698 214060','中文'),
('燃烧的夏日','FIRE SEASON','冒险','63284b e56642 ffc284 511936','英语'),
('蓝色边界','BLUE FRONTIER','悬疑','061637 295196 58c6d9 131d45','法语'),
('浮岛来信','FLOATING LETTERS','奇幻','3b2664 9662af efb7d0 312152','日语'),
('远山之间','INTO THE PEAKS','纪录片','07363a 2a907f d6e6b0 143d3b','中文'),
('第三次日落','THIRD SUNSET','剧情','53264c ca4472 f8b575 341835','英语'),
('雪线以北','NORTH OF SNOW','冒险','233e57 6b91ad f3e2c6 122c42','德语'),
('月球候车室','ORBITAL STATION','科幻','17142f 5956ab a3c6ff 191531','英语'),
('灯塔失约','MISSING BEACON','悬疑','2c2225 926242 e3c675 281e2b','中文'),
('金色荒原','DESERT GOLD','西部','3c2449 ba6a49 ffc260 402135','西班牙语'),
('星河的尽头','LAST HORIZON','科幻','231239 943e80 e197dd 190f31','中文'),
('水下花园','DEEP GARDEN','奇幻','0c223e 107787 78cecb 0f2839','法语')]
def art(n,wide):
    rng=random.Random(214+n)
    cn,en,genre,palette,lang=titles[n]
    a,b,c,d=[ImageColor.getrgb('#'+s) for s in palette.split()]
    w,h=(1600,900) if wide else (600,900)
    im=Image.new('RGB',(w,h))
    g=ImageDraw.Draw(im)
    def mix(x,y,t): return tuple(round(k+(v-k)*t) for k,v in zip(x,y))
    for y in range(h):
        t=y/h
        g.line((0,y,w,y),mix(a,b,t*2) if t<.5 else mix(b,c,min(1,(t-.5)*4)))
    for _ in range(300):
        x,y=rng.randrange(w),rng.randrange(440)
        g.point((x,y),mix(a,(255,255,255),rng.uniform(.25,.92)))
    x,y=(round(.72*w) if wide else w//2),370+(n%4)*38
    r=185 if wide else 156
    g.ellipse((x-r,y-r,x+r,y+r),fill=mix(c,(255,251,218),.5))
    if n%4==3:
        g.ellipse((x-r+25,y-r-12,x+r+25,y+r-12),fill=mix(a,b,.5))
        g.line((x-r*1.65,y+r*.5,x+r*1.65,y-r*.5),c,3)
    if n%4==1:
        for dy in range(0,r,17):
            g.rectangle((x-r,y+dy,x+r,y+dy+6),b)
    for j in range(4):
        base=530+50*j
        ridge=[]
        phase=rng.random()*7
        for xx in range(0,w+20,12):
            yy=base+math.sin(phase+xx/120)*35+math.sin(.02*xx+phase)*14+rng.random()*5
            if n%3==1: yy-=max(0,200-abs(xx-(x+210-j*45))*.95)
            ridge.append((xx,yy))
        color=mix(c,d,.38+.17*j)
        g.polygon([(0,h),*ridge,(w,h)],color)
        if n%3==2 and j<3:
            for k in range(55):
                xx=rng.randint(0,w)
                high=base-rng.randint(14,150)
                g.rectangle((xx,high,xx+21,base+50),fill=color)
                for kk in range(6):g.point((xx+rng.randint(3,17),high+rng.randint(1,40)),c)
    if n%3==0:
        for yy in range(603,h):
            g.line((0,yy,w,yy),mix(b,d,min(1,(yy-603)/140)))
            xx=x+rng.gauss(0,30+(yy-603)/3)
            g.line((xx,yy,xx+rng.randint(7,60),yy),mix(c,d,rng.random()*.8))
        g.polygon([(x-55,625),(x+52,625),(x+33,639),(x-44,639)],d)
        g.polygon([(x-7,527),(x-7,620),(x-45,620)],(252,231,185))
        g.polygon([(x-2,544),(x-2,620),(x+31,620)],d)
    for k in range(8):
        xx,yy=x+rng.randint(-250,220),y+rng.randint(-90,100)
        g.line([(xx-9,yy-5),(xx,yy),(xx+9,yy-3)],a,2)
    if not wide:
        def title(y,s,size,face='msyhbd.ttc'):
            g.text((300,y),s,font=ImageFont.truetype('C:/Windows/Fonts/'+face,size),anchor='mm',fill='#fff2de')
        title(89,'L U M A    /    C I N E M A',18,'arial.ttf')
        title(690,cn,68)
        title(763,'  '.join(en),17,'arialbd.ttf')
    return im

def prepare(path):
    bg=None
    chapters=path.parent/'chapters.txt'
    chapters.write_text(';FFMETADATA1\n'+''.join(f'[CHAPTER]\nTIMEBASE=1/1000\nSTART={i*76000}\nEND={(i+1)*76000}\ntitle={name}\n'
        for i,name in enumerate(['最后一班渡船','无名岛','灯塔的信号','穿越潮汐','重返港口'])),encoding='utf-8')
    cast=''.join(f'<actor><name>{name}</name><role>{role}</role><order>{i}</order></actor>' for i,(name,role) in enumerate([
        ('暮遥','领航员'),('南漪','灯塔守护者'),('林屿','船长'),('方岚','海洋学家'),('迟微','报务员'),('夏弦','医生'),('苏栖','少年'),('江照','渔夫')]))
    for n,(cn,en,genre,pal,lang) in enumerate(titles):
        folder=path/cn
        folder.mkdir()
        art(n,False).save(folder/'poster.jpg',quality=94)
        art(n,True).save(folder/'backdrop.jpg',quality=94)
        if not n:
            bg=folder/'backdrop.jpg'
            movie=path.parent/'seed.mkv'
            sp.run([str(JF/'ffmpeg.exe'),'-v','error','-loop','1','-framerate','4','-i',str(bg),'-f','lavfi','-i','anullsrc=r=16000:cl=stereo','-vf','scale=1920:1080,format=yuv420p','-t','380','-c:v','libx264','-preset','ultrafast','-threads','4','-g','12','-c:a','aac','-metadata:s:a:0','language=chi',str(movie)],check=True)
        video=folder/(cn+'.mkv')
        iso={'中文':'chi','英语':'eng','日语':'jpn','德语':'deu','西班牙语':'spa','法语':'fra'}[lang]
        sp.run([str(JF/'ffmpeg.exe'),'-v','error','-i',str(movie),'-i',str(chapters),'-map_chapters','1','-map','0:v','-map','0:a','-map','0:a','-c','copy','-metadata:s:a:0','language='+iso,'-metadata:s:a:1','language=eng' if iso=='chi' else 'language=chi',str(video)],check=True)
        if not n:
            video.with_suffix('.en.srt').write_text('1\n00:00:59,000 --> 00:01:07,000\nLuma offline subtitle\n',encoding='utf-8')
        video.with_suffix('.nfo').write_text(f"""<movie><title>{cn}</title><originaltitle>{en}</originaltitle><year>{2025-n%5}</year><rating>{8.9-(n%6)*.3:.1f}</rating><genre>{genre}</genre><genre>{lang}</genre><plot>当最后一班渡船驶离海岸，失联多年的灯塔突然亮起。年轻的领航员循着光，踏上一场横跨群岛的旅程。</plot><dateadded>2026-03-{20-n:02} 12:00:00</dateadded>{cast if not n else ""}</movie>""",encoding='utf-8')
    return movie

def portrait(n):
    """Original, intentionally illustrated faces for the local credits test."""
    dark,mid,sky,shade=['#'+s for s in titles[n][-2].split()]
    im=Image.new('RGB',(400,400),mid)
    g=ImageDraw.Draw(im)
    g.ellipse((25,28,375,378),sky)
    skin=['#e3a173','#de9164','#a86348','#ebae84'][n%4]
    if n%3: g.rounded_rectangle((82,48,318,350),radius=107,fill=shade)
    g.rectangle((161,231,239,339),skin)
    g.ellipse((23,293,377,574),dark)
    g.ellipse((153,274,247,315),skin)
    g.ellipse((108,76,292,280),skin)
    g.pieslice((99,52,301,221),180+(n%4)*9,360+(n%4)*9,fill=shade)
    if n%2: g.ellipse((106,86,164,154),shade)
    for x in (155,245):
        g.ellipse((x-5,177,x+5,191),dark)
        if n in (1,4,6):g.ellipse((x-31,155,x+31,214),outline=dark,width=4)
    if n in (1,4,6):g.line((185,181,215,181),fill=dark,width=4)
    g.arc((178,197,222,238),25,155,fill=shade,width=4)
    return im

def upload_image(item,im):
    data=io.BytesIO()
    im.save(data,format='JPEG',quality=95)
    headers={'Content-Type':'image/jpeg','Authorization':'MediaBrowser Client="Luma Test", Device="Windows", DeviceId="test-fixture", Version="1", Token="'+token+'"'}
    for payload in (base64.b64encode(data.getvalue()),data.getvalue()):
        req=request.Request(url+'Items/'+item['Id']+'/Images/Primary',payload,headers)
        try:
            with opener.open(req,timeout=8) as result:
                if result.status in (200,204):return
        except error.HTTPError as ex:
            print('Image upload',ex.code)
    raise RuntimeError("Fixture image rejected")

def seed(rows):
    print([(i["Name"],i.get("CommunityRating"),bool(i.get("BackdropImageTags"))) for i in rows],flush=True)
    hero=next(i for i in rows if i["Name"]=="逐光之海")
    uid=api('Users/Me',auth=True)['Id']
    for _ in range(30):
        people=api('Users/'+uid+'/Items/'+hero['Id'],auth=True).get('People',[])
        if len(people)>=8:break
        time.sleep(.4)
    for n,person in enumerate(people[:8]):
        upload_image(person,portrait(n))
    libraries=api('UserViews',auth=True)['Items']
    for lib in libraries:
        if lib['Name']=='电影馆':upload_image(lib,art(3,True))
    print('Cast images:',len(people),'Library covers:',len(libraries),flush=True)
    for n,i in enumerate([x for x in rows if x['Name']!='逐光之海'][:5]):
        data=dict(ItemId=i['Id'],MediaSourceId=i['Id'],IsPaused=False,CanSeek=True,PlayMethod='DirectPlay')
        api('Sessions/Playing',dict(**data,PositionTicks=0),True)
        api('Sessions/Playing/Stopped',dict(**data,PositionTicks=(55+52*n)*10000000),True)

# Loopback fixtures for optional Jellyfin plugin responses.
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import threading
class Plugin(BaseHTTPRequestHandler):
    def do_GET(self):
        if self.path.startswith('/proxy/fixture-token/api/v2/'):
            self.path=self.path.removeprefix('/proxy/fixture-token')
            assert not self.headers.get('X-AppId') and not self.headers.get('X-Signature')
            assert not self.headers.get('Authorization')
            if self.path.startswith('/api/v2/search/anime?'):
                data='{"animes":[{"animeId":71,"animeTitle":"逐光之海","typeDescription":"电影","year":2024}]}'.encode()
            elif self.path=='/api/v2/bangumi/71':
                data='{"bangumi":{"episodes":[{"episodeId":712,"episodeTitle":"正片"}]}}'.encode()
            else:
                assert self.path=='/api/v2/comment/712?withRelated=true', self.path
                data='{"comments":[{"p":"149,5,16777215,user","m":"这一幕好美"},{"p":"147,1,16764050,user","m":"海面上的光好温柔"}]}'.encode()
        elif self.path.startswith('/MediaSegments/'):
            data=b'{"Items":[{"Type":"Intro","StartTicks":0,"EndTicks":150000000}]}'
        elif self.path=='/api/danmu/missing/raw':
            self.send_error(404)
            return
        elif self.path=='/api/danmu/empty/raw':
            data=b'[]'
        elif self.path=='/api/danmu/json/raw':
            data=b'[{"time":32,"text":"Test"}]'
        elif self.path.startswith('/api/danmu/') and self.path.endswith('/raw'):
            data=b'<i><d p="149,5,25,16777215,0">Hello</d></i>'
        else:
            self.send_error(404)
            return
        self.send_response(200)
        self.send_header('Content-Length',str(len(data)))
        self.end_headers()
        self.wfile.write(data)
fixture=ThreadingHTTPServer(('127.0.0.1',0),Plugin)
threading.Thread(target=fixture.serve_forever,daemon=True).start()
os.environ['LUMA_PLUGIN_FIXTURE']=f'http://127.0.0.1:{fixture.server_port}/'

hooks=r'''
        Opened+=async(_,_)=>{
            void Snap(Window w,string name){
                using var bmp=new RenderTargetBitmap(new PixelSize((int)w.Bounds.Width,(int)w.Bounds.Height));
                bmp.Render(w);bmp.Save(name+".png");
            }
            try{
                Width=1350;Height=900;
                await Task.Delay(450);Snap(this,"accounts");
                Login();await Task.Delay(550);Snap(this,"login");
                var a=await Server.Login(Environment.GetCommandLineArgs()[2],"LumaSmoke",Environment.GetEnvironmentVariable("LUMA_TEST_PASSWORD")!);
                vm.Saved.Add(a);await Connect(a);
                await Task.Delay(3300);Snap(this,"home");
                if(!AndroidLayout||!Widget<Button>("DockHome").IsVisible)throw new Exception("android dock");
                var shelf=Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(this).OfType<ScrollViewer>()
                    .First(x=>x.Name=="ShelfScroller"&&x.Extent.Width>x.Viewport.Width+100);
                var pointer=new Pointer(1,PointerType.Mouse,true);
                void Wheel(double delta)=>shelf.RaiseEvent(new PointerWheelEventArgs(shelf,pointer,this,new Point(40,40),0,
                    new PointerPointProperties(default,PointerUpdateKind.Other),KeyModifiers.None,new Vector(0,delta))
                    {RoutedEvent=InputElement.PointerWheelChangedEvent});
                Wheel(-1);await Task.Delay(150);
                if(shelf.Offset.X<1)throw new Exception("wheel forward");
                Wheel(1);await Task.Delay(150);
                if(shelf.Offset.X>1)throw new Exception("wheel back");
                vm.Db.Put("layout-mode","影院布局");ApplyPalette();Shell();Go(Home);await Task.Delay(1900);Snap(this,"cinema-home");
                if(!MotionEnabled||SidebarCollapsed)throw new Exception("initial UI");
                Tap("ToggleSidebar");await Task.Delay(500);
                if(!SidebarCollapsed||Math.Abs(nav.Bounds.Width-68)>1)throw new Exception("sidebar collapsed");
                Snap(this,"compact-home");Tap("ToggleSidebar");await Task.Delay(500);
                if(SidebarCollapsed||Math.Abs(nav.Bounds.Width-220)>1)throw new Exception("sidebar expanded");
                vm.Db.Put("layout-mode","安卓布局");ApplyPalette();Shell();Go(Home);
                Width=460;Height=820;
                await Task.Delay(2200);Snap(this,"narrow-home");
                Width=1350;Height=900;
                await Task.Delay(500);
                Go(DandanPreferences);await Task.Delay(500);Snap(this,"danmaku-sources");
                Tap("AddDanmuApi");await Task.Delay(300);
                Snap(this,"danmu-api");
                string selfRoot=Environment.GetEnvironmentVariable("LUMA_PLUGIN_FIXTURE")!+"proxy";
                var selfUrl=selfRoot+"/fixture-token";
                if(DanmuApiRoot(selfUrl+"/api/v2/","fixture-token")!=selfUrl||DanmuApiRoot(selfRoot,"")!=selfRoot)
                    throw new Exception("danmu_api URL");
                Widget<TextBox>("DanmuApiAddress").Text=selfRoot;
                Widget<TextBox>("DanmuApiToken").Text="fixture-token";
                await Task.Delay(200);Tap("DanmuApiTest");
                for(int n=0;n<100&&Widget<TextBlock>("DanmuApiStatus").Text?.Contains("连接成功")!=true;n++)await Task.Delay(30);
                if(Widget<TextBlock>("DanmuApiStatus").Text?.Contains("连接成功")!=true)throw new Exception("danmu_api test");
                Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(this).OfType<Button>().Single(b=>b.Content as string=="保存")
                    .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                await Task.Delay(200);
                var savedApi=GetDandan(a.Key).Sources.Single(s=>s.IsDanmuApi);
                if(savedApi.Root!=selfUrl||!savedApi.Enabled||vm.Db.Get(DandanKey+a.Key).Contains("fixture-token")||
                   Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(this).OfType<TextBlock>().Any(t=>t.Text?.Contains("fixture-token")==true))
                    throw new Exception("danmu_api settings");
                Go(Settings);await Task.Delay(500);Snap(this,"settings");
                foreach(var variant in new[]{"浅色","深色"}){
                    var select=Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(this).OfType<ComboBox>().Single(c=>c.Items.Cast<object>().Contains("浅色"));
                    select.SelectedItem=variant;await Task.Delay(450);
                    if(light!=(variant=="浅色"))throw new Exception("palette");
                    if(light)Snap(this,"light-settings");
                }
                foreach(var face in new[]{"微软雅黑","自动"}){
                    var choice=Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(this).OfType<ComboBox>().Single(c=>c.Items.Cast<object>().Contains("微软雅黑"));
                    choice.SelectedItem=face;
                    await Task.Delay(450);
                    if(vm.Db.Get("ui-font")!=face||FontFamily.Name!=(face=="自动"?"Inter":"Microsoft YaHei UI")||(face=="自动"&&FontFamily.Key?.ToString().Contains("avares://Luma/assets/fonts/inter#Inter")!=true))throw new Exception($"font selection ({FontFamily.Name})");
                }
                ComboBox FontMode()=>Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(this).OfType<ComboBox>().Single(c=>c.Items.Cast<object>().Contains("次像素"));
                foreach(var mode in new[]{"次像素","关闭","灰度"}){
                    FontMode().SelectedItem=mode;
                    await Task.Delay(400);
                    var expected=mode=="次像素"?TextRenderingMode.SubpixelAntialias:mode=="关闭"?TextRenderingMode.Alias:TextRenderingMode.Antialias;
                    if(vm.Db.Get("text-rendering")!=mode||RenderOptions.GetTextRenderingMode(this)!=expected)throw new Exception("font mode");
                }
                Go(LibrariesPage);await Task.Delay(500);Snap(this,"libraries");
                Go(SearchPage);await Task.Delay(1600);Snap(this,"search");
                search.Text="月球";
                ((Button)search.InnerLeftContent!).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                await Task.Delay(750);Snap(this,"search-results");
                TWidget Widget<TWidget>(string name) where TWidget:Control=>
                    Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(this).OfType<TWidget>().First(x=>x.Name==name);
                void Tap(string name)=>Widget<Button>(name).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                async Task Until(Func<bool> check,string stage,int timeout=14000){
                    long end=Environment.TickCount64+timeout;
                    while(!check()){
                        if(Environment.TickCount64>=end)throw new Exception("Timeout: "+stage);
                        await Task.Delay(100);
                    }
                }
                void ConfirmTest(string caption){
                    var modal=frame.Children.Last();
                    var confirm=Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(modal).OfType<Button>().Single(x=>x.Content as string==caption);
                    confirm.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                }
                CheckBox[] Selection()=>Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(this).OfType<CheckBox>()
                    .Where(c=>c.Name=="DownloadSelectionItem").ToArray();
                Go(()=>Browse("电影馆","IncludeItemTypes=Movie&SortBy=DateCreated&SortOrder=Descending",true));
                await Task.Delay(1600);Snap(this,"movies-standard");
                var wall=Widget<MediaWall>("BrowseGrid");
                foreach(var scale in new[]{1.0,1.25,1.5,2.0}){
                    Width=1920/scale;Height=1080/scale;await Task.Delay(700);
                    var dock=Widget<Button>("DockHome");
                    if(dock.Bounds.Width<30||dock.Bounds.Height<30)throw new Exception("dock size");
                    var cards=Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(wall).OfType<Button>().Where(x=>x.Name=="PosterOpen").ToArray();
                    if(cards.Length<2||!cards[0].Focus(NavigationMethod.Tab))throw new Exception("poster focus");
                    cards[0].RaiseEvent(new KeyEventArgs{RoutedEvent=InputElement.KeyDownEvent,Key=Key.Right});
                    await Task.Delay(180);
                    if(!cards[1].IsFocused)throw new Exception("right key");
                    using var shot=new RenderTargetBitmap(new PixelSize((int)Math.Round(Bounds.Width*scale),(int)Math.Round(Bounds.Height*scale)),new Vector(96*scale,96*scale));
                    shot.Render(this);shot.Save($"dpi-{scale*100:0}.png");
                    Console.WriteLine($"scale={scale} bounds={Bounds.Size} focus ok");
                }
                Width=1350;Height=900;scroll.Offset=default;await Task.Delay(500);
                Tap("QuickFilter4");await Until(()=>wall.Total==8,"high score filter");
                Tap("QuickFilter0");await Until(()=>wall.Total==12,"all movies");
                PosterSettings(()=>{});await Task.Delay(350);
                Widget<ComboBox>("PosterMode").SelectedIndex=2;
                await Task.Delay(300);Snap(this,"poster-style");
                Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(this).OfType<Button>().First(x=>x.Content as string=="保存").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                if(PosterMode!="详细"||!ReadPosterStyle().Title)throw new Exception("poster settings");
                Go(()=>Browse("电影","IncludeItemTypes=Movie",true));await Task.Delay(1600);Snap(this,"movies");
                if(Widget<MediaWall>("BrowseGrid").Total!=12)throw new Exception("movie count");
                Tap("AdvancedFilters");await Task.Delay(1250);
                var year=Widget<ComboBox>("FilterYear");
                for(int n=0;n<5;n++){
                    Tap("AdvancedFilters");await Task.Delay(35);Tap("AdvancedFilters");
                }
                await Task.Delay(400);
                if(!year.IsEffectivelyVisible||!year.IsEnabled)throw new Exception("stale hide after filter reopen");
                async Task CheckButtons(){
                    var row=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Top};
                    frame.Children.Add(row);
                    foreach(var (button,scale,label) in new[]{
                        (Btn("测试",()=>{}),.97,"standard"),
                        (IconBtn("search_black_24","搜索",()=>{}),.94,"icon"),
                        (GlassButton(HudIcon("volume",17),"音量",()=>{}),.94,"player")}){
                        row.Children.Add(button);
                        button.ApplyTemplate();
                        await Until(()=>button.Bounds.Width>0,label+" layout");
                        var face=(Control)Avalonia.VisualTree.VisualExtensions.GetVisualChildren(button).Single();
                        var bounds=button.Bounds;
                        bool At(double expected)=>Math.Abs((face.RenderTransform?.Value.M11??1)-expected)<.0001
                            &&Math.Abs((face.RenderTransform?.Value.M22??1)-expected)<.0001;
                        button.Focus(NavigationMethod.Tab);
                        void Space(bool down)=>button.RaiseEvent(new KeyEventArgs{
                            RoutedEvent=down?InputElement.KeyDownEvent:InputElement.KeyUpEvent,
                            Source=button,Key=Key.Space,PhysicalKey=PhysicalKey.Space});
                        Space(true);
                        if(!button.IsPressed)throw new Exception(label+" keyboard press");
                        if(MotionEnabled){
                            await Until(()=>At(scale),label+" press scale",2000);
                            if(button.Bounds!=bounds)throw new Exception(label+" changed layout");
                            if(button.InputHitTest(new Point(.25,bounds.Height/2))==null)
                                throw new Exception(label+" lost hit at edge");
                            Space(false);Space(true);
                        }else if(!At(1)||face.Transitions?.Any(t=>t is Avalonia.Animation.TransformOperationsTransition or Avalonia.Animation.BrushTransition)==true)
                            throw new Exception(label+" motion disabled");
                        Space(false);
                        await Until(()=>!button.IsPressed&&At(1),label+" release",2000);
                        if(MotionEnabled){
                            Space(true);
                            await Until(()=>At(scale),label+" second press",2000);
                            button.IsEnabled=false;
                            if(!At(1))throw new Exception(label+" disabled scale");
                            Space(false);
                            button.IsEnabled=true;
                        }
                    }
                    frame.Children.Remove(row);
                }
                await CheckButtons();
                vm.Db.Put("page-motion","关闭");ApplyPalette();
                await CheckButtons();
                Tap("AdvancedFilters");
                if(MotionEnabled||year.IsEffectivelyVisible)throw new Exception("instant filter close");
                Tap("AdvancedFilters");
                if(!year.IsEffectivelyVisible)throw new Exception("instant filter open");
                vm.Db.Put("page-motion","开启");ApplyPalette();
                if(!MotionEnabled)throw new Exception("motion preference restore");
                File.AppendAllText("result.log","\nButton press, hit area, release, disable, rapid filter reopen and page motion off/on passed");
                year.SelectedItem=year.Items.Cast<object>().First(s=>s.ToString()!.Contains("2025"));
                await Task.Delay(200);Snap(this,"filters");
                Tap("ApplyFilters");await Task.Delay(1000);
                if(Widget<MediaWall>("BrowseGrid").Total!=3)throw new Exception("filter year");
                var item=(await Api.List(Api.Query("IncludeItemTypes=Movie"))).Single(i=>i.Name=="逐光之海");
                OpenItem(item);await Task.Delay(2200);Snap(this,"detail");
                scroll.Offset=new Vector(0,370);await Task.Delay(1000);Snap(this,"more-detail");
                Tap("TrackDetails");await Task.Delay(200);Tap("TrackDetails");
                Tap("CastMember");await Task.Delay(1100);
                if(Widget<MediaWall>("BrowseGrid").Children.OfType<StackPanel>().Count()!=1)throw new Exception("cast filter");
                Back();await Task.Delay(550);Back();await Task.Delay(1150);
                if(Widget<MediaWall>("BrowseGrid").Total!=3)throw new Exception("filter history");
                if(!Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(this).OfType<Button>().Any(b=>b.Name=="ResetFilters"&&b.IsEffectivelyVisible)){Tap("AdvancedFilters");await Task.Delay(250);}
                Tap("ResetFilters");await Task.Delay(900);
                if(Widget<MediaWall>("BrowseGrid").Total!=12)throw new Exception("filter reset");
                var stress=new WrapPanel();
                for(int index=0;index<120;index++){
                    var card=Card(item);card.Width=165;stress.Children.Add(card);
                }
                scroll.Content=stress;scroll.Offset=default;
                await Task.Delay(2400);
                var firstArt=Widget<Image>("LibraryArt");
                int VisibleArtwork()=>Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(stress).OfType<Image>().Count(x=>x.Name=="LibraryArt"&&x.Source!=null);
                if(firstArt.Source==null||VisibleArtwork()>=100)throw new Exception("prefetch");
                scroll.Offset=new Vector(0,scroll.Extent.Height);await Task.Delay(2400);
                if(firstArt.Source!=null||VisibleArtwork()>=100||VisibleArtwork()==0)throw new Exception("offscreen release");
                scroll.Offset=default;await Task.Delay(2400);
                if(firstArt.Source==null)throw new Exception("scroll back");
                Console.WriteLine($"Loaded art after scrolling back: {VisibleArtwork()} / 120");
                OpenItem(item);await Task.Delay(750);
                Width=460;Height=820;await Task.Delay(1400);Snap(this,"narrow-detail");
                Width=1350;Height=900;await Task.Delay(1200);
                // The season picker is exercised without adding fake episode IDs to Jellyfin.
                var testEpisodes=Enumerable.Range(1,5).Select(n=>item with{
                    Type="Episode",Id=Guid.NewGuid().ToString("N"),SeriesName="逐光之海",Name="测试剧集 "+n,
                    IndexNumber=n<=3?n:n-3,ParentIndexNumber=n<=3?1:2,UserData=new State(0,false,n==1)
                }).ToArray();
                var seasons=SeasonBrowser(testEpisodes,item);
                scroll.Content=seasons;await Task.Delay(250);
                if(!Widget<Button>("PlayEpisode").IsVisible)throw new Exception("episode list");
                Snap(this,"episodes");
                var picker=Widget<ComboBox>("SeasonPicker");
                if(picker.ItemCount!=2)throw new Exception("season count");
                picker.SelectedIndex=1;await Task.Delay(150);
                Tap("DownloadSeason");await Task.Delay(300);
                var seasonSelect=Widget<ComboBox>("DownloadSeasonPicker");
                if(seasonSelect.SelectedIndex!=1||Selection().Length!=2)throw new Exception("batch initial season");
                Tap("DownloadSelectSeason");seasonSelect.SelectedIndex=0;await Task.Delay(180);
                if(Selection().Length!=3||Selection().Any(c=>c.IsChecked==true))throw new Exception("season scope");
                Tap("DownloadSelectAll");
                if(!Widget<TextBlock>("DownloadSelectionCount").Text!.Contains("5 / 5"))throw new Exception("select series");
                Tap("DownloadSelectUnseen");
                if(!Widget<TextBlock>("DownloadSelectionCount").Text!.Contains("4 / 5")||Selection()[0].IsChecked==true)
                    throw new Exception("only unwatched");
                Snap(this,"download-seasons");Tap("DownloadSelectNone");
                if(Widget<Button>("CommitDownloads").IsEnabled)throw new Exception("empty batch");
                Back();await Task.Delay(300);
                Go(()=>Details(item),false);await Task.Delay(700);
                var task=Play(item);
                for(int j=0;j<90&&(probe==null||probe.Num("time-pos")<.5);j++)await Task.Delay(200);
                var windows=((IClassicDesktopStyleApplicationLifetime)Application.Current!.ApplicationLifetime!).Windows;
                var player=windows.Last(x=>x!=this&&x.Title!="Luma controls");
                var overlay=windows.LastOrDefault(x=>x.Title=="Luma controls")??player;
                if(probe==null||player==this)throw new InvalidOperationException("player");
                if(RenderOptions.GetTextRenderingMode(overlay)!=TextRenderingMode.Antialias)throw new Exception("overlay font");
                var start=probe.Num("time-pos");
                await Task.Delay(850);Snap(overlay,"playing");
                probe.Cmd("screenshot-to-file",Path.GetFullPath("playing-video.png"),"window");
                var now=probe.Num("time-pos");
                await Task.Delay(600);
                probe.Cmd("seek","150","absolute+exact");
                await Task.Delay(650);probe.Cmd("set","pause","yes");
                await Task.Delay(1300);Snap(overlay,"paused");
                probe.Cmd("screenshot-to-file",Path.GetFullPath("paused-video.png"),"window");
                var stop=probe.Num("time-pos");
                await Task.Delay(650);
                File.AppendAllText("result.log",$"\ntime {start} → {now}, paused {probe.Get("pause")} {stop} → {probe.Num("time-pos")}, frame {probe.Get("width")} × {probe.Get("height")}");
                if(now<=start||probe.Get("pause")!="yes"||Math.Abs(stop-probe.Num("time-pos"))>.1)throw new InvalidOperationException("clock");
                var chapters=Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(overlay).OfType<Button>().FirstOrDefault(b=>b.Name=="Chapters");
                if(chapters!=null){
                    chapters.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    await Task.Delay(350);Snap(overlay,"chapters");
                    File.Copy("paused-video.png","chapters-video.png");
                }
                TControl Find<TControl>(string name) where TControl:Control=>
                    Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(overlay).OfType<TControl>().Single(x=>x.Name==name);
                void Click(string name)=>Find<Button>(name).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                async Task Capture(string name){
                    await Task.Delay(350);Snap(overlay,name);
                    File.Copy("paused-video.png",name+"-video.png");
                }
                Click("PlaybackOptions");await Capture("playback-options");
                Find<Slider>("Brightness").Value=12;
                Find<Slider>("SubtitleScale").Value=1.25;
                await Task.Delay(350);
                if(probe.Num("brightness")!=12||probe.Num("sub-scale")!=1.25||vm.Db.Get(PlayerKey("brightness"))!="12")throw new Exception("mpv options");
                Click("ResetPlaybackOptions");await Task.Delay(300);
                if(probe.Num("brightness")!=0||probe.Num("sub-scale")!=1)throw new Exception("reset");
                Click("OptionsTab2");await Capture("skip-options");
                Find<NumericUpDown>("IntroSeconds").Value=25;
                Click("SaveSegments");await Task.Delay(250);
                if(ReadSegments(a).IntroSeconds!=25)throw new Exception("skip save");
                using var fixtureApi=new Server(a with{Root=Environment.GetEnvironmentVariable("LUMA_PLUGIN_FIXTURE")!});
                double target=-1;
                using var control=new SegmentController(this,fixtureApi,seconds=>target=seconds);
                await control.Load(item);
                control.Tick(1,120,true,false);
                if(!control.Button.IsVisible)throw new Exception("prompt");
                control.Button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                if(target!=15)throw new Exception("skip target");
                vm.Db.Put(SegmentKey(fixtureApi.Account),JsonSerializer.Serialize(new SkipPreferences("自动",10,9)));
                await control.Load(item with{Type="Episode"});
                target=-1;control.Tick(1,120,true,true);
                if(target!=-1)throw new Exception("paused skip");
                control.Tick(1,120,true,false);
                if(target!=15)throw new Exception("marker");
                target=-1;control.Tick(2,120,true,false);
                if(target!=-1)throw new Exception("repeated skip");
                control.Tick(113,120,true,false);
                if(target<119||target>=120)throw new Exception("fallback");
                var layer=Find<Canvas>("Comments");
                var temp=new Canvas();
                DanmakuSettings(overlay,temp,()=>150,_=>{},ct=>fixtureApi.Danmaku(item.Id,ct));
                if(await LoadServerDanmaku(temp)!=1)throw new Exception("server comments");
                ClearDanmaku(temp);
                async Task CheckDanmaku(string id,string? expected){
                    var layer2=new Canvas();
                    DanmakuSettings(overlay,layer2,()=>32,_=>{},ct=>fixtureApi.Danmaku(id,ct));
                    try{
                        if(await LoadServerDanmaku(layer2)!=1||expected!=null)throw new Exception("unexpected comments");
                    }catch(Exception ex) when(expected!=null&&DanmakuError(ex).Contains(expected)){}
                    ClearDanmaku(layer2);
                }
                await CheckDanmaku("json",null);
                await CheckDanmaku("missing","404");
                await CheckDanmaku("empty","没有找到");
                if(!DanmakuError(new HttpRequestException()).Contains("网络")||
                    !DanmakuError(new TaskCanceledException()).Contains("超时"))throw new Exception("danmaku errors");
                File.WriteAllText("local.xml","<i><d p=\"149,5,25,16777215,0\">测试</d></i>");
                if(await LoadDanmaku(layer,"local.xml")!=1)throw new Exception("xml");
                File.WriteAllText("local.json","[{\"time\":149,\"mode\":5,\"text\":\"这一幕好美\"},{\"time\":147,\"color\":\"#FFCC92\",\"text\":\"海面上的光好温柔\"},{\"time\":146,\"text\":\"这段配色太好看了\"}]");
                if(await LoadDanmaku(layer,"local.json")!=3||layer.Children.Count!=3)throw new Exception("json");

                Click("Danmaku");await Capture("danmaku");
                async Task Hit(string controlName){
                    for(int n=0;n<100;n++){
                        if(Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(overlay).OfType<Button>().Any(b=>b.Name==controlName)){
                            Click(controlName);await Task.Delay(100);return;
                        }
                        await Task.Delay(30);
                    }
                    throw new Exception("missing "+controlName+" "+Find<TextBlock>("DandanStatus").Text);
                }
                await Hit("DandanOpen");await Hit("DandanSearch");await Hit("DandanAnime_71");
                await Capture("danmaku-search");
                await Hit("DandanEpisode_712");await Hit("DandanRefresh");
                await Capture("danmaku-match");
                if((await DandanStore.Find(a.Key,selfUrl,item.Id))?.EpisodeId!=712||
                    layer.Children.Count!=2)throw new Exception("manual match "+Find<TextBlock>("DandanStatus").Text);
                await Hit("DandanForget");
                Click("Danmaku");
                probe.Cmd("seek","25","absolute+exact");await Task.Delay(1000);
                if(layer.Children.Count!=0)throw new Exception("comment seek");
                using var seekTest=new SegmentController(this,fixtureApi,seconds=>probe.Cmd("seek",seconds.ToString(System.Globalization.CultureInfo.InvariantCulture),"absolute+exact"));
                await seekTest.Load(item);
                seekTest.Tick(1,120,true,false);
                await Task.Delay(750);
                if(Math.Abs(probe.Num("time-pos")-15)>.3)throw new Exception("mpv marker jump");
                File.AppendAllText("result.log","\nPlayback options, segment markers and fallback, XML/JSON and plugin fixture passed");
                player.Close();await task;
                await Task.Delay(1200);
                Tap("DownloadItem");
                var queue=vm.Downloads;
                for(int j=0;j<160&&queue.LocalPath(item.Id)==null;j++){
                    if(queue.Find(item.Id)?.State==DownloadState.Failed)throw new Exception(queue.Find(item.Id)!.Error);
                    await Task.Delay(100);
                }
                if(queue.LocalPath(item.Id)==null||queue.Enqueue(item))throw new Exception("download or duplicate");
                var path=queue.LocalPath(item.Id)!;
                // Force a sync transport failure, then restore access without a new login.
                File.WriteAllText("network.off","offline");
                var currentRemote=await Api.Detail(item.Id);
                if(currentRemote.Start!=queue.Find(item.Id)!.Item.Start||
                   currentRemote.UserData?.Played!=queue.Find(item.Id)!.Item.UserData?.Played){
                    queue.SavePosition(item.Id,650000000);
                    // The film may have just received a stop report from the online player.
                    File.Delete("network.off");
                    await queue.SyncProgress();
                    if(queue.Conflict(item.Id)!=null)await queue.SyncProgress(item.Id,false);
                    File.WriteAllText("network.off","offline");
                }
                queue.SavePosition(item.Id,600000000);
                await queue.SyncProgress();
                if(!queue.HasRetryableProgress)throw new Exception("network failure lost pending progress");
                File.Delete("network.off");
                await Until(()=>queue.Unsent==0,"automatic retry after reconnect",12000);
                if((await Api.Detail(item.Id)).Start!=600000000)throw new Exception("server read-back");
                File.AppendAllText("result.log","\nOffline progress automatically retried after outage");
                await Until(()=>!queue.FetchingExtras(item.Id),"initial sidecar download",30000);
                var extra=queue.Extras(item.Id);
                if(extra.Subtitles.Length!=1||!File.ReadAllText(extra.Subtitles[0].Path).Contains("Luma offline subtitle"))
                    throw new Exception("sidecar SRT download: "+extra.Summary);
                string subtitlePath=extra.Subtitles[0].Path;
                var previousVersion=queue.AttachmentChanges;
                if(!queue.RefreshExtras(item.Id))throw new Exception("refresh extras");
                await Until(()=>!queue.FetchingExtras(item.Id)&&queue.AttachmentChanges>previousVersion,"refresh extras",30000);
                if(queue.Extras(item.Id).Subtitles.Length!=1||!File.Exists(subtitlePath))throw new Exception("refreshed subtitle");
                Go(()=>Browse("电影","IncludeItemTypes=Movie",true));await Task.Delay(1300);
                Tap("BatchDownloads");await Task.Delay(350);
                if(Selection().Length!=12||Selection().Count(c=>!c.IsEnabled)!=1)throw new Exception("batch duplicate prevention");
                void TapRow(CheckBox c)=>Avalonia.VisualTree.VisualExtensions.GetVisualAncestors(c)
                    .OfType<Button>().First().RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                var disabledRow=Selection().Single(c=>!c.IsEnabled);
                var eligibleRow=Selection().First(c=>c.IsEnabled);
                TapRow(disabledRow);
                if(disabledRow.IsChecked==true||Widget<Button>("CommitDownloads").IsEnabled)
                    throw new Exception("already downloaded row selectable");
                TapRow(eligibleRow);await Task.Delay(100);
                if(eligibleRow.IsChecked!=true||!Widget<Button>("CommitDownloads").IsEnabled||
                    !Widget<TextBlock>("DownloadSelectionCount").Text!.Contains("1 / 12"))
                    throw new Exception("batch row click failed");
                TapRow(eligibleRow);
                if(eligibleRow.IsChecked==true||Widget<Button>("CommitDownloads").IsEnabled)
                    throw new Exception("batch row deselect failed");
                File.AppendAllText("result.log","\nBatch row selection and disabled rows passed");
                Tap("DownloadSelectAll");
                if(Selection().Count(c=>c.IsChecked==true)!=11)throw new Exception("select eligible");
                Tap("DownloadSelectNone");
                foreach(var c in Selection().Where(c=>c.IsEnabled).Take(3))c.IsChecked=true;
                Snap(this,"batch-downloads");
                // The temporary client holds transfers at their first await to make pause deterministic on loopback.
                File.WriteAllText("batch.hold","hold");
                Tap("CommitDownloads");
                await Until(()=>!downloadOperationActive&&current==DownloadPage&&queue.Snapshot().Length==4,"commit batch");
                await Task.Delay(400);
                var added=queue.Snapshot().Where(x=>x.Item.Id!=item.Id).Select(x=>x.Item.Id).ToArray();
                if(added.Length!=3)throw new Exception("batch size");
                async Task SelectAdded(){
                    Tap("ManageDownloads");await Task.Delay(300);
                    if(Selection().Length!=4)throw new Exception("manage count");
                    Tap("DownloadSelectAll");
                    var original=Array.FindIndex(queue.Snapshot().Reverse().ToArray(),x=>x.Item.Id==item.Id);
                    Selection()[original].IsChecked=false;
                }
                await SelectAdded();Tap("BatchPause");
                await Until(()=>!downloadOperationActive&&current==DownloadPage&&added.All(id=>queue.Find(id)?.State==DownloadState.Paused),"pause batch");
                await Task.Delay(350);Snap(this,"batch-paused");
                File.Delete("batch.hold");
                await SelectAdded();Tap("BatchResume");
                await Until(()=>!downloadOperationActive&&current==DownloadPage&&added.All(id=>queue.LocalPath(id)!=null&&!queue.FetchingExtras(id)),"resume batch",30000);
                await Task.Delay(400);Snap(this,"batch-completed");
                var newFiles=added.Select(id=>queue.LocalPath(id)!).ToArray();
                await SelectAdded();Snap(this,"batch-management");Tap("BatchDelete");await Task.Delay(150);
                ConfirmTest("取消");
                if(queue.Snapshot().Length!=4)throw new Exception("cancel batch deletion");
                Tap("BatchDelete");await Task.Delay(200);ConfirmTest("删除");
                await Until(()=>!downloadOperationActive&&current==DownloadPage&&queue.Snapshot().Length==1,"delete selected");
                if(newFiles.Any(File.Exists)||queue.LocalPath(item.Id)!=path)throw new Exception("batch delete isolation");
                await Task.Delay(400);Snap(this,"downloads");
                string defaultRoot=DownloadFolder;
                var collisionRoot=Path.GetFullPath("collision");
                var collisionDir=Directory.CreateDirectory(Path.Combine(collisionRoot,Path.GetFileName(Path.GetDirectoryName(path)!)));
                var unrelated=Path.Combine(collisionDir.FullName,"existing.txt");
                File.WriteAllText(unrelated,"original");
                bool refused=false;
                try{await ChangeDownloadFolder(collisionRoot);}catch{refused=true;}
                if(!refused||vm.Downloads.LocalPath(item.Id)!=path||File.ReadAllText(unrelated)!="original")
                    throw new Exception("migration collision");
                string destination=Path.GetFullPath("离线 测试目录");
                Directory.CreateDirectory(destination);
                File.WriteAllText(Path.Combine(destination,"sentinel.txt"),"unrelated file");
                Tap("ChooseDownloadFolder");await Task.Delay(180);Snap(this,"migrate-confirm");ConfirmTest("迁移");
                await Until(()=>!downloadOperationActive&&DownloadFolder==destination,"migrate folder",30000);
                await Task.Delay(450);
                var moved=vm.Downloads.LocalPath(item.Id)!;
                var movedTrack=vm.Downloads.Extras(item.Id).Subtitles.Single().Path;
                if(!moved.StartsWith(destination+Path.DirectorySeparatorChar)||!File.Exists(moved)||File.Exists(path)||
                   File.Exists(subtitlePath)||!File.Exists(movedTrack)||vm.Downloads.Find(item.Id)?.Item.Start!=600000000)
                    throw new Exception("migration contents");
                vm.StopDownloads();Go(DownloadPage,false);await Task.Delay(500);
                if(vm.Downloads.LocalPath(item.Id)!=moved||Widget<TextBlock>("DownloadFolderPath").Text!=destination)
                    throw new Exception("custom storage reload");
                Snap(this,"migrated-downloads");
                Tap("ResetDownloadFolder");await Task.Delay(180);ConfirmTest("迁移");
                await Until(()=>!downloadOperationActive&&DownloadFolder==defaultRoot,"restore folder",30000);
                await Task.Delay(400);
                if(vm.Downloads.LocalPath(item.Id)!=path||!File.Exists(subtitlePath)||File.Exists(moved)||File.Exists(movedTrack)
                    ||!File.Exists(Path.Combine(destination,"sentinel.txt")))throw new Exception("restored attachments");
                File.AppendAllText("result.log","\nBatch season selection, enqueue, duplicate, pause, resume, cancel, delete, migration, reopen, restore and SRT passed");

                Go(CachePage);await Task.Delay(750);Snap(this,"cache");
                Widget<ComboBox>("ArtCacheLimit").SelectedIndex=1;await Task.Delay(600);
                if(ArtLimit!=256||!Widget<Button>("ClearAllArt").IsEnabled)throw new Exception("art limit");
                Tap("ClearAllArt");await Task.Delay(400);
                Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(this).OfType<Button>().First(x=>x.Content as string=="清空").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                await Task.Delay(650);
                if(ArtCacheWorker.Run(ArtCacheWorker.Operation.Inspect).Count!=0||!File.Exists(path))throw new Exception("cache isolation");
                vm.StopDownloads();Accounts();
                File.WriteAllText("offline.request","ready");
                for(int i=0;i<180&&!File.Exists("offline.ready");i++)await Task.Delay(100);
                if(!File.Exists("offline.ready"))throw new Exception("fixture shutdown");
                Tap("OfflineEntry");await Task.Delay(450);
                if(vm.Downloads.Find(item.Id)?.Item.Start!=600000000)throw new Exception("saved position");
                Width=460;await Task.Delay(600);Snap(this,"offline");
                probe=null;
                Tap("DownloadAction");
                for(int i=0;i<80&&(probe==null||probe.Num("time-pos")<60.2);i++)await Task.Delay(200);
                if(probe==null||probe.Num("time-pos")<60.2||probe.Num("width")!=1920)throw new Exception("offline resume");
                await Until(()=>probe.Num("sid")>0,"offline subtitle selected");
                if(!File.Exists(subtitlePath))throw new Exception("offline subtitle missing");
                probe.Cmd("seek","108","absolute+exact");
                await Task.Delay(1250);
                windows.Last(w=>w!=this&&w.Title!="Luma controls").Close();
                await Task.Delay(800);
                if(vm.Downloads.Find(item.Id)?.Item.Start<1080000000)throw new Exception("offline seek persist");
                await vm.Downloads.RemoveAsync(item.Id);
                if(File.Exists(path)||File.Exists(subtitlePath)||vm.Downloads.Snapshot().Length!=0)throw new Exception("offline delete");
                File.AppendAllText("result.log","\nDownload, duplicate, cache purge, server stopped, offline restart, playback, seek, remove passed");
                File.AppendAllText("result.log","\nPASS");
            }catch(Exception e){File.AppendAllText("result.log","\n"+e.GetType().Name+" "+e.Message+" "+e.StackTrace);}
            finally{Environment.Exit(0);}
        };
'''
def client(tmp):
    for p in (ROOT/'src').iterdir():
        if p.is_file(): shutil.copy2(p,tmp/p.name)
    if (ROOT/'src/assets/fonts').is_dir():
        shutil.copytree(ROOT/'src/assets/fonts',tmp/'assets/fonts',dirs_exist_ok=True)
    def patch(file,match,repl):
        p=tmp/file
        code=p.read_text(encoding="utf-8-sig")
        assert match in code,match
        p.write_text(code.replace(match,repl,1),encoding='utf-8')
    patch("Server.cs",'Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)','Environment.CurrentDirectory')
    patch("Server.cs",'Name=(await Get<ServerDescription>("System/Info/Public",ct)).ServerName;', 'Name=(await Get<ServerDescription>("System/Info/Public",ct)).ServerName;Name="Jellyfin";')
    patch("Luma.csproj","../.tools/mpv/","../mpv/")
    # Replace just the native OS folder picker in the disposable test build.
    # Exercise the production confirmation dialog and migration path unchanged.
    batch=tmp/'BatchDownloads.cs'
    content=batch.read_text(encoding='utf-8-sig')
    first=content.index('        var choose=SecondaryBtn("选择目录"')
    last=content.index('        choose.Name="ChooseDownloadFolder"',first)
    batch.write_text(content[:first]+'        var choose=SecondaryBtn("选择目录",()=>Confirm(Path.GetFullPath("离线 测试目录")));\n'+content[last:],encoding='utf-8')
    patch("Downloads.cs","await Transfer(job,ct).ConfigureAwait(false);",
        'while(File.Exists("batch.hold"))await Task.Delay(50,ct).ConfigureAwait(false);\n            await Transfer(job,ct).ConfigureAwait(false);')
    sync=tmp/'Sync.cs'
    sync.write_text(sync.read_text(encoding='utf-8-sig').replace('TimeSpan.FromSeconds(30)','TimeSpan.FromMilliseconds(700)').replace('Math.Min(120,timer.Interval.TotalSeconds*2)','1').replace('using var request=new HttpRequestMessage(post?', 'if(File.Exists("network.off"))throw new HttpRequestException();\n            using var request=new HttpRequestMessage(post?'),encoding='utf-8')
    patch("App.cs","public MainWindow(){","Mpv? probe;\n    public MainWindow(){")
    patch("App.cs",'Closed+=(_,_)=>{page.Cancel();',hooks+'\n        Closed+=(_,_)=>{page.Cancel();')
    patch("Player.cs",'mpv=new(screen.Handle,local?"":api.Account.Token);','mpv=new(screen.Handle,local?"":api.Account.Token);probe=mpv;')
    sp.run([str(ROOT/'.tools/dotnet.exe'),'build',str(tmp),'--source',str(ROOT/'.tools/feed')],check=True)
    return tmp/'bin/Debug/net10.0-windows/win-x64/Luma.exe'

def collect(work):
    result=(work/'result.log').read_text(encoding='utf-8')
    print(result)
    for p in work.glob('*.png'):
        if '-video' in p.name: continue
        video=p.with_name(p.stem+'-video.png')
        if video.exists():
            shot=Image.open(p)
            mpv=Image.open(video)
            print(p.name,shot.size,mpv.size)
            if 'A' in shot.getbands() and shot.getchannel('A').getextrema()[0]<255:
                shot=Image.alpha_composite(mpv.resize(shot.size).convert('RGBA'),shot.convert('RGBA'))
            else:
                shot.paste(mpv.resize((shot.width,round(mpv.height*shot.width/mpv.width))))
            shot.save(OUT/p.name)
        else: shutil.copy2(p,OUT/p.name)
    assert 'PASS' in result

# Reuse the disposable loopback configuration and API helpers, replacing only the smoke fixture and client.
with tempfile.TemporaryDirectory(prefix="visual-",dir=ROOT/'.tools',ignore_cleanup_errors=True) as td:
    gui=client(Path(td))
    code=(ROOT/'tests/local.py').read_text(encoding='utf-8')
    code=code[:code.index('CLIENT=')]+"CLIENT=gui\n"+code[code.index('opener='):]
    code=code[:code.index('    file=path/')]+"    file=prepare(path)\n"+code[code.index("    opts=dict"):]
    code=code[:code.index("    shows=work/")]+code[code.index("    for _ in range(80):",code.index("    shows=work/")):]
    code=code[:code.index('        if rows and')]+"        if len(rows)==len(titles) and all(i.get('RunTimeTicks') for i in rows): break\n"+code[code.index('        if _==10:'):]
    code=code.replace('print("Fixture ready",flush=True)','seed(rows)')
    code=code[:code.index("            if (work/'result.log'")]+'            test.check_returncode()\n            collect(work)\n'+code[code.index("        finally:"):]
    def stop_fixture():
        while not (work/'offline.request').exists():time.sleep(.1)
        api('System/Shutdown',{},True)
        proc.wait(timeout=15)
        (work/'offline.ready').touch()
    code=code.replace('            test=sp.run','            threading.Thread(target=stop_fixture,daemon=True).start()\n            test=sp.run').replace('timeout=90','timeout=240')
    code=code.replace('--verify-local','--visual').replace('?name=Luma&','?name=%E7%94%B5%E5%BD%B1%E9%A6%86&')
    exec(compile(code,'local-fixture','exec'))





