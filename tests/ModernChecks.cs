using System;
using System.Drawing;
using System.Linq;
using System.IO;
using System.Windows.Forms;
partial class FeatureChecks {
  static void Modern(){
    string file=Path.Combine(dir,"PhaseOne.json");
    Check(!File.Exists(file),"unexpected starting state");
    string metrics=Path.Combine(dir,"metrics.json");
    File.WriteAllText(metrics,"{\"ts\":1234,\"cpu_temp\":85}");
    Check(Call(T("CenterFeed"),"Current",dir)==null,"stale data");
    File.WriteAllText(metrics,"{");
    Check(Call(T("CenterFeed"),"Current",dir)==null,"invalid data");
    using(var center=(Form)Make("ControlCenter",true))
    using(var trial=(IDisposable)Make("FeaturePreview",center)){
      center.Show();Pump();Capture(center,"center");
      var quick=(Button)Field(center,"quick");
      if(quick.Enabled){
        quick.PerformClick();Pump();
        var menu=(ToolStripMenuItem)Field(center,"curves");
        Check(menu.DropDown.Visible && menu.DropDownItems.Count>0,"curve menu");
        foreach(ToolStripMenuItem choice in menu.DropDownItems){
          if(!choice.Enabled || choice.Checked)continue;
          choice.PerformClick();
          Check((string)Field(Field(center,"state"),"Curve")==choice.Text.Replace("&&","&"),"memory curve binding");
          break;
        }
        menu.DropDown.Close();
      }
      var chart=Field(center,"graph");
      var buttons=(System.Collections.IList)Field(center,"slots");
      foreach(Button b in buttons){
        b.PerformClick();Pump();
        Check((string)Prop(center,"ActivePreset")=="PresetCustom"+(buttons.IndexOf(b)+1),"preset");
      }
      ((Button)Field(center,"pause")).PerformClick();
      int count=(int)Prop(chart,"Count");
      Check((bool)Prop(chart,"Frozen"),"pause");
      var modeCtrl=Field(center,"mode");
      if(modeCtrl is Button)((Button)modeCtrl).PerformClick();
      else Assign(modeCtrl,"SelectedIndex",1);
      Call(center,"Tick");Check((bool)Prop(chart,"Power") && count==(int)Prop(chart,"Count"),"mode");
      var spanCtrl=Field(center,"spanBtn");
      if(!(spanCtrl is Button)) {
        Assign(spanCtrl,"SelectedIndex",1);Check((int)Prop(chart,"WindowSeconds")==300,"span 5m");
        Assign(spanCtrl,"SelectedIndex",0);Check((int)Prop(chart,"WindowSeconds")==60,"span 60s");
      }
      ((Button)Field(center,"background")).PerformClick();
      Capture(center,"power");
      Call(center,"Run","home");
      Check(!(bool)Prop(chart,"Frozen") && !(bool)Prop(chart,"Power"),"reset");
      var state=Field(center,"state");
      var snap=Field(state,"Reading");
      double time=snap!=null?(double)Field(snap,"Ts"):(double)T("MonitorSample").GetProperty("Now",F).GetValue(null,null);
      for(int i=0;i<500;i++){
        var row=Make("MonitorSample");T("MonitorSample").GetField("Ts",F).SetValue(row,time+i);
        Call(chart,"UpdateSample",row,time+i);
      }
      int kept=(int)Prop(chart,"Count");
      Check(kept>=300 && kept<=310,"ring size 5m");
      Call(chart,"SetWindowSeconds",300);
      Check((int)Prop(chart,"WindowSeconds")==300,"window 5m");
      Call(chart,"SetWindowSeconds",60);
      Check((int)Prop(chart,"WindowSeconds")==60,"window 60s");
      Call(center,"Run","notice");
      Check(!(bool)Field(Field(center,"state"),"Notices"),"notice command");
      center.Close();
    }
    Check(!File.Exists(file),"trial wrote phase settings");
    Console.WriteLine("PASS center preview, five simulated slots, chart freeze/power, bounded history, style background, invalid feed, disposal");
  }

  static void ModernEditor(Form editor,ListBox fields){
    var slot=Field(editor,"slot");
    var scene=editor.Controls.Cast<Control>().Single(c=>c.AccessibleName=="预览读数");
    ((Button)scene).PerformClick();Pump();
    var options=(ContextMenuStrip)Field(scene,"popup");
    Check(options.Visible && options.Items.Count==4,"scene chooser");
    options.Items[3].PerformClick();options.Close();
    Check(((Timer)Field(editor,"liveTimer")).Enabled && (int)Field(editor,"scene")==3,"live editor");
    Assign(scene,"SelectedIndex",0);
    Check(!((Timer)Field(editor,"liveTimer")).Enabled,"stop scene refresh");
    var undo=(Button)Field(editor,"undo");
    var redo=(Button)Field(editor,"redo");
    string first=(string)fields.Items[0];
    int height=fields.ItemHeight;
    Call(fields,"OnMouseDown",new MouseEventArgs(MouseButtons.Left,1,10,height/2,0));
    Call(fields,"OnMouseMove",new MouseEventArgs(MouseButtons.Left,1,10,height*2+4,0));
    Call(fields,"OnMouseUp",new MouseEventArgs(MouseButtons.Left,1,10,height*2+4,0));
    Check((string)fields.Items[2]==first,"drag row");
    undo.PerformClick();Check((string)fields.Items[0]==first,"undo drag");
    redo.PerformClick();Check((string)fields.Items[2]==first,"redo drag");
    var slider=Field(editor,"opacity");
    var control=(Control)slider;
    Call(slider,"OnMouseDown",new MouseEventArgs(MouseButtons.Left,1,25,12,0));
    Call(slider,"OnMouseMove",new MouseEventArgs(MouseButtons.Left,1,control.Width/2,12,0));
    Call(slider,"OnMouseUp",new MouseEventArgs(MouseButtons.Left,1,control.Width/2,12,0));
    Check((int)Prop(slider,"Value")<100,"slider drag");
    undo.PerformClick();Check((int)Prop(slider,"Value")==100,"single undo for gesture");
    Call(editor,"CopyLayout");
    Assign(slot,"SelectedItem","PresetCustom1");Call(editor,"PasteLayout");
    Check((string)fields.Items[2]==first,"paste to slot");
    undo.PerformClick();Check(!((Button)Field(editor,"inherit")).Enabled,"undo to inherited layout");
    redo.PerformClick();Check((string)fields.Items[2]==first,"redo to independent slot");
    Call(editor,"UseGlobal");
    Assign(slot,"SelectedItem","PresetCustom3");Call(editor,"UseTemplate",3);
    Console.WriteLine("PASS module drag, undo and redo, slider grouping, copy/paste across slots and inheritance");
  }
}
