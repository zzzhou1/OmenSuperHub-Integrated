using System;
using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using System.Text;
using System.IO;
using System.Linq;
using System.Collections.Generic;

class FullscreenProbe {
  const BindingFlags F=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
  [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern IntPtr CreateDesktop(string name,IntPtr device,IntPtr mode,uint flags,uint access,IntPtr sa);
  [DllImport("user32.dll",SetLastError=true)] static extern bool SetThreadDesktop(IntPtr desk);
  [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr desk);
  [DllImport("user32.dll")] static extern IntPtr GetThreadDesktop(uint tid);
  [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
  [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern bool GetUserObjectInformation(IntPtr handle,int index,StringBuilder value,int size,out int length);
  [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
  [DllImport("user32.dll")] static extern IntPtr GetActiveWindow();
  [DllImport("user32.dll")] static extern IntPtr GetFocus();
  [DllImport("user32.dll")] static extern IntPtr SetActiveWindow(IntPtr w);
  [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr w,uint cmd);
  [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point pt);
  [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr w,int index);
  [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr w,IntPtr after,int x,int y,int width,int height,uint flags);
  [DllImport("user32.dll")] static extern bool IsWindow(IntPtr w);
  [DllImport("user32.dll")] static extern int GetGuiResources(IntPtr p,int flag);
  [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out Rectangle coordinates);
  static Rectangle Actual(Form f){
    Rectangle r;
    Check(GetWindowRect(f.Handle,out r),"GetWindowRect failed");
    return Rectangle.FromLTRB(r.X,r.Y,r.Width,r.Height);
  }
  static void Check(bool ok,string msg){if(!ok)throw new Exception(msg);}
  static IntPtr desktop;
  static string name="OSH_Graphics_Test_"+Guid.NewGuid().ToString("N");
  static Exception error;
  static int Main(string[] args){
    try {
      SetProcessDPIAware();
      desktop=CreateDesktop(name,IntPtr.Zero,IntPtr.Zero,0,0x01c7,IntPtr.Zero);
      Check(desktop!=IntPtr.Zero,"desktop unavailable: "+Marshal.GetLastWin32Error());
      var worker=new Thread(()=>{try{
        Check(SetThreadDesktop(desktop),"desktop attach: "+Marshal.GetLastWin32Error());
        var current=new StringBuilder(120);int length;
        Check(GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()),2,current,240,out length) && current.ToString()==name,"desktop verification failed");
        Run(args);
      }catch(Exception e){Console.WriteLine(e);error=e;}});
      worker.IsBackground=true;
      worker.SetApartmentState(ApartmentState.MTA);
      worker.Start();
      Check(worker.Join(150000),"graphics timeout");
      if(error!=null)throw error;
      return 0;
    } catch(Exception e){Console.WriteLine(e);return 1;}
    finally{if(desktop!=IntPtr.Zero)CloseDesktop(desktop);}
  }

  // Windowed DXGI only. The test never uses SetFullscreenState or switches input desktops.
  [StructLayout(LayoutKind.Sequential)] struct Desc {
    public uint Width,Height,RateNum,RateDen,Format,Scan,Scale,Samples,Quality,Usage,Buffers;
    public IntPtr OutputWindow;
    public int Windowed,Effect,Flags;
  }
  [DllImport("d3d11.dll",ExactSpelling=true)]
  static extern int D3D11CreateDeviceAndSwapChain(IntPtr adapter,uint driver,IntPtr software,uint flags,IntPtr levels,uint levelCount,uint sdk,ref Desc desc,out IntPtr chain,out IntPtr device,out uint level,out IntPtr context);
  [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int PresentD(IntPtr ptr,uint sync,uint flags);
  [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int ResizeD(IntPtr ptr,uint buffers,uint w,uint h,uint format,uint flags);
  static Delegate Slot(IntPtr ptr,int n,Type type){
    return Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(ptr),n*IntPtr.Size),type);
  }
  [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int BufferD(IntPtr p,uint i,ref Guid id,out IntPtr surface);
  [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int AcquireD(IntPtr surface,int discard,out IntPtr dc);
  [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int ReleaseD(IntPtr surface,IntPtr dirty);
  [DllImport("gdi32.dll")] static extern uint GetPixel(IntPtr dc,int x,int y);
  sealed class Swap:IDisposable{
    IntPtr chain,device,context;
    PresentD present; ResizeD resize;
    public int count,occluded;
    public Swap(Form form){
      var d=new Desc{Width=(uint)form.Width,Height=(uint)form.Height,RateDen=1,Format=87,Samples=1,Usage=32,Buffers=2,OutputWindow=form.Handle,Windowed=1,Flags=4};
      uint level;
      int hr=D3D11CreateDeviceAndSwapChain(IntPtr.Zero,5,IntPtr.Zero,32,IntPtr.Zero,0,7,ref d,out chain,out device,out level,out context);
      Check(hr>=0,"D3D11 WARP failed "+hr.ToString("X8"));
      Console.WriteLine("D3D11 WARP, feature level "+level.ToString("X")+"; windowed DXGI only");
      present=(PresentD)Slot(chain,8,typeof(PresentD));
      resize=(ResizeD)Slot(chain,13,typeof(ResizeD));
    }
    public void Frame(Form f,bool change){
      if(change)Check(resize(chain,0,(uint)f.ClientSize.Width,(uint)f.ClientSize.Height,0,4)>=0,"resize buffers failed");
      // Draw and read back a marker in our own DXGI back buffer. The isolated
      // desktop is not composited on the physical monitor, so Present may report occlusion.
      Guid iid=new Guid("4AE63092-6327-4c1b-80AE-BFE12EA32B86");
      IntPtr surf,dc;
      int status=((BufferD)Slot(chain,9,typeof(BufferD)))(chain,0,ref iid,out surf);
      Check(status>=0,"GetBuffer "+status.ToString("X8"));
      try {
        status=((AcquireD)Slot(surf,11,typeof(AcquireD)))(surf,1,out dc);
        Check(status>=0,"GetDC "+status.ToString("X8"));
        try {
          int red=10+count%220;
          using(var g=Graphics.FromHdc(dc))
          using(var b=new SolidBrush(Color.FromArgb(red,112,63))){
            g.Clear(Color.FromArgb(27,34,45));
            g.FillRectangle(b,5,5,90,40);
          }
          Check(GetPixel(dc,12,12)==(uint)(red+112*256+63*65536),"back buffer marker mismatch");
        } finally {Check(((ReleaseD)Slot(surf,12,typeof(ReleaseD)))(surf,IntPtr.Zero)>=0,"ReleaseDC");}
      } finally {Marshal.Release(surf);}
      int hr=present(chain,0,0);
      if(hr==0x087A0001)occluded++;
      Check(hr>=0,"Present status "+hr.ToString("X8"));count++;
    }
    public void Dispose(){foreach(var p in new[]{context,chain,device})if(p!=IntPtr.Zero)Marshal.Release(p);}
  }
  static void Pump(int ms=12){
    Application.DoEvents();Thread.Sleep(ms);Application.DoEvents();if(error!=null)throw error;
  }
  static bool Above(IntPtr overlay,IntPtr game){
    IntPtr cur=game;
    for(int i=0;i<100 && cur!=IntPtr.Zero;i++){
      cur=GetWindow(cur,3);if(cur==overlay)return true;
    }
    return false;
  }
  static string[] Locations(Assembly a){
    return a.GetType("OmenSuperHub.OverlayPlacement")==null ? new[]{"right","left"} :
      new[]{"right","left","bottomLeft","bottomRight","custom:354267,674800","custom:1000000,1000000","custom:0,0"};
  }
  static void OverlayWake(Assembly a,Form game,object data) {
    Type p=a.GetType("OmenSuperHub.Program",true);
    Action<string,object> set=(key,value)=>p.GetField(key,F).SetValue(null,value);
    Func<string,object> get=key=>p.GetField(key,F).GetValue(null);
    var overlayType=a.GetType("OmenSuperHub.MonitorOverlay",true);
    var styleKey=overlayType.GetField("StyleKey",F);
    var styles=styleKey==null?null:(string[])overlayType.GetField("Styles",F).GetValue(null);
    var power=p.GetMethod("MonitorPowerChanged",F);
    var show=p.GetMethod("ShowFloatingForm",F);
    var close=p.GetMethod("CloseFloatingForm",F);
    Check(power!=null,"requires wake trial build");
    set("monitorCPU",false);set("monitorGPU",false);set("monitorFan",false);
    set("hwMonitorStopping",true);
    set("uiContext",new WindowsFormsSynchronizationContext());
    set("floatingBarScreen","unplugged-display");
    set("floatingBarLoc","right");set("floatingBar","on");
    SetActiveWindow(game.Handle);
    try {
      var positions=Locations(a);
      var phase=a.GetType("OmenSuperHub.PhaseSettingsStore",false);
      var noticeType=a.GetType("OmenSuperHub.PresetNotice",false);
      object store=null,notice=null;
      if(phase!=null) {
        store=Activator.CreateInstance(phase,F,null,new object[]{AppDomain.CurrentDomain.BaseDirectory,true},null);
        notice=Activator.CreateInstance(noticeType,true);
        set("phaseNotice",notice);
      }
      for(int i=0;i<(phase==null?20:35);i++){
        object layout=null;
        if(i>=20) {
          string key="PresetCustom"+(1+i%5);
          set("currentPreset",key);
          var options=phase.GetProperty("Value",F).GetValue(store,null);
          layout=options.GetType().GetMethod("For",F).Invoke(options,new object[]{key});
          layout.GetType().GetProperty("Enabled",F).SetValue(layout,true,null);
          layout.GetType().GetProperty("Flow",F).SetValue(layout,new[]{"column","row","wrap"}[i%3],null);
          layout.GetType().GetProperty("Items",F).SetValue(layout,
            new List<string>{"cpuTemp","cpuPower","gpuTemp","gpuPower","ram","fan","cpuClock","gpuClock","preset"},null);
          set("phaseStore",store);
        }
        if(styles!=null)styleKey.SetValue(null,styles[i%styles.Length]);
        set("floatingBarLoc",positions[i%positions.Length]);
        set("lastReading",data);show.Invoke(null,null);Pump();
        var bar=(Form)get("overlay");
        Check(bar!=null && bar.Visible && Above(bar.Handle,game.Handle),"no pre-sleep overlay");
        var previousBounds=Actual(bar);
        if(positions.Length>2){
          Check(previousBounds==bar.Bounds,"stale managed bounds: "+bar.Bounds+" vs "+previousBounds);
          set("floatingBarLoc","custom:500000,500000");show.Invoke(null,null);Pump();
          Check(Actual(bar)!=previousBounds && Actual(bar)==bar.Bounds,"center move");
          set("floatingBarLoc",positions[i%positions.Length]);show.Invoke(null,null);Pump();
          Check(Actual(bar)==previousBounds && Actual(bar)==bar.Bounds,"return move");
        }
        var id=bar.Handle;
        if(layout!=null) {
          p.GetMethod("OnPresetSwitched",F).Invoke(null,null);Pump();
          var tip=(Form)noticeType.GetField("window",F).GetValue(notice);
          Check(tip.Visible && !Actual(tip).IntersectsWith(Actual(bar)),"custom preset obscured by notice");
          Check(GetActiveWindow()==game.Handle && GetFocus()==game.Handle,"custom notice stole focus");
        }
        power.Invoke(null,new object[]{Microsoft.Win32.PowerModes.Suspend});Pump();
        Check(get("overlay")==null && !IsWindow(id),"suspend left an overlay");
        if(layout!=null)Check(noticeType.GetField("window",F).GetValue(notice)==null,"suspend left notice");
        power.Invoke(null,new object[]{Microsoft.Win32.PowerModes.Resume});Pump();
        var next=(Form)get("overlay");
        Check(next!=null && next.Visible && Above(next.Handle,game.Handle),"wake overlay hidden");
        Check(get("lastReading")==null && get("hwMonitorProcess")==null,"stale overlay or extra reader");
        if(layout!=null)Check(overlayType.GetField("lastLayout",F).GetValue(next)==layout,"custom layout lost on wake");
        else if(styles!=null)Check((string)overlayType.GetField("displayedStyle",F).GetValue(next)==styles[i%styles.Length],"style lost on wake");
        Check(Actual(next)==previousBounds,"position changed after wake: "+previousBounds+" to "+Actual(next));
        Check(Screen.PrimaryScreen.WorkingArea.Contains(next.Bounds),"missing display did not fall back");
        Check(GetActiveWindow()==game.Handle && GetFocus()==game.Handle,"wake stole focus");
      }
      set("floatingBar","off");close.Invoke(null,null);
      power.Invoke(null,new object[]{Microsoft.Win32.PowerModes.Resume});Pump();
      Check(get("overlay")==null,"forced hidden overlay on");
      Console.WriteLine("PASS 20 suspend/resume overlays over fullscreen, missing display fallback, no focus loss, hidden remains off");
      if(phase!=null)Console.WriteLine("PASS 15 custom fullscreen wakes, five simulated slots x three layouts, notice cleanup, position, focus");
    } finally {
      close.Invoke(null,null);
      if(p.GetField("phaseStore",F)!=null)p.GetMethod("StopPhaseOne",F).Invoke(null,null);
    }
  }
  static void Run(string[] args){
    Application.EnableVisualStyles();
    Application.ThreadException+=(s,e)=>error=e.Exception;
    Control.CheckForIllegalCrossThreadCalls=true;
    var a=Assembly.LoadFrom(args[0]);
    RuntimeHelpers.RunModuleConstructor(a.ManifestModule.ModuleHandle);
    var type=a.GetType("OmenSuperHub.MonitorOverlay",true);
    var sampleType=a.GetType("OmenSuperHub.MonitorSample",true);
    var update=type.GetMethod("UpdateReading",F);
    object data=Activator.CreateInstance(sampleType,true);
    sampleType.GetField("CpuTemp",F).SetValue(data,74d);
    sampleType.GetField("GpuTemp",F).SetValue(data,55d);
    sampleType.GetField("Ram",F).SetValue(data,61);
    var sc=Screen.PrimaryScreen;
    Console.WriteLine("PASS private desktop confirmed, screen="+sc.Bounds+", work="+sc.WorkingArea);
    var small=new Rectangle(sc.Bounds.Left+20,sc.Bounds.Top+20,800,520);
    using(var game=new Form {FormBorderStyle=FormBorderStyle.None,StartPosition=FormStartPosition.Manual,Bounds=small,ShowInTaskbar=false})
    using(var other=new Form {StartPosition=FormStartPosition.Manual,Bounds=small,ShowInTaskbar=false}){
      game.Show();Pump();
      using(var dx=new Swap(game)){
        int toggles=0,hits=0,focus=0,top=0,resets=0;
        var self=Process.GetCurrentProcess();
        int loops=args.Length==1?30:int.Parse(args[1]);
        var positions=Locations(a);
        Console.WriteLine("Locations: "+string.Join(" / ",positions));
        var styleKey=type.GetField("StyleKey",F);
        var styles=styleKey==null?null:(string[])type.GetField("Styles",F).GetValue(null);
        if(styles!=null)Console.WriteLine("Styles: "+string.Join(" / ",styles));
        int startGdi=0,startUser=0;
        for(int i=0;i<loops;i++){
          game.Bounds=sc.Bounds;game.TopMost=true; SetActiveWindow(game.Handle);
          dx.Frame(game,true);Pump();
          Check(game.Bounds==sc.Bounds && GetActiveWindow()==game.Handle,"fullscreen or local activation failed: "+game.Bounds);
          var before=GetFocus();
          Check(WindowFromPoint(new Point(sc.Bounds.Right-60,sc.Bounds.Top+45))==game.Handle,"private window hit test unavailable");
          string loc=positions[i%positions.Length];
          if(styles!=null)styleKey.SetValue(null,styles[i%styles.Length]);
          int size=new[]{40,24,72,44}[(styles==null?i:i/styles.Length)%4];
          IntPtr id;
          using(var bar=(Form)Activator.CreateInstance(type,true)){
            Action show=()=>{update.Invoke(bar,new object[]{data,loc,sc,size});Pump();};
            show();id=bar.Handle;
            Check(bar.Visible && sc.WorkingArea.Contains(bar.Bounds),"bounds "+bar.Bounds);
            int style=GetWindowLong(id,-20);
            Check((style&0x08080028)==0x08080028,"transparent/noactivate/layered/topmost missing: "+style.ToString("X"));
            if(i==0)Console.WriteLine("initial overlay="+bar.Bounds+", style=0x"+style.ToString("X"));
            Check(GetActiveWindow()==game.Handle && GetFocus()==before,"focus changed on show: game="+game.Handle+" bar="+id+" before="+before+" active="+GetActiveWindow()+" focus="+GetFocus());focus++;
            Check(Above(id,game.Handle),"not above game on show");top++;
            using(var bmp=(Bitmap)type.GetMethod("Render",F).Invoke(null,new object[]{data,bar.Width/270f})){
              int checks=0;
              for(int y=0;y<Math.Min(bmp.Height,bar.Height);y+=2)
                for(int x=0;x<Math.Min(bmp.Width,bar.Width);x+=4)
                  if(bmp.GetPixel(x,y).A>=180){
                    Check(WindowFromPoint(new Point(bar.Left+x,bar.Top+y))==game.Handle,"overlay intercepted hit "+x+","+y);
                    checks++;
                  }
              Check(checks>0,"no glyph hits");hits+=checks;
            }
            Check(SetWindowPos(game.Handle,new IntPtr(-1),0,0,0,0,0x13),"promote failed");
            Pump();if(!Above(id,game.Handle))resets++;
            if(styles!=null)styleKey.SetValue(null,styles[(i+1)%styles.Length]);
            show();dx.Frame(game,false);
            if(styles!=null)Check((string)type.GetField("displayedStyle",F).GetValue(bar)==styles[(i+1)%styles.Length] && bar.Handle==id,"style switch failed");
            Check(Above(id,game.Handle),"not above competing topmost window");top++;
            other.Show();SetActiveWindow(other.Handle);Pump();
            Check(GetActiveWindow()==other.Handle,"second window unavailable");
            sampleType.GetField("CpuTemp",F).SetValue(data,65d+i%24);
            show();
            Check(GetActiveWindow()==other.Handle,"focus stolen from second app");focus++;
            other.Hide(); SetActiveWindow(game.Handle);
            game.TopMost=false;game.Bounds=small;dx.Frame(game,true);show();
            game.Bounds=sc.Bounds;game.TopMost=true;dx.Frame(game,true);
            SetActiveWindow(game.Handle);show();
            Check(Above(id,game.Handle) && GetActiveWindow()==game.Handle,"return to fullscreen");top++;focus++;
            bar.Hide();Pump();Check(!bar.Visible,"not hidden");show();
            Check(bar.Visible && GetActiveWindow()==game.Handle,"reshow changed focus");focus++;
            toggles++;
          }
          Pump();Check(!IsWindow(id),"leaked overlay window");
          if(i==4){startGdi=GetGuiResources(self.Handle,0);startUser=GetGuiResources(self.Handle,1);}
        }
        Console.WriteLine("PASS fullscreen cycles="+toggles+" focus="+focus+" z-order="+top+" forced cover="+resets+" glyph hit tests="+hits);
        OverlayWake(a,game,data);
        Console.WriteLine("DXGI marker readbacks and Present="+dx.count+" occluded="+dx.occluded+" GDI="+startGdi+"->"+GetGuiResources(self.Handle,0)+" USER="+startUser+"->"+GetGuiResources(self.Handle,1));
      }
    }
  }
}
