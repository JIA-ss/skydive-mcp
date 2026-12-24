using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Collections.Generic;
using System.Linq;
using D=System.Collections.Generic.Dictionary<string,object>;
namespace SkydiveBridge {
 // Bound to one authenticated turn or, with explicit startup opt-in, one stdio
 // connection. The control channel accepts only single-use job names and pings.
 // Each job gets a fresh, separately verified pipe and a fresh target check.
 internal sealed class TaskHelper {
    static readonly object gate=new object();
    static readonly Dictionary<string,TaskHelper> helpers=new Dictionary<string,TaskHelper>();
    readonly TurnScope scope;
    readonly TurnWatch watch;
    internal const int SessionIdleSeconds=300;
    readonly int panelPid;
    long lastUse=Stopwatch.GetTimestamp();
    bool SessionValid(){
       if(current==null&&Stopwatch.GetTimestamp()-Interlocked.Read(ref lastUse)>=SessionIdleSeconds*Stopwatch.Frequency)return false;
       return Native.ActiveDesktop()&&panelPid>0&&Native.IsSkydive(panelPid);
    }
    readonly NamedPipeServerStream control;
    readonly Process child;
    readonly StreamReader read;
    readonly StreamWriter write;
    readonly ManualResetEvent closing=new ManualResetEvent(false);
    readonly object watchLock=new object(),writeLock=new object();
    volatile Job current;
    internal readonly int Pid;
    internal int Uses;
    TaskHelper(TurnScope identity,TurnWatch monitor,NamedPipeServerStream pipe,Process process){
        scope=identity;watch=monitor;control=pipe;child=process;Pid=process.Id;
        if(identity==TurnScope.Connection)panelPid=Native.ProcessId();
        read=new StreamReader(pipe,Encoding.UTF8,false,2048,true);
        write=new StreamWriter(pipe,new UTF8Encoding(false),2048,true){AutoFlush=true};
    }
    bool Healthy(){
       if(closing.WaitOne(0))return false;
       try{lock(watchLock)return !closing.WaitOne(0)&&(scope==TurnScope.Connection?SessionValid():!watch.Ended())&&control.IsConnected&&!child.WaitForExit(0);}
       catch{return false;}
    }
    internal static bool Active(TurnScope id){
       if(id==null)return false;
       TaskHelper h;lock(gate)helpers.TryGetValue(id.Key,out h);
       if(h==null)return false;
       if(h.Healthy())return true;
       h.Close();return false;
    }
    internal static void Advance(TurnScope id){
       if(id==null)return;
       TaskHelper[] stale;
       lock(gate)stale=helpers.Values.Where(v=>v.scope.ThreadId==id.ThreadId&&v.scope.Key!=id.Key).ToArray();
       foreach(var h in stale)h.Close();
    }
    internal static bool End(TurnScope id){
       if(id==null)return true;
       TaskHelper h;lock(gate)helpers.TryGetValue(id.Key,out h);
       return h==null||h.Close();
    }
    internal static void EndAll(){
       TaskHelper[] list;lock(gate)list=helpers.Values.ToArray();
       foreach(var h in list)h.Close();
    }
    internal bool Close(){
       lock(gate){
          if(closing.WaitOne(0))return true;
          closing.Set();helpers.Remove(scope.Key);
          var j=current;if(j!=null)j.Cancelled=true;
       }
       try{control.Dispose();}catch{}
       if(watch!=null)lock(watchLock)try{watch.Dispose();}catch{}
       bool exited=false;
       try{exited=child.WaitForExit(2300);}catch{}
       child.Dispose();
       return exited;
    }
    void Observe(){
       var clock=Stopwatch.StartNew();
       while(!closing.WaitOne(320)){
          if(Server.Closing||!Healthy()){Close();return;}
          // Pings prove the parent is alive but do not renew the session idle timer.
          if(current==null&&clock.ElapsedMilliseconds>=5000){
             try{lock(writeLock){if(current==null&&!closing.WaitOne(0))write.WriteLine("ping");}}
             catch{Close();return;}
             clock.Restart();
          }
       }
    }
    // Only connection mode can reuse without a verifiable turn boundary.
    internal static TaskHelper For(Job job){
       var id=job.Scope;
       bool session=Server.SessionPanel&&id==TurnScope.Connection;
       if(!session&&(!Server.TaskUac||id==null))return null;
       Advance(id);
       TaskHelper old;
       lock(gate)helpers.TryGetValue(id.Key,out old);
       if(old!=null){
          if(old.Healthy())return old;
          old.Close();
          throw new ApplicationException("task_helper_ended");
       }
       var watch=session?null:TurnWatch.Open(id);
       if(!session&&watch==null)return null;
       var nonce=Guid.NewGuid().ToString("N");
       NamedPipeServerStream pipe=null;Process child=null;
       try{
          pipe=Assistant.MakePipe("turn-"+nonce);
          var wait=pipe.BeginWaitForConnection(null,null);
          child=Assistant.Launch("--panel-task",nonce);
          if(!wait.AsyncWaitHandle.WaitOne(6500))throw new ApplicationException("helper_unavailable");
          pipe.EndWaitForConnection(wait);
          if(!Assistant.FromChild(pipe,child.Id))throw new ApplicationException("helper_identity_mismatch");
          if(Server.Closing||job.Cancelled||watch!=null&&watch.Ended())throw new ApplicationException("cancelled_before_send");
          var h=new TaskHelper(id,watch,pipe,child);
          lock(gate){helpers.Add(id.Key,h);}
          pipe=null;child=null;watch=null;
          var observer=new Thread(h.Observe){IsBackground=true,Name="Skydive turn end monitor"};
          observer.Start();return h;
       }finally{
          if(pipe!=null)pipe.Dispose();if(watch!=null)watch.Dispose();if(child!=null)child.Dispose();
       }
    }
    internal void Assign(Job j){
       if(j.Scope==null||j.Scope.Key!=scope.Key||j.Cancelled||!Healthy())throw new ApplicationException("task_not_active");
       lock(writeLock){
          if(j.Cancelled||closing.WaitOne(0))throw new ApplicationException("task_not_active");
          current=j;
          write.WriteLine(j.Token);Uses++;
       }
    }
    internal bool Returned(Job j){
       try{
          var a=read.ReadLineAsync();
          if(!a.Wait(2500)||a.Result!="done "+j.Token)return false;
          Interlocked.Exchange(ref lastUse,Stopwatch.GetTimestamp());
          current=null;
          return Healthy();
       }catch{return false;}
    }
    internal static int Run(string token,string parent){
       int pid;
       if(!Assistant.Parent(token,parent,out pid))return 81;
       using(var channel=Assistant.Connect("turn-"+token,pid))
       using(var origin=Process.GetProcessById(pid))
       using(var reader=new StreamReader(channel,Encoding.UTF8,false,2048,true))
       using(var writer=new StreamWriter(channel,new UTF8Encoding(false),2048,true){AutoFlush=true}){
          Stopwatch idle=Stopwatch.StartNew();
          var used=new HashSet<string>(StringComparer.Ordinal);
          while(!origin.HasExited){
             var next=reader.ReadLineAsync();
             while(!next.Wait(500)){
                if(origin.HasExited||idle.Elapsed.TotalSeconds>20)return 0;
             }
             var name=next.Result;
             if(name==null)return 0;
             if(name=="ping"){idle.Restart();continue;}
             if(!Regex.IsMatch(name,@"\A[a-f0-9]{32}\z")||!used.Add(name))return 83;
             // An active job is bounded even if a UI Automation call stops responding.
             int rc;
             using(var timer=new Timer(delegate(object _) {Environment.Exit(88);},null,164000,Timeout.Infinite)){
                 rc=Assistant.Run(name,parent);
             }
             if(rc!=0||origin.HasExited)return rc;
             writer.WriteLine("done "+name);
             idle.Restart();
          }
       }
       return 0;
    }
 }
}
