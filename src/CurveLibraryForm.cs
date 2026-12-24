using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using static OmenSuperHub.StudioUi;

namespace OmenSuperHub {
  internal sealed class CurveLibraryForm : Form {
    readonly CurveLibrary library;
    readonly Dictionary<string,string> presets;
    readonly Action<string,string> bind;
    readonly int cpuMax, gpuMax, fanMax;
    readonly bool preview;
    readonly float scale;
    readonly Font body, heading, bold, section;
    readonly ListBox list = new ListBox();
    readonly StudioChoice slot;
    readonly Label libraryCount;
    readonly StudioBadge countBadge;
    int hovered=-1;bool hoverGpu;
    readonly Label status = new Label(), title = new Label(), usage = new Label();
    readonly Panel plot = new DoubleBufferedPanel();
    readonly Button assign, release, edit, rename, delete, copy;
    FanCurveProfile selectedProfile;
    readonly HashSet<string> boundIds = new HashSet<string>(StringComparer.Ordinal);
    sealed class DoubleBufferedPanel : Panel { public DoubleBufferedPanel() { DoubleBuffered = true; } }
    CurveEntry Selected => list.SelectedItem as CurveEntry;
    string Slot => slot.SelectedItem as string;

    internal CurveLibraryForm(CurveLibrary library, Dictionary<string,string> presets, string currentPreset,
        Action<string,string> bind, int cpuMax, int gpuMax, int fanMax, bool preview) {
      this.library=library;
      CaptionTheme(this);
      this.presets=presets;
      this.bind=bind;
      this.cpuMax=cpuMax; this.gpuMax=gpuMax; this.fanMax=fanMax; this.preview=preview;
      scale = StudioUi.Dpi();
      AutoScaleMode=AutoScaleMode.None;
      Text=preview ? "风扇曲线库 · 仅试用" : "风扇曲线库";
      StartPosition=FormStartPosition.CenterScreen;
      Icon=Properties.Resources.fan;
      BackColor=Page; ForeColor=Ink;
      Font=body=MakeUiFont(FontBody,scale);
      heading=MakeUiFont(FontTitle,scale,true);
      section=MakeUiFont(FontCardTitle,scale,true);
      bold=MakeUiFont(FontBody,scale,true);
      ClientSize=new Size(Px(984),Px(662));
      FormBorderStyle=FormBorderStyle.FixedDialog; MaximizeBox=false; MinimizeBox=false;
      AutoScroll=true;AutoScrollMinSize=ClientSize;
      HandleCreated+=(s,e)=>ApplyScrollTheme(this);
      var work=Screen.FromPoint(Cursor.Position).WorkingArea;
      Size=new Size(Math.Min(Width,work.Width),Math.Min(Height,work.Height));
      LabelAt("风扇曲线",22,12,240,38,heading);
      LabelAt("选择曲线查看温度与转速的关系。双击模板可创建副本。",23,48,620,24).ForeColor=Muted;
      var note=new StudioBadge(scale,preview?"试用模式 · 不控制风扇":"自动转速模式下生效");
      Place(note,680,18,282,28);

      var libraryCard=Section(22,85,297,507);
      libraryCount=LabelAt("曲线库",17,12,72,30,section,libraryCard);
      countBadge=new StudioBadge(scale,"0"){Align=StringAlignment.Near};
      Place(countBadge,82,14,56,26,libraryCard);
      list.BorderStyle=BorderStyle.None;list.IntegralHeight=false;list.DrawMode=DrawMode.OwnerDrawFixed;
      list.ItemHeight=Px(43);list.DrawItem+=DrawEntry;list.AccessibleName="风扇曲线库";
      list.HandleCreated+=(s,e)=>ApplyScrollTheme(list);
      Place(list,11,51,275,351,libraryCard);
      copy=ActionButton("复制为新曲线",15,408,267,Copy,false,libraryCard);
      rename=ActionButton("重命名",15,454,129,RenameEntry,false,libraryCard);
      delete=ActionButton("删除",153,454,129,DeleteEntry,false,libraryCard);

      var graph=Section(334,85,628,359);
      Place(title,18,13,450,37,graph);title.Font=heading;
      edit=ActionButton("编辑曲线",482,13,127,Edit,true,graph);
      Place(plot,14,58,600,248,graph);
      plot.Paint+=PaintChart;
      plot.AccessibleName="CPU 与 GPU 温度转速曲线";
      plot.MouseMove+=(s,e)=>HoverPoint(e.Location);
      plot.MouseLeave+=(s,e)=>{if(hovered!=-1){hovered=-1;plot.Invalidate();}};
      Place(usage,19,308,588,38,graph);usage.ForeColor=Muted;
      var assignment=Section(334,456,628,136);
      LabelAt("预设分配",18,10,140,33,section,assignment);
      Place(status,160,10,449,33,assignment);status.TextAlign=ContentAlignment.MiddleRight;status.ForeColor=AccentText;
      slot=new StudioChoice(scale,presets.Keys.ToArray()){AccessibleName="目标预设",Display=key=>presets[key]};
      slot.SelectedItem=currentPreset!=null && presets.ContainsKey(currentPreset)?currentPreset:presets.Keys.First();
      Place(slot,18,49,202,36,assignment);
      assign=ActionButton("分配给此预设",232,48,183,()=>{bind(Slot,Selected.Id);Sync();},true,assignment);
      release=ActionButton("恢复原曲线",427,48,182,()=>{bind(Slot,null);Sync();},false,assignment);
      LabelAt("仅更改所选预设的曲线，当前运行的预设不变。",18,93,588,28,null,assignment).ForeColor=Muted;
      LabelAt(preview?"更改只保留在本次试用中，关闭控制中心后清除。":"同一条曲线的修改会同步到所有使用它的预设。",23,605,759,37).ForeColor=Muted;
      CancelButton=ActionButton("完成",838,605,124,Close);
      list.SelectedIndexChanged+=(s,e)=>Sync();
      list.DoubleClick+=(s,e)=>{if(Selected!=null){if(Selected.BuiltIn)copy.PerformClick();else edit.PerformClick();}};
      slot.SelectedIndexChanged+=(s,e)=>Sync();
      Reload(library.Binding(Slot));
    }

