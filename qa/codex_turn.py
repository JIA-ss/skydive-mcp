"""Isolated Codex app-server protocol fixture. --live uses real, billable Skydive UI tasks."""
import queue,ctypes as ct,shutil,hashlib,datetime,tempfile
from pathlib import Path
import json,sys,os,subprocess as sp,time,threading,uuid
from http.server import BaseHTTPRequestHandler,ThreadingHTTPServer
here=Path(__file__).resolve().parent
root=here.parent
(root/'evidence').mkdir(exist_ok=True)
fixture=tempfile.TemporaryDirectory(prefix='native-',dir=root)
place=Path(fixture.name)
home=place/'home';home.mkdir()
live='--live' in sys.argv
exe=root/'dist/SkydiveMCP.exe'
report={'live':live,'model':'loopback fixture with fixed tool calls','codex':sp.check_output(['codex','--version'],encoding='utf8').strip(),'sha256':hashlib.sha256(exe.read_bytes()).hexdigest(),'mcp':[]}
desktop=None
steps=[("skydive_status",{})]
pid=0
helper=0
failure=[]
def run_args(i):
    instructions=[
      ('仅在本地测试工作台点击左侧「业务菜单」，点开「样品登记」。看到空白的样品登记表和「等待复核」立即停止，不填字段。','等待复核'),
      ('在当前样品登记表中填写样品编号 315018、批号 260718、数量 24。点「打开复核」，在它弹出的同应用「库位复核」子对话框填库位号 607，勾选「信息一致」，点「确认返回」。回主窗口看到「库位已复核」就停，不要点击完成核对。','库位已复核'),
      ('在已显示「库位已复核」的本地演练窗口点一次「完成核对」，见到「本地核对通过」立刻停止，不要重复。','本地核对通过')
    ]
    instruction,expect=instructions[i]
    return dict(instruction=instruction,expected_text=expect,window_title="样品工作台 6208",target_pid=pid,timeout_sec=70)
def recorded(k):
    records=(place/'events.txt').read_text('utf8')
    good=['|C1|entry','|C1|back|','|C1|finish|valid=True|count=1']
    return records.count(good[k])==1 and (k==2 or good[k+1] not in records)
def exited(pid):
    api=ct.windll.kernel32
    api.OpenProcess.restype=ct.c_void_p
    h=api.OpenProcess(0x100000,False,pid)
    if not h: return None
    try:return api.WaitForSingleObject(ct.c_void_p(h),0)==0
    finally:api.CloseHandle(ct.c_void_p(h))
env=dict(os.environ)
for k in list(env):
    if k.startswith(('OPENAI_','CODEX_','AZURE_OPENAI')):env.pop(k)
env['CODEX_HOME']=str(home)
env['NO_PROXY']='localhost,127.0.0.1'
turn=0
class Stub(BaseHTTPRequestHandler):
    def log_message(self,*a):pass
    def do_GET(self):
        self.send_response(200);self.send_header('Content-Type','application/json');self.end_headers()
        self.wfile.write(b'{"data":[],"models":[]}')
    def do_POST(self):
        global turn
        content=self.rfile.read(int(self.headers['Content-Length']))
        if self.headers.get('Content-Encoding')=='zstd': raise RuntimeError('compression')
        req=json.loads(content)
        if turn==0:
            print('tools',[(t['type'],t.get('name',''),[f.get('name') for f in t.get('tools',[])]) for t in req['tools'] if 'skydive' in str(t) or t.get('name')=='exec'],flush=True)
        self.send_response(200)
        self.send_header('Content-Type','text/event-stream')
        self.send_header('Cache-Control','no-cache')
        self.end_headers()
        turn+=1
        rid='resp_'+str(turn)
        def emit(what,**kwargs):
            self.wfile.write(('event: '+what+'\ndata: '+json.dumps(dict(type=what,**kwargs))+'\n\n').encode());self.wfile.flush()
        emit('response.created',response={'id':rid,'status':'in_progress'})
        if turn<=len(steps) and not failure:
            if turn>1:
                until=time.time()+4
                while time.time()<until and len(report['mcp'])<turn-1 and not failure:time.sleep(.02)
                if len(report['mcp'])<turn-1:failure.append("missing prior result")
        if turn<=len(steps) and not failure:
            name,args=steps[turn-1]
            item=dict(type='function_call',id='fc_'+str(turn),call_id='call_'+str(turn),namespace='mcp__skydive',name=name,arguments=json.dumps(args,ensure_ascii=False))
        else:
            item=dict(type='message',id='msg_'+str(turn),role='assistant',content=[{'type':'output_text','text':'done'}],phase='final_answer')
        emit('response.output_item.added',output_index=0,item=item if item['type']=='message' else dict(item,arguments=''))
        emit('response.output_item.done',output_index=0,item=item)
        emit('response.completed',response={'id':rid,'status':'completed','output':[item],'usage':{'input_tokens':12,'output_tokens':9,'total_tokens':21}})
