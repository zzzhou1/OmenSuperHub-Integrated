using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using System.Collections.Generic;
using System.Globalization;
class Replay {
  const BindingFlags F=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static|BindingFlags.Instance;
  static Assembly assembly;
  static string root,history;
  static Type T(string n){return assembly.GetType("OmenSuperHub."+n,true);}
  static object Get(object o,string n){return o.GetType().GetField(n,F).GetValue(o);}
  static void Check(bool ok,string msg){if(!ok)throw new Exception(msg);}
  static volatile bool finished;
  static int reads,changes;
  static Exception uiError;
  [DllImport("user32.dll")] static extern int GetGuiResources(IntPtr handle,int flag);
  static int Gdi(){using (var p=Process.GetCurrentProcess())return GetGuiResources(p.Handle,0);}
  static void Reader() {
    var parser=new JavaScriptSerializer();
    double last=0;
    var path=Path.Combine(root,"metrics.json");
    while(!finished) {
      if(File.Exists(path)) {
        using(var stream=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
        using(var file=new StreamReader(stream)) {
          var data=parser.Deserialize<Dictionary<string,object>>(file.ReadToEnd());
          double ts=Convert.ToDouble(data["ts"]);
          Check(ts>=last && data.Count==8,"corrupt or out of order metrics");
          if(ts>last)changes++;
          last=ts;
          reads++;
        }
      }
      Thread.Sleep(7);
    }
  }
  const int Total=3600;
  static void Write(string[][] rows) {
    var parse=T("MonitorSample+Frame").GetMethod("Parse",F);
    var sample=T("MonitorSample");
    var create=sample.GetMethod("Create",F);
    var render=T("MonitorOverlay").GetMethod("Render",F);
    var ts=sample.GetField("Ts",F);
    var start=DateTimeOffset.Now.ToUnixTimeSeconds()-Total-1;
    var storage=T("MonitorStorage");
    var publish=storage.GetMethod("Publish",F);
    using(var sink=(IDisposable)Activator.CreateInstance(storage,F,null,new object[]{root},null)){
      for(int i=0;i<Total;i++) {
        var r=rows[i%rows.Length];
        var data=new[]{r[9],r[4],r[10],r[5],"1",r[7],r[8]};
        var frame=parse.Invoke(null,new object[]{data,1000L});
        var profile="PresetCustom"+(1+(i/60)%3);
        var reading=create.Invoke(null,new object[]{frame,i%113==0?7000L:1100L,profile,true,true,
          (double?)double.Parse(r[2],CultureInfo.InvariantCulture),(double?)double.Parse(r[3],CultureInfo.InvariantCulture),
          (double?)2200,null,40+i%57});
        ts.SetValue(reading,(double)(start+i));
        publish.Invoke(sink,new[]{reading});
        using(var bmp=(Bitmap)render.Invoke(null,new object[]{reading,new[]{1f,1.25f,1.5f,2f}[i%4]}))
          Check(bmp.GetPixel(0,0).A==0,"opaque background");
        Thread.Sleep(17);
      }
      sink.Dispose();
      Check(storage.GetProperty("LastError",F).GetValue(sink,null)==null,"writer failure");
    }
  }
  static void Pump(int ms) {
    var clock=Stopwatch.StartNew();
    do {Application.DoEvents();Thread.Sleep(8);if(uiError!=null)throw uiError;}while(clock.ElapsedMilliseconds<ms);
  }
  static Form Open() {
    var f=(Form)Activator.CreateInstance(T("MonitorHistoryForm"),F,null,new object[]{history,null},null);
    var h=f.Handle;
    return f;
  }
  static void Refresh(Form f,bool wait) {
    f.GetType().GetMethod("UpdateView",F).Invoke(f,new object[]{true});
    if(!wait)return;
    for(int i=0;i<500 && Get(f,"pending")!=null;i++)Pump(5);
    Check(Get(f,"pending")==null && !((Label)Get(f,"status")).Text.Contains("异常"),"refresh error");
  }
  [STAThread] static int Main(string[] args) {
    try{
      Application.EnableVisualStyles();
      Application.ThreadException+=(o,e)=>uiError=e.Exception;
      Control.CheckForIllegalCrossThreadCalls=true;
      assembly=Assembly.LoadFrom(args[0]);
      RuntimeHelpers.RunModuleConstructor(assembly.ManifestModule.ModuleHandle);
      root=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"replay-"+Guid.NewGuid().ToString("N"));
      history=Path.Combine(root,"history");Directory.CreateDirectory(history);
      Console.WriteLine(root);
      var rows=File.ReadAllLines(args[1]).Skip(1).Select(line=>line.Split(',')).Where(r=>r.Length==11 && r[2]!="" && r[3]!="").ToArray();
      Check(rows.Length>0,"no data");
      var watch=Stopwatch.StartNew();
      var reader=Task.Run((Action)Reader);
      var writer=Task.Run(()=>Write(rows));
      int forms=0,refreshes=0,gdi=0;
      while(!writer.IsCompleted) {
        using(var form=Open()) {
          Refresh(form,true);
          for(int k=0;k<10;k++) {
            ((ComboBox)Get(form,"mode")).SelectedIndex=(forms+k)%5;
            ((ComboBox)Get(form,"period")).SelectedIndex=(forms*2+k)%5;
            Refresh(form,k%3==1);
            refreshes++;
            Pump(18);
          }
          Refresh(form,false);
        }
        forms++;
        Pump(50);
        if(forms%25==0) {
          GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
          if(forms==25) gdi=Gdi();
          Console.WriteLine("forms="+forms+" reads="+reads+" changes="+changes+" gdi="+Gdi());
        }
      }
      writer.GetAwaiter().GetResult();
      finished=true;reader.GetAwaiter().GetResult();
      var lines=Directory.GetFiles(history,"*.csv").OrderBy(file=>file).SelectMany(file=>File.ReadAllLines(file).Skip(1)).ToArray();
      Check(lines.Length==Total/5,"history count "+lines.Length);
      for(int i=0;i<lines.Length;i++){
        var cols=lines[i].Split(',');
        Check(cols.Length==11 && (cols[2]=="")==((i*5)%113==0),"stale/invalid CSV row "+i);
        if (i>0)Check(long.Parse(cols[0])-long.Parse(lines[i-1].Split(',')[0])==5,"CSV gap");
      }
      using(var f=Open()){
        Refresh(f,true);
        var table=(DataGridView)Get(f,"table");
        Check(table.Rows.Count==4 && table[1,0].Value.ToString()=="720","incomplete history");
        for(int i=1;i<=3;i++)Check(table[1,i].Value.ToString()=="240","wrong preset grouping");
      }
      Pump(300);GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
      Check(gdi>0 && Gdi()<=gdi+10,"GDI growth");
      Check(changes>=Total*0.95,"too many missing metrics");
      Console.WriteLine("PASS "+watch.Elapsed+" source="+rows.Length+" frames="+Total+" reads="+reads+" changes="+changes+" history="+lines.Length+" forms="+forms+" rapidRefresh="+refreshes+" GDI="+gdi+"->"+Gdi());
      return 0;
    } catch(Exception ex){Console.WriteLine(ex);return 1;} finally{finished=true;}
  }
}
