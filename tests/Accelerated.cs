using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows.Forms;
using System.Linq;
partial class MemoryProbe {
  [MethodImpl(MethodImplOptions.NoInlining)]
  static void Batch(int step) {
    var type=T("MonitorSample");
    var sample=Activator.CreateInstance(type,true);
    Set("lastReading",sample);
    for(int i=0;i<15;i++){
      type.GetField("CpuTemp",F).SetValue(sample,56.0+((step+i)%36));
      type.GetField("GpuTemp",F).SetValue(sample,43.0+((step+i)%45));
      type.GetField("CpuPower",F).SetValue(sample,15.0+((step+i)%70));
      type.GetField("GpuPower",F).SetValue(sample,22.0+((step+i)%85));
      type.GetField("Ram",F).SetValue(sample,45+((step+i)%49));
      Draw();
    }
    Set("lastReading",null);
    dead.Add(new WeakReference(sample));
    History();
  }
  internal static int Exercise(int count) {
    if(root.IndexOf(@"\tests\memory-",StringComparison.OrdinalIgnoreCase)<0 ||
      Path.GetFileName(root)!="stress" || Path.GetFileName(Application.ExecutablePath)!="Accelerated.exe")return 3;
    Thread.CurrentThread.CurrentCulture=CultureInfo.InvariantCulture;
    self.PriorityClass=ProcessPriorityClass.Idle;
    Application.EnableVisualStyles();
    Application.ThreadException+=(s,e)=>uiError=e.Exception;
    Control.CheckForIllegalCrossThreadCalls=true;
    a=Assembly.LoadFrom(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"OmenSuperHub.exe"));
    RuntimeHelpers.RunModuleConstructor(a.ManifestModule.ModuleHandle);
    program=T("Program");
    Assert(String.Equals((string)Get("MonitorRoot"),data,StringComparison.OrdinalIgnoreCase),"invalid fixture");
    using(var stats=new StreamWriter(Path.Combine(root,"stress.csv"),false)){
      stats.WriteLine("Time,Seconds,Draws,Forms,Switches,Survivors,ManagedBytes,PrivateBytes,Handles,GDI,UserObjects,Threads,CPUSeconds");
      stats.AutoFlush=true;
      watch.Restart();
      const int period=420;
      for(int n=1;n<=count;++n){
        var start=watch.ElapsedMilliseconds;
        Batch(n);
        if(n%25==0 || n==count){
          CloseOverlay(); Pump(180);
          GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
          long managed=GC.GetTotalMemory(false);
          dead.RemoveAll(w=>!w.IsAlive);
          self.Refresh();
          int gdi=GetGuiResources(self.Handle,0),user=GetGuiResources(self.Handle,1);
          stats.WriteLine(String.Join(",",DateTimeOffset.Now.ToString("o"),watch.Elapsed.TotalSeconds.ToString("F2"),
            draws,forms,refreshes,dead.Count,managed,self.PrivateMemorySize64,self.HandleCount,gdi,user,self.Threads.Count,self.TotalProcessorTime.TotalSeconds.ToString("F3")));
          Assert(dead.Count<500 && self.PrivateMemorySize64<512L*1024*1024 && self.HandleCount<4000 && gdi<1500 && user<1500,"resource guard");
          Assert(!File.Exists(Path.Combine(root,"stop.stress")),"stopped by request");
        }
        int rest=period-(int)(watch.ElapsedMilliseconds-start);
        if(rest>0) {Thread.Sleep(rest); Application.DoEvents();}
      }
    }
    File.WriteAllText(Path.Combine(root,"stress.done"),DateTime.Now.ToString("o"));
    return 0;
  }
}
class Accelerated {
  [STAThread] static int Main(string[] args) {
    try{return MemoryProbe.Exercise(int.Parse(args[0]));}
    catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
  }
}
