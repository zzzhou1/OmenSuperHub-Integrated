using System;
using System.Reflection;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Forms;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Threading;
class PreviewFeed {
  static string path;
  static PictureBox box;
  static string Render(string data){
    if(data!=null)File.WriteAllText(path,data);
    var last=box.Image;
    for(int i=0;i<200 && box.Image==last;i++){Application.DoEvents();Thread.Sleep(10);}
    if(box.Image==null || last==box.Image)throw new Exception("no refresh");
    using(var mem=new MemoryStream())
    using(var cpu=((Bitmap)box.Image).Clone(new Rectangle(0,0,box.Image.Width/3,box.Image.Height),PixelFormat.Format32bppArgb)){
      cpu.Save(mem,ImageFormat.Png);return Convert.ToBase64String(mem.ToArray());
    }
  }
  static string Fresh(){return "{\"ts\":"+DateTimeOffset.Now.ToUnixTimeSeconds()+",\"cpu_temp\":78,\"cpu_power\":60,\"gpu_temp\":64,\"gpu_power\":77}";}
  [STAThread] static int Main(string[] args) {
    try {
      var a=Assembly.LoadFrom(args[0]);
      RuntimeHelpers.RunModuleConstructor(a.ManifestModule.ModuleHandle);
      string root=Directory.CreateDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"previewfeed-"+Guid.NewGuid().ToString("N"))).FullName;
      path=Path.Combine(root,"metrics.json");
      using(var form=new Form{ClientSize=new Size(2400,200)})
      using(var timer=(System.Windows.Forms.Timer)a.EntryPoint.DeclaringType.GetMethod("AttachPreview",BindingFlags.NonPublic|BindingFlags.Static).Invoke(null,new object[]{form,root})){
        timer.Interval=100;
        box=form.Controls.OfType<PictureBox>().Single();
        var empty=Render(null);var good=Render(Fresh());
        if(empty==good)throw new Exception("missing live display");
        foreach(var broken in new[]{"","{","null","{\"ts\":1,\"cpu_temp\":87}",new string('x',5000)}){
          if(Render(broken)!=empty || Render(Fresh())!=good)throw new Exception("fault recovery");
        }
        using(var locked=File.Open(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
          if(Render(null)!=empty)throw new Exception("locked feed");
        if(Render(Fresh())!=good)throw new Exception("cannot recover from lock");
        Console.WriteLine("PASS missing, empty, truncated, null, stale, oversized, locked and fresh feed recovery");
      }
      return 0;
    }catch(Exception ex){Console.WriteLine(ex);return 1;}
  }
}
