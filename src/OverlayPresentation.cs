using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace OmenSuperHub {
  internal sealed partial class MonitorOverlay {
    OverlayLayout lastLayout;
    MonitorSample lastCustom;
    string lastName;

    // Both settings and readings are published as immutable snapshots.
    internal void UpdateLayout(MonitorSample sample,string loc,Screen screen,int size,OverlayLayout layout,string name) {
      if(layout==null || !layout.Enabled) {
        lastLayout=null;lastCustom=null;
        UpdateReading(sample,loc,screen,size);
        return;
      }
      var area=(screen??Screen.PrimaryScreen).WorkingArea;
      var target=OverlayLayout.Target(layout,area,loc,size,GetScale(area),out float scale);
      var prev=lastCustom;
      if(!Visible || lastLayout!=layout || target!=Bounds || scale!=displayedScale || prev==null ||
        !layout.Matches(prev,sample,lastName,name)) {
        var pos=target.Location;
        var frame=target.Size;
        if(EnsureSurface(frame)) {
          layout.Draw(surfaceBmp,sample,scale,name);
          var origin=Point.Empty;
          var blend=new BlendFunction {SourceConstantAlpha=(byte)Math.Round(2.55*layout.Opacity),AlphaFormat=AC_SRC_ALPHA};
          if(!UpdateLayeredWindow(Handle,IntPtr.Zero,ref pos,ref frame,surfaceDc,ref origin,0,ref blend,ULW_ALPHA))return;
        } else {
          using(var image=OverlayLayout.RenderPreview(layout,NamedSample(sample,name),scale))
            if(!Present(image,pos))return;
        }
        hasKey=false;displayed=null;
        lastLayout=layout;lastCustom=sample;lastName=name;displayedScale=scale;
        if(Bounds!=target)UpdateBounds();
        if(!Visible)Show();
      }
      SetWindowPos(Handle,new IntPtr(-1),0,0,0,0,SWP_NOSIZE|SWP_NOMOVE|SWP_NOACTIVATE);
    }

    internal static MonitorSample NamedSample(MonitorSample s,string name) => new MonitorSample {
      CpuTemp=s.CpuTemp,CpuPower=s.CpuPower,GpuTemp=s.GpuTemp,GpuPower=s.GpuPower,
      Ram=s.Ram,FanRpm=s.FanRpm,CpuClock=s.CpuClock,GpuClock=s.GpuClock,Preset=name
    };

    internal void PresentToast(Bitmap image,Point location) {
      if(!Present(image,location))return;
      UpdateBounds();
      if(!Visible)Show();
      SetWindowPos(Handle,new IntPtr(-1),0,0,0,0,SWP_NOSIZE|SWP_NOMOVE|SWP_NOACTIVATE);
    }
  }

  internal sealed class PresetNotice : IDisposable {
    readonly Timer timer=new Timer{Interval=1700};
    MonitorOverlay window;
    internal PresetNotice(){ timer.Tick+=(s,e)=>Clear(); }
    internal void Clear() {
      timer.Stop();
      window?.Dispose();
      window=null;
    }
    public void Dispose(){Clear();timer.Dispose();}
    internal void Show(string name,Screen screen,Rectangle avoid,bool preview) {
      timer.Stop();
      var area=(screen??Screen.PrimaryScreen).WorkingArea;
      float dpi=MonitorOverlay.GetScale(area);
      using(var card=Render(name,dpi,preview)) {
        int pad=(int)(18*dpi);
        var target=new Rectangle(preview?area.Left+(area.Width-card.Width)/2:area.Right-pad-card.Width,
          area.Top+pad,card.Width,card.Height);
        if(target.IntersectsWith(avoid)) {
          target.Y=avoid.Bottom+pad;
          if(target.Bottom>area.Bottom)target.Location=new Point(area.Left+pad,area.Top+pad);
        }
        if(window==null)window=new MonitorOverlay();
        window.PresentToast(card,target.Location);
        timer.Start();
      }
    }

    internal static Bitmap Render(string name,float dpi,bool preview) {
      bool light=StudioUi.IsLight;
      var image=new Bitmap((int)Math.Ceiling(202*dpi),(int)Math.Ceiling(42*dpi),PixelFormat.Format32bppPArgb);
      using(var g=Graphics.FromImage(image))
      using(var path=new GraphicsPath())
      using(var bg=new SolidBrush(Color.FromArgb(242,light?StudioUi.Card:Color.FromArgb(38,40,46))))
      using(var border=new Pen(Color.FromArgb(210,StudioUi.BorderStrong),1f))
      using(var accent=new SolidBrush(StudioUi.Mint))
      using(var ink=new SolidBrush(StudioUi.Ink))
      using(var label=new Font("Microsoft YaHei UI",12,FontStyle.Regular,GraphicsUnit.Pixel))
      using(var value=new Font("Microsoft YaHei UI",15,FontStyle.Bold,GraphicsUnit.Pixel))
      using(var format=new StringFormat{LineAlignment=StringAlignment.Center,Trimming=StringTrimming.EllipsisCharacter,FormatFlags=StringFormatFlags.NoWrap}) {
        g.ScaleTransform(dpi,dpi);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        path.AddArc(1,1,16,16,180,90);path.AddArc(185,1,16,16,270,90);
        path.AddArc(185,25,16,16,0,90);path.AddArc(1,25,16,16,90,90);
        path.CloseFigure();
        g.FillPath(bg,path);
        g.DrawPath(border,path);
        g.FillEllipse(accent,14,18,6,6);
        g.DrawString(preview?"预设预览":"已切换至",label,accent,new RectangleF(28,0,60,41),format);
        g.DrawString(name,value,ink,new RectangleF(91,0,99,41),format);
      }
      return image;
    }
  }
}
