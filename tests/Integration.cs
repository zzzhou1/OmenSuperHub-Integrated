using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

class Integration {
  const BindingFlags F = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
  [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
  static Assembly a;
  static Type T(string name) { return a.GetType("OmenSuperHub." + name,true); }
  static object Call(Type t,string name,params object[] args){ return t.GetMethod(name,F).Invoke(null,args); }
  static object Get(object obj,string field){ return obj.GetType().GetField(field,F).GetValue(obj); }
  static void Assert(bool ok,string msg){ if(!ok)throw new Exception(msg); }
  static void Wait(Form f) {
    for(int i=0;i<500 && Get(f,"pending")!=null;i++) { Application.DoEvents(); Thread.Sleep(10); }
    Assert(Get(f,"pending")==null,"timeout");
  }
  [STAThread] static int Main(string[] args) {
    try { return Test(args); } catch(Exception e){ Console.WriteLine(e.ToString()); return 1; }
  }
  static int Test(string[] args) {
    SetProcessDPIAware();
    Application.EnableVisualStyles();
    Control.CheckForIllegalCrossThreadCalls = true;
    a=Assembly.LoadFrom(args[0]);
    var sample=T("MonitorSample"); var frame=T("MonitorSample+Frame"); var storage=T("MonitorStorage");
    var entry=T("IntegratedEntry");
    Assert(a.EntryPoint.DeclaringType==entry,"unexpected startup");
    Assert(!(bool)Call(entry,"IsInstalled",a.Location),"wrong path");
    Assert((bool)Call(entry,"IsInstalled",@"C:\OmenSuperHub\OmenSuperHub.exe"),"install path guard");
    foreach(var flag in new[]{"--hwmonitor","--relaunch","--invalid"})
      Assert((int)a.EntryPoint.Invoke(null,new object[]{new[]{flag}})==64,"unsafe staged argument");
    Assert(a.GetManifestResourceNames().Any(n=>n.Contains("costura.librehardwaremonitorlib.dll")),"missing LHM");
    var icon=T("Properties.Resources").GetProperty("smallfan",F).GetValue(null,null);
    Assert(icon is Icon,"resource problem");
    var root=Path.Combine(Path.GetDirectoryName(typeof(Integration).Assembly.Location),"isolated-"+Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    Console.WriteLine("Fixture "+root);
    using (var writer=(IDisposable)Call(entry,"AcquireWriter",root)){
      Assert(writer!=null && Call(entry,"AcquireWriter",root)==null,"lock exclusivity");
    }
    Assert(!File.Exists(Path.Combine(root,"monitor.lock")),"lease cleanup");
    var source=args.Length>1 && !string.IsNullOrWhiteSpace(args[1]) ? Path.Combine(args[1],"history") : "";
    var history=Path.Combine(root,"history");
    Directory.CreateDirectory(history);
    if(!string.IsNullOrEmpty(source) && Directory.Exists(source)) {
      foreach(var file in Directory.GetFiles(source,"????-??-??.csv")){
        var date=Path.GetFileNameWithoutExtension(file);
        if(date==DateTime.Today.ToString("yyyy-MM-dd")) File.Copy(file,Path.Combine(history,Path.GetFileName(file)));
      }
    }
    var existing=Directory.GetFiles(history);
    int count=existing.Length==0 ? 0:File.ReadAllLines(existing[0]).Length-1;
    Func<double?> nvml=()=>32.25;
    var invalid=Call(frame,"Parse","NaN;0;0;-1;0".Split(';'),1000L);
    Assert(invalid==null,"bad reading accepted");
    var partial=Call(frame,"Parse","64.25;29.7;52.5;590;0".Split(';'),1000L);
    object missing=Call(sample,"Create",partial,7000L,"PresetCustom1",true,false,66d,53d,null,nvml,50);
    Assert(Get(missing,"GpuPower")==null && Get(missing,"CpuTemp")==null,"stale/disabled reading");
    var fallback=Call(sample,"Create",partial,1050L,"PresetCustom1",true,true,66d,null,0d,nvml,80);
    Assert((double)Get(fallback,"GpuPower")==32.25 && (double)Get(fallback,"FanRpm")==0,"fallback/zero");
    var good=Call(frame,"Parse","65.25;28.00;54.12;33.00;1;4420;2405".Split(';'),1000L);
    var ram=Call(sample,"MemoryLoad");
    Assert(ram!=null && (int)ram<=100,"RAM");
    var read=Call(sample,"Create",good,1300L,"PresetCustom1",true,true,66d,54d,2200d,nvml,62);
    using(var bmp=(Bitmap)Call(T("MonitorOverlay"),"Render",read,1.5f)) {
      Assert(bmp.Width==405 && bmp.Height==45 && bmp.GetPixel(0,0).A==0,"overlay dimensions");
      bmp.Save(Path.Combine(root,"overlay.png"));
    }
    double now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()/1000.0;
    using(var sink=(IDisposable)Activator.CreateInstance(storage,F,null,new object[]{root},null)){
      for(int i=0;i<3;i++){
        var row=Call(sample,"Create",good,1300L,"PresetCustom"+(i+1),true,true,66d,54d,2200d,nvml,62);
        sample.GetField("Ts",F).SetValue(row,now-10+i*5);
        storage.GetMethod("Publish",F).Invoke(sink,new[]{row});
      }
    }
    var lines=File.ReadAllLines(Directory.GetFiles(history)[0]);
    Assert(lines.Length==count+4 && lines.Last().Split(',').Length==11 && lines.Last().Contains("PresetCustom3"),"history append");
    var data=File.ReadAllText(Path.Combine(root,"metrics.json"));
    Assert(data.Split(',').Length==8 && !data.Contains("ram") && data.Contains("\"fan_rpm\":2200"),"protocol");
    Console.WriteLine(data);
    using(var form=(Form)Activator.CreateInstance(T("MonitorHistoryForm"),F,null,new object[]{history,null},null)){
      form.ClientSize=new Size(1530,1020); var handle=form.Handle;
      using(var previewTimer=(IDisposable)Call(entry,"AttachPreview",form,root)) {
      var live=form.Controls.OfType<PictureBox>().Single();
      Assert(live.Image!=null,"preview render");
      form.GetType().GetMethod("UpdateView",F).Invoke(form,new object[]{true});
      Wait(form);
      var table=(DataGridView)Get(form,"table");
      Assert(table.Rows.Count>=4,"missing presets");
      foreach(var name in new[]{"办公","日常","游戏"})Assert(table.Rows.Cast<DataGridViewRow>().Any(r=>r.Cells[0].Value.ToString()==name),name);
      using(var bmp=new Bitmap(form.ClientSize.Width,form.ClientSize.Height)) {
        using(var g=Graphics.FromImage(bmp))g.Clear(form.BackColor);
        foreach(Control c in form.Controls){var h=c.Handle;c.DrawToBitmap(bmp,c.Bounds);}
        bmp.Save(Path.Combine(root,"history.png"));
      }
      for (int n=0; n<125; ++n) {
        ((ComboBox)Get(form,"mode")).SelectedIndex=n%5;
        ((ComboBox)Get(form,"period")).SelectedIndex=(n/5)%5;
      }
      Wait(form);
      for(int i=0;i<5;i++) {
        ((ComboBox)Get(form,"mode")).SelectedIndex=i;
        ((ComboBox)Get(form,"period")).SelectedIndex=i;
        Wait(form);
        var status=(Label)Get(form,"status"); Console.WriteLine("mode "+i+" count "+table.Rows.Count+" "+status.Text+" "+((ToolTip)Get(form,"tip")).GetToolTip(status)); Assert(!status.Text.Contains("异常") && table.Rows.Count>=4 && table.Columns.Cast<DataGridViewColumn>().Count(c=>c.Visible)==(i==2?4:6),"missing table");
      }
    }
    }
    Console.WriteLine("PASS "+a.GetName().Name+" / "+count+" previous samples / 3 profiles / preview guards, resources, history and metrics");
    return 0;
  }
}

