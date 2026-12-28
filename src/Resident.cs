using System;
using System.IO;
using System.Threading;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;
using System.Drawing;
using D=System.Collections.Generic.Dictionary<string,object>;

namespace SkydiveBridge {
 internal static partial class Native {
    [DllImport("ntdll.dll")]static extern int RtlQueryElevationFlags(out uint flags);
    internal static bool UacActive(){
        uint flags;
        try{return RtlQueryElevationFlags(out flags)==0 && (flags&1)!=0;}catch{return false;}
    }
    internal static bool HasUIAccess(int pid) {
        IntPtr process=OpenProcess(0x1000,false,pid),token=IntPtr.Zero,data=IntPtr.Zero;
        if(process==IntPtr.Zero)return false;
        try{
            if(!OpenProcessToken(process,8,out token))return false;
            data=Marshal.AllocHGlobal(4);
            int count;
            return GetTokenInformation(token,26,data,4,out count)&&count==4&&Marshal.ReadInt32(data)!=0;
        }finally{
            if(data!=IntPtr.Zero)Marshal.FreeHGlobal(data);
            if(token!=IntPtr.Zero)CloseHandle(token);
            CloseHandle(process);
        }
    }
 }
 internal static class Resident {
    internal const string Version="1.14.2";
    internal static bool Notify,Warm;
    static volatile string startup="disabled";
    // A session-local marker lives until the last eager MCP connection exits.
    // Never restart Skydive in a loop after the user closes it.
    static EventWaitHandle attempted;
    internal static void Close(){if(attempted!=null)attempted.Dispose();}
    internal static string Availability(int pid,bool uac,bool configured,bool access){
        if(!uac)return configured?"restart_required":"uac_disabled";
        if(pid!=0&&!access)return "uiaccess_missing";
        return null;
    }
    internal static string Blocker(int pid){
        bool enabled=Native.UacActive();
        bool configured=enabled||Int32.Equals(Registry.GetValue(
            @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System","EnableLUA",0),1);
        return Availability(pid,enabled,configured,pid!=0&&Native.HasUIAccess(pid));
    }
    internal static void Describe(D result){
        int pid=(int)result["pid"];
        string issue=Blocker(pid);
        result["ui_access"]=pid!=0&&issue==null;
        result["warm_state"]=startup;result["local_notifications"]=Notify;
        result["progress_supported"]=true;
        bool sessions,active;
        result["result_store"]=Delivery.StoreAvailable(out sessions,out active);
        result["native_task_active"]=active;
        if(active&&true.Equals(result["can_request"])){
            result["state"]="native_task_active";
            result["can_request"]=result["ready"]=false;
        }
        result["steer_supported"]=sessions;
        if(sessions){result["session_modes"]=new[]{"live","warmup"};result["steer_limit"]=LiveSession.MaxChanges;}
        result["activity_supported"]=true;result["timeline_limit"]=Record.Capacity;result["quiet_notice_ms"]=Activity.QuietMs;
        result["goal_limit"]=Requested.GoalLimit;result["prompt_limit"]=Requested.PromptLimit;
        result["async_supported"]=true;result["goal_supported"]=true;result["send_wait"]="event";
        if(issue!=null||false.Equals(result["result_store"])){
            if(issue!=null)result["state"]=issue;
            else if(true.Equals(result["can_request"]))result["state"]="result_store_unavailable";
            result["can_request"]=false;result["ready"]=false;
        }
    }
    internal static void Start(){
        if(!Warm||startup!="disabled")return;
        startup="checking";
        var thread=new Thread(new ThreadStart(delegate{
            try{
                var status=Runner.Status(false);
                int pid=(int)status["pid"];
                var issue=Blocker(pid);
                if(issue!=null){startup=issue;return;}
                if(!true.Equals(status["installed"])||!true.Equals(status["desktop"])){startup="unavailable";return;}
                bool owner;
                attempted=new EventWaitHandle(false,EventResetMode.ManualReset,@"Local\SkydiveMCP-WarmOnce-v1",out owner);
                if(pid!=0){startup="already_running";return;}
                if(!owner){startup="already_checked";return;}
                if(Server.Closing||Native.ProcessId()!=0){startup="skipped";return;}
                using(var me=Process.GetCurrentProcess())
                foreach(var p in Process.GetProcessesByName("Skydive"))using(p){
                    if(p.SessionId==me.SessionId){startup="skipped";return;}
                }
                using(var gate=new Mutex(false,@"Local\SkydiveWindowsMCP-Desktop-1")){
                    bool held;
                    try{held=gate.WaitOne(0);}catch(AbandonedMutexException){held=true;}
                    if(!held){startup="busy";return;}
                    try{
                        if(!Server.Closing&&Native.ProcessId()==0){ Native.Launch();startup="launch_requested"; }
                    }finally{gate.ReleaseMutex();}
                }
                for(int i=0;i<60&&!Server.Closing;i++){
                    pid=Native.ProcessId();
                    if(pid!=0){startup=Blocker(pid)??"running";return;}
                    Thread.Sleep(150);
                }
                startup="launch_unconfirmed";
                Alert("startup","attention");
            }catch{startup="launch_failed";Alert("startup","attention");}
        }));
        thread.IsBackground=true;
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }
    internal static string Message(string kind){
        switch(kind){
            case "question":return "需要你回答问题，请查看任务回执。";
            case "verified":return "目标窗口已通过核验。";
            case "result":return "已收到回复，实际结果仍需核对。";
            case "takeover":return "检测到用户接管，已停止自动操作。";
            case "not_sent":return "指令未发出，请检查目标窗口和权限。";
            case "quiet":return "至少 15 秒未观察到新进度，任务可能仍在运行，请勿重发。";
            case "notice":return "Skydive 显示需要关注的状态，请查看面板，勿重复操作。";
            case "waiting":return "任务仍在等待，请查看 Skydive 是否需要确认。";
            default:return "任务遇到问题或状态不明，请先核对，勿重复操作。";
        }
    }
    // Keep instructions, window titles and model output off the lock screen.
    internal static void Alert(string id,string kind){
        if(!Notify||Server.Closing)return;
        try{Show(id,kind);}catch{}
    }
    static void Show(string id,string kind){
        var thread=new Thread(new ThreadStart(delegate{
            try{
                using(var icon=new NotifyIcon())
                using(var timer=new System.Windows.Forms.Timer()){
                    icon.Icon=SystemIcons.Information; icon.Text="Skydive MCP";icon.Visible=true;
                    timer.Interval=12000;timer.Tick+=delegate{Application.ExitThread();}; timer.Start();
                    icon.ShowBalloonTip(9000,"Skydive · "+id.Substring(0,Math.Min(8,id.Length)),Message(kind),ToolTipIcon.Info);
                    Application.Run();
                    icon.Visible=false;
                }
            }catch{ /* The durable inbox remains usable when notifications are blocked. */ }
        }));
        thread.IsBackground=true;thread.SetApartmentState(ApartmentState.STA);thread.Start();
    }
 }
}
