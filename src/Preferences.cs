using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Automation;
using System.Xml;
using System.Xml.Linq;
using D=System.Collections.Generic.Dictionary<string,object>;

namespace SkydiveBridge {
 internal static class Preferences {
    static readonly string[] keys={"action_speed","model_speed","reasoning"};
    static readonly string[] nativeKeys={"skydive.cursorSpeed","skydive.modelSpeed","skydive.reasoning"};
    static readonly string[][] options={new[]{"deliberate","balanced","fast"},new[]{"default","fastest"},
        new[]{"none","minimal","low","medium","high","xhigh","default","auto"}};
    static readonly string[][] localized={new[]{"慎重","均衡","快速"},new[]{"默认","最快"},
        new[]{"无","最低","低","中","高","极高","默认","自动"}};
    internal static bool Matches(string key,string value,string label){
        int index=Array.IndexOf(keys,key);
        if(index<0)return false;
        int position=Array.IndexOf(options[index],value);
        return position>=0&&(String.Equals(label,value,StringComparison.OrdinalIgnoreCase)||
            localized[index][position]==label);
    }
    internal static D Observed(string key,string value,bool change,bool selected,string before,D after){
        string saved=Json.Str(after,key);
        bool changed=change&&saved==value&&before!=""&&before!="unknown"&&before!=value;
        after["ok"]=selected||changed;
        after["state"]=selected?"selection_observed":changed?"saved_change_observed":"setting_unconfirmed";
        after["selection_observed"]=selected;after["saved_change_observed"]=changed;
        after["retry_safe"]=false;after["selection_requested"]=change;
        return after;
    }
    static bool Owns(AutomationElement menu,AutomationElement container,int pid){
        if(container==null||container.Current.ProcessId!=pid)return false;
        if(Automation.Compare(container,menu))return true;
        if(container.Current.ControlType!=ControlType.List||container.Current.IsOffscreen)return false;
        var parent=TreeWalker.ControlViewWalker.GetParent(container);
        return parent!=null&&Automation.Compare(parent,menu);
    }
    internal static D Parse(Stream stream){
        var result=new D();
        var settings=new XmlReaderSettings{DtdProcessing=DtdProcessing.Ignore,XmlResolver=null,MaxCharactersInDocument=1048576};
        using(var reader=XmlReader.Create(stream,settings)){
            var dict=XDocument.Load(reader).Element("plist").Element("dict");
            for(int i=0;i<keys.Length;i++){
                var key=dict.Elements("key").SingleOrDefault(x=>x.Value==nativeKeys[i]);
                if(key==null)continue;
                var e=key.ElementsAfterSelf().FirstOrDefault();
                string value=e!=null&&e.Name=="string"?e.Value.ToLowerInvariant():"";
                result[keys[i]]=options[i].Contains(value)?value:"unknown";
            }
        }
        return result;
    }
    static D Saved(){
        var result=new D{{"ok",true},{"state","unavailable"},{"source","saved_preferences"},{"runtime_confirmed",false}};
        try{
            var store=new FileInfo(TaskStore.Locate()).Directory.Parent.Name;
            if(!Regex.IsMatch(store,@"\Acom\.openai\.skydive\.[a-f0-9]{64}\z"))return result;
            string folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Packages",Native.Family,"LocalCache","Local");
            var file=new FileInfo(Path.Combine(folder,store+".plist"));
            if(!file.Exists||file.Length>1048576||(file.Attributes&FileAttributes.ReparsePoint)!=0)return result;
            using(var stream=file.Open(FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)){
                var fields=Parse(stream);
                foreach(string key in keys)result[key]=fields.ContainsKey(key)?fields[key]:"unset";
                result["state"]="read";
            }
        }catch{}
        return result;
    }
    // Only a visible, explicitly labelled native setting in the foreground
    // can be changed. Never write a preference file or expose a hidden option.
    static bool SkydiveSection(AutomationElement control,int pid){
        if(Native.IsSkydive(pid))return true;
        var walker=TreeWalker.ControlViewWalker;
        for(int i=0;i<6;i++){
            control=walker.GetParent(control);
            if(control==null||control.Current.ProcessId!=pid||control.Current.IsOffscreen)return false;
            var type=control.Current.ControlType;
            if((type==ControlType.Group||type==ControlType.Pane||type==ControlType.TabItem)&&
               String.Equals(control.Current.Name,"Skydive",StringComparison.OrdinalIgnoreCase))return true;
        }
        return false;
    }
    internal static D Call(D args){
        if(args.Count==0)return Saved();
        string key=Json.Str(args,"setting"),value=Json.Str(args,"value");
        int i=Array.IndexOf(keys,key);
        if(i<0||!options[i].Contains(value)||!true.Equals(Json.Get(args,"confirmed")))
            throw new ApplicationException("explicit_setting_confirmation_required");
        var hwnd=Native.GetForegroundWindow();
        int pid=Native.Pid(hwnd);
        string exe;
        if(Native.Package(pid,out exe)!=Native.Family||!Native.Compatible(pid)||!Native.ActiveDesktop()||
           !new[]{"Skydive.exe","Codex.exe","ChatGPT.exe"}.Contains(Path.GetFileName(exe),StringComparer.OrdinalIgnoreCase))
            throw new ApplicationException("open_native_settings");
        var root=AutomationElement.FromHandle(hwnd);
        string[] labels=new[]{new[]{"Action speed","Mouse speed","操作速度","动作速度","鼠标速度"},
            new[]{"Model speed","模型速度"},new[]{"Reasoning","Reasoning effort","推理","推理强度"}}[i];
        var menus=root.FindAll(TreeScope.Descendants,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.ComboBox))
            .Cast<AutomationElement>().Where(x=>x.Current.ProcessId==pid&&!x.Current.IsOffscreen&&x.Current.IsEnabled&&
                labels.Contains(x.Current.Name,StringComparer.OrdinalIgnoreCase)).ToArray();
        if(menus.Length!=1||!SkydiveSection(menus[0],pid))throw new ApplicationException("setting_not_visible");
        var choices=menus[0].FindAll(TreeScope.Descendants,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.ListItem))
            .Cast<AutomationElement>().Where(x=>x.Current.ProcessId==pid&&!x.Current.IsOffscreen&&x.Current.IsEnabled&&
            Matches(key,value,x.Current.Name)).ToArray();
        object raw;
        if(choices.Length!=1||!choices[0].TryGetCurrentPattern(SelectionItemPattern.Pattern,out raw))
            throw new ApplicationException("open_setting_options");
        var item=(SelectionItemPattern)raw;
        var before=Json.Str(Saved(),key);
        if(!SkydiveSection(menus[0],pid)||!Native.NormalKeys()||!Native.ActiveDesktop()||
           !Owns(menus[0],item.Current.SelectionContainer,pid)||!Matches(key,value,choices[0].Current.Name)||
           choices[0].Current.IsOffscreen||!choices[0].Current.IsEnabled||Native.GetForegroundWindow()!=hwnd)
            throw new ApplicationException("setting_changed");
        bool change=!item.Current.IsSelected;
        if(change){
            try{item.Select();Thread.Sleep(120);}
            catch{return LiveSession.Rejected("setting_unconfirmed");}
        }
        bool selected=false;
        try{
            selected=item.Current.IsSelected&&Matches(key,value,choices[0].Current.Name)&&
                Native.GetForegroundWindow()==hwnd&&Native.ActiveDesktop();
        }catch{}
        return Observed(key,value,change,selected,before,Saved());
    }
 }
}
