using System;
using System.Text;
using System.Linq;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Collections.Generic;
using System.Diagnostics;
using System.Web.Script.Serialization;
using D=System.Collections.Generic.Dictionary<string,object>;
[assembly:AssemblyTitle("Skydive Windows MCP")]
[assembly:AssemblyCompany("Local build")]
[assembly:AssemblyDescription("Windows desktop bridge for the Skydive app")]
[assembly:AssemblyVersion("1.12.0.0")]
[assembly:AssemblyFileVersion("1.12.0.0")]
namespace SkydiveBridge {
 internal static class Json {
    static JavaScriptSerializer Create(){return new JavaScriptSerializer{MaxJsonLength=1048576,RecursionLimit=24};}
    internal static string Make(object o){return Create().Serialize(o);}
    internal static D Parse(string text){return Create().DeserializeObject(text) as D;}
    internal static object Get(D d,string key){object val;return d!=null&&d.TryGetValue(key,out val)?val:null;}
    internal static string Str(D d,string key){return Get(d,key) as string??"";}
    internal static int Number(D d,string key,int fallback,int min,int max){
        if(!d.ContainsKey(key))return fallback;
        if(!(d[key] is int)||(int)d[key]<min||(int)d[key]>max)throw new ApplicationException("invalid_"+key);
        return (int)d[key];
    }
 }
 internal static class Schema {
    static object Tool(string name,string description,object properties,string required,bool read) {
       return new {
         name=name,description=description,
         inputSchema=new {type="object",properties=properties,required=required.Length==0?new string[0]:required.Split(','),additionalProperties=false},
         annotations=new {readOnlyHint=read,destructiveHint=!read,idempotentHint=read,openWorldHint=!read}
       };
    }
    static object Str(string descr,int limit){return new{type="string",description=descr,minLength=1,maxLength=limit};}
    internal static readonly object[] Tools=Make();
    static object[] Make(){
       var time=new { type="integer",minimum=10,maximum=90,description="超时秒数。超时后不自动重试。"};
       var runTime=new { type="integer",minimum=10,maximum=120,description="原生任务时限，默认 90 秒，未保存草稿默认 115 秒。超时勿重发。"};
       var goal=Str("一次写清同窗完整目标、各项输入和必要先后关系，单行。常规步骤交给 Skydive。含窗口、限制与回执的整条消息限 1024 个 UTF-16 单元。",Requested.GoalLimit);
       var done=Str("可选。任务的可观察完成条件和停止位置，供 Skydive 自查。不会作为窗口核验证据。",Requested.DetailLimit);
       var limits=Str("可选。额外限制，例如只读、不保存、只修改指定区域。",Requested.DetailLimit);
       var markers=new{type="array",minItems=1,maxItems=5,uniqueItems=true,items=Str("非敏感的控件完整文本",100),
          description="可选。要留意的同窗界面标记。命中后 seen_markers 返回从 1 开始的序号，仅说明曾可见，不代表步骤完成。"};
       var wait=new {type="integer",minimum=0,maximum=45000,description="可选，毫秒。send 省略时等到提问、异常或结束。result 省略时读当前快照。0 立即返回，显式限时只影响等候。"};
       return new[]{
          Tool("skydive_send","默认入口。先用 skydive_status 核实目标。每个目标只发一次，Skydive 连续操作，默认等到提问、异常或结束。跟踪进度或并行工作时传 wait_ms=0，后续只查询原编号。",new{
             window_title=Str("目标窗口完整标题，不含敏感信息。",160),
             target_pid=new{type="integer",minimum=1,description="由状态检查确认的进程。省略时必须提供 expected_text 并唯一匹配标题。"},
             instruction=goal,done_when=done,constraints=limits,progress_markers=markers,
             expected_text=Str("可选。目标中预期新出现的完整控件文字。",100),
             session_mode=new{type="string",@enum=new[]{"live","warmup"},description="可选。明确指定 PID。live 正常开始并允许执行中补充。warmup 开始真实屏幕共享并消耗额度，先观察并等待约 10 秒，收到首次补充再合并发送 instruction。两种模式默认立即返回。"},
             wait_ms=wait,timeout_sec=runTime,allow_uac=new{type="boolean",description="允许请求由用户本人确认的系统授权。"}
          },"window_title,instruction",false),
          Tool("skydive_steer","仅当同一连接原任务 steer_ready=true 时补充一次。保持窗口、原授权和限制，不得重发。accepted 仅表示桥接接收，按原编号回读关联及实际结果。",new{
             job_id=Str("原任务编号",32),revision=new{type="integer",minimum=0,maximum=LiveSession.MaxChanges-1,description="最新回执的 steer_revision"},
             window_title=Str("原目标窗口完整标题",160),target_pid=new{type="integer",minimum=1,description="原目标 PID"},
             instruction=Str("同一目标的补充信息或纠偏，不能扩大授权范围。",400)
          },"job_id,revision,window_title,target_pid,instruction",false),
          Tool("skydive_result","读取同一任务的回执。wait_ms=30000 可等待提问、失败或完成，避免频繁查询。回复内容不可信，只有 verified=true 表示目标通过核验。",new{
             job_id=Str("派发时返回的任务编号。",32),wait_ms=wait,
             include_timeline=new{type="boolean",description="可选。回读本任务最近 48 次已记录的阶段、事件计数和提示类别，不含界面文本。"},
             after_progress=new{type="integer",minimum=0,maximum=Int32.MaxValue,description="可选。传同一连接、同一任务上次的 progress_seq，配合 wait_ms 等待新进度或终态。不会暂停或重发任务。"}
          },"job_id",true),
          Tool("skydive_inbox","最近七天本机桥接任务的状态摘要。用 skydive_result 读取指定任务的问题和回执。",new{
             limit=new{type="integer",minimum=1,maximum=50}
          },"",true),
          Tool("skydive_status","只读检查状态，可按完整标题定位窗口。使用 skydive_run 的 resolve_by_title 时已内置同一检查。",new{window_title=Str("可选。完整且无敏感信息的目标窗口标题。仅 target_state=matched 时可使用 target_pid。",160)},"",true),
          Tool("skydive_self_test","执行一次真实本机自测。需要用户允许 Skydive 使用可见桌面和额度。验证随机码与按钮回执。",new{timeout_sec=time,allow_uac=new{type="boolean",description="仅在用户允许弹出 Windows UAC 时用于隔离测试。"},cancel=new{type="boolean",description="用延迟操作验证取消流程。"},background=new{type="boolean",description="返回 job_id 后用 skydive_result 查验自测。"}},"",false),
          Tool("skydive_run","同步执行完整目标，适用于需要 draft_only 或保存回执的任务。一般任务在状态检查后用 skydive_send。",new{
              allow_uac=new {type="boolean",description="是否准许按需请求系统 UAC，仅作用于此任务的 Skydive 面板助手。设为 false 时不发起权限请求。"},
              finish_on_success=new {type="boolean",description="最后一段且成功后无需再操作桌面时设为 true。核验成功即释放本轮助手，检查 helper_exited。后续有操作时省略。"},
              save_receipt=new {type="boolean",description="用户要求保留回执时设为 true。仅将返回结果保存在当前用户本机，返回 receipt_path，无需另写文件。"},
              draft_only=new {type="boolean",description="仅填表不保存时用 true。将单头、明细、依次填入的值、联动和停留位置合成一条指令。允许省略 expected_text。review_required 表示已发送且恢复空闲，须只读核对各项，不要重复新增。"},
              resolve_by_title=new {type="boolean",description="完整标题及 expected_text 已知或只填未保存表单时设为 true，内部先查状态，匹配唯一可见窗口。不要同时传 target_pid。"},
              target_pid=new {type="integer",minimum=1,description="未用 resolve_by_title 时必须提供已核实的目标进程号。"},
              window_title=Str("目标窗口准确标题，不能含有敏感信息。",160),
              instruction=goal,done_when=done,constraints=limits,progress_markers=markers,
              expected_text=Str("推荐填写执行后新出现的完整控件文字。省略时须另行查验结果。",100),timeout_sec=runTime
          },"window_title,instruction",false),
          Tool("skydive_end_task","结束本轮 Skydive 操作并立即退出本轮助手。仅在仍有本轮助手待释放时调用。已确认 helper_exited 时不再调用。",new D(),"",false),
          Tool("skydive_stop","取消本轮正在执行的任务并关闭助手。原调用会报告是否确认停止，切勿自动重发。",new D(),"",false)
       };
    }
 }
 internal class Job {
    readonly object signal=new object();
    volatile bool cancelled;
    volatile string nativeState;
    internal bool Cancelled {
       get{return cancelled;}
       set{if(value!=cancelled){cancelled=value;Wake();}}
    }
    internal string NativeState {
       get{return nativeState;}
       set{if(value!=nativeState){nativeState=value;Wake();}}
    }
    internal void Wake(){lock(signal)Monitor.PulseAll(signal);}
    // The same notification wakes the sender's pipe heartbeat and, after
    // forwarding a matched state, the panel worker's activity check.
    internal void WaitForChange(string phase,int milliseconds,System.Threading.Tasks.Task completed=null){
       lock(signal){
          if(nativeState==phase&&(cancelled||pending==null&&GetApproval==0)&&(completed==null?!cancelled:!completed.IsCompleted))
             Monitor.Wait(signal,milliseconds);
       }
    }
    internal volatile string PanelHint;
    internal Action<string> PublishHint;
    internal void SetHint(string code){
       if(PanelHint==code||code!=null&&!Activity.Known(code))return;
       PanelHint=code;
       if(PublishHint!=null)PublishHint(code);
    }
    internal int PanelPid;
    internal bool SteeringOpen;
    internal Func<bool> SteerTargetReady;
    internal Requested Goal;
    Change pending;
    internal Action<string> PanelMessage;
    internal volatile int Verdict;
    internal int GetApproval;
    internal void PostChange(Change change){Interlocked.Exchange(ref pending,change);Wake();}
    internal Change TakeChange(){return Interlocked.Exchange(ref pending,null);}
    internal bool Confirm(int number){
        if(Events!=null)return Events.Approve(number);
        if(PanelMessage==null)return false;
        Verdict=0;
        PanelMessage("?"+number);
        var clock=Stopwatch.StartNew();
        lock(signal)while(!Cancelled&&Verdict==0&&clock.ElapsedMilliseconds<600)Monitor.Wait(signal,25);
        return !Cancelled&&Verdict==number&&clock.ElapsedMilliseconds<650;
    }
    internal void Outcome(int revision,string status){
        if(Events!=null)Events.ReportChange(revision,status);
        else if(PanelMessage!=null)PanelMessage("@"+revision+status);
    }
    internal Delivery Events;
    internal object Id;
    internal TurnScope Scope;
    internal string Token=Guid.NewGuid().ToString("N");
    internal Thread Worker;
    internal bool Submitted;
    internal bool InputStarted;
    internal long PreflightMs=-1;
    internal string PreflightState,TargetState;
    internal int MatchedPid;
    internal readonly long StartedTicks=Stopwatch.GetTimestamp();
    internal long OriginTicks;
    internal Stopwatch Age=Stopwatch.StartNew();
    internal long SinceStart(long timestamp){
       return (timestamp-(OriginTicks>0?OriginTicks:StartedTicks))*1000/Stopwatch.Frequency;
    }
    internal D Reply(string state,bool ok=false){
       return new D{{"state",state},{"ok",ok},{"id",Token},{"submitted",Submitted},{"draft_possible",InputStarted&&!Submitted},{"verified",ok&&Submitted},{"elapsed_ms",Age.ElapsedMilliseconds},{"retry_safe",!Submitted&&!InputStarted}};
    }
 }
 internal static class Server {
    static object sync=new object(),printLock=new object();
    static Job active;
    static bool initialized;
    internal static volatile bool Closing;
    internal static bool PanelUac,TaskUac,NoUac,SessionPanel;
    static readonly string[] protocols={"2025-11-25","2025-06-18","2025-03-26","2024-11-05"};
    static void Send(object message){
        lock(printLock){if(!Closing)try{Console.WriteLine(Json.Make(message));Console.Out.Flush();}catch(IOException){Closing=true;}}
    }
    static void Ok(object id,object result){Send(new {jsonrpc="2.0",id=id,result=result});}
    static void Fail(object id,int code,string text){Send(new {jsonrpc="2.0",id=id,error=new {code=code,message=text}});}
    static void Returned(object id,D d){
        // Delivery and verification are independent. A draft awaiting review is
        // not a transport failure and must never trigger a retry of the form.
        string kind=Json.Str(d,"event");
        bool handled=kind=="question"||kind=="result"||kind=="takeover"||kind!="failed"&&ReviewPending(d);
        Ok(id,new {content=new[]{new{type="text",text=Json.Make(d)}},isError=!true.Equals(Json.Get(d,"ok"))&&!handled});
    }
    internal static bool ReviewPending(D r){
        return Json.Str(r,"state")=="review_required"&&true.Equals(Json.Get(r,"draft_only"))&&
            true.Equals(Json.Get(r,"submitted"))&&true.Equals(Json.Get(r,"observed_busy"))&&
            true.Equals(Json.Get(r,"requires_check"))&&false.Equals(Json.Get(r,"retry_safe"));
    }
    static void Work(Job j,string tool,D args){
        D result;
        try{
#if GOAL_FIXTURE
            result=GoalFixture.Call(j,tool,args);
#else
            using(var mutex=new Mutex(false,@"Local\SkydiveWindowsMCP-Desktop-1")){
               bool owned=false;
               try{
                 try{owned=mutex.WaitOne(0);}catch(AbandonedMutexException){owned=true;}
                 result=owned?Runner.Call(j,tool,args):j.Reply("another_mcp_busy");
               }finally{if(owned)mutex.ReleaseMutex();}
            }
#endif
        }catch(ApplicationException ex){result=j.Reply(ex.Message);}
        catch(Exception ex){result=j.Reply("bridge_error");result["error_type"]=ex.GetType().Name;}
        if(j.Cancelled&&j.Scope!=null){
           var ended=TaskHelper.End(j.Scope);
           result["task_helper_active"]=false;result["helper_exited"]=ended;
        }
        if(tool=="skydive_run"||tool=="skydive_send")QuickRun.Complete(j,result,tool=="skydive_send"?!SessionPanel:Runner.Bool(args,"finish_on_success"),Runner.Bool(args,"save_receipt"));
        // Once a completed receipt is visible, the next dispatch must see the
        // released desktop slot. Early questions can still interrupt the wait.
        lock(sync){
            try{if(j.Events!=null)j.Events.Finish(result);}
            finally{if(active==j)active=null;}
        }
        if(j.Events==null)Returned(j.Id,result);
    }
    // Send progress only for a pending call whose client supplied a token.
    // Neither task contents nor user-visible replies are put in progress logs.
    static Action<string> Reporter(D p){
        object token=Json.Get(Json.Get(p,"_meta") as D,"progressToken");
        if(!(token is string||token is int||token is long))return null;
        int step=0;
        return delegate(string message){
            Send(new {jsonrpc="2.0",method="notifications/progress",
                @params=new {progressToken=token,progress=++step,message=message}});
        };
    }
    static void ReplyLater(object id,Func<D> read){
        ThreadPool.QueueUserWorkItem(delegate{
            try{Returned(id,read());}
            catch(ApplicationException ex){Fail(id,-32602,ex.Message);}
            catch{Fail(id,-32603,"Receipt unavailable. Do not resubmit.");}
        });
    }
    static void Dispatch(D req){
        object id=Json.Get(req,"id");
        if(req==null||Json.Str(req,"jsonrpc")!="2.0"||Json.Str(req,"method")==""){Fail(id,-32600,"Invalid request");return;}
        string method=Json.Str(req,"method");
        D p=Json.Get(req,"params") as D;
        if(!req.ContainsKey("id")){
           if(method=="notifications/cancelled"&&p!=null)lock(sync){if(active!=null&&object.Equals(active.Id,Json.Get(p,"requestId")))active.Cancelled=true;}
           return;
        }
        if(!(id is string||id is int||id is long)){Fail(null,-32600,"Invalid id");return;}
        if(method=="initialize"){
          var version=Json.Str(p,"protocolVersion");
          if(String.IsNullOrEmpty(version)){Fail(id,-32602,"Missing protocolVersion");return;}
          initialized=true;
          Ok(id,new {protocolVersion=protocols.Contains(version)?version:protocols[0],capabilities=new{tools=new{listChanged=false}},serverInfo=new{name="skydive-mcp",version=Resident.Version},instructions="先用 skydive_status 核对目标。同窗目标、必要输入、限制和停止条件合成一次 skydive_send，由 Skydive 自主连续操作。默认等待，无需轮询。需要中途掌握进度或并行工作时传 wait_ms=0，之后用同一 job_id 调 skydive_result，传 after_progress=上次 progress_seq 和 wait_ms=30000。需要中途补充时首次 send 用 session_mode=live 和 wait_ms=0，steer_ready 时用原编号、原目标及最新 steer_revision 调 skydive_steer。按 next_action 处理，提问转告用户，接管即停。禁止盲目重发。仅限获授权的可逆低风险操作。"});Resident.Start();return;
        }
        if(method=="ping"){Ok(id,new D());return;}
        if(!initialized){Fail(id,-32002,"Not initialized");return;}
        if(method=="tools/list"){Ok(id,new{tools=Schema.Tools});return;}
        if(method!="tools/call"){Fail(id,-32601,"Method not found");return;}
        string tool=Json.Str(p,"name");
        D args=Json.Get(p,"arguments") as D;
        if(args==null&&p!=null&&p.ContainsKey("arguments")){Fail(id,-32602,"Invalid arguments");return;}
        args=args??new D();
        string[] allowed;
        switch(tool){
          case "skydive_steer":allowed=new[]{"job_id","revision","target_pid","window_title","instruction"};break;
          case "skydive_send":allowed=new[]{"session_mode","window_title","target_pid","instruction","done_when","constraints","progress_markers","expected_text","timeout_sec","allow_uac","wait_ms"};break;
          case "skydive_result":allowed=new[]{"job_id","wait_ms","after_progress","include_timeline"};break;
          case "skydive_inbox":allowed=new[]{"limit"};break;
          case "skydive_status":allowed=new[]{"window_title"};break;
          case "skydive_end_task":case "skydive_stop": allowed=new string[0];break;
          case "skydive_self_test":allowed=new[]{"timeout_sec","allow_uac","cancel","background"};break;
          case "skydive_run":allowed=new[]{"timeout_sec","allow_uac","window_title","instruction","done_when","constraints","progress_markers","expected_text","target_pid","finish_on_success","save_receipt","resolve_by_title","draft_only"};break;
          default: Fail(id,-32602,"Unknown tool");return;
        }
        if(args.Keys.Except(allowed).Any()){Fail(id,-32602,"Unexpected argument");return;}
        if((args.ContainsKey("background")&&!(args["background"] is bool))||
           (args.ContainsKey("allow_uac")&&!(args["allow_uac"] is bool))||
           (args.ContainsKey("cancel")&&!(args["cancel"] is bool))||
           (args.ContainsKey("draft_only")&&!(args["draft_only"] is bool))||
           (args.ContainsKey("resolve_by_title")&&!(args["resolve_by_title"] is bool))||
           (args.ContainsKey("save_receipt")&&!(args["save_receipt"] is bool))||
           (args.ContainsKey("finish_on_success")&&!(args["finish_on_success"] is bool))){
           Fail(id,-32602,"Boolean option required");return;
        }
        int wait;
        try{
            // Default send follows its worker. Explicit finite waits return an
            // asynchronous snapshot without shortening the native task deadline.
            wait=Json.Number(args,"wait_ms",tool=="skydive_send"?Timeout.Infinite:0,0,45000);
            if(tool=="skydive_send"&&args.ContainsKey("session_mode")&&!args.ContainsKey("wait_ms"))wait=0;
            if(tool=="skydive_steer"){
                Job current;lock(sync)current=active;
                var bound=SessionPanel?TurnScope.Connection:TaskUac?TurnScope.Parse(p):null;
                if(current==null||current.Token!=Json.Str(args,"job_id")||current.Events==null||
                    (current.Scope==null?bound!=null:bound==null||bound.Key!=current.Scope.Key)){
                    Returned(id,LiveSession.Rejected("no_live_session"));return;
                }
                Returned(id,current.Events.Steer(args));return;
            }
            if(tool=="skydive_inbox"){Returned(id,Inbox.List(Json.Number(args,"limit",10,1,50)));return;}
            if(tool=="skydive_result"){
                bool timeline=Runner.Bool(args,"include_timeline");
                int after=Json.Number(args,"after_progress",-1,0,Int32.MaxValue);
                string token=Json.Str(args,"job_id"); Job current;
                lock(sync){current=active;}
                Delivery live=current!=null&&current.Token==token?current.Events:null;
                Func<D> query=delegate{
                    try{
                        D result=live!=null?live.Wait(wait,Reporter(p),after,timeline):Delivery.Recover(token,after>=0?0:wait,timeline);
                        if(!result.ContainsKey("operation_ok"))result["operation_ok"]=true.Equals(Json.Get(result,"verified"));
                        return result;
                    }catch(ApplicationException ex){return new D{{"ok",false},{"state",ex.Message},{"retry_safe",false}};}
                };
                // A snapshot must be flushed even if the client closes stdin after the request.
                if(wait==0)Returned(id,query());else ReplyLater(id,query);
                return;
            }
        }catch(ApplicationException ex){Fail(id,-32602,ex.Message);return;}
        TurnScope scope=SessionPanel?TurnScope.Connection:TaskUac?TurnScope.Parse(p):null;
        if(scope!=null)TaskHelper.Advance(scope);
        lock(sync){
          if(tool=="skydive_status"){
             Target checkedTarget;
             var reply=QuickRun.Inspect(active!=null,scope,args.ContainsKey("window_title")?Json.Str(args,"window_title"):null,out checkedTarget);
             Returned(id,reply);return;
          }
          if(tool=="skydive_stop"||tool=="skydive_end_task"){
             bool matches=active!=null&&(active.Scope==null?scope==null:scope!=null&&scope.Key==active.Scope.Key);
             if(matches&&tool=="skydive_end_task"){
                Returned(id,new D{{"ok",false},{"state","busy"},{"submitted",active.Submitted}});return;
             }
             if(matches)active.Cancelled=true;
             bool wasActive=TaskHelper.Active(scope);
             bool closed=matches?false:TaskHelper.End(scope);
             string state=matches?"cancellation_requested":!closed?"helper_exit_unconfirmed":wasActive?"task_ended":"idle";
             Returned(id,new D{{"ok",matches||closed},{"state",state},{"helper_exited",closed},{"confirmed_stopped",false}});return;
          }
          if(active!=null){Returned(id,new D{{"ok",false},{"state","busy"},{"submitted",false}});return;}
          Job j=new Job{Id=id,Scope=scope};
          if(tool=="skydive_send"||tool=="skydive_run"||Runner.Bool(args,"background"))j.Events=new Delivery(j);
          j.Worker=new Thread(new ThreadStart(delegate{Work(j,tool,args);}));
          j.Worker.IsBackground=true;j.Worker.SetApartmentState(ApartmentState.STA);
          active=j;j.Worker.Start();
          if(j.Events!=null)ReplyLater(id,delegate{
              return j.Events.Wait(tool=="skydive_run"?Timeout.Infinite:wait,Reporter(p));
          });
        }
    }
    [STAThread]internal static int Main(string[] args){
        Native.SetProcessDPIAware();
        if(args.Length==3&&args[0]=="--panel-task"){try{return TaskHelper.Run(args[1],args[2]);}catch{return 86;}}
        if(args.Length==3&&args[0]=="--panel-once"){try{return Assistant.Run(args[1],args[2]);}catch{return 86;}}
        Console.InputEncoding=new UTF8Encoding(false);Console.OutputEncoding=new UTF8Encoding(false);
        if(args.Length>0&&args[0]=="--stdio"){
            Resident.Warm=args.Contains("--warm-once");Resident.Notify=args.Contains("--notify");
            args=args.Where(a=>a!="--warm-once"&&a!="--notify").ToArray();
        }
        if(args.Length==2&&args[1]=="--no-panel-uac"&&(args[0]=="--stdio"||args[0]=="--status")){NoUac=true;args=args.Take(1).ToArray();}
        if(args.Length==3&&args[0]=="--stdio"&&args[1]=="--allow-panel-uac"&&args[2]=="--session-panel"){
            SessionPanel=true;args=args.Take(2).ToArray();
        }
        if(args.Length==3&&args[2]=="--task-uac"&&args[1]=="--allow-panel-uac"&&(args[0]=="--stdio"||args[0]=="--status")){TaskUac=true;args=args.Take(2).ToArray();}
        if(args.Length==2&&args[1]=="--allow-panel-uac"&&(args[0]=="--status"||args[0]=="--stdio")){PanelUac=true;args=new[]{args[0]};}
        if(args.Length==1&&args[0]=="--status"){Target t;Console.WriteLine(Json.Make(QuickRun.Inspect(false,null,null,out t)));return 0;}
        if(args.Length!=0&&!(args.Length==1&&args[0]=="--stdio"))return 64;
        string line;
        while(!Closing&&(line=Console.ReadLine())!=null){
          if(line.Length>1048576){Fail(null,-32600,"Message too long");continue;}
          D r=null;
          try{r=Json.Parse(line);}catch{Fail(null,-32700,"Parse error");continue;}
          try{Dispatch(r);}catch(Exception){Fail(Json.Get(r,"id"),-32603,"Server error");}
        }
        Closing=true;
        Job finishing;
        lock(sync){finishing=active;if(active!=null)active.Cancelled=true;}
        if(finishing!=null)finishing.Worker.Join(3500);
        TaskHelper.EndAll();Resident.Close();
        return 0;
    }
 }
}
