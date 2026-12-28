using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using D=System.Collections.Generic.Dictionary<string,object>;

namespace SkydiveBridge {
 // Each revision is single use. A receipt for the original goal alone cannot
 // establish that a later instruction reached that goal.
 internal sealed class LiveSession {
    internal const int MaxChanges=8;
    readonly Job job;
    readonly Requested goal;
    readonly Record record;
    readonly HashSet<string> used=new HashSet<string>();
    long epoch, high;
    Ticket addition;
    int revision;
    bool invalid,approved;
    long sentAt,readyAt=-1;
    bool Expired(){
        return goal.Mode=="warmup"&&revision==0&&readyAt>=0&&job.Age.ElapsedMilliseconds-readyAt>=10000;
    }
    internal void CheckDeadline(){
        if(!Expired()||job.Cancelled)return;
        Data["steer_ready"]=false;
        Data["warmup_expired"]=true;
        // Never press Stop on a replacement session, a manual takeover or a question.
        if(CheckNow())job.Cancelled=true;
    }
    internal static bool Blocked(string hint){
        return Activity.Urgent(hint)||hint=="focus_changed"||hint=="connection"||hint=="safety_check";
    }
    string state="starting";
    D Data { get{return record.Result;} }
    internal LiveSession(Job j,Requested q,Record r){
        job=j;goal=q;record=r;
        Data["session_mode"]=q.Mode;
        Data["steer_revision"]=0;
        Data["steer_ready"]=false;
        Data["steer_state"]=state;
    }
    internal static D Rejected(string reason){
        return new D{{"ok",false},{"state",reason},{"steer_accepted",false},{"retry_safe",false},{"next_action","inspect"}};
    }
    static bool Stopped(D d){
        return true.Equals(Json.Get(d,"finished"))||Json.Str(d,"reply_state")!="pending"||
            true.Equals(Json.Get(d,"store_error"))||Blocked(Json.Str(d,"native_hint"));
    }
    bool Available(){
        return !invalid&&!Stopped(Data)&&!job.Cancelled&&!Server.Closing&&job.NativeState=="pending"&&
            !Blocked(job.PanelHint);
    }
    bool TargetReady(){
        try{return job.SteerTargetReady!=null&&job.SteerTargetReady();}
        catch{return false;}
    }
    internal void Observe(TaskStore db,TaskRow row){
        Data.Remove("steer_blocked");
        Data["steer_ready"]=false;
        if(invalid||row==null)return;
        try{
            long session=db.Session(job.PanelPid);
            long latest=db.HighWater();
            if(epoch==0){
                if(session==0||row.state!="active"||row.hidden||latest!=row.id||
                   !db.Linked(row,row.request))return;
                epoch=session;high=row.id;state="ready";
                Data["session_ready_ms"]=readyAt=job.Age.ElapsedMilliseconds;
            }
            if(session!=0&&session!=epoch){Invalidate();return;}
            if(addition!=null&&(state=="accepted"||state=="submitted"||state=="linked")){
                if(latest>high){
                    var ack=addition.Match(db.Read(addition));
                    if(ack==null||ack.id!=latest||ack.id!=high+1||ack.submission_id==row.submission_id||
                       ack.created<row.created){Invalidate();return;}
                    if(db.Linked(row,ack.request)){
                        if(!approved){Invalidate();return;}
                        if(state!="linked")Data["steer_linked_ms"]=job.Age.ElapsedMilliseconds;
                        state="linked";
                        if(ack.hidden&&ack.state=="done"&&String.IsNullOrEmpty(ack.reason)){
                            if(answering!=null){answered=answering;answering=null;}
                            state="merged";high=ack.id;addition=null;
                        }else if(ack.state!="queued"){Invalidate();return;}
                    }
                }
            }else if(latest!=high){Invalidate();return;}
            if(row.state!="active"||row.hidden||session!=epoch)return;
            if(answered!=null&&row.title=="ASK "+answered+" "+goal.Tag)return;
            answered=null;
            if(Data.ContainsKey("question_confirming"))return;
            if((state=="ready"||state=="merged")&&revision<MaxChanges&&db.IdleQueue()&&
                !Stopped(Data)&&!Blocked(job.PanelHint)&&!job.Cancelled&&!Expired()){
                if(TargetReady())Data["steer_ready"]=true;
                else Data["steer_blocked"]="target_not_ready";
            }
        }catch{Data["steer_ready"]=false;}
        finally{Data["steer_state"]=state;}
    }
    void Invalidate(){
        invalid=true;state="unconfirmed";Data["steer_ready"]=false;Data["steer_state"]=state;
    }
    string question,answered,answering;
    int questions;
    long questionAt;
    // The native title can change to ASK just before the task closes.
    const int QuestionStableMs=350;
    // Only a still-active, tagged question is answerable without a new job.
    internal bool Question(TaskRow row,string text){
        if(goal.Mode!="live"||invalid||row==null||row.state!="active"||row.hidden||
            !Sessions.SafeQuestion(text)||Blocked(job.PanelHint)||Blocked(Activity.Notice(row.reason))||
            true.Equals(Json.Get(Data,"finished")))return false;
        if(text==answering||text==answered&&question==null)return true;
        if(addition!=null&&state=="accepted"){Invalidate();return false;}
        if(question!=text){
            ClearQuestion();
            question=text;questions++;
            questionAt=job.Age.ElapsedMilliseconds;
            Data["question_confirming"]=true;
            Data["question_seq"]=questions;
        }
        if(job.Age.ElapsedMilliseconds-questionAt<QuestionStableMs)return true;
        Data.Remove("question_confirming");
        if(!Data.ContainsKey("question_id"))Data["question_id"]=Guid.NewGuid().ToString("N");
        Data["question_pending"]=true;
        return true;
    }
    internal void ClearQuestion(){
        question=null;
        Data.Remove("question_confirming");
        Data.Remove("question_pending");Data.Remove("question_id");
        Data.Remove("reply_text");
    }
    bool SamePhase(Ticket t,TaskRow row){
        string text;
        var phase=t.Decode(row,out text);
        if(phase=="pending")return question==null&&answering==null;
        return phase=="question"&&text!=null&&text==(answering??question)&&Sessions.SafeQuestion(text);
    }
    internal bool Owns(TaskStore db,long latest){
        return !invalid&&epoch>0&&high==latest&&db.Session(job.PanelPid)==epoch&&
            (state=="ready"||state=="merged")&&addition==null&&question==null&&answering==null;
    }
    bool CheckNow(){
        if(!Available()||epoch==0)return false;
        try{
            using(var db=new TaskStore(TaskStore.Locate())){
                db.Snapshot();
                var t=record.Ticket;
                var row=t.Match(db.Read(t));
                return row!=null&&!row.hidden&&row.state=="active"&&SamePhase(t,row)&&
                    !Blocked(Activity.Notice(row.reason)??Activity.ActionHint(row.title))&&
                    db.Session(job.PanelPid)==epoch&&db.HighWater()==high&&db.IdleQueue()&&db.Linked(row,row.request);
            }
        }catch{return false;}
    }
    internal D Enqueue(D args){
        if(Json.Number(args,"revision",-1,0,MaxChanges)!=revision)return Rejected("stale_revision");
        if(Json.Number(args,"target_pid",-1,1,Int32.MaxValue)!=goal.Pid||Json.Str(args,"window_title")!=goal.Title)
            return Rejected("target_changed");
        if(Data.ContainsKey("question_confirming"))return Rejected("session_not_ready");
        if(question==null?args.ContainsKey("question_id"):Json.Str(args,"question_id")!=Json.Str(Data,"question_id"))
            return Rejected("question_changed");
        string text=Json.Str(args,"instruction");
        string prompt=goal.Continuation(text,revision+1);
        string digest=Ticket.Hash(text.Trim());
        if(used.Contains(digest))return Rejected("duplicate_instruction");
        if(!true.Equals(Json.Get(Data,"steer_ready"))||revision>=MaxChanges||!CheckNow()||Expired()||!TargetReady())return Rejected("session_not_ready");
        if(question!=null){answering=question;ClearQuestion();}
        revision++;used.Add(digest);
        addition=new Ticket{Profile=record.Ticket.Profile,Before=high,Tag=goal.Tag,RequestHash=Ticket.Hash(prompt)};
        approved=false;sentAt=Stopwatch.GetTimestamp();
        Data["steer_revision"]=revision;Data["steer_ready"]=false;Data["steer_state"]=state="accepted";
        Data.Remove("steer_linked_ms");
        bool acted=Convert.ToInt32(Json.Get(Data,"native_commands"))>0&&Convert.ToInt32(Json.Get(Data,"native_results"))>0;
        job.PostChange(new Change{Number=revision,Text=text,Start=sentAt,Answer=answering!=null,Acted=acted});
        return new D{{"ok",true},{"state","accepted"},{"steer_accepted",true},{"job_id",job.Token},
            {"steer_revision",revision},{"retry_safe",false},{"next_action","wait_for_event"}};
    }
    internal bool Approve(int n){
        // Recheck the same unanswered question before staging. Only the
        // subsequent numbered commit may consume this revision.
        if(n==Job.ReplyCheck)return answering!=null&&state=="accepted"&&!approved&&
            Change.Fresh(sentAt)&&CheckNow()&&Change.Fresh(sentAt);
        if(approved||n!=revision||state!="accepted"||!Change.Fresh(sentAt)||!CheckNow()||!Change.Fresh(sentAt))return false;
        approved=true;return true;
    }
    internal void Report(int n,string status){
        if(n!=revision||state!="accepted")return;
        if(status=="submitted"&&approved)state="submitted";
        else{Invalidate();Data["steer_error"]=Change.Error(status);}
        Data["steer_state"]=state;
    }
    internal void Close(){
        Data.Remove("question_confirming");
        Data.Remove("steer_blocked");
        Data["steer_ready"]=false;
        if(state=="starting"||state=="ready")Data["steer_state"]=state="closed";
        else if(state!="merged")Invalidate();
        if(goal.Mode=="warmup"&&revision==0||revision>0&&state!="merged"){
            Data["requires_check"]=true;
            if(!true.Equals(Json.Get(Data,"verified")))return;
            Data["ok"]=Data["verified"]=false;Data["state"]="continuation_unconfirmed";Data["retry_safe"]=false;
        }
    }
    internal static string Describe(D d){
        if(!d.ContainsKey("steer_state"))return "";
        string message;
        switch(Json.Str(d,"steer_state")){
            case "ready":message="原生会话已确认";break;
            case "accepted":message="桥接已接收补充";break;
            case "submitted":message="补充已提交，等待关联";break;
            case "linked":message="补充已关联原任务，等待处理";break;
            case "merged":message="原生已合并补充，结果待验证";break;
            case "unconfirmed":message="补充或会话归属未确认，切勿重发";break;
            default:message="等待原生会话确认";break;
        }
        if(true.Equals(Json.Get(d,"question_confirming")))message+="，正在确认原生任务是否仍在等待答复";
        if(true.Equals(Json.Get(d,"question_pending")))message+="，等待普通问题答复 "+d["question_seq"];
        if(d.ContainsKey("steer_blocked"))message+="，目标窗口未就绪，暂不可补充";
        return "，"+message+"（"+d["steer_revision"]+"）"+(true.Equals(Json.Get(d,"steer_ready"))?"，可补充":"");
    }
 }

