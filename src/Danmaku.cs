using System.Globalization;
using System.Net;
using System.Xml;
using Avalonia.Platform.Storage;

namespace Luma;

internal static class DanmakuSource
{
    public const int Limit=16*1024*1024;
    static readonly HttpClient client=new(new SocketsHttpHandler{
        AllowAutoRedirect=false,UseCookies=false,AutomaticDecompression=DecompressionMethods.All,
        PooledConnectionLifetime=TimeSpan.FromMinutes(5)
    });

    // Both routes are implemented by jellyfin-plugin-danmu's DanmuController.Download.
    // Never resolve a plugin-supplied URL or forward account headers across redirects.
    public static async Task<byte[]> Fetch(Account account,string id,CancellationToken ct,int seconds=12){
        ct.ThrowIfCancellationRequested();
        if(string.IsNullOrWhiteSpace(id)||id is "." or "..")throw new InvalidDataException("影片标识无效");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
        var token=timeout.Token;
        var key=Uri.EscapeDataString(id);
        var root=new Uri(account.Root);
        var header=Server.Header(account.Device,account.Token);
        for(int attempt=0;;attempt++){
            token.ThrowIfCancellationRequested();
            string route=attempt==0?$"api/danmu/{key}/raw":$"plugin/danmu/raw/{key}";
            using var request=new HttpRequestMessage(HttpMethod.Get,new Uri(root,route));
            request.Headers.Add("Authorization",header);
            using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
            if(attempt==0&&response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented)continue;
            response.EnsureSuccessStatusCode();
            if(response.Content.Headers.ContentType?.MediaType?.Equals("text/html",StringComparison.OrdinalIgnoreCase)==true)
                throw new InvalidDataException("弹幕接口返回网页，请检查登录状态及服务器地址");
            if(response.Content.Headers.ContentLength>Limit)throw new InvalidDataException("服务器弹幕超过 16 MB");
            try{await response.Content.LoadIntoBufferAsync(Limit,token).ConfigureAwait(false);}
            catch(HttpRequestException ex) when(ex.HttpRequestError==HttpRequestError.ConfigurationLimitExceeded){
                throw new InvalidDataException("服务器弹幕超过 16 MB",ex);
            }
            return await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
        }
    }
}

