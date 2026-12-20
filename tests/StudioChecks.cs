using System;
using System.IO;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using System.Collections.Generic;
using System.Globalization;

partial class FeatureChecks {
  static void WaitForHistory(Form f){
    for(int i=0;i<180 && Field(f,"pending")!=null;i++)Pump();
    Check(Field(f,"pending")==null,"history still loading");
    Pump();
  }
  static void StudioWindows(){
    using(var keys=(Form)Make("PhaseHotkeys+Editor",Make("HotkeySettings"),new Dictionary<string,string>(),true,null)){
      keys.Show();Pump();
      var buttons=(Button[])Field(keys,"record");
      var clear=(Button[])Field(keys,"clearKeys");
      buttons[0].PerformClick();
      Call(keys,"Input",0x300+(int)'1');
      Check((int)Field(keys,"recording")==0,"reject shortcut already used");
      Call(keys,"Input",0x300+(int)'M');
      Check(buttons[0].Text=="Ctrl+Alt+M","record shortcut");
      clear[0].PerformClick();
      Check(!clear[0].Enabled && buttons[0].Text=="已停用","clear shortcut");
      ((Button)keys.CancelButton).PerformClick();
    }
    var sampleLib=Lib(true);
    var labels=new Dictionary<string,string>{{"PresetCustom1","办公"},{"PresetCustom2","日常"},{"PresetCustom3","游戏"},{"PresetCustom4","续航"},{"PresetCustom5","性能"}};
    Action<string,string> bind=(k,id)=>Call(sampleLib,"Bind",k,id);
    using(var f=(Form)Make("CurveLibraryForm",sampleLib,labels,"PresetCustom2",bind,100,90,5800,true)){
      f.Show();Pump();
      var picker=(Button)Field(f,"slot");
      picker.PerformClick();Pump();
      var menu=(ContextMenuStrip)Field(picker,"popup");
      Check(menu.Visible && menu.Items.Count==5,"curve target picker");
      menu.Items[3].PerformClick();menu.Close();
      Check((string)Prop(picker,"SelectedItem")=="PresetCustom4","target picker selection");
      var list=(ListBox)Field(f,"list");
      list.SelectedIndex=0;Pump();
      Check(!((Button)Field(f,"delete")).Enabled && !((Button)Field(f,"edit")).Enabled,"protect template");
      using(var timer=new System.Windows.Forms.Timer{Interval=140}){
        int initial=list.Items.Count;
        timer.Tick+=(s,e)=>{
          var dialog=Application.OpenForms.Cast<Form>().FirstOrDefault(x=>x.Text=="复制为新曲线");
          if(dialog==null)return;
          timer.Stop();Capture(dialog,"copy");
          ((Button)dialog.CancelButton).PerformClick();
        };
        timer.Start();((Button)Field(f,"copy")).PerformClick();
        Check(!timer.Enabled && list.Items.Count==initial,"cancel curve copy");
      }
      f.Close();
    }
    Console.WriteLine("PASS shortcut conflict and recording, five target options, template protection and cancel copy");
    var root=Path.Combine(dir,"history-studio");Directory.CreateDirectory(root);
    long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    var rows=new Dictionary<string,List<string>>();
    for(int i=0;i<180;i++){
      long t=now-(180-i)*5;
      string file=DateTimeOffset.FromUnixTimeSeconds(t).LocalDateTime.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)+".csv";
      if(!rows.ContainsKey(file))rows[file]=new List<string>{"ts,preset,cpu_temp,gpu_temp,cpu_power,gpu_power,fan_rpm,cpu_clock,gpu_clock,raw_cpu_temp,raw_gpu_temp"};
      int j=i/36;
      int cpu=(int)(new[]{58,64,79,51,74}[j]+Math.Sin(i*.22)*3+Math.Sin(i*.86)*2+i%3);
      int gpu=(int)(new[]{43,48,67,41,61}[j]+Math.Sin(i*.21)*3);
      rows[file].Add(string.Join(",",new object[]{t,"PresetCustom"+(j+1),cpu,gpu,cpu-25,gpu-17,cpu*50,4550,2330,cpu+2,gpu+1}));
    }
    foreach(var row in rows)File.WriteAllLines(Path.Combine(root,row.Key),row.Value);
    using(var f=(Form)Make("MonitorHistoryForm",root,null)) {
      f.Show();Pump();
      var mode=(ComboBox)Field(f,"mode");var period=(ComboBox)Field(f,"period");
      var table=(DataGridView)Field(f,"table");var trend=(Control)Field(f,"trend");
      period.SelectedIndex=0;
      WaitForHistory(f);
      Check(table.Rows.Count==6 && trend.Visible && table.Visible,"history preset rows");
      Capture(f,"history");
      Call(trend,"OnMouseMove",new MouseEventArgs(MouseButtons.None,0,trend.Width/2,trend.Height/2,0));
      Capture(f,"history-hover");
      Call(trend,"OnMouseLeave",EventArgs.Empty);
      for(int i=0;i<5;i++){
        mode.SelectedIndex=i;period.SelectedIndex=i;WaitForHistory(f);
        Check(table.Rows.Count==6 && table.Columns.Cast<DataGridViewColumn>().Count(c=>c.Visible)==(i==2?4:6),"history mode");
      }
      f.Size=f.MinimumSize;Pump();
      Check(trend.Bottom<=table.Parent.Top && table.Bottom<=table.Parent.Height,"small window overlap");
      Capture(f,"compact");
      f.Close();
    }
    using(var f=(Form)Make("MonitorHistoryForm",Path.Combine(dir,"empty"),null)){
      f.Show();Pump();WaitForHistory(f);Capture(f,"empty");f.Close();
    }
    Console.WriteLine("PASS history synthetic feed, all five views, hover, compact and missing data");
  }
}
