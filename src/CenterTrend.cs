using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using static OmenSuperHub.StudioUi;

namespace OmenSuperHub {
  // Only reads the published files. Never acquire a writer lease or open a hardware reader.
  internal static class CenterFeed {
    internal static MonitorSample Current(string root) {
      try {
        var j=IntegratedEntry.ReadMetrics(root);
        double ts=(double)j["ts"];
        if(!(Math.Abs(MonitorSample.Now-ts)<5))return null;
        return new MonitorSample { Ts=ts,CpuTemp=(double?)j["cpu_temp"],GpuTemp=(double?)j["gpu_temp"],
          CpuPower=(double?)j["cpu_power"],GpuPower=(double?)j["gpu_power"],FanRpm=(double?)j["fan_rpm"],
          CpuClock=(double?)j["cpu_clock"],GpuClock=(double?)j["gpu_clock"],Ram=MonitorSample.MemoryLoad() };
      } catch(Exception e) when(e is IOException || e is UnauthorizedAccessException || e is Newtonsoft.Json.JsonException ||
          e is FormatException || e is ArgumentException || e is OverflowException || e is InvalidCastException) {return null;}
    }
    internal static List<MonitorSample> Recent(string root,double now) {
      var result=new List<MonitorSample>();
      foreach(var day in new[]{DateTime.Today.AddDays(-1),DateTime.Today}) {
        if(day!=DateTime.Today && DateTime.Now.TimeOfDay.TotalSeconds>65)continue;
        try {
          string path=Path.Combine(root,"history",day.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)+".csv");
          using(var file=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)) {
            file.Position=Math.Max(0,file.Length-16384);
            using(var reader=new StreamReader(file)) {
              reader.ReadLine(); // header or truncated first line
              for(string line;(line=reader.ReadLine())!=null;) {
                var v=line.Split(',');
                if(v.Length!=11)continue;
                double? Read(int i) => double.TryParse(v[i],NumberStyles.Float,CultureInfo.InvariantCulture,out double n)
                  && n>=0 && n<=253402300800d?(double?)n:null;
                var ts=Read(0);
                if(!ts.HasValue || ts<now-60 || ts>now || result.Count>0 && ts<=result.Last().Ts)continue;
                result.Add(new MonitorSample{Ts=ts.Value,CpuTemp=Read(2),GpuTemp=Read(3),CpuPower=Read(4),GpuPower=Read(5)});
              }
            }
          }
        } catch(IOException){} catch(UnauthorizedAccessException){}
      }
      return result;
    }
  }

  internal sealed class CenterTrend : Control {
    readonly List<MonitorSample> points=new List<MonitorSample>();
    readonly float dpi;
    internal bool Power {get;private set;}
    internal bool Frozen {get;private set;}
    internal int Count => points.Count;
    double end;
    int hoverX=-1;
    bool inPlot;
    double? hoveredTs;
    MonitorSample latest;
    const int LeftX=24,RightX=500,TopY=116,BottomY=226;
    internal CenterTrend(float scale) {
      dpi=scale;BackColor=Page;DoubleBuffered=true;
      AccessibleName="最近一分钟 CPU 与 GPU 趋势";Cursor=Cursors.Cross;
    }
    internal void Seed(List<MonitorSample> rows) {points.Clear();points.AddRange(rows);hoveredTs=null;}
    internal void UpdateSample(MonitorSample sample,double now) {
      if(Frozen)return;
      latest=sample;end=now;
      if(sample!=null && sample.Ts>0 && (points.Count==0 || points.Last().Ts<sample.Ts))points.Add(sample);
      points.RemoveAll(p=>p.Ts<end-60 || p.Ts>end+1);
      if(points.Count>120)points.RemoveRange(0,points.Count-120);
      if(inPlot)hoveredTs=PickAt(hoverX)?.Ts;
      Invalidate();
    }
    internal void ChangeMode(bool power){Power=power;Invalidate();}
    internal void Freeze(bool value){Frozen=value;Invalidate();}
    MonitorSample PickAt(int x) {
      if(x<0 || points.Count==0)return null;
      MonitorSample best=null;
      float bestDist=float.MaxValue;
      foreach(var p in points) {
        float dist=Math.Abs(X(p)-x);
        if(dist<bestDist){bestDist=dist;best=p;}
      }
      return bestDist<=22f?best:null;
    }
    protected override void OnMouseMove(MouseEventArgs e) {
      base.OnMouseMove(e);
      int x=(int)(e.X/dpi),y=(int)(e.Y/dpi);
      bool nextIn=x>=LeftX && x<=RightX && y>=TopY && y<=BottomY;
      int nextX=nextIn?x:-1;
      double? nextTs=nextIn?PickAt(nextX)?.Ts:null;
      hoverX=nextX;
      if(nextIn!=inPlot || nextTs!=hoveredTs) {
        inPlot=nextIn;
        hoveredTs=nextTs;
        Invalidate();
      }
    }
    protected override void OnMouseLeave(EventArgs e){
      base.OnMouseLeave(e);
      if(inPlot || hoveredTs.HasValue){inPlot=false;hoverX=-1;hoveredTs=null;Invalidate();}
    }
    double? Reading(MonitorSample s,bool gpu) => s==null?null:Power?(gpu?s.GpuPower:s.CpuPower):(gpu?s.GpuTemp:s.CpuTemp);
    float X(MonitorSample s) => RightX-(float)Math.Max(0,end-s.Ts)*(RightX-LeftX)/60;
    protected override void OnPaint(PaintEventArgs e) {
      var g=e.Graphics;
      using(var bg=new SolidBrush(Page))g.FillRectangle(bg,ClientRectangle);
      Begin(g,dpi);
      FluentCard(g,1,1,550,270,8);
      Label(g,!inPlot?(Frozen?"趋势已暂停":"硬件趋势"):"采样时间",20,12,94,32,15,Ink,true);
      MonitorSample picked=null;
      if(inPlot && hoveredTs.HasValue) {
        foreach(var p in points)if(p.Ts==hoveredTs.Value){picked=p;break;}
      }
      Label(g,!inPlot?"近 60 秒":picked==null?"无采样":DateTimeOffset.FromUnixTimeSeconds((long)picked.Ts).LocalDateTime.ToString("HH:mm:ss"),
        106,12,98,32,12,Muted,false,StringAlignment.Near,inPlot && picked!=null?"Segoe UI":"Microsoft YaHei UI");
      int max=Power?80:100;
      foreach(var s in points)foreach(bool gpu in new[]{false,true}) {
        var n=Reading(s,gpu);if(n>max && n<=400)max=20*(int)Math.Ceiling(n.Value/20);
      }
      float px=Hair(g);
      for(int i=0;i<=4;i++){
        float y=Snap(BottomY-(BottomY-TopY)*i/4f,px);
        using(var pen=new Pen(i==0?Divider:GridLine,px)) g.DrawLine(pen,LeftX,y,RightX,y);
        Label(g,(max*i/4).ToString(),504,y-11,32,22,11,Soft,false,StringAlignment.Far,"Segoe UI");
        Label(g,i==4?"现在":(60-i*15)+"s",LeftX+i*(RightX-LeftX)/4-19,231,44,28,11,Soft,false,StringAlignment.Center,i==4?"Microsoft YaHei UI":"Segoe UI");
      }
      if(picked!=null)using(var pen=new Pen(Soft,px){DashPattern=new[]{2f,3f}})g.DrawLine(pen,X(picked),TopY,X(picked),BottomY);
      foreach(bool gpu in new[]{false,true}){
        Color c=gpu?Violet:Mint;
        var value=Reading(inPlot?picked:latest,gpu);
        int x=gpu?268:21;
        Dot(g,c,x+6,75,4);
        Label(g,gpu?"GPU":"CPU",x+16,55,48,40,14,c,true,StringAlignment.Near,"Segoe UI");
        Metric(g,value.HasValue?value.Value.ToString(Power?"0.0":"0"):"—",Power?"W":"°C",x+62,86,32,16,Ink);
        var segment=new List<PointF>();
        PointF? marker=null;
        void Plot(){
          if(segment.Count==0)return;
          if(segment.Count>=2){
            var line=segment.ToArray();
            using(var pen=new Pen(c,2f){LineJoin=LineJoin.Round,StartCap=LineCap.Round,EndCap=LineCap.Round}) {
              if(!gpu) {
                float top=line.Min(p=>p.Y);
                using(var path=new GraphicsPath())
                using(var wash=new LinearGradientBrush(new RectangleF(0,top-1,1,Math.Max(2,BottomY-top+2)),
                    Color.FromArgb(IsLight?40:56,c),Color.FromArgb(0,c),90f)) {
                  path.AddCurve(line,0.3f);
                  path.AddLine(line.Last().X,BottomY,line.First().X,BottomY);
                  path.CloseFigure();
                  g.FillPath(wash,path);
                }
              }
              g.DrawCurve(pen,line,0.3f);
            }
          }else Dot(g,c,segment[0].X,segment[0].Y,2f);
          segment.Clear();
        }
        double prev=0;
        foreach(var s in points) {
          var n=Reading(s,gpu);
          // The existing CSV uses a five-second cadence, live samples arrive every second.
          if(s.Ts-prev>6.5 || !n.HasValue)Plot();
          prev=s.Ts;
          if(!n.HasValue)continue;
          var pt=new PointF(X(s),BottomY-(float)Math.Max(0,Math.Min(1,n.Value/max))*(BottomY-TopY));
          segment.Add(pt);
          if(s==(picked??points.Last()))marker=pt;
        }
        Plot();
        if(marker.HasValue){
          var pt=marker.Value;
          Dot(g,Color.FromArgb(IsLight?32:40,c),pt.X,pt.Y,10);
          Dot(g,c,pt.X,pt.Y,5.5f);
          Dot(g,Card,pt.X,pt.Y,3f);
        }
      }
      if(points.Count==0)Label(g,"等待监控数据",0,145,550,42,14,Muted,false,StringAlignment.Center);
    }
  }
}
