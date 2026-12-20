using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Win32;
using System.Linq;
class WakeProbe {
  const BindingFlags F=BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public;
  static Type p;
  static string metrics;
  static int configCalls;
  static int uiThread;
  static Exception uiError;
  static object Get(string name){return p.GetField(name,F).GetValue(null);}
  static void Set(string name,object value){p.GetField(name,F).SetValue(null,value);}
  static object Call(string name,params object[] args){return p.GetMethod(name,F).Invoke(null,args);}
  static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
  static void Pump(int ms){
    var clock=Stopwatch.StartNew();
    do{Application.DoEvents();Thread.Sleep(10);if(uiError!=null)throw uiError;}while(clock.ElapsedMilliseconds<ms);
  }
  static void Suspend(){Call("OnPowerChange",null,new PowerModeChangedEventArgs(PowerModes.Suspend));}
  // Call only the monitor event handler. Never invoke the firmware resume code.
  static void Resume(){Call("MonitorPowerChanged",PowerModes.Resume);}
  static void Advance(int epoch){
    Call("AdvanceResumeRestore",epoch,(Action)(()=>{Check(Thread.CurrentThread.ManagedThreadId==uiThread,"restore off UI thread");configCalls++;}));
  }
  static Process Child(){return (Process)Get("hwMonitorProcess");}
  static void Frame(string row){var w=(StreamWriter)Get("hwMonitorIn"); w.WriteLine(row);w.Flush();Pump(130);}
  static bool Ready(){return (bool)Get("cpuTempReady");}
  static void Sample(){Call("SampleMonitor",new object[]{null});Pump(160);}
  static string Json(){return File.ReadAllText(metrics);}
  static int Main(string[] args){
    if(args.Length==1 && args[0]=="--hwmonitor"){
      for(int k=0;k<3;k++)if(Console.ReadLine()==null)return 3;
      string row;
      while((row=Console.ReadLine())!=null){Console.WriteLine(row);Console.Out.Flush();}
      return 0;
    }
    if(Path.GetFileName(Application.ExecutablePath)!="WakeProbe.exe")return 4;
    string root=Directory.GetParent(AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\')).FullName;
    Check(root.IndexOf(@"\tests\game-wake-",StringComparison.OrdinalIgnoreCase)>=0,"isolation");
    bool started=false;
    try{
      uiThread=Thread.CurrentThread.ManagedThreadId;
      Application.ThreadException+=(o,e)=>uiError=e.Exception;
      var a=Assembly.LoadFrom(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"OmenSuperHub.exe"));
      RuntimeHelpers.RunModuleConstructor(a.ManifestModule.ModuleHandle);
      p=a.GetType("OmenSuperHub.Program",true);
      string data=(string)Get("MonitorRoot");
      Check(data==Path.Combine(root,"OmenMonitor"),"bad data path");metrics=Path.Combine(data,"metrics.json");
      Set("uiContext",new WindowsFormsSynchronizationContext());
      Set("monitorCPU",true);Set("monitorGPU",false);Set("monitorFan",false);
      Set("floatingBar","off");Set("autoFanProtect","off");Set("dataLocalize","off");
      Set("currentPreset","PresetCustom3");
      Call("StartIntegratedMonitor");started=true;
      ((IDisposable)Get("fallbackPower")).Dispose();
      ((System.Threading.Timer)Get("writerTimer")).Change(Timeout.Infinite,Timeout.Infinite);
      Set("monitorGPU",true);
      Call("StartHardwareMonitor");
      Pump(450);
      var first=Child();Check(first.ProcessName=="WakeProbe","not fake reader");
      string hot="84;65;73;81;1;4800;2300",cool="54;14;42;8;1;2400;1300";
      Frame(hot);Sample();Check(Ready() && Json().Contains("\"cpu_temp\":84.0"),"startup");
      string before=Json(); Suspend(); Pump(100);
      bool old=Ready() || Get("lastFrame")!=null || Get("lastReading")!=null;
      Frame(hot);Sample();
      Console.WriteLine("Suspended: stale cache="+old+"; output changed="+(before!=Json())+"; accepted late sample="+Ready());
      Check(!old && !Ready() && before==Json(),"suspend did not freeze and discard old samples");
      Check(p.GetMethod("MonitorPowerChanged",F)!=null,"missing safe monitor-only branch");
      Set("childStarted",-600000L);
      Resume();Pump(80);Sample();
      Check(first==Child() && !first.HasExited && !Ready() && Json().Contains("\"cpu_temp\":null") && Json().Contains("\"gpu_power\":null"),"resume before first frame");
      Frame(cool);Sample();
      Check(Ready() && Json().Contains("\"cpu_temp\":54.0") && Json().Contains("\"gpu_temp\":42.0") && Json().Contains("\"cpu_power\":14.0"),"mixed or stale first frame");
      Console.WriteLine("PASS old cache cleared, new watchdog grace, fresh smoothing after resume");
      int epoch=(int)Get("powerEpoch");
      Advance(epoch);Advance(epoch);Check(configCalls==0,"early restore");
      Advance(epoch);Suspend();Resume();Pump(120);
      Check(configCalls==0,"outdated restore from earlier wake");
      Advance(epoch);int next=(int)Get("powerEpoch");
      Check((int)Get("countRestore")==3 && next!=epoch,"old timer consumed new wake");
      var all=Enumerable.Range(0,12).Select(i=>new Thread(()=>Advance(next))).ToArray();
      foreach(var t in all)t.Start();foreach(var t in all)t.Join();
      Pump(100);Check(configCalls==1,"multiple or lost restore");
      Console.WriteLine("PASS rapid sleep/wake suppressed stale restore, 12 timer callbacks produced one UI dispatch (mock)");
      for(int i=0;i<16;i++){
        Set("currentPreset","PresetCustom"+(1+i%3));
        Set("publishingPaused",i%2==0);string last=Json();
        Frame(hot);Suspend();Resume();Pump(30);
        Frame(cool);Sample();
        Check(!first.HasExited && first==Child() && (float)Get("smoothedCPUTemp")==54f,"reader or smoothing changed");
        Check((string)Get("currentPreset")=="PresetCustom"+(1+i%3) && (string)Get("floatingBar")=="off","settings changed");
        Check((i%2==0)==(last==Json()),"paused state lost");
      }
      Console.WriteLine("PASS 16 fast cycles kept one healthy reader and preserved hidden / paused state and preset identifier");
      Suspend();first.Kill();Pump(3400);
      Check(first==Child() && first.HasExited,"restarted during suspend");
      Resume();Pump(550);
      var second=Child();Check(second!=null && second!=first && !second.HasExited && second.ProcessName=="WakeProbe","reader not replaced");
      Frame(cool);Sample();Check(Ready() && Json().Contains("\"cpu_temp\":54.0"),"recovery after crash");
      Console.WriteLine("PASS child crash during suspend recovered only after wake");
      Suspend();Resume();Pump(100);
      Pump(21000);
      Call("SampleMonitor",new object[]{null});
      Suspend();Resume();Pump(250);
      Check(!second.HasExited,"delayed watchdog killed healthy reader after wake");
      Console.WriteLine("PASS watchdog queued before new sleep did not kill resumed reader");
      Pump(21000);Sample();Pump(4400);
      var third=Child();Check(third!=second && !third.HasExited,"watchdog failed after grace");
      Frame(hot);Sample();Check(Ready(),"new frame after watchdog");
      Console.WriteLine("PASS unresponsive child restarted after real 21s silence and accepted new data");
      Call("StopHardwareMonitor");Pump(200);
      Set("monitorCPU",false);Set("monitorGPU",false);Suspend();Resume();Pump(400);
      Check(Child()==third && third.HasExited,"disabled sensors restarted");
      Console.WriteLine("PASS disabled reader stayed off");
      return 0;
    }catch(Exception e){Console.WriteLine(e);return 1;}
    finally {if(started){Set("monitorClosing",true);Call("StopHardwareMonitor");Call("StopIntegratedMonitor");}}
  }
}
