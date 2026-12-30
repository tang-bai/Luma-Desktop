using System.Globalization;
using Avalonia.Automation;

namespace Luma;

partial class MainWindow
{
    sealed record PlayerRange(string Name,string Label,string Property,
        double Min,double Max,double Step,double Default=0,string Unit="")
    {
        public string Format(double value)=>value.ToString("0.###",CultureInfo.InvariantCulture);
        public double Bound(double value)=>Math.Round(Math.Clamp(value,Min,Max),3);
    }

    static readonly PlayerRange[] PlayerRanges=[
        new("Brightness","亮度","brightness",-100,100,1),
        new("Contrast","对比度","contrast",-100,100,1),
        new("Saturation","饱和度","saturation",-100,100,1),
        new("AudioDelay","音频延迟","audio-delay",-5,5,.05,0," 秒"),
        new("SubtitleDelay","字幕延迟","sub-delay",-10,10,.1,0," 秒"),
        new("SubtitleScale","字幕缩放","sub-scale",.5,3,.05,1,"×"),
        new("SubtitlePosition","字幕位置","sub-pos",0,100,1,100,"%"),
        new("SubtitleOutline","描边粗细","sub-outline-size",0,6,.05,1.65)
    ];
    static readonly (string Label,string Value)[] AspectChoices=[
        ("自动适应","-2"),("裁切填满","crop"),("拉伸铺满","stretch"),
        ("16 : 9","16:9"),("4 : 3","4:3"),("21 : 9","21:9"),("2.35 : 1","2.35")
    ];
    static readonly (string Label,string Value)[] TextColors=[
        ("白色","#FFFFFF"),("暖黄","#FFE286"),("青色","#83F5EF"),
        ("粉色","#FFB1C4"),("浅绿","#A3F293"),("淡紫","#D6BEFF")
    ];
    string PlayerKey(string key)=>"player:"+Api.Account.Key+":"+key;
    double PlayerValue(PlayerRange r){
        var value=vm.Db.Get(PlayerKey(r.Property));
        return double.TryParse(value,CultureInfo.InvariantCulture,out var n)&&double.IsFinite(n)?r.Bound(n):r.Default;
    }
    string PlayerChoice(string key,(string Label,string Value)[] choices){
        var value=vm.Db.Get(PlayerKey(key));
        return choices.Any(x=>x.Value==value)?value:choices[0].Value;
    }
    static void SetAspect(Action<string,string> set,string aspect){
        set("keepaspect",aspect=="stretch"?"no":"yes");
        set("panscan",aspect=="crop"?"1":"0");
        set("video-aspect-override",aspect is "crop" or "stretch"?"-2":aspect);
    }

    void ApplyPlaybackOptions(Action<string,string> set){
        SetAspect(set,PlayerChoice("aspect",AspectChoices));
        set("sub-ass-override",vm.Db.Get(PlayerKey("override"))=="force"?"force":"scale");
        set("sub-color",PlayerChoice("sub-color",TextColors));
        foreach(var range in PlayerRanges)set(range.Property,range.Format(PlayerValue(range)));
    }

