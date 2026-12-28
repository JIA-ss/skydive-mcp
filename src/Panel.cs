using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Runtime.InteropServices;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
namespace SkydiveBridge {
 // Entering an explicitly requested window through UI Automation can advance
 // LastInputInfo. Treat that as an activation boundary only while the exact
 // destination takes focus. No new input is permitted after the boundary.
 internal sealed class FocusTransfer {
    [DllImport("user32.dll")] static extern bool GetCursorPos(out Point position);
    readonly IntPtr source;
    readonly Point point;
    internal static Point? Position(){
       Point p;return GetCursorPos(out p)?(Point?)p:null;
    }
    readonly Point? origin;
    Point expected;
    readonly uint? initial;
    readonly Stopwatch elapsed;
    readonly bool started;
    bool resolved;
    internal string Guard="activation";
    internal FocusTransfer(IntPtr source,uint? initial,Point? origin=null,bool emptyDesktop=false){
       this.origin=origin;
       this.source=source;this.initial=initial;
       elapsed=Stopwatch.StartNew();
       started=(source!=IntPtr.Zero||emptyDesktop&&Native.DesktopState()=="no_foreground")&&initial.HasValue&&Native.GetForegroundWindow()==source&&
           Native.NormalKeys()&&GetCursorPos(out point)&&Native.InputStamp()==initial;
    }
    internal static bool CanSettle(bool started,bool transferred,bool exact,bool unmoved,bool released,
                                   long delay,uint? initial,uint? after){
       return started&&transferred&&exact&&unmoved&&released&&initial.HasValue&&after.HasValue&&
              initial!=after&&delay>=0&&delay<=220;
    }
    bool Still(IntPtr window,uint? stamp){
       Point pos;
       return Native.NormalKeys()&&Native.GetForegroundWindow()==window&&Native.IsWindowEnabled(window)&&
              Native.InputStamp()==stamp&&GetCursorPos(out pos)&&pos==expected;
    }
    // A synchronous UIA call can block before Windows starts activation.
    // A long call requires a recent unchanged sample of the original panel.
    long lastSource;
    internal void FocusPanelTarget(System.Windows.Automation.AutomationElement element){
       using(var observer=new Timer(delegate{
          try{
             long when=elapsed.ElapsedMilliseconds;
             if(Native.GetForegroundWindow()==source&&Native.NormalKeys()&&Position()==point&&Native.InputStamp()==initial)
                 Interlocked.Exchange(ref lastSource,when);
          }catch{}
       },null,0,25))element.SetFocus();
    }
    internal static long TransitionTime(long duration,long lastSource){
       return duration>=0&&duration<=2600&&lastSource>=0&&lastSource<=duration?duration-lastSource:-1;
    }
    internal static bool AllowedPoint(Point current,Point before,Point? restored){
       return current==before||restored.HasValue&&current==restored.Value;
    }
    internal bool Settle(IntPtr window,Func<bool> owns,ref uint? stamp){
       if(resolved||initial!=stamp)return false;
       resolved=true;
       uint? current=Native.InputStamp();
       Point pos;
       bool unmoved=GetCursorPos(out pos)&&AllowedPoint(pos,point,origin);
       expected=pos;
       long last=Interlocked.Read(ref lastSource);
       long delay=TransitionTime(elapsed.ElapsedMilliseconds,last);
       Guard=!started?"source":!unmoved?"pointer":delay<0||delay>220?"late":"destination";
       if(!CanSettle(started,window!=source&&window!=IntPtr.Zero,Native.GetForegroundWindow()==window,
                     unmoved,Native.NormalKeys(),delay,initial,current))return false;
       Guard="owner";
       if(!Native.ActiveDesktop()||!owns())return false;
       Guard="unstable";
       var quiet=Stopwatch.StartNew();
       do{
          if(!Still(window,current))return false;
          Thread.Sleep(12);
       }while(quiet.ElapsedMilliseconds<90);
       if(!owns()||!Native.ActiveDesktop()||!Still(window,current))return false;
       stamp=current;return true;
    }
 }
 internal static partial class Native {
    [StructLayout(LayoutKind.Sequential)]internal struct GInfo {
      internal int size,flags;internal IntPtr active,focus,capture,menu,move,caret;internal Rect cr;
    }
    [DllImport("user32.dll")]internal static extern bool GetGUIThreadInfo(uint thread,ref GInfo data);
    [DllImport("user32.dll")]internal static extern IntPtr GetAncestor(IntPtr h,int mode);
    [DllImport("user32.dll")]internal static extern IntPtr WindowFromPoint(Point p);
    [DllImport("user32.dll")]internal static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")]internal static extern short GetAsyncKeyState(int key);
    [StructLayout(LayoutKind.Explicit,Size=40)]internal struct KeyInput {
       [FieldOffset(0)]internal int type;
       [FieldOffset(8)]internal ushort vk;
       [FieldOffset(10)]internal ushort scan;
       [FieldOffset(12)]internal uint flags;
       [FieldOffset(24)]internal IntPtr extra;
       internal KeyInput(int c,bool unicode,bool up):this(){
           type=1;if(unicode)scan=(ushort)c;else vk=(ushort)c;flags=(uint)((unicode?4:0)+(up?2:0));
       }
    }
    [DllImport("user32.dll",SetLastError=true)]static extern uint SendInput(uint count,KeyInput[] input,int size);
    [DllImport("user32.dll")]static extern IntPtr GetShellWindow();
    internal static bool ShellClass(string name){
       return name=="Shell_TrayWnd"||name=="Shell_SecondaryTrayWnd"||name=="Progman"||name=="WorkerW";
    }
    internal static bool ShellSurface(IntPtr h){
       if(h==IntPtr.Zero||!ShellClass(Class(h)))return false;
       IntPtr desktop=GetShellWindow();
       return desktop!=IntPtr.Zero&&Pid(desktop)==Pid(h)&&Pid(h)>0;
    }
    [StructLayout(LayoutKind.Sequential)] struct LastInput { internal uint size,time; }
    [DllImport("user32.dll")]static extern bool GetLastInputInfo(ref LastInput input);
    internal static uint? InputStamp(){
       var v=new LastInput{size=(uint)Marshal.SizeOf(typeof(LastInput))};
       return GetLastInputInfo(ref v)?(uint?)v.time:null;
    }
    internal static bool NormalKeys(){return new[]{16,17,18,91,92,1,2}.All(k=>(GetAsyncKeyState(k)&0x8000)==0);}
    internal static IntPtr Focus(){
        var gi=new GInfo();gi.size=Marshal.SizeOf(gi);
        if(!GetGUIThreadInfo(0,ref gi))return IntPtr.Zero; return gi.focus;
    }
    internal static void Send(int pid,IntPtr hwnd,IntPtr focus,KeyInput[] seq,Action posting=null){
        if(!Compatible(pid)||!IsSkydive(pid)||!NormalKeys()||GetForegroundWindow()!=hwnd||Pid(hwnd)!=pid||Focus()!=focus||Pid(focus)!=pid||Class(focus)!="InputSiteWindowClass")
            throw new ApplicationException("focus_changed");
        if(posting!=null)posting();
        if(SendInput((uint)seq.Length,seq,40)!=(uint)seq.Length)throw new ApplicationException("input_not_confirmed");
    }
    internal static string BinName(int pid){string path;Package(pid,out path);return Path.GetFileName(path);}
    internal static bool IsSkydive(int pid){
        string path; if(Package(pid,out path)!=Family)return false;
        return path.EndsWith(@"\app\resources\skydive\Skydive.exe",StringComparison.OrdinalIgnoreCase);
    }
    internal static int ProcessId(){
       var p=Process.GetProcessesByName("Skydive").Where(x=>x.SessionId==Process.GetCurrentProcess().SessionId&&IsSkydive(x.Id)).ToArray();
       return p.Length==1?p[0].Id:0;
    }
 }
 internal partial class PanelView {
    internal int pid;
    internal IntPtr root,focus,overlay;
    internal Native.Rect bounds;
    internal bool IsFocused {
      get{return root!=IntPtr.Zero&&focus!=IntPtr.Zero&&Native.IsWindowVisible(root)&&Native.GetForegroundWindow()==root&&Native.Pid(root)==pid&&Native.Focus()==focus&&Native.Pid(focus)==pid&&Native.Class(focus)=="InputSiteWindowClass"&&Native.GetAncestor(focus,2)==root;}
    }
    // A workflow pins its Skydive process at Prepare. Avoid rediscovering
    // every process for each editor sample. Submission checks uniqueness again.
    internal static PanelView Get(int knownPid=0){
      var v=new PanelView();
      v.pid=knownPid==0?Native.ProcessId():Native.IsSkydive(knownPid)?knownPid:0;
      if(v.pid==0)return v;
      var a=Native.Windows().Where(h=>Native.Pid(h)==v.pid&&Native.IsWindowVisible(h)).ToList();
      var overlays=a.Where(h=>Native.Class(h)=="OpenAI.Skydive.Overlay").Where(h=>{Native.Rect r;Native.GetWindowRect(h,out r);return r.W>=185&&r.W<=1300&&r.H>=40&&r.H<=680;}).ToList();
      if(overlays.Count==1){
         v.overlay=overlays[0];Native.GetWindowRect(v.overlay,out v.bounds);
      }
      var front=Native.GetForegroundWindow();
      if(a.Contains(front)&&Native.Class(front)=="WinUIDesktopWin32WindowClass"){
         v.root=front;
         v.focus=Native.Focus();
      }
      return v;
    }
    internal void Text(string text){
       if(text.Length==0||text.Length>1024||text.Any(char.IsControl)||!IsFocused||!Native.IsSkydive(pid))throw new ApplicationException("draft_unsafe");
       var k=new List<Native.KeyInput>();
       foreach(char c in text){k.Add(new Native.KeyInput(c,true,false));k.Add(new Native.KeyInput(c,true,true));}
       Native.Send(pid,root,focus,k.ToArray());
    }
    internal void Key(int key,Action posting=null){
       if((key!=13&&key!=27)||!IsFocused||!Native.IsSkydive(pid))throw new ApplicationException("key_guard");
       Native.Send(pid,root,focus,new[]{new Native.KeyInput(key,false,false),new Native.KeyInput(key,false,true)},posting);
    }
 }
}
