using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace OmenSuperHub {
  internal sealed class OverlayLayout {
    internal static readonly Dictionary<string,string> Fields = new Dictionary<string,string> {
      {"cpuTemp","CPU 温度"},{"cpuPower","CPU 功耗"},{"gpuTemp","GPU 温度"},{"gpuPower","GPU 功耗"},
      {"ram","内存占用"},{"fan","风扇转速"},{"cpuClock","CPU 频率"},{"gpuClock","GPU 频率"},{"preset","当前预设"}
    };
    public bool Enabled { get; set; }
    public List<string> Items { get; set; } = new List<string>{"cpuTemp","cpuPower","gpuTemp","gpuPower","ram"};
    public string Flow { get; set; } = "row";
    public string Font { get; set; } = "Segoe UI";
    public int Gap { get; set; } = 10;
    public int Opacity { get; set; } = 100;
    public int Outline { get; set; } = 1;
    public int Warm { get; set; } = 72;
    public int Hot { get; set; } = 84;
    public string Accent { get; set; } = "#83F7D7";
    public bool Dark { get; set; }

    internal OverlayLayout Clone() {
      var copy=(OverlayLayout)MemberwiseClone();
      copy.Items=new List<string>(Items);
      return copy;
    }
    internal void Validate() {
      if(Items==null || Items.Count==0 || Items.Any(x=>x==null || !Fields.ContainsKey(x)) || Items.Distinct().Count()!=Items.Count)
        throw new InvalidDataException("请至少选择一项，指标不可重复。");
      if((Flow!="row" && Flow!="wrap" && Flow!="column") ||
         (Font!="Segoe UI" && Font!="Consolas" && Font!="Microsoft YaHei UI") ||
         Accent==null || !Regex.IsMatch(Accent,@"\A#[0-9a-fA-F]{6}\z") ||
         Gap<3 || Gap>20 || Opacity<35 || Opacity>100 || Outline<0 || Outline>3)
        throw new InvalidDataException("请检查布局、颜色、字体、间距、描边和透明度。");
      if(Warm<40 || Warm>95 || Hot<45 || Hot>105 || Hot<=Warm)
        throw new InvalidDataException("高温阈值应高于预警阈值。");
    }

    // Widths are independent of the sample, so a change in digit count cannot move the overlay.
    int Columns => Flow=="row"?Items.Count:Flow=="column"?1:(Items.Count+1)/2;
    bool Compact(int i) => i%Columns!=0 && (
      (Items[i]=="cpuPower" && Items[i-1]=="cpuTemp") ||
      (Items[i]=="gpuPower" && Items[i-1]=="gpuTemp") ||
      (Items[i]=="cpuClock" && (Items[i-1]=="cpuTemp" || Items[i-1]=="cpuPower")) ||
      (Items[i]=="gpuClock" && (Items[i-1]=="gpuTemp" || Items[i-1]=="gpuPower")));
    int Width(int i) {
      switch(Items[i]) {
        case "preset": return 98;
        case "fan": return 90;
        case "cpuClock": case "gpuClock": return Compact(i)?74:104;
        case "ram": return 72;
        case "gpuPower": case "cpuPower": return Compact(i)?42:72;
        default: return 64;
      }
    }
    Size LogicalSize() {
      int width=0,row=0;
      for(int i=0;i<Items.Count;i++) {
        row=i%Columns==0?Width(i):row+Gap+Width(i);
        width=Math.Max(width,row);
      }
      return new Size(width+10,6+24*((Items.Count+Columns-1)/Columns));
    }
    static Size Pixels(Size size,float scale) => new Size(Math.Max(1,(int)Math.Round(size.Width*scale)),Math.Max(1,(int)Math.Round(size.Height*scale)));
    internal static Rectangle Target(OverlayLayout layout,Rectangle area,string loc,int textSize,float dpi,out float scale) {
      if(layout==null || !layout.Enabled)return MonitorOverlay.GetTarget(area,loc,textSize,dpi,out scale);
      var size=layout.LogicalSize();
      scale=Math.Min(dpi*(textSize<=0?1:Math.Max(24,Math.Min(textSize,72))/40f),
        Math.Min((float)area.Width/size.Width,(float)area.Height/size.Height));
      return OverlayPlacement.Resolve(area,Pixels(size,scale),Math.Max(1,(int)Math.Round(14*dpi)),loc);
    }

    static string Number(double? value,string unit) => value.HasValue && !double.IsInfinity(value.Value) && !double.IsNaN(value.Value)
      ? value.Value.ToString("0",CultureInfo.InvariantCulture)+unit : "—";
    static int RoundKey(double? value) => value.HasValue && !double.IsInfinity(value.Value) && !double.IsNaN(value.Value)
      ? (int)Math.Round(value.Value,MidpointRounding.AwayFromZero) : int.MinValue;
    int HeatTier(double? value) => value>=Hot?2:value>=Warm?1:0;
    Color Heat(double? value,Color normal) => value>=Hot?(Dark?Color.Maroon:Color.FromArgb(255,106,99)):
      value>=Warm?(Dark?Color.SaddleBrown:Color.FromArgb(255,200,91)):normal;

    // Ignore hidden metrics and sub-integer float noise while tracking temperature tier changes.
    internal bool Matches(MonitorSample a,MonitorSample b,string previousName,string name) {
      foreach(string field in Items) {
        switch(field) {
          case "cpuTemp": if(RoundKey(a.CpuTemp)!=RoundKey(b.CpuTemp) || HeatTier(a.CpuTemp)!=HeatTier(b.CpuTemp))return false;break;
          case "gpuTemp": if(RoundKey(a.GpuTemp)!=RoundKey(b.GpuTemp) || HeatTier(a.GpuTemp)!=HeatTier(b.GpuTemp))return false;break;
          case "cpuPower": if(RoundKey(a.CpuPower)!=RoundKey(b.CpuPower))return false;break;
          case "gpuPower": if(RoundKey(a.GpuPower)!=RoundKey(b.GpuPower))return false;break;
          case "cpuClock": if(RoundKey(a.CpuClock)!=RoundKey(b.CpuClock))return false;break;
          case "gpuClock": if(RoundKey(a.GpuClock)!=RoundKey(b.GpuClock))return false;break;
          case "ram": if(a.Ram!=b.Ram)return false;break;
          case "fan": if(RoundKey(a.FanRpm)!=RoundKey(b.FanRpm))return false;break;
          case "preset": if(previousName!=name)return false;break;
        }
      }
      return true;
    }

    sealed class LayoutScratch : IDisposable {
      internal readonly Dictionary<string,FontFamily> Families=new Dictionary<string,FontFamily>(StringComparer.Ordinal);
      internal readonly FontFamily Chinese=new FontFamily("Microsoft YaHei UI");
      internal readonly StringFormat Format=(StringFormat)StringFormat.GenericTypographic.Clone();
      internal readonly Pen OutlinePen=new Pen(Color.Black,1.35f){LineJoin=LineJoin.Round};
      internal readonly SolidBrush Brush=new SolidBrush(Color.White);
      internal readonly GraphicsPath Path=new GraphicsPath();
      internal readonly Matrix Transform=new Matrix();
      internal FontFamily Family(string name) {
        if(!Families.TryGetValue(name,out var family)){family=new FontFamily(name);Families[name]=family;}
        return family;
      }
      public void Dispose() {
        foreach(var f in Families.Values)f.Dispose();
        Chinese.Dispose();Format.Dispose();OutlinePen.Dispose();Brush.Dispose();Path.Dispose();Transform.Dispose();
      }
    }
    static LayoutScratch cachedScratch;

    internal static Bitmap RenderPreview(OverlayLayout layout,MonitorSample sample,float scale) {
      if(layout==null || !layout.Enabled)return MonitorOverlay.Render(sample,scale);
      var size=Pixels(layout.LogicalSize(),scale);
      var image=new Bitmap(size.Width,size.Height,PixelFormat.Format32bppPArgb);
      try {
        layout.Draw(image,sample,scale,sample.Preset);
        if(layout.Opacity<100) {
          using(var original=(Bitmap)image.Clone())
          using(var g=Graphics.FromImage(image))
          using(var alpha=new ImageAttributes()) {
            alpha.SetColorMatrix(new ColorMatrix { Matrix33=layout.Opacity/100f });
            g.CompositingMode=CompositingMode.SourceCopy;
            g.DrawImage(original,new Rectangle(Point.Empty,size),0,0,size.Width,size.Height,GraphicsUnit.Pixel,alpha);
          }
        }
        return image;
      } catch {image.Dispose();throw;}
    }
    internal void Draw(Bitmap image,MonitorSample s,float scale,string preset) {
      var scratch=Interlocked.Exchange(ref cachedScratch,null) ?? new LayoutScratch();
      try {
        using(var g=Graphics.FromImage(image)) {
          g.Clear(Color.Transparent);
          g.SmoothingMode=SmoothingMode.AntiAlias;
          g.ScaleTransform(scale,scale);
          var font=scratch.Family(Font);
          var chinese=scratch.Chinese;
          var format=scratch.Format;
          var pen=scratch.OutlinePen;
          pen.Color=Color.FromArgb(215,Dark?Color.White:Color.Black);
          pen.Width=Math.Max(0.1f,Outline*1.35f);
          var brush=scratch.Brush;
          var path=scratch.Path;
          var matrix=scratch.Transform;
          Color accent=ColorTranslator.FromHtml(Accent),normal=Dark?Color.FromArgb(15,23,35):Color.White;
          int x=5,y=15;
          for(int i=0;i<Items.Count;i++) {
            if(i>0 && i%Columns==0){y+=24;x=5;}
            string item=Items[i],label="",value;
            Color ink=normal;
            switch(item) {
              case "cpuTemp": label="CPU";value=Number(s.CpuTemp,"°");ink=Heat(s.CpuTemp,normal);break;
              case "gpuTemp": label="GPU";value=Number(s.GpuTemp,"°");ink=Heat(s.GpuTemp,normal);break;
              case "cpuPower": label=Compact(i)?"":"CPU";value=Number(s.CpuPower,"W");break;
              case "gpuPower": label=Compact(i)?"":"GPU";value=Number(s.GpuPower,"W");break;
              case "cpuClock": label=Compact(i)?"":"CPU";value=Number(s.CpuClock," MHz");break;
              case "gpuClock": label=Compact(i)?"":"GPU";value=Number(s.GpuClock," MHz");break;
              case "ram": label="RAM";value=Number(s.Ram,"%");break;
              case "fan": label="FAN";value=Number(s.FanRpm," rpm");break;
              default:
                value=string.IsNullOrWhiteSpace(preset)?"—":preset;
                var info=new StringInfo(value);
                if(info.LengthInTextElements>6)value=info.SubstringByTextElements(0,5)+"…";
                ink=accent;break;
            }
            int offset=label.Length==0?0:32;
            if(offset!=0)Text(label,font,13,x,28,accent);
            Text(value,item=="preset"?chinese:font,16,x+offset,Width(i)-offset,ink);
            x+=Width(i)+Gap;
          }
          void Text(string text,FontFamily family,float em,int left,int max,Color color) {
            path.Reset();
            path.AddString(text,family,(int)FontStyle.Bold,em,Point.Empty,format);
            var bounds=path.GetBounds();
            if(bounds.Width<=0)return;
            float ratio=Math.Min(1,max/bounds.Width);
            matrix.Reset();
            matrix.Scale(ratio,1,MatrixOrder.Append);
            matrix.Translate(left-bounds.Left*ratio,y-bounds.Top-bounds.Height/2,MatrixOrder.Append);
            path.Transform(matrix);
            if(Outline>0)g.DrawPath(pen,path);
            brush.Color=color;
            g.FillPath(brush,path);
          }
        }
      } finally {
        var previous=Interlocked.Exchange(ref cachedScratch,scratch);
        previous?.Dispose();
      }
    }
  }
}
