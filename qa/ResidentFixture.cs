// Offline-only entry point. Mock tasks are written by qa/resident_test.py.
#if SKYDIVE_FIXTURE
using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Threading;
using System.Collections.Generic;
using D=System.Collections.Generic.Dictionary<string,object>;
namespace SkydiveBridge {
 internal static class ResidentFixture {
    static int checks;
    static void Check(bool b,string name){if(!b)throw new Exception(name); checks++;}
    static bool Throws(Action a){try{a();return false;}catch{return true;}}
    static TaskRow Example(Ticket t,string title){
        return new TaskRow{id=11,request="demo",state="done",title=title+" "+t.Tag,source="typed",submission_id=Guid.NewGuid().ToString("D")};
    }
    static void Main(string[] args){
        Console.InputEncoding=Console.OutputEncoding=new System.Text.UTF8Encoding(false);
        if(args.Length==2){
            Record saved=Inbox.Read(args[0]);
            long epoch=0;
            Check(QuestionStop.Bound(saved,77,ref epoch,false)==(args[1]=="active"),"exact live question");
            long oldEpoch=94;
            Check(!QuestionStop.Bound(saved,77,ref oldEpoch,false),"session replaced");
            epoch=0;
            Check(!QuestionStop.Bound(saved,78,ref epoch,false),"unrelated writer");
            epoch=95;
            Check(QuestionStop.Bound(saved,77,ref epoch,true)==(args[1]=="stopped"),"terminal reason and task");
            return;
        }
        if(args.Length==1){
            D recovered=Delivery.Recover(args[0],0);
            Check(Json.Str(recovered,"reply_text")=="选哪个？","read question in new process");
            Check(Json.Str(recovered,"event")=="question","event in new process");
            Check(Json.Str(recovered,"next_action")=="ask_user","same action in new process");
            Check(false.Equals(recovered["retry_safe"]),"no retry");
            Check(Inbox.List(20).ContainsKey("jobs"),"list available");
            Console.WriteLine(checks);return;
        }
        Check(Resident.Availability(0,false,true,false)=="restart_required","restart");
        Check(Resident.Availability(0,false,false,false)=="uac_disabled","uac disabled");
        Check(Resident.Availability(17,true,true,false)=="uiaccess_missing","token absent");
        Check(Resident.Availability(17,true,true,true)==null,"token present");
        Check(Throws(()=>Inbox.Read("../x")),"no path traversal");
        var t=new Ticket{Tag="1234567890ABCDEF",RequestHash=Ticket.Hash("demo"),Before=10};
        var r=Example(t,"OK test");string answer;
        Check(t.Match(new[]{r})==r,"bind");
        Check(t.Decode(r,out answer)=="result"&&answer=="test","reply");
        Check(Throws(()=>t.Match(new[]{r,r})),"duplicate");
        Check(Throws(()=>t.Match(new[]{Example(t,"OK test")})),"replaced submission");
        Check(Throws(()=>t.Match(new TaskRow[0])),"lost task");
        r=Example(t,"NO error");Check(t.Decode(r,out answer)=="failed"&&answer=="error","failure");
        r=Example(t,"ASK 选哪个？");r.state="running";
        Check(t.Decode(r,out answer)=="question"&&answer=="选哪个？","live question");
        r=Example(t,"OK test");r.state="running";
        Check(t.Decode(r,out answer)=="pending"&&answer==null,"pending cannot succeed");
        r.state="done";r.title="OK unrelated";
        Check(t.Decode(r,out answer)=="unverified","unknown title");
        r=Example(t,"OK line\nbreak");Check(t.Decode(r,out answer)=="unverified","invalid characters");
        r=Example(t,"OK yes");r.reason="interrupted";
        Check(t.Decode(r,out answer)=="failed","interruption is final");
        r.reason="user_takeover";Check(t.Decode(r,out answer)=="takeover","takeover outranks title");
        r=Example(t,"NO 停止");r.state="failed";
        Check(t.Decode(r,out answer)=="failed"&&answer=="停止","matched failure text");
        r=Example(t,"ASK 简短问题");r.state="running";
        Check(t.Decode(r,out answer)=="pending","placeholder never ends a running task");
        r.state="waiting_for_input";Check(t.Decode(r,out answer)=="question"&&answer==null,"missing question text still signals");
        Check(Delivery.Kind(new D{{"state","manual_takeover"}})=="takeover","manual takeover");
        Check(Delivery.Kind(new D{{"state","timed_out"},{"reply_state","result"}})=="attention","timeout outranks late title");
        Check(Delivery.Kind(new D{{"verified",true},{"reply_state","failed"}})=="failed","failure outranks proof");
        Check(Delivery.Kind(new D{{"reply_state","result"},{"verified",false}})=="result","title alone not proof");
        var j=new Job(); var d=new Delivery(j);
        var q=new Requested{Title="Fixture",Action="Read label"};
        d.Arm(q);
        Check(true.Equals(d.Wait(0)["durable"]),"saved before submit");
        var updates=new List<string>();
        Check(!true.Equals(d.Wait(25,updates.Add)["finished"]),"non-blocking snapshot");
        Check(updates.Count==1&&!updates[0].Contains(q.Action),"progress without prompt");
        Console.WriteLine(Json.Make(new{tag=q.Tag,prompt=q.Prompt(),id=j.Token}));
        Console.ReadLine();
        var watch=Stopwatch.StartNew();
        var question=d.Wait(Timeout.Infinite);
        Check(Json.Str(question,"reply_state")=="question","woke on matching question");
        Check(true.Equals(question["request_matched"]),"exact request");
        Check(j.NativeState=="question"&&Json.Str(question,"next_action")=="ask_user"&&false.Equals(question["ok"]),"interrupt while worker active");
        Check(!true.Equals(question["verified"]),"no false success");
        Check(watch.ElapsedMilliseconds<3500,"early wake");
        j.Submitted=true;d.Finish(j.Reply("idle_unverified"));
        Check(true.Equals(d.Wait(0)["finished"]),"completed");
        Check(Json.Str(Inbox.Read(j.Token).Result,"reply_text")=="选哪个？","saved");
        Check(!Json.Make(Inbox.List(3)).Contains("选哪个"),"inbox no private content");
        var k=new Job();var delayed=new Delivery(k);
        var later=new Requested{Title="Fixture",Action="Read other label"};
        delayed.Arm(later);
        k.Submitted=true;delayed.Finish(k.Reply("idle_unverified"));
        Console.WriteLine(Json.Make(new{tag=later.Tag,prompt=later.Prompt(),id=k.Token,question_ms=watch.ElapsedMilliseconds}));
        Console.ReadLine();
        var late=Delivery.Recover(k.Token,2000);
        Check(Json.Str(late,"reply_state")=="result"&&Json.Str(late,"reply_text")=="done","late result");
        Check(false.Equals(late["verified"]),"late result does not override proof");
        var until=Stopwatch.StartNew();
        while(until.ElapsedMilliseconds<3000&&Json.Str(Inbox.Read(k.Token).Result,"reply_state")!="result")Thread.Sleep(50);
        Check(Json.Str(Inbox.Read(k.Token).Result,"reply_state")=="result","late result persisted");
        var m=new Job();var never=new Delivery(m);
        never.Finish(m.Reply("target_not_foreground"));
        Check(Json.Str(never.Wait(4000),"reply_state")=="not_submitted","known failure wakes immediately");
        Check(Json.Str(Delivery.Recover(m.Token,0),"state")=="target_not_foreground","recovered failure");
        Check(Resident.Message("question").Contains("回答"),"notification");
        Console.WriteLine(checks);
    }
 }
}
#endif
