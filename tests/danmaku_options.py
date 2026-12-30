"""Run the existing isolated danmaku fixtures plus player-specific checks."""
import danmaku


EXTRA = r'''
partial class MainWindow {
    static void VerifyOptions(){
        static void Check(bool ok,string message){
            if(!ok)throw new Exception(message);
        }
        static void Wait(Task job){
            var sw=Stopwatch.StartNew();
            while(!job.IsCompleted&&sw.ElapsedMilliseconds<5000){
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(1);
            }
            Check(job.IsCompleted,"operation timed out");
            job.GetAwaiter().GetResult();
        }
        var owner=new MainWindow();
        var canvas=new Canvas();
        var panel=new StackPanel();
        owner.DanmakuSettings(owner,canvas,()=>2,_=>{},null,p=>panel=p);
        Check(panel.Children.Count>10,"source insertion");
        var state=(CommentSession)canvas.Tag!;
        var bytes="""[[0,"歡迎"],[1,"欢迎"],[2,"ABC剧透"],[4,"画面"],[10,"欢迎"],[20,"end"]]"""u8.ToArray();
        Task<int> Load(string source,bool manual=true)=>LoadExternalDanmaku(canvas,_=>Task.FromResult(bytes),source,manual);
        var load=Load("fixture · 01");
        Wait(load);
        Check(load.Result==6&&state.Status.Text!.Contains("fixture · 01"),"source");
        Check(DanmakuHeat(canvas,20,4).SequenceEqual(new[]{1d,0,.25,.25}),"heat");
        var heat=DanmakuHeat(canvas,20,4);
        Check(ReferenceEquals(heat,DanmakuHeat(canvas,20,4)),"cached heat");
        SetDanmakuSource(canvas,"test");
        Check(state.Status.Text!.Contains("test")&&ReferenceEquals(heat,DanmakuHeat(canvas,20,4)),"rename");
        state.Delay=5;
        Check(DanmakuHeat(canvas,20,4).SequenceEqual(new[]{0d,1,0,.25}),"heat delay");
        state.Delay=0;
        state.Switch.IsChecked=false;
        Check(DanmakuHeat(canvas,20,4).Length==0,"disabled");
        state.Switch.IsChecked=true;
        state.ShowHeat=false;
        Check(DanmakuHeat(canvas,20,4).Length==0,"no heat");
        state.ShowHeat=true;
        Wait(state.Refilter(new("aBc，spoiler",1,true)));
        Check(state.cues.Length==4&&state.cues[0].Text=="欢迎"&&state.Status.Text!.Contains("4 / 6"),"blocked, dedup, simplify");
        Wait(state.Refilter(new("欢迎",2)));
        Check(state.cues.Length==3&&state.cues[1].Text=="畫面","traditional, blocked script");
        Wait(state.Refilter(new()));
        Check(state.cues.Length==6,"unfilter");
        var pending=LoadExternalDanmaku(canvas,async ct=>{await Task.Delay(5000,ct);return bytes;},"late");
        CancelDanmakuLoad(canvas);Wait(pending);
        Check(pending.Result==0&&state.Status.Text!.Contains("test")&&state.cues.Length==6,"preserve on cancellation");
        var auto=Load("automatic",false);Wait(auto);
        Check(auto.Result==0&&state.Status.Text!.Contains("test"),"manual source priority");
        var rows=new DanmakuRows();
        rows.Place(0,1,8,2);
        Check(rows.Find(10,1,1,1)==-1&&rows.Find(10,1,1,1,false)==0&&rows.Find(10,4,1,0,false)==-1,"overlap");
        Check(rows.Find(10,4,1,2)==9&&rows.Find(10,5,1,2)==1,"row bands");
        canvas.Measure(new Size(1920,1080));
        canvas.Arrange(new Rect(0,0,1920,1080));
        state.Density=1;
        state.Tick();
        Check(canvas.Children.Count==1,"density");
        state.ScrollRows=0;state.Reset();state.Tick();
        Check(canvas.Children.Count==0,"hide scroll");
        var slider=panel.Children.OfType<StackPanel>().SelectMany(s=>s.Children).OfType<Slider>().Single(s=>s.Name=="Danmaku_offset");
        slider.Value=-6;
        panel.Children.OfType<CheckBox>().Single(c=>c.Name=="Danmaku_overlap").IsChecked=false;
        var other=new Canvas();
        owner.DanmakuSettings(owner,other,()=>0,_=>{});
        var restored=(CommentSession)other.Tag!;
        Check(!restored.PreventOverlap&&restored.Delay==-3,"saved settings");
        ClearDanmaku(canvas);
        Check(DanmakuHeat(canvas,20,4).Length==0,"cleared");
        owner.Close();
        Console.WriteLine("PASS script conversion, blocking, deduplication, refilter, heat, cancellation, manual priority, source, rows, density, saved settings");
    }
}
'''


if __name__ == '__main__':
    danmaku.CHECK = danmaku.CHECK.replace("var owner=new Window();", "VerifyOptions();var owner=new Window();") + EXTRA
    danmaku.run()