// Input times are video seconds, not wall time. Bottom, top and reverse
// use the same mode numbers as Bilibili XML.
internal sealed record DanmakuCue(double Time, int Mode, uint Rgb, string Text)
{
    public static DanmakuCue[] Read(string path, CancellationToken ct=default)
    {
        using var file=File.OpenRead(path);
        ct.ThrowIfCancellationRequested();
        if(file.Length>32*1024*1024)throw new InvalidDataException("弹幕文件超过 32 MB");
        var bytes=new byte[(int)file.Length];
        file.ReadExactly(bytes);
        return Read(bytes,out _,ct);
    }
    public static DanmakuCue[] Read(byte[] bytes,out bool xml,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        if(bytes.Length>32*1024*1024)throw new InvalidDataException("弹幕文件超过 32 MB");
        // Detect by content, including files with the wrong extension or a Unicode BOM.
        var span=bytes.AsSpan();
        bool le=span.StartsWith(Encoding.Unicode.Preamble);
        bool be=span.StartsWith(Encoding.BigEndianUnicode.Preamble);
        if(le||be){
            var encoding=new UnicodeEncoding(be,true,true);
            bytes=Encoding.Convert(encoding,Encoding.UTF8,bytes,2,bytes.Length-2);
            span=bytes.AsSpan();
        }
        int start=span.StartsWith(Encoding.UTF8.Preamble)?3:0;
        while(start<span.Length&&span[start] is 9 or 10 or 13 or 32)start++;
        if(start==span.Length)throw new InvalidDataException("没有找到可显示的弹幕");
        xml=span[start]=='<';
        if(!xml&&span[start]!='['&&span[start]!='{')throw new InvalidDataException("无法识别弹幕格式，请使用 XML 或 JSON");
        using var stream=new MemoryStream(bytes,start,bytes.Length-start,false);
        return Read(stream,xml,ct);
    }
    public static DanmakuCue[] Read(Stream file,bool xml,CancellationToken ct=default)
    {
        const int limit=32*1024*1024;
        if(file.Length>limit)throw new InvalidDataException("弹幕文件超过 32 MB");
        ct.ThrowIfCancellationRequested();
        var cues=new List<DanmakuCue>();
        bool ordered=true;
        static double Number(string? value)=>double.TryParse(value,NumberStyles.Float,CultureInfo.InvariantCulture,out var result)?result:double.NaN;
        static uint ColorCode(string? value)
        {
            if(string.IsNullOrWhiteSpace(value))return 0xffffff;
            bool hex=value.StartsWith('#')||value.StartsWith("0x",StringComparison.OrdinalIgnoreCase);
            if(hex)value=value[(value.StartsWith('#')?1:2)..];
            if(!hex&&uint.TryParse(value,NumberStyles.Integer,CultureInfo.InvariantCulture,out var dec))return dec&0xffffff;
            return uint.TryParse(value,NumberStyles.HexNumber,CultureInfo.InvariantCulture,out var rgb)?rgb&0xffffff:0xffffff;
        }
        void Add(double seconds, string? message, string? mode, string? color)
        {
            if(!double.IsFinite(seconds)||seconds<0||string.IsNullOrWhiteSpace(message))return;
            int type=mode?.Trim().ToLowerInvariant() switch{
                "top" or "5" or "顶部"=>5, "bottom" or "4" or "底部"=>4, "reverse" or "6"=>6,
                "7" or "8" or "9"=>-1, _=>1
            };
            if(type<0)return;
            if(cues.Count>=250000)throw new InvalidDataException("弹幕数量超过 25 万条");
            message=message.Replace('\r',' ').Replace('\n',' ').Replace('\t',' ').Trim();
            if(message.Length>240)message=message[..(char.IsHighSurrogate(message[239])?239:240)]+"…";
            if(ordered&&cues.Count>0&&cues[^1].Time>seconds)ordered=false;
            cues.Add(new(seconds,type,ColorCode(color),message));
        }
        void Packed(string p, string? text, bool acfun=false,bool bilibili=false)
        {
            var f=p.Split(',',5);
            Add(Number(f[0]),text,f.ElementAtOrDefault(acfun?2:1),f.ElementAtOrDefault(acfun?1:bilibili||f.Length>=5?3:2));
        }
        static string? Value(JsonElement entry,params ReadOnlySpan<string> fields)
        {
            foreach(var field in fields)
                if(entry.TryGetProperty(field,out var prop)&&prop.ValueKind is JsonValueKind.String or JsonValueKind.Number)return prop.ToString();
            return null;
        }
        void JsonEntry(JsonElement e)
        {
            ct.ThrowIfCancellationRequested();
            if(e.ValueKind==JsonValueKind.Array){
                if(e.GetArrayLength()==0)return;
                if(e[0].ValueKind is JsonValueKind.Array or JsonValueKind.Object or JsonValueKind.Null){
                    foreach(var child in e.EnumerateArray())JsonEntry(child);
                    return;
                }
                // Compact [seconds, text] or DPlayer [seconds, type, rgb, author, text].
                if(e.GetArrayLength()==2&&e[1].ValueKind==JsonValueKind.String)Add(Number(e[0].ToString()),e[1].GetString(),null,null);
                if(e.GetArrayLength()>=5&&e[4].ValueKind==JsonValueKind.String)Add(Number(e[0].ToString()),e[4].GetString(),e[1].ToString() switch{"1"=>"top","2"=>"bottom",var m=>m},e[2].ToString());
                return;
            }
            if(e.ValueKind!=JsonValueKind.Object)return;
            var msg=Value(e,"text","content","m","message","body","Text","Content","Message","M","danmaku","msg");
            if(Value(e,"p","P") is string p){Packed(p,msg);return;}
            if(Value(e,"c","C") is string c&&c.Contains(',')){Packed(c,msg,true);return;}
            var time=Number(Value(e,"time","t","seconds","start","startTime","timestamp","Time","StartTime"));
            if(!double.IsFinite(time))time=Number(Value(e,"progress","timeMs","time_ms","startMs","Progress","positionMs","timeOffset"))/1000;
            Add(time,msg,Value(e,"mode","type","position","Mode","Type"),Value(e,"color","rgb","Color"));
        }
        if(xml){
            using var reader=XmlReader.Create(file,new XmlReaderSettings{
                DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=limit,IgnoreComments=true
            });
            while(reader.ReadToFollowing("d")){
                ct.ThrowIfCancellationRequested();
                var p=reader.GetAttribute("p");
                if(p!=null)Packed(p,reader.ReadString(),bilibili:true);
            }
        }else{
            using var document=JsonDocument.Parse(file,new JsonDocumentOptions{AllowTrailingCommas=true,MaxDepth=24});
            var data=document.RootElement;
            for(int i=0;i<6&&data.ValueKind==JsonValueKind.Object;i++){
                bool found=false;
                foreach(var child in data.EnumerateObject()){
                    if(child.Value.ValueKind is not (JsonValueKind.Array or JsonValueKind.Object))continue;
                    if(child.Name.ToLowerInvariant() is "comments" or "danmaku" or "danmakus" or "danmus" or "danmu" or "list" or "data" or "elems" or "result" or "items" or "danmakulist"){
                        data=child.Value;found=true;break;
                    }
                }
                if(!found)break;
            }
            if(data.ValueKind==JsonValueKind.Object)JsonEntry(data);
            if(data.ValueKind==JsonValueKind.Array)
                foreach(var entry in data.EnumerateArray()){ct.ThrowIfCancellationRequested();JsonEntry(entry);}
        }
        if(cues.Count==0)throw new InvalidDataException("没有找到可显示的弹幕");
        ct.ThrowIfCancellationRequested();
        return ordered?cues.ToArray():cues.OrderBy(x=>x.Time).ToArray();
    }
}

