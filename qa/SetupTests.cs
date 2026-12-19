using System;
using System.IO;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using SkydiveSetup;

// Runs the same user-level installation engine with a disposable Codex home.
// No model requests, desktop input, external downloads or elevation.
internal static class SetupTests {
    static int checks;
    static void Expect(bool ok,string what){
        if(!ok)throw new InvalidOperationException("Failed: "+what);
        checks++;
        Console.WriteLine("PASS "+what);
    }
    static bool Denied(Action action){
        try{action();return false;}
        catch(InvalidOperationException){return true;}
        catch(IOException){return true;}
        catch(InvalidDataException){return true;}
        catch(UnauthorizedAccessException){return true;}
    }
    static void Render(Installation instance,string file){
        using(var f=new SetupForm(instance)){
            f.FormBorderStyle=FormBorderStyle.None;
            f.StartPosition=FormStartPosition.Manual;
            f.ShowInTaskbar=false;
            f.Opacity=0;
            f.Location=new Point(-30000,-30000);
            f.Show();Application.DoEvents();
            f.PerformLayout();
            using(var bmp=new Bitmap(f.ClientSize.Width,f.ClientSize.Height)){
                using(var g=Graphics.FromImage(bmp))g.Clear(Color.White);
                f.DrawToBitmap(bmp,f.ClientRectangle);
                bmp.Save(file,System.Drawing.Imaging.ImageFormat.Png);
            }
        }
    }
    [STAThread]static void Main(string[] args){
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        string parent=Path.GetFullPath(Path.GetTempPath()).TrimEnd('\\');
        string root=Path.Combine(parent,"mcp-test-"+Guid.NewGuid().ToString("N"));
        if(Directory.Exists(root)||Path.GetDirectoryName(root)!=parent)throw new IOException();
        Directory.CreateDirectory(root);
        try{
            var fresh=new Installation(Path.Combine(root,"empty"));
            Expect(Denied(()=>fresh.Apply(true,false))&&!Directory.Exists(fresh.Home),"opt-in required");
            Expect(Denied(()=>new Installation(@"C:\"))&&Denied(()=>new Installation("relative")),"absolute home required");
            fresh.Apply(true,true);
            Expect(fresh.Installed&&File.Exists(fresh.Skill)&&File.Exists(fresh.Exe),"new installation");
            Expect(!String.IsNullOrEmpty(fresh.Inspect()),"read-only status");
            Expect(File.ReadAllBytes(fresh.Exe).SequenceEqual(Installation.Asset("SkydiveMCP.exe")),"embedded payload exact copy");
            Expect(File.ReadAllText(fresh.Notice).Contains("kxbinger-tech")&&File.ReadAllText(fresh.Notice).Contains("1510207073"),"both MIT notices");
            Expect(Denied(()=>fresh.Apply(true,true)),"no repeated installation");
            Expect(File.ReadAllText(fresh.Config).Contains("--task-uac")&&File.ReadAllText(fresh.Instructions).Contains("resolve_by_title"),"policy and UAC registration");
            if(args.Length==1){
                Render(new Installation(@"C:\Users\Example\.codex"),Path.Combine(args[0],"setup.png"));
                Render(fresh,Path.Combine(args[0],"installed-local.png"));
            }
            fresh.Apply(false,false);
            Expect(!File.Exists(fresh.Config)&&!File.Exists(fresh.Instructions)&&!File.Exists(fresh.Exe)&&!fresh.Installed,"clean removal");
            foreach(string text in new[]{"","model = 'test'","[mcp_servers.demo]\r\ncommand = 'demo'\r\n","# 中文配置\n\n"}){
                var app=new Installation(Path.Combine(root,"示例 用户's Profile"));
                Directory.CreateDirectory(app.Home);
                File.WriteAllText(app.Config,text,new UTF8Encoding(text.Length%2==0));
                File.WriteAllText(app.Instructions,"保留本机规则\r\n"+text,new UTF8Encoding(false));
                byte[] old=File.ReadAllBytes(app.Config),rules=File.ReadAllBytes(app.Instructions);
                app.Apply(true,true);
                Expect(File.ReadAllBytes(Path.Combine(app.Backup,"config.toml")).SequenceEqual(old),"previous config backed up");
                Expect(File.ReadAllBytes(app.Instructions).Take(rules.Length).SequenceEqual(rules),"preserve rule prefix");
                app.Apply(false,false);
                Expect(File.ReadAllBytes(app.Config).SequenceEqual(old)&&File.ReadAllBytes(app.Instructions).SequenceEqual(rules),"exact round trip");
            }
            var keep=new Installation(Path.Combine(root,"keep"));
            Directory.CreateDirectory(keep.Home);
            File.WriteAllText(keep.Config,"# before\n");
            keep.Apply(true,true);
            File.AppendAllText(keep.Config,"[custom]\nvalue = 2\n");
            File.AppendAllText(keep.Instructions,"# Later\n");
            keep.Apply(false,false);
            Expect(File.ReadAllText(keep.Config)=="# before\n[custom]\nvalue = 2\n"&&File.ReadAllText(keep.Instructions)=="# Later\n","preserve later edits");
            var conflict=new Installation(Path.Combine(root,"old"));
            Directory.CreateDirectory(conflict.Home);
            foreach(string existing in new[]{"[mcp_servers.skydive]\n","[mcp_servers.\"skydive\"]\n","[mcp_servers.skydive.env]\n","[mcp_servers]\nskydive={}\n","mcp_servers = {}\n"}){
                File.WriteAllText(conflict.Config,existing);
                Expect(Denied(()=>conflict.Apply(true,true))&&!File.Exists(conflict.Exe)&&File.ReadAllText(conflict.Config)==existing,"conflict preserved");
            }
            var edited=new Installation(Path.Combine(root,"edited"));
            edited.Apply(true,true);
            File.AppendAllText(edited.Skill,"# local note\n");
            Expect(Denied(()=>edited.Apply(false,false))&&edited.Installed&&File.ReadAllText(edited.Skill).Contains("local note"),"edited skill remains");
            var block=new Installation(Path.Combine(root,"blocked"));
            Directory.CreateDirectory(block.Config);
            Expect(Denied(()=>block.Apply(true,true))&&!File.Exists(block.Skill)&&!File.Exists(block.Exe)&&!File.Exists(block.Instructions),"rollback on failure");
            Console.WriteLine(checks+" setup checks passed");
        } finally {
            if(Path.GetDirectoryName(Path.GetFullPath(root))==parent&&Path.GetFileName(root).StartsWith("mcp-test-")&&
                (File.GetAttributes(root)&FileAttributes.ReparsePoint)==0)Directory.Delete(root,true);
        }
    }
}
