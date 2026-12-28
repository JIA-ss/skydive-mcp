using System;
using System.Threading;
using System.Drawing;
using System.Windows.Forms;
using System.Diagnostics;
using System.Security.Cryptography;
namespace SkydiveBridge {
 internal sealed class Demo : IDisposable {
    private Form form;
    private readonly ManualResetEvent done=new ManualResetEvent(false);
    private readonly ManualResetEvent started=new ManualResetEvent(false);
    internal volatile bool Accepted,Closed,Typed,Reached; internal volatile int CheckCount,FrontCount;
    internal volatile int Clicks;
    internal IntPtr Handle,InputHandle;
    internal bool EntryFocused(){
       return !Closed&&InputHandle!=IntPtr.Zero&&Native.GetForegroundWindow()==Handle&&
              Native.Focus()==InputHandle&&Native.IsWindowEnabled(InputHandle)&&Native.GetForegroundWindow()==Handle;
    }
    internal string Code,Title,Marker;
    internal long ClickAt,FirstTypedAt,FirstClickAt;
    private Exception problem;
    sealed class PassiveWindow:Form {
       protected override bool ShowWithoutActivation{get{return true;}}
    }
    internal Demo(int duration,bool passive=false) {
        byte[] salt=new byte[8];
        using(var gen=RandomNumberGenerator.Create()){gen.GetBytes(salt);}
        Code=(100000+BitConverter.ToUInt32(salt,0)%900000).ToString();
        Title="Bridge Check "+BitConverter.ToUInt16(salt,4).ToString("X4");
        Marker="PASS "+BitConverter.ToUInt16(salt,6).ToString("X4");
        Thread th=new Thread(new ThreadStart(delegate{
            try{Run(duration,passive);} catch(Exception ex){problem=ex;} finally{Closed=true;started.Set();done.Set();}
        }));
        th.IsBackground=true;
        th.SetApartmentState(ApartmentState.STA);
        th.Start();
        if(!started.WaitOne(4500)||problem!=null||Handle==IntPtr.Zero){Dispose();throw new ApplicationException("test_window_not_ready",problem);}
    }
    static Color C(string code){return ColorTranslator.FromHtml("#"+code);}
    static Label TextBoxLabel(Control box,string text,int x,int y,int width,int height,int points,string color,bool bold) {
       var l=new Label{Text=text,Left=x,Top=y,Width=width,Height=height,ForeColor=C(color),TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true,Font=new Font("Microsoft YaHei UI",points,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel)};
       box.Controls.Add(l);return l;
    }
    void Run(int duration,bool passive){
       form=passive?new PassiveWindow():new Form();
       form.Text=Title;form.Name="BridgeCheck";form.StartPosition=FormStartPosition.CenterScreen;
       form.BackColor=C("EDF3F7");form.Size=new Size(1060,760);form.MinimumSize=new Size(720,560);
       form.AutoScaleMode=AutoScaleMode.None;
       if(passive){form.StartPosition=FormStartPosition.Manual;form.Bounds=Screen.PrimaryScreen.WorkingArea;}
       else form.WindowState=FormWindowState.Maximized;
       form.KeyPreview=true;
       var card=new Panel{Size=new Size(666,393),BackColor=Color.White};
       form.Controls.Add(card);
       Action align=delegate {card.Left=(form.ClientSize.Width-card.Width)/2;card.Top=Math.Max(20,(form.ClientSize.Height-card.Height)/2);};
       form.Resize+=delegate{align();};
       TextBoxLabel(card,"SKYDIVE      /      "+Title.ToUpperInvariant(),46,28,560,28,15,"047867",true);
       TextBoxLabel(card,"本地操作验证    Test code",44,64,520,60,36,"17283C",true);
       TextBoxLabel(card,"Enter the test code in the field and click Verify.",46,132,592,34,18,"44576E",false);
       var input=new TextBox{Name="TestCode",AccessibleName="测试码 Test code",Location=new Point(49,203),Size=new Size(370,56),Font=new Font("Consolas",34,FontStyle.Bold,GraphicsUnit.Pixel),TextAlign=HorizontalAlignment.Center,MaxLength=12,Multiline=false,BorderStyle=BorderStyle.FixedSingle,TabIndex=0};
       var button=new Button{Name="Verify",Text="验证  Verify",Location=new Point(445,200),Size=new Size(172,52),ForeColor=Color.White,BackColor=C("047867"),TabIndex=1,FlatStyle=FlatStyle.Flat,Font=new Font("Microsoft YaHei UI",20,FontStyle.Bold,GraphicsUnit.Pixel)};
       button.FlatAppearance.BorderSize=0;
       input.MouseDown+=delegate{Reached=true;};input.TextChanged+=delegate{
           if(input.Text.Length>0)Interlocked.CompareExchange(ref FirstTypedAt,Stopwatch.GetTimestamp(),0);
           Typed=input.Text.Length>0;
       };card.Controls.Add(input);card.Controls.Add(button);
       var status=TextBoxLabel(card,"等待 Skydive 操作",46,275,560,47,23,"164E78",true);
       var hint=TextBoxLabel(card,"本地测试    ·    Esc 关闭测试窗口",46,334,560,32,16,"66788B",false);
       button.Click+=delegate{
          Interlocked.CompareExchange(ref FirstClickAt,Stopwatch.GetTimestamp(),0);
          Clicks++;
          if(input.Text.Trim()==Code){
              ClickAt=Stopwatch.GetTimestamp();
              status.Text=Marker;status.ForeColor=C("047867");
              input.Enabled=false;button.Enabled=false;
              Accepted=true;
          }else{status.Text="与本次测试码不符";status.ForeColor=C("B54A25");}
       };
       form.KeyDown+=delegate(object sender,KeyEventArgs e){if(e.KeyCode==Keys.Escape)form.Close();};
       DateTime deadline=DateTime.UtcNow.AddSeconds(duration);
       var timer=new System.Windows.Forms.Timer{Interval=400};
       timer.Tick+=delegate{
         CheckCount++;
         Point center=input.PointToScreen(new Point(input.Width/2,input.Height/2));
         if(Native.Pid(Native.WindowFromPoint(center))==Process.GetCurrentProcess().Id)FrontCount++;
         if(DateTime.UtcNow>=deadline)form.Close();
         else if(!Accepted)hint.Text="本地测试    ·    Esc 关闭测试窗口    ·    "+(int)(deadline-DateTime.UtcNow).TotalSeconds+" 秒后自动关闭";
       };
       form.Shown+=delegate{
           align();Handle=form.Handle;InputHandle=input.Handle;
           if(!passive){form.Activate();input.Focus();}
           form.Update();timer.Start();started.Set();
       };
       Application.Run(form);
       timer.Dispose();
    }
    public void Dispose(){
       try{if(form!=null&&!form.IsDisposed&&form.IsHandleCreated)form.BeginInvoke(new Action(form.Close));}catch{}
       done.WaitOne(1500);
    }
 }
}
