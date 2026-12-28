using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Text;
using System.IO.Pipes;
using System.Security.Principal;
using System.Security.AccessControl;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using D=System.Collections.Generic.Dictionary<string,object>;
namespace SkydiveBridge {
 // Only window group transitions and relative times are recorded. No text, titles, input,
 // screenshots or unrelated process identifiers are captured.
 internal sealed class FocusTrace:IDisposable {
    readonly int target;
    readonly Stopwatch clock;
    readonly List<string> transitions=new List<string>();
    readonly object gate=new object();
    readonly Timer timer;
    IntPtr previous,firstWindow;
    string last;
    int changes,returns,chat,panels;
    bool done;
    internal FocusTrace(int pid,Stopwatch elapsed){
       target=pid;clock=elapsed;
       Sample(null);
       timer=new Timer(Sample,null,25,25);
    }
    static string Group(IntPtr h,int target){
       if(h==IntPtr.Zero)return "none";
       int pid=Native.Pid(h);
       if(pid==target&&pid>0)return "target";
       switch((Native.BinName(pid)??"").ToLowerInvariant()){
          case "skydive.exe":return "panel";
          case "chatgpt.exe":return "chat";
          case "explorer.exe":return Native.ShellSurface(h)?"shell":"explorer";
          case "t3 code.exe":case "t3code.exe":case "codex.exe":return "host";
          case "skydivemcp.exe":case "bridgefixture.exe":return "bridge";
          case "":return "unknown";
          default:return "other";
       }
    }
    void Sample(object unused){
       lock(gate)try{
          if(done)return;
          IntPtr h=Native.GetForegroundWindow();
          if(h==IntPtr.Zero||h==previous)return;
          if(firstWindow==IntPtr.Zero)firstWindow=h;
          string group=Group(h,target);
          if(group=="other"&&h==firstWindow)group="initial";
          if(group!=last&&transitions.Count<16)transitions.Add(clock.ElapsedMilliseconds+" "+group);
          previous=h;
          if(last!=null&&last!=group){
             changes++;
             if(group=="target")returns++;
             if(group=="panel")panels++;
             if(group=="chat")chat++;
          }
          last=group;
       }catch{}
    }
    internal D Report(){
       lock(gate){
          Sample(null);
          done=true;
          return new D{{"sample_ms",25},{"transitions",transitions.ToArray()},{"changes",changes},{"target_entries",returns},{"panel_entries",panels},{"chat_entries",chat},{"last",last??"unknown"}};
       }
    }
    public void Dispose(){lock(gate)done=true;timer.Dispose();}
 }
 internal static class Runner {
    internal static void DemoTiming(D result,Job job,long typed,long clicked){
       if(typed>=job.StartedTicks)result["first_input_ms"]=job.SinceStart(typed);
       if(clicked>=job.StartedTicks)result["first_click_ms"]=job.SinceStart(clicked);
    }
    internal static bool ShouldLaunch(bool overlay,bool host){return !overlay&&!host;}
    static void WaitForChange(IntPtr original,Job job,int limit){
       var sw=Stopwatch.StartNew();
       while(!job.Cancelled&&Native.GetForegroundWindow()==original&&sw.ElapsedMilliseconds<limit)Thread.Sleep(15);
    }
    // No activation loop. Capture a possible compositor return window
    // only on the initiating side of the verified panel connection.
    static bool ActivateTarget(Target target,Job job,uint? stamp,out string method){
       method="current";
       var before=Native.GetForegroundWindow();
       // Keep the original foreground across a verified chain. A previously
       // checked target may already be in front when dispatch begins.
       var origin=job.Parent==null?job.Origin:job.Parent.Origin;
       if(origin!=null&&origin.Window!=target.Handle&&(job.Parent!=null||before==target.Handle||before==origin.Window)){
           target.Prior=origin.Window;target.PriorPid=origin.Owner;
       }else if(before!=target.Handle&&Native.Compatible(Native.Pid(before))){
           target.Prior=before;target.PriorPid=Native.Pid(before);
       }
       if(before==target.Handle)return true;
       if(before==IntPtr.Zero&&Native.DesktopState()!="no_foreground")return false;
       if(!Native.NormalKeys()||job.Cancelled||!target.ReadyToSend()||!Native.IsWindowEnabled(target.Handle)||
          !stamp.HasValue||stamp!=Native.InputStamp()||Native.GetForegroundWindow()!=before)return false;
       // An ordinary process cannot inspect the elevated panel's draft.
       // Leave activation to the authenticated panel side before staging.
       if(job.PanelPid>0&&Native.Pid(before)==job.PanelPid&&Native.IsSkydive(job.PanelPid)){
          method="panel_pending";
          if(job.CheckHandoff||job.OriginalTarget==null||Native.Class(before)!="WinUIDesktopWin32WindowClass"||
             !QuickRun.InputIdle(stamp,unchecked((uint)Environment.TickCount),Native.NormalKeys()))return false;
          target.PanelWindow=before;target.PanelOwner=job.PanelPid;target.PanelStamp=stamp;
          return true;
       }
       method="foreground";
       if(Native.SetForegroundWindow(target.Handle))WaitForChange(before,job,180);
       if(Native.GetForegroundWindow()==before&&!job.Cancelled&&Native.NormalKeys()&&target.ReadyToSend()
          &&Native.IsWindowEnabled(target.Handle)&&Target.TitleMatches(target.Title).SequenceEqual(new[]{target.Handle})){
          // UI Automation targets the exact top-level window, never a field,
          // and only if the first request left the original foreground intact.
          try{
             var element=System.Windows.Automation.AutomationElement.FromHandle(target.Handle);
             if(job.Cancelled||!Native.NormalKeys()||Native.InputStamp()!=stamp||Native.GetForegroundWindow()!=before)return false;
             method="uia";
             bool vacant=before==IntPtr.Zero&&!job.CheckHandoff&&Native.DesktopState()=="no_foreground"&&
                 QuickRun.InputIdle(stamp,unchecked((uint)Environment.TickCount),Native.NormalKeys());
             var transfer=vacant||job.CheckHandoff&&job.PreviousStep!=null&&job.PreviousStep.OwnsWindow(before)?
                 new FocusTransfer(before,stamp,null,vacant):null;
             if(job.Cancelled||!target.ReadyToSend()||Native.GetForegroundWindow()!=before||
                !Native.NormalKeys()||!Native.ActiveDesktop()||Native.InputStamp()!=stamp)return false;
             element.SetFocus();
             if(Native.InputStamp()!=stamp){
                if(transfer==null||!transfer.Settle(target.Handle,()=>!job.Cancelled&&target.ReadyToSend()&&
                    Native.IsWindowEnabled(target.Handle)&&(vacant||job.PreviousStep.OwnsWindow(before)),ref stamp)){
                   method="uia_input_changed";return false;
                }
                method=vacant?"uia_desktop":"uia_handoff";
             }
          }catch{}
          WaitForChange(before,job,200);
       }
       return !job.Cancelled&&Native.NormalKeys()&&Native.GetForegroundWindow()==target.Handle&&
          target.ReadyToSend()&&Native.InputStamp()==stamp&&Native.ActiveDesktop();
    }
    internal static D Status(bool busy){
       int id=Native.ProcessId();int self=Native.Mine;int dest=Native.Level(id);
       string desktop=Native.DesktopState();
       bool install=id!=0||Native.IsInstalled(),available=Native.Interactive(desktop),safe=Native.Compatible(id);
       bool vis=false,focus=false,editable=false,draft=false,working=false,voice=false,empty=false;
       if(id!=0){
          var v=PanelView.Get(id);
          vis=v.overlay!=IntPtr.Zero;focus=v.IsFocused;
          if(safe&&vis)try{
             var s=ViewState.Capture(v);
             editable=s.Editor!=null&&s.Value!=null;draft=!String.IsNullOrEmpty(s.Value);
             working=s.Busy;voice=s.Voice;empty=s.Idle;
          }catch{}
       }
       string state=!install?"not_installed":!available?"desktop_unavailable":busy?"bridge_busy":id==0?"not_started":!safe?(Server.PanelUac?"uac_on_demand":"integrity_mismatch"):working||voice?"busy_or_voice":draft?"existing_draft":!vis?"closed":!editable?"editor_unconfirmed":!empty?"not_idle":"ready";
       return new D{{"ok",true},{"state",state},{"ready",state=="ready"},{"uac_on_demand",Server.PanelUac},{"can_request",new[]{"uac_on_demand","ready","closed"}.Contains(state)},{"installed",install},{"running",id!=0},{"package",Native.Release(id)},
          {"pid",id},{"mcp_level",self},{"skydive_level",dest},{"desktop",available},{"desktop_state",desktop},{"open",vis},{"focused",focus},{"busy",busy},{"ui_checked",safe&&vis},{"draft",draft},{"voice",voice},{"working",working}};
    }
    internal static bool Bool(D d,string name){
       if(!d.ContainsKey(name))return false;
       if(!(d[name] is bool))throw new ApplicationException("invalid_"+name);return (bool)d[name];
    }
    internal static D Call(Job job,string tool,D args){
       bool byTitle=tool=="skydive_send"?!args.ContainsKey("target_pid"):tool=="skydive_run"&&Bool(args,"resolve_by_title");
       Requested q=Requested.Parse(tool,args,byTitle);
       bool elevated=!Server.NoUac&&(args.ContainsKey("allow_uac")?Bool(args,"allow_uac"):Server.PanelUac);q.CancelTrial=Bool(args,"cancel");
       int id=Native.ProcessId();
       string issue=Resident.Blocker(id);
       if(issue!=null)return job.Reply(issue);
       if(!Native.ActiveDesktop())return job.Reply("desktop_unavailable");
       if(id==0&&!Native.IsInstalled())return job.Reply("not_installed");
       if(job.Cancelled)return job.Reply("cancelled_before_send");
       // The panel may run above the bridge's integrity level. A disconnected
       // client can leave a live request even with no local job in progress.
       if(!byTitle&&job.PreviousStep==null){
           bool sessions,active;
           if(!Delivery.StoreAvailable(out sessions,out active))return job.Reply("result_store_unavailable");
           if(active)return job.Reply("native_task_active");
       }
       var target=q.Demo?null:byTitle?QuickRun.Resolve(job,q,elevated):new Target(q){CheckUniqueTitle=!q.Demo};
       if(job.Pinned!=null&&(target==null||target.Handle!=job.Pinned.Handle||!job.Pinned.ReadyToSend()))return job.Reply("target_changed");
       job.OriginalTarget=target;job.PanelPid=id;
       bool checkEntry=!q.Demo&&job.Events!=null&&q.CanIncludeEntryHint();
       long armed=0;
       if(id==0&&!q.Demo)return job.Reply("skydive_not_running");
       if(id!=0&&!Native.Compatible(id)&&!elevated)return job.Reply("integrity_mismatch");
       var panel=PanelView.Get(id);
       if(id!=0&&Native.Compatible(id)&&panel.overlay!=IntPtr.Zero){
          var s=ViewState.Capture(panel);
          if(s.Busy||s.Voice||!String.IsNullOrEmpty(s.Value))return job.Reply("existing_draft_or_busy");
       }
       long activateStart=0,activateMs=0;
       using(var demo=q.Demo?new Demo(q.Timeout+108):null){
       if(q.Demo){
          target=new Target(demo);
          q.Action=demo.Code;q.Title=demo.Title;q.Expected=demo.Marker;q.Pid=target.Pid;
       }
       using(var trace=new FocusTrace(target.Pid,job.Age)){
          if(!target.ReadyToSend())return job.Reply("target_changed");
          if(!q.Demo&&target.Contains())return job.Reply("precondition_already_matches");
          if(!Native.IsWindowEnabled(target.Handle))return job.Reply("target_dialog_open");
          activateStart=job.Age.ElapsedMilliseconds;
          var stamp=Native.InputStamp();
          string method;
          if(!ActivateTarget(target,job,stamp,out method)){
             var denied=job.Reply("target_not_foreground");
             denied["activation_method"]=method;
             denied["focus_trace"]=trace.Report();
             denied["activate_ms"]=job.Age.ElapsedMilliseconds-activateStart;
             denied["activation_blocked"]=job.Cancelled?"cancelled":
                  !stamp.HasValue||Native.InputStamp()!=stamp||!Native.NormalKeys()?"input_changed":
                  !target.ReadyToSend()?"target_changed":!Native.IsWindowEnabled(target.Handle)?"dialog":"foreground_denied";
             return denied;
          }
          activateMs=job.Age.ElapsedMilliseconds-activateStart;
          if(job.Events!=null){
             q.FocusedEntry=q.Demo?demo.EntryFocused():checkEntry&&target.FocusedEntry();
             if(q.Mode!=null)job.SteerTargetReady=()=>Native.GetForegroundWindow()==target.Handle&&
                 Native.IsWindowEnabled(target.Handle)&&Native.NormalKeys()&&Native.ActiveDesktop()&&
                 target.Valid()&&Native.Title(target.Handle)==target.Title&&Native.GetForegroundWindow()==target.Handle;
             if(q.Demo)job.Events.Arm(q);else job.Events.Arm(q,target.VisibleMarkers);
             armed=job.Age.ElapsedMilliseconds;
          }
          if(job.Cancelled)return job.Reply("cancelled_before_send");
          panel=PanelView.Get(id);
          bool launch=ShouldLaunch(panel.overlay!=IntPtr.Zero,panel.pid>0&&SkydiveUI.Host(panel.pid)!=IntPtr.Zero);
          if(launch){
             Native.Launch();
             var clock=Stopwatch.StartNew();
             while(!job.Cancelled&&clock.ElapsedMilliseconds<5100){
                 var v=PanelView.Get();
                 if(v.overlay!=IntPtr.Zero||v.pid>0&&SkydiveUI.Host(v.pid)!=IntPtr.Zero)break;
                 Thread.Sleep(clock.ElapsedMilliseconds<600?25:100);
             }
          }
          if(launch){id=Native.ProcessId();job.PanelPid=id;}
          if(id==0||!Native.IsSkydive(id))return job.Reply("skydive_not_running");
          if(!Native.HasUIAccess(id))return job.Reply("uiaccess_missing");
          if(job.Cancelled)return job.Reply("cancelled_before_send");
          if(!target.ReadyToSend())return job.Reply("target_changed");
          D result;
          if(!Native.Compatible(id)){
            if(!elevated)return job.Reply("integrity_mismatch");
            result=Assistant.Invoke(job,demo,q,target);
          }else{
            var ui=new SkydiveUI(job,q.Demo,target);
            result=Workflow.Execute(job,q,ui,
               delegate{return q.Demo?!demo.Closed:target.Valid();},
               delegate{return q.Demo?demo.Accepted&&demo.Clicks==1:target.Contains();});
            ui.Finish();ui.Describe(result);if(q.Demo)result["diagnostic"]=ui.Debug;
          }
          result["panel_launch"]=launch;
          result["armed_ms"]=armed;
          result["focused_editor_hint"]=q.FocusedEntry;
          if(method=="panel_pending"){
             method=true.Equals(Json.Get(result,"panel_released"))?"panel_handoff":"panel_blocked";
             if(result.ContainsKey("panel_release_ms"))activateMs+=Convert.ToInt64(result["panel_release_ms"]);
          }
          result["activation_method"]=method;
          result["activate_ms"]=activateMs;
          if(trace!=null)result["focus_trace"]=trace.Report();
          if(!q.Demo&&true.Equals(Json.Get(result,"verified"))){
             bool confirmed=false;
             try{confirmed=target.Valid()&&target.Contains();}catch{}
             if(!confirmed){result["ok"]=false;result["state"]="postcondition_lost";result["verified"]=false;}
          }
          result["wall_ms"]=job.Age.ElapsedMilliseconds;
          if(true.Equals(Json.Get(result,"submitted"))&&!true.Equals(Json.Get(result,"verified"))&&!true.Equals(Json.Get(result,"cancelled"))){
             result["requires_check"]=true;result["retry_safe"]=false;
          }
          if(q.Demo){
             DemoTiming(result,job,Interlocked.Read(ref demo.FirstTypedAt),Interlocked.Read(ref demo.FirstClickAt));
             result["button_clicks"]=demo.Clicks;
             result["code_match"]=demo.Accepted; result["typing_seen"]=demo.Typed;result["target_pressed"]=demo.Reached;result["front_samples"]=demo.FrontCount;result["samples"]=demo.CheckCount;
             if(true.Equals(Json.Get(result,"verified"))&&(!demo.Accepted||demo.Clicks!=1)){
                result["ok"]=false;result["verified"]=false;result["state"]="missing_independent_receipt";
             }
          }
          return result;
       }
       }
    }
 }
 // The panel assistant talks only to the verified Skydive composer. The parent
 // checks the target UI at its original privilege level. Never forward arbitrary
 // key events, shell commands or a caller-specified executable or output path.
 internal static class Assistant {
    [DllImport("kernel32.dll",SetLastError=true)]static extern bool GetNamedPipeClientProcessId(IntPtr h,out uint pid);
    [DllImport("kernel32.dll",SetLastError=true)]static extern bool GetNamedPipeServerProcessId(IntPtr h,out uint pid);
    static string Pipe(string s){return "SkydiveMcpLocal-"+s;}
    // Compare both kernel image paths. An assembly path may use a junction,
    // whereas the parent's process image is reported under its physical path.
    static string Exe {
       get{
          string path;
          using(var process=Process.GetCurrentProcess())Native.Package(process.Id,out path);
          if(String.IsNullOrEmpty(path))throw new ApplicationException("image_path_unavailable");
          return path;
       }
    }
    static bool Same(int id){
      string path;Native.Package(id,out path);
      return String.Equals(path,Exe,StringComparison.OrdinalIgnoreCase)&&Process.GetProcessById(id).SessionId==Process.GetCurrentProcess().SessionId;
    }
    internal static NamedPipeServerStream MakePipe(string nonce){
       var sec=new PipeSecurity();
       sec.SetAccessRuleProtection(true,false);
       sec.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User,PipeAccessRights.FullControl,AccessControlType.Allow));
       return new NamedPipeServerStream(Pipe(nonce),PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous,8192,8192,sec);
    }
    internal static bool FromChild(NamedPipeServerStream pipe,int pid){
       uint id;return GetNamedPipeClientProcessId(pipe.SafePipeHandle.DangerousGetHandle(),out id)&&id==pid;
    }
    internal static Process Launch(string mode,string nonce){
       if(Server.NoUac)throw new ApplicationException("uac_disabled");
       try{
          return Process.Start(new ProcessStartInfo(Exe,mode+" "+nonce+" "+Process.GetCurrentProcess().Id){
             UseShellExecute=true,Verb="runas",WorkingDirectory=Environment.SystemDirectory,WindowStyle=ProcessWindowStyle.Hidden});
       }catch(System.ComponentModel.Win32Exception ex){throw new ApplicationException(ex.NativeErrorCode==1223?"consent_declined":"helper_start_failed");}
    }
    internal static bool Parent(string nonce,string parent,out int pid){
       pid=0;return Regex.IsMatch(nonce,@"\A[a-f0-9]{32}\z")&&int.TryParse(parent,out pid)&&pid>0&&Same(pid);
    }
    internal static bool SameClient(NamedPipeServerStream pipe){
        uint pid;
        return GetNamedPipeClientProcessId(pipe.SafePipeHandle.DangerousGetHandle(),out pid)&&Same((int)pid);
    }
    internal static NamedPipeClientStream Connect(string nonce,int pid,int timeout=3800){
       var pipe=new NamedPipeClientStream(".",Pipe(nonce),PipeDirection.InOut,PipeOptions.None,TokenImpersonationLevel.Identification);
       try{
          pipe.Connect(timeout);uint id;
          if(!GetNamedPipeServerProcessId(pipe.SafePipeHandle.DangerousGetHandle(),out id)||id!=pid)throw new ApplicationException("wrong_parent");
          return pipe;
       }catch{pipe.Dispose();throw;}
    }
    internal static D Invoke(Job job,Demo demo,Requested q,Target target){
       TaskHelper held=null;Process once=null;
       bool keep=false;
       try{
          long started=job.Age.ElapsedMilliseconds;
          if(!q.Demo||Server.SessionPanel)held=TaskHelper.For(job);
          if(job.Cancelled)return job.Reply("cancelled_before_send");
          int pid;
          D result;
          using(var pipe=MakePipe(job.Token)){
             var ar=pipe.BeginWaitForConnection(null,null);
             if(held==null){once=Launch("--panel-once",job.Token);pid=once.Id;}
             else{held.Assign(job);pid=held.Pid;}
             if(!ar.AsyncWaitHandle.WaitOne(6000))return job.Reply("helper_unavailable");
             pipe.EndWaitForConnection(ar);
             if(!FromChild(pipe,pid))return job.Reply("helper_identity_mismatch");
             if(job.Cancelled||(q.Demo?demo.Closed:!target.Valid()))return job.Reply("cancelled_before_send");
             if(!q.Demo&&target.CheckUniqueTitle&&!target.ReadyToSend())return job.Reply("target_changed");
             if(!q.Demo&&target.Contains())return job.Reply("precondition_already_matches");
             long ready=job.Age.ElapsedMilliseconds;
             result=Exchange(pipe,job,demo,q,target);
             result["pre_helper_ms"]=started;
             result["helper_ready_ms"]=ready-started;
          }
          bool reuse=held!=null&&held.Uses>1;
          result["uac"]=true;
          result["uac_requested"]=!reuse;
          result["helper_reused"]=reuse;
          result["helper_pid"]=pid;
          if(held==null)result["helper_exited"]=once.WaitForExit(2300);
          else{
             string state=Json.Str(result,"state");
             keep=held.Returned(job)&&!job.Cancelled&&!Server.Closing&&
                (state=="verified"||state=="idle_unverified"||Server.ReviewPending(result)||
                 state=="needs_input"&&Server.SessionPanel||state=="skydive_busy"&&!Server.SessionPanel);
             result["helper_exited"]=!keep&&held.Close();
          }
          result["task_helper_active"]=keep;
          if(!keep&&!true.Equals(result["helper_exited"])){
             result["state"]="helper_exit_unconfirmed";result["ok"]=false;result["verified"]=false;
          }
          return result;
       }finally{
          if(held!=null&&!keep)held.Close();
          if(once!=null)once.Dispose();
       }
    }
    internal static D Payload(Requested q){
       D payload=new D{{"demo",q.Demo},{"title",q.Title},{"timeout_sec",q.Timeout},{"cancel",q.CancelTrial}};
       if(q.Demo)payload["code"]=q.Action;
       else{
          payload["target_pid"]=q.Pid;payload["window_title"]=q.Title;
          payload["instruction"]=q.Action;payload["expected_text"]="checked_by_parent";
          payload["draft_only"]=q.DraftOnly;
          if(q.Mode!=null)payload["session_mode"]=q.Mode;
          if(q.Guide!=null)payload["guide_mode"]=q.Guide;
          if(!String.IsNullOrEmpty(q.DoneWhen))payload["done_when"]=q.DoneWhen;
          if(!String.IsNullOrEmpty(q.Constraints))payload["constraints"]=q.Constraints;
       }
       if(q.FocusedEntry)payload["entry_hint"]=true;
       if(q.Tag!=null)payload["tag"]=q.Tag;
       return payload;
    }
    // Only send the matched state, never native reply text, to the panel helper.
    static bool KnownState(string state){
       return state=="pending"||state=="result"||state=="unverified"||
              state=="takeover"||state=="failed"||state=="question";
    }
    internal static string Heartbeat(bool cancel,bool proof,string state){
       if(cancel)return "cancel";
       return (proof?"accepted":"alive")+(KnownState(state)?"|"+state:"");
    }
    internal static bool ApplyHeartbeat(string line,Job job,ManualResetEvent receipt){
       if(line==null||line.Length>32)return false;
       var words=line.Split('|');
       if(words.Length>2||words[0]!="alive"&&words[0]!="accepted")return false;
       if(words.Length==2&&!KnownState(words[1]))return false;
       if(words[0]=="accepted")receipt.Set();else receipt.Reset();
       if(words.Length==2)job.NativeState=words[1];
       return true;
    }
    // The helper can only publish fixed hints. The final JSON still has to
    // pass the job-token check. Keep the heartbeat and cancellation concurrent.
    internal static async System.Threading.Tasks.Task<string> ReadOutcome(StreamReader input,Job job){
        for(;;){
            string line=await input.ReadLineAsync().ConfigureAwait(false);
            if(String.IsNullOrEmpty(line))return line;
            if(line=="?9"||line=="?10"||line=="?11"&&job.Goal!=null){
                Interlocked.Exchange(ref job.GetApproval,line=="?9"?Job.StopCheck:line=="?10"?Job.HandoffCheck:Job.ReplyCheck);
                job.Wake();continue;
            }
            if(line[0]=='?'&&job.Goal!=null&&line.Length==2&&line[1]>='1'&&line[1]<='8'){
                Interlocked.Exchange(ref job.GetApproval,line[1]-'0');job.Wake();continue;
            }
            if(line[0]=='@'&&job.Goal!=null&&line.Length>2&&line.Length<40&&line[1]>='1'&&line[1]<='8'){
                job.Events.ReportChange(line[1]-'0',line.Substring(2));continue;
            }
            if(line[0]!='!')return line;
            string code=line.Substring(1);
            if(code.Length>0&&!Activity.Known(code))return null;
            job.SetHint(code.Length==0?null:code);
        }
    }
    static D Exchange(NamedPipeServerStream pipe,Job job,Demo demo,Requested q,Target target){
       using(var rw=new StreamWriter(pipe,new UTF8Encoding(false),2048,true){AutoFlush=true})
       using(var rr=new StreamReader(pipe,Encoding.UTF8,false,2048,true)){
               D payload=Payload(q);
               if(job.CheckHandoff)payload["check_handoff"]=true;
               // Windows QPC provides the same monotonic time base for both processes.
               payload["started_ticks"]=job.StartedTicks;
               if(target!=null)target.WritePanel(payload);
               if(target!=null&&target.Prior!=IntPtr.Zero){
                   payload["previous_window"]=target.Prior.ToInt64();
                   payload["previous_owner"]=target.PriorPid;
               }
               if(job.Cancelled)return job.Reply("cancelled_before_send");
               job.Submitted=true; // until the helper confirms the exact outcome, do not retry.
               rw.WriteLine(Json.Make(payload));
               var msg=ReadOutcome(rr,job);
               msg.ContinueWith(delegate(System.Threading.Tasks.Task<string> completed){job.Wake();},
                   System.Threading.Tasks.TaskContinuationOptions.ExecuteSynchronously);
               var clock=Stopwatch.StartNew();
               string phase=null;
               while(!msg.IsCompleted){
                 job.WaitForChange(phase,125,msg);
                 if(msg.IsCompleted)break;
                 if(clock.ElapsedMilliseconds>(q.Timeout+24)*1000)return job.Reply("helper_state_unknown");
                 try{
                    bool cancel=job.Cancelled||(q.Demo?demo.Closed:!target.Valid());
                    phase=job.NativeState;
                    bool yes=!cancel&&(q.Demo?demo.Accepted&&demo.Clicks==1:
                        (phase==null||phase=="result"||phase=="unverified")&&target.Contains());
                    rw.WriteLine(Heartbeat(cancel,yes,phase));
                    int n=Interlocked.Exchange(ref job.GetApproval,0);
                    if(n>0)rw.WriteLine("="+((!cancel||n==Job.StopCheck)&&job.Events!=null&&job.Events.Approve(n)?n:-1));
                    if(!cancel&&q.Mode!=null){
                        var change=job.TakeChange();
                        if(change!=null)rw.WriteLine(change.Frame());
                    }
                 }
                 catch(IOException){break;}
               }
               if(!msg.Wait(1400)||String.IsNullOrWhiteSpace(msg.Result)){
                 job.Submitted=true;return job.Reply("helper_state_unknown");
               }
               var result=Json.Parse(msg.Result);
               if(result==null||Json.Str(result,"id")!=job.Token)return job.Reply("helper_bad_result");
               return result;
       }
    }
    internal static int Run(string nonce,string parent){
       int pid;
       if(!Parent(nonce,parent,out pid))return 81;
       using(var pipe=Connect(nonce,pid)){
          using(var reader=new StreamReader(pipe,Encoding.UTF8,false,2048,true))
          using(var writer=new StreamWriter(pipe,new UTF8Encoding(false),2048,true){AutoFlush=true}){
             Job j=new Job{Token=nonce};
             try{
               var setup=reader.ReadLineAsync();if(!setup.Wait(4200))return 83;
               D d=Json.Parse(setup.Result);
               if(Runner.Bool(d,"stop_question")){
                   int panel=Json.Number(d,"panel_pid",0,1,Int32.MaxValue);
                   var uiStop=new SkydiveUI(j,false,null);
                   bool idle=uiStop.StopQuestion(panel,delegate{
                       writer.WriteLine("?9");
                       var vote=reader.ReadLineAsync();
                       return vote.Wait(600)&&vote.Result=="yes";
                   });
                   writer.WriteLine(idle?"idle":"unknown");return 0;
               }
               long since;
               if(!Int64.TryParse(Convert.ToString(Json.Get(d,"started_ticks")),out since)||since<=0||since>Stopwatch.GetTimestamp())return 84;
               j.OriginTicks=since;
               string code=Json.Str(d,"code"),title=Json.Str(d,"title");
               bool synthetic=Runner.Bool(d,"demo");
               Requested q;
               if(synthetic){
               if(!Regex.IsMatch(code,@"\A[0-9]{6}\z")||!Regex.IsMatch(title,@"\ABridge Check [A-F0-9]{4}\z"))return 84;
               q=new Requested{Demo=true,Pid=pid,Title=title,Action=code,Timeout=Json.Number(d,"timeout_sec",48,10,90),CancelTrial=Runner.Bool(d,"cancel")};
               }else{
                   q=Requested.Parse("skydive_run",d);
                   if(q.Pid==pid||Native.Level(q.Pid)<0||Native.Level(q.Pid)>Native.Level(pid))return 87;
               }
               q.FocusedEntry=Runner.Bool(d,"entry_hint");
               j.CheckHandoff=Runner.Bool(d,"check_handoff");
               if(d.ContainsKey("tag"))q.Tag=Json.Str(d,"tag");
               var target=new Target(q){CheckUniqueTitle=!q.Demo};
               if(!synthetic)target.ReadOrigin(d);
               using(var callingProcess=Process.GetProcessById(pid))
               using(var receipt=new ManualResetEvent(false)){
                  var listen=new Thread(new ThreadStart(delegate{
                    try{string line;while((line=reader.ReadLine())!=null){
                       if(q.Mode!=null&&line.StartsWith("+",StringComparison.Ordinal)){
                           j.PostChange(Change.Parse(line));continue;
                       }
                       if(line.StartsWith("=",StringComparison.Ordinal)){
                           j.Verdict=Int32.Parse(line.Substring(1));j.Wake();continue;
                       }
                       // A cancelled job can still request a last ownership check before Stop.
                       if(line=="cancel"){j.Cancelled=true;continue;}
                       if(!ApplyHeartbeat(line,j,receipt))break;
                    }}catch{}j.Cancelled=true;
                  }));listen.IsBackground=true;listen.Start();
                  if(q.Mode!=null)j.Goal=q;
                  j.PanelMessage=line=>writer.WriteLine(line);
                  if(!q.Demo)j.PublishHint=hint=>writer.WriteLine("!"+hint);
                  var ui=new SkydiveUI(j,q.Demo,target);
                  D r=Workflow.Execute(j,q,ui,()=>!callingProcess.HasExited&&target.Valid(),()=>receipt.WaitOne(0));
                  ui.Finish();ui.Describe(r);if(q.Demo)r["diagnostic"]=ui.Debug;else r["slow_connection"]=ui.Debug.ContainsKey("slow_connection");r["assistant_level"]=Native.Mine;
                  writer.WriteLine(Json.Make(r));
               }
             }catch(Exception ex){writer.WriteLine(Json.Make(j.Reply("assistant_"+ex.GetType().Name+(ex is ApplicationException?"_"+ex.Message:""))));return 85;}
          }
       }
       return 0;
    }
 }
 // A failed, pre-write reply can leave a native question active after the
 // connection has closed. Explicit cancellation never resumes that question.
 internal static class QuestionStop {
    internal static bool Eligible(Record record,DateTime now){
        if(record==null||record.Ticket==null||record.Ticket.Row<=0||record.Result==null||
           record.Created>now||now-record.Created>TimeSpan.FromMinutes(15))return false;
        var d=record.Result;
        return true.Equals(Json.Get(d,"finished"))&&true.Equals(Json.Get(d,"submitted"))&&
            true.Equals(Json.Get(d,"request_matched"))&&Json.Str(d,"state")=="needs_input"&&
            Json.Str(d,"reply_state")=="question"&&Json.Str(d,"session_mode")=="live"&&
            Json.Str(d,"steer_state")=="unconfirmed"&&false.Equals(Json.Get(d,"stop_attempted"))&&
            !true.Equals(Json.Get(d,"confirmed_stopped"))&&Sessions.SafeQuestion(Json.Str(d,"reply_text"))&&
            new[]{"change_during_open","no_editor","not_busy","not_available","input_changed"}.Contains(Json.Str(d,"steer_error"));
    }
    static bool Matches(Record record,int pid,ref long session,bool stopped){
        if((!stopped&&!Eligible(record,DateTime.UtcNow))||!Native.ActiveDesktop()||!Native.IsSkydive(pid)||
           Native.ProcessId()!=pid||!Native.HasUIAccess(pid)||!stopped&&!Native.NormalKeys())return false;
        using(var panel=Process.GetProcessById(pid)){
           if(panel.StartTime.ToUniversalTime()>record.Created)return false;
        }
        return Bound(record,pid,ref session,stopped);
    }
    internal static bool Bound(Record record,int pid,ref long session,bool stopped){
        using(var db=new TaskStore(TaskStore.Locate())){
           db.Snapshot();
           var ticket=record.Ticket;
           var row=ticket.Match(db.Read(ticket));
           if(row==null||row.hidden||row.id!=db.HighWater()||!db.IdleQueue()||!db.Linked(row,row.request))return false;
           long current=db.Session(pid);
           if(session==0&&!stopped)session=current;
           if(session==0||current!=session&&!(stopped&&current==0))return false;
           if(stopped)return row.state=="done"&&new[]{"paused","stopped","cancelled","canceled"}.Contains(row.reason);
           string text;
           return row.state=="active"&&String.IsNullOrEmpty(row.reason)&&ticket.Decode(row,out text)=="question"&&
               text==Json.Str(record.Result,"reply_text");
        }
    }
    static bool ViaHelper(Job job,int pid,Func<bool> confirm){
        if(!Server.PanelUac||Server.NoUac)return false;
        using(var pipe=Assistant.MakePipe(job.Token)){
           var waiting=pipe.BeginWaitForConnection(null,null);
           using(var helper=Assistant.Launch("--panel-once",job.Token)){
              if(!waiting.AsyncWaitHandle.WaitOne(6000))return false;
              pipe.EndWaitForConnection(waiting);
              if(!Assistant.FromChild(pipe,helper.Id)||job.Cancelled)return false;
              using(var reader=new StreamReader(pipe,Encoding.UTF8,false,2048,true))
              using(var writer=new StreamWriter(pipe,new UTF8Encoding(false),2048,true){AutoFlush=true}){
                 writer.WriteLine(Json.Make(new{stop_question=true,panel_pid=pid}));
                 var check=reader.ReadLineAsync();
                 if(!check.Wait(2500)||check.Result!="?9")return false;
                 bool approved=confirm();
                 writer.WriteLine(approved?"yes":"no");
                 var result=reader.ReadLineAsync();
                 return approved&&result.Wait(4000)&&result.Result=="idle"&&helper.WaitForExit(1500)&&helper.ExitCode==0;
              }
           }
        }
    }
    internal static D Run(Job job,string id){
        bool approved=false;
        D result=new D{{"job_id",id},{"ok",false},{"state","stop_target_mismatch"},{"confirmed_stopped",false},{"retry_safe",false}};
        try{
            var record=Inbox.Read(id);
            int pid=Native.ProcessId();
            long session=0;
            uint? stamp=Native.InputStamp();
            if(!QuickRun.InputIdle(stamp,unchecked((uint)Environment.TickCount),Native.NormalKeys())||
               job.Cancelled||!Matches(record,pid,ref session,false))return result;
            Func<bool> confirm=delegate{
                if(approved||job.Cancelled||!Matches(record,pid,ref session,false)||job.Cancelled||
                   Native.InputStamp()!=stamp)return false;
                // Persist the reservation before the final approval. Another
                // connection must not retry a stop whose receipt was lost.
                record.Result["stop_attempted"]=true;
                Inbox.Write(id,record);
                if(job.Cancelled||Native.InputStamp()!=stamp)return false;
                result["state"]="stop_unconfirmed";
                approved=true;
                return true;
            };
            result["state"]="stop_unavailable";
            bool idle=Native.Compatible(pid)?new SkydiveUI(job,false,null).StopQuestion(pid,confirm):ViaHelper(job,pid,confirm);
            if(!idle||!approved)return result;
            for(int i=0;i<10;i++){
                if(Matches(record,pid,ref session,true)){
                    result["state"]="stopped";result["confirmed_stopped"]=result["ok"]=true;
                    record.Result["confirmed_stopped"]=true;
                    record.Result["stop_evidence"]=result["stop_evidence"]="bound_question_stop_and_idle";
                    Inbox.Write(id,record);
                    break;
                }
                Thread.Sleep(80);
            }
        }catch(ApplicationException ex){if(!approved&&ex.Message=="consent_declined")result["state"]=ex.Message;}
        catch{ /* Never repeat an uncertain stop. */ }
        return result;
    }
 }
}
