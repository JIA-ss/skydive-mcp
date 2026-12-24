using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Forms;
using D=System.Collections.Generic.Dictionary<string,object>;

namespace SkydiveBridge {
 // A local highlight is bound to one visible UI Automation element.
 // Never activate the window, capture the screen or send input to the target.
 internal sealed class Annotations:Form {
    static readonly object gate=new object();
    static Annotations visible;
    volatile bool dismissed;
    readonly Target target;
    readonly AutomationElement anchor;
    readonly string label,mode;
    readonly Stopwatch clock=Stopwatch.StartNew();
    readonly int seconds;
    readonly System.Windows.Forms.Timer tick=new System.Windows.Forms.Timer{Interval=80};
    readonly ManualResetEvent shown=new ManualResetEvent(false);
    Rectangle box;
    Rectangle note;
    bool ready;
    protected override bool ShowWithoutActivation{get{return true;}}
    protected override CreateParams CreateParams{
        get{var p=base.CreateParams;p.ExStyle|=0x080800A0;return p;}
    }
    Annotations(Target t,AutomationElement item,string kind,string text,int limit){
        target=t;anchor=item;mode=kind;label=text;seconds=limit;
        AutoScaleMode=AutoScaleMode.None;ShowInTaskbar=false;TopMost=true;FormBorderStyle=FormBorderStyle.None;
        BackColor=TransparencyKey=Color.Magenta;StartPosition=FormStartPosition.Manual;DoubleBuffered=true;
        tick.Tick+=delegate{if(!Current())Close();};
        Shown+=delegate{ready=Current();shown.Set();if(ready)tick.Start();else Close();};
        FormClosed+=delegate{tick.Dispose();lock(gate)if(visible==this)visible=null;};
    }
    bool Current(){
        try{
            if(dismissed||Server.Closing||clock.Elapsed.TotalSeconds>=seconds||!Native.ActiveDesktop()||!target.Valid()||
               Native.GetForegroundWindow()!=target.Handle||Native.Title(target.Handle)!=target.Title||
               anchor.Current.IsOffscreen||anchor.Current.IsPassword||anchor.Current.ProcessId!=target.Pid)return false;
            var r=anchor.Current.BoundingRectangle;
            var outer=AutomationElement.FromHandle(target.Handle).Current.BoundingRectangle;
            if(r.IsEmpty||r.Width<2||r.Height<2||outer.IsEmpty||!outer.Contains(r))return false;
            var b=new Rectangle((int)r.X,(int)r.Y,(int)r.Width,(int)r.Height);
            var screen=Screen.FromRectangle(b).Bounds;
            if(!screen.Contains(b))return false;
            int width=Math.Min(screen.Width-16,Math.Max(110,Math.Min(380,TextRenderer.MeasureText(label,Font).Width+32)));
            int height=TextRenderer.MeasureText(label,Font,new Size(width-22,0),TextFormatFlags.WordBreak|TextFormatFlags.NoPrefix).Height+24;
            var n=new Rectangle(Math.Max(screen.Left+8,Math.Min(b.Left,screen.Right-width-8)),
               b.Top-height-24>screen.Top?b.Top-height-20:b.Bottom+20,width,height);
            if(!screen.Contains(n))return false;
            var all=Rectangle.Union(Rectangle.Inflate(b,7,7),n);
            b.Offset(-all.Left,-all.Top);n.Offset(-all.Left,-all.Top);
            if(Bounds!=all||box!=b||note!=n){Bounds=all;box=b;note=n;Invalidate();}
            return true;
        }catch{return false;}
    }
    protected override void OnPaint(PaintEventArgs e){
        var g=e.Graphics;
        using(var accent=new Pen(Color.FromArgb(0,178,147),4))
        using(var bg=new SolidBrush(Color.FromArgb(20,36,49))){
            g.FillRectangle(bg,note);
            if(mode=="outline")g.DrawRectangle(accent,Rectangle.Inflate(box,3,3));
            if(mode=="point"){
                int x=box.Left+Math.Min(20,box.Width/2);
                bool top=note.Bottom<box.Top;
                accent.EndCap=LineCap.ArrowAnchor;
                g.DrawLine(accent,Math.Max(note.Left+4,Math.Min(x,note.Right-4)),top?note.Bottom:note.Top,x,top?box.Top:box.Bottom);
            }
            TextRenderer.DrawText(g,label,Font,Rectangle.Inflate(note,-10,-6),Color.White,
                TextFormatFlags.WordBreak|TextFormatFlags.NoPrefix|TextFormatFlags.VerticalCenter);
        }
    }
    internal static void Clear(){lock(gate){if(visible!=null)visible.dismissed=true;visible=null;}}
    internal static D Call(D args){
        string mode=Json.Str(args,"mode");
        if(mode=="clear"){Clear();return new D{{"ok",true},{"state","dismiss_requested"}};}
        if(mode!="point"&&mode!="outline"&&mode!="note")throw new ApplicationException("invalid_mode");
        var q=Requested.Parse("skydive_send",new D{{"window_title",Json.Str(args,"window_title")},{"target_pid",Json.Get(args,"target_pid")},
           {"instruction",Json.Str(args,"label")},{"expected_text",Json.Str(args,"anchor")}});
        if(q.Action.Length>100)throw new ApplicationException("invalid_label");
        int ttl=Json.Number(args,"seconds",15,2,60);
        if(!Native.ActiveDesktop())throw new ApplicationException("desktop_unavailable");
        var t=new Target(q){CheckUniqueTitle=true};
        if(!Native.ActiveDesktop()||Native.GetForegroundWindow()!=t.Handle||!t.ReadyToSend())throw new ApplicationException("target_not_ready");
        var anchor=Target.Find(t.Handle,q.Expected,true);
        if(anchor==null)throw new ApplicationException("anchor_missing_or_ambiguous");
        Clear();
        Annotations view=null;
        var loaded=new ManualResetEvent(false);
        var thread=new Thread(new ThreadStart(delegate{
            try{
                using(var v=new Annotations(t,anchor,mode,q.Action,ttl)){
                    view=v;lock(gate)visible=v;
                    loaded.Set();
                    if(v.Current())Application.Run(v);
                    else v.shown.Set();
                }
            }catch{if(view!=null)view.shown.Set();}
            finally{loaded.Set();lock(gate)if(visible==view)visible=null;}
        }));
        thread.IsBackground=true;thread.SetApartmentState(ApartmentState.STA);thread.Start();
        if(!loaded.WaitOne(1200)||view==null||!view.shown.WaitOne(1300)||!view.ready){
            if(view!=null)view.dismissed=true;
            throw new ApplicationException("annotation_unavailable");
        }
        return new D{{"ok",true},{"state","shown"},{"seconds",ttl},{"source","local_overlay"}};
    }
 }
}