    Control PlaybackOptions(Action<string,string> set){
        var host=new ScrollViewer{Width=318,MaxHeight=590,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        var content=Stack(6);
        content.Margin=new(2,0,10,8);
        host.Content=content;

        var reset=new MotionButton(this){
            Name="ResetPlaybackOptions",Content="恢复默认",
            FontSize=12,FontWeight=FontWeight.Medium,
            Background=B("#1AFFFFFF"),Foreground=B("#E5E7EB"),
            BorderBrush=B("#20FFFFFF"),BorderThickness=new(1),
            CornerRadius=new(7),Padding=new(10,5),
            Cursor=new Cursor(StandardCursorType.Hand)
        };
        reset.Classes.Add("luma-btn");
        TextBlock SectionHeader(string label,double top=10){
            var text=T(label,12,B("#D1D5DB"),false,1,FontWeight.SemiBold);
            text.LetterSpacing=0.6;
            text.Margin=new(0,top,0,2);
            return text;
        }
        Border SectionDivider()=>new(){
            Height=1,Background=B("#14FFFFFF"),Margin=new(0,6,0,0)
        };
        var title=Pair(SectionHeader("画面",0),reset);
        title.Margin=new(0,0,0,2);

        void Build(){
            content.Children.Clear();
            content.Children.Add(title);
            var aspect=PlayerChoice("aspect",AspectChoices);
            var ratio=new ComboBox{
                ItemsSource=AspectChoices.Select(x=>x.Label).ToArray(),
                SelectedIndex=Array.FindIndex(AspectChoices,x=>x.Value==aspect),
                MinWidth=144,CornerRadius=new(7),Padding=new(10,5),FontSize=12.5,
                HorizontalAlignment=HorizontalAlignment.Right
            };
            AutomationProperties.SetName(ratio,"画面比例");
            ratio.SelectionChanged+=(_,_)=>{
                if(ratio.SelectedIndex<0)return;
                var value=AspectChoices[ratio.SelectedIndex].Value;
                vm.Db.Put(PlayerKey("aspect"),value);
                SetAspect(set,value);
            };
            content.Children.Add(Pair(T("画面比例",13,B("#E5E7EB")),ratio));
            foreach(var range in PlayerRanges){
                if(range.Property=="audio-delay"){
                    content.Children.Add(SectionDivider());
                    content.Children.Add(SectionHeader("同步",6));
                    content.Children.Add(T("负值提前，正值推迟",11.5,B("#9CA3AF")));
                }
                if(range.Property=="sub-scale"){
                    content.Children.Add(SectionDivider());
                    content.Children.Add(SectionHeader("字幕",6));
                }
                var readout=T("",12.5,B("#E5E7EB"));
                readout.FontFamily="Segoe UI";
                readout.Width=56;
                readout.TextAlignment=TextAlignment.Right;
                readout.HorizontalAlignment=HorizontalAlignment.Right;
                var slider=new Slider{
                    Name=range.Name,Minimum=range.Min,Maximum=range.Max,Value=PlayerValue(range),
                    SmallChange=range.Step,LargeChange=range.Step*5,TickFrequency=range.Step,
                    IsSnapToTickEnabled=true,Height=26,VerticalAlignment=VerticalAlignment.Center,
                    Foreground=Accent
                };
                AutomationProperties.SetName(slider,range.Label);
                string Display(double value)=>range.Format(value)+range.Unit;
                readout.Text=Display(slider.Value);
                slider.ValueChanged+=(_,_)=>{
                    var value=range.Bound(slider.Value);
                    readout.Text=Display(value);
                    var raw=range.Format(value);
                    set(range.Property,raw);
                    vm.Db.Put(PlayerKey(range.Property),raw);
                };
                var line=Pair(T(range.Label,13,B("#E5E7EB")),Pair(slider,readout,"*,56"),"64,*");
                line.MinHeight=28;
                content.Children.Add(line);
            }
            var swatches=Row(6);
            swatches.VerticalAlignment=VerticalAlignment.Center;
            var selected=PlayerChoice("sub-color",TextColors);
            var rings=new List<Border>();
            void Highlight(){
                for(int k=0;k<rings.Count;k++)
                    rings[k].BorderBrush=TextColors[k].Value==selected?Brushes.White:Brushes.Transparent;
            }
            foreach(var (name,color) in TextColors){
                var dot=new Button{
                    Width=22,Height=22,Padding=default,CornerRadius=new(11),
                    HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,
                    UseLayoutRounding=false,
                    Background=B(color),BorderThickness=new(0),
                    Cursor=new Cursor(StandardCursorType.Hand),
                    Template=new Avalonia.Controls.Templates.FuncControlTemplate<Button>((button,_)=>new Border{
                        CornerRadius=new(11),
                        Background=button.Background
                    })
                };
                dot.Click+=(_,_)=>{
                    selected=color;
                    vm.Db.Put(PlayerKey("sub-color"),color);
                    set("sub-color",color);
                    Highlight();
                };
                AutomationProperties.SetName(dot,name);ToolTip.SetTip(dot,name);
                var ring=new Border{
                    Width=28,Height=28,CornerRadius=new(14),
                    BorderThickness=new(1.5),UseLayoutRounding=false,
                    Child=dot
                };
                rings.Add(ring);
                swatches.Children.Add(ring);
            }
            Highlight();
            var colorRow=Pair(T("字幕颜色",13,B("#E5E7EB")),swatches);
            colorRow.Margin=new(0,4,0,2);
            content.Children.Add(colorRow);
            var force=new CheckBox{
                Content="覆盖 ASS 字幕原有样式",FontSize=12.5,Foreground=B("#D1D5DB"),
                Margin=new(0,2,0,2),
                IsChecked=vm.Db.Get(PlayerKey("override"))=="force"
            };
            force.IsCheckedChanged+=(_,_)=>{
                var value=force.IsChecked==true?"force":"scale";
                vm.Db.Put(PlayerKey("override"),value);
                set("sub-ass-override",value);
            };
            content.Children.Add(force);
            var footnote=T("设置按账户保存。图片字幕不支持文字样式。",11.5,B("#9CA3AF"),false,2);
            footnote.Margin=new(0,2,0,4);
            content.Children.Add(footnote);
        }
        reset.Click+=(_,_)=>{
            foreach(var range in PlayerRanges)vm.Db.Put(PlayerKey(range.Property),range.Format(range.Default));
            vm.Db.Put(PlayerKey("override"),"scale");
            vm.Db.Put(PlayerKey("aspect"),AspectChoices[0].Value);
            vm.Db.Put(PlayerKey("sub-color"),TextColors[0].Value);
            ApplyPlaybackOptions(set);
            Build();
            host.Offset=default;
        };
        Build();
        return host;
    }
}
