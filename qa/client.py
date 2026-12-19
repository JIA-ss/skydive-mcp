import sys,subprocess,json,pathlib,os,threading,queue,time
root=pathlib.Path(__file__).resolve().parent.parent
exe=pathlib.Path(os.environ.get('SKYDIVE_EXE',root/'dist'/'SkydiveMCP.exe'))
class Session:
    def __init__(self):
        self.proc=subprocess.Popen([str(exe),'--stdio'],encoding='utf-8',stdin=subprocess.PIPE,stdout=subprocess.PIPE,cwd=root,creationflags=subprocess.CREATE_NO_WINDOW,bufsize=1)
        self.q=queue.Queue()
        def read():
            for s in self.proc.stdout:self.q.put(s)
            self.q.put(None)
        threading.Thread(target=read,daemon=True).start()
        r=self.call(1,'initialize',dict(protocolVersion='2025-06-18',capabilities={},clientInfo=dict(name='windows-fixture',version='1.0')))
        assert r['result']['protocolVersion']=='2025-06-18'
        self.send(None,'notifications/initialized',{})
    def send(self,i,method,params):
        data=dict(jsonrpc='2.0',method=method,params=params)
        if i is not None:data['id']=i
        self.proc.stdin.write(json.dumps(data,ensure_ascii=False)+'\n')
        self.proc.stdin.flush()
    def receive(self,limit=15):
        m=self.q.get(timeout=limit)
        if not m:raise IOError('Unexpected EOF')
        return json.loads(m)
    def call(self,i,method,params,limit=15):
        self.send(i,method,params)
        r=self.receive(limit)
        assert r['id']==i
        return r
    def tool(self,i,t,args=None,limit=15):
        r=self.call(i,'tools/call',{'name':t,'arguments':args or {}},limit)
        return json.loads(r['result']['content'][0]['text'])
    def close(self):
        self.proc.stdin.close()
        assert self.proc.wait(timeout=9)==0
if __name__=='__main__':
    (root/'evidence').mkdir(exist_ok=True)
    mode=sys.argv[1] if len(sys.argv)>1 else 'status'
    assert mode in ('status','low','proof','cancel')
    c=Session()
    try:
        tools=c.call(2,'tools/list',{})['result']['tools']
        print('MCP initialized', [n['name'] for n in tools],flush=True)
        out={'status':c.tool(3,'skydive_status')}
        if mode!='status':
            print('Starting',mode,flush=True)
            out['test']=c.tool(4,'skydive_self_test',{'timeout_sec':61,'allow_uac':mode!='low','cancel':mode=='cancel'},190)
        (root/'evidence'/(mode+'-'+time.strftime('%H%M%S')+'.json')).write_text(json.dumps(out,indent=2,ensure_ascii=False),encoding='utf8')
        print(json.dumps(out,ensure_ascii=False))
    finally:c.close()
