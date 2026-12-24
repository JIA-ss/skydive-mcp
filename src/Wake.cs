using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using D=System.Collections.Generic.Dictionary<string,object>;

namespace SkydiveBridge {
 // Only the host environment can select a destination. An MCP request cannot
 // choose a thread, executable, message, or an answer to a pending question.
 internal sealed class Wake {
    readonly string thread,cli;
    string run;
    internal Wake(){
        Guid id;
        string path=Environment.GetEnvironmentVariable("T3CODE_CLI_PATH");
        if(!Guid.TryParseExact(Environment.GetEnvironmentVariable("T3CODE_THREAD_ID"),"D",out id)||id==Guid.Empty||
           !String.Equals(path,Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".t3","bin","t3.cmd"),StringComparison.OrdinalIgnoreCase)||
           !File.Exists(path)||path.IndexOfAny(new[]{'%','!','"','\r','\n'})>=0)return;
        cli=path;thread=id.ToString("D");
    }
    internal bool Available {get{return cli!=null;}}
    D Command(string message){
        string args="thread "+(message==null?"show "+thread+" --messages 0":"send "+thread+" -")+" --json";
        var info=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"cmd.exe"),"/d /v:off /s /c \"\""+cli+"\" "+args+"\""){
           UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,
           RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8,WorkingDirectory=Path.GetDirectoryName(cli)};
        using(var p=Process.Start(info)){
            var stdout=p.StandardOutput.ReadToEndAsync();
            var stderr=p.StandardError.ReadToEndAsync();
            if(message!=null)p.StandardInput.WriteLine(message);
            p.StandardInput.Close();
            if(!p.WaitForExit(6000)){try{p.Kill();}catch{}return null;}
            if(p.ExitCode!=0||!stdout.Wait(500)||!stderr.Wait(500)||message!=null)return null;
            return Json.Get(Json.Parse(stdout.Result),"thread") as D;
        }
    }
    internal static string Decide(D t,string id,string origin){
        if(t==null||Json.Str(t,"threadId")!=id||String.IsNullOrEmpty(origin)||Json.Str(t,"latestRunId")!=origin||
           !false.Equals(Json.Get(t,"settled"))||!false.Equals(Json.Get(t,"archived"))||!false.Equals(Json.Get(t,"snoozed"))||
           !0.Equals(Json.Get(t,"pendingRequestCount")))return "skip";
        string state=Json.Str(t,"status");
        if(state=="running"&&Json.Str(t,"activeRunId")==origin)return "wait";
        return (state=="completed"||state=="idle")&&Json.Get(t,"activeRunId")==null?"send":"skip";
    }
    internal bool Bind(){
        if(!Available)return false;
        try{
            var t=Command(null);run=Json.Str(t,"activeRunId");
            return Decide(t,thread,run)=="wait";
        }catch{return false;}
    }
    internal static bool Event(D d){
        return true.Equals(Json.Get(d,"finished"))||Json.Str(d,"reply_state")=="question"||
            true.Equals(Json.Get(d,"question_pending"))||Json.Str(d,"reply_state")=="failed";
    }
    internal static bool Deliver(string token,string folder,string id,string origin,Func<D> inspect,Action<string> send){
        Guid g;
        if(!Guid.TryParseExact(token,"N",out g)||g.ToString("N")!=token)return false;
        var path=Path.Combine(folder,token+".wake");
        if(File.Exists(path)||Decide(inspect(),id,origin)!="send")return false;
        // Claim exactly once before delivery. An ambiguous CLI response cannot
        // be retried, even on a new connection or after process termination.
        using(File.Open(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)){}
        send("Skydive MCP event for job "+token+". Read skydive_result for this job only. Report the outcome or relay its question. Do not repeat or resume any desktop action.");
        return true;
    }
    internal void Watch(string token){
        try{
            Guid g;
            if(!Guid.TryParseExact(token,"N",out g)||g.ToString("N")!=token||String.IsNullOrEmpty(run))return;
            using(var single=new Mutex(false,@"Local\SkydiveMCP-Wake-"+token)){
                if(!single.WaitOne(0))return;
                try{
                    var clock=Stopwatch.StartNew();
                    while(clock.Elapsed.TotalSeconds<180){
                        if(!Inbox.Exists(token)){Thread.Sleep(300);continue;}
                        var r=Inbox.Read(token);
                        if(DateTime.UtcNow-r.Created.ToUniversalTime()>TimeSpan.FromMinutes(4))return;
                        if(Json.Str(r.Result,"event")=="takeover"||Json.Str(r.Result,"state")=="cancelled")return;
                        if(!Event(r.Result)){Thread.Sleep(450);continue;}
                        var action=Decide(Command(null),thread,run);
                        if(action=="skip")return;
                        if(action=="wait"){Thread.Sleep(1500);continue;}
                        Deliver(token,Inbox.Root,thread,run,()=>Command(null),text=>Command(text));
                        return;
                    }
                }finally{single.ReleaseMutex();}
            }
        }catch{ /* Fail closed. Do not retry an uncertain message delivery. */ }
    }
    internal static int Arm(string token){
        try{
            var r=Inbox.Read(token);
            if(DateTime.UtcNow-r.Created.ToUniversalTime()>TimeSpan.FromMinutes(3))return 3;
            var w=new Wake();
            if(!w.Bind())return 4;
            return w.Start(token)?0:5;
        }catch{return 6;}
    }
    internal bool Start(string token){
        try{
            var info=new ProcessStartInfo(System.Reflection.Assembly.GetExecutingAssembly().Location,"--wake-t3 "+token){
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,RedirectStandardInput=true};
            info.EnvironmentVariables["SKYDIVE_WAKE_ORIGIN"]=run;
            using(var p=Process.Start(info))return p!=null;
        }catch{return false;}
    }
    internal static int Run(string token){
        var w=new Wake();
        if(!w.Available)return 4;
        w.run=Environment.GetEnvironmentVariable("SKYDIVE_WAKE_ORIGIN");
        w.Watch(token);return 0;
    }
 }
}