using System;
using System.Diagnostics;
using System.IO;
using System.Windows.Forms;
using System.Reflection;
using System.Threading;
using System.Runtime.CompilerServices;
class BadFrame {
  const BindingFlags F=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
  static Type program;
  static object Get(string n){return program.GetField(n,F).GetValue(null);}
  static void Set(string n,object value){program.GetField(n,F).SetValue(null,value);}
  static void Call(string name){program.GetMethod(name,F).Invoke(null,null);}
  static void Pump(int ms){var w=Stopwatch.StartNew();while(w.ElapsedMilliseconds<ms){Application.DoEvents();Thread.Sleep(10);}}
  static void Check(bool ok,string n){if(!ok)throw new Exception(n);}
  static void Send(string data) {
    ((StreamWriter)Get("hwMonitorIn")).WriteLine(data);
    Pump(300);
    Call("QueryHardware");
    Console.WriteLine("raw="+Get("rawTempCPU")+" / "+Get("rawTempGPU")+" filtered="+Get("smoothedCPUTemp")+" / "+Get("smoothedGPUTemp"));
  }
  [STAThread]static int Main(string[] args){
    if(args.Length==1 && args[0]=="--hwmonitor") {
      for(int i=0;i<3;i++)if(Console.ReadLine()==null)return 2;
      string line;
      while((line=Console.ReadLine())!=null){Console.WriteLine(line);Console.Out.Flush();}
      return 0;
    }
    if(Path.GetFileName(Application.ExecutablePath)!="BadFrame.exe")return 3;
    try {
      var a=Assembly.LoadFrom(args[0]);
      RuntimeHelpers.RunModuleConstructor(a.ManifestModule.ModuleHandle);
      program=a.GetType("OmenSuperHub.Program",true);
      Set("monitorCPU",true); Set("monitorGPU",true);
      Set("autoFanProtect","off");Set("monitorFan",false);Set("dataLocalize","off");
      Set("uiContext",new WindowsFormsSynchronizationContext());
      Call("StartHardwareMonitor");
      Pump(500);
      Check(((Process)Get("hwMonitorProcess")).ProcessName=="BadFrame","uncontrolled reader");
      Send("64;35;51;26;1;4500;2200");
      Check((bool)Get("cpuTempReady") && (bool)Get("gpuTempReady"),"no initial sample");
      Send("NaN;35;NaN;26;1;4500;2200");
      Send("66;38;54;30;1;4520;2210");
      foreach(string field in new[]{"smoothedCPUTemp","smoothedGPUTemp"}) {
        float t=(float)Get(field);
        Check(t>45 && t<70,"nonfinite input contaminated "+field);
      }
      Send("999;35;-5;30;1;4520;2240");
      Check((float)Get("rawTempCPU")<=125 && (float)Get("rawTempGPU")>0,"invalid temperature accepted");
      Send("60;30;49;20;broken;4400;2220");
      Check((float)Get("rawTempCPU")!=60,"malformed row applied");
      Send("70;30;55;31;1");
      Check((float)Get("rawTempCPU")==70 && (float)Get("rawTempGPU")==55,"legacy frame lost");
      Console.WriteLine("PASS bad frames and recovery");
      return 0;
    } catch(Exception ex){Console.WriteLine(ex);return 1;}
    finally {if(program!=null){Set("monitorClosing",true);Call("StopHardwareMonitor");}}
  }
}
