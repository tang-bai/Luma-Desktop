using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace Luma;

sealed record DandanMatch(long AnimeId,string AnimeTitle,long EpisodeId,string EpisodeTitle);

static class DandanStore
{
    const int MaxPayload=16*1024*1024;
    const long MaxBytes=64L*1024*1024;
    const int MaxItems=256;
    static readonly SemaphoreSlim Writer=new(1,1);
    static string Hash(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    static string Source(string root)=>Hash(root.Trim().TrimEnd('/'));

    static SqliteCommand Command(SqliteConnection db,string sql,params (string,object)[] args){
        var cmd=db.CreateCommand();
        cmd.CommandText=sql;
        foreach(var (key,value) in args)cmd.Parameters.AddWithValue("$"+key,value);
        return cmd;
    }

    // SQLite's Windows provider executes synchronously. Keep disk work off the UI
    // thread and use a transaction so replacement and eviction become visible together.
    static async Task<T> Run<T>(string account,Func<SqliteConnection,string,T> action){
        await Writer.WaitAsync().ConfigureAwait(false);
        try{
            return await Task.Run(()=>{
                Directory.CreateDirectory(Store.Dir);
                using var db=new SqliteConnection(new SqliteConnectionStringBuilder{
                    DataSource=Path.Combine(Store.Dir,"dandan.db"),Pooling=false,DefaultTimeout=5
                }.ToString());
                db.Open();
                using var init=Command(db,"""
                    PRAGMA auto_vacuum=FULL;
                    CREATE TABLE IF NOT EXISTS matches(
                        account TEXT NOT NULL,source TEXT NOT NULL,item TEXT NOT NULL,
                        anime INTEGER NOT NULL,title TEXT NOT NULL,episode INTEGER NOT NULL,name TEXT NOT NULL,
                        PRIMARY KEY(account,source,item));
                    CREATE TABLE IF NOT EXISTS comments(
                        account TEXT NOT NULL,source TEXT NOT NULL,episode INTEGER NOT NULL,related INTEGER NOT NULL,
                        written INTEGER NOT NULL,data BLOB NOT NULL,
                        UNIQUE(account,source,episode,related));
                    CREATE INDEX IF NOT EXISTS freshness ON comments(account,written);
                    BEGIN IMMEDIATE;
                    """);
                init.ExecuteNonQuery();
                string user=Hash(account);
                using var prune=Command(db,"DELETE FROM comments WHERE account=$user AND written<=$cutoff",
                    ("user",user),("cutoff",DateTime.UtcNow.AddDays(-1).Ticks));
                prune.ExecuteNonQuery();
                var result=action(db,user);
                using var commit=Command(db,"COMMIT");
                commit.ExecuteNonQuery();
                return result;
            }).ConfigureAwait(false);
        }finally{Writer.Release();}
    }

    public static Task<DandanMatch?> Find(string account,string root,string itemId)=>Run<DandanMatch?>(account,(db,user)=>{
        using var cmd=Command(db,"SELECT anime,title,episode,name FROM matches WHERE account=$user AND source=$source AND item=$item",
            ("user",user),("source",Source(root)),("item",itemId));
        using var row=cmd.ExecuteReader();
        return row.Read()?new(row.GetInt64(0),row.GetString(1),row.GetInt64(2),row.GetString(3)):null;
    });

    public static Task Remember(string account,string root,string itemId,DandanMatch? match)=>Run(account,(db,user)=>{
        using var cmd=Command(db,match==null?
            "DELETE FROM matches WHERE account=$user AND source=$source AND item=$item":
            "INSERT OR REPLACE INTO matches VALUES($user,$source,$item,$anime,$title,$episode,$name)",
            ("user",user),("source",Source(root)),("item",itemId));
        if(match!=null){
            cmd.Parameters.AddWithValue("$anime",match.AnimeId);
            cmd.Parameters.AddWithValue("$title",match.AnimeTitle);
            cmd.Parameters.AddWithValue("$episode",match.EpisodeId);
            cmd.Parameters.AddWithValue("$name",match.EpisodeTitle);
        }
        return cmd.ExecuteNonQuery();
    });

    public static Task<byte[]?> Read(string account,string root,long episode,bool related)=>Run(account,(db,user)=>{
        using var cmd=Command(db,"""
            SELECT data FROM comments WHERE account=$user AND source=$source
            AND episode=$episode AND related=$related AND length(data) BETWEEN 1 AND $max
            """,("user",user),("source",Source(root)),("episode",episode),("related",related),("max",MaxPayload));
        return cmd.ExecuteScalar() as byte[];
    });

    public static Task Write(string account,string root,long episode,bool related,byte[] bytes){
        if(bytes.Length is 0 or >MaxPayload)return Task.CompletedTask;
        return Run(account,(db,user)=>{
            using var cmd=Command(db,"INSERT OR REPLACE INTO comments VALUES($user,$source,$episode,$related,$now,$data)",
                ("user",user),("source",Source(root)),("episode",episode),("related",related),
                ("now",DateTime.UtcNow.Ticks),("data",bytes));
            cmd.ExecuteNonQuery();
            // Scan lengths only. Avoid loading the cached comment documents into managed memory.
            using var list=Command(db,"SELECT rowid,length(data) FROM comments WHERE account=$user ORDER BY written DESC,rowid DESC",
                ("user",user));
            long total=0;
            int count=0;
            var excess=new List<long>();
            using(var row=list.ExecuteReader()){
                while(row.Read()){
                    total+=row.GetInt64(1);
                    if(++count>MaxItems||total>MaxBytes)excess.Add(row.GetInt64(0));
                }
            }
            foreach(long id in excess){
                using var remove=Command(db,"DELETE FROM comments WHERE rowid=$id",("id",id));
                remove.ExecuteNonQuery();
            }
            return count-excess.Count;
        });
    }

    public static Task Clear(string account,bool includeMatches)=>Run(account,(db,user)=>{
        using var cmd=Command(db,"DELETE FROM comments WHERE account=$user;"+
            (includeMatches?"DELETE FROM matches WHERE account=$user;":""),("user",user));
        return cmd.ExecuteNonQuery();
    });

    public static Task<(long Bytes,int Count,int Matches)> Stats(string account)=>Run(account,(db,user)=>{
        using var cmd=Command(db,"""
            SELECT COALESCE(SUM(length(data)),0),COUNT(*),
                (SELECT COUNT(*) FROM matches WHERE account=$user)
            FROM comments WHERE account=$user
            """,("user",user));
        using var row=cmd.ExecuteReader();
        row.Read();
        return (row.GetInt64(0),row.GetInt32(1),row.GetInt32(2));
    });

    static string Clean(string? text)=>(text??"").Normalize(NormalizationForm.FormKC).Trim().ToUpperInvariant();
    static string Key(string text)=>Regex.Replace(Clean(text),@"[\s·・:：\-_.]+","");
    static readonly Regex ReleaseYear=new(@"[\[(](?<year>(?:19|20)[0-9]{2})[\])]$");
    static readonly Regex Season=new(@"(?:第\s*(?<cn>[零〇一二两三四五六七八九十\d]{1,4})\s*季|(?:SEASON\s*|S)(?<n>\d{1,3})|(?<n>\d{1,3})(?:ST|ND|RD|TH)\s+SEASON)\s*$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    static readonly Regex Extra=new(@"^(?:(?:SP|SPECIAL|OVA|OAD|EXTRA|PV|OP|ED|TRAILER)(?![A-Z])|特别篇|特別篇|番外|花絮|预告|預告|片头|片尾)");
    static readonly Regex EpisodeCode=new(@"^(?:S(?<s>[0-9]{1,3})\s*E|EP?\.?\s*|第\s*|#\s*)?(?<n>[0-9]{1,6})(?:\s*[话話集回]|(?=$|[\s:、\-]))");

    static int SeasonNumber(string value){
        if(int.TryParse(value,out int n))return n;
        value=value.Replace('两','二').Replace('〇','零');
        const string digits="零一二三四五六七八九";
        if(value.Length==1&&value!="十")return digits.IndexOf(value[0]);
        var parts=value.Split('十');
        if(parts.Length!=2||parts.Any(p=>p.Length>1))return -1;
        int tens=parts[0]==""?1:digits.IndexOf(parts[0][0]);
        int ones=parts[1]==""?0:digits.IndexOf(parts[1][0]);
        return tens<0||ones<0?-1:10*tens+ones;
    }

    static (string Name,int? Season,int? Year) ParseTitle(string title,bool episodic){
        var text=title.Normalize(NormalizationForm.FormKC).Trim();
        var date=ReleaseYear.Match(text);
        int? year=null,season=null;
        if(date.Success&&date.Index>0){year=int.Parse(date.Groups["year"].Value,CultureInfo.InvariantCulture);text=text[..date.Index].TrimEnd();}
        if(episodic){
            var suffix=Season.Match(text);
            if(suffix.Success&&suffix.Index>0){
                season=SeasonNumber(suffix.Groups["cn"].Success?suffix.Groups["cn"].Value:suffix.Groups["n"].Value);
                text=text[..suffix.Index].TrimEnd(' ','-','·',':');
            }
        }
        return (text,season,year);
    }

    public static string Query(Item item){
        var title=item.Type=="Episode"&&!string.IsNullOrWhiteSpace(item.SeriesName)?item.SeriesName:item.Name;
        var parsed=ParseTitle(title,item.Type=="Episode");
        return parsed.Name.Length>0?parsed.Name:title.Trim();
    }

    static T? Unique<T>(IEnumerable<T> rows) where T:class{
        using var iter=rows.GetEnumerator();
        if(!iter.MoveNext())return null;
        var result=iter.Current;
        return iter.MoveNext()?null:result;
    }

    public static DandanAnime? ChooseAnime(Item item,DandanAnime[] list){
        bool episode=item.Type=="Episode";
        if(!episode&&item.Type!="Movie"||episode&&(item.ParentIndexNumber is <=0||item.IndexNumber is null or <=0||
           string.IsNullOrWhiteSpace(item.SeriesName)))return null;
        var title=ParseTitle(episode?item.SeriesName!:item.Name,episode);
        int? season=item.ParentIndexNumber??title.Season;
        if(episode&&title.Season.HasValue&&season!=title.Season)return null;
        int? year=item.ProductionYear??title.Year;
        var names=new HashSet<string>{Key(title.Name)};
        if(!episode&&!string.IsNullOrWhiteSpace(item.OriginalTitle))names.Add(Key(ParseTitle(item.OriginalTitle,false).Name));
        names.Remove("");
        var candidates=new List<(DandanAnime Anime,int Score)>();
        foreach(var anime in list){
            if(anime.Id<=0)continue;
            string type=Clean(anime.Type);
            if(Extra.IsMatch(type))continue;
            if(episode?type is "电影" or "電影" or "剧场版" or "劇場版" or "MOVIE" or "FILM"
                :type is "TV" or "TV SERIES" or "电视剧" or "電視劇" or "连续剧" or "番剧")continue;
            var parsed=ParseTitle(anime.Title,episode);
            if(!names.Contains(Key(parsed.Name)))continue;
            if(episode&&(parsed.Season??1)!=(season??1))continue;
            int? foundYear=anime.Year is >0?anime.Year:parsed.Year;
            if(year.HasValue&&foundYear.HasValue&&foundYear!=year)continue;
            candidates.Add((anime,year.HasValue&&foundYear==year?1:0));
        }
        if(candidates.Count==0)return null;
        var best=candidates.Max(c=>c.Score);
        return Unique(candidates.Where(c=>c.Score==best).Select(c=>c.Anime).DistinctBy(a=>a.Id));
    }

    public static DandanEpisode? ChooseEpisode(Item item,DandanEpisode[] list){
        var valid=list.Where(e=>e.Id>0&&!Extra.IsMatch(Clean(e.Number))&&!Extra.IsMatch(Clean(e.Title)));
        if(item.Type=="Movie"){
            var main=valid.Where(e=>Clean(e.Number) is "" or "1" or "01" or "001" or "正片" or "电影" or "劇場版" or "剧场版");
            if(list.Length==1)return Unique(main);
            return Unique(main.Where(e=>Clean(e.Title) is "正片" or "电影" or "本篇"||Key(e.Title)==Key(Query(item))));
        }
        if(item.Type!="Episode"||item.ParentIndexNumber is <=0||item.IndexNumber is null or <=0)return null;
        bool Matches(Match code)=>code.Success&&int.Parse(code.Groups["n"].Value)==item.IndexNumber&&
            (!code.Groups["s"].Success||int.Parse(code.Groups["s"].Value)==(item.ParentIndexNumber??1));
        return Unique(valid.Where(e=>{
            string number=Clean(e.Number);
            var titleCode=EpisodeCode.Match(Clean(e.Title));
            if(number.Length==0)return Matches(titleCode);
            return Matches(EpisodeCode.Match(number))&&(!titleCode.Success||Matches(titleCode));
        }).DistinctBy(e=>e.Id));
    }
}
