using System;
using System.Diagnostics;
using System.Reflection;
using System.IO;
using System.Threading;
using System.Windows.Forms;
class ReaderRecovery {
  const BindingFlags F=BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public;
  static Type program;
  static object Get(string name){return program.GetField(name,F).GetValue(null);}
  static void Set(string name,object value){program.GetField(name,F).SetValue(null,value);}
  static void Call(string name){program.GetMethod(name,F).Invoke(null,null);}
  static void Pump(int ms){
    var clock=Stopwatch.StartNew();
    while(clock.ElapsedMilliseconds<ms){Application.DoEvents();Thread.Sleep(30);}
  }
  static void Check(bool b,string message){if(!b)throw new Exception(message);}
  [STAThread] static int Main(string[] args) {
    if(args.Length==1 && args[0]=="--hwmonitor"){
      for(int i=0;i<3;i++) if(Console.ReadLine()==null)return 2;
      Console.WriteLine("64.0;33.5;53.0;32.5;1;4800;2450");
      Console.Out.Flush();
      Thread.Sleep(42000);
      return 0;
    }
    if(Path.GetFileName(Application.ExecutablePath)!="ReaderRecovery.exe")return 3;
    try {
      var assembly=Assembly.LoadFrom(args[0]);
      System.Runtime.CompilerServices.RuntimeHelpers.RunModuleConstructor(assembly.ManifestModule.ModuleHandle);
      program=assembly.GetType("OmenSuperHub.Program",true);
      string root=(string)Get("MonitorRoot");
      Check(root.StartsWith(Path.GetFullPath("tests")+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase),"bad test path");
      Set("uiContext",new WindowsFormsSynchronizationContext());
      Set("monitorCPU",true);Set("monitorGPU",false); Set("floatingBar","off");
      Set("autoFanProtect","off");
      Call("StartHardwareMonitor");
      Call("StartIntegratedMonitor");
      Pump(2800);
      var first=(Process)Get("hwMonitorProcess");
      Check(first.ProcessName=="ReaderRecovery" && (bool)Get("cpuTempReady"),"reader startup");
      string path=Path.Combine(root,"metrics.json");
      Check(File.ReadAllText(path).Contains("\"cpu_power\":33.5"),"first sample");
      Console.WriteLine("PASS: simulated child published a valid reading");
      Set("publishingPaused",true);
      Pump(300);
      string paused=File.ReadAllText(path);
      Pump(1800);
      Check(File.ReadAllText(path)==paused && !first.HasExited,"pause changed output or stopped reader");
      Set("publishingPaused",false);
      Pump(2500);
      Check(File.ReadAllText(path)!=paused,"publish did not resume");
      Console.WriteLine("PASS: output pause and resume left the OSH reader running");
      Check(File.ReadAllText(path).Contains("\"cpu_power\":null"),"stale frame exported");
      Console.WriteLine("PASS: stopped stream no longer reported");
      Pump(19900);
      var second=(Process)Get("hwMonitorProcess");
      Check(!object.ReferenceEquals(first,second) && !second.HasExited && second.ProcessName=="ReaderRecovery","no restart");
      Check(File.ReadAllText(path).Contains("\"cpu_power\":33.5"),"no fresh frame after recovery");
      Console.WriteLine("PASS: watchdog restarted stalled child");
      second.Kill();
      Pump(900);
      Check(!(bool)Get("cpuTempReady"),"stale control input");
      Pump(4000);
      var third=(Process)Get("hwMonitorProcess");
      Check(third!=second && !third.HasExited && (bool)Get("cpuTempReady"),"crash recovery");
      Console.WriteLine("PASS: simulated crash recovered");
      Call("StopHardwareMonitor"); Pump(3900);
      Check(third.HasExited && Get("hwMonitorProcess")==third,"unrequested restart");
      Console.WriteLine("PASS: intentional stop did not restart");
      return 0;
    } catch(Exception e){Console.Error.WriteLine(e);return 1;}
    finally{
      if(program!=null) {
        Set("monitorClosing",true);
        Call("StopHardwareMonitor");Call("StopIntegratedMonitor");
      }
    }
  }
}

