using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using D=System.Collections.Generic.Dictionary<string,object>;
namespace SkydiveBridge {
 // Scope comes only from the transport. Tool arguments never set a thread or a turn.
 internal sealed class TurnScope {
    // The optional connection scope is private to this stdio process. No caller
    // argument or transport-supplied identifier can select it.
    internal static readonly TurnScope Connection=new TurnScope(Guid.NewGuid(),Guid.NewGuid());
    internal readonly string ThreadId,TurnId;
    internal string Key {get{return ThreadId+"/"+TurnId;}}
    TurnScope(Guid thread,Guid turn){ThreadId=thread.ToString("D");TurnId=turn.ToString("D");}
    internal static TurnScope Parse(D p){
       try{
          var meta=Json.Get(p,"_meta") as D;
          object raw=Json.Get(meta,"x-codex-turn-metadata");
          var attrs=raw as D;
          if(attrs==null&&raw is string&&((string)raw).Length<8192)attrs=Json.Parse((string)raw);
          Guid thread,turn;
          if(!Guid.TryParseExact(Json.Str(attrs,"thread_id"),"D",out thread)||thread==Guid.Empty||
             !Guid.TryParseExact(Json.Str(attrs,"turn_id"),"D",out turn)||turn==Guid.Empty)return null;
          var scope=new TurnScope(thread,turn);
          foreach(var alt in new[]{Json.Str(meta,"threadId"),Json.Str(meta,"sessionId"),Json.Str(attrs,"session_id")}){
             if(alt!=""&&!String.Equals(alt,scope.ThreadId,StringComparison.OrdinalIgnoreCase))return null;
          }
          return scope;
       }catch{return null;}
    }
    // Only locate the current thread's file, never enumerate or read unrelated histories.
    internal string PathForThread(){
       string home=Environment.GetEnvironmentVariable("CODEX_HOME");
       if(String.IsNullOrWhiteSpace(home))home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".codex");
       string compact=ThreadId.Replace("-","");
       if(compact[12]!='7')return null;
       var when=new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc).AddMilliseconds(Convert.ToInt64(compact.Substring(0,12),16));
       foreach(var day in new[]{when.ToLocalTime().Date,when.Date,when.Date.AddDays(1),when.Date.AddDays(-1)}.Distinct()){
          var dir=Path.Combine(home,"sessions",day.ToString("yyyy",CultureInfo.InvariantCulture),day.ToString("MM"),day.ToString("dd"));
          if(!Directory.Exists(dir))continue;
          var fs=Directory.GetFiles(dir,"rollout-*-"+ThreadId+".jsonl",SearchOption.TopDirectoryOnly);
          if(fs.Length==1 && (File.GetAttributes(fs[0])&FileAttributes.ReparsePoint)==0)return fs[0];
       }
       return null;
    }
 }
 // Runs only at the MCP's original privilege level. Start at EOF. Inspect newly
 // appended event headers, no message parsing, transmission, logging or replay.
 internal sealed class TurnWatch:IDisposable {
    internal const int IdleSeconds=600;
    static readonly Regex Header=new Regex("^\\{\"timestamp\":\"[0-9+.:TZ-]+\",(?:\"ordinal\":[0-9]+,)?\"type\":\"event_msg\",\"payload\":\\{\"type\":\"(task_complete|turn_aborted|turn_cancelled|session_end|task_started)\"",RegexOptions.CultureInvariant);
    readonly FileStream stream;
    readonly string path;
    readonly string turn;
    readonly byte[] buf=new byte[16384];
    readonly byte[] header=new byte[240];
    readonly Stopwatch idle=Stopwatch.StartNew();
    int count;
    bool ended;
    internal TurnWatch(string name,string id){
       path=name;turn=id;
       stream=new FileStream(name,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
       stream.Seek(0,SeekOrigin.End);
    }
    internal static TurnWatch Open(TurnScope scope){
       if(scope==null)return null;
       try{var p=scope.PathForThread();if(p!=null)return new TurnWatch(p,scope.TurnId);}catch{}
       return null;
    }
    internal static bool Terminal(string prefix,string id){
       var match=Header.Match(prefix);
       if(!match.Success)return false;
       if(match.Groups[1].Value!="task_started")return true;
       return !prefix.Contains("\"turn_id\":\""+id+"\"");
    }
    internal bool Ended(){
       if(ended)return true;
       try{
          if(!File.Exists(path)||stream.Length<stream.Position)return ended=true;
          int size;
          long budget=32*1024*1024;
          while(stream.Length>stream.Position){
             size=stream.Read(buf,0,buf.Length);
             if(size<=0|| (budget-=size)<0)return ended=true;
             idle.Restart();
             for(int n=0;n<size;n++){
                byte b=buf[n];
                if(b==10){
                   if(count>0&&Terminal(Encoding.ASCII.GetString(header,0,count),turn))return ended=true;
                   count=0;
                }else if(count<header.Length) {
                   header[count++]=b;
                   if(count==header.Length&&Terminal(Encoding.ASCII.GetString(header,0,count),turn))return ended=true;
                }
             }
          }
          return ended=idle.Elapsed.TotalSeconds>=IdleSeconds;
       }catch{return ended=true;}
       finally{Array.Clear(buf,0,buf.Length);if(count==0)Array.Clear(header,0,header.Length);}
    }
    public void Dispose(){stream.Dispose();Array.Clear(header,0,header.Length);}
 }
}