srv=ThreadingHTTPServer(('127.0.0.1',0),Stub)
threading.Thread(target=srv.serve_forever,daemon=True).start()
config=f"""model='gpt-5.4'
model_provider='local_test'
[model_providers.local_test]
name='Protocol fixture'
base_url='http://127.0.0.1:{srv.server_port}/v1'
wire_api='responses'
requires_openai_auth=false
request_max_retries=0
stream_max_retries=0
stream_idle_timeout_ms=9000
[mcp_servers.skydive]
command='{exe}'
args=['--stdio','--allow-panel-uac','--task-uac']
env_vars=['CODEX_HOME']
enabled=true
tools.skydive_status.approval_mode='approve'
tools.skydive_run.approval_mode='approve'
tool_timeout_sec=160
[features]
apps=false
"""
(home/'config.toml').write_text(config,encoding='utf8')
proc=None
rx=queue.Queue()
def send(obj):
    proc.stdin.write(json.dumps(obj,ensure_ascii=False)+'\n');proc.stdin.flush()
def observe(a):
    global helper
    if a.get('method')!='item/completed':return
    i=a['params']['item']
    if i.get('type')!='mcpToolCall':return
    try:
        assert i['server']=='skydive' and i['status']=='completed',str(i.get('error','host error'))
        data=json.loads(i['result']['content'][0]['text'])
        result={k:v for k,v in data.items() if k not in ['id','package','pid']}
        print(i['tool'],result,flush=True)
        n=len(report['mcp'])
        assert n<len(steps) and i['tool']==steps[n][0]
        if i['tool']=='skydive_status':
            assert data['turn_identified'] and data['task_monitor_available'] and data['can_request'] and data['task_uac_enabled']
            if live and n>0:assert data['task_helper_active']==(n==4)
        else:
            assert data['verified'] and data['proof'] and data['task_helper_active'] and recorded(n-1)
            if helper==0:helper=data['helper_pid']
            assert data['helper_pid']==helper and data['helper_reused']==(n>1) and data['uac_requested']==(n==1)
        report['mcp'].append(dict(tool=i['tool'],result=result))
    except Exception as ex:
        failure.append('tool assertion: '+str(ex)[:200]);print('FAIL',failure,flush=True)
def reader():
    for line in proc.stdout:
        obj=json.loads(line)
        observe(obj)
        rx.put(obj)
    rx.put(None)
def waitfor(fn,sec):
    until=time.time()+sec
    while time.time()<until:
        a=rx.get(timeout=max(.25,until-time.time()))
        if a is None:raise RuntimeError('host stopped')
        if 'id' in a and 'method' in a:raise RuntimeError('unexpected server action '+a['method'])
        if a.get('method')=='error':print('host error',str(a.get('params'))[:300],flush=True)
        if fn(a):return a
    raise TimeoutError('host did not reply')
def rpc(num,name,p):
    send({'id':num,'method':name,'params':p})
    obj=waitfor(lambda a:a.get('id')==num,40)
    if 'error' in obj:raise ValueError(str(obj['error'])[:240])
    return obj['result']
def execute(thread):
    turn=rpc(4,'turn/start',{'threadId':thread,'input':[{'type':'text','text':'Verify the isolated local sample workflow using only its test window.','text_elements':[]}]})['turn']
    notice=waitfor(lambda a:a.get('method')=='turn/completed' and a['params']['turn']['id']==turn['id'],410)
    return notice['params']['turn']['status']
