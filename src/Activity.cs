using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using D=System.Collections.Generic.Dictionary<string,object>;

namespace SkydiveBridge {
 // These are observations, never authorization, user input or a success signal.
 internal sealed class Activity {
    internal const int QuietMs=15000;
    static readonly Dictionary<string,string> labels=new Dictionary<string,string>{
       {"search","查找"},{"open","打开"},{"type","输入"},{"click","点击"},{"scroll","滚动"},
       {"check","核对"},{"wait","等待"},{"read","读取"},{"select","选择"},
       {"paused","任务暂停"},{"connection","连接异常"},{"slow","连接缓慢"},
       {"safety_check","正在进行安全检查"},{"safety_block","操作被安全检查阻止"},
       {"focus_changed","焦点已变化"},{"input_blocked","输入受阻"},{"usage","用量提示"},
       {"no_display","等待桌面或显示器恢复"},{"permission","需要检查权限"}
    };
    internal static bool Known(string code){return code!=null&&labels.ContainsKey(code);}
    internal static string ActionHint(string value){
       if(String.IsNullOrWhiteSpace(value)||value.Length>180)return null;
       var s=Regex.Replace(value.Trim(),@"^(?:正在尝试|正在|trying to )","",RegexOptions.IgnoreCase);
       if(Regex.IsMatch(s,@"^(?:查找|定位|搜索|寻找|find(?:ing)?\b|search(?:ing)?\b|looking for\b|locating\b)",RegexOptions.IgnoreCase))return "search";
       if(Regex.IsMatch(s,@"^(?:打开|启动|opening\b)",RegexOptions.IgnoreCase))return "open";
       if(Regex.IsMatch(s,@"^(?:填入|录入|填写|输入|键入|typing\b|entering\b|filling\b)",RegexOptions.IgnoreCase))return "type";
       if(Regex.IsMatch(s,@"^(?:点击|单击|双击|clicking\b)",RegexOptions.IgnoreCase))return "click";
       if(Regex.IsMatch(s,@"^(?:滚动|翻页|scrolling\b)",RegexOptions.IgnoreCase))return "scroll";
       if(Regex.IsMatch(s,@"^(?:检查|核对|确认|校验|验证|checking\b|verifying\b|reviewing\b)",RegexOptions.IgnoreCase))return "check";
       if(Regex.IsMatch(s,@"^(?:等待|waiting\b)",RegexOptions.IgnoreCase))return "wait";
       if(Regex.IsMatch(s,@"^(?:阅读|查看|读取|reading\b|inspecting\b)",RegexOptions.IgnoreCase))return "read";
       if(Regex.IsMatch(s,@"^(?:选择|选中|selecting\b)",RegexOptions.IgnoreCase))return "select";
       return null;
    }
    internal static string Notice(string text){
       if(String.IsNullOrEmpty(text)||text.Length>256)return null;
       switch(text.Trim().TrimEnd('.','。').ToLowerInvariant()){
          case "task stopped for safety":case "skydive blocked an action":case "action blocked by auto-review":
          case "an action was blocked":case "safety_blocked":case "safetystopped":case "操作已被阻止":return "safety_block";
          case "checking this action for safety":case "skydive safety check":case "正在进行安全检查":return "safety_check";
          case "focus_changed":case "keyboard focus changed during input":case "keyboard focus changed during text entry":
          case "the foreground window changed":case "focus changed. wait for a new picture before sending input":return "focus_changed";
          case "input_delivery_unconfirmed":case "blocked or interrupted by user input":case "input_blocked":return "input_blocked";
          case "waiting for the desktop to return":case "waiting for the display":case "waiting for the selected display":return "no_display";
          case "paused":case "已暂停":return "paused";
          case "connection_error":case "disconnected":case "reconnecting":return "connection";
          case "permission_denied":case "access_denied":return "permission";
          case "usage_limit_reached":case "workspace_member_usage_limit_reached":case "workspace_owner_usage_limit_reached":
          case "usage limit reached":case "已达到用量上限":return "usage";
          default:return null;
       }
    }
    internal static bool Urgent(string code){
       return code=="safety_block"||code=="usage"||code=="paused"||code=="permission"||code=="no_display"||code=="input_blocked";
    }
    string previous;
    long changed;
    bool quiet;
    // Track only this receipt. A system mouse move or another task cannot reset it.
    internal bool Observe(D d,long now,string panel){
       if(Json.Str(d,"reply_state")!="pending"||true.Equals(Json.Get(d,"finished"))){
          d.Remove("quiet");d.Remove("activity_hint");return false;
       }
       string hint=Json.Str(d,"native_hint");
       if(Known(panel)&&!Urgent(hint))hint=panel;
       if(Known(hint))d["activity_hint"]=hint;else d.Remove("activity_hint");
       string key=String.Join("/",Convert.ToString(Json.Get(d,"native_commands")),Json.Get(d,"native_results"),
          Json.Get(d,"native_reasoning_events"),Json.Make(Json.Get(d,"seen_markers")),hint,Json.Get(d,"store_error"));
       bool different=previous!=key;
       if(different){
          previous=key;changed=now;quiet=false;d["last_activity_ms"]=now;d.Remove("quiet");
       }
       if(!quiet&&now-changed>=QuietMs){
          quiet=true;d["quiet"]=true;
          return !Urgent(hint);
       }
       return different&&Urgent(hint);
    }
    internal static string Failure(D d){
       string code=Json.Str(d,"native_notice");
       if(!Known(code))code=Json.Str(d,"last_panel_notice");
       return Known(code)?"，曾观察到"+labels[code]:"";
    }
    internal static string Describe(D d){
       string code=Json.Str(d,"activity_hint");
       string status=Known(code)?"，原生提示为"+labels[code]:"";
       if(d.ContainsKey("native_commands")){
          status+="，已记录 "+d["native_commands"]+" 条命令、"+d["native_results"]+" 条结果";
          if(d.ContainsKey("native_reasoning_events"))status+="、"+d["native_reasoning_events"]+" 条推理事件";
       }
       switch(Json.Str(d,"last_native_event")){
          case "command":status+="，最新记录为命令";break;
          case "command_result":status+="，最新记录为操作结果";break;
          case "reasoning":status+="，最新记录为推理事件";break;
       }
       if(true.Equals(Json.Get(d,"store_error")))status+="，暂时无法读取任务记录";
       if(true.Equals(Json.Get(d,"quiet")))status+="，至少 15 秒未观察到新进度";
       return status;
    }
 }
}