    int Px(int v)=> (int)Math.Round(v*scale);
    StudioCard Section(int x,int y,int w,int h) {
      var card=new StudioCard(scale);Place(card,x,y,w,h);return card;
    }
    void Place(Control c,int x,int y,int w,int h,Control parent=null) {
      c.SetBounds(Px(x),Px(y),Px(w),Px(h));
      if(c is Label l){l.AutoEllipsis=true;l.TextAlign=ContentAlignment.MiddleLeft;l.UseMnemonic=false;}
      if(parent!=null)c.BackColor=Card;
      (parent??this).Controls.Add(c);
    }
    Label LabelAt(string text,int x,int y,int w,int h,Font font=null,Control parent=null){
      var l=new Label{Text=text,Font=font??Font};Place(l,x,y,w,h,parent);return l;
    }
    Button ActionButton(string text,int x,int y,int width,Action onClick,bool primary=false,Control parent=null) {
      var b=new StudioButton(scale,text,null,null){Primary=primary};
      b.Click+=(s,e)=>{
        try{onClick();}
        catch(Exception ex) when(ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException) {
          StudioDialog.Show(this,ex.Message,"风扇曲线库",MessageBoxButtons.OK,MessageBoxIcon.Warning);
        }
      };
      Place(b,x,y,width,38,parent);return b;
    }
    void Reload(string select){
      list.BeginUpdate();
      try{
        list.Items.Clear();
        foreach(var entry in library.Entries)list.Items.Add(entry);
        if(list.Items.Count>0)list.SelectedItem=library.Find(select)??list.Items[0];
      }finally{list.EndUpdate();}
      Sync();
    }
    string[] Users(string id)=>presets.Where(p=>library.Binding(p.Key)==id).Select(p=>p.Value).ToArray();
    void Sync(){
      var e=Selected;
      selectedProfile = e?.Profile;hovered=-1;
      libraryCount.Text="曲线库";
      countBadge.Text=list.Items.Count.ToString();
      boundIds.Clear();
      foreach(var p in presets) { var bid = library.Binding(p.Key); if (bid != null) boundIds.Add(bid); }
      bool custom=e!=null && !e.BuiltIn;
      copy.Enabled=e!=null;
      rename.Enabled=edit.Enabled=custom;
      var users=custom?Users(e.Id):new string[0];
      delete.Enabled=custom && users.Length==0;
      title.Text=e?.Name??"没有可用的曲线模板";
      string assigned=library.Binding(Slot);
      release.Enabled=assigned!=null;
      assign.Enabled=custom && assigned!=e.Id;
      assign.Text=custom && assigned==e.Id?"已分配":"分配给此预设";
      status.Text=presets[Slot]+"   /   "+(library.Find(assigned)?.Name??"预设原曲线");
      usage.Text=custom?(users.Length==0?"尚未分配。可编辑曲线，也可直接分配给下方预设。":
        "已分配给   "+string.Join("、",users)+"    ·    解除全部分配后可删除"):
        "内置模板只读，复制为新曲线后即可独立编辑和分配。";
      plot.Invalidate();list.Invalidate();
    }
    void DrawEntry(object sender,DrawItemEventArgs e) {
      if(e.Index<0 || e.Index>=list.Items.Count)return;
      var entry=(CurveEntry)list.Items[e.Index];
      var g=e.Graphics;var saveState=g.Save();
      g.TranslateTransform(e.Bounds.X,e.Bounds.Y);Begin(g,scale);
      bool selected=(e.State&DrawItemState.Selected)!=0;
      float w=e.Bounds.Width/scale,h=e.Bounds.Height/scale;
      using(var brush=new SolidBrush(Card))g.FillRectangle(brush,0,0,w,h);
      if(selected){
        Box(g,1,1,w-2,h-2,6,StudioUi.Selected);
        Box(g,2,h/2-8,3,16,1.5f,Mint);
      }
      var color=selected?AccentText:entry.BuiltIn?Muted:Ink;
      Dot(g,selected?Mint:(entry.BuiltIn?Soft:Violet),18,h/2,3);
      StudioUi.Label(g,entry.Name,31,0,w-100,h,13,color,false);
      StudioUi.Label(g,entry.BuiltIn?"模板":boundIds.Contains(entry.Id)?"已分配":"自定义",w-69,0,56,h,11.5f,
        entry.BuiltIn?Soft:boundIds.Contains(entry.Id)?AccentText:Violet,false,StringAlignment.Far);
      g.Restore(saveState);
    }

