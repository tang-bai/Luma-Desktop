"""SQLite matching and cache regression tests, temporary database, no HTTP requests."""
from pathlib import Path
import shutil
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
CHECK = r'''
global using System.Text;
using Microsoft.Data.Sqlite;
using S=Luma.DandanStore;

namespace Luma;
static class Store {public static readonly string Dir=Path.Combine(AppContext.BaseDirectory,"profile");}
record Item(string Name,string Type,string? SeriesName=null,int? IndexNumber=null,int? ParentIndexNumber=null,
    int? ProductionYear=null,string? OriginalTitle=null);

static class Program
{
    static void Check(bool ok,string name){
        if(!ok)throw new InvalidOperationException(name);
    }
    static void Match(){
        var film=new Item("流浪地球","Movie",ProductionYear:2019,OriginalTitle:"The Wandering Earth");
        DandanAnime[] films=[new(1,film.Name,"电影",2018),new(2,film.Name,"电影",2019),
            new(3,film.Name,"TV",2019),new(4,film.Name)];
        Check(S.ChooseAnime(film,films)?.Id==2,"year and type");
        Check(S.ChooseAnime(film with{ProductionYear=null},films)==null,"same title ambiguous");
        Check(S.ChooseAnime(film,[new(1,"流浪地球 2")])==null,"sequel");
        Check(S.ChooseAnime(film,[new(2,"The Wandering Earth (2019)")])?.Id==2,"original title");
        Check(S.ChooseAnime(film,[new(1,film.Name,"电影",2020)])==null,"wrong release");
        Check(S.ChooseEpisode(film,[new(1,"正片","1"),new(2,"预告片","PV")])?.Id==1,"movie");
        Check(S.ChooseEpisode(film,[new(1,"上"),new(2,"下")])==null,"split movie");
        Check(S.ChooseEpisode(film,[new(2,"片段","SP1")])==null,"special movie");
        Check(S.ChooseEpisode(film,[new(2,"预告片","1")])==null,"trailer");
        var episode=new Item("夜空","Episode","Star Show",2,2,2023);
        DandanAnime[] anime=[new(4,"Star Show",Year:2023),new(5,"Star Show 第二季",Year:2023)];
        Check(S.Query(episode)=="Star Show"&&S.Query(episode with{SeriesName="Star Show 第2季"})=="Star Show","query");
        Check(S.ChooseAnime(episode,anime)?.Id==5,"season two");
        Check(S.ChooseAnime(episode,[new(6,"Star Show S02")])?.Id==6,"S02");
        Check(S.ChooseAnime(episode,[anime[0]])==null,"no default to first season");
        Check(S.ChooseAnime(episode with{ParentIndexNumber=1},anime)?.Id==4,"season one");
        Check(S.ChooseAnime(episode with{ParentIndexNumber=0},anime)==null,"season zero");
        DandanEpisode[] eps=[new(10,"12","12"),new(11,"SP2","SP02"),new(12,"第2话 夜空","02"),new(13,"S01E02")];
        Check(S.ChooseEpisode(episode,eps)?.Id==12,"episode index");
        Check(S.ChooseEpisode(episode with{ParentIndexNumber=0},eps)==null,"specials");
        Check(S.ChooseEpisode(episode,[new(1,"S02E02")])?.Id==1,"episode code");
        Check(S.ChooseEpisode(episode,[new(1,"S01E02","2")])==null,"wrong season");
        Check(S.ChooseEpisode(episode,[new(1,"第3话","2")])==null,"conflicting numbers");
        Check(S.ChooseEpisode(episode,[new(1,"特别篇·夜空","2")])==null,"special title");
        Check(S.ChooseEpisode(episode,[new(1,"第2话"),new(2,"EP02")])==null,"episode ambiguity");
        Check(S.ChooseEpisode(episode,[new(1,"夜空","2.5")])==null,"decimal");
        Check(S.ChooseEpisode(episode,[new(1,"第2集")])?.Id==1,"title fallback");
        Check(S.ChooseEpisode(episode,[new(1,"第3集")])==null,"no array index fallback");
    }
    static async Task Main(){
        Match();
        string a="one",b="two",root="https://media.test/prefix",other=root+"/alt",item="id'电影";
        var match=new DandanMatch(100,"电影",12345678911,"正片");
        await S.Remember(a,root,item,match);
        Check(await S.Find(a,root+"/",item)==match,"persist");
        Check(await S.Find(a,root,item+"2")==null&&await S.Find(b,root,item)==null&&await S.Find(a,other,item)==null,"match isolation");
        await S.Remember(a,root,item,null);
        Check(await S.Find(a,root,item)==null,"forget");
        await S.Remember(a,root,item,match);
        await S.Remember(b,root,item,match);
        await S.Write(a,root,5,false,[1,2,3]);
        Check(await S.Read(a,root,5,true)==null&&await S.Read(b,root,5,false)==null&&await S.Read(a,other,5,false)==null,"payload isolation");
        await S.Write(a,root,5,true,[4,5]);
        await S.Write(a,root,5,false,[3,2,1]);
        await S.Write(b,root,5,false,[1]);
        Check(await S.Stats(a)==(5,2,1)&&(await S.Read(a,root,5,false))!.SequenceEqual(new byte[]{3,2,1}),"replace");
        await S.Write(a,root,5,true,new byte[16*1024*1024+1]);
        Check(await S.Stats(a)==(5,2,1),"oversize");
        using(var db=new SqliteConnection("Data Source="+Path.Combine(Store.Dir,"dandan.db")+";Pooling=False")){
            db.Open();
            using var cmd=db.CreateCommand();
            cmd.CommandText="UPDATE comments SET written=0 WHERE related=1";
            cmd.ExecuteNonQuery();
        }
        Check(await S.Read(a,root,5,true)==null&&await S.Stats(a)==(3,1,1),"expiry");
        await S.Clear(a,false);
        Check(await S.Stats(a)==(0,0,1)&&await S.Find(a,root,item)==match,"keep matches");
        await Task.WhenAll(Enumerable.Range(1,260).Select(i=>S.Write(a,root,i,false,[(byte)i])));
        Check(await S.Stats(a)==(256,256,1)&&await S.Read(a,root,1,false)==null,"concurrent count limit");
        await S.Clear(a,false);
        var payload=new byte[16*1024*1024];
        foreach(var i in Enumerable.Range(1,5))await S.Write(a,root,i,false,payload);
        Check(await S.Stats(a)==(64L*1024*1024,4,1)&&await S.Read(a,root,1,false)==null,"byte limit");
        await S.Clear(a,true);
        Check(await S.Stats(a)==(0,0,0)&&await S.Stats(b)==(1,1,1),"clear isolation");
        Check(new FileInfo(Path.Combine(Store.Dir,"dandan.db")).Length<1024*1024,"free disk pages");
        Console.WriteLine("PASS matching, isolation, remember/forget, expiry, 260 concurrent writes, count and byte eviction, clear, disk reclamation");
    }
}
'''


