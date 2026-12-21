using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using D=System.Collections.Generic.Dictionary<string,object>;

namespace SkydiveBridge {
    // The caller gets a random handle, never a path or a database row selector.
    // Only the unprivileged server reads the store and writes protected receipts.
    internal sealed class AsyncReceipt {
        public string Id {get;set;}
        public int Owner {get;set;}
        public long Started {get;set;}
        public Ticket Match {get;set;}
        public D Outcome {get;set;}
        public AsyncReceipt() {}
        static readonly object PublishLock=new object();

        static readonly string Root=Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SkydiveWindowsMCP","async-v1");

        static string FileName(string id){
            Guid guid;
            if(!Guid.TryParseExact(id,"N",out guid)||guid.ToString("N")!=id)
                throw new ApplicationException("invalid_job_id");
            return Path.Combine(Root,id+".bin");
        }
        internal static bool StoreReady(){
            try{using(var db=new TaskStore(TaskStore.Locate())){db.HighWater();return true;}}
            catch{return false;}
        }
        internal static AsyncReceipt Create(string id){
            Directory.CreateDirectory(Root);
            if((File.GetAttributes(Root)&FileAttributes.ReparsePoint)!=0)
                throw new ApplicationException("invalid_receipt_directory");
            using(var process=Process.GetCurrentProcess()){
                var item=new AsyncReceipt{Id=id,Owner=process.Id,Started=process.StartTime.ToFileTimeUtc()};
                item.Save(true);
                return item;
            }
        }
        internal void Bind(Requested request){
            request.ReplyTag=Guid.NewGuid().ToString("N").Substring(0,16).ToUpperInvariant();
            using(var db=new TaskStore(TaskStore.Locate())){
                Match=new Ticket{Id=Id,Profile=db.Profile,Before=db.HighWater(),
                    Tag=request.ReplyTag,RequestHash=Ticket.Hash(request.Prompt())};
            }
            // Fail before dispatch if we cannot retain proof of which request we sent.
            Save(false);
        }
        void Save(bool create){
            string path=FileName(Id);
            string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            var data=ProtectedData.Protect(Encoding.UTF8.GetBytes(Json.Make(this)),null,DataProtectionScope.CurrentUser);
            try{
                using(var f=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    f.Write(data,0,data.Length);
                    f.Flush(true);
                }
                lock(PublishLock){
                    if(create)File.Move(temp,path);
                    else File.Replace(temp,path,null);
                }
            }finally{if(File.Exists(temp))File.Delete(temp);}
        }
        internal void Finish(D report){
            Outcome=new D(report);
            // Diagnostics may include localized control labels. Never persist them.
            Outcome.Remove("diagnostic");
            Save(false);
        }
        static AsyncReceipt Load(string id){
            // A different stdio connection may be publishing the final receipt.
            // Retry only the local read, never any part of the desktop command.
            for(int attempt=0;;attempt++){
                try{lock(PublishLock)return ReadOnce(id);}
                catch(IOException){if(attempt>=3)throw;}
                System.Threading.Thread.Sleep(30);
            }
        }
        static AsyncReceipt ReadOnce(string id){
            string path=FileName(id);
            if(!Directory.Exists(Root))throw new ApplicationException("unknown_job");
            if((File.GetAttributes(Root)&FileAttributes.ReparsePoint)!=0)
                throw new ApplicationException("invalid_receipt_directory");
            if(!File.Exists(path))throw new ApplicationException("unknown_job");
            if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
                throw new ApplicationException("invalid_receipt");
            byte[] data;
            using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)){
                if(stream.Length>131072)throw new ApplicationException("invalid_receipt");
                data=new BinaryReader(stream).ReadBytes((int)stream.Length);
            }
            var bytes=ProtectedData.Unprotect(data,null,DataProtectionScope.CurrentUser);
            var record=new JavaScriptSerializer().Deserialize<AsyncReceipt>(Encoding.UTF8.GetString(bytes));
            if(record==null||record.Id!=id)throw new ApplicationException("invalid_receipt");
            return record;
        }
        bool OwnerAlive(){
            try{using(var p=Process.GetProcessById(Owner))return p.StartTime.ToFileTimeUtc()==Started;}
            catch{return false;}
        }
        internal static D Result(string id){
            var item=Load(id);
            var result=item.Outcome??new D{{"state",item.OwnerAlive()?"running":"interrupted"},{"retry_safe",false}};
            result["job_id"]=id;
            result["finished"]=item.Outcome!=null;
            result["reply_state"]="not_submitted";
            if(item.Match!=null && (item.Outcome==null||true.Equals(Json.Get(result,"submitted")))){
                try{
                    using(var db=new TaskStore(TaskStore.Locate())){
                        var row=item.Match.Match(db.Read(item.Match));
                        string text;
                        result["reply_state"]=item.Match.Decode(row,out text);
                        result["request_matched"]=row!=null;
                        if(text!=null)result["reply_text"]=text;
                    }
                }catch(InvalidDataException){result["reply_state"]="mismatch";}
                catch{result["reply_state"]="store_unavailable";}
            }else if(item.Outcome==null)result["reply_state"]="not_ready";
            // MCP success here only confirms retrieval. Preserve the original UI evidence separately.
            result["operation_ok"]=true.Equals(Json.Get(result,"ok"));
            result["ok"]=true;
            return result;
        }
    }
}