// Every scrolling cue in a row has the same velocity. Once the tail clears
// the entrance, a new cue of that direction cannot catch up to its predecessor.
internal sealed class DanmakuRows
{
    readonly (int Mode,double End,double Release)[] lanes=new (int,double,double)[30];
    public void Reset()=>Array.Clear(lanes);
    public int Find(int rows,int mode,double at,int limit=30,bool preventOverlap=true,int sequence=0){
        int count=Math.Min(rows,limit);
        if(count<=0)return -1;
        for(int r=0;r<count;r++){
            int candidate=mode==4?rows-r-1:r;
            var previous=lanes[candidate];
            if((mode is 1 or 6 && mode==previous.Mode?previous.Release:previous.End)<=at)return candidate;
        }
        if(preventOverlap)return -1;
        return mode==4?rows-1-sequence%count:sequence%count;
    }
    public void Place(int row,int mode,double end,double release)=>lanes[row]=(mode,end,release);
}

partial class MainWindow
{
    internal static string DanmakuError(Exception error)=>error switch{
        HttpRequestException {StatusCode:System.Net.HttpStatusCode.NotFound}=>"未找到该片弹幕或弹幕接口（404），可导入本地文件",
        HttpRequestException {StatusCode:System.Net.HttpStatusCode.NotImplemented or System.Net.HttpStatusCode.MethodNotAllowed}=>"服务器不支持此弹幕接口，可导入本地文件",
        HttpRequestException {StatusCode:System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.Unauthorized}=>"无法访问弹幕，请检查登录和权限",
        HttpRequestException {StatusCode:null}=>"弹幕网络连接失败，请稍后重试",
        HttpRequestException {StatusCode:{} status}=>$"弹幕请求失败（HTTP {(int)status}）",
        OperationCanceledException=>"获取弹幕超时，请稍后重试",
        JsonException or XmlException=>"无法识别服务器弹幕格式，可导入本地文件",
        InvalidDataException invalid=>invalid.Message,
        _=>"弹幕暂不可用，可导入本地文件"
    };
    sealed class CommentLabel:Control
    {
        public readonly TranslateTransform Motion=new();
        readonly FormattedText shadow,body;
        public CommentLabel(DanmakuCue cue, Typeface face, double size)
        {
            RenderTransform=Motion;
            FormattedText Prepare(IBrush brush)=>new(cue.Text,CultureInfo.CurrentUICulture,FlowDirection.LeftToRight,face,size,brush);
            shadow=Prepare(Brushes.Black);
            body=Prepare(new SolidColorBrush(Color.FromUInt32(0xff000000|cue.Rgb)));
            Width=Math.Ceiling(body.WidthIncludingTrailingWhitespace)+5;
            Height=Math.Ceiling(body.Height)+5;
        }
        public override void Render(DrawingContext context){
            context.DrawText(shadow,new Point(1,2));context.DrawText(shadow,new Point(3,2));
            context.DrawText(shadow,new Point(2,1));context.DrawText(shadow,new Point(2,3));
            context.DrawText(body,new Point(2,2));
        }
    }

