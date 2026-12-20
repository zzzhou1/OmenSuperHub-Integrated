using System;
using System.IO;
using System.Drawing;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Reflection;
using System.Threading;

class PreviewCapture {
  const BindingFlags F = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
  [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
  [STAThread] static int Main() {
    try {
      SetProcessDPIAware();
      Application.EnableVisualStyles();
      Application.SetCompatibleTextRenderingDefault(false);
      var a = Assembly.LoadFrom(@"artifacts\Preview\OmenSuperHub.Preview.exe");
      RuntimeHelpers.RunModuleConstructor(a.ManifestModule.ModuleHandle);
      var entry = a.EntryPoint.DeclaringType;
      var root = (string)entry.GetProperty("ExistingData",F).GetValue(null,null);
      var type = a.GetType("OmenSuperHub.MonitorHistoryForm", true);
      using (var form = (Form)Activator.CreateInstance(type,F,null,new object[]{Path.Combine(root,"history"),null},null))
      using (var timer = (IDisposable)entry.GetMethod("AttachPreview",F).Invoke(null,new object[]{form,root})) {
        type.GetMethod("UpdateView",F).Invoke(form,new object[]{true});
        var pending = type.GetField("pending",F);
        for (int n=0; n<500 && pending.GetValue(form)!=null; ++n) {
          Application.DoEvents();
          Thread.Sleep(10);
        }
        if (pending.GetValue(form)!=null) throw new TimeoutException();
        Console.WriteLine(((Label)type.GetField("status",F).GetValue(form)).Text);
        using (var bmp = new Bitmap(form.ClientSize.Width,form.ClientSize.Height)) {
          using (var g=Graphics.FromImage(bmp)) g.Clear(form.BackColor);
          foreach(Control c in form.Controls) {
            if(c is PictureBox) continue;
            var handle=c.Handle;
            c.DrawToBitmap(bmp,c.Bounds);
          }
          PictureBox image=form.Controls.OfType<PictureBox>().Single();
          using(var g=Graphics.FromImage(bmp))g.DrawImageUnscaled(image.Image,image.Location);
          image.Image.Save(@"artifacts\悬浮窗.png", System.Drawing.Imaging.ImageFormat.Png);
          bmp.Save(@"artifacts\预览.png", System.Drawing.Imaging.ImageFormat.Png);
        }
      }
      return 0;
    } catch(Exception ex) {Console.WriteLine(ex);return 1;}
  }
}
