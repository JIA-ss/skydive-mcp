// The real stdio server and task watcher with an in-memory desktop endpoint.
// This type is never compiled into the installed binary.
#if GOAL_FIXTURE && SKYDIVE_FIXTURE
using System;
using System.IO;
using System.Text;
using D=System.Collections.Generic.Dictionary<string,object>;

namespace SkydiveBridge {
 internal sealed class GoalFixture:IEndpoint {
    readonly Job job;
    readonly Requested goal;
    string prompt;
    int ticks;
    bool stopped;
    GoalFixture(Job j,Requested q){job=j;goal=q;}
    internal static D Call(Job job,string tool,D args){
        if(tool!="skydive_run"&&tool!="skydive_send")return job.Reply("unsupported_fixture");
        var q=Requested.Parse(tool,args);
        var ep=new GoalFixture(job,q);
        job.PanelPid=1;
        job.SteerTargetReady=()=>!File.Exists("background.flag");
        job.Events.Arm(q,texts=>Target.MatchingIndices(texts,File.Exists("visible.txt")?File.ReadAllLines("visible.txt"):new string[0]));
        return Workflow.Execute(job,q,ep,()=>true,()=>job.Submitted&&q.Expected=="Marker");
    }
    public string Prepare(){
        if(goal.Action=="cancel-before"){
            File.WriteAllText("preparing.flag",job.Token);
            if(!System.Threading.SpinWait.SpinUntil(()=>job.Cancelled,5000))return "fixture_timeout";
        }
        return null;
    }
    public string Stage(string text){prompt=text;return null;}
    public void Submit(System.Action posting){
        if(goal.Action=="draft_changed")throw new ApplicationException("draft_changed");
        if(job.CheckHandoff&&!job.Confirm(Job.HandoffCheck))throw new ApplicationException("handoff_changed");
        posting();
        var message=new{prompt=prompt,tag=goal.Tag,id=job.Token};
        File.AppendAllText("submissions.jsonl",Json.Make(message)+"\n",new UTF8Encoding(false));
    }
    public string Activity(){
        if(stopped)return "idle";
        if(goal.Mode!=null&&job.SteeringOpen){
            var change=job.TakeChange();
            if(change!=null&&File.Exists("check-reply.flag")&&(!change.Answer||!job.Confirm(Job.ReplyCheck)))
                throw new ApplicationException("unbound_reply");
            if(change!=null&&job.Confirm(change.Number)){
                var message=new{prompt=goal.Continuation(change.Text,change.Number),tag=goal.Tag};
                File.AppendAllText("changes.jsonl",Json.Make(message)+"\n",new UTF8Encoding(false));
                job.Outcome(change.Number,"submitted");
            }
            return job.NativeState=="result"?"idle":"working";
        }
        if(goal.Mode!=null||goal.Action=="cancellable")return "working";
        if(goal.Action=="short")return "idle";
        ticks++;
        // Pause for several seconds, then resume. An early marker alone is insufficient.
        return ticks==1||ticks==22?"working":"idle";
    }
    public bool TryStop(){
        if(!job.Confirm(Job.StopCheck))return false;
        stopped=true;File.WriteAllText("stopped.flag",job.Token);return true;
    }
    public bool ClearOwnDraft(){return true;}
 }
}
#endif
