using System;
using System.Threading;
using System.Diagnostics;
using System.Text;
namespace SkydiveBridge {
 static class LiveFixture {
  [STAThread]static int Main(string[] args){
    Native.SetProcessDPIAware();
    Console.OutputEncoding=new UTF8Encoding(false);
    using(var d=new Demo(155,Array.IndexOf(args,"--passive")>=0)){
       Thread.Sleep(260);
       var ready=Stopwatch.GetTimestamp();
       Console.WriteLine("READY|"+Process.GetCurrentProcess().Id+"|"+d.Title+"|"+d.Code+"|"+d.Marker);
       Console.Out.Flush();
       Console.ReadLine();
       Console.WriteLine("matched="+d.Accepted+" clicks="+d.Clicks+" typed="+d.Typed+" target="+d.Reached+" visible="+d.FrontCount+"/"+d.CheckCount+
           " first_input_ms="+(d.FirstTypedAt>0?(d.FirstTypedAt-ready)*1000/Stopwatch.Frequency:-1)+
           " verified_click_ms="+(d.ClickAt>0?(d.ClickAt-ready)*1000/Stopwatch.Frequency:-1));
       return d.Accepted&&d.Clicks==1&&d.Typed?0:1;
    }
  }
 }
}
