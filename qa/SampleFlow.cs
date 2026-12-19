using System;
using System.IO;
using System.Drawing;
using System.Windows.Forms;
using System.Diagnostics;
using System.Text;
using System.Runtime.InteropServices;
using System.Collections.Generic;
class SampleFlow:Form {
  [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
  static readonly string root=AppDomain.CurrentDomain.BaseDirectory;
  string run="";
  int pid=Process.GetCurrentProcess().Id;
  bool loading=false,returned=false,done=false,working=false;
  int finished=0;
  Panel shell,formPage,home;
  Button menu,entry,open,finish;
  Label status,actionNote;
  TextBox sku,batch,qty;
  Form dialog;
  readonly DateTime deadline=DateTime.UtcNow.AddMinutes(35);
  static string FileAt(string f){return Path.Combine(root,f);}
  void Log(string evt) {
    if(loading)return;
    File.AppendAllText(FileAt("events.txt"),DateTimeOffset.Now.ToString("O")+"|"+run+"|"+evt+"\r\n",new UTF8Encoding(false));
  }
  static Color C(string c) {return ColorTranslator.FromHtml("#"+c);}
  static Font Face(int n,bool bold) {return new Font("Microsoft YaHei UI",n,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel);}
  static Label L(Control c,string text,int x,int y,int w,int h,int n,string col,bool b) {
     Label v=new Label{Text=text,Left=x,Top=y,Width=w,Height=h,Font=Face(n,b),ForeColor=C(col),TextAlign=ContentAlignment.MiddleLeft,BackColor=Color.Transparent};
     c.Controls.Add(v);return v;
  }
  static Panel P(Control c,int x,int y,int w,int h,string col) {
     Panel v=new Panel{Left=x,Top=y,Width=w,Height=h,BackColor=C(col)};c.Controls.Add(v);return v;
  }
  static Button B(Control c,string text,string id,int x,int y,int w,int h,int tab,string col) {
     Button v=new Button{Text=text,Name=id,AccessibleName=text,Left=x,Top=y,Width=w,Height=h,TabIndex=tab,Font=Face(21,true),ForeColor=Color.White,BackColor=C(col),FlatStyle=FlatStyle.Flat,Cursor=Cursors.Hand};
     v.FlatAppearance.BorderSize=0;c.Controls.Add(v);return v;
  }
  TextBox Field(Control c,string label,string id,string answer,int x,int y,int w,int tab) {
     var b=new TextBox{AccessibleName=label,Name=id,Left=x,Top=y,Width=w,TabIndex=tab,TextAlign=HorizontalAlignment.Center,BorderStyle=BorderStyle.FixedSingle,MaxLength=12,Font=Face(29,false),ForeColor=C("152F42")};
     b.Enter+=delegate{Log("focus|"+id);};
     b.TextChanged+=delegate{Log("input|"+id+"|length="+b.TextLength+"|match="+(b.Text==answer));};
     c.Controls.Add(b);return b;
  }
  bool Correct(){return sku.Text=="315018" && batch.Text=="260718" && qty.Text=="24";}
  void Reset(string key) {
     loading=true;
     if(dialog!=null&&!dialog.IsDisposed)dialog.Close();
     run=key;finished=0;returned=false;done=false;working=false;
     menu.Text="业务菜单  ▸";entry.Visible=false;formPage.Visible=false;home.Visible=true;
     sku.Clear();batch.Clear();qty.Clear();status.Text="等待复核";status.ForeColor=C("576B7A");
     actionNote.Text="仅本机演练，结果不会写入业务系统。";
     Activate();menu.Focus();Update();loading=false;
     Log("start|"+pid+"|"+Handle.ToInt64()+"|home="+home.Visible+"|closed="+!entry.Visible+"|blank="+(sku.Text+batch.Text+qty.Text=="")+"|popup="+(dialog!=null&&!dialog.IsDisposed));
  }
  void OpenReview(){
     if(working||done)return;
     Log("reviewRequest|valid="+Correct());
     if(!Correct()){status.ForeColor=C("AC422A");status.Text="请核对三个字段";return;}
     working=true;
     var f=new Form{Text="库位复核",Name="Review",ClientSize=new Size(590,444),BackColor=Color.White,
        StartPosition=FormStartPosition.CenterParent,FormBorderStyle=FormBorderStyle.FixedDialog,ShowInTaskbar=true,
        AutoScaleMode=AutoScaleMode.None,MaximizeBox=false,MinimizeBox=false,TopMost=true};
     dialog=f;
     L(f,"库位复核",35,19,420,56,30,"17314A",true);
     var sum=P(f,36,85,518,64,"EDF5F4");
     L(sum,"样品编号  "+sku.Text+"     批号  "+batch.Text+"     数量  "+qty.Text,14,9,500,46,18,"164C47",true);
     L(f,"库位号",36,178,138,51,22,"17314A",true);
     var bin=Field(f,"库位号","Bin","607",181,178,365,0);
     var box=new CheckBox{Name="Match",Text="信息一致",AccessibleName="信息一致",Left=183,Top=245,Width=330,Height=50,TabIndex=1,Font=Face(22,true),ForeColor=C("17314A")};
     f.Controls.Add(box);
     box.CheckedChanged+=delegate{Log("check|"+box.Checked);};
     var hint=L(f,"",35,300,512,32,17,"AD451D",false);
     var ret=B(f,"确认返回","Confirm",180,340,366,62,2,"067769");
     ret.Click+=delegate{
        bool valid=bin.Text=="607"&&box.Checked&&Correct();
        Log("confirm|valid="+valid);
        if(!valid){hint.Text="库位号或复核状态不正确";return;}
        returned=true;f.DialogResult=DialogResult.OK;
     };
     f.Shown+=delegate{bin.Focus();f.Update();Log("dialog|"+f.Handle.ToInt64()+"|owner="+(f.Owner==this)+"|active="+(Form.ActiveForm==f)+"|focus="+bin.Focused);};
     f.Activated+=delegate{Log("activated|dialog|"+f.Handle.ToInt64());};
     try{f.ShowDialog(this);}finally{f.Dispose();dialog=null;working=false;}
     if(returned){
        status.Text="库位已复核";status.ForeColor=C("09675A");finish.Focus();Update();
        Log("back|"+Handle.ToInt64()+"|active="+(Form.ActiveForm==this)+"|focus="+finish.Focused);
     }else Log("dialogClosed");
  }
  SampleFlow(){
     Text="样品工作台 6208";Name="SampleFlow";StartPosition=FormStartPosition.CenterScreen;
     BackColor=C("EFF3F6");WindowState=FormWindowState.Maximized;TopMost=true;AutoScaleMode=AutoScaleMode.None;MinimumSize=new Size(1030,705);
     shell=P(this,0,0,1030,652,"FFFFFF");
     Action align=delegate{shell.Left=Math.Max(0,(ClientSize.Width-shell.Width)/2);shell.Top=Math.Max(0,(ClientSize.Height-shell.Height)/2);};
     Resize+=delegate{align();};
     var side=P(shell,0,0,268,652,"17314A");
     L(side,"样品工作台",27,26,225,50,29,"FFFFFF",true);
     L(side,"本地训练环境",29,75,216,33,17,"A3C5D3",false);
     menu=B(side,"业务菜单  ▸","MenuMain",20,151,227,59,0,"26536C");
     menu.AccessibleName="业务菜单";
     entry=B(side,"样品登记","Entry",32,221,215,57,1,"087868");entry.Visible=false;
     L(side,"离线运行   ·   无业务连接",26,579,233,40,16,"B6D6DB",false);
     home=P(shell,268,0,762,652,"FFFFFF");
     L(home,"首页",54,49,635,70,36,"17314A",true);
     L(home,"样品作业",55,153,625,57,26,"0B7566",true);
     L(home,"当前没有打开的单据",55,225,638,46,22,"435970",false);
     L(home,"仅供本地操作测试，不连接任何业务系统。",55,551,640,44,17,"5F7483",false);
     formPage=P(shell,268,0,762,652,"FFFFFF");formPage.Visible=false;
     L(formPage,"样品登记",51,30,655,65,33,"17314A",true);
     L(formPage,"样品编号",54,132,185,54,22,"263E52",true);
     L(formPage,"批号",54,218,185,54,22,"263E52",true);
     L(formPage,"数量",54,304,185,54,22,"263E52",true);
     sku=Field(formPage,"样品编号","Sample","315018",239,134,450,0);
     batch=Field(formPage,"批号","Batch","260718",239,220,450,1);
     qty=Field(formPage,"数量","Quantity","24",239,306,450,2);
     open=B(formPage,"打开复核","Open",53,399,297,63,3,"2B5974");
     finish=B(formPage,"完成核对","Finish",380,399,309,63,4,"067769");
     status=L(formPage,"等待复核",54,486,645,62,26,"576B7A",true);
     actionNote=L(formPage,"仅本机演练，结果不会写入业务系统。",54,555,645,46,17,"5F7483",false);
     menu.Click+=delegate{
        if(done)return;
        entry.Visible=!entry.Visible;menu.Text=entry.Visible?"业务菜单  ▾":"业务菜单  ▸";Log(entry.Visible?"menu":"collapse");
     };
     entry.Click+=delegate{
        if(done)return;
        Log("entry");home.Visible=false;formPage.Visible=true;formPage.BringToFront();sku.Focus();Update();
     };
     open.Click+=delegate{BeginInvoke((Action)OpenReview);};
     finish.Click+=delegate{
        finished++;
        if(!returned||!Correct()){status.Text="请先打开复核";Log("finish|valid=False|count="+finished);return;}
        status.Text="本地核对通过";status.ForeColor=C("077467");done=true;
        status.Update();Log("finish|valid=True|count="+finished);
     };
     Shown+=delegate{align();Activate();menu.Focus();Update();Log("ready|"+pid+"|"+Text+"|"+Handle.ToInt64());};
     Activated+=delegate{if(run!="")Log("activated|main|"+Handle.ToInt64());};
     var timer=new System.Windows.Forms.Timer{Interval=90};
     timer.Tick+=delegate{
         if(File.Exists(FileAt("finish.flag"))||DateTime.UtcNow>deadline){if(dialog!=null)dialog.Close();Close();return;}
         if(!File.Exists(FileAt("round.txt")))return;
         string n;try{n=File.ReadAllText(FileAt("round.txt")).Trim();}catch(IOException){return;}
         if(n!=run && System.Text.RegularExpressions.Regex.IsMatch(n,"^[SC][1-3]$"))Reset(n);
     };
     timer.Start();FormClosed+=delegate{timer.Stop();Log("closed");};
  }
  [STAThread]static void Main(){SetProcessDPIAware();Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);Application.Run(new SampleFlow());}
}
