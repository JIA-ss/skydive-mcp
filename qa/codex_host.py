"""Checks native Codex discovery and status in a temporary stdio server. No model turn."""
import sys,pathlib,subprocess as sp,os,json,queue,threading,time,shutil
root=pathlib.Path(__file__).resolve().parent.parent
(root/'evidence').mkdir(exist_ok=True)
exe=shutil.which('codex')
extra=[]
if '--verify-local' in sys.argv:
    server=os.environ.get('SKYDIVE_EXE',str(root/'dist/SkydiveMCP.exe'))
    extra=['-c','mcp_servers.skydive.command='+json.dumps(server),
           '-c','mcp_servers.skydive.args=["--stdio","--allow-panel-uac"]']
p=sp.Popen([exe]+extra+['app-server' ,'--listen','stdio://'],cwd=root,stdin=sp.PIPE,stdout=sp.PIPE,stderr=sp.DEVNULL,encoding='utf8',bufsize=1,creationflags=sp.CREATE_NO_WINDOW)
rx=queue.Queue()
def read():
    for line in p.stdout:rx.put(line)
    rx.put(None)
threading.Thread(target=read,daemon=True).start()
def send(o):
    p.stdin.write(json.dumps(o)+'\n');p.stdin.flush()
def rpc(n,name,params):
    send({'id':n,'method':name,'params':params})
    deadline=time.time()+50
    while time.time()<deadline:
        s=rx.get(timeout=max(.25,deadline-time.time()))
        if s is None:raise IOError("Codex stopped")
        obj=json.loads(s)
        if 'method' in obj and 'id' in obj:
            raise RuntimeError('unexpected host action '+str(obj['method']))
        if obj.get('id')==n:
            if 'error' in obj:raise ValueError(str(obj['error'])[:220])
            return obj['result']
    raise TimeoutError(name)
result={}
try:
    init=rpc(1,'initialize',{'clientInfo':{'name':'skydive_verify','title':'Local bridge validation','version':'1.0.0'}})
    send({'method':'initialized','params':{}})
    result['codex']=sp.check_output([exe,'--version'],encoding='utf8').strip()
    res=rpc(2,'mcpServerStatus/list',{'serverName':'skydive','detail':'toolsAndAuthOnly'})
    server=next(a for a in res['data'] if a['name']=='skydive')
    result['tools']=list(server['tools'])
    print('tools',result['tools'],flush=True)
    assert set(result['tools'])=={'skydive_status','skydive_run','skydive_stop','skydive_self_test','skydive_end_task','skydive_send','skydive_result','skydive_inbox','skydive_steer','skydive_preferences','skydive_annotate','skydive_verify','skydive_notes','skydive_chain'}
    assert {'finish_on_success','save_receipt','resolve_by_title','draft_only'} <= set(server['tools']['skydive_run']['inputSchema']['properties'])
    assert 'window_title' in server['tools']['skydive_status']['inputSchema']['properties']
    assert set(server['tools']['skydive_run']['inputSchema']['required'])=={'window_title','instruction'}
    result['quick_options']=True
    skills=rpc(3,'skills/list',{'cwds':[str(root)],'forceReload':True})
    items=[s for it in skills['data'] for s in it['skills'] if s['name']=='skydive']
    result['enabled_skill']=len(items)==1 and items[0].get('enabled',True)
    print('skill',result['enabled_skill'],flush=True)
    assert result['enabled_skill']
    thread=rpc(4,'thread/start',{'cwd':str(root),'ephemeral':True})
    check=rpc(5,'mcpServer/tool/call',{'threadId':thread['thread']['id'],'server':'skydive','tool':'skydive_status','arguments':{}})
    result['temporary_thread_status']=json.loads(check['content'][0]['text'])
    assert (result['temporary_thread_status']['can_request'] or result['temporary_thread_status'].get('no_uac')) and not check.get('isError')
    assert result['temporary_thread_status']['bridge_version']=='1.13.8'
    result['no_model_turn']=True
    print('Native host status',result['temporary_thread_status'],flush=True)
    if '--live' in sys.argv:
        fixture=sp.Popen([str(root/'dist/BridgeFixture.exe')],cwd=root,encoding='utf8',stdin=sp.PIPE,stdout=sp.PIPE,creationflags=sp.CREATE_NO_WINDOW,bufsize=1)
        try:
            _,pid,title,code,expected=fixture.stdout.readline().strip().split('|')
            args=dict(target_pid=int(pid),window_title=title,instruction='Enter '+code+' in the Test code field, click Verify once and return the full new PASS label including all four letters or digits.',expected_text=expected,timeout_sec=55,allow_uac=True)
            def tool(seq,name,arguments):
                check=rpc(seq,'mcpServer/tool/call',{'threadId':thread['thread']['id'],'server':'skydive','tool':name,'arguments':arguments})
                return json.loads(check['content'][0]['text'])
            accepted=tool(6,'skydive_send',dict(args,wait_ms=0))
            print('dispatch',accepted,flush=True)
            assert 'job_id' in accepted and not accepted.get('retry_safe')
            previous=None
            finish_seen=None
            for seq in range(7,197):
                detail=tool(seq,'skydive_result',{'job_id':accepted['job_id'],'wait_ms':30000})
                pair=(detail['state'],detail.get('reply_state'))
                if pair!=previous:
                    print('poll',pair,flush=True)
                    previous=pair
                if detail.get('finished') and (not detail.get('submitted') or pair[1] in ('result','failed','question','takeover')):break
                if detail.get('finished'):
                    finish_seen=finish_seen or time.monotonic()
                    if time.monotonic()-finish_seen>6:break
                time.sleep(1)
            result['reply_match']=detail.pop('reply_text','')==expected
            print('independent label match',result['reply_match'],flush=True)
            result['native_live']={k:v for k,v in detail.items() if k!='id'}
            print('Native run',result['native_live'],flush=True)
        finally:
            fixture.stdin.write('\n');fixture.stdin.flush()
            receipt=fixture.stdout.read().strip()
            rc=fixture.wait(6)
            result['native_result']=receipt
            print(receipt,flush=True)
        assert detail.get('verified') and detail.get('helper_exited',True) and rc==0 and 'matched=True clicks=1 typed=True' in receipt
        assert result['reply_match'] and detail.get('request_matched')
finally:
    (root/'evidence'/('codex-host-live.json' if '--live' in sys.argv else 'codex-host-local.json' if extra else 'codex-host.json')).write_text(json.dumps(result,ensure_ascii=False,indent=2),encoding='utf8')
    p.stdin.close()
    try:p.wait(9)
    except sp.TimeoutExpired:
        p.terminate();p.wait(8)
