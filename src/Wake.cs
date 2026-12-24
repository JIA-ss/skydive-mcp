using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using D=System.Collections.Generic.Dictionary<string,object>;

namespace SkydiveBridge {
 // Only the host environment can select a destination. An MCP request cannot
 // choose a thread, executable, message, or an answer to a pending question.
 internal sealed class Wake {
    readonly string thread,cli;
    string run;
    static string ExpectedCli {
        get{
#if SKYDIVE_FIXTURE && GOAL_FIXTURE
            return Path.Combine(Environment.CurrentDirectory,"test-cli","t3.cmd");
#else
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".t3","bin","t3.cmd");
#endif
        }
    }
    internal Wake(){
        Guid id;
        string path=Environment.GetEnvironmentVariable("T3CODE_CLI_PATH");
        if(!Guid.TryParseExact(Environment.GetEnvironmentVariable("T3CODE_THREAD_ID"),"D",out id)||id==Guid.Empty||
           !String.Equals(path,ExpectedCli,StringComparison.OrdinalIgnoreCase)||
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
    internal static bool Suppressed(D d){
        var state=Json.Str(d,"state");
        return state=="cancelled"||state=="cancelled_before_send"||state=="manual_takeover"||
            true.Equals(Json.Get(d,"cancellation_requested"))||Json.Str(d,"event")=="takeover"||Json.Str(d,"reply_state")=="takeover";
    }
    internal static bool Event(D d){
        if(Suppressed(d))return false;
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
                        if(Suppressed(r.Result))return;
                        if(!Event(r.Result)){Thread.Sleep(450);continue;}
                        var action=Decide(Command(null),thread,run);
                        if(action=="skip")return;
                        if(action=="wait"){Thread.Sleep(1500);continue;}
                        Deliver(token,Inbox.Root,thread,run,delegate{
                            var current=Command(null);
                            // A stop, resolved question or takeover may have
                            // arrived during the two host status checks.
                            return Event(Inbox.Read(token).Result)?current:null;
                        },text=>Command(text));
                        return;
                    }
                }finally{single.ReleaseMutex();}
            }
        }catch{ /* Fail closed. Do not retry an uncertain message delivery. */ }
    }
    internal static int Arm(string token){
        try{
            var r=Inbox.Read(token);
            if(Suppressed(r.Result)||DateTime.UtcNow-r.Created.ToUniversalTime()>TimeSpan.FromMinutes(3))return 3;
            var w=new Wake();
            if(!w.Bind())return 4;
            return w.Start(token)?0:5;
        }catch{return 6;}
    }
    [StructLayout(LayoutKind.Sequential)]
    struct StartupInfo {
        internal int size;
        internal IntPtr reserved,desktop,title;
        internal int x,y,width,height,columns,rows,fill,flags;
        internal short show,reservedSize;
        internal IntPtr data,input,output,error;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct ProcessInfo {
        internal IntPtr process,thread;
        internal int pid,tid;
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern bool CreateProcessW(string path,StringBuilder args,IntPtr processAttributes,IntPtr threadAttributes,
        bool inherit,uint flags,IntPtr environment,string directory,ref StartupInfo startup,out ProcessInfo process);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    int Spawn(string option,string token){
        // A detached watcher must inherit no handles. Framework Process.Start
        // can otherwise keep the caller's output pipes open until timeout.
        var path=System.Reflection.Assembly.GetExecutingAssembly().Location;
        var args=new StringBuilder("\""+path+"\" "+option+" "+token+" "+Convert.ToBase64String(Encoding.UTF8.GetBytes(run)));
        var startup=new StartupInfo{size=Marshal.SizeOf(typeof(StartupInfo))};
        ProcessInfo child;
        const uint noWindow=0x08000000;
        if(!CreateProcessW(path,args,IntPtr.Zero,IntPtr.Zero,false,noWindow,IntPtr.Zero,null,ref startup,out child))return 0;
        CloseHandle(child.thread);CloseHandle(child.process);
        return child.pid;
    }
    internal bool Start(string token){
        try{return Spawn("--wake-t3",token)>0;}catch{return false;}
    }
    // The terminal can see the host thread while a sandboxed stdio server may
    // not. Hand over only a fresh job ID, never a thread ID, text or a CLI path.
    static string Ready(string nonce){return @"Local\SkydiveMCP-Prepare-"+nonce;}
    internal static int Prepare(){
        var w=new Wake();
        if(!w.Bind())return 4;
        var nonce=Guid.NewGuid().ToString("N");
        using(var ready=new EventWaitHandle(false,EventResetMode.AutoReset,Ready(nonce)))
        {
            int pid=w.Spawn("--receive-t3",nonce);
            if(pid==0||!ready.WaitOne(3500))return 5;
            Console.WriteLine(pid+"."+nonce);return 0;
        }
    }
    internal static bool Attach(string ticket,string job){
        try{
            var parts=ticket.Split('.');int pid;
            if(parts.Length!=2||ticket.Length>44||!Assistant.Parent(parts[1],parts[0],out pid))return false;
            using(var pipe=Assistant.Connect("wake-"+parts[1],pid,400)){
                var bytes=Encoding.ASCII.GetBytes(job+"\n");
                pipe.Write(bytes,0,bytes.Length);pipe.Flush();
                var reply=new byte[1];
                var read=pipe.ReadAsync(reply,0,1);
                return read.Wait(3500)&&read.Result==1&&reply[0]==1;
            }
        }catch{return false;}
    }
    internal static int Receive(string nonce,string origin){
        var w=new Wake();Guid n;
        if(!w.Available||!Guid.TryParseExact(nonce,"N",out n))return 4;
        w.run=Encoding.UTF8.GetString(Convert.FromBase64String(origin));
        string token;
        using(var pipe=Assistant.MakePipe("wake-"+nonce)){
            var waiting=pipe.BeginWaitForConnection(null,null);
            using(var ready=EventWaitHandle.OpenExisting(Ready(nonce)))ready.Set();
            if(!waiting.AsyncWaitHandle.WaitOne(60000))return 5;
            pipe.EndWaitForConnection(waiting);
            if(!Assistant.SameClient(pipe))return 6;
            using(var reader=new StreamReader(pipe,Encoding.ASCII,false,128,true)){
                var read=reader.ReadLineAsync();
                if(!read.Wait(1000))return 7;
                token=read.Result;
            }
            Guid id;
            if(!Guid.TryParseExact(token,"N",out id)||id.ToString("N")!=token||Inbox.Exists(token)||
               Decide(w.Command(null),w.thread,w.run)!="wait")return 8;
            pipe.WriteByte(1);pipe.Flush();
        }
        if(token!=Guid.Empty.ToString("N"))w.Watch(token);
        return 0;
    }
    internal static int Run(string token,string origin){
        var w=new Wake();
        if(!w.Available)return 4;
        w.run=Encoding.UTF8.GetString(Convert.FromBase64String(origin));
        w.Watch(token);return 0;
    }
 }
}