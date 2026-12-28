"""Offline Windows process/pipe tests with a disposable build. No UAC, visible app or network."""
from pathlib import Path
import sys,tempfile,subprocess as sp,json,os,datetime,time,uuid,ctypes as ct
base=Path(__file__).resolve().parents[1]
def build(root):
    # Only the temporary test copy substitutes the UI endpoint and OS launch mode.
    tmp=root/'src'
    tmp.mkdir()
    def read(name):return (base/'src'/name).read_text('utf-8-sig')
    def write(name,s):(tmp/name).write_text(s,'utf-8-sig')
    for name in ['Server.cs','QuickRun.cs','TaskHelper.cs','TurnScope.cs','Workflow.cs','Panel.cs','Integrity.cs','Native.cs','Demo.cs','SkydiveUI.cs']:
        txt=read(name)
        if name=='Server.cs':
            # Keep offline process checks independent of any real desktop job.
            txt=txt.replace('SkydiveWindowsMCP-Desktop-1', 'SkydiveFixture-'+uuid.uuid4().hex)
        if name=='TurnScope.cs':txt=txt.replace('IdleSeconds=600','IdleSeconds=4')
        if name=='TaskHelper.cs':
            txt=txt.replace('SessionIdleSeconds=300','SessionIdleSeconds=2')
            txt=txt.replace('return Native.ActiveDesktop()&&panelPid>0&&Native.IsSkydive(panelPid);', 'return panelPid==1;')
            txt=txt.replace('panelPid=Native.ProcessId()', 'panelPid=1')
        write(name,txt)
    for name in ('TaskStore.cs','Ticket.cs','Resident.cs','Activity.cs','LiveSession.cs','Preferences.cs','Wake.cs','Annotations.cs','Sessions.cs','Delivery.cs','AsyncReceipt.cs'):
        write(name,read(name).replace('Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)', 'Environment.GetEnvironmentVariable("CODEX_HOME")'))
    write('QuickRun.cs',read('QuickRun.cs').replace('Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)','Environment.GetEnvironmentVariable("CODEX_HOME")'))
    s=read('Runner.cs')
    s=s[:s.index('       string issue=Resident.Blocker(')]+'''       if(!elevated)return job.Reply("integrity_mismatch");
       return Assistant.Invoke(job,null,q,null);
    }
 }
 '''+s[s.index('internal static class Assistant'):]
    s=s.replace('UseShellExecute=true,Verb="runas"','UseShellExecute=false,CreateNoWindow=true')
    s=s.replace('if(!q.Demo&&target.CheckUniqueTitle&&!target.ReadyToSend())return job.Reply("target_changed");','')
    s=s.replace('!target.Valid()','false').replace('target.Contains()','true').replace('if(!q.Demo&&true)','if(q.Demo)')
    s=s.replace('if(q.Pid==pid||Native.Level(q.Pid)<0||Native.Level(q.Pid)>Native.Level(pid))return 87;','if(q.Pid!=1)return 87;')
    s=s.replace('var target=new Target(q){CheckUniqueTitle=!q.Demo};','').replace('if(!synthetic)target.ReadOrigin(d);','')
    s=s[:s.index('                  var ui=new SkydiveUI(j,q.Demo,target);')]+'''                  var clock=Stopwatch.StartNew();
                  while(!j.Cancelled&&clock.ElapsedMilliseconds<(q.Action=="wait"?4000:175))Thread.Sleep(15);
                  j.Submitted=true;D r=j.Reply(j.Cancelled?"cancelled":"verified",!j.Cancelled);
                  if(q.Action=="handover")r=j.Reply("manual_takeover");
                  if(q.Action=="question")r=j.Reply("needs_input");
                  if(q.DraftOnly){
                     r=j.Reply("review_required");r["draft_only"]=true;r["observed_busy"]=true;r["requires_check"]=true;
                  }
'''+s[s.index('                  writer.WriteLine(Json.Make(r));'):]
    # The offline assistant has no native panel or disconnected question to stop.
    s=s[:s.index('               if(Runner.Bool(d,"stop_question")){')]+s[s.index('               long since;'):]
    s=s[:s.index(' internal static class QuestionStop {')]+''' internal static class QuestionStop {
    internal static D Run(Job job,string id){return job.Reply("stop_target_mismatch");}
 }
}
'''
    assert 'runas' not in s and 'Native.Launch(' not in s and 'new SkydiveUI' not in s
    write('Runner.cs',s)
    fx=Path(os.environ['windir'])/'Microsoft.NET/Framework64/v4.0.30319'
    refs=['System.Core','System.Web.Extensions','System.Windows.Forms','System.Drawing','System.Xml.Linq','System.Security']
    exe=root/'LocalTest.exe'
    sp.run([str(fx/'csc.exe'),'/nologo','/platform:x64','/codepage:65001','/out:'+str(exe)]+['/r:'+s+'.dll' for s in refs]+['/r:'+str(fx/('WPF/'+s+'.dll')) for s in ['WindowsBase','UIAutomationTypes','UIAutomationClient']]+[str(p) for p in tmp.glob('*.cs')],check=True)
    return exe

