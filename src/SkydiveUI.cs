using System;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Automation;
using System.Collections.Generic;
using System.Linq;
using D=System.Collections.Generic.Dictionary<string,object>;
namespace SkydiveBridge {
 // Windows implementation of the preflight / draft / observe / stop pattern in
 // 1510207073/skydive-bridge (MIT, see THIRD-PARTY.txt).
 internal class ViewState {
    internal AutomationElement Editor,Stop,SubmitButton,Host,Expand;
    internal string Value;
    internal bool Busy,Voice,Visible,Collapsed,Slow,Error;
    internal int Count;
    internal List<string> Controls=new List<string>();
    internal static string Read(AutomationElement e){
       if(e==null||e.Current.IsPassword)return null;
       object pat;
       if(e.TryGetCurrentPattern(ValuePattern.Pattern,out pat))return ((ValuePattern)pat).Current.Value;
       if(e.TryGetCurrentPattern(TextPattern.Pattern,out pat))return ((TextPattern)pat).DocumentRange.GetText(1200).TrimEnd('\r','\n');
       return null;
    }
    internal bool Idle {get{return !Busy&&!Voice&&((Editor!=null&&Value=="")||(Collapsed&&Editor==null));}}
    internal static ViewState Capture(PanelView panel){
       var st=new ViewState();
       int pid=panel.pid;
       if(pid==0||!Native.IsSkydive(pid))return st;
       st.Visible=panel.overlay!=IntPtr.Zero;
       var windows=Native.Windows().Where(h=>Native.Pid(h)==pid&&Native.IsWindowVisible(h)&&Native.Class(h)=="WinUIDesktopWin32WindowClass");
       int n=0;
       foreach(var h in windows){
         Native.Rect rect;Native.GetWindowRect(h,out rect);
         if(rect.W<150)continue;
         var root=AutomationElement.FromHandle(h);
         if(root==null)continue;
         var children=root.FindAll(TreeScope.Descendants,Condition.TrueCondition);
         st.Count+=children.Count;
         foreach(AutomationElement child in children.Cast<AutomationElement>().Take(120)){
            var cur=child.Current;
            if(cur.IsOffscreen||cur.IsPassword||cur.ProcessId!=pid)continue;
            var t=cur.ControlType;
            var name=(cur.Name??"").Trim();
            var label=name.ToLowerInvariant();
            if(t==ControlType.Button&&Regex.IsMatch(label,@"^(control computer|控制电脑|控制计算机)$")){st.Collapsed=true;st.Expand=child;}
            if(Regex.IsMatch(label,@"slow connection|网络缓慢|连接缓慢"))st.Slow=true;
            if(Regex.IsMatch(label,@"connection failed|connection error|couldn.t connect|can.t connect|disconnected|unable to connect|reconnecting|连接失败|无法连接|连接断开|出现错误|try again later|timed out"))st.Error=true;
            if(st.Controls.Count<32){
               string brief=t.ProgrammaticName.Replace("ControlType.","")+"."+cur.ClassName.Substring(0,Math.Min(48,cur.ClassName.Length));
               if(t==ControlType.Button&&name.Length<45&&Regex.IsMatch(name,@"^[a-zA-Z \u4e00-\u9fa5]+$"))brief+="/"+name;
               st.Controls.Add(brief);
            }
            if(Regex.IsMatch(label,@"^(mute|mute microphone|stop listening|disconnect voice|listening[. …]*|正在聆听|正在听|停止聆听|关闭麦克风|静音)$"))st.Voice=true;
            if(t==ControlType.Button&&Regex.IsMatch(label,@"^(stop skydive|stop|stop task|stop working|停止|停止任务|停止 skydive|停止操作)$")){st.Stop=child;st.Busy=true;}
            if(t==ControlType.Button&&Regex.IsMatch(label,@"^(submit|send|submit instruction|send message|run|发送|提交|开始)$"))st.SubmitButton=child;
            if(Regex.IsMatch(label,@"^(working|working[.…]+|正在工作|正在操作|执行中)$"))st.Busy=true;
            if((t==ControlType.Edit||t==ControlType.Document)&&cur.IsEnabled&&cur.IsKeyboardFocusable){
               if(cur.HasKeyboardFocus||(cur.ClassName=="TextBox"&&rect.W>=300)||Regex.IsMatch(label,@"control computer|instructions|控制电脑|控制计算机|指令")||h==panel.root){
                   st.Editor=child;st.Host=root;n++;
               }
            }
         }
       }
       if(n!=1)st.Editor=null;
       st.Value=Read(st.Editor);
       st.Visible=st.Visible||st.Editor!=null||st.Busy;
       return st;
    }
 }
 internal class SkydiveUI:IEndpoint {
    public int pid;

    readonly Job job;
    readonly bool isTest;
    bool handedBack;
    IntPtr original;
    string draft;

