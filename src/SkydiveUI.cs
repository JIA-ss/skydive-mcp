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
    internal IntPtr EditorHost,SubmitHost;
    internal string Value,Notice,Working;
    internal string Hint {
       get{return Notice??(Error?"connection":Slow?"slow":Busy?Working:null);}
    }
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
    // Fetch the panel metadata in one UIA call per window. Never cache editor
    // values or reuse an element across requests. Actions recheck the live owner.
    static AutomationElementCollection Children(AutomationElement root){
       var request=new CacheRequest{TreeScope=TreeScope.Element,TreeFilter=Condition.TrueCondition};
       foreach(var property in new[]{AutomationElement.IsOffscreenProperty,AutomationElement.IsPasswordProperty,
           AutomationElement.ProcessIdProperty,AutomationElement.ControlTypeProperty,AutomationElement.NameProperty,
           AutomationElement.ClassNameProperty,AutomationElement.IsEnabledProperty,AutomationElement.IsKeyboardFocusableProperty,
           AutomationElement.HasKeyboardFocusProperty,AutomationElement.AutomationIdProperty})request.Add(property);
       using(request.Activate())return root.FindAll(TreeScope.Descendants,Condition.TrueCondition);
    }
    internal static ViewState Capture(PanelView panel){
       var st=new ViewState();
       int pid=panel.pid;
       if(pid==0||!Native.IsSkydive(pid))return st;
       st.Visible=panel.overlay!=IntPtr.Zero;
       var windows=Native.Windows().Where(h=>Native.Pid(h)==pid&&Native.IsWindowVisible(h)&&Native.Class(h)=="WinUIDesktopWin32WindowClass");
       int n=0,buttons=0,stops=0;
       foreach(var h in windows){
         Native.Rect rect;Native.GetWindowRect(h,out rect);
         if(rect.W<150)continue;
         var root=AutomationElement.FromHandle(h);
         if(root==null)continue;
         var children=Children(root);
         st.Count+=children.Count;
         foreach(AutomationElement child in children.Cast<AutomationElement>().Take(120)){
            var cur=child.Cached;
            if(cur.IsOffscreen||cur.IsPassword||cur.ProcessId!=pid)continue;
            var t=cur.ControlType;
            var name=(cur.Name??"").Trim();
            var label=name.ToLowerInvariant();
            if(t==ControlType.Text){
               if(cur.AutomationId=="WorkingTitle")st.Working=Activity.ActionHint(name);
               else{
                  var warning=Activity.Notice(name);
                  if(warning!=null&&!Activity.Urgent(st.Notice))st.Notice=warning;
               }
            }
            if(t==ControlType.Button&&Regex.IsMatch(label,@"^(control computer|控制电脑|控制计算机)$")){st.Collapsed=true;st.Expand=child;}
            if(Regex.IsMatch(label,@"slow connection|网络缓慢|连接缓慢"))st.Slow=true;
            if(Regex.IsMatch(label,@"connection failed|connection error|couldn.t connect|can.t connect|disconnected|unable to connect|reconnecting|连接失败|无法连接|连接断开|出现错误|try again later|timed out"))st.Error=true;
            if(st.Controls.Count<32){
               string brief=t.ProgrammaticName.Replace("ControlType.","")+"."+cur.ClassName.Substring(0,Math.Min(48,cur.ClassName.Length));
               if(t==ControlType.Button&&name.Length<45&&Regex.IsMatch(name,@"^[a-zA-Z \u4e00-\u9fa5]+$"))brief+="/"+name;
               st.Controls.Add(brief);
            }
            if(Regex.IsMatch(label,@"^(mute|mute microphone|stop listening|disconnect voice|listening[. …]*|正在聆听|正在听|停止聆听|关闭麦克风|静音)$"))st.Voice=true;
            if(t==ControlType.Button&&Regex.IsMatch(label,@"^(stop skydive|stop|stop task|stop working|停止|停止任务|停止 skydive|停止操作)$")){st.Stop=child;st.Busy=true;stops++;}
            if(t==ControlType.Button&&Regex.IsMatch(label,@"^(submit|send|submit instruction|send message|run|发送|提交|开始)$")){
               st.SubmitButton=child;st.SubmitHost=h;buttons++;
            }
            if(Regex.IsMatch(label,@"^(working|working[.…]+|正在工作|正在操作|执行中)$"))st.Busy=true;
            if((t==ControlType.Edit||t==ControlType.Document)&&cur.IsEnabled&&cur.IsKeyboardFocusable){
               if(cur.HasKeyboardFocus||(cur.ClassName=="TextBox"&&rect.W>=300)||Regex.IsMatch(label,@"control computer|instructions|控制电脑|控制计算机|指令")||h==panel.root){
                   st.Editor=child;st.Host=root;st.EditorHost=h;n++;
               }
            }
         }
       }
       if(stops!=1)st.Stop=null;
       if(n!=1)st.Editor=null;
       if(buttons!=1||st.SubmitHost!=st.EditorHost)st.SubmitButton=null;
       st.Value=Read(st.Editor);
       st.Visible=st.Visible||st.Editor!=null||st.Busy;
       return st;
    }
 }
 internal class SkydiveUI:IEndpoint {
    public int pid;

    readonly Job job;
    readonly bool isTest;
    readonly Target target;
    bool background;
    int[] editorId,buttonId;
    string cleanup="none";
    bool handedBack;
    uint? inputStamp;
    System.Drawing.Point? taskOrigin;
    long submittedAt,panelWait;
    string handoff;
    long handoffMs=-1,observedMs=-1;
    IntPtr original;
    string draft;

    internal D Debug=new D();
    internal SkydiveUI(Job job,bool demo,Target target){this.job=job;this.isTest=demo;this.target=target;}
    internal void Describe(D result){
       result["panel_input"]=background?"background_uia":original!=IntPtr.Zero?"focused":"none";
       result["panel_cleanup"]=cleanup;
       if(panelWait>0)result["panel_wait_ms"]=panelWait;
       foreach(var key in new[]{"panel_released","panel_release_ms","panel_release_guard","reply_focus_return"})
           if(Debug.ContainsKey(key))result[key]=Debug[key];
       result["panel_expanded"]=Debug.ContainsKey("expanded");
       if(handoff!=null){result["focus_handoff"]=handoff;result["handoff_ms"]=handoffMs;}
       if(Debug.ContainsKey("reply_focus_guard"))result["reply_focus_guard"]=Debug["reply_focus_guard"];
       if(Debug.ContainsKey("reply_focus_settled"))result["reply_focus_settled"]=true;
       if(observedMs>=0)result["target_foreground_ms"]=observedMs;
       if(Debug.ContainsKey("last_notice"))result["last_panel_notice"]=Debug["last_notice"];
       if(Debug.ContainsKey("input"))result["input_method"]=Debug["input"];
       if(Debug.ContainsKey("commit"))result["submit_method"]=Debug["commit"];
    }
    bool TargetStillSelected(bool allowPanel=false){
       if(target==null||!target.ReadyToSend()||!Native.IsWindowEnabled(target.Handle))return false;
       var front=Native.GetForegroundWindow();
       return front==target.Handle||((allowPanel||!background)&&Native.Pid(front)==pid&&Native.IsSkydive(pid));
    }
    internal static bool SamePanel(int intended,int current,IntPtr host,IntPtr edit,IntPtr send,bool sameElements){
       return intended>0&&intended==current&&host!=IntPtr.Zero&&host==edit&&host==send&&sameElements;
    }
    // The unfocused path uses only the verified Skydive editor and its own
    // Invoke-capable button. Never send keyboard events to a background window.
    bool CanCompose(PanelView v,ViewState st){
       if(v.IsFocused||st.Editor==null||st.SubmitButton==null||!st.Idle||st.Value!=""||
          Native.GetForegroundWindow()!=target.Handle||!TargetStillSelected())return false;
       object vp,ip;
       if(!st.Editor.TryGetCurrentPattern(ValuePattern.Pattern,out vp)||((ValuePattern)vp).Current.IsReadOnly||
          !st.SubmitButton.TryGetCurrentPattern(InvokePattern.Pattern,out ip))return false;
       original=st.EditorHost;
       editorId=st.Editor.GetRuntimeId();buttonId=st.SubmitButton.GetRuntimeId();
       return ValidControls(v,st);
    }
    bool ValidControls(PanelView v,ViewState st){
       return st.Editor!=null&&st.SubmitButton!=null&&Native.Compatible(pid)&&Native.IsSkydive(pid)&&
          Native.Pid(original)==pid&&Native.IsWindowVisible(original)&&!Native.IsIconic(original)&&
          st.Editor.Current.ProcessId==pid&&st.SubmitButton.Current.ProcessId==pid&&
          SamePanel(pid,v.pid,original,st.EditorHost,st.SubmitHost,
             editorId.SequenceEqual(st.Editor.GetRuntimeId())&&buttonId.SequenceEqual(st.SubmitButton.GetRuntimeId()));
    }
    bool CanEdit(PanelView v,ViewState st){
       if(background)return ValidControls(v,st)&&Native.GetForegroundWindow()==target.Handle;
       return Matches(v)&&st.Editor!=null&&st.EditorHost==original&&st.Editor.Current.HasKeyboardFocus;
    }
    static bool SafeHost(PanelView v){return v.IsFocused&&Native.IsSkydive(v.pid)&&Native.Compatible(v.pid);}
    internal static IntPtr Host(int pid){
        return Native.Windows().FirstOrDefault(h=>{
           if(Native.Pid(h)!=pid||!Native.IsWindowVisible(h)||Native.Class(h)!="WinUIDesktopWin32WindowClass")return false;
           Native.Rect b;Native.GetWindowRect(h,out b);return b.W>275&&b.H>60;
        });
    }
    internal static bool EmptyPanel(ViewState s,bool sameHost){
       return sameHost&&!s.Busy&&!s.Voice&&!s.Error&&!LiveSession.Blocked(s.Notice)&&s.Value==""&&s.Stop==null;
    }
    bool CanLeave(PanelView view,ViewState s){
       return view.pid==pid&&view.root==target.PanelWindow&&view.IsFocused&&
           s.Editor!=null&&EmptyPanel(s,s.EditorHost==view.root)&&s.Editor.Current.ProcessId==pid&&
           s.Editor.Current.HasKeyboardFocus&&ViewState.Read(s.Editor)=="";
    }
    internal static bool WaitForTarget(Func<IntPtr> front,IntPtr source,IntPtr destination,Func<bool> keepWaiting,Action pause){
       for(;;){
          var window=front();
          if(window==destination)return true;
          if((window!=source&&window!=IntPtr.Zero)||!keepWaiting())return false;
          pause();
       }
    }
    // A successful foreground request can be asynchronous. Wait through a
    // temporary absence of a foreground window without sending more actions.
    bool LeaveComposer(IntPtr source,uint? stamp,Func<bool> ready,string guard){
       Func<bool> valid=()=>!job.Cancelled&&Native.ActiveDesktop()&&Native.ProcessId()==pid&&
           target.ReadyToSend()&&Native.IsWindowEnabled(target.Handle)&&Native.NormalKeys();
       if(!ready()||!valid()||Native.GetForegroundWindow()!=source||Native.InputStamp()!=stamp)return false;
       bool accepted=Native.SetForegroundWindow(target.Handle);
       if(!accepted&&Native.GetForegroundWindow()==source){
          var window=AutomationElement.FromHandle(target.Handle);
          if(window.Current.ProcessId!=target.Pid||!ready()||!valid())return false;
          var transfer=new FocusTransfer(source,stamp);
          if(job.Cancelled||Native.GetForegroundWindow()!=source||Native.InputStamp()!=stamp||!Native.NormalKeys())return false;
          transfer.FocusPanelTarget(window);
          if(Native.InputStamp()!=stamp&&!transfer.Settle(target.Handle,valid,ref stamp)){
             Debug[guard]=transfer.Guard;return false;
          }
       }
       var wait=Stopwatch.StartNew();
       if(!WaitForTarget(Native.GetForegroundWindow,source,target.Handle,
          ()=>wait.ElapsedMilliseconds<1200&&!job.Cancelled&&Native.InputStamp()==stamp&&Native.NormalKeys(),
          ()=>Thread.Sleep(12)))return false;
       return valid()&&Native.GetForegroundWindow()==target.Handle&&Native.InputStamp()==stamp;
    }
    bool ReleasePanel(PanelView view,ViewState state){
       var clock=Stopwatch.StartNew();
       var source=target.PanelWindow;
       var stamp=target.PanelStamp;
       try{
          Debug["panel_release_guard"]="panel_changed";
          if(isTest||job.CheckHandoff||target.PanelOwner!=pid||!CanLeave(view,state)||
             !QuickRun.InputIdle(stamp,unchecked((uint)Environment.TickCount),Native.NormalKeys()))return false;
          Func<bool> ready=delegate{
             if(Native.InputStamp()!=stamp||Native.GetForegroundWindow()!=source)return false;
             var panel=PanelView.Get(pid);
             var current=ViewState.Capture(panel);
             return CanLeave(panel,current)&&Automation.Compare(current.Editor,state.Editor);
          };
          Debug["panel_release_guard"]="foreground_unconfirmed";
          if(!LeaveComposer(source,stamp,ready,"panel_release_guard"))return false;
          Debug.Remove("panel_release_guard");Debug["panel_released"]=true;
          return true;
       }catch{return false;}
       finally{Debug["panel_release_ms"]=clock.ElapsedMilliseconds;}
    }
    public string Prepare(){
       var v=PanelView.Get();pid=v.pid;
       if(pid==0)return "skydive_not_running";
       if(!Native.Compatible(pid))return "integrity_mismatch";
       var st=ViewState.Capture(v);
       if(target!=null&&target.PanelWindow!=IntPtr.Zero){
           if(!ReleasePanel(v,st))return "target_not_foreground";
           v=PanelView.Get(pid);st=ViewState.Capture(v);
           if(v.pid!=pid||Native.GetForegroundWindow()!=target.Handle)return "target_not_foreground";
       }
       if(job.CheckHandoff&&st.Busy){
           // The elevated panel is only visible here. Never expand it while a
           // preceding task is winding down, and never wait out changed input.
           var stamp=Native.InputStamp();
           var wait=Stopwatch.StartNew();
           do{
               if(st.Voice||st.Error||!String.IsNullOrEmpty(st.Value)||job.Cancelled||!stamp.HasValue||
                  Native.InputStamp()!=stamp||!TargetStillSelected()||!Native.NormalKeys())return "handoff_changed";
               if(wait.ElapsedMilliseconds>=2500)return "handoff_not_ready";
               Thread.Sleep(70);
               v=PanelView.Get(pid);
               if(v.pid!=pid)return "session_changed";
               st=ViewState.Capture(v);
               panelWait=wait.ElapsedMilliseconds;
           }while(st.Busy);
           if(st.Error||Native.InputStamp()!=stamp)return "handoff_changed";
       }
       if(job.CheckHandoff&&!job.Confirm(Job.HandoffCheck))return "handoff_changed";
       if(st.Busy||st.Voice)return "skydive_busy_or_voice";
       if(!string.IsNullOrEmpty(st.Value))return "existing_draft";
       if(!TargetStillSelected())return "target_not_foreground";
       if(st.Collapsed&&st.Expand!=null&&st.Editor==null&&!job.Cancelled){
           object press;
           if(st.Expand.Current.ProcessId!=pid||!st.Expand.Current.IsEnabled)return "wrong_owner";
           if(!st.Expand.TryGetCurrentPattern(InvokePattern.Pattern,out press))return "cannot_expand";
           ((InvokePattern)press).Invoke();Debug["expanded"]=true;
           var expand=Stopwatch.StartNew();
           do{
              if(job.Cancelled)return "cancelled_before_send";
              v=PanelView.Get(pid);if(v.pid!=pid)return "session_changed";
              st=ViewState.Capture(v);
              if(st.Voice||st.Busy||!String.IsNullOrEmpty(st.Value))return "busy_or_existing_draft";
              if(st.Editor!=null&&st.Idle)break;
              Thread.Sleep(16);
           }while(expand.ElapsedMilliseconds<600);
       }
#if !SKYDIVE_PANEL_FIXTURE
       if(CanCompose(v,st)){background=true;return null;}
#endif
       if(!v.IsFocused){
           if(!TargetStillSelected()||job.Cancelled)return "target_not_foreground";
           var host=Host(pid);
           if(host!=IntPtr.Zero)Native.SetForegroundWindow(host);
           var focus=Stopwatch.StartNew();
           do{
              v=PanelView.Get(pid);
              if(v.pid!=pid)return "session_changed";
              if(v.IsFocused||job.Cancelled)break;
              if(!TargetStillSelected())return "target_not_foreground";
              Thread.Sleep(12);
           }while(focus.ElapsedMilliseconds<180);
           if(!v.IsFocused&&!job.Cancelled&&st.Editor!=null&&TargetStillSelected()){
              try{st.Editor.SetFocus();}catch{}
           }
       }
       var timer=Stopwatch.StartNew();
       do{
         v=PanelView.Get(pid);
         if(v.pid!=pid)return "session_changed";
         if(job.Cancelled)return "cancelled_before_send";
         if(SafeHost(v))break;
         Thread.Sleep(timer.ElapsedMilliseconds<300?15:60);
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
#if SKYDIVE_PANEL_FIXTURE
       // Only this test binary leaves a checked empty panel in front.
       // Exit before Stage so no instruction is written or submitted.
       return "test_panel_ready";
#else
       return null;
#endif
    }
    bool Matches(PanelView v){return v.pid==pid&&SafeHost(v)&&v.root==original;}
    public string Stage(string text){
       var v=PanelView.Get(pid);var st=ViewState.Capture(v);
       if(!CanEdit(v,st)||!TargetStillSelected()||!st.Idle||!String.IsNullOrEmpty(st.Value)||job.Cancelled)return "unsafe_focus";
       draft=text;object pat;
       if(st.Editor!=null&&st.Editor.TryGetCurrentPattern(ValuePattern.Pattern,out pat)&&!((ValuePattern)pat).Current.IsReadOnly){
          if(!CanEdit(v,st))return "draft_focus_lost";
          ((ValuePattern)pat).SetValue(text);
          Debug["input"]="UIA";
       }else{
          if(background||st.Editor==null||!st.Editor.Current.HasKeyboardFocus)return "unsafe_focus";
          v.Text(text);
          Debug["input"]="unicode";
       }
       int stable=0;
       var timer=Stopwatch.StartNew();
       while(timer.ElapsedMilliseconds<3900){
          if(job.Cancelled)return "cancelled_before_send";
          if(timer.ElapsedMilliseconds!=0||stable>0)Thread.Sleep(timer.ElapsedMilliseconds<240?8:45);
          v=PanelView.Get(pid);st=ViewState.Capture(v);
          if(v.pid!=pid||job.Cancelled)return "session_changed";
          if(CanEdit(v,st)&&!st.Busy&&!st.Voice&&st.Value==text){
             stable++;
             // Three matching snapshots followed by an independent live read at
             // Submit. The old fixed delay also penalized a fully ready editor.
             if(stable>=3&&(!background||st.SubmitButton.Current.IsEnabled))break;
          }else stable=0;
       }
       Debug["length"]=st.Value==null?-1:st.Value.Length;
       Debug["stage_controls"]=st.Controls.ToArray();Debug["stable"]=stable;
       Debug["bounds"]=new[]{v.bounds.W,v.bounds.H};
       if(!CanEdit(v,st)||st.Voice||st.Busy)return "draft_focus_lost";
       if(stable>=3&&st.Value==text)return null;
       return "draft_unconfirmed";
    }
    // Only the verified original Skydive editor may accept a continuation.
    int revision;
    string Append(Change change){
       if(change.Number!=revision+1||job.Goal==null||target==null)return "session_changed";
       string text=job.Goal.Continuation(change.Text,change.Number);
       Func<bool> current=()=>Change.Fresh(change.Start)&&!job.Cancelled&&job.NativeState=="pending"&&Native.IsSkydive(pid);
       if(isTest||handedBack||!job.Submitted||job.Cancelled||job.NativeState!="pending"||!current())return "session_changed";
       var v=PanelView.Get(pid);
       var s=ViewState.Capture(v);
       if(!s.Busy||s.Stop==null||s.Error||s.Voice||LiveSession.Blocked(s.Notice)||!String.IsNullOrEmpty(s.Value))return "not_available";
       if(Native.GetForegroundWindow()!=target.Handle||!target.ReadyToSend()||!Native.IsWindowEnabled(target.Handle)||
          !Native.NormalKeys()||!Native.ActiveDesktop())return "target_not_ready";
       // Let any preceding native action finish before opening the editor.
       if(change.Answer){
          var prior=Native.InputStamp();
          Thread.Sleep(125);
          if(!prior.HasValue||prior!=Native.InputStamp()||!current()||!Native.NormalKeys()||
             Native.GetForegroundWindow()!=target.Handle||!target.ReadyToSend()){
             Debug["reply_focus_guard"]="before_open";return "input_changed";
          }
       }
       var stamp=Native.InputStamp();
       if(!stamp.HasValue||!Native.Compatible(pid)||Native.ProcessId()!=pid)return "input_changed";
       FocusTransfer transfer=null;
       if(s.Editor==null){
          object expand;
          if(!s.Collapsed||s.Expand==null||s.Expand.Current.ProcessId!=pid||!s.Expand.Current.IsEnabled||
             !s.Expand.TryGetCurrentPattern(InvokePattern.Pattern,out expand))return "not_expandable";
          if(job.Cancelled||!current()||Native.InputStamp()!=stamp||Native.GetForegroundWindow()!=target.Handle)return "interrupted";
          if(change.Answer)transfer=new FocusTransfer(target.Handle,stamp,change.Acted?taskOrigin:null);
          ((InvokePattern)expand).Invoke();
       }
       var timer=Stopwatch.StartNew();
       bool requested=false,focused=false;
       uint? changed=null;
       do{
          v=PanelView.Get(pid);s=ViewState.Capture(v);
          if(job.Cancelled||v.pid!=pid||job.NativeState!="pending"||s.Voice||s.Error||!String.IsNullOrEmpty(s.Value)||
             !TargetStillSelected(true)||LiveSession.Blocked(s.Notice))return "change_during_open";
          if(!Native.NormalKeys())return "input_changed";
          var observed=Native.InputStamp();
          if(observed!=stamp||changed.HasValue){
             if(transfer==null||!current()||!observed.HasValue||changed.HasValue&&observed!=changed){
                Debug["reply_focus_guard"]=changed.HasValue?"multiple_changes":"unexpected_input";return "input_changed";
             }
             changed=observed;
             // Expansion may activate the panel before the editor is present.
             // Never issue another activation while a change is unresolved.
             if(s.Editor==null||!v.IsFocused||v.root!=s.EditorHost||!s.Editor.Current.HasKeyboardFocus){
                if(timer.ElapsedMilliseconds>=180){Debug["reply_focus_guard"]=s.Editor==null?"missing_editor":"editor_focus";return "input_changed";}
                Thread.Sleep(12);continue;
             }
             IntPtr destination=s.EditorHost;
             var editor=s.Editor;
             Func<bool> exact=delegate{
                if(!current()||!target.ReadyToSend()||!Native.IsWindowEnabled(target.Handle))return false;
                var panel=PanelView.Get(pid);
                if(!panel.IsFocused||panel.root!=destination||panel.pid!=pid)return false;
                var snapshot=ViewState.Capture(panel);
                return snapshot.Editor!=null&&snapshot.EditorHost==destination&&snapshot.Editor.Current.HasKeyboardFocus&&
                    Automation.Compare(editor,snapshot.Editor)&&snapshot.Value==""&&snapshot.Busy&&snapshot.Stop!=null&&
                    !snapshot.Error&&!snapshot.Voice&&!LiveSession.Blocked(snapshot.Notice);
             };
             if(!transfer.Settle(destination,exact,ref stamp)||stamp!=changed){
                Debug["reply_focus_guard"]=transfer.Guard;return "input_changed";
             }
             changed=null;transfer=null;Debug["reply_focus_settled"]=true;
          }
          if(s.Editor!=null&&s.EditorHost!=IntPtr.Zero&&s.Value==""){
             if(v.IsFocused&&v.root==s.EditorHost&&s.Editor.Current.HasKeyboardFocus)break;
             // Expansion may activate the editor asynchronously. Give the
             // verified host the first chance to restore its own focus.
             if(!requested&&Native.GetForegroundWindow()==target.Handle&&current()&&
                Native.Pid(s.EditorHost)==pid&&Native.IsWindowVisible(s.EditorHost)&&
                Native.InputStamp()==stamp){
                requested=true;
                if(change.Answer&&transfer==null)transfer=new FocusTransfer(target.Handle,stamp,change.Acted?taskOrigin:null);
                Native.SetForegroundWindow(s.EditorHost);
             }else if(!focused&&timer.ElapsedMilliseconds>=180&&Native.GetForegroundWindow()==s.EditorHost&&
                      v.root==s.EditorHost&&!s.Editor.Current.HasKeyboardFocus&&current()&&Native.InputStamp()==stamp){
                focused=true;s.Editor.SetFocus();
             }
          }
          Thread.Sleep(12);
       }while(timer.ElapsedMilliseconds<580);
       if(!v.IsFocused||s.Editor==null||s.Value!=""||s.EditorHost!=v.root||!s.Editor.Current.HasKeyboardFocus)return "no_editor";
       if(!s.Busy||s.Stop==null)return "not_busy";
       if(change.Answer){
          if(!job.Confirm(Job.ReplyCheck)){Debug["reply_focus_guard"]="question_changed";return "input_changed";}
          releaseHost=v.root;releaseStamp=stamp;releaseEditor=s.Editor;
#if SKYDIVE_INTERRUPT_REPLY
          // Exercise cleanup after expansion, without writing any answer.
          return "not_available";
#endif
       }
       object pat;
       if(!s.Editor.TryGetCurrentPattern(ValuePattern.Pattern,out pat)||((ValuePattern)pat).Current.IsReadOnly)return "no_value_pattern";
       IntPtr host=v.root;
       int[] identity=s.Editor.GetRuntimeId();
       if(job.Cancelled||!current()||!target.ReadyToSend()||!Native.IsWindowEnabled(target.Handle)||!v.IsFocused||
          Native.InputStamp()!=stamp||ViewState.Read(s.Editor)!="")return "interrupted";
       releaseEditor=null;
       adjustHost=host;adjustId=identity;adjustStamp=stamp;adjusting=text;
       ((ValuePattern)pat).SetValue(text);
       for(int n=0;n<3;n++){
          if(n==2&&!job.Confirm(change.Number))return "commit_changed";
          Thread.Sleep(9);
          v=PanelView.Get(pid);s=ViewState.Capture(v);
          if(job.Cancelled||!v.IsFocused||v.root!=host||!s.Busy||s.Stop==null||s.Error||s.Voice||
             LiveSession.Blocked(s.Notice)||s.Editor==null||s.EditorHost!=host||!s.Editor.Current.HasKeyboardFocus||
             !identity.SequenceEqual(s.Editor.GetRuntimeId())||s.Value!=text||Native.InputStamp()!=stamp)return "draft_changed";
       }
       if(job.Cancelled||job.NativeState!="pending"||!Native.NormalKeys()||!Native.ActiveDesktop()||!target.ReadyToSend()||!Native.IsWindowEnabled(target.Handle)||
          !current()||ViewState.Read(s.Editor)!=text||Native.InputStamp()!=stamp||!v.IsFocused)return "commit_changed";
       revision=change.Number;original=host;background=false;draft=text;
       adjusting=null;
       v.Key(13);
       submittedAt=job.Age.ElapsedMilliseconds;
       inputStamp=Native.InputStamp();handoff=null;observedMs=-1;
       return "submitted";
    }
    // Before staging, an interrupted reply may leave our empty composer in
    // front. The original question and the exact UIA editor must still match.
    IntPtr releaseHost;
    uint? releaseStamp;
    AutomationElement releaseEditor;
    void ReturnAfterOpen(){
       try{
          Debug["reply_focus_return"]="skipped";
          Func<bool> ready=delegate{
             if(job.Cancelled||job.NativeState!="pending"||Native.GetForegroundWindow()!=releaseHost||
                Native.InputStamp()!=releaseStamp||!job.Confirm(Job.ReplyCheck))return false;
             var panel=PanelView.Get(pid);
             var state=ViewState.Capture(panel);
             return panel.IsFocused&&panel.root==releaseHost&&state.EditorHost==releaseHost&&state.Editor!=null&&
                 Automation.Compare(releaseEditor,state.Editor)&&state.Editor.Current.HasKeyboardFocus&&
                 state.Value==""&&state.Busy&&state.Stop!=null&&!state.Voice&&!state.Error&&!LiveSession.Blocked(state.Notice)&&
                 job.NativeState=="pending"&&ViewState.Read(state.Editor)==""&&panel.IsFocused;
          };
          if(LeaveComposer(releaseHost,releaseStamp,ready,"reply_focus_return"))Debug["reply_focus_return"]="target";
       }catch{Debug["reply_focus_return"]="unknown";}
       finally{releaseEditor=null;}
    }
    string adjusting;
    bool ContinueJob(Change change){
       string state="unconfirmed";
       try{state=Append(change);}
       catch{ /* No retry after an uncertain editor operation. */ }
       if(releaseEditor!=null)ReturnAfterOpen();
       if(adjusting!=null){
          // A failed confirmation can leave our own draft. Clear only an exact
          // unchanged match in the still focused original composer.
          state="draft_possible";
          try{
             var v=PanelView.Get(pid);
             var s=ViewState.Capture(v);
             object pattern;
             if(!job.Cancelled&&job.NativeState=="pending"&&v.IsFocused&&v.root==adjustHost&&s.EditorHost==adjustHost&&
                !s.Voice&&s.Editor!=null&&s.Editor.Current.HasKeyboardFocus&&s.Value==adjusting&&
                Native.InputStamp()==adjustStamp&&s.Editor.TryGetCurrentPattern(ValuePattern.Pattern,out pattern)&&
                adjustId.SequenceEqual(s.Editor.GetRuntimeId())&&ViewState.Read(s.Editor)==adjusting&&v.IsFocused){
                 ((ValuePattern)pattern).SetValue("");
                 if(ViewState.Read(s.Editor)=="")state="commit_changed";
             }
          }catch{}
          adjusting=null;
       }
       job.Outcome(change.Number,state);
       return state=="submitted";
    }
    IntPtr adjustHost;
    int[] adjustId;
    uint? adjustStamp;
    public void Submit(System.Action posting){
       if(job.CheckHandoff&&!job.Confirm(Job.HandoffCheck))throw new ApplicationException("handoff_changed");
       var v=PanelView.Get();var st=ViewState.Capture(v);
       if(job.Cancelled||v.pid!=pid||!CanEdit(v,st)||st.Busy||st.Voice||!TargetStillSelected())throw new ApplicationException("unsafe_to_submit");
       if(st.Value!=draft||ViewState.Read(st.Editor)!=draft)throw new ApplicationException("draft_changed");
       taskOrigin=FocusTransfer.Position();
       object p;
       if(st.SubmitButton!=null&&st.SubmitButton.Current.IsEnabled&&st.SubmitButton.TryGetCurrentPattern(InvokePattern.Pattern,out p)){
          posting();((InvokePattern)p).Invoke();Debug["commit"]="button";
       }else if(!background){v.Key(13,posting); Debug["commit"]="enter";}
       else throw new ApplicationException("submit_button_changed");
       submittedAt=job.Age.ElapsedMilliseconds;
       inputStamp=Native.InputStamp();
    }
    internal static bool MayReturnFocus(bool eligible,bool sameTarget,bool interrupted,
        uint? stamp,uint? now,long delay,bool acceptedReply=false){
       return eligible&&sameTarget&&!interrupted&&stamp.HasValue&&stamp==now&&delay>=0&&delay<=(acceptedReply?850:450);
    }
    // Collapse can reactivate the exact window that was in front before
    // this job acquired the target. Allow one immediate correction only
    // when the same owner and input sample still match.
    void ObserveHandoff(PanelView v,ViewState s){
       if(observedMs>=0||target==null||submittedAt==0)return;
       try{
          var front=Native.GetForegroundWindow();
          long elapsed=job.Age.ElapsedMilliseconds-submittedAt;
          // Windows can accept activation before switching the foreground.
          // Observe passively on subsequent panel samples, never retry activation.
          if(front==target.Handle)observedMs=elapsed;
          if(handoff!=null)return;
          handoffMs=elapsed;
          if(front==target.Handle){handoff="native";return;}
          bool missing=front==IntPtr.Zero;
          bool accepted=revision>0&&job.NativeState=="pending"&&(missing||front==original)&&s.Busy&&
              s.Stop!=null&&String.IsNullOrEmpty(s.Value)&&!LiveSession.Blocked(s.Notice);
          long limit=accepted?850:450;
          if(missing){
             if(elapsed>limit||job.Cancelled||s.Voice||s.Error||inputStamp!=Native.InputStamp()||
                Native.DesktopState()!="no_foreground"){handoff="no_foreground";return;}
             if(!s.Busy||elapsed<60)return;
          }
          bool shell=!missing&&Native.ShellSurface(front);
          bool initial=target.IsPrior(front);
          if(background||(!missing&&!shell&&!initial&&front!=original)||v.pid!=pid||!Native.IsSkydive(pid)){
             handoff=background?"background":target.Prior==IntPtr.Zero?"no_prior":front==target.Prior?"prior_blocked":
                 Native.Pid(front)==target.PriorPid?"prior_owner":"other";return;
          }
          if(job.Cancelled||s.Error||s.Voice||!String.IsNullOrEmpty(s.Value)&&s.Value!=draft){
             handoff="interrupted";return;
          }
          if(!s.Busy&&handoffMs<=450)return;
          bool valid=target.ReadyToSend()&&Native.IsWindowEnabled(target.Handle);
          bool interrupted=!s.Busy||job.Cancelled||job.NativeState!=null&&!(revision>0&&job.NativeState=="pending")||!Native.NormalKeys()||
              (!missing&&!Native.IsWindowEnabled(front))||!Native.ActiveDesktop();
          var stamp=Native.InputStamp();
          if(!MayReturnFocus(Native.GetForegroundWindow()==front,valid,interrupted,inputStamp,
                             stamp,job.Age.ElapsedMilliseconds-submittedAt,accepted)){
             handoff=stamp!=inputStamp?"new_input":"skipped";return;
          }
          if(job.Cancelled||(missing&&Native.DesktopState()!="no_foreground")||(initial&&!target.IsPrior(front))||Native.GetForegroundWindow()!=front||Native.InputStamp()!=inputStamp){
             handoff="interrupted";return;
          }
          handoff=Native.SetForegroundWindow(target.Handle)?(missing?"foreground_return":shell?"shell_return":initial?"initial_return":"panel_return"):"denied";
          if(Native.GetForegroundWindow()==target.Handle)observedMs=job.Age.ElapsedMilliseconds-submittedAt;
       }catch{handoff="unknown";}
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
       var v=PanelView.Get(pid);if(v.pid!=pid)throw new ApplicationException("session_changed");
       var st=ViewState.Capture(v);
       ObserveHandoff(v,st);
       if(isTest)Debug["connection_error"]=st.Error;
       if(st.Slow) Debug["slow_connection"]=true;
       if(st.Error) Debug["connection_error"]=true;
       if(!Debug.ContainsKey("activity_controls")||st.Busy&&!Debug.ContainsKey("working_controls")){
           Debug[st.Busy?"working_controls":"activity_controls"]=st.Controls.ToArray();
       }
       if(st.Voice||(!string.IsNullOrEmpty(st.Value)&&st.Value!=draft)){handedBack=true;return "manual_takeover";}
       if(!isTest&&job.SteeringOpen&&job.Goal!=null&&job.Submitted&&!job.Cancelled){
          var change=job.TakeChange();
          if(change!=null){
             if(ContinueJob(change))return "working";
             if(job.Cancelled||job.NativeState!="pending")return "uncertain";
             var now=ViewState.Capture(PanelView.Get(pid));
             if(now.Voice||!String.IsNullOrEmpty(now.Value)){handedBack=true;return "manual_takeover";}
          }
       }
       if(!isTest&&job.Submitted&&!job.Cancelled){
          job.SetHint(st.Hint);
          if(st.Hint!=null&&st.Hint!=st.Working)Debug["last_notice"]=st.Hint;
       }
       if(st.Busy)Debug["active_seen"]=true;
       if(!st.Busy&&Debug.ContainsKey("active_seen"))Debug["end_controls"]=st.Controls.ToArray();
       if(st.Busy)return "working";
       if(st.Error&&!isTest)return "connection_error";
       if(st.Idle)return "idle";
       if(!st.Visible&&st.Controls.Count==0)return "hidden";
       return "uncertain";
    }
    internal bool StopQuestion(int panel,Func<bool> confirm){
        pid=panel;
        if(!Native.ActiveDesktop()||!Native.IsSkydive(pid)||!Native.Compatible(pid)||!Native.NormalKeys())return false;
        if(!TryStop(confirm))return false;
        var timer=Stopwatch.StartNew();
        int quiet=0;
        while(timer.ElapsedMilliseconds<2600){
            Thread.Sleep(140);
            var v=PanelView.Get(pid);
            if(v.pid!=pid||!Native.IsSkydive(pid))return false;
            var s=ViewState.Capture(v);
            if(s.Voice||s.Error||!String.IsNullOrEmpty(s.Value))return false;
            quiet=!s.Busy&&(s.Idle||!s.Visible&&s.Count==0)?quiet+1:0;
            if(quiet>=2)return true;
        }
        return false;
    }
    public bool TryStop(){return TryStop(()=>job.Confirm(Job.StopCheck));}
    bool TryStop(Func<bool> confirm){
        var v=PanelView.Get(pid);
        if(v.pid!=pid)return false;
        var s=ViewState.Capture(v);object ip;
        if(!s.Busy||s.Voice||s.Stop==null||!String.IsNullOrEmpty(s.Value)||
           job.NativeState!=null&&job.NativeState!="pending")return false;
        var stamp=Native.InputStamp();
        if(!stamp.HasValue||!s.Stop.TryGetCurrentPattern(InvokePattern.Pattern,out ip)||!confirm())return false;
        var current=PanelView.Get(pid);
        if(current.pid!=pid||!Native.IsSkydive(pid)||!Native.ActiveDesktop())return false;
        var latest=ViewState.Capture(current);
        if(!latest.Busy||latest.Voice||latest.Stop==null||!String.IsNullOrEmpty(latest.Value)||
           !Automation.Compare(s.Stop,latest.Stop)||Native.InputStamp()!=stamp||
           job.NativeState!=null&&job.NativeState!="pending")return false;
        ((InvokePattern)ip).Invoke();return true;
    }
    internal void Finish(){
        if(handedBack||draft==null||!job.Submitted||job.Cancelled||
           job.NativeState=="takeover"||job.NativeState=="question"||job.NativeState=="failed")return;
        try{
           var v=PanelView.Get(pid);if(v.pid!=pid)return;
           var s=ViewState.Capture(v);if(s.Voice||s.Busy||s.Error)return;
           // Never expand a collapsed panel or synthesize Escape at the end.
           // Either can return Windows focus to the chat application.
           if(s.Editor==null){cleanup="left_collapsed";return;}
           if(s.Value==draft&&s.EditorHost==original&&Native.Pid(original)==pid&&
              (!background||ValidControls(v,s))&&ViewState.Read(s.Editor)==draft){
              ((ValuePattern)s.Editor.GetCurrentPattern(ValuePattern.Pattern)).SetValue("");
              Thread.Sleep(120);
              Debug["cleared_restored_draft"]=ViewState.Read(s.Editor)=="";
              cleanup=true.Equals(Debug["cleared_restored_draft"])?"own_draft_cleared":"check_draft";
           }
        }catch{}
    }
    public bool ClearOwnDraft(){
       var v=PanelView.Get(pid);
       var st=ViewState.Capture(v);
       if(!CanEdit(v,st))return false;
       if(st.Idle&&String.IsNullOrEmpty(st.Value))return true;
       if(st.Busy||st.Voice||st.Editor==null||st.Value!=draft||ViewState.Read(st.Editor)!=draft)return false;
       object pat;
       if(!st.Editor.TryGetCurrentPattern(ValuePattern.Pattern,out pat))return false;
       ((ValuePattern)pat).SetValue("");
       return ViewState.Read(st.Editor)=="";
    }
 }
}
