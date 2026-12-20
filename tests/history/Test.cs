using System;
using System.Windows.Forms;
using System.Drawing;
using System.Reflection;
using System.Linq;
using System.IO;
using System.Threading;
using System.Collections.Generic;
using OmenSuperHub;
class Test {
  static T Field<T>(object obj,string name){return (T)obj.GetType().GetField(name,BindingFlags.NonPublic|BindingFlags.Instance).GetValue(obj);}
  static void Wait(Form form) {
    for(int i=0;i<1000 && Field<object>(form,"pending")!=null;i++) {Application.DoEvents(); Thread.Sleep(10);}
    Console.WriteLine(Field<Label>(form,"status").Text);
    Console.WriteLine(string.Join("|",Field<DataGridView>(form,"table").Rows[0].Cells.Cast<DataGridViewCell>().Select(c => c.Value)));
  }
  [STAThread] static void Main(){
    Application.EnableVisualStyles();
    var folder=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"synthetic"); Directory.CreateDirectory(folder);
    string file=Path.Combine(folder,DateTime.Today.ToString("yyyy-MM-dd")+".csv");
    using(var writer=new StreamWriter(file,false,System.Text.Encoding.UTF8)){
      writer.WriteLine("ts,preset,cpu_temp,gpu_temp,cpu_power,gpu_power,fan_rpm,cpu_clock,gpu_clock,raw_cpu_temp,raw_gpu_temp");
      long now=DateTimeOffset.Now.ToUnixTimeSeconds();
      for (int i=18;i>0;i--) writer.WriteLine((now-i*5)+",PresetCustom1,"+(i%4==0?67:66)+","+(i>10?53:54)+",30,25,2100,4720,2350,65,54");
      writer.WriteLine(now+",PresetCustom2,30,40,50");
    }
    using(var form=new MonitorHistoryForm(folder,null)){
      var handle=form.Handle;
      form.GetType().GetMethod("UpdateView",BindingFlags.NonPublic|BindingFlags.Instance).Invoke(form,new object[]{true});
      Wait(form);
      using(var bitmap=new Bitmap(form.Width,form.Height)){
        using (var g=Graphics.FromImage(bitmap))g.Clear(form.BackColor);foreach(Control c in form.Controls){var h=c.Handle; c.DrawToBitmap(bitmap,c.Bounds);}
        bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"test.png"));
      }
      for(int i=1;i<5;i++){Field<ComboBox>(form,"mode").SelectedIndex=i;Wait(form);}
      using(var writer=new StreamWriter(file,false,System.Text.Encoding.UTF8)){
        writer.WriteLine("ts,preset,gpu_temp,cpu_temp");
        long now=DateTimeOffset.Now.ToUnixTimeSeconds();
        for(int i=100000;i>0;i--) writer.WriteLine((now-i*5)+",PresetCustom"+(i%3+1)+","+(i%100==0?"":(i%4+41).ToString())+","+(i==5?"101":"55"));
        writer.WriteLine(now+",PresetCustom2,30");
      }
      Field<ComboBox>(form,"mode").SelectedIndex=0;
      var timer = System.Diagnostics.Stopwatch.StartNew();
      var key=form.GetType().GetMethod("ProcessCmdKey",BindingFlags.NonPublic|BindingFlags.Instance);
      key.Invoke(form,new object[]{new Message(),Keys.F5});
      Wait(form);
      var table=Field<DataGridView>(form,"table");
      if(table.Rows.Count!=4 || (string)table[0,1].Value!="日常" || (string)table[1,0].Value!="100,000" || (string)table[3,0].Value!="101.0")throw new Exception("large stats");
      var trend=Field<Control>(form,"trend");
      var view=Field<object>(trend,"data");
      var lines=Field<List<int>[]>(view,"Lines");
      if(lines[0].Count>6001 || !lines[0].Contains(99995) || lines[1].Count(i=>i<0)!=1000)throw new Exception("downsampling");
      trend.GetType().GetMethod("OnMouseMove",BindingFlags.NonPublic|BindingFlags.Instance).Invoke(trend,new object[]{new MouseEventArgs(MouseButtons.None,0,450,150,0)});
      using(var bmp = new Bitmap(trend.Width,trend.Height))trend.DrawToBitmap(bmp,trend.ClientRectangle);
      Console.WriteLine(timer.Elapsed+" 100k with drawing");
      foreach(int i in new[]{0,1,2,3,4}){Field<ComboBox>(form,"period").SelectedIndex=i;Wait(form);}
      File.WriteAllText(file,"bad-header");
      key.Invoke(form,new object[]{new Message(),Keys.F5});
      Wait(form);
      if(!Field<Label>(form,"status").Text.Contains("读取异常"))throw new Exception("no error");
    }
  }
}