try:
    if live:
        fx=Path(os.environ['WINDIR'])/'Microsoft.NET/Framework64/v4.0.30319'
        sample=place/'SampleFlow.exe'
        sp.run([str(fx/'csc.exe'),'/nologo','/target:winexe','/optimize+','/platform:x64','/codepage:65001','/r:System.Drawing.dll','/r:System.Windows.Forms.dll','/out:'+str(sample),str(root/'qa/SampleFlow.cs')],check=True)
        desktop=sp.Popen([str(sample)],cwd=place,creationflags=sp.CREATE_NO_WINDOW)
        pid=desktop.pid
        (place/'round.txt').write_text('C1')
        start=time.time()
        while time.time()-start<7:
            if (place/'events.txt').exists() and '|C1|start|' in (place/'events.txt').read_text('utf8'):break
            time.sleep(.1)
        else:raise RuntimeError('isolated form missing')
        steps.extend([('skydive_run',run_args(i)) for i in range(3)])
    steps.append(('skydive_status',{}))
    proc=sp.Popen(['codex','app-server','--listen','stdio://'],stdin=sp.PIPE,stdout=sp.PIPE,stderr=sp.DEVNULL,encoding='utf8',bufsize=1,env=env,cwd=place,creationflags=sp.CREATE_NO_WINDOW)
    threading.Thread(target=reader,daemon=True).start()
    rpc(1,'initialize',{'clientInfo':{'name':'local_lifetime','title':'Isolated check','version':'1.1.0'}})
    send({'method':'initialized','params':{}})
    thread=rpc(2,'thread/start',{'cwd':str(place),'modelProvider':'local_test','ephemeral':False})['thread']['id']
    report['turn_completed']=execute(thread)
    finished=time.monotonic()
    print('turn state',report['turn_completed'],flush=True)
    assert not failure and report['turn_completed']=='completed' and len(report['mcp'])==len(steps),failure
    if live:
        assert helper>0
        def exists(pid):
            check=exited(pid)
            if check is not None:return not check
            return b'skydivemcp.exe' in sp.run(['tasklist.exe','/FI','PID eq '+str(pid),'/FO','CSV','/NH'],capture_output=True,creationflags=sp.CREATE_NO_WINDOW,check=True).stdout.lower()
        while time.monotonic()-finished<6 and exists(helper):time.sleep(.04)
        report['exit_observation_ms']=round(1000*(time.monotonic()-finished))
        report['no_remaining_helper']=sp.run(['tasklist.exe','/FI','PID eq '+str(helper),'/FO','CSV','/NH'],capture_output=True,creationflags=sp.CREATE_NO_WINDOW,check=True).stdout.lower().find(b'skydivemcp.exe')==-1
        assert report['no_remaining_helper']
    report['host_still_running']=proc.poll() is None
    assert report['host_still_running']
    tool=rpc(5,'mcpServer/tool/call',{'threadId':thread,'server':'skydive','tool':'skydive_status','arguments':{}})
    report['helper_after_turn']=json.loads(tool['content'][0]['text'])['task_helper_active']
    assert not report['helper_after_turn']
    report['verified']=True
    print('FINAL PASS',report.get('exit_observation_ms'),flush=True)
finally:
    if proc:
        proc.stdin.close()
        try:proc.wait(10)
        except sp.TimeoutExpired:proc.terminate();proc.wait(6)
    if desktop:
        (place/'finish.flag').touch()
        desktop.wait(6)
        report['sample_events']=(place/'events.txt').read_text('utf8').splitlines()
    report['errors']=failure
    name='native-'+('live' if live else 'status')+'-'+time.strftime('%H%M%S')+'.json'
    (root/'evidence'/name).write_text(json.dumps(report,indent=2,ensure_ascii=False),'utf8')
    srv.shutdown()
    if place.resolve().parent != root.resolve() or not place.name.startswith('native-'):
        raise ValueError("temporary directory outside project")
    for attempt in range(6):
        try:
            if place.exists():
                shutil.rmtree("\\\\?\\"+str(place.resolve()) if os.name=='nt' else str(place.resolve()))
            fixture.cleanup()
            break
        except OSError:
            if attempt==5:raise
            time.sleep(.6)
