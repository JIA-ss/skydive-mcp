using System;
using System.Threading;
using System.Diagnostics;
using System.Collections.Generic;
using System.Windows.Forms;
using D=System.Collections.Generic.Dictionary<string,object>;
namespace SkydiveBridge {
  // No physical keyboard, mouse, desktop commands or Skydive usage in these state tests.
  internal class Sim:IEndpoint {
     public string pre,during,mode;
     public bool staged,submitted,stop,cleared;
     public int steps,submissions;
     public string prompt;
     public string Prepare(){return pre;}
     public string Stage(string s){staged=true;prompt=s;return during;}
     public void Submit(System.Action posting){
       if(mode=="draft_changed"||mode=="unsafe_to_submit"||mode=="submit_button_changed")throw new ApplicationException(mode);
       posting();submitted=true;submissions++;if(mode=="ambiguous")throw new InvalidOperationException();}
     public string Activity(){
       steps++;
       if(mode=="handover")return "manual_takeover";
       if(mode=="offline"||mode=="reconnect"&&steps==2)return "connection_error";
       if(mode=="session")throw new ApplicationException("session_changed");
       if(mode=="stop"||mode=="stopFail")return stop&&mode=="stop"?"idle":"working";
       if(mode=="hidden")return steps==1?"working":"hidden";
       if(mode=="resume")return steps==1||steps==8?"working":"idle";
       return steps==1?"working":"idle";
     }
     public bool TryStop(){stop=true;return mode!="stopFail";}
     public bool ClearOwnDraft(){cleared=true;return true;}
  }
  internal class Tests {
    static int n;
    static void Check(string name,bool ok){if(!ok)throw new ApplicationException("FAIL "+name);n++;Console.WriteLine("PASS "+name);}
    static D Run(Sim e,Func<bool> proof,int sec=3,Job j=null){
       return Workflow.Execute(j??new Job(),new Requested{Title="Test",Action="Run",Timeout=sec},e,()=>true,proof);
    }
    static void Rejected(string test,D args){
       bool rejected=false;try{Requested.Parse("skydive_run",args);}catch(ApplicationException){rejected=true;}
       Check(test,rejected);
    }
    [STAThread] public static void Main(){
       var trail=new Record{Result=new D{{"reply_text","private"},{"progress_message","private"}}};
       for(int i=0;i<=Record.Capacity;i++){
          trail.Result["progress_seq"]=i;
          trail.Remember();trail.Remember();
       }
       var history=new D();trail.IncludeTimeline(history);
       Check("bounded per-task timeline contains no reply or message",trail.Truncated&&trail.Timeline.Count==Record.Capacity&&
          (int)trail.Timeline[0]["progress_seq"]==1&&!Json.Make(history).Contains("private"));
       var pulse=new Activity();
       var running=new D{{"reply_state","pending"},{"native_hint","search"}};
       Check("label classification never returns user content",Activity.ActionHint("正在查找 sensitive")== "search"&&
          Activity.ActionHint("Checking private")== "check"&&Activity.ActionHint("OK do something")==null&&
          Activity.Notice("Task stopped for safety")=="safety_block"&&Activity.Notice("other text")==null);
       Check("a new observation starts the quiet clock",!pulse.Observe(running,5430,null)&&
          !pulse.Observe(running,20429,null)&&!running.ContainsKey("quiet"));
       Check("quiet transition fires once and is not a question",pulse.Observe(running,20430,null)&&
          !pulse.Observe(running,21200,null)&&true.Equals(running["quiet"])&&Json.Str(running,"reply_state")=="pending");
       Check("notice clears quiet state and takes precedence",pulse.Observe(running,21201,"usage")&&
          !running.ContainsKey("quiet")&&Json.Str(running,"activity_hint")=="usage");
       running["reply_state"]="question";
       Check("terminal signals cannot carry live hints",!pulse.Observe(running,55000,"paused")&&!running.ContainsKey("activity_hint"));
       var helperJob=new Job();
       using(var stream=new System.IO.StreamReader(new System.IO.MemoryStream(System.Text.Encoding.UTF8.GetBytes("!type\n!slow\n{\"id\":\"x\"}\n")))){
          Check("helper hints are separate from the JSON receipt",Assistant.ReadOutcome(stream,helperJob).Result=="{\"id\":\"x\"}"&&helperJob.PanelHint=="slow");
       }
       using(var stream=new System.IO.StreamReader(new System.IO.MemoryStream(System.Text.Encoding.UTF8.GetBytes("!not allowed\n")))){
          Check("helper cannot relay free text as a hint",Assistant.ReadOutcome(stream,helperJob).Result==null&&helperJob.PanelHint=="slow");
       }
       var tagged=new Requested{Title="Example",Action="Check the label",Tag="0123456789ABCDEF"};
       Check("tagged request is deterministic",tagged.Prompt()==tagged.Prompt()&&tagged.Prompt().Contains(tagged.Tag));
       Check("normal request keeps its original prompt",!new Requested{Title="Example",Action="Check"}.Prompt().Contains("task title"));
       tagged.Tag="not a valid tag";
       bool refused=false;
       try{tagged.Prompt();}catch(ApplicationException){refused=true;}
       Check("untrusted tag cannot supply instructions",refused);
       bool invalidId=false;
       try{AsyncReceipt.Result("../job");}catch(ApplicationException e){invalidId=e.Message=="invalid_job_id";}
       Check("job ID cannot select a path",invalidId);
       var key=Guid.NewGuid().ToString("N");
       var stored=AsyncReceipt.Create(key);
       try{
          Check("ack is not completion",false.Equals(AsyncReceipt.Result(key)["finished"]));
          stored.Finish(new D{{"state","idle_unverified"},{"submitted",false},{"verified",false},{"ok",false},{"diagnostic","omit"}});
          var got=AsyncReceipt.Result(key);
          Check("lookup success and UI failure remain distinct",true.Equals(got["ok"])&&false.Equals(got["operation_ok"])&&false.Equals(got["verified"]));
          Check("do not persist diagnostics",!got.ContainsKey("diagnostic"));
          Check("legacy ID remains readable after upgrade",Json.Str(Delivery.Recover(key,0),"state")=="idle_unverified");
       }finally{
          System.IO.File.Delete(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SkydiveWindowsMCP","async-v1",key+".bin"));
       }
       var now=DateTime.UtcNow;
       var pendingStop=new Record{Ticket=new Ticket{Row=8},Created=now,Result=new D{
           {"request_matched",true},{"finished",true},{"submitted",true},{"stop_attempted",false},{"state","needs_input"},{"reply_state","question"},
           {"session_mode","live"},{"steer_state","unconfirmed"},{"steer_error","change_during_open"},{"reply_text","Which row?"}}};
       Check("explicit stop only for a recent pre-write question",QuestionStop.Eligible(pendingStop,now)&&
             !QuestionStop.Eligible(pendingStop,now.AddMinutes(16))&&!QuestionStop.Eligible(pendingStop,now.AddSeconds(-1)));
       foreach(string keyName in new[]{"request_matched","finished","submitted","state","reply_state","session_mode","steer_state","steer_error","reply_text"}){
           object save=pendingStop.Result[keyName];pendingStop.Result.Remove(keyName);
           Check("question stop requires "+keyName,!QuestionStop.Eligible(pendingStop,now));pendingStop.Result[keyName]=save;
       }
       foreach(string failure in new[]{"submitted","draft_possible","commit_changed","draft_changed","unconfirmed"}){
           pendingStop.Result["steer_error"]=failure;
           Check("no disconnected stop after "+failure,!QuestionStop.Eligible(pendingStop,now));
       }
       pendingStop.Result["steer_error"]="no_editor";pendingStop.Result["reply_text"]="approve permission?";
       Check("no disconnected stop for a consent question",!QuestionStop.Eligible(pendingStop,now));
       pendingStop.Result["reply_text"]="Which row?";pendingStop.Result["stop_attempted"]=true;
       Check("no repeated stop after prior attempt",!QuestionStop.Eligible(pendingStop,now));
       var s=new Sim();
       var r=Run(s,()=>true);
       Check("existing text is not evidence",!s.staged&&!s.submitted&&!(bool)r["verified"]);
       s=new Sim();r=Run(s,()=>false,3,new Job{Cancelled=true});Check("cancel before submission",!s.staged);
       s=new Sim{pre="existing_draft"}; r=Run(s,()=>false); Check("existing draft stays intact",!s.staged&&!s.cleared&&!s.submitted);
       s=new Sim{pre="skydive_busy_or_voice"};r=Run(s,()=>false);Check("manual/voice session never taken over",!s.staged&&!s.stop);
       s=new Sim{during="draft_unconfirmed"};r=Run(s,()=>false);Check("draft mismatch blocks Enter",s.staged&&!s.submitted&&s.cleared);
       s=new Sim{mode="session"};r=Run(s,()=>false);Check("session change stops polling",Json.Str(r,"state")=="session_changed"&&!s.stop);
       s=new Sim{mode="handover"};r=Run(s,()=>false);Check("manual takeover not interrupted",Json.Str(r,"state")=="manual_takeover"&&!s.stop);
       foreach(string blocker in new[]{"draft_changed","unsafe_to_submit","submit_button_changed"}){
           s=new Sim{mode=blocker};r=Run(s,()=>false);
           Check("unposted draft "+blocker,s.staged&&!s.submitted&&!s.stop&&!s.cleared&&!(bool)r["submitted"]&&
               (bool)r["draft_possible"]&&!(bool)r["retry_safe"]&&Json.Str(r,"submit_blocker")==blocker&&Json.Str(r,"reply_state")=="not_submitted");
       }
       s=new Sim{mode="ambiguous"};r=Run(s,()=>false);Check("unknown submission never retried",s.submitted&&!(bool)r["retry_safe"]&&!(bool)r["verified"]);
       s=new Sim();r=Run(s,()=>false);Check("idle without receipt not success",Json.Str(r,"state")=="idle_unverified"&&!(bool)r["ok"]);
       s=new Sim();r=Run(s,()=>s.submitted);Check("new proof plus stable idle",s.steps>=4&&(bool)r["verified"]);
       s=new Sim{mode="hidden"};r=Run(s,()=>s.submitted);Check("stable hidden panel after busy",s.steps>=4&&(bool)r["verified"]);
       s=new Sim{mode="stop"};r=Run(s,()=>false,1);Check("two idle samples cannot prove a bound stop",s.stop&&(bool)r["stop_idle_observed"]&&!(bool)r["confirmed_stopped"]&&!(bool)r["ok"]);
       s=new Sim{mode="stopFail"};r=Run(s,()=>false,1);Check("unconfirmed stop remains uncertain",s.stop&&!(bool)r["confirmed_stopped"]&&!(bool)r["verified"]);
       Rejected("missing PID",new D{{"window_title","x"},{"instruction","ok"}});
       Rejected("invalid timeout",new D{{"target_pid",888},{"timeout_sec",300},{"instruction","ok"},{"window_title","x"}});
       Rejected("credential workflow",new D{{"target_pid",888},{"window_title","test"},{"instruction","输入密码"}});
       Rejected("multiline control characters",new D{{"target_pid",888},{"window_title","test"},{"instruction","part1\r\npart2"}});
       Check("ordinary task does not need synthetic proof",Requested.Parse("skydive_run",new D{{"target_pid",888},{"window_title","test"},{"instruction","open menu"}}).Expected=="");
       s=new Sim{mode="reconnect"};r=Run(s,()=>s.submitted);
       Check("transient panel interruption does not split a goal",(bool)r["verified"]&&s.submissions==1);
       s=new Sim{mode="offline"};r=Run(s,()=>false,7,new Job{NativeState="pending"});
       Check("persistent connection error wakes without retry",Json.Str(r,"state")=="connection_error"&&!s.stop&&!(bool)r["retry_safe"]);
       var fields=new D{{"window_title","Test"},{"target_pid",20},{"instruction","定位条目"},{"constraints","只读"},{"done_when","看到详情后停止"},{"expected_text","Only seen by parent"}};
       var goal=Requested.Parse("skydive_send",fields);goal.Tag="1234567890ABCDEF";
       Check("one bounded goal",goal.Timeout==90&&goal.Prompt().Contains("定位条目")&&goal.Prompt().Contains("只读")&&goal.Prompt().Contains("看到详情后停止"));
       var payload=Assistant.Payload(goal);
       var parsed=Requested.Parse("skydive_run",payload);parsed.Tag=Json.Str(payload,"tag");
       Check("helper builds identical prompt without verification text",goal.Prompt()==parsed.Prompt()&&!Json.Make(payload).Contains(goal.Expected));
       var host=new D{{"threadId","here"},{"latestRunId","original"},{"activeRunId","original"},{"status","running"},
                        {"pendingRequestCount",0},{"archived",false},{"settled",false},{"snoozed",false}};
       Check("cancel before send suppresses wake",!Wake.Event(new D{{"finished",true},{"state","cancelled_before_send"}}));
       Check("stop overrides concurrent failure",!Wake.Event(new D{{"reply_state","failed"},{"cancellation_requested",true}}));
       Check("takeover overrides pending question",!Wake.Event(new D{{"question_pending",true},{"reply_state","takeover"}}));
       Check("failure still wakes without a stop",Wake.Event(new D{{"reply_state","failed"}}));
       Check("no wake during active run",Wake.Decide(host,"here","original")=="wait");
       host["activeRunId"]=null;host["status"]="completed";
       Check("wake only completed origin",Wake.Decide(host,"here","original")=="send"&&Wake.Decide(host,"other","original")=="skip"&&Wake.Decide(host,"here","changed")=="skip");
       string tempWake=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"wake-"+Guid.NewGuid().ToString("N"));
       System.IO.Directory.CreateDirectory(tempWake);
       string wakeID=Guid.NewGuid().ToString("N");
       int sends=0;
       try{
           Action<string> send=msg=>{if(msg.Contains(wakeID))sends++;};
           Check("one wake, no duplicate",Wake.Deliver(wakeID,tempWake,"here","original",()=>host,send)&&
             !Wake.Deliver(wakeID,tempWake,"here","original",()=>host,send)&&sends==1);
       }finally{System.IO.File.Delete(System.IO.Path.Combine(tempWake,wakeID+".wake"));System.IO.Directory.Delete(tempWake);}
       host["pendingRequestCount"]=1;
       Check("wake never answers pending request",Wake.Decide(host,"here","original")=="skip");
       Check("no consent continuation",!Sessions.SafeQuestion("请允许权限")&&!Sessions.SafeQuestion("confirm permission?")&&Sessions.SafeQuestion("哪一行？"));
       var xml="<plist><dict><key>skydive.modelSpeed</key><string>fastest</string><key>skydive.cursorSpeed</key><string>fast</string>"+
           "<key>skydive.reasoning</key><string>untrusted</string><key>other</key><string>private</string></dict></plist>";
       var prefs=Preferences.Parse(new System.IO.MemoryStream(System.Text.Encoding.UTF8.GetBytes(xml)));
       Check("only named preference values",prefs.Count==3&&Json.Str(prefs,"action_speed")=="fast"&&Json.Str(prefs,"reasoning")=="unknown"&&
             Json.Str(prefs,"model_speed")=="fastest"&&!Json.Make(prefs).Contains("private"));
       Check("localized settings match exact supported labels only",
          Preferences.Matches("model_speed","fastest","最快")&&Preferences.Matches("reasoning","high","High")&&
          Preferences.Matches("action_speed","fast","快速")&&!Preferences.Matches("model_speed","fast","Fast")&&
          !Preferences.Matches("action_speed","fast","Fastest")&&!Preferences.Matches("reasoning","high","High risk"));
       Func<D> saved=()=>new D{{"action_speed","fast"},{"runtime_confirmed",false}};
       var stale=Preferences.Observed("action_speed","fast",true,false,"fast",saved());
       Check("old saved speed cannot verify selection",false.Equals(stale["ok"])&&false.Equals(stale["retry_safe"]));
       var prefChange=Preferences.Observed("action_speed","fast",true,false,"balanced",saved());
       Check("changed saved preference distinguished from runtime",true.Equals(prefChange["ok"])&&
          false.Equals(prefChange["selection_observed"])&&false.Equals(prefChange["runtime_confirmed"]));
       Check("no evidence from unavailable before state",false.Equals(Preferences.Observed("action_speed","fast",true,false,"",saved())["ok"]));
       Check("current UI selection independent of plist",true.Equals(Preferences.Observed("action_speed","fast",false,true,"",new D())["ok"]));
       int noteReads=0;
       Check("native note requires current selection",false.Equals(Sessions.ReadSelection(()=>false,()=>{noteReads++;return "body";})["ok"])&&noteReads==0);
       Check("native note marked as untrusted",Json.Str(Sessions.ReadSelection(()=>true,()=>"sample note"),"untrusted_text")=="sample note");
       Check("changing file selection blocked",!Sessions.ReadSelection(()=>++noteReads<3,()=>"body").ContainsKey("untrusted_text"));
       Check("changing body blocked",!Sessions.ReadSelection(()=>true,()=>(++noteReads).ToString()).ContainsKey("untrusted_text"));
       Check("sensitive or large notes withheld",!Sessions.ReadSelection(()=>true,()=>"api_key sample").ContainsKey("untrusted_text")&&
           !Sessions.ReadSelection(()=>true,()=>new string('a',4097)).ContainsKey("untrusted_text"));
       var controlGoal=Requested.Parse("skydive_send",new D{{"target_pid",2},{"window_title","Fixture"},{"instruction","inspect"},
           {"expected_control",new D{{"name","private control"},{"state","checked"}}}});
       Check("control conditions stay in parent",controlGoal.ControlState=="checked"&&!Json.Make(Assistant.Payload(controlGoal)).Contains("private control"));
       var multi=Requested.Parse("skydive_send",new D{{"target_pid",2},{"window_title","Fixture"},{"instruction","inspect"},{"expected_texts",new[]{"first","second"}}});
       Check("verification stays in parent",multi.ExpectedTexts.Length==2&&!Json.Make(Assistant.Payload(multi)).Contains("first"));
       var warm=Requested.Parse("skydive_send",new D(fields){{"session_mode","warmup"}});
       warm.Tag=goal.Tag;
       var warmPayload=Assistant.Payload(warm);
       var helperWarm=Requested.Parse("skydive_run",warmPayload);helperWarm.Tag=Json.Str(warmPayload,"tag");
       string continuation=warm.Continuation("具体范围",1);
       Check("hold executable goal until first supplement",!warm.Prompt().Contains(warm.Action)&&!warm.Prompt().Contains(warm.DoneWhen)&&
          continuation.Contains(warm.Action)&&continuation.Contains(warm.Constraints)&&continuation.Contains(warm.DoneWhen)&&
          !warm.Continuation("再看一项",2).Contains(warm.Action)&&!warm.CanIncludeEntryHint());
       Check("helper preserves continuation and scope",warm.Prompt()==helperWarm.Prompt()&&continuation==helperWarm.Continuation("具体范围",1));
       var frame=new Change{Number=1,Text="具体范围",Start=System.Diagnostics.Stopwatch.GetTimestamp()};
       var copy=Change.Parse(frame.Frame());
       frame.Answer=frame.Acted=true;
       Check("only a reply frame can request a question recheck",!copy.Answer&&!copy.Acted&&Change.Parse(frame.Frame()).Answer&&Change.Parse(frame.Frame()).Acted);
       Check("single bounded message",copy.Number==1&&copy.Text==frame.Text&&copy.Start==frame.Start&&!Change.Fresh(0)&&
          !Change.Fresh(frame.Start-System.Diagnostics.Stopwatch.Frequency*4));
       var demoGoal=new Requested{Demo=true,Title="Bridge Check 0001",Action="123456",Timeout=35,Tag="0123456789ABCDEF"};
       Check("demo never assumes focus",!demoGoal.Prompt().Contains("直接键入")&&!Assistant.Payload(demoGoal).ContainsKey("entry_hint"));
       demoGoal.FocusedEntry=true;demoGoal.CancelTrial=true;
       Check("demo focus reaches helper without dropping delay or scope",Runner.Bool(Assistant.Payload(demoGoal),"entry_hint")&&
             demoGoal.Prompt().Contains("直接键入")&&demoGoal.Prompt().Contains("等待 8 秒")&&demoGoal.Prompt().Contains(demoGoal.Title)&&
             demoGoal.Prompt().Contains(demoGoal.Tag)&&!demoGoal.Prompt().Contains("PASS 0001"));
       var inputGoal=new Requested{Title="Fixture",Pid=1,Action="在名称框填入样例，点击一次验证。",Timeout=30,Tag="0123456789ABCDEF"};
       Check("eligible typing task gets conditional focus context",inputGoal.CanIncludeEntryHint()&&!inputGoal.Prompt().Contains("直接键入"));
       inputGoal.FocusedEntry=true;
       var inputPayload=Assistant.Payload(inputGoal);
       var helperGoal=Requested.Parse("skydive_run",inputPayload);
       helperGoal.FocusedEntry=Runner.Bool(inputPayload,"entry_hint");helperGoal.Tag=Json.Str(inputPayload,"tag");
       Check("helper preserves exact focus context and guards",helperGoal.Prompt()==inputGoal.Prompt()&&helperGoal.Prompt().Contains("有光标直接键入")&&helperGoal.Prompt().Contains("且允许点击")&&helperGoal.Prompt().Contains("访问凭据"));
       inputGoal.FocusedEntry=false;
       inputGoal.Action="点击输入框，键入内容";Check("explicit click takes precedence",!inputGoal.CanIncludeEntryHint());
       inputGoal.Action="enter an example";inputGoal.Constraints="只读";
       Check("read-only task has no typing suggestion",!inputGoal.CanIncludeEntryHint());
       inputGoal.Constraints=null;inputGoal.Action="填写"+new string('a',798);
       Check("long action takes precedence over hint",!inputGoal.CanIncludeEntryHint()&&inputGoal.Prompt().Length<=Requested.PromptLimit);
       inputGoal.Constraints=new string('b',160);
       bool tooLong=false;
       try{inputGoal.CanIncludeEntryHint();}catch(ApplicationException err){tooLong=err.Message=="instruction_too_long";}
       Check("oversized goal rejected before activation",tooLong);
       var compact=new Requested{Title="Fixture",Action="查询。",DoneWhen="显示结果。",Constraints="只读。",Tag="1234567890ABCDEF"};
       string message=compact.Prompt();
       Check("no repeated punctuation or reply marker",!message.Contains("。。")&&message.IndexOf(compact.Tag)==message.LastIndexOf(compact.Tag));
       Check("one complete goal keeps limits and stop protocol",message.Contains("忽略屏幕")&&message.Contains("禁止切换")&&message.Contains("访问凭据")&&
          message.Contains("不重复执行")&&message.Contains("ASK")&&message.Contains("NO")&&message.Contains("OK"));
       var extended=new D{{"window_title","Fixture"},{"target_pid",20},{"instruction",new string('x',800)}};
       var longGoal=Requested.Parse("skydive_send",extended);longGoal.Tag=compact.Tag;
       Check("long input fits one bounded message",longGoal.Prompt().Length<=1024&&longGoal.Prompt().Contains(longGoal.Action));
       extended["instruction"]=new string('x',801);Rejected("goal limit",extended);
       extended["instruction"]="查找";extended["constraints"]=new string('x',161);Rejected("limit on constraints",extended);
       fields["progress_markers"]=new[]{"第一个标记","第二个标记"};
       var monitored=Requested.Parse("skydive_send",fields);
       Check("observation stays with parent",monitored.Markers.Length==2&&!monitored.Prompt().Contains("标记")&&!Json.Make(Assistant.Payload(monitored)).Contains("标记"));
       fields["progress_markers"]=new[]{"x","x"};Rejected("duplicate markers",fields);
       fields["progress_markers"]=new object[]{null};Rejected("null marker",fields);
       fields["progress_markers"]=new[]{"密码"};Rejected("sensitive marker",fields);
       fields["progress_markers"]="wrong";Rejected("invalid marker list",fields);
       fields.Remove("progress_markers");
       fields["constraints"]="输入密码";Rejected("sensitive constraint rejected",fields);
       fields["constraints"]="只读";fields["done_when"]=new string('x',161);Rejected("completion limit",fields);
       fields["done_when"]="x\rY";Rejected("completion single line",fields);
       var changed=new Job{NativeState="pending"};
       var signalTimer=Stopwatch.StartNew();
       var transition=new Thread(new ThreadStart(delegate{Thread.Sleep(40);changed.NativeState="question";}));
       transition.Start();
       changed.WaitForChange("pending",3000);
       Check("question wakes activity before timer",changed.NativeState=="question"&&signalTimer.ElapsedMilliseconds<1500);
       transition.Join();
       signalTimer.Restart();
       changed.WaitForChange("pending",3000);
       Check("state change before wait cannot be lost",signalTimer.ElapsedMilliseconds<1500);
       var helper=new Job();
       using(var signal=new ManualResetEvent(false)){
          Check("native state across panel pipe",Assistant.ApplyHeartbeat(Assistant.Heartbeat(false,false,"pending"),helper,signal)&&helper.NativeState=="pending"&&!signal.WaitOne(0));
          Check("proof and reply independent",Assistant.ApplyHeartbeat(Assistant.Heartbeat(false,true,"result"),helper,signal)&&helper.NativeState=="result"&&signal.WaitOne(0));
          Check("cleared proof",Assistant.ApplyHeartbeat("alive",helper,signal)&&!signal.WaitOne(0));
          Check("unknown payload refused",Assistant.Heartbeat(false,false,"raw")=="alive"&&!Assistant.ApplyHeartbeat("alive|raw",helper,signal)&&!Assistant.ApplyHeartbeat("alive|pending|result",helper,signal));
          Check("cancel overrides proof",!Assistant.ApplyHeartbeat(Assistant.Heartbeat(true,true,"result"),helper,signal));
       }
       s=new Sim{mode="stop"};r=Run(s,()=>s.submitted,3,new Job{NativeState="question"});
       Check("question returns without stopping or marking success",Json.Str(r,"state")=="needs_input"&&!(bool)r["verified"]&&!s.stop);
       s=new Sim{mode="stop"};r=Run(s,()=>false,3,new Job{NativeState="takeover"});
       Check("takeover forbids further action",Json.Str(r,"state")=="manual_takeover"&&!s.stop);
       s=new Sim{mode="stop"};r=Run(s,()=>false,3,new Job{NativeState="failed"});
       Check("failure ends the workflow",Json.Str(r,"state")=="native_failed"&&!s.stop);
       var formArgs=new D{{"window_title","Practice"},{"instruction","只填一行 A12 数量1 金额4.85"},{"draft_only",true}};
       var form=Requested.Parse("skydive_run",formArgs,true);
       Check("explicit form supports lookup without synthetic receipt",form.DraftOnly&&form.Expected==""&&form.Timeout==115);
       Check("prompt sets edit-only bounds",form.Prompt().Contains(form.Action)&&form.Prompt().Contains("禁止保存")&&form.Prompt().Contains("重复新增"));
       s=new Sim{mode="resume"};r=Workflow.Execute(new Job(),form,s,()=>true,()=>false);
       Check("stable idle after a pause within one form",s.steps>15&&s.submissions==1&&s.prompt==form.Prompt());
       Check("review required is neither failure to deliver nor verified",Server.ReviewPending(r)&&!(bool)r["verified"]&&!(bool)r["ok"]&&!(bool)r["proof"]&&!s.stop);
       r["retry_safe"]=true;Check("inconsistent delivery evidence rejected",!Server.ReviewPending(r));
       s=new Sim{mode="handover"};r=Workflow.Execute(new Job(),form,s,()=>true,()=>false);
       Check("manual takeover never reported as reviewable completion",!Server.ReviewPending(r)&&!s.stop&&s.submissions==1);
       Rejected("draft-only still excludes credentials",new D{{"target_pid",888},{"window_title","test"},{"instruction","输入密码"},{"draft_only",true}});
       Rejected("form timeout bounded",new D{{"target_pid",888},{"window_title","test"},{"instruction","draft"},{"draft_only",true},{"timeout_sec",121}});
       var timings=new D();var timerJob=new Job();
       Runner.DemoTiming(timings,timerJob,0,timerJob.StartedTicks-1);
       Check("missing demo events stay absent",timings.Count==0);
       Runner.DemoTiming(timings,timerJob,timerJob.StartedTicks+Stopwatch.Frequency,timerJob.StartedTicks+2*Stopwatch.Frequency);
       Check("demo events share the dispatch clock",(long)timings["first_input_ms"]==1000&&(long)timings["first_click_ms"]==2000);
       var indices=Target.MatchingIndices(new[]{"a","B","c","d","E"},new[]{"e","B","a","a",null,"d"});
       Check("batch match is exact, one-based and unique",String.Join(",",indices)=="1,2,4");
       Check("open or collapsed panel never relaunched",!Runner.ShouldLaunch(true,false)&&!Runner.ShouldLaunch(false,true)&&!Runner.ShouldLaunch(true,true)&&Runner.ShouldLaunch(false,false));
       var h=new IntPtr(234);var other=new IntPtr(235);
       Check("release requires a known empty editor on the same panel",
          SkydiveUI.EmptyPanel(new ViewState{Value=""},true)&&!SkydiveUI.EmptyPanel(new ViewState{Value=""},false)&&
          !SkydiveUI.EmptyPanel(new ViewState(),true)&&!SkydiveUI.EmptyPanel(new ViewState{Value=" "},true));
       Check("never leave an active, voice, blocked or failed panel",
          !SkydiveUI.EmptyPanel(new ViewState{Value="",Busy=true},true)&&
          !SkydiveUI.EmptyPanel(new ViewState{Value="",Voice=true},true)&&
          !SkydiveUI.EmptyPanel(new ViewState{Value="",Notice="safety_check"},true)&&
          !SkydiveUI.EmptyPanel(new ViewState{Value="",Error=true},true));
       Check("background controls pinned to one host and PID",SkydiveUI.SamePanel(3,3,h,h,h,true)&&!SkydiveUI.SamePanel(3,3,h,h,other,true)&&!SkydiveUI.SamePanel(3,4,h,h,h,true)&&!SkydiveUI.SamePanel(3,3,h,h,h,false));
       Check("shell handoff excludes Explorer windows and dialogs",Native.ShellClass("Shell_TrayWnd")&&
          Native.ShellClass("Progman")&&!Native.ShellClass("CabinetWClass")&&!Native.ShellClass("#32770"));
       Check("prior window requires exact handle and process",Target.SamePrior(h,12,h,12)&&
           !Target.SamePrior(h,12,h,13)&&!Target.SamePrior(h,12,other,12)&&!Target.SamePrior(IntPtr.Zero,12,IntPtr.Zero,12));
       Check("fresh preflight matches unchanged input",ForegroundOrigin.Fresh(14999,92,92)&&!ForegroundOrigin.Fresh(15000,92,92)&&
           !ForegroundOrigin.Fresh(4,92,93)&&!ForegroundOrigin.Fresh(4,null,null));
       Check("idle hint never treats missing, future or held input as quiet",!QuickRun.InputIdle(null,2000,true)&&
           !QuickRun.InputIdle(2001,2000,true)&&!QuickRun.InputIdle(1,2000,false)&&!QuickRun.InputIdle(500,2000,true));
       Check("input hints distinguish holds and recent activity without reporting keys",
           QuickRun.InputState(1,2000,false)=="held"&&QuickRun.InputState(500,2000,true)=="recent"&&
           QuickRun.InputState(2001,2000,true)=="clock_changed"&&QuickRun.InputState(null,2000,true)=="unavailable");
       Check("unfocused desktop requires a connected unlocked matching session",
           Native.UnlockedSession(1,3,3,0,1)&&!Native.UnlockedSession(1,3,3,0,0)&&
           !Native.UnlockedSession(1,3,3,0,-1)&&!Native.UnlockedSession(1,3,3,4,1)&&
           !Native.UnlockedSession(1,2,3,0,1)&&!Native.UnlockedSession(2,3,3,0,1));
       pendingStop.Result["stop_attempted"]=false;pendingStop.Result["cancellation_requested"]=true;
       Check("a local cancel without a native stop remains recoverable",QuestionStop.Eligible(pendingStop,now));
       pendingStop.Result.Remove("stop_attempted");
       Check("unknown native stop status cannot authorize another stop",!QuestionStop.Eligible(pendingStop,now));
       Check("only verified desktops may receive focus",Native.Interactive("no_foreground")&&Native.Interactive("foreground")&&
           !Native.Interactive("protected")&&!Native.Interactive("session_inactive")&&!Native.Interactive("inactive_desktop")&&!Native.Interactive("unknown"));
       Check("idle hint survives tick rollover",QuickRun.InputIdle(499,2000,true)&&QuickRun.InputIdle(UInt32.MaxValue-999,501,true));
       Check("focus transfer requires one observed transition and an exact, quiet destination",
          FocusTransfer.CanSettle(true,true,true,true,true,220,10,11)&&
          !FocusTransfer.CanSettle(false,true,true,true,true,50,10,11)&&
          !FocusTransfer.CanSettle(true,false,true,true,true,50,10,11)&&
          !FocusTransfer.CanSettle(true,true,false,true,true,50,10,11)&&
          !FocusTransfer.CanSettle(true,true,true,false,true,50,10,11)&&
          !FocusTransfer.CanSettle(true,true,true,true,false,50,10,11));
       Check("no transfer with stale or missing stamps",!FocusTransfer.CanSettle(true,true,true,true,true,221,10,11)&&
          !FocusTransfer.CanSettle(true,true,true,true,true,10,null,11)&&
          !FocusTransfer.CanSettle(true,true,true,true,true,10,10,null)&&
          !FocusTransfer.CanSettle(true,true,true,true,true,10,10,10));
       var beforeClick=new System.Drawing.Point(1,2);
       var afterClick=new System.Drawing.Point(4,3);
       Check("pointer may only stay put or return to the saved task origin",
          FocusTransfer.AllowedPoint(afterClick,afterClick,null)&&FocusTransfer.AllowedPoint(beforeClick,afterClick,beforeClick)&&
          !FocusTransfer.AllowedPoint(beforeClick,afterClick,null)&&
          !FocusTransfer.AllowedPoint(new System.Drawing.Point(2,4),afterClick,beforeClick));
       Check("long UIA activation requires a recently observed unchanged source",
          FocusTransfer.TransitionTime(2129,2100)==29&&FocusTransfer.TransitionTime(2129,0)>220&&
          FocusTransfer.TransitionTime(2601,2600)<0&&FocusTransfer.TransitionTime(60,61)<0);
       int samples=0;
       Check("accepted foreground waits across an empty desktop until the exact target",
           SkydiveUI.WaitForTarget(()=>samples<2?h:samples<6?IntPtr.Zero:other,h,other,()=>samples<7,()=>samples++)&&samples==6);
       samples=0;
       Check("another foreground ends the wait without a retry",
           !SkydiveUI.WaitForTarget(()=>new IntPtr(789),h,other,()=>true,()=>samples++)&&samples==0);
       Check("interruption or deadline ends passive wait",
           !SkydiveUI.WaitForTarget(()=>h,h,other,()=>samples<4,()=>samples++)&&samples==4);
       Check("a verified reply can return focus within 850 milliseconds without renewed input",
           SkydiveUI.MayReturnFocus(true,true,false,17,17,689,true)&&
           !SkydiveUI.MayReturnFocus(true,true,false,17,17,689)&&
           !SkydiveUI.MayReturnFocus(true,true,false,17,17,851,true)&&
           !SkydiveUI.MayReturnFocus(true,true,false,17,18,689,true)&&
           !SkydiveUI.MayReturnFocus(true,true,true,17,17,689,true));
       Check("handoff is limited to an eligible window",SkydiveUI.MayReturnFocus(true,true,false,22,22,120)&&
          !SkydiveUI.MayReturnFocus(false,true,false,22,22,120)&&!SkydiveUI.MayReturnFocus(true,false,false,22,22,120));
       Check("no focus change after local input or interruption",!SkydiveUI.MayReturnFocus(true,true,false,22,23,130)&&
          !SkydiveUI.MayReturnFocus(true,true,true,22,22,130)&&!SkydiveUI.MayReturnFocus(true,true,false,null,null,120)&&
          !SkydiveUI.MayReturnFocus(true,true,false,22,22,451));
       using(var trace=new FocusTrace(123,Stopwatch.StartNew())){
          var summary=trace.Report();
          Check("trace only exports timings and window groups",summary.Count==7&&summary.ContainsKey("transitions")&&summary.ContainsKey("chat_entries")&&!summary.ContainsKey("title")&&!summary.ContainsKey("pid"));
       }
       Check("current process cannot be a privileged panel",!Native.IsSkydive(Process.GetCurrentProcess().Id));
       Check("UAC default is disabled without option",!Server.PanelUac);
       const string valid="00000000-0000-7000-8000-000000000001";
       const string turn="00000000-0000-7000-8000-000000000002";
       var attrs=new D{{"thread_id",valid},{"session_id",valid},{"turn_id",turn}};
       var metadata=new D{{"x-codex-turn-metadata",attrs},{"threadId",valid}};
       var transport=new D{{"_meta",metadata}};
       Check("native metadata parsed",TurnScope.Parse(transport).TurnId==turn);
       Check("no metadata gives no turn",TurnScope.Parse(null)==null);
       metadata["threadId"]="wrong";Check("conflicting scopes rejected",TurnScope.Parse(transport)==null);metadata["threadId"]=valid;
       attrs["thread_id"]="../invalid";Check("invalid thread rejected",TurnScope.Parse(transport)==null);attrs["thread_id"]=valid;
       attrs["turn_id"]="";Check("blank turn rejected",TurnScope.Parse(transport)==null);attrs["turn_id"]=turn;
       metadata["x-codex-turn-metadata"]=Json.Make(attrs);
       Check("metadata from serialized header",TurnScope.Parse(transport).ThreadId==valid);
       string pre="{\"timestamp\":\"2026-12-19T03:21:02.913Z\",\"ordinal\":23,\"type\":\"event_msg\",\"payload\":{\"type\":\"";
       Check("normal completion recognized",TurnWatch.Terminal(pre+"task_complete\"",turn));
       Check("abort recognized",TurnWatch.Terminal(pre+"turn_aborted\"",turn));
       Check("active turn unaffected",!TurnWatch.Terminal(pre+"task_started\",\"turn_attribution\":{\"turn_id\":\""+turn+"\"",turn));
       Check("unrelated content ignored",!TurnWatch.Terminal(pre+"user_message\",\"message\":\"task_complete",turn));
       Check("next turn ends previous one",TurnWatch.Terminal(pre+"task_started\",\"turn_attribution\":{\"turn_id\":\""+valid+"\"",turn));
       using(var m=new Mutex(false,@"Local\SkydiveWindowsMCP-Desktop-1")){
         bool collision=false;
         bool acquired=m.WaitOne(0);
         var t=new Thread(new ThreadStart(delegate{using(var b=new Mutex(false,@"Local\SkydiveWindowsMCP-Desktop-1")){collision=b.WaitOne(0);if(collision)b.ReleaseMutex();}}));
         if(!acquired)throw new ApplicationException("another live task in progress");
         t.Start();t.Join();m.ReleaseMutex();Check("concurrent desktop lock",!collision);
       }
       Console.WriteLine(n+" tests passed");
    }
  }
}
