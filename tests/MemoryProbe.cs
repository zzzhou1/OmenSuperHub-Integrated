using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

partial class MemoryProbe {
  const BindingFlags F=BindingFlags.NonPublic|BindingFlags.Public|BindingFlags.Static|BindingFlags.Instance;
  static string root=Directory.GetParent(AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\')).FullName;
  static string data=Path.Combine(root,"OmenMonitor");
  static Assembly a;
  static Type program;
  static Type T(string n){return a.GetType("OmenSuperHub."+n,true);}
  static object Get(string key){return program.GetField(key,F).GetValue(null);}
  static void Set(string key,object value){program.GetField(key,F).SetValue(null,value);}
  static void Call(string method){program.GetMethod(method,F).Invoke(null,null);}
  static object Field(object o,string name){return o.GetType().GetField(name,F).GetValue(o);}
  static Stopwatch watch=Stopwatch.StartNew();
  static int draws,forms,refreshes,stale,peakRefs;
  static Form overlay;
  static List<WeakReference> dead=new List<WeakReference>();
  static Exception uiError;
  static Process self=Process.GetCurrentProcess();
  static Process child;
  static StreamWriter log;
  static string file;
  static bool started,reader;
  [DllImport("user32.dll")] static extern int GetGuiResources(IntPtr p,int flags);
  static void Assert(bool ok,string msg){if(!ok)throw new Exception(msg);}
  static void Pump(int ms){
    var end=watch.ElapsedMilliseconds+ms;
    do{Application.DoEvents();if(uiError!=null)throw uiError;Thread.Sleep(10);}while(watch.ElapsedMilliseconds<end);
  }
  static int FakeReader(){
    // A pipe owned solely by this test. Exit even if its parent terminates.
    for(int i=0;i<3;i++)if(Console.ReadLine()==null)return 2;
    var input=new Thread(()=>{while(Console.ReadLine()!=null){} Environment.Exit(0);});
    input.IsBackground=true;input.Start();
    var frames=File.ReadLines(Path.Combine(root,"source.csv")).Skip(1).Select(l=>l.Split(','))
      .Where(r=>r.Length==11 && r[9]!="" && r[10]!="" && r[4]!="" && r[5]!="")
      .Select(r=>String.Join(";",r[9],r[4],r[10],r[5],"1",r[7],r[8])).ToArray();
    Assert(frames.Length>0,"empty input");
    for(int i=0;i<200000;i++){Console.WriteLine(frames[i%frames.Length]); Console.Out.Flush(); Thread.Sleep(250);}
    return 0;
  }
  [MethodImpl(MethodImplOptions.NoInlining)]
  static void Draw(){
    var sample=Get("lastReading");if(sample==null)return;
    if(overlay==null)overlay=(Form)Activator.CreateInstance(T("MonitorOverlay"),true);
    using(var bmp=(Bitmap)T("MonitorOverlay").GetMethod("Render",F).Invoke(null,new[]{sample,(object)1.5f})){
      Assert((bool)T("MonitorOverlay").GetMethod("Present",F).Invoke(overlay,new object[]{bmp,new Point(-32000,-32000)}),"hidden draw");
      Assert(!overlay.Visible,"unexpected visible overlay");
      dead.Add(new WeakReference(bmp));draws++;
    }
    if(draws%30==0)CloseOverlay();
  }
  static void CloseOverlay(){
    if(overlay!=null){dead.Add(new WeakReference(overlay));overlay.Dispose();overlay=null;}
  }
  [MethodImpl(MethodImplOptions.NoInlining)]
  static void History(){
    using(var f=(Form)Activator.CreateInstance(T("MonitorHistoryForm"),F,null,new object[]{Path.Combine(data,"history"),null},null)){
      var handle=f.Handle;
      var update=f.GetType().GetMethod("UpdateView",F);
      update.Invoke(f,new object[]{true});
      for(int k=0;k<6;k++){
        ((ComboBox)Field(f,"mode")).SelectedIndex=(forms+k)%5;
        ((ComboBox)Field(f,"period")).SelectedIndex=(forms*2+k)%5;
        refreshes++;
      }
      for(int i=0;i<500 && Field(f,"pending")!=null;i++)Pump(7);
      Assert(Field(f,"pending")==null && !((Label)Field(f,"status")).Text.Contains("异常"),"history refresh");
      var trend=(Control)Field(f,"trend");
      using(var bmp=new Bitmap(trend.Width,trend.Height))trend.DrawToBitmap(bmp,trend.ClientRectangle);
      dead.Add(new WeakReference(f));
      dead.Add(new WeakReference(Field(f,"history")));
      forms++;
      if(forms%2==0) update.Invoke(f,new object[]{true});
    }
  }
  static void Sample(bool collect) {
    long before=GC.GetTotalMemory(false);
    int survivors=-1;
    if(collect){
      CloseOverlay();Pump(250);
      GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
      survivors=dead.Count(w=>w.IsAlive);peakRefs=Math.Max(peakRefs,survivors);
      dead.RemoveAll(w=>!w.IsAlive);
    }
    long managed=GC.GetTotalMemory(false);
    self.Refresh();child.Refresh();
    Assert(!child.HasExited && ReferenceEquals(Get("hwMonitorProcess"),child),"unexpected reader restart");
    int gdi=GetGuiResources(self.Handle,0),user=GetGuiResources(self.Handle,1);
    double age=(DateTime.UtcNow-File.GetLastWriteTimeUtc(file)).TotalSeconds;
    if(age>5)stale++;
    var sink=Get("storage");
    Assert(sink.GetType().GetProperty("LastError",F).GetValue(sink,null)==null,"storage error");
    log.WriteLine(String.Join(",",DateTimeOffset.Now.ToString("o"),watch.Elapsed.TotalSeconds.ToString("F2"),
      collect?1:0,before,managed,self.PrivateMemorySize64,self.WorkingSet64,self.HandleCount,gdi,user,self.Threads.Count,
      GC.CollectionCount(0),GC.CollectionCount(1),GC.CollectionCount(2),self.TotalProcessorTime.TotalSeconds.ToString("F3"),
      survivors,draws,forms,refreshes,age.ToString("F2"),child.PrivateMemorySize64,child.HandleCount));
    log.Flush();
    Assert(self.PrivateMemorySize64<512L*1024*1024 && self.HandleCount<4000 && gdi<1500 && user<1500 && survivors<500,"resource guard");
    Assert(!File.Exists(Path.Combine(root,"stop.probe")),"stopped by request");
  }
  static void Run(int seconds){
    Application.EnableVisualStyles();Control.CheckForIllegalCrossThreadCalls=true;
    Application.ThreadException+=(s,e)=>uiError=e.Exception;
    a=Assembly.LoadFrom(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"OmenSuperHub.exe"));
    RuntimeHelpers.RunModuleConstructor(a.ManifestModule.ModuleHandle);
    program=T("Program");
    Assert(String.Equals((string)Get("MonitorRoot"),data,StringComparison.OrdinalIgnoreCase),"unexpected output");
    file=Path.Combine(data,"metrics.json");
    Directory.CreateDirectory(data);
    Set("monitorCPU",true);Set("monitorGPU",false);Set("monitorFan",false);
    Set("dataLocalize","off");Set("autoFanProtect","off");Set("floatingBar","off");
    Set("monitorRefreshRate","high");Set("uiContext",new WindowsFormsSynchronizationContext());
    Call("StartIntegratedMonitor");started=true;
    // No NVML or hardware access. GPU remains off until the fallback has been disabled.
    ((IDisposable)Get("fallbackPower")).Dispose();
    Set("monitorGPU",true);
    Call("StartHardwareMonitor");reader=true;
    child=(Process)Get("hwMonitorProcess");
    Assert(child.ProcessName=="MemoryProbe","wrong executable");
    log=new StreamWriter(Path.Combine(root,"probe.csv"),false);
    log.WriteLine("Time,Seconds,FullGC,ManagedBefore,ManagedBytes,PrivateBytes,WorkingBytes,Handles,GDI,UserObjects,Threads,Gen0,Gen1,Gen2,CPUSeconds,Survivors,Draws,Forms,Switches,Age,ReaderPrivate,ReaderHandles");
    log.Flush();
    Console.WriteLine("Started "+DateTime.Now.ToString("o")+" probe="+self.Id+" fake="+child.Id);
    watch.Restart();
    int last=0;
    for(int t=1;t<=seconds;t++){
      long delay=t*1000L-watch.ElapsedMilliseconds;
      if(delay>0)Pump((int)delay);
      if(watch.Elapsed.TotalSeconds>t+3)t=Math.Min(seconds,(int)watch.Elapsed.TotalSeconds);
      Set("currentPreset","PresetCustom"+(1+((t-1)/60)%3));
      Call("QueryHardware");Draw();
      if(t/15!=last/15)History();
      if(t/10!=last/10 || t==seconds || t==5)Sample(t/60!=last/60 || t==seconds);
      last=t;
    }
    Console.WriteLine("Finished "+DateTime.Now.ToString("o")+" draws="+draws+" windows="+forms+" stale="+stale+" peakSurvivors="+peakRefs+" finalSurvivors="+dead.Count);
  }
  [STAThread] static int Main(string[] args) {
    Thread.CurrentThread.CurrentCulture=CultureInfo.InvariantCulture;
    if(root.IndexOf(@"\tests\memory-",StringComparison.OrdinalIgnoreCase)<0 ||
       Path.GetFileName(Application.ExecutablePath)!="MemoryProbe.exe")return 3;
    if(args.Length==1 && args[0]=="--hwmonitor")return FakeReader();
    try{self.PriorityClass=ProcessPriorityClass.BelowNormal;Run(int.Parse(args[0]));}
    catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
    finally {
      CloseOverlay();
      if(started)Set("monitorClosing",true);
      if(reader)Call("StopHardwareMonitor");
      if(started)Call("StopIntegratedMonitor");
      if(log!=null)log.Dispose();
    }
    File.WriteAllText(Path.Combine(root,"probe.done"),DateTime.Now.ToString("o"));
    return 0;
  }
}
