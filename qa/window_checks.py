"""Local MCP checks using disposable, non-activating WinForms test windows. No input injection."""
from client import Session,root
import subprocess as sp
import pathlib, os, tempfile, json, uuid
fixture = r'''
using System;
using System.Threading;
using System.Windows.Forms;
class Dialog : Form {
 protected override bool ShowWithoutActivation {get{return true;}}
 public Dialog(string id){
    Text=id;
    ShowInTaskbar=false;
    Width=180; Height=68;
    FormBorderStyle=FormBorderStyle.FixedToolWindow;
    StartPosition=FormStartPosition.Manual;
    Left=4;Top=4;
 }
 [STAThread] static int Main(string[] args) {
   string name=args[0];
   var a=new Dialog(name);var b=new Dialog(name);
   var timer=new System.Windows.Forms.Timer();timer.Interval=30000;
   timer.Tick+=delegate{Application.Exit();};timer.Start();
   a.Shown+=delegate{
     var worker=new Thread(new ThreadStart(delegate{
       Console.WriteLine("ready");Console.Out.Flush();
       string key;
       while((key=Console.ReadLine())!=null){
          string action=key;
          a.Invoke((Action)delegate{
             if(action=="double"){b.Show();}
             if(action=="min"){b.Hide();a.WindowState=FormWindowState.Minimized;}
             if(action=="gone"){a.Hide();}
          });
          Console.WriteLine("done");Console.Out.Flush();
       }
       Application.Exit();
     }));worker.IsBackground=true;worker.Start();
   };
   Application.Run(a);return 0;
 }
}'''
passes=[]
def check(desc,test):
    assert test,desc
    passes.append(desc)
    print("PASS",desc)
with tempfile.TemporaryDirectory(dir=root,prefix="windowtest-") as tmp:
    temp=pathlib.Path(tmp)
    (temp/'VerifyTarget.cs').write_text(fixture,'utf8')
    exe=temp/'VerifyTarget.exe'
    fx=pathlib.Path(os.environ['WINDIR'])/'Microsoft.NET/Framework64/v4.0.30319'
    sp.run([str(fx/'csc.exe'),'/nologo','/r:System.Windows.Forms.dll','/r:System.Drawing.dll','/out:'+str(exe),str(temp/'VerifyTarget.cs')],check=True)
    key='Lookup '+uuid.uuid4().hex[:13]
    c=Session()
    f=None
    try:
        def status(n,title=None):
            return c.tool(n,'skydive_status',{} if title is None else {'window_title':title})
        def refused(r):
            return 'target_pid' not in r and not r['can_request'] and r['target_state']!='matched'
        def change(k):
            f.stdin.write(k+'\n');f.stdin.flush()
            assert f.stdout.readline().strip()=='done'
        def direct(n,**kwargs):
            opts=dict(window_title=key,instruction='Check the test title only and stop',expected_text=key,resolve_by_title=True,allow_uac=False)
            opts.update(kwargs)
            opts={k:v for k,v in opts.items() if v is not None}
            response=c.tool(n,'skydive_run',opts)
            assert not response.get('submitted') and not response.get('uac_requested') and not response.get('verified') and not response.get('draft_possible'),response
            return response
        pre=status(2)
        check("status without title remains available",pre['bridge_version']=='1.13.1' and 'target_pid' not in pre)
        check('missing target',refused(status(3,key)))
        check('sensitive window title',status(4,'password')['target_state']=='sensitive_or_high_risk_request')
        check('multiline title',status(5,'one\ntwo')['target_state']=='invalid_text')
        check("title option is a boolean",'error' in c.call(30,'tools/call',dict(name='skydive_run',arguments={'window_title':key,'instruction':'inspect','resolve_by_title':'1'})))
        check('explicit mode is required',direct(31,resolve_by_title=None)['state']=='invalid_target_pid')
        check('flag off still checks PID',direct(32,resolve_by_title=False)['state']=='invalid_target_pid')
        check('no implicit acceptance condition',direct(33,expected_text=None)['state']=='expected_text_required')
        check('draft flag must be boolean','error' in c.call(330,'tools/call',dict(name='skydive_run',arguments={'draft_only':'true'})))
        form=direct(331,draft_only=True,expected_text=None,timeout_sec=120)
        check('draft lookup still needs a unique visible window',form['state']=='target_not_unique_or_hidden')
        check('draft length remains bounded',direct(332,draft_only=True,instruction='A'*401)['state']=='invalid_text')
        check('draft time remains bounded',direct(333,draft_only=True,timeout_sec=121)['state']=='invalid_timeout_sec')
        check('empty expected text disallowed',direct(34,expected_text=' ')['state']=='invalid_text')
        check('conflicting PID not allowed',direct(35,target_pid=999)['state']=='conflicting_target_selectors')
        check('no multiline actions',direct(36,instruction='one'+chr(10)+'two')['state']=='invalid_text')
        check('sensitive action refused before lookup',direct(37,instruction='enter password')['state']=='sensitive_or_high_risk_request')
        check('timeout enforced before lookup',direct(38,timeout_sec=91)['state']=='invalid_timeout_sec')
        absent=direct(39)
        check('no match refuses inline execution',absent['state']=='target_not_unique_or_hidden' and absent['preflight_ms']>=0 and absent['target_state']==absent['state'] and 'target_pid' not in absent)
        check('check completed before returning',absent['wall_ms']>=absent['preflight_ms'] and 'preflight_state' in absent)
        f=sp.Popen([str(exe),key],cwd=temp,stdin=sp.PIPE,stdout=sp.PIPE,encoding='utf8',creationflags=sp.CREATE_NO_WINDOW)
        assert f.stdout.readline().strip()=='ready'
        result=status(6,key)
        check('unique visible window',result.get('target_pid')==f.pid and result['target_state']=='matched')
        check('case-sensitive exact title',refused(status(7,key.lower())))
        check('no wildcard matches',refused(status(8,key[:-2]+'*')))
        check('window title not returned',key not in json.dumps(result))
        check('inline wildcard refused',direct(42,window_title=key[:-1]+'*')['state']=='target_not_unique_or_hidden')
        check('inline exact-case required',direct(43,window_title=key.upper())['state']=='target_not_unique_or_hidden')
        # The normal test launcher does not permit prompts. Exercise the matched
        # but incompatible integrity-level path only on hosts where it applies.
        if pre['state']=='integrity_mismatch':
            matched=direct(44)
            check('inline preflight enforces permission without prompting',matched['state']=='integrity_mismatch' and matched['target_pid']==f.pid and matched['target_state']=='matched')
        change('double')
        check('two visible matches refused',refused(status(9,key)))
        check('inline duplicate rejected',direct(45)['state']=='target_not_unique_or_hidden')
        check('duplicate refused even without a receipt',direct(334,draft_only=True,expected_text=None)['state']=='target_not_unique_or_hidden')
        change('min')
        check('minimized refused',refused(status(10,key)))
        check('inline minimized rejected',direct(46)['state']=='target_not_unique_or_hidden')
        change('gone')
        check('hidden refused',refused(status(11,key)))
        check('inline hidden rejected',direct(47)['state']=='target_not_unique_or_hidden')
    finally:
        if f:
            f.stdin.close(); f.wait(9)
        c.close()
print(len(passes),'window checks passed')