    const int x0=49,x1=573,y0=52,y1=210;
    PointF Project(FanCurvePoint p) {
      float maxRpm=(float)Math.Ceiling(fanMax/1000d)*1000;
      return new PointF(x0+(x1-x0)*(float)p.Temperature/Math.Max(cpuMax,gpuMax),
        y1-(y1-y0)*p.FanSpeed/maxRpm);
    }
    void HoverPoint(Point location){
      if(selectedProfile==null)return;
      int best=-1;bool gpu=false;float limit=18*18;
      void Find(List<FanCurvePoint> pts,bool isGpu){
        for(int i=0;i<pts.Count;i++){
          var p=Project(pts[i]);
          float dx=location.X/scale-p.X,dy=location.Y/scale-p.Y;
          float dist=dx*dx+dy*dy;
          if(dist<=limit){limit=dist;best=i;gpu=isGpu;}
        }
      }
      Find(selectedProfile.CpuPoints,false);Find(selectedProfile.GpuPoints,true);
      if(hovered!=best || hoverGpu!=gpu){hovered=best;hoverGpu=gpu;plot.Invalidate();}
    }
    void PaintChart(object sender,PaintEventArgs e){
      var data=selectedProfile;
      if(data==null)return;
      var g=e.Graphics;Begin(g,scale);
      int ceiling=(int)Math.Ceiling(fanMax/1000d)*1000;
      int xmax=Math.Max(cpuMax,gpuMax);
      float px=Hair(g);
      StudioUi.Label(g,"RPM",4,2,50,30,11,Soft,true,StringAlignment.Near,"Segoe UI");
      if(hovered<0)StudioUi.Label(g,"悬停查看节点",61,2,265,30,12,Soft);
      else{
        var node=(hoverGpu?data.GpuPoints:data.CpuPoints)[hovered];
        var p=Project(node);
        Color hc=hoverGpu?Violet:Mint;
        string tag=hoverGpu?"GPU":"CPU";
        string tempText=node.Temperature+" °C";
        string rpmText=node.FanSpeed+" RPM";
        float cx=61;
        StudioUi.Label(g,tag,cx,2,36,30,13,hc,true,StringAlignment.Near,"Segoe UI");
        cx+=MeasureText(g,tag,13,true,"Segoe UI")+10;
        StudioUi.Label(g,tempText,cx,2,64,30,13,Ink,true,StringAlignment.Near,"Segoe UI");
        cx+=MeasureText(g,tempText,13,true,"Segoe UI")+6;
        StudioUi.Label(g,"·",cx,2,14,30,13,Soft,false,StringAlignment.Center);
        cx+=14;
        StudioUi.Label(g,rpmText,cx,2,96,30,13,Ink,true,StringAlignment.Near,"Segoe UI");
        using(var pen=new Pen(Soft,px){DashPattern=new[]{2f,3f}})
          g.DrawLine(pen,p.X,y0,p.X,y1);
      }
      for(int i=0;i<=4;i++){
        float y=Snap(y1-(y1-y0)*i/4f,px);
        using(var grid=new Pen(i==0?Divider:GridLine,px)) g.DrawLine(grid,x0,y,x1,y);
        StudioUi.Label(g,(ceiling*i/4).ToString(),0,y-11,39,22,11,Soft,false,StringAlignment.Far,"Segoe UI");
      }
      for(int i=0;i<=5;i++){
        float x=x0+(x1-x0)*i/5f;
        StudioUi.Label(g,(xmax*i/5)+"°C",x-24,y1+6,48,24,11,Soft,false,StringAlignment.Center,"Segoe UI");
      }
      void Series(List<FanCurvePoint> points,Color color,int offset,string label,bool gpu) {
        var pts=points.Select(Project).ToArray();
        bool primary=hovered>=0?(gpu==hoverGpu):!gpu;
        Color lineColor=primary?color:Color.FromArgb(150,color);
        Dot(g,color,offset+4,17,3.5f);
        StudioUi.Label(g,label,offset+13,2,34,30,12,color,true,StringAlignment.Near,"Segoe UI");
        StudioUi.Label(g,points.Count+" 点",offset+47,2,54,30,12,Soft);
        if(pts.Length<2)return;
        using(var pen=new Pen(lineColor,2f){LineJoin=LineJoin.Round,StartCap=LineCap.Round,EndCap=LineCap.Round}) {
          if(primary) {
            float top=pts.Min(pt=>pt.Y);
            using(var path=new GraphicsPath())
            using(var wash=new LinearGradientBrush(new RectangleF(0,top-1,1,Math.Max(2,y1-top+2)),
                Color.FromArgb(IsLight?40:56,color),Color.FromArgb(0,color),90f)) {
              path.AddLines(pts);path.AddLine(pts.Last().X,y1,pts.First().X,y1);path.CloseFigure();
              g.FillPath(wash,path);
            }
          }
          g.DrawLines(pen,pts);
        }
        for(int i=0;i<pts.Length;i++) {
          var pt=pts[i];
          bool active=i==hovered && gpu==hoverGpu;
          if(active)Dot(g,Color.FromArgb(IsLight?32:40,color),pt.X,pt.Y,10);
          Dot(g,lineColor,pt.X,pt.Y,active?6f:4.5f);
          Dot(g,Card,pt.X,pt.Y,active?3.5f:2.5f);
        }
      }
      Series(data.CpuPoints,Mint,366,"CPU",false);
      Series(data.GpuPoints,Violet,482,"GPU",true);
    }
    string Ask(string caption,string value){
      using(var dialog=new Form{Text=caption,Font=Font,Icon=Icon,AutoScaleMode=AutoScaleMode.None,
        BackColor=Page,ForeColor=Ink,FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,
        MinimizeBox=false,ShowInTaskbar=false,StartPosition=FormStartPosition.CenterParent,ClientSize=new Size(Px(410),Px(170))}){
        CaptionTheme(dialog);
        dialog.Paint+=(s,e)=> {
          var g=e.Graphics;
          Begin(g,scale);
          Label(g,caption,20,18,370,24,FontBody,Ink,true);
          using(var fb=new SolidBrush(SurfaceAlt)) g.FillRectangle(fb,0,110,410,60);
          using(var pen=new Pen(Divider,Hair(g))) g.DrawLine(pen,0,110,410,110);
        };
        var input=new StudioTextBox(scale,value){MaxLength=32,BackColor=Page};
        input.InnerBox.AccessibleName="曲线名称";
        input.SetBounds(Px(20),Px(52),Px(370),Px(36));
        var yes=new StudioButton(scale,"确定",null,null){Primary=true,BackColor=SurfaceAlt,DialogResult=DialogResult.OK};
        var no=new StudioButton(scale,"取消",null,null){BackColor=SurfaceAlt,DialogResult=DialogResult.Cancel};
        yes.SetBounds(Px(296),Px(124),Px(94),Px(BtnHeight));no.SetBounds(Px(194),Px(124),Px(94),Px(BtnHeight));
        dialog.Controls.AddRange(new Control[]{input,yes,no});dialog.AcceptButton=yes;dialog.CancelButton=no;
        dialog.Shown+=(s,e)=>input.SelectAllAndFocus();
        return dialog.ShowDialog(this)==DialogResult.OK?input.Text:null;
      }
    }
    void Copy(){
      var old=Selected;
      string prefix=old.Name.Substring(0,Math.Min(23,old.Name.Length))+" 副本",name=prefix;
      for(int i=2;library.Entries.Any(e=>string.Equals(e.Name,name,StringComparison.OrdinalIgnoreCase));i++)name=prefix+" "+i;
      string label=Ask("复制为新曲线",name);
      if(label!=null)Reload(library.Create(label,old.Profile).Id);
    }
    void RenameEntry(){
      var e=Selected;
      var label=Ask("重命名曲线",e.Name);
      if(label==null)return;
      library.Rename(e.Id,label);Reload(e.Id);
    }
    void DeleteEntry(){
      var e=Selected;
      if(StudioDialog.Show(this,"删除曲线“"+e.Name+"”？","风扇曲线库",MessageBoxButtons.YesNo,MessageBoxIcon.Question,
        MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
      library.Delete(e.Id);Reload(library.Binding(Slot));
    }
    void Edit(){
      var e=Selected;
      using(var editor=new FanCurveForm(e.Profile,cpuMax,gpuMax,fanMax,"编辑曲线 · "+e.Name,
        profile=>library.Update(e.Id,profile),preview)){
        if(editor.ShowDialog(this)!=DialogResult.OK)return;
      }
      foreach(var slotKey in presets.Keys.Where(k=>library.Binding(k)==e.Id))bind(slotKey,e.Id);
      Reload(e.Id);
    }
    protected override void Dispose(bool disposing){
      base.Dispose(disposing);
      if(disposing){heading?.Dispose();section?.Dispose();bold?.Dispose();body?.Dispose();}
    }
  }
}