def guid():
    x=uuid.uuid4().hex
    return str(uuid.UUID(hex=f'{int(time.time()*1000):012x}7'+x[13:]))
def scope(thread=None):
    sid=thread or guid()
    return {'threadId':sid,'sessionId':sid,'x-codex-turn-metadata':{'thread_id':sid,'session_id':sid,'turn_id':guid()}}
def logname(m):
    date=datetime.date.today().strftime('%Y/%m/%d')
    p=home/'sessions'/date/('rollout-test-'+m['threadId']+'.jsonl')
    p.parent.mkdir(exist_ok=True,parents=True)
    return p
def event(m,typ='task_started'):
    obj={'timestamp':'2026-12-19T00:00:10.234Z','ordinal':2,'type':'event_msg','payload':{'type':typ,'turn_id':m['x-codex-turn-metadata']['turn_id']}}
    with logname(m).open('a',encoding='utf8') as fp:fp.write(json.dumps(obj,separators=(',',':'))+'\n')
k=ct.windll.kernel32
k.OpenProcess.restype=ct.c_void_p
k.CloseHandle.argtypes=[ct.c_void_p];k.WaitForSingleObject.argtypes=[ct.c_void_p,ct.c_uint]
def gone(pid):
    h=k.OpenProcess(0x100000,False,pid)
    if not h:return True
    try:return k.WaitForSingleObject(h,0)==0
    finally:k.CloseHandle(h)
def disappeared(pid,seconds=3):
    start=time.monotonic()
    while time.monotonic()-start<seconds:
        if gone(pid):return
        time.sleep(.03)
    raise AssertionError(('still running',pid))
count=0
def check(what,value):
    global count
    assert value,what
    count+=1;print('PASS',what,flush=True)
