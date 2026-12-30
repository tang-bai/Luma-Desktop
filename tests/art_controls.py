"""Isolated cache controls and persisted settings smoke test."""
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
            T Find<T>(string name)where T:Control=>this.GetVisualDescendants().OfType<T>().Single(t=>t.Name==name);
            void Check(bool ok,string test){if(!ok)throw new Exception(test);}
            async Task Wait(){
                for(int n=0;n<60;n++){
                    await Task.Delay(50);
                    if(this.GetVisualDescendants().OfType<ComboBox>().SingleOrDefault(t=>t.Name=="ArtCacheLimit")?.IsEnabled==true)return;
                }
                throw new TimeoutException("cache controls unavailable");
            }
            async Task Snap(string name){
                await Task.Delay(350);
                using var bmp=new RenderTargetBitmap(new PixelSize((int)Bounds.Width,(int)Bounds.Height));
                bmp.Render(this);bmp.Save(name+".png");
            }
            try{
                var secret=System.Security.Cryptography.ProtectedData.Protect("testing"u8.ToArray(),null,System.Security.Cryptography.DataProtectionScope.CurrentUser);
                vm.Select(new Account("http://127.0.0.1/","demo","demo",Convert.ToBase64String(secret),"test"));
                string dir=Path.Combine(Store.Dir,"art");
                Directory.CreateDirectory(dir);
                var file=Path.Combine(dir,new string('a',64)+".jpg");
                File.WriteAllBytes(file,File.ReadAllBytes("logo.png"));
                Width=960;Height=930;
                MotionEnabled=false;Shell();Go(CachePage);await Wait();await Snap("cache");
                Check(ArtLimit==512&&Lifetime==7&&DiskCache&&MemoryLimit==16,"defaults");
                Find<ComboBox>("ArtCacheLimit").SelectedIndex=1;await Wait();
                Check(ArtLimit==256&&Find<Button>("ClearAllArt").IsEnabled,"existing disk selection");
                Find<ComboBox>("ArtMemoryLimit").SelectedIndex=0;
                Find<ComboBox>("ArtLifetime").SelectedIndex=1;await Wait();
                Find<ToggleSwitch>("UseDiskArt").IsChecked=false;
                Check(MemoryLimit==0&&Lifetime==3&&!DiskCache&&File.Exists(file),"configuration");
                Width=390;Height=680;await Snap("narrow");
                Go(CachePage,false);await Wait();
                Check(Find<ComboBox>("ArtMemoryLimit").SelectedIndex==0&&Find<ComboBox>("ArtLifetime").SelectedIndex==1
                    && Find<ToggleSwitch>("UseDiskArt").IsChecked==false,"persistent settings");
                Find<Button>("ClearAllArt").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                await Task.Delay(100);
                this.GetVisualDescendants().OfType<Button>().Single(x=>x.Content as string=="清空")
                    .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                await Wait();Check(!File.Exists(file),"clear confirmation");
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
        out = ROOT / '.tools' / 'art-controls'
        out.mkdir(exist_ok=True)
        for name in ('cache', 'narrow'):
            image = work / (name+'.png')
            if image.exists():
                shutil.copyfile(image, out / image.name)
        status = (work/'check.log').read_text(encoding='utf-8')
        assert status == 'PASS', status
        print('PASS cache controls, persistence, manual removal')


if __name__ == '__main__':
    run()

