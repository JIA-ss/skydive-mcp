// Task identity checks adapted from Wangnov/skydive-cli. See LICENSE.skydive-cli.
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

// Only a hash of the exact outgoing request is persisted. The random marker is
// independent of the local job identifier and cannot be used to read a job.
internal sealed class Ticket {
    public string Profile {get;set;}
    public string RequestHash {get;set;}
    public string Tag {get;set;}
    public long Before {get;set;}
    public long Row {get;set;}
    public string Submission {get;set;}

    internal static string Hash(string text) {
        using(var h=SHA256.Create())return Convert.ToBase64String(h.ComputeHash(new UTF8Encoding(false,true).GetBytes(text)));
    }
    internal static string Contract(string tag,bool live=false) {
        string ask=live?"缺少普通信息时，用 ASK 替代 OK 并写简短问题。保持本任务活动，原地等待补充，等待时禁止操作。授权或安全问题立即停止。":
            "缺信息就停，用 ASK 替代 OK 并写简短问题。";
        return " 任务标题格式「OK 简短结果 "+tag+"」。"+ask+"失败用 NO 和简短原因。保留空格和末尾标记，勿含括号或敏感信息，勿将回执输入应用。";
    }
    internal TaskRow Match(IEnumerable<TaskRow> rows) {
        var hits=rows.Where(r=>r.id>Before && r.request!=null && Hash(r.request)==RequestHash).ToArray();
        if(hits.Length>1)throw new InvalidDataException();
        if(hits.Length==0){
            if(Row>0)throw new InvalidDataException();
            return null;
        }
        TaskRow hit=hits[0]; Guid submission;
        if(hit.source!="typed" || !Guid.TryParseExact(hit.submission_id,"D",out submission) || submission==Guid.Empty ||
           Row!=0 && (Row!=hit.id || Submission!=hit.submission_id)) throw new InvalidDataException();
        Row=hit.id; Submission=hit.submission_id;
        return hit;
    }
    internal string Decode(TaskRow row,out string text) {
        text=null;
        if(row==null)return "unconfirmed";
        if(row.state=="user_takeover"||row.reason=="user_takeover")return "takeover";
        var failures=new[]{"failed","cancelled","canceled","stopped","error","interrupted"};
        bool failed=failures.Contains(row.state)||failures.Contains(row.reason);
        string title=row.title??"",suffix=" "+Tag;
        bool valid=title.Length<=512 && title.EndsWith(suffix,StringComparison.Ordinal) &&
            !title.Any(c=>char.IsControl(c)||c=='\u2028'||c=='\u2029'||(c>='\u202a'&&c<='\u202e'));
        bool ask=valid&&title.StartsWith("ASK ",StringComparison.Ordinal);
        bool no=valid&&title.StartsWith("NO ",StringComparison.Ordinal);
        if(failed&&!no)return "failed";
        bool needsInput=row.state=="needs_input"||row.state=="waiting_for_input";
        string fallback=failed?"failed":needsInput?"question":row.state=="done"?"unverified":"pending";
        if(!failed&&row.state!="done"&&!ask)return fallback;
        bool ok=valid&&title.StartsWith("OK ",StringComparison.Ordinal);
        int start=ask?4:3;
        if((!ask&&!ok&&!no) || title.Length<=start+suffix.Length)return fallback;
        string body=title.Substring(start,title.Length-start-suffix.Length);
        if(String.IsNullOrWhiteSpace(body)||body.Trim()!=body||body.Contains(Tag)||
           new[]{"简短问题","简短结果","简短原因"}.Contains(body))return fallback;
        text=body;
        return ask?"question":ok?"result":"failed";
    }
}