def run(exe,no_uac=False,session=False):
    a=scope();b=scope()
    for i in (a,b):event(i)
    proc=sp.Popen([str(exe),'--stdio']+(['--no-panel-uac'] if no_uac else ['--allow-panel-uac','--session-panel' if session else '--task-uac']),stdin=sp.PIPE,stdout=sp.PIPE,encoding='utf8',env=dict(os.environ,CODEX_HOME=str(home)),creationflags=sp.CREATE_NO_WINDOW)
    seq=0
    def send(method,params):
        nonlocal seq
        seq+=1
        proc.stdin.write(json.dumps(dict(jsonrpc='2.0',id=seq,method=method,params=params))+'\n');proc.stdin.flush()
        return seq
    def recv(n):
        r=json.loads(proc.stdout.readline())
        assert r.get('id')==n,r
        return r
    def decode(r):return json.loads(r['result']['content'][0]['text'])
    job={'target_pid':1,'window_title':'Fixture','instruction':'inspect'}
    def tool(meta,toolname='skydive_run',args=None):
        e=send('tools/call',{'name':toolname,'arguments':args if args is not None else (job if toolname=='skydive_run' else {}),'_meta':meta})
        return decode(recv(e))
    try:
        recv(send('initialize',{'protocolVersion':'2025-06-18'}))
        if no_uac:
            d=tool(a,args=dict(job,allow_uac=True))
            check('no-prompt mode cannot be overridden by a tool',d['state']=='integrity_mismatch' and not d['submitted'])
            return
        if session:
            first=tool({},'skydive_send',job)
            first_pid=first['helper_pid']
            check('helper starts on first request',first['uac_requested'] and first['task_helper_active'] and not gone(first_pid))
            refused=tool({},args=dict(job,allow_uac=False))
            check('warm process cannot override allow_uac=false',refused['state']=='integrity_mismatch' and not refused['submitted'])
            again=tool({},'skydive_send',job)
            check('same connection reuses panel without relaunch',again['helper_reused'] and again['helper_pid']==first_pid and not again['uac_requested'])
            question=tool({},args=dict(job,instruction='question'))
            check('waiting for clarification keeps helper idle',question['task_helper_active'] and not question['verified'])
            manual=tool({},args=dict(job,instruction='handover'))
            check('manual takeover releases session',manual['helper_exited'] and not manual['task_helper_active'] and gone(first_pid))
            later=tool({})
            check('new request after takeover needs fresh helper',later['uac_requested'] and not later['helper_reused'])
            check('explicit end releases session',tool({},'skydive_end_task')['helper_exited'] and gone(later['helper_pid']))
            idle=tool({})
            disappeared(idle['helper_pid'],6)
            check('session releases after inactivity',True)
            fresh=tool({})
            check('stop releases ready session',tool({},'skydive_stop')['helper_exited'] and gone(fresh['helper_pid']))
            final=tool({})
            proc.stdin.close();proc.wait(6);disappeared(final['helper_pid'])
            check('disconnect releases session',True)
            return
        check('fourteen tools',len(recv(send('tools/list',{}))['result']['tools'])==14)
        check('untrusted arguments rejected','error' in recv(send('tools/call',{'name':'skydive_run','arguments':dict(job,turn_id=guid())})))
        check('no UAC mode',tool(a,args=dict(job,allow_uac=False))['state']=='integrity_mismatch')
        check('missing metadata uses one-shot',tool({})['helper_exited'])
        check('missing event stream uses one-shot',tool(scope())['helper_exited'])
        check('mismatched thread rejected for reuse',tool(dict(a,threadId=guid()))['helper_exited'])
        check("unsupported save path rejected",'error' in recv(send('tools/call',{'name':'skydive_run','arguments':dict(job,receipt_path="out.json")})))
        for name in ['finish_on_success','save_receipt','draft_only']:
            check('reject non-boolean '+name,'error' in recv(send('tools/call',{'name':'skydive_run','arguments':dict(job,**{name:"true"})})))
        def worker_receipt(report):
            # Export only the worker report, without the native reply or the job envelope.
            data=json.loads(Path(report['receipt_path']).read_text('utf8'))
            return (data.get("id")==report["job_id"] and data.get("state")==report["state"] and
                    data.get("verified")==report["verified"] and data.get("receipt_saved") and
                    all(data[k]==report[k] for k in data if k!='wall_ms') and
                    not {"reply_text", "instruction", "job_id"}.intersection(data))
        retained=tool(a,args=dict(job,save_receipt=True))
        rpid=retained['helper_pid']
        path=Path(retained['receipt_path'])
        check('opt-in receipt matches returned data',path.parent==home/'SkydiveWindowsMCP/receipts' and worker_receipt(retained) and retained['receipt_saved'])
        check('receipt excludes inputs','Fixture' not in path.read_text('utf8') and 'inspect' not in path.read_text('utf8'))
        check('receipt preserves reuse',not gone(rpid) and retained['task_helper_active'])
        fail=tool(a,args=dict(job,finish_on_success=True,allow_uac=False))
        check("no end on unverified attempt",not fail['verified'] and not gone(rpid) and 'receipt_path' not in fail)
        last=tool(a,args=dict(job,finish_on_success=True,save_receipt=True))
        check('last action closes reused process',last['helper_pid']==rpid and last['helper_exited'] and last['helper_reused'] and not last['task_helper_active'] and gone(rpid))
        check('final receipt includes closure',worker_receipt(last) and last['task_end']=='completed')
        check('no extra end required',tool(a,'skydive_end_task')['state']=='idle')
        pending=recv(send('tools/call',{'name':'skydive_run','_meta':a,'arguments':dict(job,draft_only=True,timeout_sec=120)}))
        form=decode(pending)
        check('draft delivery reaches helper without false proof',not pending['result']['isError'] and form['state']=='review_required' and not form['retry_safe'] and not form['verified'] and form['requires_check'])
        check('draft helper released after local review',form['task_helper_active'] and tool(a,'skydive_end_task')['helper_exited'] and gone(form['helper_pid']))
        single=tool(b,args=dict(job,finish_on_success=True))
        check('single successful request releases immediately',single['helper_exited'] and not single['task_helper_active'] and gone(single['helper_pid']) and 'receipt_path' not in single)
        check('no unsolicited receipts',len(list(path.parent.iterdir()))==2)
        single=tool({},args=dict(job,finish_on_success=True))
        check('one-shot metadata fallback still exits',single['helper_exited'] and gone(single['helper_pid']))
        folder=path.parent
        saved=folder.with_name('saved-logs')
        folder.rename(saved)
        folder.write_bytes(b'blocked')
        try:
            logged=tool(b,args=dict(job,finish_on_success=True,save_receipt=True))
            check('save failure preserves proof and exit status',logged['verified'] and logged['helper_exited'] and not logged['receipt_saved'] and 'receipt_path' not in logged)
            check('save failure does not overwrite an existing file',folder.read_bytes()==b'blocked' and len(list(saved.iterdir()))==2)
        finally:
            folder.unlink()
            saved.rename(folder)
        first=tool(a)
        p=first['helper_pid']
        check('first helper retained',first['task_helper_active'] and first['uac_requested'] and not gone(p))
        with logname(a).open('a',encoding='utf8') as f:f.write('{"type":"response_item","payload":{"type":"message","message":"task_complete"}}\n')
        for n in range(2,4):
            d=tool(a)
            check('task reuses PID #'+str(n),d['helper_reused'] and not d['uac_requested'] and d['helper_pid']==p)
        pp=tool(b)['helper_pid']
        check('different threads use distinct helpers',p!=pp and not gone(p))
        check('cannot end a different thread',tool(scope(),'skydive_end_task')['state']=='idle' and not gone(p) and not gone(pp))
        event(a,'task_complete');disappeared(p);check('turn completion observed without API call',not gone(pp))
        event(b,'turn_aborted');disappeared(pp);check('interrupt observed without API call',True)
        a=scope(a['threadId']);event(a)
        d=tool(a);p=d['helper_pid']
        check('new turn starts fresh',d['uac_requested'] and not d['helper_reused'])
        d=tool(a,'skydive_end_task');check('explicit end exits process',d['helper_exited'] and gone(p))
        p=tool(a)['helper_pid'];anew=scope(a['threadId'])
        tool(anew,'skydive_status')
        check('same thread turn boundary',gone(p))
        p=tool(anew)['helper_pid'];tool(anew,'skydive_stop');check('stop while idle',gone(p))
        p=tool(anew)['helper_pid']
        ident=send('tools/call',{'name':'skydive_run','_meta':anew,'arguments':dict(job,instruction='wait')})
        time.sleep(.30)
        proc.stdin.write(json.dumps({'jsonrpc':'2.0','method':'notifications/cancelled','params':{'requestId':ident}})+'\n');proc.stdin.flush()
        rr=decode(recv(ident))
        disappeared(p);check('in-flight cancellation closes helper',not rr['verified'])
        p=tool(anew)['helper_pid']
        for x in range(3):
            time.sleep(1.9)
            event(anew,'agent_message')
        z=tool(anew)
        check('continued turn activity keeps helper and heartbeat healthy',z['helper_reused'] and z['helper_pid']==p)
        p=tool(anew)['helper_pid'];logname(anew).write_text('','utf8');disappeared(p)
        check('rotated or truncated event stream',True)
        event(anew)
        p=tool(anew)['helper_pid']
        disappeared(p,7);check('idle watchdog (4 s in test build)',True)
        p=tool(anew)['helper_pid']
        proc.stdin.close();proc.wait(6);disappeared(p)
        check('closed connection exits helper',True)
    finally:
        if proc.poll() is None:
            if not proc.stdin.closed:proc.stdin.close()
            proc.wait(6)
    print(count,'lifetime checks passed')
if __name__=='__main__':
    with tempfile.TemporaryDirectory(prefix='MCP-test-',dir=base) as tmp:
        home=Path(tmp)
        exe=build(home)
        run(exe,session=True)
        run(exe,True)
        run(exe)