def run():
    with tempfile.TemporaryDirectory(dir=ROOT / '.tools', ignore_cleanup_errors=True) as tmp:
        work = Path(tmp)
        shutil.copyfile(ROOT / 'src/DandanStore.cs', work / 'DandanStore.cs')
        models = (ROOT / 'src/DandanClient.cs').read_text(encoding='utf-8-sig')
        models = '\n'.join(s for s in models.splitlines() if s.startswith('sealed record Dandan'))
        assert 'record DandanAnime(' in models and 'record DandanEpisode(' in models
        (work / 'Program.cs').write_text(CHECK + '\n' + models, encoding='utf-8')
        (work / 'Test.csproj').write_text('''<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType><TargetFramework>net10.0-windows</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Microsoft.Data.Sqlite.Core" Version="10.0.9"/>
    <PackageReference Include="SQLitePCLRaw.bundle_winsqlite3" Version="2.1.11"/>
  </ItemGroup>
</Project>''', encoding='utf-8')
        subprocess.run([ROOT / '.tools/dotnet.exe', 'run', '--project', work / 'Test.csproj',
                        '-p:NuGetAudit=false', '-p:UseSharedCompilation=false'],
                       cwd=ROOT, check=True, timeout=100)


if __name__ == '__main__':
    run()