    sealed class CommentSession
    {
        sealed record Visible(DanmakuCue Cue, CommentLabel View, double End);
        readonly DanmakuRows lanes=new();
        readonly Canvas layer;
        readonly Func<double> seconds;
        readonly Func<CancellationToken,Task<byte[]>>? fetch;
        readonly Typeface typeface;
        readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromMilliseconds(25)};
        readonly List<Visible> visible=[];
        DanmakuCue[] cues=[];
        DanmakuCue[] original=[];
        CancellationTokenSource? pending,filtering;
        string source="";
        double[] heat=[];
        double heatDuration,heatDelay;
        public DanmakuFilter Filter=new();
        public bool PreventOverlap=true,ShowHeat=true;
        public int ScrollRows=30,TopRows=30,BottomRows=30,Density=120;
        int index;
        double last=double.NaN;
        bool closed,local;
        public readonly TextBlock Status=T("尚未导入弹幕",12,B("#9CA3AF"),false,2);
        public readonly ToggleSwitch Switch=new(){IsChecked=true,OnContent="",OffContent="",HorizontalAlignment=HorizontalAlignment.Right};
        public double Size=24,Rate=1,Area=.75,Delay;
        public CommentSession(Window owner,Canvas canvas,Func<double> clock,Func<CancellationToken,Task<byte[]>>? server){
            layer=canvas;seconds=clock;fetch=server;
            typeface=new Typeface(owner.FontFamily,FontStyle.Normal,FontWeight.SemiBold);
            layer.ClipToBounds=true;layer.IsHitTestVisible=false;
            layer.SizeChanged+=(_,_)=>Reset();
            layer.AttachedToVisualTree+=(_,_)=>Refresh();
            layer.DetachedFromVisualTree+=(_,_)=>{timer.Stop();Reset();};
            Switch.IsCheckedChanged+=(_,_)=>Refresh();
            timer.Tick+=(_,_)=>Tick();
            owner.Closed+=(_,_)=>{closed=true;Clear();};
        }
        void Refresh(){
            Reset();
            if(cues.Length==0||closed||Switch.IsChecked!=true||TopLevel.GetTopLevel(layer)==null)timer.Stop();
            else{timer.Start();Tick();}
        }
        public void Reset(){last=double.NaN;lanes.Reset();visible.Clear();layer.Children.Clear();}
        public void SetSource(string title){
            source=title;
            string count=original.Length==cues.Length?$"{cues.Length:N0} 条":$"{cues.Length:N0} / {original.Length:N0} 条";
            Status.Text=original.Length==0?"尚未导入弹幕":$"{count}  ·  {source}";
            ToolTip.SetTip(Status,Status.Text);
        }
        public void CancelLoad(){pending?.Cancel();pending=null;}
        public void Clear(){
            CancelLoad();filtering?.Cancel();
            original=[];cues=[];heat=[];local=false;SetSource("");
            timer.Stop();Reset();
        }
        public async Task Refilter(DanmakuFilter filter){
            Filter=filter;
            filtering?.Cancel();
            if(original.Length==0)return;
            using var change=new CancellationTokenSource();
            filtering=change;
            var input=original;
            try{
                var result=await Task.Run(()=>filter.Apply(input,change.Token),change.Token);
                if(change.IsCancellationRequested||closed)return;
                cues=result;heat=[];SetSource(source);Refresh();
            }catch(OperationCanceledException) when(change.IsCancellationRequested){}
            finally{if(filtering==change)filtering=null;}
        }
        public async Task<int> Load(string? path,bool manual=true,Func<CancellationToken,Task<byte[]>>? external=null,string? title=null,CancellationToken cancellation=default){
            if(closed||cancellation.IsCancellationRequested||(!manual&&(local||pending!=null)))return 0;
            pending?.Cancel();
            using var request=CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            pending=request;
            try{
                DanmakuCue[] parsed;
                if(path!=null)parsed=await Task.Run(()=>DanmakuCue.Read(path,request.Token),request.Token);
                else{
                    var download=external??fetch;
                    if(download==null)return 0;
                    byte[] bytes=await download(request.Token);
                    request.Token.ThrowIfCancellationRequested();
                    if(bytes.Length==0)throw new InvalidDataException("服务器没有返回弹幕");
                    parsed=await Task.Run(()=>DanmakuCue.Read(bytes,out _,request.Token),request.Token);
                }
                DanmakuFilter snapshot;
                DanmakuCue[] filtered;
                do{
                    snapshot=Filter;
                    filtered=await Task.Run(()=>snapshot.Apply(parsed,request.Token),request.Token);
                    if(closed||request.IsCancellationRequested)return 0;
                }while(snapshot!=Filter);
                filtering?.Cancel();
                original=parsed;cues=filtered;heat=[];local=path!=null||manual;
                if(manual)Switch.IsChecked=true;
                SetSource(title??(path!=null?"本地 · "+Path.GetFileName(path):"服务器"));
                Refresh();return parsed.Length;
            }catch(Exception) when(request.IsCancellationRequested){return 0;}
            finally{if(pending==request)pending=null;}
        }
        int LowerBound(double at){
            int lo=0,hi=cues.Length;
            while(lo<hi){
                int mid=lo+(hi-lo)/2;
                if(cues[mid].Time<at)lo=mid+1;
                else hi=mid;
            }
            return lo;
        }
        public double[] Heat(double duration,int buckets){
            if(!ShowHeat||Switch.IsChecked!=true||closed||cues.Length==0||!double.IsFinite(duration)||duration<=0||buckets is <=0 or >65536)return [];
            if(heat.Length==buckets&&heatDuration==duration&&heatDelay==Delay)return heat;
            var values=new double[buckets];
            int start=LowerBound(-Delay),peak=0;
            for(int i=0;i<buckets;i++){
                double boundary=i==buckets-1?Math.BitIncrement(duration-Delay):duration*((i+1d)/buckets)-Delay;
                int end=LowerBound(boundary);
                values[i]=end-start;
                peak=Math.Max(peak,end-start);
                start=end;
            }
            if(peak==0)return [];
            for(int i=0;i<buckets;i++)values[i]/=peak;
            heatDuration=duration;heatDelay=Delay;
            return heat=values;
        }
        void Tick(){
            var time=seconds()-Delay;
            double width=layer.Bounds.Width,height=layer.Bounds.Height;
            if(!double.IsFinite(time)||width<=16||height<10){
                if(!double.IsNaN(last))Reset();
                return;
            }
            if(time==last)return;
            double line=Math.Ceiling(Size*1.55)+5;
            int rows=Math.Clamp((int)((height-16)*Area/line),1,30);
            double speed=Math.Max(width/7,120)*Rate;
            if(double.IsNaN(last)||time<last||time-last>.65){
                Reset();
                index=LowerBound(time-14/Rate);
            }
            last=time;
            for(int i=visible.Count-1;i>=0;i--){
                if(visible[i].End>time)continue;
                layer.Children.Remove(visible[i].View);
                visible.RemoveAt(i);
            }
            // Keep seek reconstruction bounded even on dense files. Uniform pixel
            // velocity prevents a short message from passing a longer predecessor.
            if(index+600<cues.Length&&cues[index+600].Time<=time)
                index=Math.Max(0,LowerBound(Math.BitIncrement(time))-600);
            int measured=0;
            for(;index<cues.Length&&cues[index].Time<=time;index++){
                if(visible.Count>=Density||measured>=60){
                    index=LowerBound(Math.BitIncrement(time));
                    break;
                }
                var cue=cues[index];
                bool fixedRow=cue.Mode is 4 or 5;
                if(fixedRow&&time-cue.Time>=4/Rate)continue;
                if(!fixedRow&&speed*(time-cue.Time)>=2*width)continue;
                // Reserve half the measurement budget for cues still entering the viewport.
                if(!fixedRow&&measured>=30&&speed*(time-cue.Time)>=width)continue;
                int limit=cue.Mode switch{4=>BottomRows,5=>TopRows,_=>ScrollRows};
                int row=lanes.Find(rows,cue.Mode,cue.Time,limit,PreventOverlap,index);
                if(row<0)continue;
                measured++;
                var view=new CommentLabel(cue,typeface,Size);
                if(view.Width>width-16){
                    var scale=(width-16)/view.Width;
                    if(scale<=0)continue;
                    view=new CommentLabel(cue,typeface,Size*scale);
                }
                var end=cue.Time+(fixedRow?4/Rate:(width+view.Width)/speed);
                if(end<=time)continue;
                layer.Children.Add(view);Canvas.SetTop(view,8+row*line);
                lanes.Place(row,cue.Mode,end,cue.Time+(view.Width+24)/speed);
                visible.Add(new(cue,view,end));
            }
            foreach(var v in visible){
                double offset=(time-v.Cue.Time)*speed;
                v.View.Motion.X=v.Cue.Mode switch{
                    4 or 5=>(width-v.View.Width)/2,6=>offset-v.View.Width,_=>width-offset
                };
            }
        }
    }

    static Task<int> LoadDanmaku(Canvas layer,string filePath)=>((CommentSession)layer.Tag!).Load(filePath);
    static Task<int> LoadServerDanmaku(Canvas layer)=>((CommentSession)layer.Tag!).Load(null,false);
    static Task<int> LoadExternalDanmaku(Canvas layer,Func<CancellationToken,Task<byte[]>> fetch,string source,bool manual=true,CancellationToken cancellation=default)
        =>((CommentSession)layer.Tag!).Load(null,manual,fetch,source,cancellation);
    static double[] DanmakuHeat(Canvas layer,double duration,int buckets)=>(layer.Tag as CommentSession)?.Heat(duration,buckets)??[];
    static void CancelDanmakuLoad(Canvas layer)=>(layer.Tag as CommentSession)?.CancelLoad();
    static void SetDanmakuSource(Canvas layer,string source)=>(layer.Tag as CommentSession)?.SetSource(source);
    static void ClearDanmaku(Canvas layer)=>(layer.Tag as CommentSession)?.Clear();

    Control DanmakuSettings(Window owner,Canvas layer,Func<double> seconds,Action<string> feedback,
        Func<CancellationToken,Task<byte[]>>? fetch=null,Action<StackPanel>? insertSources=null){
        var state=new CommentSession(owner,layer,seconds,fetch);
        layer.Tag=state;
        state.Switch.IsChecked=vm.Db.Get("danmaku:enabled","1")=="1";
        state.Switch.IsCheckedChanged+=(_,_)=>vm.Db.Put("danmaku:enabled",state.Switch.IsChecked==true?"1":"0");
        var import=new MotionButton(this){
            Name="ImportDanmaku",Content="本地导入",
            FontSize=12,FontWeight=FontWeight.Medium,
            Background=B("#F4F5F7"),Foreground=B("#0B0C0F"),
            BorderThickness=new(0),CornerRadius=new(7),Padding=new(9,5),
            Cursor=new Cursor(StandardCursorType.Hand)
        };
        import.Classes.Add("luma-btn-hero");
        import.Click+=async(_,_)=>{
            import.IsEnabled=false;
            try{
                var files=await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions{
                    Title="选择本地弹幕",AllowMultiple=false,
                    FileTypeFilter=[new FilePickerFileType("XML 或 JSON 弹幕"){Patterns=["*.xml","*.json"]}]
                });
                if(files.FirstOrDefault()?.TryGetLocalPath() is not string file)return;
                int count=await LoadDanmaku(layer,file);
                if(count>0)feedback($"已加载 {count:N0} 条弹幕");
            }
            catch(Exception ex){
                var message=ex is InvalidDataException?ex.Message:
                    ex is JsonException or XmlException?"无法解析，请检查 XML 或 JSON 格式":"无法读取弹幕文件";
                feedback(message);
            }finally{import.IsEnabled=true;}
        };
        var server=new MotionButton(this){
            Name="ServerDanmaku",Content="服务器",IsVisible=fetch!=null,
            FontSize=12,FontWeight=FontWeight.Medium,
            Background=B("#1AFFFFFF"),Foreground=B("#E5E7EB"),
            BorderBrush=B("#20FFFFFF"),BorderThickness=new(1),
            CornerRadius=new(7),Padding=new(9,5),
            Cursor=new Cursor(StandardCursorType.Hand)
        };
        server.Classes.Add("luma-btn");
        server.Click+=async(_,_)=>{
            server.IsEnabled=false;
            try{
                int count=await state.Load(null);
                if(count>0)feedback($"已加载 {count:N0} 条弹幕");
            }catch(Exception ex){
                feedback(DanmakuError(ex));
            }finally{server.IsEnabled=true;}
        };
        var clear=new MotionButton(this){
            Content="清空",FontSize=12,FontWeight=FontWeight.Medium,
            Background=B("#1AFFFFFF"),Foreground=B("#E5E7EB"),
            BorderBrush=B("#20FFFFFF"),BorderThickness=new(1),
            CornerRadius=new(7),Padding=new(9,5),
            Cursor=new Cursor(StandardCursorType.Hand)
        };
        clear.Classes.Add("luma-btn");
        clear.Click+=(_,_)=>ClearDanmaku(layer);
        var divider=new Border{Height=1,Background=B("#14FFFFFF"),Margin=new(0,4,0,2)};
        var actionRow=Row(6,import,server,clear);
        var layout=Stack(6,Pair(T("弹幕设置",13.5,Brushes.White,true),state.Switch),
            state.Status,actionRow);
        insertSources?.Invoke(layout);
        layout.Children.Add(divider);
        Slider Scale(string label,string key,int min,int max,int start,Func<int,string> describe,Action<int> apply){
            var pref="danmaku:"+key;
            var value=int.TryParse(vm.Db.Get(pref),out int v)?Math.Clamp(v,min,max):start;
            var output=T(describe(value),12.5,B("#E5E7EB"));
            output.FontFamily="Segoe UI";
            output.TextAlignment=TextAlignment.Right;
            var slider=new Slider{Name="Danmaku_"+key,Minimum=min,Maximum=max,Value=value,TickFrequency=1,IsSnapToTickEnabled=true,Height=26,VerticalAlignment=VerticalAlignment.Center,Foreground=Accent};
            apply(value);
            slider.ValueChanged+=(_,e)=>{
                var newValue=(int)Math.Round(e.NewValue);
                if(value==newValue)return;
                value=newValue;apply(value);
                output.Text=describe(value);
                vm.Db.Put(pref,value.ToString(CultureInfo.InvariantCulture));
                state.Reset();
            };
            layout.Children.Add(Stack(0,Pair(T(label,13,B("#E5E7EB")),output),slider));
            return slider;
        }
        void Option(string label,string key,bool initial,Action<bool> apply){
            string pref="danmaku:"+key;
            var check=new CheckBox{Name="Danmaku_"+key,Content=label,Foreground=B("#E5E7EB"),FontSize=13,
                IsChecked=vm.Db.Get(pref,initial?"1":"0")=="1"};
            apply(check.IsChecked==true);
            check.IsCheckedChanged+=(_,_)=>{
                bool value=check.IsChecked==true;
                vm.Db.Put(pref,value?"1":"0");apply(value);state.Reset();
            };
            layout.Children.Add(check);
        }
        var offset=Scale("时间偏移","offset",-600,600,0,v=>$"{v*.5:+0.#;-0.#;0} 秒",v=>state.Delay=v*.5);
        Button Adjust(string label,int delta){
            var button=new MotionButton(this){Content=label,FontSize=12,Background=B("#1AFFFFFF"),Foreground=B("#E5E7EB"),
                CornerRadius=new(6),Padding=new(10,5),Cursor=new Cursor(StandardCursorType.Hand)};
            button.Classes.Add("luma-btn");
            button.Click+=(_,_)=>offset.Value=delta==0?0:Math.Clamp(offset.Value+delta,offset.Minimum,offset.Maximum);
            return button;
        }
        layout.Children.Add(Row(6,Adjust("提前 0.5 秒",-1),Adjust("重置",0),Adjust("延后 0.5 秒",1)));
        Option("时间轴热力图","heat",true,v=>state.ShowHeat=v);
        layout.Children.Add(T("显示与排布",13.5,Brushes.White,true));
        Scale("不透明度","alpha",1,10,9,v=>$"{v*10}%",v=>layer.Opacity=v*.1);
        Scale("字号","size",14,48,24,v=>$"{v}",v=>state.Size=v);
        Scale("速度","speed",2,10,4,v=>$"{v*.25:0.##}×",v=>state.Rate=v*.25);
        Scale("显示区域","area",1,4,3,v=>$"{v*25}%",v=>state.Area=v*.25);
        Scale("同屏密度","density",1,120,120,v=>$"最多 {v} 条",v=>state.Density=v);
        Option("防止弹幕重叠","overlap",true,v=>state.PreventOverlap=v);
        static string Rows(int value)=>value switch{0=>"隐藏",30=>"自动",_=>$"最多 {value} 行"};
        Scale("滚动弹幕","scroll",0,30,30,Rows,v=>state.ScrollRows=v);
        Scale("顶部弹幕","top",0,30,30,Rows,v=>state.TopRows=v);
        Scale("底部弹幕","bottom",0,30,30,Rows,v=>state.BottomRows=v);
        layout.Children.Add(T("内容筛选",13.5,Brushes.White,true));
        var script=new ComboBox{Name="Danmaku_script",ItemsSource=new[]{"保留原文","转为简体","转为繁体"},
            SelectedIndex=int.TryParse(vm.Db.Get("danmaku:script"),out int lang)?Math.Clamp(lang,0,2):0,
            MinWidth=132,CornerRadius=new(7),Padding=new(10,5),FontSize=12.5};
        layout.Children.Add(Pair(T("简繁转换",13,B("#E5E7EB")),script));
        var words=new TextBox{Name="Danmaku_words",Text=vm.Db.Get("danmaku:words"),MaxLength=1024,
            Watermark="多个词用逗号分隔",FontSize=12.5,CornerRadius=new(7),Padding=new(9,6)};
        state.Filter=new(words.Text??"",script.SelectedIndex,vm.Db.Get("danmaku:dedup")=="1");
        async Task Apply(DanmakuFilter filter){
            if(filter==state.Filter)return;
            try{await state.Refilter(filter);}
            catch(ArgumentException){feedback("当前系统无法转换简繁，请选择保留原文");}
        }
        script.SelectionChanged+=(_,_)=>{
            if(script.SelectedIndex<0)return;
            vm.Db.Put("danmaku:script",script.SelectedIndex.ToString(CultureInfo.InvariantCulture));
            _=Apply(state.Filter with{Script=script.SelectedIndex});
        };
        Option("合并 10 秒内的重复弹幕","dedup",false,v=>_=Apply(state.Filter with{Deduplicate=v}));
        void SaveWords(){
            var text=words.Text??"";
            if(text==state.Filter.Blocked)return;
            vm.Db.Put("danmaku:words",text);
            _=Apply(state.Filter with{Blocked=text});
        }
        words.LostFocus+=(_,_)=>SaveWords();
        words.KeyDown+=(_,e)=>{if(e.Key==Key.Enter){SaveWords();e.Handled=true;}};
        layout.Children.Add(T("屏蔽词 · 回车保存",13,B("#E5E7EB")));
        layout.Children.Add(words);
        layout.Margin=new(2,0,10,8);
        var panel=new ScrollViewer{Content=layout,Width=318,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,VerticalAlignment=VerticalAlignment.Top};

        return panel;
    }
}
