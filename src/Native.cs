using System;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;
using System.IO;

namespace SkydiveBridge {
 internal static partial class Native {
    internal const string Family = "OpenAI.Codex_2p2nqsd0c76g0";
    internal const string Aumid = Family+"!Skydive";
    internal delegate bool EnumProc(IntPtr hwnd,IntPtr param);
    [DllImport("user32.dll")] internal static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc proc,IntPtr data);
    [DllImport("user32.dll")] internal static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] internal static extern bool IsWindowEnabled(IntPtr h);
    [DllImport("user32.dll")] internal static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] internal static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(IntPtr h,out uint id);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] internal static extern int GetClassName(IntPtr h,StringBuilder sb,int n);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] internal static extern int GetWindowText(IntPtr h,StringBuilder sb,int n);
    [DllImport("user32.dll")] internal static extern bool GetWindowRect(IntPtr h,out Rect rc);
    [DllImport("kernel32.dll",SetLastError=true)] static extern IntPtr OpenProcess(int rights,bool inherit,int process);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern int GetPackageFamilyName(IntPtr h,ref int len,StringBuilder buffer);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h,int flags,StringBuilder buf,ref int len);
    [StructLayout(LayoutKind.Sequential)]internal struct Rect {public int L,T,R,B; public int W {get{return R-L;}}public int H{get{return B-T;}}}
    internal static string Package(int pid,out string exe) {
        exe="";
        IntPtr h=OpenProcess(0x1000,false,pid);
        if(h==IntPtr.Zero)return "ERR"+Marshal.GetLastWin32Error();
        try{
            var sb=new StringBuilder(2048); int count=sb.Capacity;
            if(QueryFullProcessImageName(h,0,sb,ref count))exe=sb.ToString();
            sb.Length=0;count=sb.Capacity;
            int hr=GetPackageFamilyName(h,ref count,sb);
            return hr==0?sb.ToString():"PKG"+hr;
        } finally{ CloseHandle(h); }
    }
    internal static List<IntPtr> Windows() {
        List<IntPtr> windows=new List<IntPtr>();
        EnumWindows(delegate(IntPtr h,IntPtr p){windows.Add(h);return true;},IntPtr.Zero);
        return windows;
    }
    internal static int Pid(IntPtr h){uint id;GetWindowThreadProcessId(h,out id);return (int)id;}
    internal static string Class(IntPtr h){var b=new StringBuilder(512);GetClassName(h,b,b.Capacity);return b.ToString();}
    internal static string Title(IntPtr h){var b=new StringBuilder(512);GetWindowText(h,b,b.Capacity);return b.ToString();}
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern IntPtr GetThreadDesktop(uint thread);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern bool GetUserObjectInformation(IntPtr obj,int index,out int data,int size,out int needed);
    [DllImport("wtsapi32.dll",CharSet=CharSet.Unicode)] static extern bool WTSQuerySessionInformation(IntPtr server,int session,int query,out IntPtr data,out int size);
    [DllImport("wtsapi32.dll")] static extern void WTSFreeMemory(IntPtr data);
    // The foreground window can briefly disappear as the native panel collapses.
    // This does not identify the input desktop, or distinguish a disconnected session.
    // WIN32 WTSINFOEXW has an eight-byte-aligned union on x64. Read only the
    // level and session state prefix. Never copy the identifying strings.
    [StructLayout(LayoutKind.Explicit,Size=20)] struct SessionInfo {
       [FieldOffset(0)] internal int Level;
       [FieldOffset(8)] internal int Id;
       [FieldOffset(12)] internal int State;
       [FieldOffset(16)] internal int Flags;
    }
    internal static bool UnlockedSession(int level,int owner,int current,int state,int flags){
       return level==1&&owner==current&&current>0&&state==0&&flags==1;
    }
    internal static string DesktopState(){
        try{
           IntPtr desk=GetThreadDesktop(GetCurrentThreadId());
           const int UoiIo=6,WtsSessionInfoEx=25,WtsCurrentSession=-1;
           int receiving,size;
           if(desk==IntPtr.Zero||!GetUserObjectInformation(desk,UoiIo,out receiving,4,out size)||size!=4)return "unknown";
           if(receiving==0)return "inactive_desktop";
           IntPtr h=GetForegroundWindow();
           if(h==IntPtr.Zero){
              IntPtr buf;
              if(!WTSQuerySessionInformation(IntPtr.Zero,WtsCurrentSession,WtsSessionInfoEx,out buf,out size))return "unknown";
              try{
                 if(buf==IntPtr.Zero||size<Marshal.SizeOf(typeof(SessionInfo)))return "unknown";
                 var info=(SessionInfo)Marshal.PtrToStructure(buf,typeof(SessionInfo));
                 using(var process=Process.GetCurrentProcess())
                    return UnlockedSession(info.Level,info.Id,process.SessionId,info.State,info.Flags)?"no_foreground":"session_inactive";
              }
              finally{if(buf!=IntPtr.Zero)WTSFreeMemory(buf);}
           }
           string n=BinName(Pid(h));
           if(String.IsNullOrEmpty(n))return "unknown";
           return n.Equals("LockApp.exe",StringComparison.OrdinalIgnoreCase)||n.Equals("LogonUI.exe",StringComparison.OrdinalIgnoreCase)||
                  n.Equals("consent.exe",StringComparison.OrdinalIgnoreCase)?"protected":"foreground";
        }
        catch{return "unknown";}
    }
    internal static bool Interactive(string state){return state=="foreground"||state=="no_foreground";}
    internal static bool ActiveDesktop(){return Interactive(DesktopState());}
    [ComImport, Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C")]
    class AppManager {}
    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("2e941141-7f97-4756-ba1d-9decde894a3d")]
    interface IAppManager {
        [PreserveSig] int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string id,[MarshalAs(UnmanagedType.LPWStr)] string args,uint flags,out uint pid);
    }
    internal static int Launch(){
        if(!ActiveDesktop())throw new ApplicationException("desktop_not_available");
        var manager=(IAppManager)new AppManager();
        try{uint pid; int hr=manager.ActivateApplication(Aumid,null,0,out pid);if(hr<0)Marshal.ThrowExceptionForHR(hr);return (int)pid;}
        finally { Marshal.FinalReleaseComObject(manager); }
    }
 }
}
