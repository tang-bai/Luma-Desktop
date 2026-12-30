namespace Luma;

partial class MainWindow
{
    string DownloadFolder=>vm.DownloadFolder;
    Task ChangeDownloadFolder(string? path)=>vm.ChangeDownloadFolder(path);
}

partial class LibraryViewModel
{
    bool movingDownloads;
    static string DefaultFolder=>Path.Combine(Store.Dir,"offline");
    static string FolderKey(Account account)=>"download-folder:"+account.Key;
    static string AccountDir(string root,Account account)=>
        Path.Combine(root,Path.GetFileName(DownloadQueue.DirectoryFor(account)));
    public string DownloadFolder=>Db.Get(FolderKey(Api!.Account)) is {Length:>0} path?path:DefaultFolder;

    // A separate guard survives closing the queue's own file lease during migration.
    // Opening another queue for this account is blocked until the setting is committed.
    static FileStream FolderGuard(Account account)=>new(
        Path.Combine(Store.Dir,Path.GetFileName(DownloadQueue.DirectoryFor(account))+".moving"),
        FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None,4096,FileOptions.DeleteOnClose);

    static void CheckPath(string path)
    {
        for(var cursor=new DirectoryInfo(path);cursor!=null;cursor=cursor.Parent)
            if(cursor.LinkTarget!=null||(cursor.Exists&&cursor.Attributes.HasFlag(FileAttributes.ReparsePoint)))
                throw new Exception("下载目录不能使用符号链接或目录联接。");
    }
    static void CheckExisting(string root,Account account)
    {
        var directory=AccountDir(root,account);
        if(!Directory.Exists(directory)||!File.Exists(Path.Combine(directory,"queue.lock")))
            throw new Exception("原下载目录不可用，请重新连接原磁盘并确认账户文件夹仍在。");
        CheckPath(directory);
    }
    DownloadQueue OpenDownloadQueue()
    {
        if(movingDownloads)throw new Exception("正在迁移下载目录，请稍候。");
        var account=Api!.Account;
        using var guard=FolderGuard(account);
        var root=DownloadFolder;
        var dir=AccountDir(root,account);
        if(!string.IsNullOrEmpty(Db.Get(FolderKey(account))))CheckExisting(root,account);
        CheckPath(dir);
        var downloads=new DownloadQueue(account,root){Sources=MainWindow.ReadDandan(Db,account.Key)};
        downloads.SetDownloadAccess(DownloadPermission,DownloadOffline);
        return downloads;
    }

