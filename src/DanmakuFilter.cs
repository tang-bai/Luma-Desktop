using System.Buffers;
using System.Runtime.InteropServices;

namespace Luma;

// Immutable snapshot so an in-flight parse never reads UI controls or a changing filter.
internal sealed record DanmakuFilter(string Blocked="",int Script=0,bool Deduplicate=false)
{
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int LCMapStringEx(string locale,uint flags,string text,int length,
        [Out] char[] output,int capacity,nint version,nint reserved,nint sortHandle);

    string ConvertScript(string text){
        const uint simplified=0x02000000,traditional=0x04000000;
        if(Script==0||text.Length==0)return text;
        var output=ArrayPool<char>.Shared.Rent(text.Length*2);
        try{
            int size=LCMapStringEx(Script==1?"zh-CN":"zh-TW",Script==1?simplified:traditional,
                text,text.Length,output,output.Length,0,0,0);
            return size==0||text.AsSpan().SequenceEqual(output.AsSpan(0,size))?text:new string(output,0,size);
        }finally{ArrayPool<char>.Shared.Return(output);}
    }

    public DanmakuCue[] Apply(DanmakuCue[] input,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(input.Length==0||(!Deduplicate&&Script==0&&string.IsNullOrWhiteSpace(Blocked)))return input;
        var words=Blocked.Split([',','，','、','\r','\n',';','；'],StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)
            .Select(ConvertScript).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var matcher=words.Length==0?null:SearchValues.Create(words,StringComparison.OrdinalIgnoreCase);
        var recent=Deduplicate?new Dictionary<string,double>(StringComparer.OrdinalIgnoreCase):null;
        var result=new List<DanmakuCue>(input.Length);
        foreach(var cue in input){
            token.ThrowIfCancellationRequested();
            string text=ConvertScript(cue.Text);
            if(matcher!=null&&text.AsSpan().ContainsAny(matcher))continue;
            if(recent!=null){
                if(recent.TryGetValue(text,out double last)&&cue.Time-last<10)continue;
                recent[text]=cue.Time;
            }
            result.Add(text==cue.Text?cue:cue with{Text=text});
        }
        return result.ToArray();
    }
}