    internal D Debug=new D();
    internal SkydiveUI(Job job,bool demo){this.job=job;this.isTest=demo;}
    static bool SafeHost(PanelView v){return v.IsFocused&&Native.IsSkydive(v.pid)&&Native.Compatible(v.pid);}
    internal static IntPtr Host(int pid){
        return Native.Windows().FirstOrDefault(h=>{
           if(Native.Pid(h)!=pid||!Native.IsWindowVisible(h)||Native.Class(h)!="WinUIDesktopWin32WindowClass")return false;
           Native.Rect b;Native.GetWindowRect(h,out b);return b.W>275&&b.H>60;
        });
    }
    public string Prepare(){
       var v=PanelView.Get();pid=v.pid;
       if(pid==0)return "skydive_not_running";
       if(!Native.Compatible(pid))return "integrity_mismatch";
       var st=ViewState.Capture(v);
       if(st.Busy||st.Voice)return "skydive_busy_or_voice";
       if(!string.IsNullOrEmpty(st.Value))return "existing_draft";
       if(st.Collapsed&&st.Expand!=null&&st.Editor==null&&!job.Cancelled){
           object press;
           if(st.Expand.Current.ProcessId!=pid||!st.Expand.Current.IsEnabled)return "wrong_owner";
           if(!st.Expand.TryGetCurrentPattern(InvokePattern.Pattern,out press))return "cannot_expand";
           ((InvokePattern)press).Invoke();Debug["expanded"]=true;Thread.Sleep(360);
           v=PanelView.Get();if(v.pid!=pid)return "session_changed";st=ViewState.Capture(v);
           if(st.Voice||st.Busy||!String.IsNullOrEmpty(st.Value))return "busy_or_existing_draft";
       }
       if(!v.IsFocused){
           var host=Host(pid);
           if(host!=IntPtr.Zero)Native.SetForegroundWindow(host);
           Thread.Sleep(180);
           v=PanelView.Get();
           if(!v.IsFocused&&st.Editor!=null){try{st.Editor.SetFocus();}catch{} Thread.Sleep(140);}
       }
       var timer=Stopwatch.StartNew();
       do{
         v=PanelView.Get();
         if(v.pid!=pid)return "session_changed";
         if(job.Cancelled)return "cancelled_before_send";
         if(SafeHost(v))break;
         Thread.Sleep(110);
       }while(timer.ElapsedMilliseconds<2900);
       st=ViewState.Capture(v);
       Debug["controls"]=st.Controls.ToArray();Debug["count"]=st.Count;
       Debug["editor"]=st.Editor!=null;Debug["can_read"]=st.Value!=null;Debug["focus"]=v.IsFocused;
       if(st.Voice||st.Busy)return "skydive_busy_or_voice";
       if(!SafeHost(v)){Debug["root"]=v.root.ToInt64(); Debug["focus_class"]=Native.Class(v.focus);return "editor_not_focused";}
       if(!st.Idle||!string.IsNullOrEmpty(st.Value))return "not_confirmed_empty";
       if(st.Editor!=null&&!st.Editor.Current.HasKeyboardFocus)return "edit_not_focused";
       if(st.Editor==null||st.Value==null)return "editor_not_readable";
       original=v.root;
       return null;
    }
    bool Matches(PanelView v){return v.pid==pid&&SafeHost(v)&&v.root==original;}
    public string Stage(string text){
       var v=PanelView.Get();var st=ViewState.Capture(v);
       if(!Matches(v)||!st.Idle||!String.IsNullOrEmpty(st.Value)||job.Cancelled)return "unsafe_focus";
       draft=text;object pat;
       if(st.Editor!=null&&st.Editor.TryGetCurrentPattern(ValuePattern.Pattern,out pat)&&!((ValuePattern)pat).Current.IsReadOnly){
          if(!st.Editor.Current.HasKeyboardFocus||!Matches(v))return "draft_focus_lost";
          ((ValuePattern)pat).SetValue(text);
          Debug["input"]="UIA";
       }else{
          if(st.Editor==null||!st.Editor.Current.HasKeyboardFocus)return "unsafe_focus";
          v.Text(text);
          Debug["input"]="unicode";
       }
       int stable=0;
       var timer=Stopwatch.StartNew();
       while(timer.ElapsedMilliseconds<3900){
          Thread.Sleep(125);
          v=PanelView.Get();st=ViewState.Capture(v);
          if(v.pid!=pid||job.Cancelled)return "session_changed";
          if(Matches(v)&&!st.Busy&&!st.Voice&&st.Editor!=null&&st.Editor.Current.HasKeyboardFocus&&st.Value==text){
             stable++;
             if(stable>=3&&timer.ElapsedMilliseconds>=780)break;
          }else stable=0;
       }
       Debug["length"]=st.Value==null?-1:st.Value.Length;
       Debug["stage_controls"]=st.Controls.ToArray();Debug["stable"]=stable;
       Debug["bounds"]=new[]{v.bounds.W,v.bounds.H};
       if(!Matches(v)||st.Voice||st.Busy)return "draft_focus_lost";
       if(stable>=3&&st.Value==text)return null;
       return "draft_unconfirmed";
    }
    public void Submit(){
       var v=PanelView.Get();var st=ViewState.Capture(v);
       if(job.Cancelled||!Matches(v)||st.Busy||st.Voice)throw new ApplicationException("unsafe_to_submit");
       if(st.Value!=draft||st.Editor==null||!st.Editor.Current.HasKeyboardFocus)throw new ApplicationException("draft_changed");
       object p;
       if(st.SubmitButton!=null&&st.SubmitButton.Current.IsEnabled&&st.SubmitButton.TryGetCurrentPattern(InvokePattern.Pattern,out p)){
          ((InvokePattern)p).Invoke();Debug["commit"]="button";
       }else{v.Key(13); Debug["commit"]="enter";}
    }
    public string Activity(){
       for(int k=0;;k++){
          try{return InspectActivity();}
          catch(ElementNotAvailableException){if(k>=5)throw;}
          catch(System.Runtime.InteropServices.COMException){if(k>=5)throw;}
          catch(InvalidOperationException){if(k>=5)throw;}
          Thread.Sleep(60);
       }
    }
    string InspectActivity(){
       var v=PanelView.Get();if(v.pid!=pid)throw new ApplicationException("session_changed");
       var st=ViewState.Capture(v);
       if(isTest)Debug["connection_error"]=st.Error;
       if(st.Slow) Debug["slow_connection"]=true;
       if(st.Error) Debug["connection_error"]=true;
       if(!Debug.ContainsKey("activity_controls")||st.Busy&&!Debug.ContainsKey("working_controls")){
           Debug[st.Busy?"working_controls":"activity_controls"]=st.Controls.ToArray();
       }
       if(st.Voice||(!string.IsNullOrEmpty(st.Value)&&st.Value!=draft)){handedBack=true;return "manual_takeover";}
       if(st.Busy)Debug["active_seen"]=true;
       if(!st.Busy&&Debug.ContainsKey("active_seen"))Debug["end_controls"]=st.Controls.ToArray();
       if(st.Busy)return "working";
       if(st.Idle)return "idle";
       if(!st.Visible&&st.Controls.Count==0)return "hidden";
       return "uncertain";
    }
    public bool TryStop(){
        var v=PanelView.Get();
        if(v.pid!=pid)return false;
        var s=ViewState.Capture(v);object ip;
        if(!s.Busy||s.Voice||s.Stop==null||!String.IsNullOrEmpty(s.Value))return false;
        if(s.Stop.TryGetCurrentPattern(InvokePattern.Pattern,out ip)){((InvokePattern)ip).Invoke();return true;}
        return false;
    }
    internal void Finish(){
        if(handedBack||draft==null||!job.Submitted)return;
        try{
           var v=PanelView.Get();if(v.pid!=pid)return;
           var s=ViewState.Capture(v);if(s.Voice||s.Busy)return;
           if(s.Collapsed&&s.Expand!=null&&s.Editor==null){
              object inv;
              if(!s.Expand.TryGetCurrentPattern(InvokePattern.Pattern,out inv))return;
              ((InvokePattern)inv).Invoke();Thread.Sleep(610);
              v=PanelView.Get();if(v.pid!=pid)return;
              s=ViewState.Capture(v);
           }
           if(s.Busy||s.Voice||s.Editor==null)return;
           if(s.Value==draft&&ViewState.Read(s.Editor)==draft){
              ((ValuePattern)s.Editor.GetCurrentPattern(ValuePattern.Pattern)).SetValue("");
              Thread.Sleep(650);
              Debug["cleared_restored_draft"]=ViewState.Read(s.Editor)=="";
           }
           v=PanelView.Get();
           if(v.pid==pid&&v.IsFocused&&ViewState.Read(s.Editor)==""){v.Key(27);Thread.Sleep(220);}
        }catch{}
    }
    public bool ClearOwnDraft(){
       var v=PanelView.Get();if(!Matches(v))return false;
       var st=ViewState.Capture(v);
       if(st.Idle&&String.IsNullOrEmpty(st.Value))return true;
       if(st.Busy||st.Voice||st.Editor==null||st.Value!=draft||!st.Editor.Current.HasKeyboardFocus)return false;
       object pat;
       if(!st.Editor.TryGetCurrentPattern(ValuePattern.Pattern,out pat))return false;
       ((ValuePattern)pat).SetValue("");
       return ViewState.Read(st.Editor)=="";
    }
 }
}
