using System;
using System.Threading;
using System.Diagnostics;
using System.Text;
namespace SkydiveBridge {
 static class LiveFixture {
  [STAThread]static int Main(string[] args){
    Native.SetProcessDPIAware();
    Console.OutputEncoding=new UTF8Encoding(false);
    using(var d=new Demo(155)){
       Thread.Sleep(260);
       Console.WriteLine("READY|"+Process.GetCurrentProcess().Id+"|"+d.Title+"|"+d.Code+"|"+d.Marker);
       Console.Out.Flush();
       Console.ReadLine();
       Console.WriteLine("matched="+d.Accepted+" clicks="+d.Clicks+" typed="+d.Typed+" target="+d.Reached+" visible="+d.FrontCount+"/"+d.CheckCount);
       return d.Accepted&&d.Clicks==1&&d.Typed?0:1;
    }
  }
 }
}
