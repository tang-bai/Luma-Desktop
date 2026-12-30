"""Exercise the Windows login form and address parser in an isolated temporary build."""
from pathlib import Path
import shutil
import tempfile
import subprocess

ROOT = Path(__file__).resolve().parents[1]
HOOK = r'''
        ShowInTaskbar=false;
        ShowActivated=false;
        WindowStartupLocation=WindowStartupLocation.Manual;
        Position=new PixelPoint(-24000,-24000);
        Opened+=async(_,_)=>{
            async Task Snap(string name){
                await Task.Delay(320);
                using var bmp=new RenderTargetBitmap(new PixelSize((int)Bounds.Width,(int)Bounds.Height));
                bmp.Render(this);bmp.Save(name+".png");
            }
            TextBox Field(string name)=>this.GetVisualDescendants().OfType<TextBox>().Single(t=>t.Name==name);
            void Check(bool ok,string test){if(!ok)throw new Exception(test);}
            try{
                foreach(var sample in new[]{
                    ("http://localhost:8096/jellyfin/", "http://localhost:8096/jellyfin/"),
                    ("HTTPS://EXAMPLE.COM:443/proxy/sub", "https://example.com/proxy/sub/"),
                    ("[2001:db8::1]:8920/test","https://[2001:db8::1]:8920/test/"),
                    ("2001:db8::1","https://[2001:db8::1]/"),
                    ("https://media.example.com/a%20b", "https://media.example.com/a%20b/"),
                    ("http://[::1]/proxy", "http://[::1]/proxy/")}){
                    var address=ServerAddress.Parse(sample.Item1);
                    Check(address.Root==sample.Item2,address.Root);
                    Check(ServerAddress.Parse(address.Host,address.Protocol,address.Port,address.Path).Root==sample.Item2,"round trip");
                }
                Check(ServerAddress.Parse("::1","HTTP","8096","/a/b/").Root=="http://[::1]:8096/a/b/","split fields");
                foreach(var bad in new[]{"ftp://a","http://","foo:0","foo:65536","foo:","foo:abc","http://a@b","foo?x","foo#x","foo\\bar","//wrong"}){
                    try{ServerAddress.Parse(bad);throw new Exception("accepted "+bad);}
                    catch(FormatException){}
                }
                Width=1100; Height=680;
                await Snap("accounts");
                GuestSettings();await Snap("settings");
                var layout=this.GetVisualDescendants().OfType<ComboBox>().Single(c=>c.SelectedItem?.ToString()=="安卓布局");
                layout.SelectedIndex=1;await Task.Delay(120);
                Check(vm.Db.Get("layout-mode")=="影院布局","layout setting");
                Login();await Snap("login");
                var host=Field("ServerHost");
                host.Text="http://[::1]:8096/proxy/";
                host.RaiseEvent(new KeyEventArgs{RoutedEvent=KeyDownEvent,Key=Key.Enter});
                await Task.Delay(100);
                Check(host.Text=="[::1]"&&Field("ServerPort").Text=="8096"&&Field("ServerPath").Text=="proxy","URL expansion");
                Check(Field("ServerUser").IsFocused,"Enter to username");
                Field("ServerUser").Text="test";
                Field("ServerUser").RaiseEvent(new KeyEventArgs{RoutedEvent=KeyDownEvent,Key=Key.Enter});
                Check(Field("ServerPassword").IsFocused,"Enter to password");
                Width=390; Height=600;await Snap("compact");
                double Top(string field)=>Field(field).TranslatePoint(new Point(0,0),this)!.Value.Y;
                Check(Top("ServerUser")-Top("ServerPath")>65&&Top("ServerPassword")-Top("ServerUser")>65,"compact spacing");
                Back();await Task.Delay(100);
                Check(this.GetVisualDescendants().OfType<Button>().Any(t=>t.Name=="AddServer"),"cancel");
                var account=new Account("https://media.example.com:8920/test/","unit","Demo","","fixture");
                vm.Saved.Add(account);Accounts();await Snap("saved");
                Login(account);await Task.Delay(100);
                Check(Field("ServerUser").Text=="Demo"&&Field("ServerPort").Text=="8920"&&Field("ServerPath").Text=="test","edit");
                File.WriteAllText("check.log","PASS");
            }catch(Exception e){File.WriteAllText("check.log",e.ToString());}
            finally{Environment.Exit(0);}
        };
'''


def run():
    with tempfile.TemporaryDirectory(dir=ROOT / '.tools', ignore_cleanup_errors=True) as tmp:
        work = Path(tmp)
        for p in (ROOT / 'src').iterdir():
            if p.is_file():
                shutil.copyfile(p, work / p.name)
        def patch(file, old, new):
            p = work / file
            data = p.read_text(encoding='utf-8-sig')
            assert data.count(old) == 1
            p.write_text(data.replace(old, new), encoding='utf-8')
        patch('Server.cs', 'Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)', 'Environment.CurrentDirectory')
        patch('Luma.csproj', '../.tools/mpv/', '../mpv/')
        patch('App.cs', 'namespace Luma;', 'using Avalonia.VisualTree;\nnamespace Luma;')
        patch('App.cs', 'Closed+=(_,_)=>{page.Cancel();', HOOK+'\n        Closed+=(_,_)=>{page.Cancel();')
        subprocess.run([ROOT/'.tools/dotnet.exe', 'build', work, '-p:UseSharedCompilation=false',
                        '-p:NuGetAudit=false', '--self-contained'], check=True, timeout=90)
        subprocess.run([work/'bin/Debug/net10.0-windows/win-x64/Luma.exe'], cwd=work, timeout=30, check=True)
        out = ROOT / '.tools' / 'login-check'
        out.mkdir(exist_ok=True)
        for name in ('accounts', 'login', 'compact', 'settings', 'saved'):
            image = work / (name+'.png')
            if image.exists():
                shutil.copyfile(image, out / image.name)
        status = (work/'check.log').read_text(encoding='utf-8')
        assert status == 'PASS', status
        print('PASS server address, form, keyboard, cancellation, editing, guest settings')


if __name__ == '__main__':
    run()



