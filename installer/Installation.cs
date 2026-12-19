using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Reflection;
using System.Diagnostics;
using System.Web.Script.Serialization;

namespace SkydiveSetup {
    // All destinations are fixed relative to the selected user's Codex home.
    internal sealed class Installation {
        internal const string Version = "1.3.0";
        internal readonly string Home, Exe, Config, Instructions, Skill, Notice, Record;
        internal string Backup {get; private set;}
        static readonly UTF8Encoding Utf = new UTF8Encoding(false,true);
        const string Marker = "skydive-windows managed";
        static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
        readonly Dictionary<string,byte[]> files;
        internal static string DefaultHome(){
            string dir=Environment.GetEnvironmentVariable("CODEX_HOME");
            return String.IsNullOrWhiteSpace(dir)
              ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".codex") : dir;
        }
        internal static byte[] Asset(string name) {
            using(var s=typeof(Installation).Assembly.GetManifestResourceStream(name))
            using(var buf=new MemoryStream()){
                if(s==null)throw new InvalidDataException("安装包缺少 "+name);
                s.CopyTo(buf);
                return buf.ToArray();
            }
        }
        internal Installation(string dir){
            if(!Regex.IsMatch(dir,@"^[a-zA-Z]:[\\/]")||dir.IndexOfAny(new[]{'\r','\n','\t','"'})>=0)
                throw new InvalidDataException("请使用本机绝对路径作为 CODEX_HOME。");
            Home=Path.GetFullPath(dir).TrimEnd('\\');
            if(Home.Length<=3)throw new InvalidDataException("请勿将磁盘根目录用作 Codex 目录。");
            string bin=Path.Combine(Home,"tools","skydive-windows",Version);
            Exe=Path.Combine(bin,"SkydiveMCP.exe");
            Notice=Path.Combine(bin,"THIRD-PARTY.txt");
            Record=Path.Combine(bin,"setup-state.txt");
            Config=Path.Combine(Home,"config.toml");
            Instructions=Path.Combine(Home,"AGENTS.md");
            Skill=Path.Combine(Home,"skills","skydive-windows","SKILL.md");
            files=new Dictionary<string,byte[]>{
               {Exe,Asset("SkydiveMCP.exe")},{Notice,Utf.GetBytes(TextOf(Asset("LICENSE"))+"\n"+TextOf(Asset("THIRD-PARTY.txt")))},{Skill,Asset("SKILL.md")}
            };
        }
        internal bool Installed {get{return File.Exists(Record);}}
        static byte[] Read(string path){
            return File.Exists(path)?File.ReadAllBytes(path):null;
        }
        static string TextOf(byte[] b){
            if(b==null)return "";
            var s=Utf.GetString(b);
            if(s.IndexOf('\0')>=0)throw new InvalidDataException("Codex 配置需要使用 UTF-8 编码。");
            return s;
        }
        static bool Same(byte[] a,byte[] b){return a==null?b==null:b!=null&&a.SequenceEqual(b);}
        static void NoLinks(string path){
            for(string p=path;p!=null;p=Path.GetDirectoryName(p)){
                if((Directory.Exists(p)||File.Exists(p))&&(File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)
                    throw new IOException("目标含链接或重定向，请改用手动安装。");
            }
        }
        string Block(bool config){
            if(config)return "# BEGIN "+Marker+"\n[mcp_servers.skydive]\ncommand = \""+
                Exe.Replace("\\","\\\\")+"\"\nargs = [\"--stdio\", \"--allow-panel-uac\", \"--task-uac\"]\n"+
                "enabled = true\nstartup_timeout_sec = 12\ntool_timeout_sec = 180\n# END "+Marker;
            return "<!-- BEGIN "+Marker+" -->\n"+TextOf(Asset("policy.md")).TrimStart('\uFEFF').Trim().Replace("\r\n","\n")+
                "\n<!-- END "+Marker+" -->";
        }
        static void CleanSlot(string settings,string rules){
            if(settings.Contains(Marker)||rules.Contains(Marker)||
               Regex.IsMatch(settings.TrimStart('\uFEFF'),@"(?im)^\s*(?:\[\[?\s*['""]?mcp_servers['""]?\s*\.\s*['""]?skydive['""]?(?:\s*[\].])|(?:['""]?mcp_servers['""]?\s*\.\s*)?['""]?skydive['""]?\s*(?:=|\.)|['""]?mcp_servers['""]?\s*=)"))
                throw new InvalidDataException("已存在 Skydive 配置或冲突的 MCP 表。为保留原设置，安装未执行。");
        }
        // Keep prefix bytes, including BOM, blank lines and the original final newline.
        byte[] Add(byte[] before,bool isConfig,out string flag){
            string s=TextOf(before);
            string nl=s.Contains("\r\n")?"\r\n":"\n";
            bool split=s.TrimStart('\uFEFF').Length!=0&&!s.EndsWith("\n",StringComparison.Ordinal);
            flag=(before==null?"0":"1")+(split?"1":"0");
            return Utf.GetBytes(s+(split?nl:"")+Block(isConfig).Replace("\n",nl)+nl);
        }
        byte[] Remove(byte[] before,bool isConfig,string flag){
            string s=TextOf(before),block=Block(isConfig),nl="\n";
            int pos=s.IndexOf(block,StringComparison.Ordinal);
            if(pos<0){nl="\r\n";block=block.Replace("\n",nl);pos=s.IndexOf(block,StringComparison.Ordinal);}
            if(pos<0||Regex.Matches(s,Regex.Escape(Marker)).Count!=2||
               (pos>0&&s[pos-1]!='\n'&&!(pos==1&&s[0]=='\uFEFF')))
                throw new IOException("托管段已被修改。请核对原配置后再移除。");
            int end=pos+block.Length;
            string rest=s.Substring(end);
            if(rest.StartsWith(nl,StringComparison.Ordinal))rest=rest.Substring(nl.Length);
            else if(rest.Length!=0)throw new IOException("托管段末尾已被修改。");
            string prefix=s.Substring(0,pos);
            if(rest.Length==0&&flag[1]=='1'&&prefix.EndsWith(nl,StringComparison.Ordinal))
                prefix=prefix.Substring(0,prefix.Length-nl.Length);
            return prefix.Length+rest.Length==0&&flag[0]=='0'?null:Utf.GetBytes(prefix+rest);
        }

        // Atomic replacement of one file, with a fresh comparison before committing.
        static void Change(string name,byte[] expected,byte[] value){
            NoLinks(name);
            if(!Same(expected,Read(name)))throw new IOException("文件已被其他程序修改，请关闭编辑器后重试。");
            if(value==null){if(expected!=null)File.Delete(name);return;}
            Directory.CreateDirectory(Path.GetDirectoryName(name));
            var tmp=name+"."+Guid.NewGuid().ToString("N")+".tmp";
            bool owned=false;
            try{
                using(var f=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    owned=true;f.Write(value,0,value.Length);f.Flush(true);
                }
                if(!Same(expected,Read(name)))throw new IOException("配置在写入前发生变化。");
                if(expected==null)File.Move(tmp,name);else File.Replace(tmp,name,null);
                owned=false;
            }finally{if(owned&&File.Exists(tmp))File.Delete(tmp);}
        }
        internal string Apply(bool install,bool consent){
            if(install&&!consent)throw new InvalidOperationException("请先确认你同意启用桌面操作。");
            if(install==Installed)throw new InvalidOperationException(install?"已经安装，无需重复操作。":"没有找到由本安装器创建的记录。");
            var paths=new[]{Config,Instructions,Skill,Exe,Notice,Record};
            foreach(var p in paths)NoLinks(p);
            var before=paths.ToDictionary(p=>p,p=>Read(p));
            var after=new Dictionary<string,byte[]>();
            if(install){
                CleanSlot(TextOf(before[Config]),TextOf(before[Instructions]));
                if(files.Keys.Any(p=>before[p]!=null)||before[Record]!=null)
                    throw new IOException("发现已有的同名程序或技能。将保留原文件，请先检查原安装。");
                if(File.Exists(Path.Combine(Home,"AGENTS.override.md")))
                    throw new IOException("检测到 AGENTS.override.md。请按项目说明手动合并桌面规则。");
                string a,b;
                after[Config]=Add(before[Config],true,out a);
                after[Instructions]=Add(before[Instructions],false,out b);
                foreach(var pair in files)after[pair.Key]=pair.Value;
                after[Record]=Utf.GetBytes("skydive-setup-"+Version+"-"+a+b);
            }else{
                var saved=TextOf(before[Record]);
                var start="skydive-setup-"+Version+"-";
                if(!saved.StartsWith(start,StringComparison.Ordinal)||!Regex.IsMatch(saved.Substring(start.Length),@"\A[01]{4}\z"))
                    throw new IOException("安装记录无效，未修改配置。");
                string flags=saved.Substring(start.Length);
                foreach(var pair in files){
                    if(before[pair.Key]!=null&&!Same(before[pair.Key],pair.Value))
                        throw new IOException("已安装的文件被改过，已保留。请核对 "+Path.GetFileName(pair.Key));
                    after[pair.Key]=null;
                }
                after[Config]=Remove(before[Config],true,flags.Substring(0,2));
                after[Instructions]=Remove(before[Instructions],false,flags.Substring(2,2));
                after[Record]=null;
            }
            Backup=Path.Combine(Home,"backups","skydive-"+(install?"install-":"remove-")+
                DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N").Substring(0,8));
            NoLinks(Backup);
            foreach(var p in new[]{Config,Instructions}){
                if(before[p]==null)continue;
                Change(Path.Combine(Backup,Path.GetFileName(p)),null,before[p]);
            }
            if(!Directory.Exists(Backup))Backup=null;
            var touched=new Stack<string>();
            var order=install?new[]{Exe,Notice,Skill,Instructions,Config,Record}:new[]{Config,Instructions,Skill,Notice,Exe,Record};
            try{
                foreach(var p in order){
                    Change(p,before[p],after[p]);touched.Push(p);
                    if(!Same(Read(p),after[p]))throw new IOException("安装校验未通过。");
                }
                if(install)return Inspect();
                return "removed";
            }catch{
                bool ok=true;
                foreach(var p in touched)try{Change(p,after[p],before[p]);}catch{ok=false;}
                if(!ok)throw new IOException("回退未完全成功。请保留现场并检查备份目录 "+Backup);
                throw;
            }
        }

        // Only an embedded, byte-for-byte verified payload is eligible for the read-only probe.
        internal string Inspect(){
            NoLinks(Exe);
            if(!Same(Read(Exe),files[Exe]))throw new IOException("程序与安装包不一致，已停止检查。");
            var info=new ProcessStartInfo(Exe,"--status --allow-panel-uac --task-uac"){
                UseShellExecute=false,RedirectStandardOutput=true,StandardOutputEncoding=Utf,
                CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,WorkingDirectory=Path.GetDirectoryName(Exe)
            };
            using(var p=Process.Start(info)){
                if(!p.WaitForExit(10000)){
                    try{p.Kill();}catch{}
                    throw new IOException("只读检查超时，请先确认 Skydive 可打开。");
                }
                if(p.ExitCode!=0)throw new IOException("无法运行 Windows 桌面桥接程序。");
                var d=Json.Deserialize<Dictionary<string,object>>(p.StandardOutput.ReadToEnd());
                if(d==null||!d.ContainsKey("state")||!true.Equals(d["ok"]))throw new IOException("无法读取 Skydive 状态。");
                return Convert.ToString(d["state"]);
            }
        }
    }
}