 // One frame at a time over the existing, per-job authenticated connection.
 // Only the ordinary-permission parent reads the task database.
 internal sealed class Change {
    internal int Number;
    internal bool Answer,Acted;
    internal long Start;
    internal string Text;
    internal static bool Fresh(long ticks){
        long delta=Stopwatch.GetTimestamp()-ticks;
        return ticks>0&&delta>=0&&delta<=Stopwatch.Frequency*3;
    }
    internal string Frame(){
        return "+"+Json.Make(new{n=Number,text=Text,ticks=Start,answer=Answer,acted=Acted});
    }
    internal static Change Parse(string frame){
        if(frame.Length>3500)throw new ApplicationException("invalid_change");
        D d=Json.Parse(frame.Substring(1));
        long start;
        if(!Int64.TryParse(Convert.ToString(Json.Get(d,"ticks")),out start)||!Fresh(start))throw new ApplicationException("expired_change");
        return new Change{Number=Json.Number(d,"n",0,1,LiveSession.MaxChanges),Text=Json.Str(d,"text"),Start=start,Answer=Runner.Bool(d,"answer"),Acted=Runner.Bool(d,"acted")};
    }
    internal static string Error(string status){
        switch(status){
            case "session_changed":case "target_not_ready":case "not_available":case "input_changed":case "not_expandable":
            case "interrupted":case "change_during_open":case "no_editor":case "not_busy":
            case "no_value_pattern":case "draft_changed":case "commit_changed":case "draft_possible":
                return status;
            default:return "unconfirmed";
        }
    }
 }
}
