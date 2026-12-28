using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Linq;
using D=System.Collections.Generic.Dictionary<string,object>;

namespace SkydiveBridge {
 // Host-only work. No lookup or file options are forwarded to the UAC assistant.
 internal static class QuickRun {
    // A coarse hint only. Windows also counts input injected by applications.
    internal static string InputState(uint? stamp,uint now,bool released){
       if(!stamp.HasValue)return "unavailable";
       if(!released)return "held";
       uint gap=unchecked(now-stamp.Value);
       return gap>Int32.MaxValue?"clock_changed":gap<=1500?"recent":"idle";
    }
    internal static bool InputIdle(uint? stamp,uint now,bool released){
       return InputState(stamp,now,released)=="idle";
    }
    // Shared by the read-only status endpoint and the single-call execution path.
    internal static D Inspect(bool busy,TurnScope scope,string title,out Target target){
       target=null;
#if GOAL_FIXTURE
       if(File.Exists("stall.flag")){
           File.WriteAllText("reading.flag","");
           System.Threading.SpinWait.SpinUntil(()=>!File.Exists("stall.flag"),5000);
           File.WriteAllText("released.flag","");
           return new D{{"ok",true},{"can_request",false},{"busy",busy}};
       }
#endif
       var reply=Runner.Status(busy);
       reply["bridge_version"]=Resident.Version;
       var stamp=Native.InputStamp();
       string input=InputState(stamp,unchecked((uint)Environment.TickCount),Native.NormalKeys());
       reply["input_state"]=input;
       reply["input_idle"]=input=="idle";
       reply["wake_t3_available"]=new Wake().Available;
       reply["wake_ticket_supported"]=true;
       reply["chain_limit"]=4;
       reply["context_supported"]=true;
       reply["annotation_supported"]=true;
       Resident.Describe(reply);
       if(title!=null)target=FindTarget(reply,title);
       reply["task_uac_enabled"]=Server.TaskUac;reply["no_uac"]=Server.NoUac;
       reply["turn_identified"]=scope!=null&&scope!=TurnScope.Connection;
       reply["session_panel_enabled"]=Server.SessionPanel;
       if(Server.SessionPanel)reply["panel_idle_sec"]=TaskHelper.SessionIdleSeconds;
       reply["task_helper_active"]=TaskHelper.Active(scope);
       reply["task_monitor_available"]=false;
       if(scope!=null&&scope!=TurnScope.Connection)try{reply["task_monitor_available"]=scope.PathForThread()!=null;}catch{}
       if(true.Equals(reply["task_helper_active"])&&Json.Str(reply,"state")=="uac_on_demand")reply["state"]=Server.SessionPanel?"panel_session_active":"uac_task_active";
       return reply;
    }

    internal static Target Resolve(Job job,Requested request,bool allowUac){
       var timer=System.Diagnostics.Stopwatch.StartNew();
       try{
          Target target;
          // The caller already holds the single-desktop lock. Its own job
          // must not be treated as a competing request.
          var status=Inspect(false,job.Scope,request.Title,out target);
          job.PreflightState=Json.Str(status,"state");
          job.TargetState=Json.Str(status,"target_state");
          if(target==null)throw new ApplicationException(job.TargetState);
          job.MatchedPid=target.Pid;
          if(!true.Equals(status["can_request"]))throw new ApplicationException(job.PreflightState);
          if(!allowUac&&(job.PreflightState=="uac_on_demand"||job.PreflightState=="uac_task_active"||job.PreflightState=="panel_session_active"))
             throw new ApplicationException("integrity_mismatch");
          if(job.Cancelled)throw new ApplicationException("cancelled_before_send");
          request.Pid=target.Pid;
          target.Expected=request.Expected;
          target.CheckUniqueTitle=true;
          return target;
       }finally{job.PreflightMs=timer.ElapsedMilliseconds;}
    }

    internal static Target FindTarget(D status,string title){
       try{
          Requested.ValidateTitle(title);
          var matches=Target.TitleMatches(title);
          if(matches.Length!=1||Native.IsIconic(matches[0]))throw new ApplicationException("target_not_unique_or_hidden");
          var target=new Target(new Requested{Title=title,Pid=Native.Pid(matches[0])});
          if(target.Handle!=matches[0]||!target.Valid())throw new ApplicationException("target_changed");
          status["target_state"]="matched";
          status["target_pid"]=target.Pid;
          status["target_foreground"]=Native.GetForegroundWindow()==target.Handle;
          return target;
       }catch(ApplicationException e){
          status["target_state"]=e.Message;
       }catch{status["target_state"]="target_unavailable";}
       status["can_request"]=false;
       status["ready"]=false;
       return null;
    }

    internal static void Complete(Job job,D result,bool finish,bool save){
       // Preserve the application outcome even if cleanup or saving fails.
       if(finish&&true.Equals(Json.Get(result,"verified"))&&true.Equals(Json.Get(result,"ok"))){
           bool closed=false;
           try{
              closed=TaskHelper.End(job.Scope);
              if(false.Equals(Json.Get(result,"helper_exited"))&&!true.Equals(Json.Get(result,"task_helper_active")))closed=false;
           }catch{closed=false;}
           result["task_helper_active"]=false;
           result["helper_exited"]=closed;
           result["task_end"]=closed?"completed":"helper_exit_unconfirmed";
       }
       if(job.PreflightMs>=0){
          result["preflight_ms"]=job.PreflightMs;
          result["preflight_state"]=job.PreflightState;
          result["target_state"]=job.TargetState;
          if(job.MatchedPid>0)result["target_pid"]=job.MatchedPid;
       }
       if(finish||save||job.PreflightMs>=0)result["wall_ms"]=job.Age.ElapsedMilliseconds;
       if(!save)return;
       try{
           string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
           if(String.IsNullOrEmpty(local)||!Path.IsPathRooted(local))throw new IOException();
           Save(result,Path.Combine(local,"SkydiveWindowsMCP","receipts"),job.Token);
       }catch{
           result.Remove("receipt_path");
           result["receipt_saved"]=false;
       }
    }

    // No path, filename, form data, instructions, screenshot or title from the caller.
    // Publish an exact copy of the normalized tool result only when explicitly requested.
    internal static void Save(D result,string folder,string id){
       Guid token;
       if(!Guid.TryParseExact(id,"N",out token))throw new ArgumentException("invalid id");
       string filename=token.ToString("N");
       Directory.CreateDirectory(folder);
       string dest=Path.Combine(folder,filename+".json");
       string pending=Path.Combine(folder,filename+".tmp");
       bool created=false;
       try{
          using(var file=new FileStream(pending,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
             created=true;
             result["receipt_path"]=dest;
             result["receipt_saved"]=true;
             byte[] body=new UTF8Encoding(false).GetBytes(Json.Make(result));
             file.Write(body,0,body.Length);
             file.Flush(true);
          }
          File.Move(pending,dest);
          created=false;
       }finally{
          if(created)try{File.Delete(pending);}catch{}
       }
    }
 }
}
