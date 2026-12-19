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
[assembly:AssemblyVersion("1.4.0.0")]
[assembly:AssemblyFileVersion("1.4.0.0")]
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
       var runTime=new { type="integer",minimum=10,maximum=120,description="普通操作 10–90 秒。draft_only 填表默认 115 秒，最多 120 秒。超时先查现状，不重发。"};
       return new[]{
          Tool("skydive_status","只读检查状态，可按完整标题定位窗口。使用 skydive_run 的 resolve_by_title 时已内置同一检查。",new{window_title=Str("可选。完整且无敏感信息的目标窗口标题。仅 target_state=matched 时可使用 target_pid。",160)},"",true),
          Tool("skydive_self_test","执行一次真实本机自测。需要用户允许 Skydive 使用可见桌面和额度。验证随机码与按钮回执。",new{timeout_sec=time,allow_uac=new{type="boolean",description="仅在用户允许弹出 Windows UAC 时用于隔离测试。"},cancel=new{type="boolean",description="用延迟操作验证取消流程。"}},"",false),
          Tool("skydive_run","已授权的低风险 Windows 操作。有准确标题及最终新文本时优先 resolve_by_title=true，内置状态和目标检查，连续动作一次完成。",new{
              allow_uac=new {type="boolean",description="是否准许按需请求系统 UAC，仅作用于此任务的 Skydive 面板助手。设为 false 时不发起权限请求。"},
              finish_on_success=new {type="boolean",description="最后一段且成功后无需再操作桌面时设为 true。核验成功即释放本轮助手，检查 helper_exited。后续有操作时省略。"},
              save_receipt=new {type="boolean",description="用户要求保留回执时设为 true。仅将返回结果保存在当前用户本机，返回 receipt_path，无需另写文件。"},
              draft_only=new {type="boolean",description="仅填表不保存时用 true。将单头、明细、依次填入的值、联动和停留位置合成一条指令。允许省略 expected_text。review_required 表示已发送且恢复空闲，须只读核对各项，不要重复新增。"},
              resolve_by_title=new {type="boolean",description="完整标题及 expected_text 已知或只填未保存表单时设为 true，内部先查状态，匹配唯一可见窗口。不要同时传 target_pid。"},
              target_pid=new {type="integer",minimum=1,description="未用 resolve_by_title 时必须提供已核实的目标进程号。"},
              window_title=Str("目标窗口准确标题，不能含有敏感信息。",160),
              instruction=Str("只描述当前窗口中的操作，不包含密钥、密码、患者数据或外发操作。",400),
              expected_text=Str("推荐填写执行后新出现的完整控件文字。省略时须另行查验结果。",100),timeout_sec=runTime
          },"window_title,instruction",false),
          Tool("skydive_end_task","结束本轮 Skydive 操作并立即退出本轮助手。仅在仍有本轮助手待释放时调用。已确认 helper_exited 时不再调用。",new D(),"",false),
          Tool("skydive_stop","取消本轮正在执行的任务并关闭助手。原调用会报告是否确认停止，切勿自动重发。",new D(),"",false)
       };
    }
 }
 internal class Job {
    internal volatile bool Cancelled;
    internal object Id;
    internal TurnScope Scope;
    internal string Token=Guid.NewGuid().ToString("N");
    internal Thread Worker;
    internal bool Submitted;
    internal bool InputStarted;
    internal long PreflightMs=-1;
    internal string PreflightState,TargetState;
    internal int MatchedPid;
    internal Stopwatch Age=Stopwatch.StartNew();
    internal D Reply(string state,bool ok=false){
       return new D{{"state",state},{"ok",ok},{"id",Token},{"submitted",Submitted},{"draft_possible",InputStarted&&!Submitted},{"verified",ok&&Submitted},{"elapsed_ms",Age.ElapsedMilliseconds},{"retry_safe",!Submitted&&!InputStarted}};
    }
 }
 internal static class Server {
    static object sync=new object(),printLock=new object();
    static Job active;
    static bool initialized;
    internal static volatile bool Closing;
    internal static bool PanelUac,TaskUac,NoUac;
    static readonly string[] protocols={"2025-11-25","2025-06-18","2025-03-26","2024-11-05"};
    static void Send(object message){
        lock(printLock){if(!Closing)try{Console.WriteLine(Json.Make(message));Console.Out.Flush();}catch(IOException){Closing=true;}}
    }
    static void Ok(object id,object result){Send(new {jsonrpc="2.0",id=id,result=result});}
    static void Fail(object id,int code,string text){Send(new {jsonrpc="2.0",id=id,error=new {code=code,message=text}});}
    static void Returned(object id,D d){
        // Delivery and verification are independent. A draft awaiting review is
        // not a transport failure and must never trigger a retry of the form.
        Ok(id,new {content=new[]{new{type="text",text=Json.Make(d)}},isError=!true.Equals(Json.Get(d,"ok"))&&!ReviewPending(d)});
    }
    internal static bool ReviewPending(D r){
        return Json.Str(r,"state")=="review_required"&&true.Equals(Json.Get(r,"draft_only"))&&
            true.Equals(Json.Get(r,"submitted"))&&true.Equals(Json.Get(r,"observed_busy"))&&
            true.Equals(Json.Get(r,"requires_check"))&&false.Equals(Json.Get(r,"retry_safe"));
    }
    static void Work(Job j,string tool,D args){
        D result;
        try{
            using(var mutex=new Mutex(false,@"Local\SkydiveWindowsMCP-Desktop-1")){
               bool owned=false;
               try{
                 try{owned=mutex.WaitOne(0);}catch(AbandonedMutexException){owned=true;}
                 result=owned?Runner.Call(j,tool,args):j.Reply("another_mcp_busy");
               }finally{if(owned)mutex.ReleaseMutex();}
            }
        }catch(ApplicationException ex){result=j.Reply(ex.Message);}
        catch(Exception ex){result=j.Reply("bridge_error");result["error_type"]=ex.GetType().Name;}
        if(j.Cancelled&&j.Scope!=null){
           var ended=TaskHelper.End(j.Scope);
           result["task_helper_active"]=false;result["helper_exited"]=ended;
        }
        if(tool=="skydive_run")QuickRun.Complete(j,result,Runner.Bool(args,"finish_on_success"),Runner.Bool(args,"save_receipt"));
        lock(sync){if(active==j)active=null;}
        Returned(j.Id,result);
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
          Ok(id,new {protocolVersion=protocols.Contains(version)?version:protocols[0],capabilities=new{tools=new{listChanged=false}},serverInfo=new{name="skydive-windows",version="1.4.0"},instructions="当确需操作 Windows 桌面程序时优先选用 skydive_run。核实授权后完整标题及最终文本明确时，直接 skydive_run(resolve_by_title=true)，内部先查状态并校验目标。一次填表不保存时传 draft_only=true、resolve_by_title=true、完整标题和全部单行步骤，可省略 expected_text。review_required 时只读核对结果，勿再新增。其他情况先单独调用 skydive_status。uac_on_demand 表示可按需调用。同一任务可复用助手。最后一段可用 finish_on_success 自动释放，仍有助手且操作完毕时再用 skydive_end_task。需回执可用 save_receipt。仅用于低风险、可逆的操作。submitted 为真而未核实时，检查实际状态，禁止重复执行。"});return;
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
          case "skydive_status":allowed=new[]{"window_title"};break;
          case "skydive_end_task":case "skydive_stop": allowed=new string[0];break;
          case "skydive_self_test":allowed=new[]{"timeout_sec","allow_uac","cancel"};break;
          case "skydive_run":allowed=new[]{"timeout_sec","allow_uac","window_title","instruction","expected_text","target_pid","finish_on_success","save_receipt","resolve_by_title","draft_only"};break;
          default: Fail(id,-32602,"Unknown tool");return;
        }
        if(args.Keys.Except(allowed).Any()){Fail(id,-32602,"Unexpected argument");return;}
        if((args.ContainsKey("draft_only")&&!(args["draft_only"] is bool))||
           (args.ContainsKey("resolve_by_title")&&!(args["resolve_by_title"] is bool))||
           (args.ContainsKey("save_receipt")&&!(args["save_receipt"] is bool))||
           (args.ContainsKey("finish_on_success")&&!(args["finish_on_success"] is bool))){
           Fail(id,-32602,"Boolean option required");return;
        }
        TurnScope scope=TaskUac?TurnScope.Parse(p):null;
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
          j.Worker=new Thread(new ThreadStart(delegate{Work(j,tool,args);}));
          j.Worker.IsBackground=true;j.Worker.SetApartmentState(ApartmentState.STA);
          active=j;j.Worker.Start();
        }
    }
    [STAThread]internal static int Main(string[] args){
        Native.SetProcessDPIAware();
        if(args.Length==3&&args[0]=="--panel-task"){try{return TaskHelper.Run(args[1],args[2]);}catch{return 86;}}
        if(args.Length==3&&args[0]=="--panel-once"){try{return Assistant.Run(args[1],args[2]);}catch{return 86;}}
        Console.InputEncoding=new UTF8Encoding(false);Console.OutputEncoding=new UTF8Encoding(false);
        if(args.Length==2&&args[1]=="--no-panel-uac"&&(args[0]=="--stdio"||args[0]=="--status")){NoUac=true;args=args.Take(1).ToArray();}
        if(args.Length==3&&args[2]=="--task-uac"&&args[1]=="--allow-panel-uac"&&(args[0]=="--stdio"||args[0]=="--status")){TaskUac=true;args=args.Take(2).ToArray();}
        if(args.Length==2&&args[1]=="--allow-panel-uac"&&(args[0]=="--status"||args[0]=="--stdio")){PanelUac=true;args=new[]{args[0]};}
        if(args.Length==1&&args[0]=="--status"){Console.WriteLine(Json.Make(Runner.Status(false)));return 0;}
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
        TaskHelper.EndAll();
        return 0;
    }
 }
}
