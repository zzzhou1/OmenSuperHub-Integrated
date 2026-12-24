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
    internal static List<MonitorSample> Recent(string root,double now,int windowSeconds=60) {
      int span=Math.Max(60,Math.Min(300,windowSeconds));
      var result=new List<MonitorSample>();
      foreach(var day in new[]{DateTime.Today.AddDays(-1),DateTime.Today}) {
        if(day!=DateTime.Today && DateTime.Now.TimeOfDay.TotalSeconds>span+10)continue;
        try {
          string path=Path.Combine(root,"history",day.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)+".csv");
          using(var file=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)) {
            int tailBytes=span>60?65536:16384;
            file.Position=Math.Max(0,file.Length-tailBytes);
            using(var reader=new StreamReader(file)) {
              reader.ReadLine(); // header or truncated first line
              for(string line;(line=reader.ReadLine())!=null;) {
                var v=line.Split(',');
                if(v.Length!=11)continue;
                double? Read(int i) => double.TryParse(v[i],NumberStyles.Float,CultureInfo.InvariantCulture,out double n)
                  && n>=0 && n<=253402300800d?(double?)n:null;
                var ts=Read(0);
                if(!ts.HasValue || ts<now-span || ts>now || result.Count>0 && ts<=result.Last().Ts)continue;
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
    internal int WindowSeconds {get;private set;}=60;
    internal bool MicaBackdrop {get;set;}
    internal int Count => points.Count;
    double end;
    int hoverX=-1;
    bool inPlot;
    double? hoveredTs;
    MonitorSample latest, frozenLatest;
    int cpuSevLevel, gpuSevLevel;
    const int LeftX=24,RightX=470,TopY=104,BottomY=272;
    internal CenterTrend(float scale) {
      dpi=scale;BackColor=Page;DoubleBuffered=true;
      AccessibleName="最近 CPU 与 GPU 趋势";Cursor=Cursors.Cross;
    }
    internal void Seed(List<MonitorSample> rows) {
      points.Clear();
      if(rows!=null)points.AddRange(rows);
      hoveredTs=null;
      var last=points.Count>0?points[points.Count-1]:null;
      cpuSevLevel=AdvanceThermalLevel(last?.CpuTemp,85.0,95.0,0);
      gpuSevLevel=AdvanceThermalLevel(last?.GpuTemp,78.0,88.0,0);
      Invalidate();
    }
    internal void SetWindowSeconds(int seconds) {
      int next=seconds>=300?300:60;
      if(WindowSeconds==next)return;
      WindowSeconds=next;
      hoveredTs=null;
      Invalidate();
    }
    internal void UpdateSample(MonitorSample sample,double now) {
      if(Frozen)return;
      latest=sample;end=now;
      cpuSevLevel=AdvanceThermalLevel(sample?.CpuTemp,85.0,95.0,cpuSevLevel);
      gpuSevLevel=AdvanceThermalLevel(sample?.GpuTemp,78.0,88.0,gpuSevLevel);
      if(sample!=null && sample.Ts>0 && (points.Count==0 || points.Last().Ts<sample.Ts))points.Add(sample);
      points.RemoveAll(p=>p.Ts<end-305 || p.Ts>end+1);
      if(points.Count>360)points.RemoveRange(0,points.Count-360);
      if(inPlot)hoveredTs=PickAt(hoverX)?.Ts;
      Invalidate();
    }
    internal void ChangeMode(bool power){Power=power;Invalidate();}
    internal void Freeze(bool value){
      if(Frozen==value)return;
      Frozen=value;
      frozenLatest=value?latest:null;
      Invalidate();
    }
    MonitorSample PickAt(int x) {
      if(x<0 || points.Count==0)return null;
      double minTs=end-WindowSeconds;
      MonitorSample best=null;
      float bestDist=float.MaxValue;
      foreach(var p in points) {
        if(p.Ts<minTs)continue;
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
    float X(MonitorSample s) => RightX-(float)Math.Max(0,end-s.Ts)*(RightX-LeftX)/(float)WindowSeconds;

    void ComputeRange(out int yMin,out int yMax) {
      double lo=double.MaxValue, hi=double.MinValue;
      double minTs=end-WindowSeconds;
      void Scan(MonitorSample s) {
        if(s==null)return;
        for(int k=0;k<2;k++) {
          var v=Reading(s,k==1);
          if(v.HasValue && v.Value>=0 && v.Value<=400) {
            if(v.Value<lo)lo=v.Value;
            if(v.Value>hi)hi=v.Value;
          }
        }
      }
      foreach(var p in points) if(p.Ts>=minTs) Scan(p);
      Scan(latest);
      if(Power) {
        yMin=0;
        yMax=hi>double.MinValue?Math.Max(40,20*(int)Math.Ceiling((hi+5.0)/20.0)):80;
        if(yMax>400)yMax=400;
        return;
      }
      if(hi<=double.MinValue) {
        yMin=20;yMax=100;
        return;
      }
      yMin=Math.Max(0,10*(int)Math.Floor((lo-3.0)/10.0));
      yMax=Math.Min(120,10*(int)Math.Ceiling((hi+3.0)/10.0));
      while(yMax-yMin<20) {
        if(yMax+10<=120)yMax+=10;
        else if(yMin-10>=0)yMin-=10;
        else break;
      }
    }

    static float MapY(double val,int yMin,int yMax) {
      double span=Math.Max(1,yMax-yMin);
      double frac=Math.Max(0,Math.Min(1,(val-yMin)/span));
      return BottomY-(float)frac*(BottomY-TopY);
    }

    void BuildSeries(bool gpu,int yMin,int yMax,MonitorSample picked,
        out List<PointF[]> segments,out PointF? latestMarker,out PointF? pickedMarker,out double? latestVal) {
      segments=new List<PointF[]>();
      latestMarker=null;
      pickedMarker=null;
      latestVal=null;
      var cur=new List<PointF>();
      double prev=0;
      double minTs=end-WindowSeconds;
      double maxGap=WindowSeconds>=300?12.0:6.5;
      MonitorSample liveRef=Frozen?frozenLatest:latest;
      bool showLatest=liveRef!=null;
      MonitorSample lastSample=null;
      if(showLatest) {
        for(int i=points.Count-1;i>=0;i--) {
          if(points[i].Ts>=minTs){lastSample=points[i];break;}
        }
      }
      foreach(var s in points) {
        if(s.Ts<minTs)continue;
        var n=Reading(s,gpu);
        if(s.Ts-prev>maxGap || !n.HasValue) {
          if(cur.Count>0){segments.Add(cur.ToArray());cur.Clear();}
        }
        prev=s.Ts;
        if(!n.HasValue)continue;
        var pt=new PointF(X(s),MapY(n.Value,yMin,yMax));
        cur.Add(pt);
        if(lastSample!=null && s==lastSample){latestMarker=pt;latestVal=n.Value;}
        if(picked!=null && s==picked)pickedMarker=pt;
      }
      if(cur.Count>0)segments.Add(cur.ToArray());
      if(showLatest && !latestVal.HasValue)latestVal=Reading(liveRef,gpu);
    }

    static void FillArea(Graphics g,List<PointF[]> segments,Color c,int topAlpha) {
      foreach(var line in segments) {
        if(line.Length<2)continue;
        float top=line.Min(p=>p.Y);
        using(var path=new GraphicsPath())
        using(var wash=new LinearGradientBrush(new RectangleF(0,top-1,1,Math.Max(2,BottomY-top+2)),
            Color.FromArgb(topAlpha,c),Color.FromArgb(0,c),90f)) {
          path.AddCurve(line,0.3f);
          path.AddLine(line.Last().X,BottomY,line.First().X,BottomY);
          path.CloseFigure();
          g.FillPath(wash,path);
        }
      }
    }

    static void StrokeSeries(Graphics g,List<PointF[]> segments,Color c) {
      using(var pen=new Pen(c,2f){LineJoin=LineJoin.Round,StartCap=LineCap.Round,EndCap=LineCap.Round}) {
        foreach(var line in segments) {
          if(line.Length>=2) g.DrawCurve(pen,line,0.3f);
          else if(line.Length==1) Dot(g,c,line[0].X,line[0].Y,2f);
        }
      }
    }

    static void DrawPointMarker(Graphics g,PointF pt,Color c) {
      Dot(g,Color.FromArgb(IsLight?22:28,c),pt.X,pt.Y,8f);
      Dot(g,c,pt.X,pt.Y,4.8f);
      Dot(g,Card,pt.X,pt.Y,2.6f);
    }

    protected override void OnPaint(PaintEventArgs e) {
      var g=e.Graphics;
      if(MicaBackdrop) PaintMicaControlBackdrop(g,this,dpi);
      else using(var bg=new SolidBrush(Page))g.FillRectangle(bg,ClientRectangle);
      Begin(g,dpi);
      float cardW=Math.Max(200,Width/dpi-2), cardH=Math.Max(180,Height/dpi-2);
      FluentCard(g,1,1,cardW,cardH,CardRadius);

      // Stable header (hover never overwrites card title; span/mode shown directly by top-right segmented controls)
      Label(g,Frozen?"趋势已暂停":"硬件趋势",20,14,120,28,FontCardTitle,Ink,true);

      MonitorSample picked=null;
      if(inPlot && hoveredTs.HasValue) {
        foreach(var p in points)if(p.Ts==hoveredTs.Value){picked=p;break;}
      }

      // Live KPI numbers: never resurrect out-of-window stale tail when Frozen or live feed expired.
      var liveRef=Frozen?frozenLatest:latest;
      Color cpuNumColor=Power?Ink:ThermalColorForLevel(liveRef?.CpuTemp,85.0,95.0,cpuSevLevel,Ink);
      Color gpuNumColor=Power?Ink:ThermalColorForLevel(liveRef?.GpuTemp,78.0,88.0,gpuSevLevel,Ink);
      Color cpuPillColor=(!Power && cpuSevLevel>0)?cpuNumColor:DataCpu;
      Color gpuPillColor=(!Power && gpuSevLevel>0)?gpuNumColor:DataGpu;
      foreach(bool gpu in new[]{false,true}) {
        Color c=gpu?DataGpu:DataCpu;
        var val=Reading(liveRef,gpu);
        int x=gpu?262:21;
        Dot(g,c,x+6,70,4);
        Label(g,gpu?"GPU":"CPU",x+16,50,48,40,FontBody,c,true,StringAlignment.Near,"Segoe UI");
        if(gpu && !val.HasValue && liveRef?.GpuState==GpuTelemetryState.Sleeping) {
          Label(g,"休眠",x+62,52,90,34,18,Soft,false,StringAlignment.Near);
        } else {
          MetricOrEmpty(g,val.HasValue?val.Value.ToString(Power?"0.0":"0"):null,Power?"W":"°C",x+62,81,FontMetric,16,gpu?gpuNumColor:cpuNumColor);
        }
      }

      ComputeRange(out int yMin,out int yMax);
      BuildSeries(false,yMin,yMax,picked,out var cpuSegs,out var cpuLatestPt,out var cpuPickedPt,out var cpuLatestVal);
      BuildSeries(true,yMin,yMax,picked,out var gpuSegs,out var gpuLatestPt,out var gpuPickedPt,out var gpuLatestVal);

      // Pass 1: Area washes + 16px left-edge gradient fade (drawn BEFORE gridlines so grid stays crisp)
      FillArea(g,gpuSegs,DataGpu,IsLight?16:24);
      FillArea(g,cpuSegs,DataCpu,IsLight?36:50);
      float minFirstX=float.MaxValue;
      if(cpuSegs.Count>0 && cpuSegs[0].Length>=2)minFirstX=Math.Min(minFirstX,cpuSegs[0][0].X);
      if(gpuSegs.Count>0 && gpuSegs[0].Length>=2)minFirstX=Math.Min(minFirstX,gpuSegs[0][0].X);
      if(minFirstX<float.MaxValue && minFirstX<RightX-20f) {
        float fadeX=Math.Max(LeftX-1f,minFirstX-0.5f);
        var fadeRect=new RectangleF(fadeX,TopY-1f,16f,BottomY-TopY+2f);
        using(var fade=new LinearGradientBrush(new PointF(fadeX,0f),new PointF(fadeX+17f,0f),Card,Color.FromArgb(0,Card)))
          g.FillRectangle(fade,fadeRect);
      }

      // Pass 2: Crisp horizontal gridlines + X-axis ticks
      float px=Hair(g);
      for(int i=0;i<=3;i++) {
        float y=Snap(BottomY-(BottomY-TopY)*i/3f,px);
        using(var pen=new Pen(i==0?Divider:GridLine,px)) g.DrawLine(pen,LeftX,y,RightX,y);
      }
      if(WindowSeconds>=300) {
        for(int i=0;i<=5;i++) {
          Label(g,i==5?"现在":(5-i)+"m",LeftX+i*(RightX-LeftX)/5f-20,BottomY+8,42,24,FontSmall,Soft,false,
            StringAlignment.Center,i==5?"Microsoft YaHei UI":"Segoe UI");
        }
      } else {
        for(int i=0;i<=4;i++) {
          Label(g,i==4?"现在":(60-i*15)+"s",LeftX+i*(RightX-LeftX)/4f-20,BottomY+8,42,24,FontSmall,Soft,false,
            StringAlignment.Center,i==4?"Microsoft YaHei UI":"Segoe UI");
        }
      }

      // Pass 3: Smooth curves + latest markers
      StrokeSeries(g,gpuSegs,DataGpu);
      StrokeSeries(g,cpuSegs,DataCpu);

      if(picked==null) {
        if(gpuLatestPt.HasValue)DrawPointMarker(g,gpuLatestPt.Value,gpuPillColor);
        if(cpuLatestPt.HasValue)DrawPointMarker(g,cpuLatestPt.Value,cpuPillColor);
      }

      // Pass 4: Right-axis latest-value capsules (with vertical anti-overlap) + subtle min/max ticks
      float? cpuPillY=cpuLatestPt.HasValue?(float?)Math.Max(TopY+9f,Math.Min(BottomY-9f,cpuLatestPt.Value.Y)):null;
      float? gpuPillY=gpuLatestPt.HasValue?(float?)Math.Max(TopY+9f,Math.Min(BottomY-9f,gpuLatestPt.Value.Y)):null;
      if(cpuPillY.HasValue && gpuPillY.HasValue) {
        float diff=Math.Abs(cpuPillY.Value-gpuPillY.Value);
        const float minGap=20f;
        if(diff<minGap) {
          float mid=(cpuPillY.Value+gpuPillY.Value)/2f;
          bool cpuAbove=cpuPillY.Value<=gpuPillY.Value;
          float topC=Math.Max(TopY+9f,Math.Min(BottomY-9f-minGap,mid-minGap/2f));
          float botC=topC+minGap;
          if(cpuAbove){cpuPillY=topC;gpuPillY=botC;}
          else {gpuPillY=topC;cpuPillY=botC;}
        }
      }

      bool TopClear() => (!cpuPillY.HasValue || Math.Abs(cpuPillY.Value-TopY)>15f)
                      && (!gpuPillY.HasValue || Math.Abs(gpuPillY.Value-TopY)>15f);
      bool BotClear() => (!cpuPillY.HasValue || Math.Abs(cpuPillY.Value-BottomY)>15f)
                      && (!gpuPillY.HasValue || Math.Abs(gpuPillY.Value-BottomY)>15f);
      if(TopClear()) Label(g,yMax.ToString(),RightX+6,TopY-9,44,18,FontSmall,Soft,false,StringAlignment.Far,"Segoe UI");
      if(BotClear()) Label(g,yMin.ToString(),RightX+6,BottomY-9,44,18,FontSmall,Soft,false,StringAlignment.Far,"Segoe UI");

      void DrawAxisPill(float? cy,double? val,Color c) {
        if(!cy.HasValue || !val.HasValue)return;
        string txt=Power?(val.Value>=100?val.Value.ToString("0"):val.Value.ToString("0")+"W"):val.Value.ToString("0")+"°";
        Box(g,RightX+8,cy.Value-9f,44,18,9,Color.FromArgb(IsLight?26:42,c));
        Label(g,txt,RightX+8,cy.Value-9f,44,18,FontSmall,c,true,StringAlignment.Center,"Segoe UI");
      }
      DrawAxisPill(gpuPillY,gpuLatestVal,gpuPillColor);
      DrawAxisPill(cpuPillY,cpuLatestVal,cpuPillColor);

      // Pass 5: Hover crosshair + floating callout bubble (never overlaps card header)
      if(inPlot && picked!=null) {
        float cx=X(picked);
        using(var pen=new Pen(Soft,px){DashPattern=new[]{2f,3f}}) g.DrawLine(pen,cx,TopY,cx,BottomY);
        if(gpuPickedPt.HasValue)DrawPointMarker(g,gpuPickedPt.Value,DataGpu);
        if(cpuPickedPt.HasValue)DrawPointMarker(g,cpuPickedPt.Value,DataCpu);

        float bw=112f, bh=66f;
        float bx=cx+10f+bw<=RightX-2f?cx+10f:Math.Max(LeftX+2f,cx-10f-bw);
        float anchorY=cpuPickedPt.HasValue && gpuPickedPt.HasValue
          ?(cpuPickedPt.Value.Y+gpuPickedPt.Value.Y)/2f
          :cpuPickedPt.HasValue?cpuPickedPt.Value.Y:gpuPickedPt.HasValue?gpuPickedPt.Value.Y:(TopY+BottomY)/2f;
        float by=Math.Max(TopY+2f,Math.Min(BottomY-bh-2f,anchorY-bh/2f));

        Box(g,bx+1,by+2,bw,bh,6,Color.FromArgb(IsLight?16:60,0,0,0));
        Box(g,bx,by,bw,bh,6,IsLight?Hex(0xFFFFFF):Hex(0x323232),ControlStrokeEdge);
        string ts=DateTimeOffset.FromUnixTimeSeconds((long)picked.Ts).LocalDateTime.ToString("HH:mm:ss");
        Label(g,ts,bx+10,by+5,bw-20,16,FontSmall,Soft,false,StringAlignment.Near,"Segoe UI");

        var cv=Reading(picked,false);
        var gv=Reading(picked,true);
        string unit=Power?" W":"°C";
        string cf=cv.HasValue?cv.Value.ToString(Power?"0.0":"0")+unit:"—";
        string gf=gv.HasValue?gv.Value.ToString(Power?"0.0":"0")+unit:"—";

        Dot(g,DataCpu,bx+13,by+32,3f);
        Label(g,"CPU",bx+21,by+23,32,18,FontSmall,Muted,false,StringAlignment.Near,"Segoe UI");
        Label(g,cf,bx+52,by+23,bw-62,18,FontCaption,Ink,true,StringAlignment.Far,"Segoe UI");

        Dot(g,DataGpu,bx+13,by+51,3f);
        Label(g,"GPU",bx+21,by+42,32,18,FontSmall,Muted,false,StringAlignment.Near,"Segoe UI");
        Label(g,gf,bx+52,by+42,bw-62,18,FontCaption,Ink,true,StringAlignment.Far,"Segoe UI");
      }

      if(cpuSegs.Count==0 && gpuSegs.Count==0)Label(g,"等待监控数据",0,(TopY+BottomY)/2f-20,cardW,40,FontBody,Muted,false,StringAlignment.Center);
    }
  }
}
