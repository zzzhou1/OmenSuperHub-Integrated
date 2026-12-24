using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using System.Text;
using System.Drawing;
using System.Linq;
using System.Collections;
using System.Collections.Generic;

partial class FeatureChecks {
  const BindingFlags F=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
  [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern IntPtr CreateDesktop(string name,IntPtr device,IntPtr mode,uint flags,uint access,IntPtr sa);
  [DllImport("user32.dll",SetLastError=true)] static extern bool SetThreadDesktop(IntPtr desk);
  [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr desk);
  [DllImport("user32.dll")] static extern IntPtr GetThreadDesktop(uint tid);
  [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
  [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern bool GetUserObjectInformation(IntPtr handle,int index,StringBuilder value,int size,out int length);
  [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
  static Assembly a;
  static Type T(string name){return a.GetType("OmenSuperHub."+name,true);}
  static object Prop(object o,string key){return o.GetType().GetProperty(key,F).GetValue(o,null);}
  static object Field(object o,string key){return o.GetType().GetField(key,F).GetValue(o);}
  static object Call(object o,string name,params object[] args){
    var t=o as Type??o.GetType();
    return t.GetMethod(name,F).Invoke(o is Type?null:o,args);
  }
  static void Set(string name,object value){T("Program").GetField(name,F).SetValue(null,value);}
  static object Get(string name){return T("Program").GetField(name,F).GetValue(null);}
  static void Check(bool ok,string msg){if(!ok)throw new Exception(msg);}
  static string dir=AppDomain.CurrentDomain.BaseDirectory;
  static object Make(string type,params object[] args){return Activator.CreateInstance(T(type),F,null,args,null);}
  static object Lib(bool preview){return Make("CurveLibrary",dir,preview,100,90,5800);}
  static object Curve(object lib,string id){return Prop(Call(lib,"Find",id),"Profile");}
  static void MustFail(Action act,string msg){
    try{act();}catch(TargetInvocationException ex){if(ex.InnerException is InvalidDataException || ex.InnerException is IOException)return;throw;}
    throw new Exception(msg);
  }
  static string Id(object entry){return (string)Prop(entry,"Id");}
  static void Pump(){Application.DoEvents();Thread.Sleep(70);Application.DoEvents();}
  static void Capture(Form f,string file) {
    Pump();
    using(var image=new Bitmap(f.ClientSize.Width,f.ClientSize.Height)){
      using(var g=Graphics.FromImage(image))g.Clear(f.BackColor);
      foreach(Control c in f.Controls)if(c.Visible)c.DrawToBitmap(image,c.Bounds);
      image.Save(Path.Combine(dir,file+".png"),System.Drawing.Imaging.ImageFormat.Png);
    }
  }
  static void CaptureTransparentStyles(Type t,string[][] groups,object sample){
    // Compare real renderer output at the machine's 44 setting and 150% DPI.
    using(var sheet=new Bitmap(1112,352))
    using(var g=Graphics.FromImage(sheet))
    using(var label=new Font("Microsoft YaHei UI",19,FontStyle.Regular,GraphicsUnit.Pixel))
    using(var hint=new Font("Microsoft YaHei UI",16,FontStyle.Bold,GraphicsUnit.Pixel))
    using(var night=new SolidBrush(Color.FromArgb(24,34,50)))
    using(var day=new SolidBrush(Color.FromArgb(239,244,250)))
    using(var muted=new SolidBrush(Color.FromArgb(164,188,214)))
    using(var darkInk=new SolidBrush(Color.FromArgb(68,87,112)))
    using(var divider=new Pen(Color.FromArgb(35,140,150,164))){
      g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
      g.FillRectangle(night,0,0,624,352);
      g.FillRectangle(day,624,0,488,352);
      g.DrawString("透明亮字",hint,muted,160,17);
      g.DrawString("透明深字",hint,darkInk,650,17);
      for(int i=0;i<4;i++){
        int y=52+74*i;
        g.DrawLine(divider,22,y,1090,y);
        string text=(string)Call(t,"StyleName",groups[0][i]);
        g.DrawString(text,label,Brushes.White,23,y+23);
        for(int j=0;j<2;j++){
          string name=groups[j][i];
          using(var bmp=(Bitmap)Call(t,"RenderStyle",sample,1.65f,name)){
            g.DrawImageUnscaled(bmp,156+488*j,y+12);
            bmp.Save(Path.Combine(dir,name+".png"),System.Drawing.Imaging.ImageFormat.Png);
          }
        }
      }
      sheet.Save(Path.Combine(dir,"comparison.png"),System.Drawing.Imaging.ImageFormat.Png);
    }
  }
  static void Styles(){
    var t=T("MonitorOverlay");
    var key=t.GetField("StyleKey",F);
    if(key==null)throw new Exception("requires overlay trial");
    var names=(string[])t.GetField("Styles",F).GetValue(null);
    var groupsField=t.GetField("StyleGroups",F);
    var groups=groupsField==null?null:(string[][])groupsField.GetValue(null);
    if(groups!=null)Check(names.Length==14 && names.Distinct().Count()==14,"style count");
    int alphaChecks=0;
    var sample=Make("MonitorSample");
    foreach(var v in new[]{"CpuTemp","GpuTemp","CpuPower","GpuPower"})sample.GetType().GetField(v,F).SetValue(sample,100d);
    sample.GetType().GetField("Ram",F).SetValue(sample,100);
    Check((string)Call(t,"NormalizeStyle","invalid")=="none","fallback style");
    foreach(string name in names){
      Check((string)Call(t,"NormalizeStyle",name)==name,"style roundtrip");
      foreach(float k in new[]{.6f,1f,1.25f,1.5f,1.65f,2.7f,3.6f}){
        using(var bmp=(Bitmap)Call(t,"RenderStyle",sample,k,name)){
          Check(Math.Abs(bmp.Width-270*k)<.6 && Math.Abs(bmp.Height-30*k)<.6,"dimensions");
          Check(bmp.GetPixel(0,0).A==0 && bmp.GetPixel(bmp.Width-1,0).A==0,"clipping");
          if(groups!=null && (groups[0].Take(4).Contains(name)||groups[1].Contains(name))){
            int blanks=0,ink=0;
            for(int y=0;y<bmp.Height;y++)for(int x=0;x<bmp.Width;x++){
              int alpha=bmp.GetPixel(x,y).A;
              if(alpha==0)blanks++;
              if(alpha>=165)ink++;
            }
            Check(blanks>bmp.Width*bmp.Height/2 && ink>bmp.Width,"opaque or empty: "+name+" "+k);
            alphaChecks++;
          }
        }
      }
    }
    using(var process=Process.GetCurrentProcess()){
      int gdi=0,user=0;long mem=0;
      var watch=Stopwatch.StartNew();
      for(int i=0;i<=1800;i++){
        var style=names[i%names.Length];
        sample.GetType().GetField("CpuTemp",F).SetValue(sample,45d+i%59);
        using(var bmp=(Bitmap)Call(t,"RenderStyle",sample,1.65f,style)){
          if(i%600==0)Check(bmp.Width==446 && bmp.Height==50,"size 44");
        }
        if(i!=60 && i!=1800)continue;
        GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
        int g=GetGuiResources(process.Handle,0),u=GetGuiResources(process.Handle,1);
        long m=GC.GetTotalMemory(false);
        if(i==60){gdi=g;user=u;mem=m;continue;}
        Console.WriteLine("1800 renders: "+watch.ElapsedMilliseconds+" ms, GDI "+gdi+" -> "+g+", USER "+user+" -> "+u+", managed delta "+(m-mem));
        Check(g<=gdi+3 && u<=user+3 && m<mem+1048576,"render resource growth");
      }
    }
    using(var dialog=(Form)Make("OverlayStyleForm","none",44,true)){
      dialog.Show();Pump();
      var rows=(Control[])Field(dialog,"rows");
      Check((string)Prop(dialog,"Selection")=="none" && rows.Length==names.Length,"initial style");
      var tabs=groups==null?null:(Button[])Field(dialog,"tabs");
      for(int page=0;page<(groups==null?1:groups.Length);page++){
        if(tabs!=null)tabs[page].PerformClick();
        for(int i=0;i<rows.Length;i++){
          bool visible=groups==null || groups[page].Contains(names[i]);
          Check(rows[i].Visible==visible,"wrong tab: "+names[i]);
          if(!visible)continue;
          Call(rows[i],"OnClick",EventArgs.Empty);
          Check((string)Prop(dialog,"Selection")==names[i],"selected style");
        }
      }
      if(tabs!=null)tabs[0].PerformClick();
      Call(rows[0],"OnClick",EventArgs.Empty);
      Capture(dialog,"styles");
      if(tabs!=null){
        CaptureTransparentStyles(t,groups,Prop(dialog,"Example"));
        tabs[1].PerformClick();
        Check((string)Prop(dialog,"Selection")=="clear-dark","paired layout");
        Capture(dialog,"dark-ink");
        tabs[0].PerformClick();
        Check((string)Prop(dialog,"Selection")=="clear","paired layout back");
        Call(rows[0],"ProcessCmdKey",new Message(),Keys.Up);
        Check((string)Prop(dialog,"Selection")=="sprint","keyboard wrap");
        Call(rows[0],"OnClick",EventArgs.Empty);
      }
      ((Button)Field(dialog,"background")).PerformClick();
      ((Button)Field(dialog,"load")).PerformClick();
      Capture(dialog,"bright");
      if(tabs!=null){
        ((Button)Field(dialog,"background")).PerformClick();
        Capture(dialog,"mixed");
      }
      ((Button)Field(dialog,"load")).PerformClick();
      Capture(dialog,"idle");
      ((Button)dialog.CancelButton).PerformClick();
      Check((string)key.GetValue(null)=="none","cancel modified runtime");
    }
    using(var form=(Form)Make("MonitorHistoryForm",Path.Combine(dir,"history"),null))
    using(var preview=(IDisposable)Make("FeaturePreview",form))
    using(var timer=new System.Windows.Forms.Timer{Interval=240}){
      form.Show();Pump();
      timer.Tick+=(s,e)=>{
        var picker=Application.OpenForms.Cast<Form>().FirstOrDefault(f=>f.GetType()==T("OverlayStyleForm"));
        if(picker==null)return;
        timer.Stop();
        if(groups!=null)((Button[])Field(picker,"tabs"))[0].PerformClick();
        Call(picker,"Pick",1);((Button)picker.AcceptButton).PerformClick();
      };
      timer.Start(); Call(preview,"OpenStyles");Pump();
      Check((string)key.GetValue(null)==names[1],"style application");
      var overlay=(Form)Field(preview,"sampleWindow");
      Check(overlay.Visible && (string)Field(overlay,"displayedStyle")==names[1],"overlay did not use sample");
      Call(preview,"ClearSample");form.Close();
    }
    key.SetValue(null,"none");
    Console.WriteLine("PASS gallery: "+names.Length+" styles, "+(7*names.Length)+" sizes, "+alphaChecks+" transparency checks, brightness, missing data, selection, cancel and trial");
  }
  static void Curves(){
    const string A="PresetCustom1",B="PresetCustom2",C="PresetCustom3",D="PresetCustom4",E="PresetCustom5";
    var lib=Lib(false);
    var foo=Call(lib,"Create","办公 · 静音副本",Curve(lib,"silent"));
    var bar=Call(lib,"Create","日常 · 均衡",Curve(lib,"custom"));
    var baz=Call(lib,"Create","游戏 · 散热",Curve(lib,"cool"));
    var eco=Call(lib,"Create","续航 · 极静",Curve(lib,"silent"));
    var max=Call(lib,"Create","性能 · 满血",Curve(lib,"cool"));
    Call(lib,"Bind",A,Id(foo));Call(lib,"Bind",B,Id(bar));Call(lib,"Bind",C,Id(baz));
    Call(lib,"Bind",D,Id(eco));Call(lib,"Bind",E,Id(max));
    MustFail(()=>Call(lib,"Bind","PresetCustom6",Id(foo)),"out-of-range slot accepted");
    Check((bool)Call(T("Program"),"IsPresetAvailable",D) && (bool)Call(T("Program"),"IsPresetAvailable",E) && !(bool)Call(T("Program"),"IsPresetAvailable","PresetCustom6"),"custom slot availability");
    MustFail(()=>Call(lib,"Bind","PresetExtreme",Id(foo)),"built-in preset mutated");
    MustFail(()=>Call(lib,"Rename","silent","xxx"),"template renamed");
    MustFail(()=>Call(lib,"Delete",Id(bar)),"deleted in-use");
    MustFail(()=>Call(lib,"Rename",Id(baz),"  日常 · 均衡 "),"duplicate");
    MustFail(()=>Call(lib,"Create"," ",Curve(lib,"cool")),"empty name");
    Call(lib,"Rename",Id(foo),"办公 · 低噪");
    lib=Lib(false);
    Check((string)Call(lib,"Binding",A)==Id(foo) && (string)Call(lib,"Binding",D)==Id(eco) && (string)Call(lib,"Binding",E)==Id(max),"rename or 5-slot binding lost");
    var prof=Curve(lib,Id(foo));var first=((IList)Prop(prof,"CpuPoints"))[0];
    var rpm=first.GetType().GetProperty("FanSpeed",F);
    rpm.SetValue(first,5900,null);
    MustFail(()=>Call(lib,"Update",Id(foo),prof),"invalid point accepted");
    rpm.SetValue(first,1200,null);Call(lib,"Update",Id(foo),prof);
    Set("monitorFan",false);Set("monitorCPU",false);Set("monitorGPU",false);
    Set("autoFanProtect","off");Set("dataLocalize","off");Set("floatingBar","off");
    Set("currentPreset",A);Set("fanTable","silent");
    Call(T("Program"),"RestoreFanCurve");
    var map=(SortedDictionary<float,int>)Get("CPUTempFanMap");
    Check(map[40]==1200,"active curve not loaded");
    Call(T("Program"),"BindFanCurve",lib,B,Id(foo));
    Check(map[40]==1200 && (string)Get("currentPreset")==A,"inactive assignment switched profile");
    Call(T("Program"),"BindFanCurve",lib,A,null);
    Check(map[40]==950 && (string)Get("fanTable")=="silent","did not restore template");
    Set("currentPreset",D);Set("fanTable","silent");Call(T("Program"),"RestoreFanCurve");
    Check(Get("activeCurve")!=null && (string)Prop(Get("activeCurve"),"Id")==Id(eco),"slot 4 curve not loaded");
    Set("currentPreset",E);Set("fanTable","cool");Call(T("Program"),"RestoreFanCurve");
    Check(Get("activeCurve")!=null && (string)Prop(Get("activeCurve"),"Id")==Id(max),"slot 5 curve not loaded");
    Set("currentPreset",B);Set("fanTable","custom");Call(T("Program"),"RestoreFanCurve");
    Check(map[40]==1200,"shared assignment lost");
    Call(T("Program"),"ReleaseProtectedCurve",B,foo);
    lib=Lib(false);
    Check(Call(lib,"Binding",B)==null && (string)Call(lib,"Binding",C)==Id(baz) && Call(lib,"Find",Id(foo))!=null,"cooling guard");
    Set("fanTable","cool");Call(T("Program"),"RestoreFanCurve");
    Check(Get("activeCurve")==null,"protected curve reloaded");
    Set("fanTable","custom");
    Call(lib,"Bind",B,Id(bar));
    Call(T("Program"),"ReleaseProtectedCurve",B,foo);
    Check((string)Call(Lib(false),"Binding",B)==Id(bar),"guard removed replacement");
    Console.WriteLine("PASS cooling override releases only the protected binding and survives reload");
    Call(lib,"Delete",Id(foo));
    var json=Path.Combine(dir,"FanCurves.json");
    var raw=File.ReadAllText(json);
    File.WriteAllText(json,"{bad");
    Call(T("Program"),"RestoreFanCurve");
    Check(map[40]==950 && map[60]==2000 && File.ReadAllText(json)=="{bad","corruption fallback failed");
    File.WriteAllText(json,raw);
    Console.WriteLine("PASS create, rename, delete, point validation, preset-specific load, shared curve, fallback, and recovery");
    var trial=Lib(true);
    var entry=Call(trial,"Create","办公 · 低噪",Curve(trial,"silent"));Call(trial,"Bind",A,Id(entry));
    var names=new Dictionary<string,string>{{A,"办公"},{B,"日常"},{C,"游戏"},{D,"续航"},{E,"性能"}};
    Action<string,string> bind=(k,id)=>Call(trial,"Bind",k,id);
    using(var f=(Form)Make("CurveLibraryForm",trial,names,A,bind,100,90,5800,true)){
      f.Show();Pump();Capture(f,"library");
      var picker=Field(f,"slot");
      Check((picker is ComboBox?((ComboBox)picker).Items.Count:(int)Prop(picker,"OptionCount"))==5,"curve library dialog did not list 5 slots");
      if(!(picker is ComboBox)){
        var point=Call(f,"Project",((IList)Prop(Field(f,"selectedProfile"),"CpuPoints"))[1]);
        float scale=(float)Field(f,"scale");
        Call(f,"HoverPoint",Point.Round(new PointF(((PointF)point).X*scale,((PointF)point).Y*scale)));
        Check((int)Field(f,"hovered")>=0,"node inspection");
        Capture(f,"library-hover");
        Call(f,"HoverPoint",new Point(-100,-100));
        Check((int)Field(f,"hovered")==-1,"node exit");
      }
      using(var timer=new System.Windows.Forms.Timer {Interval=240}){
        bool updated=false;
        timer.Tick+=(s,e)=>{
          var editor=Application.OpenForms.Cast<Form>().FirstOrDefault(x=>x.GetType()==T("FanCurveForm"));
          if(editor==null)return;
          timer.Stop();
          var cp=Curve(trial,Id(entry));
          rpm.SetValue(((IList)Prop(cp,"CpuPoints"))[0],1250,null);
          Call(editor,"ApplyProfile",cp);
          Capture(editor,"edit");
          updated=true;
          Check(editor.AcceptButton==null,"curve editor should not bind Enter to Save");
          ((Button)Field(editor,"primarySaveButton")).PerformClick();
        };
        timer.Start();((Button)Field(f,"edit")).PerformClick();
        Check(updated && (int)rpm.GetValue(((IList)Prop(Curve(trial,Id(entry)),"CpuPoints"))[0],null)==1250,"editor callback");
      }
      Console.WriteLine("PASS actual modal CPU/GPU chart editor accepted changed points");
      Assign(picker,"SelectedIndex",1);
      ((Button)Field(f,"assign")).PerformClick();Pump();
      Check((string)Call(trial,"Binding",B)==Id(entry),"assign button");
      ((Button)Field(f,"release")).PerformClick();
      Check(Call(trial,"Binding",B)==null,"release button");
      f.Close();
    }
    using(var icon=new NotifyIcon())
    using(var root=new ContextMenuStrip()){
      icon.ContextMenuStrip=root;Set("trayIcon",icon);
      var parent=new ToolStripMenuItem("fans");root.Items.Add(parent);
      Call(T("Program"),"AddLibraryMenu",parent);
      var quick=(ToolStripMenuItem)parent.DropDownItems[1];
      for(int i=0;i<5;i++)Call(quick,"OnDropDownShow",EventArgs.Empty);
      Check(quick.DropDownItems.Count==4,"quick menu duplicates");
      quick.DropDownItems[1].PerformClick();
      Check(Id(Get("activeCurve"))==Id(baz) && ((ToolStripMenuItem)Get("libraryMenu")).Checked,"quick switch");
      Call(quick,"OnDropDownShow",EventArgs.Empty);
      Check(((ToolStripMenuItem)quick.DropDownItems[1]).Checked,"selection check");
      quick.DropDownItems[0].PerformClick();
      Check(Id(Get("activeCurve"))==Id(bar),"restore via quick switch");
      Set("libraryMenu",null);Set("trayIcon",null);
    }
    Console.WriteLine("PASS tray quick switching, active indicator and repeated opening");
    Check(File.ReadAllText(json)==raw,"preview changed disk");
    var stale=Lib(false);
    Call(lib,"Rename",Id(bar),"工作日");
    MustFail(()=>Call(stale,"Rename",Id(bar),"冲突"),"stale writer overwrote library");
    Check((string)Prop(Call(Lib(false),"Find",Id(bar)),"Name")=="工作日","concurrent update lost");
    bool modern=a.GetType("OmenSuperHub.ControlCenter")!=null;
    using(var form=modern?(Form)Make("ControlCenter",true):(Form)Make("MonitorHistoryForm",Path.Combine(dir,"history"),null))
    using(var preview=(IDisposable)Make("FeaturePreview",form)){
      form.Show();Pump();Capture(form,"features");
      if(modern)Check(Field(form,"state")!=null && Field(form,"graph")!=null,"preview dashboard");
      else Check(form.Controls.OfType<Button>().Any(b=>b.Text.Contains("功能试用") && b.Visible),"preview feature button");
      Call(preview,"DisplaySample");Pump();
      Check(Field(preview,"sampleWindow")!=null,"sample");
      Call(preview,"ClearSample");
      form.Close();
    }
    Console.WriteLine("PASS isolated UI actions and preview no writes");
  }

  [DllImport("user32.dll")] static extern int GetGuiResources(IntPtr process, int type);
  static bool showWindows;
  static void RenderStressForm(Form form){
    if(showWindows){
      form.Show();Application.DoEvents();form.Close();
      return;
    }
    // Exercise native handle creation, layout, painting and disposal without
    // waiting on desktop activation for every iteration of the stress pass.
    using(var image=new Bitmap(form.Width,form.Height))
      form.DrawToBitmap(image,new Rectangle(Point.Empty,image.Size));
    Application.DoEvents();
  }
  static void ReopenWindows() {
    var trial=Lib(true);
    var names=new Dictionary<string,string>{{"PresetCustom1","办公"},{"PresetCustom2","日常"},{"PresetCustom3","游戏"}};
    Action<string,string> bind=(k,id)=>Call(trial,"Bind",k,id);
    var sample=Make("MonitorSample");
    using(var process=Process.GetCurrentProcess()){
      int gdi=0,user=0;
      long mem=0;
      for(int i=0;i<55;i++){
        using(var f=(Form)Make("CurveLibraryForm",trial,names,"PresetCustom2",bind,100,90,5800,true)){
          RenderStressForm(f);
        }
        using(var f=(Form)Make("OverlayPlacement+MoveDialog",sample,44)){
          Call(f,"StartAt",i%2==0?"custom:282517,350000":"bottomRight",Screen.PrimaryScreen);
          RenderStressForm(f);
        }
        Application.DoEvents();
        if(i%10==4)Console.WriteLine("window stress cycle "+(i+1));
        if(i!=4 && i!=54)continue;
        GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
        int g=GetGuiResources(process.Handle,0),u=GetGuiResources(process.Handle,1);
        long m=GC.GetTotalMemory(false);
        if(i==4){gdi=g;user=u;mem=m;continue;}
        Console.WriteLine("50 "+(showWindows?"show/close":"create/render/dispose")+" cycles of library + locator: GDI "+gdi+" -> "+g+", USER "+user+" -> "+u+", managed delta "+(m-mem)+" bytes");
        Check(g<=gdi+5 && u<=user+5 && m<mem+2097152,"form resource growth");
      }
    }
  }
  static void Placement(){
    var t=T("OverlayPlacement");
    int n=0;
    foreach(var area in new[]{new Rectangle(0,0,2560,1528),new Rectangle(-1920,-200,1920,1080),new Rectangle(0,0,800,600),new Rectangle(-700,0,490,300)}){
      foreach(var dpi in new[]{1f,1.25f,1.5f,2f})foreach(int size in new[]{24,40,44,72})
      foreach(string loc in new[]{"left","right","bottomLeft","bottomRight","custom:505001,110100","custom:0,0","custom:1000000,1000000","custom:9999999,abc"}){
        var args=new object[]{area,loc,size,dpi,0f};
        var r=(Rectangle)Call(T("MonitorOverlay"),"GetTarget",args);
        Check(area.Contains(r),"outside "+r);
        var saved=Call(t,"Encode",area,r);
        var same=(Rectangle)Call(T("MonitorOverlay"),"GetTarget",area,saved,size,dpi,0f);
        Check(same==r,"position roundtrip");
        if(loc=="bottomLeft")Check(r.Y>area.Top+area.Height/2 && r.X<=area.Left+(area.Width-r.Width)/2,"wrong corner");
        n++;
      }
    }
    Console.WriteLine("PASS "+n+" location/scale/size/negative-monitor combinations");
    var sample=Make("MonitorSample");
    foreach(var v in new[]{"CpuTemp","GpuTemp","CpuPower","GpuPower"})sample.GetType().GetField(v,F).SetValue(sample,55d);
    sample.GetType().GetField("Ram",F).SetValue(sample,63);
    var sc=Screen.PrimaryScreen;
    using(var f=(Form)Make("OverlayPlacement+MoveDialog",sample,44)){
      Call(f,"StartAt","right",sc);f.Show();Pump();
      var r=(Rectangle)Field(f,"rowClient");var old=(Rectangle)Field(f,"Target");
      int x=r.Left+50,y=r.Top+r.Height/2;
      Call(f,"OnMouseDown",new MouseEventArgs(MouseButtons.Left,1,x,y,0));
      Call(f,"OnMouseMove",new MouseEventArgs(MouseButtons.Left,0,x-300,y+180,0));
      Call(f,"OnMouseUp",new MouseEventArgs(MouseButtons.Left,1,x-300,y+180,0));Pump();
      var changed=(Rectangle)Field(f,"Target");
      Check(changed.Left==old.Left-300 && changed.Top==old.Top+180,"drag failed "+changed+" vs "+old);
      Call(f,"ProcessCmdKey",new Message(),Keys.Left);
      Call(f,"ProcessCmdKey",new Message(),Keys.Shift | Keys.Up);
      Check((Rectangle)Field(f,"Target")==new Rectangle(changed.X-1,changed.Y-10,changed.Width,changed.Height),"arrow nudge");
      using(var bmp=new Bitmap(f.Width,f.Height)){f.DrawToBitmap(bmp,f.ClientRectangle);bmp.Save(Path.Combine(dir,"move.png"),System.Drawing.Imaging.ImageFormat.Png);}
      ((Button)Field(f,"save")).PerformClick();
      Check(f.DialogResult==DialogResult.OK,"save");
    }
    using(var f=(Form)Make("OverlayPlacement+MoveDialog",sample,44)){
      Call(f,"StartAt","bottomRight",sc);f.Show();Pump();
      Check(f.Bounds.Bottom<=sc.WorkingArea.Bottom,"bottom toolbar");
      Call(f,"ProcessCmdKey",new Message(),Keys.Shift | Keys.Down);
      Check(((Rectangle)Field(f,"Target")).Bottom<=sc.WorkingArea.Bottom,"keyboard clamping");
      ((Button)Field(f,"cancel")).PerformClick();
      Check(f.DialogResult==DialogResult.Cancel,"cancel");
    }
    Console.WriteLine("PASS actual drag handler, keyboard nudge, accept, cancel, toolbar flip");
  }

  static int Main(string[] args){
    showWindows=Array.IndexOf(args,"--show-windows")>=0;
    if(dir.IndexOf(@"\tests\features-",StringComparison.OrdinalIgnoreCase)<0)return 3;
    SetProcessDPIAware();
    string name="OSHFeatures_"+Guid.NewGuid().ToString("N");
    IntPtr desk=CreateDesktop(name,IntPtr.Zero,IntPtr.Zero,0,0x01c7,IntPtr.Zero);
    Check(desk!=IntPtr.Zero,"create desktop");
    Exception error=null;
    var worker=new Thread(()=>{try{
      Check(SetThreadDesktop(desk),"attach desktop");
      var current=new StringBuilder(120);int length;
      Check(GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()),2,current,240,out length) && current.ToString()==name,"desktop isolation");
      Application.EnableVisualStyles();Application.ThreadException+=(s,e)=>error=e.Exception;
      a=Assembly.LoadFrom(Path.Combine(dir,File.Exists(Path.Combine(dir,"OmenSuperHub.Preview.exe"))?"OmenSuperHub.Preview.exe":"OmenSuperHub.exe"));
      Console.WriteLine("Exercising "+a.GetName().Name);
      RuntimeHelpers.RunModuleConstructor(a.ManifestModule.ModuleHandle);
      if(Array.IndexOf(args,"--modern")>=0)Modern();
      if(Array.IndexOf(args,"--phase-one")>=0)PhaseOne();
      else if(Array.IndexOf(args,"--modern")>=0)return;
      else if(Array.IndexOf(args,"--styles")>=0)Styles();
      else {Curves();Placement();if(Array.IndexOf(args,"--studio")>=0)StudioWindows();else ReopenWindows();}
    }catch(Exception ex){error=ex;}});
    worker.SetApartmentState(ApartmentState.MTA);worker.IsBackground=true;worker.Start();
    if(!worker.Join(showWindows?420000:240000)){Console.WriteLine("Feature checks timed out");return 2;}CloseDesktop(desk);
    if(error!=null){Console.WriteLine(error);return 1;}return 0;
  }
}
