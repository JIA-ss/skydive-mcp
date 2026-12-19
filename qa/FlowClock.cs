using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.IO;
using System.Text;
using System.Runtime.InteropServices;

class FlowClock{
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct PE{
      public uint size,usage,pid; public IntPtr heap;public uint mod,threads,parent; public int pri; public uint flags;
      [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)]public string name;
    }
    [DllImport("kernel32.dll",SetLastError=true)]static extern IntPtr CreateToolhelp32Snapshot(uint flags,uint pid);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]static extern bool Process32FirstW(IntPtr s,ref PE pe);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]static extern bool Process32NextW(IntPtr s,ref PE pe);
    [DllImport("kernel32.dll")]static extern bool CloseHandle(IntPtr p);
    static string root=AppDomain.CurrentDomain.BaseDirectory;
    static void Note(string line){File.AppendAllText(Path.Combine(root,"observations.txt"),DateTimeOffset.Now.ToString("O")+"|"+line+"\r\n",new UTF8Encoding(false));}
    static Dictionary<uint,string> Scan(){
       var snap=CreateToolhelp32Snapshot(2,0);
       if(snap==new IntPtr(-1))return null;
       try{
        var map=new Dictionary<uint,string>();
        var p=new PE{size=(uint)Marshal.SizeOf(typeof(PE))};
        if(!Process32FirstW(snap,ref p))return null;
        do{
            string n=p.name.ToLowerInvariant();
            if(n=="skydivemcp.exe"||n=="consent.exe"||n=="sampleflow.exe")map[p.pid]=n+"|"+p.pid+"|parent="+p.parent;
        }while(Process32NextW(snap,ref p));
        return map;
       }finally{CloseHandle(snap);}
    }
    static void Main(){
      var watch=Stopwatch.StartNew();
      var old=new Dictionary<uint,string>();
      int samples=0;long last=0,maxGap=0;
      Note("begin|"+Process.GetCurrentProcess().Id);
      while(watch.Elapsed.TotalMinutes<12&&!File.Exists(Path.Combine(root,"observer.stop"))){
         var map=Scan();
         if(map!=null){
          var t=watch.ElapsedMilliseconds;
          maxGap=Math.Max(maxGap,t-last);last=t;
          foreach(var it in old)if(!map.ContainsKey(it.Key))Note("exit|"+it.Value);
          foreach(var it in map)if(!old.ContainsKey(it.Key))Note((samples==0?"baseline|":"start|")+it.Value);
          old=map;samples++;
         }
         Thread.Sleep(14);
      }
      Note("end|samples="+samples+"|max_gap_ms="+maxGap);
    }
}
