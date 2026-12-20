using System;
using System.IO;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

partial class FeatureChecks {
  static void Assign(object o,string name,object value){o.GetType().GetProperty(name,F).SetValue(o,value,null);}
  static object savedLayouts;
  static string SaveLayouts(object layouts){savedLayouts=layouts;return null;}
  static void PhaseOne() {
    var file=Path.Combine(dir,"PhaseOne.json");
    var previewStore=Make("PhaseSettingsStore",dir,true);
    var disk=Make("PhaseSettingsStore",dir,false);
    var opt=Call(Prop(previewStore,"Value"),"Copy");
    var layout=Call(opt,"For","global");
    Check(!(bool)Prop(layout,"Enabled") && !(bool)Prop(Prop(opt,"Hotkeys"),"Enabled"),"defaults");
    Assign(layout,"Enabled",true);
    var items=(List<string>)Prop(layout,"Items");
    items.AddRange(new[]{"cpuClock","gpuClock","fan","preset"});
    var separate=Call(layout,"Clone");
    ((List<string>)Prop(separate,"Items")).RemoveAt(1);
    Check(items.Count==9,"deep clone");
    var layouts=(IDictionary)Prop(opt,"Layouts");
    layouts.Add("PresetCustom3",separate);
    Check(Call(opt,"For","PresetCustom3")==separate && Call(opt,"For","PresetCustom4")==layout,"inheritance");
    Check(Call(previewStore,"Save",opt)==null && !File.Exists(file),"preview wrote settings");
    Check(Call(disk,"Save",opt)==null && File.Exists(file),"save");
    var reload=Make("PhaseSettingsStore",dir,false);
    Check(Prop(reload,"Error")==null && ((IList)Prop(Call(Prop(reload,"Value"),"For","PresetCustom3"),"Items")).Count==8,"reload");
    string original=File.ReadAllText(file);
    foreach(string bad in new[]{"{","null","{\"Version\":999}",original.Replace("cpuClock","cpuPower"),
       original.Replace("cpuClock","badKey"),original.Replace("#83F7D7","#bad"),new string('a',65537)})
      MustFail(()=>Call(T("PhaseOptions"),"ValidateFile",bad),"accepted invalid layout");
    File.WriteAllText(file,"{");
    Check(Call(disk,"Save",opt)!=null && Call(Make("PhaseSettingsStore",dir,false),"Save",opt)!=null && File.ReadAllText(file)=="{","stale or invalid file overwritten");
    File.Delete(file);
    Console.WriteLine("PASS layout defaults, independent presets, memory-only preview, disk round trip, corrupt and stale protection");

    var names=new Dictionary<string,string>{{"global","通用布局"},{"PresetCustom1","办公"},{"PresetCustom2","日常"},
      {"PresetCustom3","游戏"},{"PresetCustom4","续航"},{"PresetCustom5","性能"}};
    var sample=Call(T("PhaseTools"),"Example","游戏");
    var cbType=typeof(Func<,>).MakeGenericType(layouts.GetType(),typeof(string));
    var cb=Delegate.CreateDelegate(cbType,typeof(FeatureChecks).GetMethod("SaveLayouts",F));
    using(var f=(Form)Make("LayoutEditor",layouts,names,"PresetCustom3",sample,true,cb)){
      f.Show();Pump();
      for(int i=0;i<4;i++)Call(f,"UseTemplate",i);
      var fields=(ListBox)Field(f,"fields");
      if(fields.GetType().Name=="ModuleList")ModernEditor(f,fields);
      fields.SelectedIndex=2;Call(f,"MoveField",-1);
      Check((string)fields.Items[1]=="gpuTemp","reorder");
      Call(fields,"SetItemChecked",2,false);
      Check(((IList)Prop(Field(f,"layout"),"Items")).Count==8,"toggle");
      var warm=Field(f,"warm");var hot=Field(f,"hot");
      Func<int,object> number=v=>warm is NumericUpDown?(object)(decimal)v:v;
      Assign(warm,"Value",number(90));
      Check(Convert.ToInt32(Prop(hot,"Value"))>90,"threshold");
      Assign(warm,"Value",number(72));Assign(hot,"Value",number(84));
      Call(f,"UseTemplate",1);Capture(f,"layout");
      using(var sheet=new Bitmap(1040,508))
      using(var g=Graphics.FromImage(sheet))
      using(var text=new Font("Microsoft YaHei UI",20,FontStyle.Bold,GraphicsUnit.Pixel))
      using(var caption=new SolidBrush(Color.FromArgb(162,191,214)))
      using(var line=new Pen(Color.FromArgb(47,64,84))){
        g.Clear(Color.FromArgb(19,27,39));
        int y=12;
        foreach(int index in new[]{0,1,2,3}){
          Call(f,"UseTemplate",index);
          using(var row=(Bitmap)Call(T("OverlayLayout"),"RenderPreview",Field(f,"layout"),sample,1.65f)){
            int h=Math.Max(row.Height+24,88);
            g.DrawString(new[]{"日常横排","游戏双行","精简竖排","全部双行"}[index],text,caption,32,y+h/2-15);
            g.DrawImageUnscaled(row,185,y+(h-row.Height)/2);
            y+=h;
            if(index<3)g.DrawLine(line,32,y,1008,y);
          }
        }
        sheet.Save(Path.Combine(dir,"templates.png"),System.Drawing.Imaging.ImageFormat.Png);
      }
      Call(f,"UseGlobal");Check(!((Button)Field(f,"inherit")).Enabled,"reset inheritance");
      Call(f,"UseTemplate",2);Call(f,"Save");
      Check(f.DialogResult==DialogResult.OK && savedLayouts!=null,"save callback");
    }
    using(var f=(Form)Make("PhaseHotkeys+Editor",Prop(opt,"Hotkeys"),names,true,null)){f.Show();Capture(f,"keys");}
    using(var f=(Form)Make("BackupForm",true)){f.Show();Capture(f,"backup");}
    Console.WriteLine("PASS layout edit/ordering, thresholds, inheritance, shortcuts and backup dialogs");
    int count=0;
    var sc=Screen.PrimaryScreen;
    var area=new Rectangle(-800,-480,800,480);
    foreach(string flow in new[]{"row","wrap","column"})foreach(string font in new[]{"Segoe UI","Consolas","Microsoft YaHei UI"}) {
      Assign(layout,"Flow",flow);Assign(layout,"Font",font);
      foreach(int size in new[]{24,44,72})foreach(float dpi in new[]{1f,1.5f,2f})foreach(string loc in new[]{"bottomRight","custom:997162,30447"}) {
        var args=new object[]{layout,area,loc,size,dpi,0f};
        var target=(Rectangle)Call(T("OverlayLayout"),"Target",args);
        Check(area.Contains(target),"out of area");
        using(var bmp=(Bitmap)Call(T("OverlayLayout"),"RenderPreview",layout,sample,args[5])){
          Check(bmp.Size==target.Size && bmp.GetPixel(0,0).A==0,"transparent size");
        }
        count++;
      }
    }
    Assign(layout,"Opacity",55);
    using(var bmp=(Bitmap)Call(T("OverlayLayout"),"RenderPreview",layout,sample,1.65f)){
      int max=0;
      for(int y=0;y<bmp.Height;y++)for(int x=0;x<bmp.Width;x++)max=Math.Max(max,(int)bmp.GetPixel(x,y).A);
      Check(max>=138 && max<=142,"opacity");
    }
    Assign(layout,"Opacity",100);
    using(var f=(Form)Make("OverlayPlacement+MoveDialog",sample,44)){
      var field=f.GetType().GetField("CustomLayout",F);
      field.SetValue(f,layout);
      Call(f,"StartAt","bottomRight",sc);f.Show();Pump();
      Check(sc.WorkingArea.Contains((Rectangle)Field(f,"Target")),"drag");
      f.Close();
    }
    Console.WriteLine("PASS "+count+" custom DPI, font, flow, size and placement cases, opacity and drag");
    using(var win=(Form)Activator.CreateInstance(T("MonitorOverlay"),true)){
      var process=Process.GetCurrentProcess();
      string loc="custom:997162,30447";
      Call(win,"UpdateLayout",sample,loc,sc,44,layout,"游戏");Pump();
      Check(win.Visible && sc.WorkingArea.Contains(win.Bounds),"custom overlay");
      using(var toast=(IDisposable)Make("PresetNotice")){
        Call(toast,"Show","游戏",sc,win.Bounds,true);Pump();
        var tip=(Form)Field(toast,"window");
        Check(tip.Visible && !tip.Bounds.IntersectsWith(win.Bounds),"toast overlap");
        Call(toast,"Show","日常",sc,win.Bounds,true);
        Check(tip==(Form)Field(toast,"window"),"notice reuse");
        for(int i=0;i<30;i++)Pump();
        Check(tip.IsDisposed && Field(toast,"window")==null,"notice timeout");
      }
      int gdi=GetGuiResources(process.Handle,0),user=GetGuiResources(process.Handle,1);
      int iterations=a.GetName().Name.EndsWith(".Preview")?1200:6000;
      long managed=0, initial=0;
      for(int i=0;i<iterations;i++) {
        var reading=Call(T("PhaseTools"),"Example","游戏");
        reading.GetType().GetField("CpuTemp",F).SetValue(reading,60d+i%37);
        Call(win,"UpdateLayout",reading,loc,sc,44,i%40==0?null:layout,"游戏");
        if(i%40==0)Application.DoEvents();
        if(i%1200==1199){
          GC.Collect();GC.WaitForPendingFinalizers();
          long memory=GC.GetTotalMemory(true);
          process.Refresh();
          long bytes=process.PrivateMemorySize64;
          Console.WriteLine("render {0} managed {1} private {2} GDI {3} USER {4}",i+1,memory,bytes,
            GetGuiResources(process.Handle,0),GetGuiResources(process.Handle,1));
          if(i==1199){managed=memory;initial=bytes;}
          Check(memory-managed<2097152 && bytes-initial<25165824,"unexpected memory growth after warmup");
        }
      }
      Call(win,"UpdateLayout",sample,loc,sc,44,null,"日常");Pump();
      Check((bool)Field(win,"hasKey") && Field(win,"lastLayout")==null,"original renderer");
      int end=GetGuiResources(process.Handle,0);
      Check(end<=gdi+12 && GetGuiResources(process.Handle,1)<=user+8,"GUI handle growth");
      Console.WriteLine("PASS notice reuse/timeout, "+iterations+" redraws, original renderer restored, GDI "+gdi+" -> "+end);
    }
    using(var history=new Form()){
      history.Controls.Add(new Label{Text="OMEN Monitor",Width=200,Height=32,Top=10});
      using(var trial=(IDisposable)Make("FeaturePreview",history)){
        var menu=(ContextMenuStrip)Field(trial,"menu");
        var simulate=menu.Items.OfType<ToolStripMenuItem>().Single(m=>m.Text=="模拟切换预设");
        var store=Field(trial,"phase");
        Check(Call(store,"Save",opt)==null,"preview save");
        Check(simulate.DropDownItems.Count==5,"5 presets");
        foreach(ToolStripItem item in simulate.DropDownItems){
          item.PerformClick();Pump();
          var popup=(Form)Field(trial,"sampleWindow");
          Check(popup.Visible && Field(popup,"lastLayout")!=null,"sample visible");
        }
        var show=menu.Items.OfType<ToolStripMenuItem>().Single(m=>m.Text=="预设切换提示");
        show.PerformClick();
        Check(!show.Checked && Field(Field(trial,"notice"),"window")==null,"disable tips");
      }
    }
    Check(!File.Exists(file),"editor wrote settings");
    Console.WriteLine("PASS preview menu, all five simulated presets, no live registration or writes");
  }
}
