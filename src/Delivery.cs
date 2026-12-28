using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using D=System.Collections.Generic.Dictionary<string,object>;

namespace SkydiveBridge {
 // Persist only the correlation key, request digest and structured outcome.
 // The outgoing instruction and the window title never enter the inbox.
 internal sealed class Record {
    public Ticket Ticket {get;set;}
    // Only an explicit caller note is retained, never a generated title as context.
    public string Note {get;set;}
    public D Result {get;set;}
    public DateTime Created {get;set;}
    public List<D> Timeline {get;set;}
    public bool Truncated {get;set;}
    internal const int Capacity=48;
    // Store only local classifications, counters and relative times. Never copy
    // the entire response, the native task title or the text of a question.
    static readonly string[] fields={"progress_seq","progress_ms","progress_state","native_commands","native_results",
        "steer_revision","steer_ready","steer_state","steer_blocked","native_reasoning_events","last_native_event","activity_hint","quiet","seen_markers","native_notice","last_panel_notice"};
    internal void Remember(){
        if(Timeline==null)Timeline=new List<D>();
        var point=new D();
        foreach(var key in fields)if(Result.ContainsKey(key))point[key]=Result[key];
        if(Timeline.Count>0&&Object.Equals(Timeline[Timeline.Count-1]["progress_seq"],point["progress_seq"]))return;
        if(Timeline.Count==Capacity){Timeline.RemoveAt(0);Truncated=true;}
        Timeline.Add(point);
    }
    internal void IncludeTimeline(D output){
        if(Timeline==null)return;
        output["timeline"]=Timeline.ToArray();
        output["timeline_truncated"]=Truncated;
    }
 }
 internal static class Inbox {
#if SKYDIVE_FIXTURE
    internal static readonly string Root=Path.Combine(Environment.CurrentDirectory,"jobs");
#else
    internal static readonly string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SkydiveWindowsMCP","jobs-v1");
#endif
    static string FileName(string id){
        Guid g;
        if(!Guid.TryParseExact(id,"N",out g)||id!=g.ToString("N"))throw new ApplicationException("invalid_job_id");
        return Path.Combine(Root,id+".bin");
    }
    static void Check(string path){
        if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException();
    }
    internal static void Write(string id,Record data){
        string file=FileName(id);
        Directory.CreateDirectory(Root);Check(Root);
        var raw=Encoding.UTF8.GetBytes(Json.Make(data));
        byte[] bytes=ProtectedData.Protect(raw,Encoding.ASCII.GetBytes(id),DataProtectionScope.CurrentUser);
        string tmp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            using(var stream=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))stream.Write(bytes,0,bytes.Length);
            if(File.Exists(file)){Check(file);File.Replace(tmp,file,null);}
            else File.Move(tmp,file);
        }finally{if(File.Exists(tmp))File.Delete(tmp);}
    }
    internal static bool Exists(string id){return File.Exists(FileName(id));}
    internal static Record Read(string id){
        string path=FileName(id);
        Check(Root);Check(path);
        byte[] bytes;
        using(var file=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete)){
            if(file.Length>131072)throw new IOException();
            bytes=new BinaryReader(file).ReadBytes((int)file.Length);
        }
        var raw=ProtectedData.Unprotect(bytes,Encoding.ASCII.GetBytes(id),DataProtectionScope.CurrentUser);
        var data=new JavaScriptSerializer().Deserialize<Record>(Encoding.UTF8.GetString(raw));
        if(data==null||Json.Str(data.Result,"job_id")!=id)throw new IOException();
        return data;
    }
    internal static D List(int limit){
        var items=new List<object>();
        if(Directory.Exists(Root)){
            Check(Root);
            foreach(var file in new DirectoryInfo(Root).EnumerateFiles("*.bin").OrderByDescending(x=>x.LastWriteTimeUtc).Take(limit)){
                try{
                    var id=Path.GetFileNameWithoutExtension(file.Name);
                    var data=Read(id);
                    if(data.Created.ToUniversalTime()<DateTime.UtcNow.AddDays(-7))continue;
                    D d=data.Result;
                    items.Add(new{job_id=id,created_utc=data.Created.ToUniversalTime().ToString("o"),state=Json.Str(d,"state"),
                        reply_state=Json.Str(d,"reply_state"),finished=Json.Get(d,"finished"),verified=Json.Get(d,"verified")});
                }catch{ }
            }
        }
        return new D{{"ok",true},{"jobs",items}};
    }
    internal static void Prune(){
        if(!Directory.Exists(Root))return;
        Check(Root);
        foreach(var file in new DirectoryInfo(Root).EnumerateFiles("*.bin")){
            if(file.LastWriteTimeUtc>=DateTime.UtcNow.AddDays(-7))continue;
            try{
                string id=Path.GetFileNameWithoutExtension(file.Name);
                if(Read(id).Created.ToUniversalTime()<DateTime.UtcNow.AddDays(-7)){
                    File.Delete(FileName(id));File.Delete(Path.Combine(Root,id+".wake"));
                }
            }catch{}
        }
    }
 }
 internal sealed class Delivery {
    readonly object gate=new object();
    readonly Job job;
    readonly Record record;
    string notified;
    readonly Activity activity=new Activity();
    LiveSession live;
    internal D Steer(D args){
        lock(gate){
            if(live==null||!Observing())return LiveSession.Rejected("no_live_session");
            try{
                var result=live.Enqueue(args);
                if(true.Equals(Json.Get(result,"steer_accepted"))){
                    PublishChange();result["progress_seq"]=record.Result["progress_seq"];
                }
                return result;
            }catch(ApplicationException ex){return LiveSession.Rejected(ex.Message);}
        }
    }
    internal bool OwnsWindow(IntPtr window){
        var prior=job.OriginalTarget;
        return prior!=null&&prior.Handle==window&&prior.ReadyToSend()&&HandoffReady();
    }
    internal bool HandoffReady(){
        try{
            lock(gate)using(var db=new TaskStore(TaskStore.Locate())){
                db.Snapshot();
                return true.Equals(Json.Get(record.Result,"verified"))&&true.Equals(Json.Get(record.Result,"finished"))&&
                    ValidPrior(db,record.Ticket)&&db.IdleQueue();
            }
        }catch{return false;}
    }
    internal void WaitHandoff(Job next){
        var timer=Stopwatch.StartNew();
#if !GOAL_FIXTURE
        var origin=job.OriginalTarget;
        var stamp=Native.InputStamp();
#endif
        using(var reader=new TaskStore.Reader())for(;;){
            if(next.Cancelled||Server.Closing)throw new ApplicationException("cancelled_before_send");
            if(timer.ElapsedMilliseconds>=2500)throw new ApplicationException("handoff_not_ready");
            bool ready;
            try{
                var t=record.Ticket;
                var db=reader.Begin(t);
                try{
                    if(!ValidPrior(db,t))throw new ApplicationException("handoff_changed");
                    ready=db.IdleQueue();
                }finally{reader.End();}
            }catch{throw new ApplicationException("handoff_changed");}
#if !GOAL_FIXTURE
            if(!stamp.HasValue||Native.InputStamp()!=stamp||!Native.ActiveDesktop()||
               origin==null||!origin.ReadyToSend()||Native.GetForegroundWindow()!=origin.Handle||
               !Native.NormalKeys()||Native.ProcessId()!=job.PanelPid)throw new ApplicationException("handoff_changed");
            if(Native.Compatible(job.PanelPid)){
                var panel=ViewState.Capture(PanelView.Get(job.PanelPid));
                if(panel.Voice||panel.Error||!String.IsNullOrEmpty(panel.Value))throw new ApplicationException("handoff_changed");
                ready=ready&&!panel.Busy;
            }
#endif
            if(ready)return;
            Thread.Sleep(70);
        }
    }
    static bool ValidPrior(TaskStore db,Ticket t){
        if(t==null||t.Row<=0||db.HighWater()!=t.Row)return false;
        string text;
        var row=t.Match(db.Read(t));
        return row!=null&&!row.hidden&&row.state=="done"&&Activity.Notice(row.reason)==null&&t.Decode(row,out text)=="result";
    }
    long stopHigh,stopSession;
    internal bool Approve(int revision){
        if(revision==Job.HandoffCheck)return job.PreviousStep!=null&&job.PreviousStep.HandoffReady();
        lock(gate){
            if(revision!=Job.StopCheck)return live!=null&&Observing()&&live.Approve(revision);
            if(stopHigh!=0||record.Ticket==null||true.Equals(record.Result["finished"])||
                true.Equals(Json.Get(record.Result,"question_pending"))||record.Result.ContainsKey("question_confirming"))return false;
            try{
                using(var db=new TaskStore(TaskStore.Locate())){
                    db.Snapshot();
                    var t=record.Ticket;
                    var row=t.Match(db.Read(t));
                    long high=db.HighWater();
                    string text;
                    if(row==null||row.hidden||(row.state!="active"&&row.state!="running")||
                       !String.IsNullOrEmpty(row.reason)||t.Decode(row,out text)!="pending"||!db.IdleQueue()||
                       (live!=null?!live.Owns(db,high):high!=row.id))return false;
                    if(live!=null)stopSession=db.Session(job.PanelPid);
                    stopHigh=high;
                    return true;
                }
            }catch{return false;}
        }
    }
    // An idle or hidden panel alone does not identify the job it stopped.
    internal void CheckStop(D result){
        if(!true.Equals(Json.Get(result,"stop_attempted")))return;
        result["confirmed_stopped"]=false;
        if(!true.Equals(Json.Get(result,"stop_idle_observed"))||stopHigh==0)return;
        var clock=Stopwatch.StartNew();
        do{
            try{
                lock(gate)using(var db=new TaskStore(TaskStore.Locate())){
                    db.Snapshot();
                    var t=record.Ticket;
                    var row=t.Match(db.Read(t));
                    long current=live==null?0:db.Session(job.PanelPid);
                    if(current!=0&&current!=stopSession)return;
                    if(row==null||row.hidden||db.HighWater()!=stopHigh||!db.IdleQueue()||
                       row.state=="user_takeover"||row.reason=="user_takeover")return;
                    string reason=String.IsNullOrEmpty(row.reason)?row.state:row.reason;
                    if((row.state=="done"||row.state==reason&&reason!="paused")&&
                       (reason=="paused"||reason=="stopped"||reason=="cancelled"||reason=="canceled")){
                        result["confirmed_stopped"]=true;
                        result["stop_evidence"]="bound_"+reason+"_and_idle";
                        if(job.Request.CancelTrial&&true.Equals(Json.Get(result,"cancelled")))result["ok"]=true;
                        return;
                    }
                    if(row.state!="active"&&row.state!="running")return;
                }
            }catch{return;}
            Thread.Sleep(60);
        }while(clock.ElapsedMilliseconds<1200);
    }
    internal void ReportChange(int revision,string status){
        lock(gate){
            if(live==null||!Observing())return;
            live.Report(revision,status);PublishChange();
        }
    }
    void PublishChange(){
        if(UpdateProgress(record.Result,job.Age.ElapsedMilliseconds)){
            Persist();Monitor.PulseAll(gate);
        }
    }
    readonly HashSet<string> alerts=new HashSet<string>();
    bool durable;
    internal void WakeArmed(){
        lock(gate)record.Result["wake_armed"]=true;
    }
    internal Delivery(Job j){
        job=j;
        record=new Record{Created=DateTime.UtcNow,Result=new D{
            {"job_id",j.Token},{"state","running"},{"reply_state","unconfirmed"},{"retry_safe",false},
            {"progress_seq",0},{"progress_state","dispatching"},{"progress_message","正在核对目标并派发"},{"progress_ms",0},
            {"verified",false},{"ok",true},{"finished",false}}};
        record.Remember();
    }
    internal static bool StoreAvailable(out bool sessions,out bool active){
        sessions=false;active=false;
        try{
            using(var db=new TaskStore(TaskStore.Locate())){
                active=db.ActiveTask();
                try{db.CheckSessionSchema();sessions=true;}catch{ /* Ordinary goals remain available. */ }
                return true;
            }
        }catch{return false;}
    }
    internal void Arm(Requested q,Func<string[],int[]> visible=null){
        try{
            using(var db=new TaskStore(TaskStore.Locate())){
                if(job.PreviousStep!=null){
                    db.Snapshot();
                    if(!ValidPrior(db,job.PreviousStep.record.Ticket)||!db.IdleQueue())throw new ApplicationException("handoff_changed");
                }
                q.Tag=Guid.NewGuid().ToString("N").Substring(0,16).ToUpperInvariant();
                if(q.Mode!=null){
                    if(q.Mode=="warmup")q.Continuation("x",1);
                    try{db.CheckSessionSchema();}
                    catch{throw new ApplicationException("session_unavailable");}
                }
                if(q.Prompt().Length>Requested.PromptLimit)throw new ApplicationException("instruction_too_long");
                lock(gate){
                    if(q.Mode!=null){
                        job.Goal=q;
                        live=new LiveSession(job,q,record);
                    }
                    record.Note=q.Note;
                    job.Request=q;
                    if(q.Note!=null)record.Result["has_task_note"]=true;
                    if(q.Guide!=null)record.Result["guide_mode"]=q.Guide;
                    if(q.ControlState!=null)record.Result["verification_control_state"]=q.ControlState;
                    if(q.ExpectedTexts!=null)record.Result["verification_count"]=q.ExpectedTexts.Length;
                    record.Ticket=new Ticket{Profile=db.Profile,Before=db.HighWater(),Tag=q.Tag,RequestHash=Ticket.Hash(q.Prompt())};
                    Inbox.Write(job.Token,record);durable=true;
                }
            }
        }catch(ApplicationException){throw;}catch{throw new ApplicationException("result_store_unavailable");}
        ThreadPool.QueueUserWorkItem(delegate{Watch(q.Markers,visible);});
    }
    internal static void Refresh(Record data,bool activity=false,LiveSession session=null,TaskStore.Reader reader=null){
        if(data.Ticket==null)return;
        var t=data.Ticket; D d=data.Result;
        string prior=Json.Str(d,"reply_state");
        if(prior=="question"&&d.ContainsKey("reply_text")||prior=="result"||prior=="failed"||prior=="takeover"||prior=="not_submitted")return;
        bool once=reader==null;
        if(once)reader=new TaskStore.Reader();
        try{
            var db=reader.Begin(t);
            try{
                var row=t.Match(db.Read(t)); string reply;
                string state=t.Decode(row,out reply);
                if(session!=null){
                    if(state=="question"&&session.Question(row,reply)){
                        state="pending";
                        if(!true.Equals(Json.Get(d,"question_pending")))reply=null;
                    }else session.ClearQuestion();
                }
                d.Remove("store_error");
                d["request_matched"]=row!=null;d["reply_state"]=state;
                if(reply!=null)d["reply_text"]=reply;
                if(row!=null)d["retry_safe"]=false;
                if(row!=null){
                    string hint=Activity.Notice(row.reason)??Activity.Notice(row.state);
                    if(state=="pending"){
                        hint=hint??Activity.ActionHint(row.title);
                        if(hint!=null)d["native_hint"]=hint;else d.Remove("native_hint");
                    }else{
                        d.Remove("native_hint");
                        if(hint!=null)d["native_notice"]=hint;
                    }
                    if(state!="pending"||prior!="pending"){
                        try{d["native_file_count"]=db.AssociatedFiles(row.id);}catch{}
                    }
                    if(activity)db.Activity(row,d);
                    if(session!=null)session.Observe(db,row);
                }
            }finally{reader.End();}
        }catch{reader.Dispose();d["store_error"]=true;d["retry_safe"]=false;if(session!=null)d["steer_ready"]=false;}
        finally{if(once)reader.Dispose();}
    }
    static bool Terminal(D d){
        string state=Json.Str(d,"reply_state");
        return state=="result"||Interrupt(state);
    }
    static bool Interrupt(string state){
        return state=="question"||state=="failed"||state=="takeover";
    }
    // Use only local fixed messages and counts. Titles, window text, request
    // values and the job ID never become progress notification content.
    static bool UpdateProgress(D d,long elapsed){
        string state=Json.Str(d,"state"),phase=Json.Str(d,"reply_state");
        string stage,message;
        if(state=="manual_takeover"||phase=="takeover"){stage="takeover";message="用户已接管";}
        else if(phase=="question"){stage="question";message="Skydive 需要补充信息";}
        else if(phase=="failed"){stage="failed";message="Skydive 报告失败"+Activity.Failure(d);}
        else if(state=="cancelled"){stage="cancelled";message="任务已取消";}
        else if(state=="worker_unconfirmed"){stage="unknown";message="原连接状态待核实";}
        else if(true.Equals(Json.Get(d,"finished"))){
            if(true.Equals(Json.Get(d,"verified"))){stage="verified";message="窗口核验通过";}
            else if(phase=="not_submitted"){stage="not_submitted";message="未提交任务";}
            else {stage="review";message="执行已结束，需核实结果";}
        }else if(phase=="result"||phase=="unverified"){stage="verifying";message="已收到原生结束信号，正在核验窗口";}
        else if(phase=="pending"){
            stage="running";message="Skydive 已收到任务"+Activity.Describe(d)+LiveSession.Describe(d);
            var seen=Json.Get(d,"seen_markers") as int[];
            if(seen!=null)message+="，已见界面标记 "+String.Join("、",seen);
        }else return false;
        if(stage!="running"){if(d.ContainsKey("steer_ready"))d["steer_ready"]=false;d.Remove("quiet");d.Remove("activity_hint");d.Remove("native_hint");}
        if(message==Json.Str(d,"progress_message"))return false;
        d["progress_seq"]=Convert.ToInt32(Json.Get(d,"progress_seq"))+1;
        d["progress_ms"]=elapsed;d["progress_state"]=stage;d["progress_message"]=message;
        return true;
    }
    void Persist(){
        record.Remember();
        try{Inbox.Write(job.Token,record);durable=true;}catch{durable=false;}
    }
    // WAL changes wake this job without a polling round trip through the model.
    // Keep the periodic read as a fallback for unsupported or coalesced events.
    FileSystemWatcher ObserveWrites(){
        FileSystemWatcher watcher=null;
        try{
            var path=TaskStore.Locate();
            if(Ticket.Hash(Path.GetFullPath(path))!=record.Ticket.Profile)return null;
            watcher=new FileSystemWatcher(Path.GetDirectoryName(path),Path.GetFileName(path)+"-wal");
            watcher.NotifyFilter=NotifyFilters.LastWrite|NotifyFilters.Size;
            watcher.Changed+=delegate{lock(gate){changed=true;Monitor.PulseAll(gate);}};
            watcher.EnableRaisingEvents=true;
            return watcher;
        }catch{if(watcher!=null)watcher.Dispose();return null;}
    }
    bool changed;
    bool Observing(){
        return !Server.Closing&&!job.Cancelled&&job.NativeState=="pending"&&!true.Equals(record.Result["finished"]);
    }
    // UI Automation can block. Keep optional target reads off the receipt watcher,
    // the cancellation channel and the elevated helper. Report only seen indices.
    void ObserveMarkers(string[] markers,Func<string[],int[]> visible){
        var seen=new List<int>();
        try{
            while(seen.Count<markers.Length){
                int before=seen.Count;
                lock(gate)if(!Observing())return;
                foreach(int index in visible(markers))if(!seen.Contains(index))seen.Add(index);
                if(before!=seen.Count)lock(gate){
                    if(!Observing())return;
                    record.Result["seen_markers"]=seen.ToArray();
                    ObserveActivity(record.Result);
                    UpdateProgress(record.Result,job.Age.ElapsedMilliseconds);
                    Persist();Monitor.PulseAll(gate);
                }
                if(seen.Count<markers.Length)Thread.Sleep(500);
            }
        }catch{ /* An unavailable control must not affect the desktop job. */ }
    }
    void ObserveActivity(D d){
        if(!activity.Observe(d,job.Age.ElapsedMilliseconds,job.PanelHint)||job.Cancelled)return;
        string reason=true.Equals(Json.Get(d,"quiet"))?"quiet":Json.Str(d,"activity_hint");
        if(alerts.Add(reason))Resident.Alert(job.Token,reason=="quiet"?"quiet":"notice");
    }
    void Watch(string[] markers,Func<string[],int[]> visible){
        bool waiting=false;
        try{
            bool observing=false;
            using(var reader=new TaskStore.Reader())
            using(var watcher=ObserveWrites())for(;;){
                lock(gate){
                    var d=record.Result;
                    if(true.Equals(d["finished"]))return;
                    string last=Json.Str(d,"reply_state");
                    Refresh(record,true,live,reader);
#if SKYDIVE_FIXTURE
                    d["fixture_reader_opens"]=reader.Opens;
#endif
                    string phase=Json.Str(d,"reply_state");
                    if(true.Equals(Json.Get(d,"request_matched")))job.NativeState=phase;
                    if(live!=null&&phase=="pending")live.CheckDeadline();
                    if(true.Equals(Json.Get(d,"question_pending"))&&alerts.Add("ask"+d["question_seq"]))
                        Resident.Alert(job.Token,"question");
                    if(!observing&&markers!=null&&visible!=null&&phase=="pending"){
                        observing=true;
                        ThreadPool.QueueUserWorkItem(delegate{ObserveMarkers(markers,visible);});
                    }
                    if(last!=phase){
                        if(true.Equals(d["request_matched"])&&!d.ContainsKey("matched_ms"))d["matched_ms"]=job.Age.ElapsedMilliseconds;
                        if(Terminal(d))d["reply_ms"]=job.Age.ElapsedMilliseconds;
                    }
                    ObserveActivity(d);
                    if(UpdateProgress(d,job.Age.ElapsedMilliseconds)||last!=phase){
                        Persist();Monitor.PulseAll(gate);
                    }
                    if(Terminal(d)){
                        string kind=Json.Str(d,"reply_state");
                        if(kind!="result"){notified=kind;Resident.Alert(job.Token,kind);}
                        return;
                    }
                    if(!waiting&&phase=="unconfirmed"&&job.Age.ElapsedMilliseconds>=20000){
                        waiting=true;Resident.Alert(job.Token,"waiting");
                    }
                    changed=false;
                    Monitor.Wait(gate,watcher==null?100:200);
                    // Coalesce bursts while letting the SQLite writer commit.
                    if(changed)Monitor.Wait(gate,8);
                }
            }
        }catch{ /* A final read is also performed when the foreground worker ends. */ }
    }
    internal static string Kind(D d){
        string reply=Json.Str(d,"reply_state"),state=Json.Str(d,"state");
        if(state=="manual_takeover"||reply=="takeover")return "takeover";
        if(state=="cancelled")return "attention";
        if(Interrupt(reply))return reply;
        if(state=="timed_out"||state=="target_lost"||state=="session_changed"||state=="connection_error"||
           state=="helper_state_unknown"||state=="postcondition_lost")return "attention";
        if(true.Equals(Json.Get(d,"verified")))return "verified";
        if(reply=="not_submitted")return "not_sent";
        if(reply=="result")return "result";
        return "attention";
    }
    // Keep the next step explicit for live, archived and late replies alike.
    static void Describe(D d){
        bool finished=true.Equals(Json.Get(d,"finished"));
        string kind=Kind(d);
        if(!finished&&true.Equals(Json.Get(d,"question_pending"))&&Json.Str(d,"state")!="worker_unconfirmed"){
            d["next_action"]="ask_user";d["event"]="question";d["retry_safe"]=false;return;
        }
        if(!finished&&!Interrupt(kind)&&Json.Str(d,"state")!="worker_unconfirmed"){
            d["next_action"]="wait_for_event";return;
        }
        if(Interrupt(kind)||Json.Str(d,"state")=="worker_unconfirmed"){
            d["ok"]=false;d["verified"]=false;d["retry_safe"]=false;
        }
        d["event"]=kind;
        d["next_action"]=kind=="question"?"ask_user":kind=="takeover"?"stop":kind=="verified"?"done":
            kind=="result"||kind=="attention"&&Json.Str(d,"state")=="review_required"?"verify":"inspect";
    }
    internal void Finish(D result){
        lock(gate){
            D d=record.Result;
            foreach(var p in result)if(p.Key!="diagnostic")d[p.Key]=p.Value;
            d["finished"]=true;d["wall_ms"]=job.Age.ElapsedMilliseconds;
            if(job.Cancelled)d["cancellation_requested"]=true;
            if(false.Equals(Json.Get(d,"submitted"))&&false.Equals(Json.Get(d,"draft_possible"))&&!true.Equals(Json.Get(d,"request_matched")))
                d["reply_state"]="not_submitted";
            else Refresh(record,false,live);
            if(live!=null)live.Close();
            if(true.Equals(Json.Get(d,"request_matched")))d["retry_safe"]=false;
            if(Terminal(d)&&!d.ContainsKey("reply_ms"))d["reply_ms"]=job.Age.ElapsedMilliseconds;
            string kind=Kind(d);
            Describe(d);UpdateProgress(d,job.Age.ElapsedMilliseconds);
            if(job.PreviousId!=null)d[job.Relation]=job.PreviousId;
            if(job.Parent==null&&job.Request!=null)Sessions.Remember(job,d);
            Persist();Monitor.PulseAll(gate);
            if(notified!=kind){notified=kind;Resident.Alert(job.Token,kind);}
        }
        if(record.Ticket!=null && true.Equals(Json.Get(result,"submitted"))&&!Terminal(record.Result))
            ThreadPool.QueueUserWorkItem(delegate{CheckLateReply();});
        ThreadPool.QueueUserWorkItem(delegate{try{Inbox.Prune();}catch{}});
    }
    // The title can arrive after the overlay is already idle. Never touch the UI
    // during this grace period, and never let a title upgrade UI verification.
    void CheckLateReply(){
        try{
            using(var reader=new TaskStore.Reader())
            for(int n=0;n<60&&!Server.Closing;n++){
                Thread.Sleep(500);
                lock(gate){
                    D d=record.Result;
                    Refresh(record,reader:reader);
                    if(!Terminal(d))continue;
                    d["reply_ms"]=job.Age.ElapsedMilliseconds;
                    string kind=Kind(d);Describe(d);UpdateProgress(d,job.Age.ElapsedMilliseconds);Persist();
                    if(notified!=kind)Resident.Alert(job.Token,kind);
                    return;
                }
            }
        }catch{}
    }
    internal D Wait(int ms,Action<string> progress=null,int after=-1,bool timeline=false){
        var clock=Stopwatch.StartNew();
        int reported=-1;
        for(;;){
            string message;
            lock(gate){
                D d=record.Result;
                int current=(int)d["progress_seq"];
                bool finished=true.Equals(d["finished"]),interrupt=Interrupt(Json.Str(d,"reply_state"));
                long left=ms==Timeout.Infinite?Timeout.Infinite:ms-clock.ElapsedMilliseconds;
                if(finished||interrupt||true.Equals(Json.Get(d,"question_pending"))&&after<0||Server.Closing||(after>=0&&current!=after)||(ms!=Timeout.Infinite&&left<=0)){
                    var copy=new D(d);
                    if(ms==0&&!finished&&!interrupt)copy["state"]="accepted";
                    copy["durable"]=durable;
                    if(!finished){
                        long now=job.Age.ElapsedMilliseconds;
                        copy["elapsed_ms"]=now;
                        if(Json.Str(d,"reply_state")=="pending"&&d.ContainsKey("last_activity_ms"))
                            copy["no_progress_ms"]=Math.Max(0,now-Convert.ToInt64(d["last_activity_ms"]));
                    }
                    Describe(copy);
                    if(timeline)record.IncludeTimeline(copy);
                    return copy;
                }
                if(progress==null||reported==current){Monitor.Wait(gate,(int)left);continue;}
                reported=current;
                message=Json.Str(d,"progress_message");
            }
            // A client reading its stdout slowly must not stall native-event processing.
            progress(message);
        }
    }
    internal static D Recover(string id,int ms,bool timeline=false){
        var clock=Stopwatch.StartNew();
        using(var reader=new TaskStore.Reader())
        do{
            Record data;
            try{
                if(!Inbox.Exists(id))return AsyncReceipt.Result(id);
                data=Inbox.Read(id);
            }
            catch(ApplicationException){throw;}
            catch{return new D{{"ok",false},{"state","job_unavailable"},{"retry_safe",false}};}
            var d=data.Result;
            if(Json.Str(d,"reply_state")!="not_submitted")Refresh(data,reader:reader);
            string phase=Json.Str(d,"reply_state");
            bool watching=data.Ticket!=null && (phase=="pending" || phase=="unconfirmed") &&
                (!true.Equals(Json.Get(d,"finished"))||Json.Str(d,"state")=="idle_unverified");
            if(!watching||clock.ElapsedMilliseconds>=ms){
                if(!true.Equals(d["finished"])){d["state"]="worker_unconfirmed";d["retry_safe"]=false;}
                d.Remove("can_handoff");d.Remove("can_continue_question");d.Remove("question_confirming");d.Remove("question_pending");d.Remove("question_id");
                Sessions.Describe(id,d);
                if(d.ContainsKey("steer_ready"))d["steer_ready"]=false;
                Describe(d);
                if(d.ContainsKey("progress_seq"))UpdateProgress(d,Convert.ToInt64(Json.Get(d,"progress_ms")));
                if(timeline)data.IncludeTimeline(d);
                return d;
            }
            Thread.Sleep(200);
        }while(!Server.Closing);
        return new D{{"ok",false},{"state","closing"},{"retry_safe",false}};
    }
 }
}
