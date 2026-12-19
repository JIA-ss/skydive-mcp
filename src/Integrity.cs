using System;
using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Collections.Generic;
using System.IO;

namespace SkydiveBridge {
 internal static partial class Native {
    [DllImport("advapi32.dll")] static extern bool OpenProcessToken(IntPtr h,int rights,out IntPtr t);
    [DllImport("advapi32.dll")] static extern bool GetTokenInformation(IntPtr t,int what,IntPtr data,int count,out int len);
    [DllImport("advapi32.dll")] static extern IntPtr GetSidSubAuthority(IntPtr sid,int pos);
    internal static int Level(int pid){
        if(pid==0)return -1;
        var h=OpenProcess(0x1000,false,pid); if(h==IntPtr.Zero)return -1;
        IntPtr t=IntPtr.Zero,b=IntPtr.Zero;
        try{
           if(!OpenProcessToken(h,8,out t))return -1;
           int bytes; b=Marshal.AllocHGlobal(1024);
           if(!GetTokenInformation(t,25,b,1024,out bytes))return -1;
           var sid=Marshal.ReadIntPtr(b);
           return Marshal.ReadInt32(GetSidSubAuthority(sid,0));
        }finally{if(b!=IntPtr.Zero)Marshal.FreeHGlobal(b);if(t!=IntPtr.Zero)CloseHandle(t);CloseHandle(h);}
    }
    internal static int Mine {get{return Level(Process.GetCurrentProcess().Id);}}
    internal static bool Compatible(int pid){int user=Mine;int dest=Level(pid);return user>=0&&dest>=0&&user>=dest;}
    internal static string Release(int pid){
       try{
          string path;if(Package(pid,out path)!=Family)return "";
          return Directory.GetParent(path).Parent.Parent.Parent.Name;
       }catch{return "";}
    }
    internal static bool IsInstalled(){
       var alias=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),@"Microsoft\WindowsApps\openai-skydive-taskbar.exe");
       return File.Exists(alias)||ProcessId()!=0;
    }
 }
}
