using System;
using System.Linq;
using System.IO;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

[assembly:DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
// Only open the installed application's task store in SQLITE_OPEN_READONLY.
// No permissions, schema, history, or account data are modified.
internal sealed class TaskStore : IDisposable {
    const string Lib="winsqlite3.dll";
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_open_v2(byte[] file,out IntPtr db,int flags,IntPtr vfs);
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_db_readonly(IntPtr db,string name);
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_close(IntPtr db);
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_busy_timeout(IntPtr db,int ms);
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_prepare_v2(IntPtr db,byte[] sql,int n,out IntPtr stmt,IntPtr tail);
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_step(IntPtr stmt);
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_finalize(IntPtr stmt);
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern double sqlite3_column_double(IntPtr stmt,int i);
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern long sqlite3_column_int64(IntPtr stmt,int i);
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern IntPtr sqlite3_column_blob(IntPtr stmt,int i);
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_column_bytes(IntPtr stmt,int i);
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_bind_int64(IntPtr stmt,int i,long value);
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_bind_text(IntPtr stmt,int i,byte[] value,int size,IntPtr destructor);
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_bind_double(IntPtr stmt,int i,double value);
    static readonly UTF8Encoding Utf8=new UTF8Encoding(false,true);
    internal readonly string Profile;
    IntPtr db;
    static bool Regular(string path) { return (File.GetAttributes(path)&FileAttributes.ReparsePoint)==0; }
    internal static string Locate() {
#if SKYDIVE_FIXTURE
        return Path.Combine(Environment.CurrentDirectory,"primary.sqlite3");
#else
        string root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".codex","skydive","tasks");
        if(!Directory.Exists(root) || !Regular(root)) throw new IOException("没有找到 Skydive 任务库，请先完成设置。");
        var files=Directory.GetDirectories(root,"com.openai.skydive.*").Where(Regular)
            .SelectMany(dir=>Directory.GetDirectories(dir)).Where(Regular)
            .Select(p=>Path.Combine(p,"primary.sqlite3")).Where(File.Exists).Where(Regular).ToList();
        if(files.Count!=1) throw new IOException("需要唯一的 Skydive 任务库，当前检测到 "+files.Count+" 个。");
        return files[0];
#endif
    }
    internal TaskStore(string file) {
        Profile=Ticket.Hash(Path.GetFullPath(file));
        foreach(var suffix in new[]{"","-wal","-shm"}) {
            if(!File.Exists(file+suffix) || !Regular(file+suffix)) throw new IOException("Skydive 任务库未处于活动状态。请打开 Skydive。");
        }
        try {
            Check(sqlite3_open_v2(Utf8.GetBytes(file+"\0"),out db,1,IntPtr.Zero));
            if(sqlite3_db_readonly(db,"main")!=1) throw new IOException("无法以只读方式打开任务库。");
            Check(sqlite3_busy_timeout(db,800));
            Execute("PRAGMA query_only=ON");
            Execute("PRAGMA trusted_schema=OFF");
            if(Scalar("PRAGMA user_version")!=4 ||
               Scalar("SELECT count(*) FROM sqlite_master WHERE type='table' AND name='tasks'")!=1)
                throw new IOException("不支持的 Skydive 数据库结构。需要 schema 4。");
            // Refuse unexpected layouts before any dispatch.
            if(Scalar("SELECT count(*) FROM pragma_table_info('tasks') WHERE (name='id' AND type='INTEGER' AND pk=1) OR (name='record' AND type='BLOB')")!=2)
                throw new IOException("未识别的任务字段。");
        } catch { Dispose(); throw; }
    }
    // Owned by exactly one watcher. Never share a transaction with another
    // job or keep a WAL snapshot pinned while waiting for the next event.
    internal sealed class Reader:IDisposable {
        TaskStore store;
        string path;
        DateTime created;
        long schema;
#if SKYDIVE_FIXTURE
        internal int Opens;
#endif
        internal TaskStore Begin(Ticket ticket){
            var file=Locate();
            if(ticket.Profile!=Ticket.Hash(Path.GetFullPath(file)))throw new IOException("profile_changed");
            var birth=File.GetCreationTimeUtc(file);
            if(store!=null){
                if(file!=path||birth!=created||!Regular(file)||!Regular(file+"-shm")||!Regular(file+"-wal"))
                    throw new IOException("store_changed");
                store.Snapshot();
                if(store.Scalar("PRAGMA schema_version")==schema)return store;
                Dispose();
            }
            store=new TaskStore(file);
            path=file;created=birth;
            store.Snapshot();
            schema=store.Scalar("PRAGMA schema_version");
#if SKYDIVE_FIXTURE
            Opens++;
#endif
            return store;
        }
        internal void End(){
            store.Execute("ROLLBACK");
            Check(sqlite3_busy_timeout(store.db,800));
        }
        public void Dispose(){if(store!=null)store.Dispose();store=null;}
    }
    internal void CheckSessionSchema(){
        Scalar("SELECT count(*) FROM history_session WHERE singleton=1 AND confirmed=1 AND id IS NOT NULL AND writer_pid>0 AND number>0");
        IdleQueue();
        Scalar("SELECT count(*) FROM history_items WHERE 0 AND kind='user_text' AND created>0 AND json_array_length(CAST(record AS TEXT),'$.task_ids')=1");
    }
    internal long AssociatedFiles(long task){
        if(task<=0)return -1;
        return Scalar("SELECT count(*) FROM file_task_refs WHERE task_id="+task.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }
    internal void Snapshot(){Execute("BEGIN");}
    internal long Session(int writer){
        if(writer<=0)return 0;
        return Scalar("SELECT coalesce((SELECT number FROM history_session WHERE singleton=1 AND confirmed=1 AND id IS NOT NULL AND writer_pid="+writer.ToString(System.Globalization.CultureInfo.InvariantCulture)+"),0)");
    }
    internal bool IdleQueue(){return Scalar("SELECT NOT EXISTS(SELECT 1 FROM pending)")==1;}
    // Exact text and a single task association are both required. The original
    // title marker is also present on the supplemental task and is insufficient.
    internal bool Linked(TaskRow row,string text){
        if(row.id<=0||!(row.created>0)||String.IsNullOrEmpty(text))return false;
        IntPtr stmt=Prepare(@"SELECT count(*) FROM history_items WHERE kind='user_text' AND created>=?1
              AND CASE WHEN length(record)<=1048576 AND json_valid(CAST(record AS TEXT))
                  THEN json_extract(CAST(record AS TEXT),'$.text')=?2
                   AND json_array_length(CAST(record AS TEXT),'$.task_ids')=1
                   AND json_type(CAST(record AS TEXT),'$.task_ids[0]')='integer'
                   AND json_extract(CAST(record AS TEXT),'$.task_ids[0]')=?3
                  ELSE 0 END");
        try{
            Check(sqlite3_bind_double(stmt,1,row.created));
            byte[] value=Utf8.GetBytes(text);
            Check(sqlite3_bind_text(stmt,2,value,value.Length,new IntPtr(-1)));
            Check(sqlite3_bind_int64(stmt,3,row.id));
            return sqlite3_step(stmt)==100&&sqlite3_column_int64(stmt,0)==1;
        }finally{sqlite3_finalize(stmt);}
    }
    // A continuation can insert a hidden, completed child above a still-active
    // request. Read only the newest visible state, never its title or prompt.
    internal bool ActiveTask(){
        return Scalar(@"SELECT IFNULL((SELECT json_extract(CAST(record AS TEXT),'$.state')
            FROM tasks WHERE CASE WHEN length(record)<=1048576 AND json_valid(CAST(record AS TEXT))
            THEN coalesce(json_extract(CAST(record AS TEXT),'$.hidden'),0)=0 ELSE 0 END
            ORDER BY id DESC LIMIT 1) IN ('active','running','queued'),0)")==1;
    }
    internal long HighWater() { return Scalar("SELECT IFNULL(MAX(id),0) FROM tasks"); }
    static void Check(int rc) { if(rc!=0) throw new IOException("只读任务库操作失败，SQLite "+rc); }
    IntPtr Prepare(string sql) {
        IntPtr s;
        Check(sqlite3_prepare_v2(db,Utf8.GetBytes(sql+"\0"),-1,out s,IntPtr.Zero));
        return s;
    }
    void Execute(string sql) {
        var s=Prepare(sql);
        try { int rc=sqlite3_step(s); if(rc!=101 && rc!=100) Check(rc); }
        finally { sqlite3_finalize(s); }
    }
    long Scalar(string sql) {
        var s=Prepare(sql);
        try {
            int rc=sqlite3_step(s);
            if(rc!=100) Check(rc);
            return sqlite3_column_int64(s,0);
        } finally { sqlite3_finalize(s); }
    }
    // The activity feed is optional. Only aggregate counts and relative times leave SQLite.
    // A single command may have several results, and none proves UI success.
    internal void Activity(TaskRow row,Dictionary<string,object> snapshot) {
        if(row==null || row.id<=0 || !(row.created>0))return;
        IntPtr stmt=IntPtr.Zero;
        try {
            Check(sqlite3_busy_timeout(db,10));
            stmt=Prepare(@"SELECT count(CASE WHEN kind='command' THEN 1 END),
                                  count(CASE WHEN kind='command_result' THEN 1 END),
                                  count(CASE WHEN kind='reasoning' THEN 1 END),
                                  min(CASE WHEN kind='command' THEN created END)-?1,
                                  min(CASE WHEN kind='command_result' THEN created END)-?1,
                                  max(CASE WHEN kind='command' THEN created END)-?1,
                                  max(CASE WHEN kind='command_result' THEN created END)-?1,
                                  max(CASE WHEN kind='reasoning' THEN created END)-?1
                FROM history_items
                WHERE created>=?1 AND created<=?1+300 AND kind IN ('command','command_result','reasoning')
                AND CASE WHEN length(record)<=1048576 AND json_valid(CAST(record AS TEXT))
                    THEN json_type(CAST(record AS TEXT),'$.task_ids')='array'
                    AND EXISTS (SELECT 1 FROM json_each(CAST(record AS TEXT),'$.task_ids') AS task
                                WHERE task.type='integer' AND task.value=?2)
                    ELSE 0 END");
            Check(sqlite3_bind_double(stmt,1,row.created));
            Check(sqlite3_bind_int64(stmt,2,row.id));
            if(sqlite3_step(stmt)!=100)return;
            // Retention must not rewind a live cursor or increase a known first-event time.
            string[] counts={"native_commands","native_results","native_reasoning_events"};
            string[] timings={"first_command_after_creation_ms","first_result_after_creation_ms"};
            string[] kinds={"command","command_result","reasoning"};
            string latest=null;
            double newest=-1;
            bool advanced=false;
            for(int i=0;i<counts.Length;i++){
                int n=checked((int)sqlite3_column_int64(stmt,i));
                object prior;
                snapshot.TryGetValue(counts[i],out prior);
                if(n>Convert.ToInt32(prior))advanced=true;
                snapshot[counts[i]]=Math.Max(Convert.ToInt32(prior),n);
                var at=sqlite3_column_double(stmt,i+5);
                if(n>0&&at>=newest){latest=at==newest?"multiple":kinds[i];newest=at;}
                if(i>=timings.Length||n==0)continue;
                int ms=checked((int)Math.Round(sqlite3_column_double(stmt,i+3)*1000));
                if(!snapshot.TryGetValue(timings[i],out prior)||Convert.ToInt32(prior)>ms)snapshot[timings[i]]=ms;
            }
            if(advanced&&latest!=null)snapshot["last_native_event"]=latest;
        }catch{ /* An absent or incompatible history table leaves task matching intact. */ }
        finally{if(stmt!=IntPtr.Zero)sqlite3_finalize(stmt);}
    }
    internal List<TaskRow> Read(Ticket ticket) {
        if(ticket.Profile!=Profile || Scalar("PRAGMA user_version")!=4 || ticket.Before>HighWater()) throw new IOException("任务库已更换或回退。");
        var list=new List<TaskRow>();
        // Only decode records containing this ticket's random marker.
        var s=Prepare("SELECT id,record FROM tasks WHERE id>?1 AND instr(CAST(record AS TEXT),?2)>0 ORDER BY id LIMIT 257");
        try {
            Check(sqlite3_bind_int64(s,1,ticket.Before));
            var marker=Utf8.GetBytes(ticket.Tag);
            Check(sqlite3_bind_text(s,2,marker,marker.Length,new IntPtr(-1)));
            int rc;
            while((rc=sqlite3_step(s))==100) {
                if(list.Count>=256) throw new IOException("候选任务过多，无法可靠匹配。");
                long id=sqlite3_column_int64(s,0);
                int n=sqlite3_column_bytes(s,1);
                if(n<=0 || n>1024*1024) throw new IOException("任务记录大小异常。");
                var bytes=new byte[n]; Marshal.Copy(sqlite3_column_blob(s,1),bytes,0,n);
                var row=new JavaScriptSerializer().Deserialize<TaskRow>(Utf8.GetString(bytes));
                if(row==null || id!=row.id) throw new IOException("任务编号不一致。");
                list.Add(row);
            }
            if(rc!=101) Check(rc);
        } finally { sqlite3_finalize(s); }
        return list;
    }
    public void Dispose() { if(db!=IntPtr.Zero) { sqlite3_close(db); db=IntPtr.Zero; } }
}

internal sealed class TaskRow {
    public long id { get;set; }
    public double created { get;set; }
    public string submission_id { get;set; }
    public string title { get;set; }
    public string request { get;set; }
    public string state { get;set; }
    public string source { get;set; }
    public string reason { get;set; }
    public bool hidden { get;set; }
}