    public async Task ChangeDownloadFolder(string? path)
    {
        if(movingDownloads)throw new Exception("当前账户正在迁移下载目录。");
        var account=Api!.Account;
        if(path!=null&&!Path.IsPathFullyQualified(path))throw new Exception("请选择本机上的完整下载路径。");
        var destination=Path.TrimEndingDirectorySeparator(Path.GetFullPath(path??DefaultFolder));
        if(destination.StartsWith(@"\\",StringComparison.Ordinal))throw new Exception("请选择本机磁盘目录。");
        var source=DownloadFolder;
        var from=AccountDir(source,account);
        var to=AccountDir(destination,account);
        if(string.Equals(from,to,StringComparison.OrdinalIgnoreCase))return;
        if(to.StartsWith(from+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)||
            from.StartsWith(to+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new Exception("原账户目录和新账户目录不能互相嵌套。");
        if(!Directory.Exists(destination)&&!string.Equals(destination,DefaultFolder,StringComparison.OrdinalIgnoreCase))
            throw new Exception("目标磁盘或目录不可用，请重新选择。");
        CheckPath(to);
        // Never create a new source queue as a side effect of a migration.
        CheckExisting(source,account);
        RejectConflict(to);
        var previous=Downloads;
        using var guard=FolderGuard(account);
        movingDownloads=true;
        queue=null;
        try{
            await Task.Run(previous.Dispose);
            CheckExisting(source,account);
            var transfer=await Task.Run(()=>FolderTransfer.Prepare(from,to));
            try{
                Db.Put(FolderKey(account),string.Equals(destination,DefaultFolder,StringComparison.OrdinalIgnoreCase)?"":destination);
            }catch{
                await Task.Run(transfer.RollBack);
                throw;
            }
            bool removed=await Task.Run(transfer.RemoveSource);
            if(!removed)throw new Exception("已切换到新目录，但原目录有文件未能清理，请检查原磁盘。");
        }finally{movingDownloads=false;}
    }

    static void RejectConflict(string path)
    {
        if(File.Exists(path)||Directory.Exists(path)&&Directory.EnumerateFileSystemEntries(path).Any())
            throw new Exception("目标账户目录已有文件，请选择其他目录。不会覆盖已有下载。");
    }

    // Stage a complete verified copy on the destination volume before switching the
    // account preference. Failure never requires deleting a user's other files.
    sealed class FolderTransfer(string source,string destination)
    {
        readonly List<string> files=[];
        readonly List<string> folders=[];
        readonly string stage=destination+".migrating-"+Guid.NewGuid().ToString("N");
        static bool GeneratedName(string name)
        {
            if(name.Length<65||!name[..64].All(Uri.IsHexDigit))return false;
            return name[64..] is ".media" or ".part" or ".json" or ".tmp" or ".extras";
        }
        static void VerifyFile(FileInfo file)
        {
            file.Refresh();
            if(!file.Exists||file.LinkTarget!=null||file.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new Exception("下载目录包含无法访问的文件或链接，未迁移。");
        }
        void Copy(string relative)
        {
            var original=new FileInfo(Path.Combine(source,relative));
            VerifyFile(original);
            string copy=Path.Combine(stage,relative);
            using var input=new FileStream(original.FullName,FileMode.Open,FileAccess.Read,FileShare.Read,131072,FileOptions.SequentialScan);
            using(var output=new FileStream(copy,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072,FileOptions.SequentialScan)){
                files.Add(relative);
                input.CopyTo(output);
                output.Flush(true);
            }
            input.Position=0;
            using var check=File.OpenRead(copy);
            if(input.Length!=check.Length||!System.Security.Cryptography.SHA256.HashData(input).AsSpan().SequenceEqual(System.Security.Cryptography.SHA256.HashData(check)))
                throw new IOException("下载文件校验失败。");
        }
        public static FolderTransfer Prepare(string source,string destination)
        {
            var tx=new FolderTransfer(source,destination);
            CheckPath(source);CheckPath(destination);
            RejectConflict(destination);
            // Verify no older client still owns the source queue.
            using var lease=new FileStream(Path.Combine(source,"queue.lock"),FileMode.Open,FileAccess.ReadWrite,FileShare.None);
            if(Directory.Exists(tx.stage)||File.Exists(tx.stage))throw new IOException();
            Directory.CreateDirectory(tx.stage);
            try{
                var marker=Path.Combine(tx.stage,"queue.lock");
                using(File.Open(marker,FileMode.CreateNew,FileAccess.Write,FileShare.None)){}
                tx.files.Add("queue.lock");
                foreach(var entry in new DirectoryInfo(source).EnumerateFileSystemInfos()){
                    if(entry.Name=="queue.lock")continue;
                    if(!GeneratedName(entry.Name)||entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                        throw new Exception("账户目录内有其他文件或链接，为保护数据已停止迁移。");
                    if(entry is DirectoryInfo sub&&entry.Name.EndsWith(".extras",StringComparison.Ordinal)){
                        Directory.CreateDirectory(Path.Combine(tx.stage,sub.Name));
                        tx.folders.Add(sub.Name);
                        foreach(var child in sub.EnumerateFileSystemInfos()){
                            if(child is not FileInfo)throw new Exception("附件目录包含异常子目录，未迁移。");
                            tx.Copy(Path.Combine(sub.Name,child.Name));
                        }
                    }else if(entry is FileInfo)tx.Copy(entry.Name);
                    else throw new Exception("发现非下载目录，已停止迁移。");
                }
                CheckPath(destination);
                RejectConflict(destination);
                if(Directory.Exists(destination))Directory.Delete(destination,false);
                Directory.Move(tx.stage,destination);
                return tx;
            }catch{
                tx.Clean(tx.stage);
                throw;
            }
        }
        public bool RemoveSource()=>Clean(source);
        public void RollBack()=>Clean(destination);
        bool Clean(string root)
        {
            try{
                CheckPath(root);
                foreach(var sub in folders)CheckPath(Path.Combine(root,sub));
                foreach(var file in files.AsEnumerable().Reverse()){
                    var path=Path.Combine(root,file);
                    if(!File.Exists(path))continue;
                    VerifyFile(new FileInfo(path));
                    File.Delete(path);
                }
                foreach(var dir in folders)Directory.Delete(Path.Combine(root,dir),false);
                Directory.Delete(root,false);
                return true;
            }catch{return false;}
        }
    }
}
