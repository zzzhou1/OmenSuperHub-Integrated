using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using static OmenSuperHub.StudioUi;

namespace OmenSuperHub {
  // Windows 11 Fluent 2 (Mica) design tokens & primitives with live Dark/Light switching.
  internal static class StudioUi {
    [DllImport("dwmapi.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int DwmSetWindowAttribute(IntPtr window,int attribute,ref int value,int size);
    [DllImport("user32.dll")]
    static extern IntPtr MonitorFromPoint(Point point,uint flags);
    [DllImport("shcore.dll")]
    static extern int GetDpiForMonitor(IntPtr monitor,int type,out uint x,out uint y);
    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern uint GetDpiForSystem();
    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern IntPtr SendMessage(IntPtr hWnd,int msg,IntPtr wParam,IntPtr lParam);
    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern bool SystemParametersInfo(uint uiAction,uint uiParam,out bool pvParam,uint fWinIni);
    [DllImport("uxtheme.dll",CharSet=CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int SetWindowTheme(IntPtr hWnd,string pszSubAppName,string pszSubIdList);
    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern bool RedrawWindow(IntPtr hWnd,IntPtr lprcUpdate,IntPtr hrgnUpdate,uint flags);

    const int WmSetRedraw=0x000B;
    const uint RdwInvalidate=0x0001;
    const uint RdwErase=0x0004;
    const uint RdwAllChildren=0x0080;
    const uint RdwFrame=0x0400;

    internal static void SetRedraw(Control control,bool allow) {
      if(control==null || control.IsDisposed || !control.IsHandleCreated)return;
      try {
        SendMessage(control.Handle,WmSetRedraw,allow?(IntPtr)1:IntPtr.Zero,IntPtr.Zero);
        if(allow) RedrawWindow(control.Handle,IntPtr.Zero,IntPtr.Zero,RdwInvalidate|RdwErase|RdwAllChildren|RdwFrame);
      } catch { }
    }

    const int WmChangeUiState=0x0127;
    const int UisSet=1;
    const int UisfHideFocus=0x1;
    const uint SpiGetKeyboardCues=0x100A;

    internal static bool AlwaysShowKeyboardCues() {
      try { return SystemParametersInfo(SpiGetKeyboardCues,0,out bool always,0) && always; }
      catch { return false; }
    }

    // Hide Win32 focus rectangles during mouse interaction while preserving Tab/keyboard focus cues & accessibility.
    internal static void HideFocusCues(Control control) {
      if(control==null || control.IsDisposed || SystemInformation.HighContrast || AlwaysShowKeyboardCues())return;
      var form=control.FindForm() ?? (control as Form);
      if(form==null || form.IsDisposed || !form.IsHandleCreated)return;
      try {
        SendMessage(form.Handle,WmChangeUiState,(IntPtr)((UisfHideFocus<<16)|UisSet),IntPtr.Zero);
      } catch { }
    }

    // Apply Win11 native light/dark Explorer scrollbar theme to ScrollableControl / ListBox handles.
    internal static void ApplyScrollTheme(Control control) {
      if(control==null || control.IsDisposed || !control.IsHandleCreated)return;
      try {
        if(SystemInformation.HighContrast) SetWindowTheme(control.Handle,null,null);
        else SetWindowTheme(control.Handle,IsLight?"Explorer":"DarkMode_Explorer",null);
      } catch(DllNotFoundException){} catch(EntryPointNotFoundException){}
    }

    // Pick the working area of the owner window's monitor, falling back to cursor monitor then primary screen.
    internal static Rectangle ResolveWorkingArea(IWin32Window owner) {
      try {
        if(owner is Control c && !c.IsDisposed)return Screen.FromControl(c).WorkingArea;
        if(owner!=null && owner.Handle!=IntPtr.Zero)return Screen.FromHandle(owner.Handle).WorkingArea;
      } catch { }
      try { return Screen.FromPoint(Cursor.Position).WorkingArea; }
      catch { return Screen.PrimaryScreen.WorkingArea; }
    }

    static string themeMode="system";
    static bool lastEffectiveLight=IsLight;
    internal static event Action ThemeChanged;
    internal static event Action ThemeModeChanged;

    internal static string ThemeMode => themeMode;
    internal static bool IsLight => themeMode=="light" || (themeMode=="system" && !SystemPrefersDark());

    internal static bool SystemPrefersDark() {
      try {
        using(var key=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize")) {
          var v=key?.GetValue("AppsUseLightTheme");
          if(v is int n)return n==0;
        }
      } catch { }
      return true;
    }

    internal static void SetTheme(string mode) {
      string next=mode=="light"?"light":mode=="dark"?"dark":"system";
      bool modeChanged=themeMode!=next;
      bool wasLight=IsLight;
      themeMode=next;
      bool nowLight=IsLight;
      lastEffectiveLight=nowLight;
      if(nowLight!=wasLight)ThemeChanged?.Invoke();
      if(modeChanged || nowLight!=wasLight)ThemeModeChanged?.Invoke();
    }

    internal static void SyncSystemTheme() {
      if(themeMode!="system")return;
      bool nowLight=IsLight;
      if(nowLight==lastEffectiveLight)return;
      lastEffectiveLight=nowLight;
      ThemeChanged?.Invoke();
      ThemeModeChanged?.Invoke();
    }

    internal static string ToggleTheme() {
      string next=IsLight?"dark":"light";
      SetTheme(next);
      return next;
    }

    static int ToColorRef(Color c) => c.R | (c.G << 8) | (c.B << 16);

    // Apply Win11 immersive dark/light title bar, rounded corners, and exact Page-matched caption color (no Mica seam).
    internal static void ApplyWindowChrome(Form window) {
      if(window==null || window.IsDisposed || !window.IsHandleCreated || SystemInformation.HighContrast)return;
      try {
        int dark=IsLight?0:1;
        DwmSetWindowAttribute(window.Handle,20,ref dark,sizeof(int));
        int corner=2; // DWMWCP_ROUND
        DwmSetWindowAttribute(window.Handle,33,ref corner,sizeof(int));
        int backdrop=1; // DWMSBT_NONE so caption matches opaque Page canvas seamlessly
        DwmSetWindowAttribute(window.Handle,38,ref backdrop,sizeof(int));
        int captionColor=ToColorRef(Page);
        DwmSetWindowAttribute(window.Handle,35,ref captionColor,sizeof(int)); // DWMWA_CAPTION_COLOR (Win11 22000+)
        int textColor=ToColorRef(Ink);
        DwmSetWindowAttribute(window.Handle,36,ref textColor,sizeof(int)); // DWMWA_TEXT_COLOR
        ApplyScrollTheme(window);
      } catch(DllNotFoundException){} catch(EntryPointNotFoundException){}
    }

    internal static void ApplySmallCorners(IntPtr handle) {
      if(handle==IntPtr.Zero || SystemInformation.HighContrast)return;
      try {
        int corner=2; // DWMWCP_ROUND (Win11 native 8px popup/menu corners)
        DwmSetWindowAttribute(handle,33,ref corner,sizeof(int));
      } catch(DllNotFoundException){} catch(EntryPointNotFoundException){}
    }

    internal static void CaptionTheme(Form window) {
      window.HandleCreated+=(s,e)=>{ApplyWindowChrome(window);HideFocusCues(window);};
      window.Shown+=(s,e)=>HideFocusCues(window);
      if(window.IsHandleCreated){ApplyWindowChrome(window);HideFocusCues(window);}
    }

    internal static Color Hex(int n) => Color.FromArgb(255,(n>>16)&255,(n>>8)&255,n&255);

    // Pure neutral Windows 11 Fluent 2 Dark / Light dynamic palette.
    internal static Color Page => IsLight?Hex(0xF3F3F3):Hex(0x202020);
    internal static Color Rail => Page;
    internal static Color Card => IsLight?Hex(0xFFFFFF):Hex(0x2B2B2B);
    internal static Color SurfaceAlt => IsLight?Hex(0xF9F9F9):Hex(0x323232);
    internal static Color HoverFill => IsLight?Hex(0xEAEAEA):Hex(0x343434);
    internal static Color DisabledFill => IsLight?Hex(0xF5F5F5):Hex(0x2A2A2A);

    // Translucent Fluent 2 control fills (for GDI+ painting over Page or Card).
    internal static Color ControlFill => IsLight?Color.FromArgb(204,255,255,255):Color.FromArgb(16,255,255,255);
    internal static Color SubSurface => IsLight?Hex(0xF6F7F9):Color.FromArgb(16,255,255,255);
    internal static Color ControlFillHover => IsLight?Color.FromArgb(224,246,246,246):Color.FromArgb(24,255,255,255);
    internal static Color ControlFillPressed => IsLight?Color.FromArgb(232,240,240,240):Color.FromArgb(9,255,255,255);
    internal static Color ControlFillDisabled => IsLight?Color.FromArgb(128,249,249,249):Color.FromArgb(11,255,255,255);

    // Neutral strokes & elevation borders.
    internal static Color CardStroke => IsLight?Color.FromArgb(15,0,0,0):Color.FromArgb(52,0,0,0);
    internal static Color Divider => IsLight?Color.FromArgb(15,0,0,0):Color.FromArgb(21,255,255,255);
    internal static Color GridLine => IsLight?Color.FromArgb(14,0,0,0):Color.FromArgb(16,255,255,255);
    internal static Color ControlStroke => IsLight?Color.FromArgb(16,0,0,0):Color.FromArgb(18,255,255,255);
    internal static Color ControlStrokeEdge => IsLight?Color.FromArgb(42,0,0,0):Color.FromArgb(30,255,255,255);
    internal static Color StrongStroke => IsLight?Color.FromArgb(116,0,0,0):Color.FromArgb(154,255,255,255);
    internal static Color Border => Divider;
    internal static Color BorderStrong => StrongStroke;

    // Neutral text hierarchy (WCAG-crisp in both modes).
    internal static Color Ink => IsLight?Hex(0x1A1A1A):Hex(0xFFFFFF);
    internal static Color Muted => IsLight?Hex(0x606060):Hex(0xC8C8C8);
    internal static Color Soft => IsLight?Hex(0x8A8A8A):Hex(0x9A9A9A);
    internal static Color TextDisabled => IsLight?Hex(0x9E9E9E):Hex(0x8A8A8A);

    // Unified Fluent 2 typography, spacing, and sizing scale tokens.
    internal const float FontTitle     = 26f;
    internal const float FontCardTitle = 15f;
    internal const float FontBody      = 13.5f;
    internal const float FontCaption   = 12f;
    internal const float FontMetric    = 32f;
    internal const float FontSmall     = 11f;

    internal const int CardPadX        = 20;
    internal const int CardPadTop      = 16;
    internal const int CardHeaderH     = 32;
    internal const int CardHeaderGap   = 12;
    internal const int ControlRadius   = 4;
    internal const int CardRadius      = 8;
    internal const int BtnHeight       = 32;
    internal const int CompactBtnH     = 28;
    internal const int SubPageCardW    = 786;

    // Explicit YaHei UI menu font so popup menus never inherit legacy SimSun DefaultFont on Chinese Windows.
    internal static readonly Font MenuFont = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Regular, GraphicsUnit.Point);

    // Accent & semantic tokens.
    internal static Color Mint => IsLight?Hex(0x005FB8):Hex(0x60CDFF);
    internal static Color AccentHover => IsLight?Color.FromArgb(230,0,95,184):Color.FromArgb(230,96,205,255);
    internal static Color AccentPressed => IsLight?Color.FromArgb(204,0,95,184):Color.FromArgb(204,96,205,255);
    internal static Color AccentEdge => IsLight?Color.FromArgb(102,0,0,0):Color.FromArgb(36,0,0,0);
    internal static Color AccentDisabled => IsLight?Color.FromArgb(22,0,0,0):Color.FromArgb(20,255,255,255);
    internal static Color AccentDisabledInk => TextDisabled;
    internal static Color AccentInk => IsLight?Color.White:Hex(0x000000);
    internal static Color AccentText => IsLight?Hex(0x003E92):Hex(0x99EBFF);
    internal static Color Success => IsLight?Hex(0x0F7B0F):Hex(0x6CCB5F);
    internal static Color Violet => IsLight?Hex(0x6B5CE7):Hex(0xB4A0FF);
    internal static Color Blue => Mint;
    // Neutral status badge & dedicated data-visualization colors (decoupled from UI interactive accent).
    internal static Color BadgeNeutralFill => IsLight?Color.FromArgb(12,0,0,0):Color.FromArgb(16,255,255,255);
    internal static Color BadgeNeutralInk => IsLight?Hex(0x606060):Muted;
    internal static Color DataCpu => IsLight?Hex(0x0067C0):Hex(0x60CDFF);
    internal static Color DataGpu => IsLight?Hex(0x6B5CE7):Hex(0xB4A0FF);
    internal static Color DataFan => IsLight?Hex(0x0F7B6C):Hex(0x4CC9B0);
    internal static Color DataRam => IsLight?Hex(0x8E56D8):Hex(0xC29FFA);
    internal static Color SegTrackFill => IsLight?Color.FromArgb(7,0,0,0):Color.FromArgb(32,0,0,0);
    internal static Color SegPillFill => IsLight?Hex(0xFFFFFF):Color.FromArgb(22,255,255,255);
    internal static Color Selected => IsLight?Hex(0xE7F1FA):Hex(0x27343E);
    internal static Color SelectedBorder => IsLight?Hex(0x8ABAE4):Hex(0x4D9CC4);
    internal static Color RailHover => IsLight?Hex(0xEAEAEA):Hex(0x2D2D2D);
    internal static Color RailActive => IsLight?Hex(0xEAEAEA):Hex(0x2D2D2D);
    internal static Color TrackBg => IsLight?Hex(0xE0E0E0):Hex(0x3D3D3D);
    internal static Color SliderRail => IsLight?Hex(0x8D8D8D):Hex(0x9F9F9F);
    internal static Color ThumbFill => IsLight?Hex(0xFFFFFF):Hex(0x454545);
    internal static Color FocusOuter => IsLight?Hex(0x1A1A1A):Hex(0xFFFFFF);
    internal static Color FocusInner => IsLight?Color.FromArgb(179,255,255,255):Color.FromArgb(179,0,0,0);
    internal static Color Warn => IsLight?Hex(0x9D5D00):Hex(0xF6C86E);
    internal static Color Danger => IsLight?Hex(0xC42B1C):Hex(0xFF99A4);

    internal static float Dpi() {
      try {
        uint x,y;
        IntPtr monitor=MonitorFromPoint(Cursor.Position,2);
        if(GetDpiForMonitor(monitor,0,out x,out y)==0 && x>=96)return x/96f;
      } catch(DllNotFoundException){} catch(EntryPointNotFoundException){}
      try {
        uint sys=GetDpiForSystem();
        if(sys>=96)return sys/96f;
      } catch(DllNotFoundException){} catch(EntryPointNotFoundException){}
      using(var g=Graphics.FromHwnd(IntPtr.Zero))return g.DpiX/96f;
    }

    internal static void Begin(Graphics g,float dpi) {
      g.ScaleTransform(dpi,dpi);
      g.SmoothingMode=SmoothingMode.AntiAlias;
      g.TextRenderingHint=TextRenderingHint.ClearTypeGridFit;
    }

    internal static float Hair(Graphics g) {
      using(var m=g.Transform) {
        float sx=m.Elements[0];
        return sx>0.01f?1f/sx:1f;
      }
    }
    internal static float Snap(float v,float px) => (float)Math.Round(v/px)*px;

    static bool TryGetAxisTransform(Graphics g,out float sx,out float sy,out float tx,out float ty) {
      using(var m=g.Transform) {
        var el=m.Elements;
        sx=el[0]; sy=el[3]; tx=el[4]; ty=el[5];
        return sx>0.01f && sy>0.01f && Math.Abs(el[1])<1e-4f && Math.Abs(el[2])<1e-4f;
      }
    }

    struct FontKey : IEquatable<FontKey> {
      internal readonly string Face;
      internal readonly int HalfPx;
      internal readonly FontStyle Style;
      internal FontKey(string face,int halfPx,FontStyle style){Face=face;HalfPx=halfPx;Style=style;}
      public bool Equals(FontKey other)=>HalfPx==other.HalfPx && Style==other.Style && string.Equals(Face,other.Face,StringComparison.Ordinal);
      public override bool Equals(object obj)=>obj is FontKey k && Equals(k);
      public override int GetHashCode()=>((Face?.GetHashCode()??0)*397)^((HalfPx*7)^(int)Style);
    }

    static readonly object fontCacheLock=new object();
    static readonly Dictionary<FontKey,Font> fontCache=new Dictionary<FontKey,Font>(48);
    static Font GetCachedFont(string face,float pxSize,FontStyle style,out bool owned) {
      int halfPx=Math.Max(12,(int)Math.Round(pxSize*2f));
      var key=new FontKey(face,halfPx,style);
      lock(fontCacheLock) {
        if(fontCache.TryGetValue(key,out var cached)){owned=false;return cached;}
        var created=new Font(face,halfPx/2f,style,GraphicsUnit.Pixel);
        if(fontCache.Count<128){fontCache[key]=created;owned=false;return created;}
        owned=true;
        return created;
      }
    }

    static readonly object micaCacheLock=new object();
    static readonly System.Diagnostics.Stopwatch micaClock=System.Diagnostics.Stopwatch.StartNew();
    static Bitmap micaCache;
    static bool micaCacheLight;
    static int micaCacheW, micaCacheH;
    static int micaActiveHosts, micaCacheEpoch, micaReleaseExpectedEpoch;
    static long micaReleaseDueMs;
    static System.Threading.Timer micaReleaseTimer;

    internal static void RegisterMicaHost() {
      lock(micaCacheLock) {
        micaActiveHosts++;
        micaCacheEpoch++;
        micaReleaseDueMs=long.MaxValue;
        micaReleaseTimer?.Change(System.Threading.Timeout.Infinite,System.Threading.Timeout.Infinite);
      }
    }

    internal static void UnregisterMicaHost(int releaseDelayMs=45000) {
      lock(micaCacheLock) {
        if(micaActiveHosts>0)micaActiveHosts--;
        if(micaActiveHosts>0 || micaCache==null)return;
        int captured=++micaCacheEpoch;
        micaReleaseExpectedEpoch=captured;
        if(releaseDelayMs<=0) {
          micaReleaseDueMs=0;
          ReleaseMicaCacheLocked();
          return;
        }
        micaReleaseDueMs=micaClock.ElapsedMilliseconds+releaseDelayMs;
        if(micaReleaseTimer==null) {
          micaReleaseTimer=new System.Threading.Timer(OnMicaReleaseTimer,null,releaseDelayMs,System.Threading.Timeout.Infinite);
        } else {
          micaReleaseTimer.Change(releaseDelayMs,System.Threading.Timeout.Infinite);
        }
      }
    }

    static void OnMicaReleaseTimer(object state) {
      lock(micaCacheLock) {
        if(micaActiveHosts>0 || micaCache==null)return;
        long rem=micaReleaseDueMs-micaClock.ElapsedMilliseconds;
        if(rem>40) {
          // Stale queued timer callback from an earlier idle cycle: re-arm for exact remaining deadline.
          try { micaReleaseTimer?.Change((int)Math.Min(int.MaxValue,rem),System.Threading.Timeout.Infinite); } catch { }
          return;
        }
        if(micaCacheEpoch==micaReleaseExpectedEpoch)ReleaseMicaCacheLocked();
      }
    }

    static void ReleaseMicaCacheLocked() {
      micaCache?.Dispose();
      micaCache=null;
      micaCacheW=micaCacheH=0;
    }

    internal static void ReleaseMicaCacheImmediate() {
      lock(micaCacheLock) {
        micaCacheEpoch++;
        micaReleaseTimer?.Change(System.Threading.Timeout.Infinite,System.Threading.Timeout.Infinite);
        ReleaseMicaCacheLocked();
      }
    }

    internal static bool HasMicaCache { get { lock(micaCacheLock) return micaCache!=null; } }

    static void RenderMicaRaw(Graphics g,float w,float h) {
      using(var bg=new SolidBrush(Page))g.FillRectangle(bg,0,0,w,h);
      using(var p=new GraphicsPath()) {
        p.AddEllipse(w*.10f,-h*.35f,w*.70f,h*.90f);
        using(var b=new PathGradientBrush(p){
          CenterColor=IsLight?Color.FromArgb(20,150,194,246):Color.FromArgb(22,64,122,190),
          SurroundColors=new[]{Color.Transparent}
        })g.FillPath(b,p);
      }
      using(var p=new GraphicsPath()) {
        p.AddEllipse(w*.45f,h*.35f,w*.75f,h*.85f);
        using(var b=new PathGradientBrush(p){
          CenterColor=IsLight?Color.FromArgb(14,186,174,238):Color.FromArgb(16,118,92,180),
          SurroundColors=new[]{Color.Transparent}
        })g.FillPath(b,p);
      }
    }

    static Bitmap GetMicaBitmapLocked(int pxW,int pxH,float sx,float sy,float logicalW,float logicalH) {
      bool curLight=IsLight;
      micaCacheEpoch++;
      if(micaActiveHosts>0)
        micaReleaseTimer?.Change(System.Threading.Timeout.Infinite,System.Threading.Timeout.Infinite);
      if(micaCache!=null && micaCacheLight==curLight && micaCacheW==pxW && micaCacheH==pxH) return micaCache;
      var bmp=new Bitmap(pxW,pxH,PixelFormat.Format32bppPArgb);
      using(var bg=Graphics.FromImage(bmp)) {
        bg.ScaleTransform(sx,sy);
        bg.SmoothingMode=SmoothingMode.AntiAlias;
        RenderMicaRaw(bg,logicalW,logicalH);
      }
      micaCache?.Dispose();
      micaCache=bmp; micaCacheLight=curLight; micaCacheW=pxW; micaCacheH=pxH;
      return micaCache;
    }

    // Subtle Mica ambient desktop tint positioned to keep the x=180 nav boundary seamless (cached 1:1 physical bitmap, clip-culled).
    internal static void PaintMicaCanvas(Graphics g,float w,float h) {
      if(TryGetAxisTransform(g,out float sx,out float sy,out float tx,out float ty)) {
        int pxW=Math.Max(1,(int)Math.Round(w*sx));
        int pxH=Math.Max(1,(int)Math.Round(h*sy));
        if(pxW<=4096 && pxH<=2560) {
          lock(micaCacheLock) {
            var bmp=GetMicaBitmapLocked(pxW,pxH,sx,sy,w,h);
            var st=g.Save();
            try {
              g.ResetTransform();
              int ox=(int)Math.Round(tx), oy=(int)Math.Round(ty);
              var clip=Rectangle.Ceiling(g.ClipBounds);
              var full=new Rectangle(ox,oy,pxW,pxH);
              var inter=clip.Width>0 && clip.Height>0 ? Rectangle.Intersect(full,clip) : full;
              if(inter.Width>0 && inter.Height>0) {
                var src=new Rectangle(inter.X-ox,inter.Y-oy,inter.Width,inter.Height);
                g.DrawImage(bmp,inter,src,GraphicsUnit.Pixel);
              }
            } finally { g.Restore(st); }
          }
          return;
        }
      }
      RenderMicaRaw(g,w,h);
    }

    // Paint seamless Mica backdrop anchored at y=0 (matching left rail boundary) so ScrollWindowEx can hardware-blit smoothly without full-page repaint.
    internal static void PaintSubPageMica(Graphics g,float scrollTopLogical,float totalHeightLogical) {
      if(TryGetAxisTransform(g,out float sx,out float sy,out float tx,out float ty)) {
        int pxW=Math.Max(1,(int)Math.Round(1032f*sx));
        int pxH=Math.Max(1,(int)Math.Round(674f*sy));
        int srcX=Math.Max(0,Math.Min(pxW-1,(int)Math.Round(188f*sx)));
        int copyW=pxW-srcX;
        if(copyW>0 && pxW<=4096 && pxH<=2560) {
          lock(micaCacheLock) {
            var bmp=GetMicaBitmapLocked(pxW,pxH,sx,sy,1032f,674f);
            var st=g.Save();
            try {
              g.ResetTransform();
              int dstX=(int)Math.Round(tx), dstY=(int)Math.Round(ty);
              var clip=Rectangle.Ceiling(g.ClipBounds);
              var micaRect=new Rectangle(dstX,dstY,copyW,pxH);
              var inter=clip.Width>0 && clip.Height>0 ? Rectangle.Intersect(micaRect,clip) : micaRect;
              if(inter.Width>0 && inter.Height>0) {
                var src=new Rectangle(srcX+(inter.X-dstX),inter.Y-dstY,inter.Width,inter.Height);
                g.DrawImage(bmp,inter,src,GraphicsUnit.Pixel);
              }
              int totalPxH=(int)Math.Ceiling((totalHeightLogical+24f)*sy);
              if(totalPxH>pxH) {
                var lower=new Rectangle(dstX,dstY+pxH,copyW+8,totalPxH-pxH+8);
                var lowerInter=clip.Width>0 && clip.Height>0 ? Rectangle.Intersect(lower,clip) : lower;
                if(lowerInter.Width>0 && lowerInter.Height>0)
                  using(var bg=new SolidBrush(Page)) g.FillRectangle(bg,lowerInter);
              }
            } finally { g.Restore(st); }
          }
          return;
        }
      }
      using(var bg=new SolidBrush(Page))g.FillRectangle(bg,0,0,850,Math.Max(680,totalHeightLogical+24));
      var saved=g.Save();
      g.TranslateTransform(-188,0);
      RenderMicaRaw(g,1032,674);
      g.Restore(saved);
    }

    // Paint exact slice of the cached 1032x674 Mica canvas for child controls on the main ControlCenter page (uses control's own DPI to avoid cross-monitor cursor drift).
    internal static void PaintMicaControlBackdrop(Graphics g, Control ctrl, float dpiScale = 0f) {
      if (ctrl != null && ctrl.Parent != null && !SystemInformation.HighContrast) {
        var st = g.Save();
        try {
          g.ResetTransform();
          float scale = dpiScale > 0.25f ? dpiScale : (g.DpiX > 0 ? g.DpiX / 96f : Dpi());
          int pxW = Math.Max(1, (int)Math.Round(1032f * scale));
          int pxH = Math.Max(1, (int)Math.Round(674f * scale));
          if (pxW <= 4096 && pxH <= 2560) {
            lock (micaCacheLock) {
              var bmp = GetMicaBitmapLocked(pxW, pxH, scale, scale, 1032f, 674f);
              int ox = ctrl.Left, oy = ctrl.Top;
              var src = new Rectangle(ox, oy, ctrl.Width, ctrl.Height);
              var clamped = Rectangle.Intersect(new Rectangle(0, 0, pxW, pxH), src);
              if (clamped.Width > 0 && clamped.Height > 0) {
                var dst = new Rectangle(clamped.X - ox, clamped.Y - oy, clamped.Width, clamped.Height);
                g.DrawImage(bmp, dst, clamped, GraphicsUnit.Pixel);
                return;
              }
            }
          }
        } finally { g.Restore(st); }
      }
      using (var bg = new SolidBrush(ctrl?.BackColor ?? Page)) g.FillRectangle(bg, ctrl?.ClientRectangle ?? Rectangle.Empty);
    }

    internal static GraphicsPath Round(float x,float y,float w,float h,float radius) {
      var path=new GraphicsPath();
      float d=Math.Min(Math.Min(w,h),radius*2);
      if(d<=0)path.AddRectangle(new RectangleF(x,y,w,h));
      else {
        path.AddArc(x,y,d,d,180,90);path.AddArc(x+w-d,y,d,d,270,90);
        path.AddArc(x+w-d,y+h-d,d,d,0,90);path.AddArc(x,y+h-d,d,d,90,90);path.CloseFigure();
      }
      return path;
    }

    // 1-device-pixel crisp Box with pixel-snapped fill & centered hairline stroke.
    internal static void Box(Graphics g,float x,float y,float w,float h,float radius,Color fill,Color? stroke=null) {
      float px=Hair(g), l=Snap(x,px), t=Snap(y,px), r=Snap(x+w,px), b=Snap(y+h,px);
      if(r<=l || b<=t)return;
      if(fill.A>0) using(var path=Round(l,t,r-l,b-t,radius)) using(var br=new SolidBrush(fill)) g.FillPath(br,path);
      if(!stroke.HasValue)return;
      float o=px/2f;
      using(var path=Round(l+o,t+o,r-l-px,b-t-px,Math.Max(0,radius-o)))
      using(var p=new Pen(stroke.Value,px)) g.DrawPath(p,path);
    }

    // Fluent 2 ControlElevationBorder: 1px perimeter stroke + directional top (dark) / bottom (light/accent) bevel.
    internal static void ControlEdge(Graphics g,float x,float y,float w,float h,float r,bool accent=false) {
      float px=Hair(g);
      Box(g,x,y,w,h,r,Color.Transparent,accent?Color.FromArgb(20,255,255,255):ControlStroke);
      bool bottom=accent || IsLight;
      var s=g.Save();
      g.SetClip(bottom
        ? new RectangleF(x-1,Snap(y+h,px)-2*px,w+2,3*px)
        : new RectangleF(x-1,Snap(y,px)-px,w+2,2*px));
      Box(g,x,y,w,h,r,Color.Transparent,accent?AccentEdge:ControlStrokeEdge);
      g.Restore(s);
    }

    // Fluent 2 elevated card: 8px radius, subtle darker CardStroke, zero bright outline.
    internal static void FluentCard(Graphics g,float x,float y,float w,float h,float radius=8)
      => Box(g,x,y,w,h,radius,Card,CardStroke);

    // Authentic Win11 double-ring keyboard focus indicator.
    internal static void FocusRing(Graphics g,float x,float y,float w,float h,float r) {
      float px=Hair(g);
      using(var outer=Round(x-px,y-px,w+2*px,h+2*px,r+1))
      using(var op=new Pen(FocusOuter,2*px)) g.DrawPath(op,outer);
      using(var inner=Round(x+px,y+px,w-2*px,h-2*px,Math.Max(0,r-0.5f)))
      using(var ip=new Pen(FocusInner,px)) g.DrawPath(ip,inner);
    }

    static readonly string NumFace=FontFamily.Families.Any(f=>f.Name=="Segoe UI Semibold")?"Segoe UI Semibold":"Segoe UI";
    static float Ascent(Font f) => f.Size*f.FontFamily.GetCellAscent(f.Style)/f.FontFamily.GetEmHeight(f.Style);

    // Unified pixel-based font factory so sub-windows match ControlCenter visual scale across all DPIs.
    internal static Font MakeUiFont(float px, float dpiScale, bool bold = false, string face = "Microsoft YaHei UI") {
      return new Font(face, Math.Max(8f, (float)Math.Round(px * dpiScale)), bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
    }

    // Thermal severity level with 2°C hysteresis; advance on sample update, read during paint.
    internal static int AdvanceThermalLevel(double? temp, double warnAt, double dangerAt, int prevLevel) {
      if (!temp.HasValue) return 0;
      double v = temp.Value;
      if (prevLevel == 2) return v < dangerAt - 2.0 ? (v >= warnAt - 2.0 ? 1 : 0) : 2;
      if (prevLevel == 1) return v >= dangerAt ? 2 : (v < warnAt - 2.0 ? 0 : 1);
      return v >= dangerAt ? 2 : (v >= warnAt ? 1 : 0);
    }

    internal static Color ThermalColorForLevel(double? temp, double warnAt, double dangerAt, int level, Color normalColor) {
      if (!temp.HasValue || level <= 0) return normalColor;
      double v = temp.Value;
      if (level == 2) {
        float t = (float)Math.Max(0.0, Math.Min(1.0, (v - (dangerAt - 2.0)) / 4.0));
        return StudioAnimator.LerpColor(Warn, Danger, Math.Max(0.55f, t));
      }
      float tw = (float)Math.Max(0.0, Math.Min(1.0, (v - (warnAt - 2.0)) / 4.0));
      return StudioAnimator.LerpColor(normalColor, Warn, Math.Max(0.50f, tw));
    }

    // Convenience helper combining level progression and color calculation.
    internal static Color ThermalColor(double? temp, double warnAt, double dangerAt, Color normalColor, ref int prevLevel) {
      prevLevel = AdvanceThermalLevel(temp, warnAt, dangerAt, prevLevel);
      return ThermalColorForLevel(temp, warnAt, dangerAt, prevLevel, normalColor);
    }

    static readonly StringFormat TypographicFormat = (StringFormat)StringFormat.GenericTypographic.Clone();

    // Clean empty-state metric placeholder (two soft dots + unit) instead of a thick 50px em-dash bar.
    internal static float MetricEmpty(Graphics g, string unit, float x, float baseline, float size, float unitSize) {
      float r = Math.Max(2.0f, Math.Min(3.4f, size * 0.105f));
      float cy = baseline - Math.Max(unitSize * 0.36f, size * 0.24f);
      Color dotC = Color.FromArgb(IsLight ? 115 : 105, Soft);
      Dot(g, dotC, x + r + 1f, cy, r);
      Dot(g, dotC, x + r * 4.4f + 1f, cy, r);
      float w = r * 5.6f + 2f;
      if (!string.IsNullOrEmpty(unit)) {
        var fmt = TypographicFormat;
        if (TryGetAxisTransform(g, out float sx, out float sy, out float tx, out float ty)) {
          var uf = GetCachedFont("Segoe UI", unitSize * sy, FontStyle.Regular, out bool ownU);
          try {
            float pxX = (float)Math.Round((x + w + size * 0.14f) * sx + tx);
            float pxBase = (float)Math.Round(baseline * sy + ty);
            var st = g.Save();
            try {
              g.ResetTransform();
              g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
              using (var ub = new SolidBrush(Soft)) g.DrawString(unit, uf, ub, pxX, pxBase - Ascent(uf), fmt);
            } finally { g.Restore(st); }
          } finally { if (ownU) uf.Dispose(); }
        } else {
          var uf = GetCachedFont("Segoe UI", unitSize, FontStyle.Regular, out bool ownU);
          try { using (var ub = new SolidBrush(Soft)) g.DrawString(unit, uf, ub, x + w + size * 0.14f, baseline - Ascent(uf), fmt); }
          finally { if (ownU) uf.Dispose(); }
        }
      }
      return w;
    }

    internal static float MetricOrEmpty(Graphics g, string value, string unit, float x, float baseline, float size, float unitSize, Color ink) {
      return string.IsNullOrEmpty(value)
        ? MetricEmpty(g, unit, x, baseline, size, unitSize)
        : Metric(g, value, unit, x, baseline, size, unitSize, ink);
    }

    // Baseline-aligned Fluent 2 KPI metric rendered at native physical pixel size (zero transform blur).
    internal static float Metric(Graphics g,string value,string unit,float x,float baseline,float size,float unitSize,Color ink) {
      var fmt=TypographicFormat;
      var numStyle=NumFace=="Segoe UI"?FontStyle.Bold:FontStyle.Regular;
      if(TryGetAxisTransform(g,out float sx,out float sy,out float tx,out float ty)) {
        var vf=GetCachedFont(NumFace,size*sy,numStyle,out bool ownV);
        var uf=GetCachedFont("Segoe UI",unitSize*sy,FontStyle.Regular,out bool ownU);
        try {
          float pxX=(float)Math.Round(x*sx+tx);
          float pxBase=(float)Math.Round(baseline*sy+ty);
          var st=g.Save();
          try {
            g.ResetTransform();
            g.TextRenderingHint=TextRenderingHint.ClearTypeGridFit;
            using(var vb=new SolidBrush(ink))
            using(var ub=new SolidBrush(Muted)) {
              g.DrawString(value,vf,vb,pxX,pxBase-Ascent(vf),fmt);
              float pw=g.MeasureString(value,vf,PointF.Empty,fmt).Width;
              if(!string.IsNullOrEmpty(unit))
                g.DrawString(unit,uf,ub,(float)Math.Round(pxX+pw+size*sx*.12f),pxBase-Ascent(uf),fmt);
              return pw/sx;
            }
          } finally { g.Restore(st); }
        } finally {
          if(ownV)vf.Dispose();
          if(ownU)uf.Dispose();
        }
      }
      var fallbackVf=GetCachedFont(NumFace,size,numStyle,out bool ownFV);
      var fallbackUf=GetCachedFont("Segoe UI",unitSize,FontStyle.Regular,out bool ownFU);
      try {
        using(var vb=new SolidBrush(ink))
        using(var ub=new SolidBrush(Muted)) {
          g.DrawString(value,fallbackVf,vb,x,baseline-Ascent(fallbackVf),fmt);
          float w=g.MeasureString(value,fallbackVf,PointF.Empty,fmt).Width;
          if(!string.IsNullOrEmpty(unit)) g.DrawString(unit,fallbackUf,ub,x+w+size*.12f,baseline-Ascent(fallbackUf),fmt);
          return w;
        }
      } finally {
        if(ownFV)fallbackVf.Dispose();
        if(ownFU)fallbackUf.Dispose();
      }
    }

    const TextFormatFlags MeasureFlags=TextFormatFlags.NoPrefix|TextFormatFlags.SingleLine|TextFormatFlags.NoPadding;

    internal static float MeasureText(Graphics g,string text,float size,bool bold=false,string face="Microsoft YaHei UI") {
      if(string.IsNullOrEmpty(text))return 0;
      float sx=1f, sy=1f;
      if(g!=null && TryGetAxisTransform(g,out float mSx,out float mSy,out _,out _)){sx=mSx;sy=mSy;}
      var f=GetCachedFont(face,size*sy,bold?FontStyle.Bold:FontStyle.Regular,out bool owned);
      try {
        var sz=g!=null
          ? TextRenderer.MeasureText(g,text,f,new Size(int.MaxValue,int.MaxValue),MeasureFlags)
          : TextRenderer.MeasureText(text,f,new Size(int.MaxValue,int.MaxValue),MeasureFlags);
        return sz.Width/sx;
      } finally {
        if(owned)f.Dispose();
      }
    }

    // Measure text using the exact same physical GDI ClearType font as Label() plus a small safety margin so badges/toasts never clip.
    internal static float MeasureLabel(Graphics g,string text,float size,bool bold=false,string face="Microsoft YaHei UI") {
      if(string.IsNullOrEmpty(text))return 0;
      return MeasureText(g,text,size,bold,face)+2.5f;
    }

    internal static float BadgeWidth(Graphics g,string text,float maxWidth=0) {
      float w=(float)Math.Ceiling(MeasureLabel(g,text,12,false))+18;
      if(maxWidth>24 && w>maxWidth)w=maxWidth;
      return w;
    }

    // Crisp native GDI ClearType text rendering at physical pixel coordinates (zero ScaleTransform blur).
    // Uses native HDC paint clipping (no custom GDI+ SetClip inside Label callers) for minimal per-label overhead.
    internal static void Label(Graphics g,string text,float x,float y,float width,float height,float size,Color color,
        bool bold=false,StringAlignment align=StringAlignment.Near,string face="Microsoft YaHei UI") {
      if(string.IsNullOrEmpty(text) || width<=0 || height<=0)return;
      var style=bold?FontStyle.Bold:FontStyle.Regular;
      if(TryGetAxisTransform(g,out float sx,out float sy,out float tx,out float ty)) {
        int pxL=(int)Math.Round(x*sx+tx);
        int pxT=(int)Math.Round(y*sy+ty);
        int pxR=(int)Math.Round((x+width)*sx+tx);
        int pxB=(int)Math.Round((y+height)*sy+ty);
        if(pxR<=pxL || pxB<=pxT)return;
        var rect=new Rectangle(pxL,pxT,pxR-pxL,pxB-pxT);
        var f=GetCachedFont(face,size*sy,style,out bool owned);
        var st=g.Save();
        try {
          g.ResetTransform();
          if(color.A==255) {
            TextFormatFlags flags=TextFormatFlags.NoPrefix|TextFormatFlags.SingleLine|TextFormatFlags.VerticalCenter
              |TextFormatFlags.EndEllipsis|TextFormatFlags.NoPadding;
            if(align==StringAlignment.Center) flags|=TextFormatFlags.HorizontalCenter;
            else if(align==StringAlignment.Far) flags|=TextFormatFlags.Right;
            else flags|=TextFormatFlags.Left;
            TextRenderer.DrawText(g,text,f,rect,color,flags);
          } else {
            g.TextRenderingHint=TextRenderingHint.ClearTypeGridFit;
            using(var brush=new SolidBrush(color))
            using(var fmt=new StringFormat{Alignment=align,LineAlignment=StringAlignment.Center,
                Trimming=StringTrimming.EllipsisCharacter,FormatFlags=StringFormatFlags.NoWrap})
              g.DrawString(text,f,brush,rect,fmt);
          }
        } finally {
          g.Restore(st);
          if(owned)f.Dispose();
        }
        return;
      }
      var fallback=GetCachedFont(face,size,style,out bool ownFallback);
      try {
        using(var brush=new SolidBrush(color))
        using(var fmt=new StringFormat{Alignment=align,LineAlignment=StringAlignment.Center,
            Trimming=StringTrimming.EllipsisCharacter,FormatFlags=StringFormatFlags.NoWrap})
          g.DrawString(text,fallback,brush,new RectangleF(x,y,width,height),fmt);
      } finally {
        if(ownFallback)fallback.Dispose();
      }
    }

    // Draw a subtle Fluent 2 status pill directly onto a graphics surface (neutral by default; semantic tint only when passed).
    internal static float Badge(Graphics g,string text,float x,float y,Color? tint=null,Color? textInk=null,float maxWidth=0) {
      float w=BadgeWidth(g,text,maxWidth);
      bool neutral=!tint.HasValue && !textInk.HasValue;
      Color fill=neutral?BadgeNeutralFill:Color.FromArgb(IsLight?26:38,tint??Mint);
      Color ink=neutral?BadgeNeutralInk:(textInk??tint??AccentText);
      Box(g,x,y,w,22,11,fill);
      Label(g,text,x+4,y,Math.Max(8,w-8),22,FontCaption,ink,false,StringAlignment.Center);
      return w;
    }

    // Standard Win11 Fluent 2 Settings Row: left title + optional 1-line caption, optional bottom hairline divider.
    // Returns the logical X coordinate right after the title so callers can optionally place an inline info glyph or badge.
    internal static float SettingsRow(Graphics g,float x,float y,float width,string title,string desc,
        float rightReserve=0,bool dividerBelow=false,float rowHeight=56) {
      float textW=Math.Max(60,width-rightReserve-(rightReserve>0?16:0));
      if(string.IsNullOrEmpty(desc)) {
        Label(g,title,x,y,textW,rowHeight,FontBody,Ink,false);
      } else {
        float topPad=Math.Max(6,(rowHeight-42)/2f);
        Label(g,title,x,y+topPad,textW,22,FontBody,Ink,false);
        Label(g,desc,x,y+topPad+22,textW,20,FontCaption,Soft,false);
      }
      if(dividerBelow) {
        using(var p=new Pen(Divider,Hair(g))) g.DrawLine(p,x,y+rowHeight,x+width,y+rowHeight);
      }
      return x+Math.Min(textW,(float)Math.Ceiling(MeasureText(g,title,FontBody,false)))+6;
    }

    // Inline subtle Fluent info glyph (E946) used for optional hover tooltips.
    internal static void InfoGlyph(Graphics g,float x,float y,bool hover=false) {
      Icon(g,"info",hover?Mint:Soft,x,y,13);
    }

    // Crisp 270-degree circular arc gauge for compact telemetry cards (e.g., Fan RPM load).
    internal static void DrawArcGauge(Graphics g,float cx,float cy,float radius,float thickness,float fraction,
        Color fillColor,string centerText,string subText=null) {
      float frac=Math.Max(0f,Math.Min(1f,fraction));
      var rect=new RectangleF(cx-radius,cy-radius,radius*2f,radius*2f);
      using(var trackPen=new Pen(TrackBg,thickness){StartCap=LineCap.Round,EndCap=LineCap.Round})
        g.DrawArc(trackPen,rect,135f,270f);
      if(frac>0.005f) {
        using(var valPen=new Pen(fillColor,thickness){StartCap=LineCap.Round,EndCap=LineCap.Round})
          g.DrawArc(valPen,rect,135f,270f*frac);
      }
      if(!string.IsNullOrEmpty(centerText)) {
        float textY=string.IsNullOrEmpty(subText)?cy-9f:cy-11f;
        Label(g,centerText,cx-radius+2,textY,radius*2f-4,18,12.5f,Ink,true,StringAlignment.Center,"Segoe UI");
      }
      if(!string.IsNullOrEmpty(subText)) {
        Label(g,subText,cx-radius+2,cy+5f,radius*2f-4,14,10f,Soft,false,StringAlignment.Center,"Segoe UI");
      }
    }

    internal static void Dot(Graphics g,Color c,float x,float y,float r) {
      using(var b=new SolidBrush(c))g.FillEllipse(b,x-r,y-r,r*2,r*2);
    }

    static readonly string GlyphFace =
      FontFamily.Families.Any(f=>f.Name=="Segoe Fluent Icons") ? "Segoe Fluent Icons" :
      FontFamily.Families.Any(f=>f.Name=="Segoe MDL2 Assets") ? "Segoe MDL2 Assets" : null;

    static string ResolveFluentGlyph(string name) {
      switch(name) {
        case "home":     return "\uE80F";
        case "settings": return "\uE713";
        case "history":  return "\uE81C";
        case "keys":     return "\uE765";
        case "perf":     return "\uEC4A";
        case "fast":     return "\uE945";
        case "eye":      return "\uE890";
        case "pause":    return "\uE769";
        case "play":     return "\uE768";
        case "check":    return "\uE73E";
        case "external": return "\uE8A7";
        case "sun":
        case "daily":    return "\uE706";
        case "moon":     return "\uE708";
        case "info":     return "\uE946";
        case "warn":     return "\uE7BA";
        case "error":    return "\uEA39";
        case "question": return "\uE897";
        case "edit":     return "\uE70F";
        case "undo":     return "\uE7A7";
        case "redo":     return "\uE7A6";
        case "arrow":    return "\uE72A";
        case "more":     return "\uE712";
        case "backup":   return "\uE7B8";
        case "office":   return "\uE821";
        case "game":     return "\uE7FC";
        case "move":     return "\uE759";
        default:         return null;
      }
    }

    static bool TryDrawFluentGlyph(Graphics g,string name,Color color,float x,float y,float size) {
      if(GlyphFace==null)return false;
      string glyph=ResolveFluentGlyph(name);
      if(glyph==null)return false;
      if(TryGetAxisTransform(g,out float sx,out float sy,out float tx,out float ty)) {
        float pxSize=size*sy;
        float pxX=(float)Math.Round(x*sx+tx);
        float pxY=(float)Math.Round(y*sy+ty);
        float pxW=(float)Math.Round(size*sx);
        float pxH=(float)Math.Round(size*sy);
        var f=GetCachedFont(GlyphFace,pxSize,FontStyle.Regular,out bool owned);
        var st=g.Save();
        try {
          g.ResetTransform();
          g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
          using(var br=new SolidBrush(color))
          using(var fmt=new StringFormat(TypographicFormat){
            Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center,
            FormatFlags=StringFormatFlags.NoWrap|StringFormatFlags.NoClip
          }) {
            g.DrawString(glyph,f,br,new RectangleF(pxX-2f,pxY-1.5f,pxW+4f,pxH+4f),fmt);
          }
        } finally {
          g.Restore(st);
          if(owned)f.Dispose();
        }
        return true;
      }
      return false;
    }

    // Native Segoe Fluent Icons (Win11) with unified 1.45px monoline vector fallback for hardware glyphs.
    internal static void Icon(Graphics g,string name,Color color,float x,float y,float size=20) {
      if(TryDrawFluentGlyph(g,name,color,x,y,size))return;
      float px=Hair(g);
      var state=g.Save();g.TranslateTransform(Snap(x,px),Snap(y,px));g.ScaleTransform(size/20f,size/20f);
      using(var p=new Pen(color,1.45f*20f/size){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round}) {
        void Line(params int[] v) {
          var pts=new Point[v.Length/2];for(int i=0;i<pts.Length;i++)pts[i]=new Point(v[i*2],v[i*2+1]);
          g.DrawLines(p,pts);
        }
        void Rect(int a,int b,int w,int h,int r=2){using(var shape=Round(a,b,w,h,r))g.DrawPath(p,shape);}
        switch(name) {
          case "home":Rect(2,2,6,7);Rect(12,2,6,4);Rect(2,13,6,5);Rect(12,10,6,8);break;
          case "layout":Rect(1,3,18,14,3);Line(2,8,18,8);Line(7,9,7,16);break;
          case "style":g.DrawEllipse(p,2,2,16,16);g.DrawArc(p,5,5,10,10,90,180);Line(10,3,10,17);break;
          case "curve":case "fan":
            for(int i=0;i<4;i++){
              g.DrawBezier(p,10,8,4,4,12,-2,14,4);g.DrawBezier(p,14,4,14,6,12,6,11,9);
              g.TranslateTransform(10,10);g.RotateTransform(90);g.TranslateTransform(-10,-10);
            }g.DrawEllipse(p,8,8,4,4);break;
          case "history":g.DrawArc(p,2,2,16,16,209,308);Line(2,2,2,7,7,7);Line(10,6,10,10,13,12);break;
          case "keys":Rect(1,4,18,12);for(int i=4;i<18;i+=4){Line(i,8,i+1,8);Line(i,11,i+1,11);}Line(7,14,13,14);break;
          case "backup":Rect(2,2,16,5);Line(3,8,3,17,17,17,17,8);Line(8,11,12,11);break;
          case "move":Line(10,1,10,19);Line(1,10,19,10);Line(7,4,10,1,13,4);Line(7,16,10,19,13,16);Line(4,7,1,10,4,13);Line(16,7,19,10,16,13);break;
          case "office":Rect(2,5,16,12);Line(7,5,7,2,13,2,13,5);Line(2,10,18,10);Line(10,10,10,12);break;
          case "daily":case "sun":g.DrawEllipse(p,6,6,8,8);for(int i=0;i<8;i++){Line(10,1,10,3);g.TranslateTransform(10,10);g.RotateTransform(45);g.TranslateTransform(-10,-10);}break;
          case "moon":g.DrawArc(p,3,3,14,14,35,235);g.DrawBezier(p,10f,3f,7.8f,8.5f,10.5f,13.4f,15.73f,14.02f);break;
          case "game":
            g.DrawBezier(p,3f,8.5f,4.5f,5f,7f,6.5f,10f,6.5f);
            g.DrawBezier(p,10f,6.5f,13f,6.5f,15.5f,5f,17f,8.5f);
            g.DrawBezier(p,17f,8.5f,19f,15.5f,16.5f,17f,13.5f,13.5f);
            g.DrawLine(p,13.5f,13.5f,6.5f,13.5f);
            g.DrawBezier(p,6.5f,13.5f,3.5f,17f,1f,15.5f,3f,8.5f);
            Line(5,10,8,10);Line(6,9,6,11);Dot(g,color,13,11,0.95f);Dot(g,color,15,9.5f,0.95f);break;
          case "eco":g.DrawBezier(p,5,15,1,5,13,6,17,2);g.DrawBezier(p,17,2,19,13,13,19,5,15);Line(2,18,12,9);break;
          case "fast":Line(12,1,3,12,9,12,8,19,17,8,11,8,12,1);break;
          case "check":Line(3,10,8,15,17,5);break;
          case "pause":Line(7,5,7,15);Line(13,5,13,15);break;
          case "play":Line(6,3,16,10,6,17,6,3);break;
          case "memory":Rect(1,5,18,10);Line(5,8,5,11);Line(10,8,10,11);Line(15,8,15,11);Line(4,16,4,17);Line(16,16,16,17);break;
          case "more":for(int i=4;i<=16;i+=6)Dot(g,color,i,10,1.25f);break;
          case "undo":Line(8,4,3,9,8,14);g.DrawBezier(p,3,9,13,7,16,10,17,16);break;
          case "redo":Line(12,4,17,9,12,14);g.DrawBezier(p,17,9,7,7,4,10,3,16);break;
          case "arrow":Line(4,10,16,10);Line(11,5,16,10,11,15);break;
          case "eye":g.DrawBezier(p,1,10,6,1,14,1,19,10);g.DrawBezier(p,1,10,6,19,14,19,19,10);g.DrawEllipse(p,7,7,6,6);break;
          case "perf":g.DrawArc(p,2,4,16,16,165,210);Line(10,12,15,7);Dot(g,color,10,12,1.2f);break;
          case "overlay":Rect(1,3,18,12,2);Line(6,18,14,18);Line(10,15,10,18);Rect(9,6,8,4,1);break;
          case "settings":
            g.DrawEllipse(p,6.5f,6.5f,7,7);
            for(int i=0;i<6;i++){Line(10,2,10,4);g.TranslateTransform(10,10);g.RotateTransform(60);g.TranslateTransform(-10,-10);}break;
          case "cpu":Rect(5,5,10,10,2);Line(8,2,8,5);Line(12,2,12,5);Line(8,15,8,18);Line(12,15,12,18);Line(2,8,5,8);Line(2,12,5,12);Line(15,8,18,8);Line(15,12,18,12);break;
          case "gpu":Rect(2,5,16,10,2);g.DrawEllipse(p,5,7.5f,5,5);g.DrawEllipse(p,12,7.5f,4,4);Line(5,15,5,18);Line(9,15,9,18);break;
          case "edit":Line(3,17,4,13,14,3,17,6,7,16,3,17);Line(12,5,15,8);break;
          case "external":Line(7,13,16,4);Line(10,4,16,4,16,10);Line(14,13,14,16,4,16,4,6,7,6);break;
          case "info":g.DrawEllipse(p,2,2,16,16);Line(10,9,10,14);Dot(g,color,10,6.2f,0.9f);break;
          case "warn":Line(10,2,18,17,2,17,10,2);Line(10,7,10,12);Dot(g,color,10,14.5f,0.9f);break;
          case "error":g.DrawEllipse(p,2,2,16,16);Line(7,7,13,13);Line(13,7,7,13);break;
          case "question":g.DrawEllipse(p,2,2,16,16);g.DrawArc(p,7,5.5f,6,5.5f,190,210);Line(10,11,10,13);Dot(g,color,10,15f,0.9f);break;
        }
      }
      g.Restore(state);
    }

    // Mid-tone Win11 Bloom wallpaper backdrop for realistic overlay preview contrast.
    internal static void Aurora(Graphics g,int w,int h,bool light) {
      using(var bg=new LinearGradientBrush(new Rectangle(0,0,w,h),
          light?Hex(0x9DBFE8):Hex(0x132033),
          light?Hex(0xC9DAF0):Hex(0x1C2538),12f))
        g.FillRectangle(bg,0,0,w,h);
      using(var p=new GraphicsPath()) {
        p.AddEllipse(w*.22f,-h*.55f,w*.62f,h*1.9f);
        using(var b=new PathGradientBrush(p){
          CenterColor=light?Color.FromArgb(140,74,136,224):Color.FromArgb(75,54,132,216),
          SurroundColors=new[]{Color.Transparent}
        })g.FillPath(b,p);
      }
      using(var p=new GraphicsPath()) {
        p.AddEllipse(w*.42f,-h*.15f,w*.48f,h*1.45f);
        using(var b=new PathGradientBrush(p){
          CenterColor=light?Color.FromArgb(90,150,132,230):Color.FromArgb(46,124,104,205),
          SurroundColors=new[]{Color.Transparent}
        })g.FillPath(b,p);
      }
    }
  }

  // Non-interactive Fluent 2 status pill badge (neutral by default; pass Tint/TextInk for semantic emphasis).
  internal sealed class StudioBadge : Control {
    readonly float dpi;
    internal StringAlignment Align=StringAlignment.Far;
    internal Color? Tint { get; set; }
    internal Color? TextInk { get; set; }
    internal StudioBadge(float scale,string text) {
      dpi=scale;Text=text;DoubleBuffered=true;TabStop=false;BackColor=StudioUi.Page;
    }
    protected override void OnTextChanged(EventArgs e){base.OnTextChanged(e);Invalidate();}
    protected override void OnPaint(PaintEventArgs e) {
      var g=e.Graphics;
      using(var bg=new SolidBrush(BackColor))g.FillRectangle(bg,ClientRectangle);
      Begin(g,dpi);
      float w=Width/dpi,h=Height/dpi;
      float pillW=Math.Min(w,BadgeWidth(g,Text));
      float x=Align==StringAlignment.Far?Math.Max(0,w-pillW):Align==StringAlignment.Center?Math.Max(0,(w-pillW)/2):0;
      float y=(h-22)/2;
      bool neutral=!Tint.HasValue && !TextInk.HasValue;
      Color fill=neutral?BadgeNeutralFill:Color.FromArgb(IsLight?26:38,Tint??Mint);
      Color ink=neutral?BadgeNeutralInk:(TextInk??Tint??AccentText);
      Box(g,x,y,pillW,22,11,fill);
      Label(g,Text,x+4,y,Math.Max(8,pillW-8),22,FontCaption,ink,false,StringAlignment.Center);
    }
  }

  // Fluent 2 ToggleSwitch: 40x20 pill, smooth animated knob glide + 83ms hover expansion, Win11 focus ring.
  internal sealed class StudioToggle : CheckBox {
    readonly float dpi;
    bool silentToggle;
    float animT;
    float hoverT;
    internal StudioToggle(float scale){dpi=scale;DoubleBuffered=true;Cursor=Cursors.Hand;}
    internal void SetCheckedSilent(bool value) {
      if(Checked==value)return;
      StudioAnimator.Cancel(this,"toggle");
      animT=value?1f:0f;
      silentToggle=true;
      try{Checked=value;}finally{silentToggle=false;}
      Invalidate();
    }
    void AnimateHover(float target) {
      if(!IsHandleCreated || !Visible || !StudioAnimator.AnimationsEnabled) {
        StudioAnimator.Cancel(this,"hover");
        hoverT=target;
        Invalidate();
        return;
      }
      float start=hoverT, elapsed=0f;
      const float dur=0.083f;
      StudioAnimator.Start(this,"hover",dt=>{
        elapsed+=dt;
        float p=StudioAnimator.EaseOutCubic(elapsed/dur);
        hoverT=start+(target-start)*p;
        Invalidate();
        if(elapsed>=dur){hoverT=target;return false;}
        return true;
      });
    }
    protected override void OnCheckedChanged(EventArgs e){
      float target=Checked?1f:0f;
      if(silentToggle || !IsHandleCreated || !Visible || !StudioAnimator.AnimationsEnabled) {
        StudioAnimator.Cancel(this,"toggle");
        animT=target;
        Invalidate();
      } else {
        float start=animT, elapsed=0f;
        const float dur=0.135f;
        StudioAnimator.Start(this,"toggle",dt=>{
          elapsed+=dt;
          float p=StudioAnimator.EaseOutCubic(elapsed/dur);
          animT=start+(target-start)*p;
          Invalidate();
          if(elapsed>=dur){animT=target;return false;}
          return true;
        });
      }
      if(!silentToggle)base.OnCheckedChanged(e);
    }
    protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);AnimateHover(1f);}
    protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);AnimateHover(0f);}
    protected override void OnMouseDown(MouseEventArgs e){HideFocusCues(this);base.OnMouseDown(e);}
    protected override void OnPaint(PaintEventArgs e) {
      var g=e.Graphics;
      using(var bg=new SolidBrush(BackColor))g.FillRectangle(bg,ClientRectangle);
      Begin(g,dpi);float h=Height/dpi, cy=h/2, kr=6f+hoverT;
      float t=Math.Max(0f,Math.Min(1f,animT));
      Color onFill=StudioAnimator.LerpColor(Mint,AccentHover,hoverT);
      Color offFill=StudioAnimator.LerpColor(Color.FromArgb(0,ControlFillHover),ControlFillHover,hoverT);
      Color pillFill=StudioAnimator.LerpColor(offFill,onFill,t);
      Color? border=t<0.95f?Color.FromArgb((int)Math.Round(StrongStroke.A*(1f-t)),StrongStroke):(Color?)null;
      Box(g,1,cy-10,40,20,10,pillFill,border);
      Color knob=StudioAnimator.LerpColor(Muted,AccentInk,t);
      Dot(g,knob,11f+20f*t,cy,kr);
      if(Focused && ShowFocusCues) FocusRing(g,1,cy-10,40,20,10);
      Label(g,Text,50,0,Width/dpi-50,h,13,Ink,false);
    }
    protected override void Dispose(bool disposing){if(disposing)StudioAnimator.CancelAll(this);base.Dispose(disposing);}
  }

  internal sealed class StudioCard : Panel {
    readonly float scale;
    internal StudioCard(float dpi) {
      scale=dpi;BackColor=StudioUi.Page;DoubleBuffered=true;
    }
    protected override void OnPaint(PaintEventArgs e) {
      var g=e.Graphics;
      using(var bg=new SolidBrush(StudioUi.Page))g.FillRectangle(bg,ClientRectangle);
      var state=g.Save();StudioUi.Begin(g,scale);
      StudioUi.FluentCard(g,1,1,Width/scale-2,Height/scale-2,8);
      g.Restore(state);base.OnPaint(e);
    }
  }

  internal sealed class StudioButton : Button {
    internal string Glyph;
    internal string Subtitle;
    internal bool FlatRail, Primary, Profile, Keycaps, ExternalMark, CheckChip, MicaBackdrop, DraftDot;
    internal bool Switch { get; set; }
    internal Color? Swatch;
    internal Func<StudioButton,RectangleF?> ExternalRailPill;
    bool active;
    float switchT;
    bool switchInit;
    internal bool Active {
      get => active;
      set {
        bool changed=active!=value;
        active=value;
        float target=value?1f:0f;
        if(!Switch) { switchT=target; switchInit=true; return; }
        if(!switchInit || !changed || !IsHandleCreated || !Visible || !StudioAnimator.AnimationsEnabled) {
          StudioAnimator.Cancel(this,"switch");
          switchT=target; switchInit=true;
          return;
        }
        float start=switchT, elapsed=0f;
        const float dur=0.135f;
        StudioAnimator.Start(this,"switch",dt=>{
          elapsed+=dt;
          float p=StudioAnimator.EaseOutCubic(elapsed/dur);
          switchT=start+(target-start)*p;
          Invalidate();
          if(elapsed>=dur){switchT=target;return false;}
          return true;
        });
      }
    }
    bool down;
    float hoverT;
    readonly float dpi;
    internal StudioButton(float scale,string text,string glyph,Action click) {
      dpi=scale;Text=text;Glyph=glyph;Cursor=Cursors.Hand;
      FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;BackColor=StudioUi.Page;
      UseVisualStyleBackColor=false;DoubleBuffered=true;if(click!=null)Click+=(s,e)=>click();
    }
    void AnimateHover(float target) {
      if(!IsHandleCreated || !Visible || !StudioAnimator.AnimationsEnabled) {
        StudioAnimator.Cancel(this,"hover");
        hoverT=target;
        Invalidate();
        return;
      }
      float start=hoverT, elapsed=0f;
      const float dur=0.083f;
      StudioAnimator.Start(this,"hover",dt=>{
        elapsed+=dt;
        float p=StudioAnimator.EaseOutCubic(elapsed/dur);
        hoverT=start+(target-start)*p;
        Invalidate();
        if(elapsed>=dur){hoverT=target;return false;}
        return true;
      });
    }
    protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);AnimateHover(1f);}
    protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);down=false;AnimateHover(0f);}
    protected override void OnMouseDown(MouseEventArgs e){HideFocusCues(this);base.OnMouseDown(e);down=true;Invalidate();}
    protected override void OnMouseUp(MouseEventArgs e){base.OnMouseUp(e);down=false;Invalidate();}
    protected override void OnPaint(PaintEventArgs e) {
      var g=e.Graphics;
      if(MicaBackdrop) PaintMicaControlBackdrop(g,this,dpi);
      else using(var bg=new SolidBrush(BackColor))g.FillRectangle(bg,ClientRectangle);
      StudioUi.Begin(g,dpi);
      float w=Width/dpi,h=Height/dpi, r=Profile?CardRadius:ControlRadius;

      if(Swatch.HasValue) {
        Color fill=Swatch.Value;
        Color ink=fill.GetBrightness()>.55f?Hex(0x141820):Color.White;
        if(Active) {
          using(var ring=Round(1,1,w-2,h-2,r+1))
          using(var p=new Pen(Ink,2f)) g.DrawPath(p,ring);
          Box(g,4,4,w-8,h-8,Math.Max(2,r-2),fill,CardStroke);
        } else {
          Box(g,2,2,w-4,h-4,r,fill,CardStroke);
        }
        if(Focused && ShowFocusCues) FocusRing(g,2,2,w-4,h-4,r);
        Label(g,Text,4,0,w-8,h,FontBody,ink,false,StringAlignment.Center,"Segoe UI");
        return;
      }

      if(FlatRail) {
        bool navSel=Active && !Switch;
        Color fill=navSel?RailActive:(Enabled && hoverT>0.01f?StudioAnimator.LerpColor(BackColor,RailHover,hoverT):BackColor);
        Color ink=!Enabled?TextDisabled:Ink;
        if(fill!=BackColor) Box(g,1,1,w-2,h-2,ControlRadius,fill);
        if(ExternalRailPill!=null) {
          var pill=ExternalRailPill(this);
          if(pill.HasValue && pill.Value.Height>0.5f)
            Box(g,pill.Value.X,pill.Value.Y,pill.Value.Width,pill.Value.Height,1.5f,Mint);
        } else if(navSel) {
          Box(g,2,h/2-8,3,16,1.5f,Mint);
        }
        if(Focused && ShowFocusCues) FocusRing(g,1,1,w-2,h-2,ControlRadius);
        bool icon=!string.IsNullOrEmpty(Glyph);
        if(icon) StudioUi.Icon(g,Glyph,navSel?Mint:(Switch?Muted:ink),15,(h-16)/2,16);
        float start=icon?40:12;
        float rightPad=Switch?50:ExternalMark?24:DraftDot?22:6;
        Label(g,Text,start,0,w-start-rightPad,h,FontBody,ink,false,StringAlignment.Near);
        if(ExternalMark) StudioUi.Icon(g,"external",Soft,w-22,(h-12)/2,12);
        else if(DraftDot && !Switch) Dot(g,Warn,w-14,h/2f,3.5f);
        if(Switch) {
          float sx=w-42, cy=h/2;
          float t=Math.Max(0f,Math.Min(1f,switchT));
          Color pillFill=StudioAnimator.LerpColor(Color.FromArgb(0,Mint),Mint,t);
          Color? border=t<0.95f?Color.FromArgb((int)Math.Round(StrongStroke.A*(1f-t)),StrongStroke):(Color?)null;
          Box(g,sx,cy-8,32,16,8,pillFill,border);
          Dot(g,StudioAnimator.LerpColor(Muted,AccentInk,t),sx+8f+16f*t,cy,5);
        }
        return;
      }

      // Multi-select chip: neutral Fluent 2 surface + explicit 16x16 checkbox indicator (never blue-washed).
      if(CheckChip) {
        Color chipFill=!Enabled?ControlFillDisabled:down?ControlFillPressed:StudioAnimator.LerpColor(ControlFill,ControlFillHover,hoverT);
        Color chipInk=!Enabled?TextDisabled:Ink;
        Box(g,1,1,w-2,h-2,ControlRadius,chipFill);
        if(Enabled) ControlEdge(g,1,1,w-2,h-2,ControlRadius);
        else Box(g,1,1,w-2,h-2,ControlRadius,Color.Transparent,ControlStroke);
        if(Focused && ShowFocusCues) FocusRing(g,1,1,w-2,h-2,ControlRadius);
        float bx=10, by=(h-16)/2f;
        if(Active) {
          Color cbFill=!Enabled?AccentDisabled:Mint;
          Color cbCheck=!Enabled?TextDisabled:AccentInk;
          Box(g,bx,by,16,16,4,cbFill);
          using(var cp=new Pen(cbCheck,1.6f){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round})
            g.DrawLines(cp,new[]{new PointF(bx+3.8f,by+8.3f),new PointF(bx+6.8f,by+11.3f),new PointF(bx+12.3f,by+5.0f)});
        } else {
          Box(g,bx,by,16,16,4,Color.Transparent,!Enabled?ControlStroke:StrongStroke);
        }
        float txtSize=w<126?12f:FontBody;
        Label(g,Text,32,0,Math.Max(16,w-38),h,txtSize,chipInk,false,StringAlignment.Near);
        return;
      }

      // Primary action / preset card: neutral elevated surface; selected uses subtle accent wash + 28x28 solid accent icon badge (zero blue outline).
      if(Profile) {
        bool onPage=BackColor==Page;
        Color restFill=onPage?Card:ControlFill;
        Color hovFill=onPage?HoverFill:ControlFillHover;
        Color baseFill=!Enabled?ControlFillDisabled:down?ControlFillPressed:StudioAnimator.LerpColor(restFill,hovFill,hoverT);
        Box(g,1,1,w-2,h-2,CardRadius,baseFill);
        if(Active && Enabled) {
          Box(g,1,1,w-2,h-2,CardRadius,Color.FromArgb(IsLight?14:22,Mint));
          Box(g,1,1,w-2,h-2,CardRadius,Color.Transparent,CardStroke);
        } else if(Enabled) {
          if(onPage) Box(g,1,1,w-2,h-2,CardRadius,Color.Transparent,CardStroke);
          else ControlEdge(g,1,1,w-2,h-2,CardRadius);
        } else {
          Box(g,1,1,w-2,h-2,CardRadius,Color.Transparent,ControlStroke);
        }
        if(Focused && ShowFocusCues) FocusRing(g,1,1,w-2,h-2,CardRadius);
        bool pIcon=!string.IsNullOrEmpty(Glyph);
        Color pInk=!Enabled?TextDisabled:Ink;
        float textStart=14;
        if(pIcon) {
          if(Active && Enabled) {
            float boxY=(h-28)/2f;
            Box(g,12,boxY,28,28,6,Mint);
            StudioUi.Icon(g,Glyph,AccentInk,18,boxY+6,16);
            textStart=48;
          } else {
            StudioUi.Icon(g,Glyph,!Enabled?TextDisabled:Muted,14,(h-18)/2f,18);
            textStart=40;
          }
        }
        float textW=Math.Max(16,w-textStart-(Active?26:10));
        if(!string.IsNullOrEmpty(Subtitle)) {
          float topY=(h-36)/2f;
          Label(g,Text,textStart,topY,textW,19,FontBody,pInk,Active && Enabled,StringAlignment.Near);
          Label(g,Subtitle,textStart,topY+19,textW,17,FontSmall,!Enabled?TextDisabled:Active?Muted:Soft,false,StringAlignment.Near);
        } else {
          Label(g,Text,textStart,0,textW,h,FontBody,pInk,false,StringAlignment.Near);
        }
        if(Active && Enabled) StudioUi.Icon(g,"check",Mint,w-24,(h-14)/2f,14);
        return;
      }

      Color btnFill, btnInk;
      if(Primary) {
        btnFill=!Enabled?AccentDisabled:down?AccentPressed:StudioAnimator.LerpColor(Mint,AccentHover,hoverT);
        btnInk=!Enabled?AccentDisabledInk:(down?Color.FromArgb(IsLight?179:128,AccentInk):AccentInk);
      } else {
        btnFill=!Enabled?ControlFillDisabled:down?ControlFillPressed:StudioAnimator.LerpColor(ControlFill,ControlFillHover,hoverT);
        btnInk=!Enabled?TextDisabled:(down?Muted:Ink);
      }

      if(Keycaps && !Active && Text.Contains("+")) {
        Color kBg=hoverT>0.01f?StudioAnimator.LerpColor(Color.FromArgb(0,ControlFillHover),ControlFillHover,hoverT):Color.Transparent;
        Color? kEdge=hoverT>0.01f?Color.FromArgb((int)Math.Round(ControlStroke.A*hoverT),ControlStroke):(Color?)null;
        Box(g,1,1,w-2,h-2,r,kBg,kEdge);
        var parts=Text.Split('+');
        float[] widths=new float[parts.Length];
        float total=0;
        for(int i=0;i<parts.Length;i++) {
          widths[i]=Math.Max(26,MeasureText(g,parts[i],FontCaption,false,"Segoe UI")+14);
          total+=widths[i]+(i>0?14:0);
        }
        float cx=(w-total)/2f, cy=(h-24)/2f;
        for(int i=0;i<parts.Length;i++) {
          if(i>0) {
            Label(g,"+",cx,cy,14,24,FontCaption,Soft,false,StringAlignment.Center,"Segoe UI");
            cx+=14;
          }
          Box(g,cx,cy,widths[i],24,ControlRadius,ControlFill);
          ControlEdge(g,cx,cy,widths[i],24,ControlRadius);
          Label(g,parts[i],cx,cy,widths[i],24,FontCaption,Ink,false,StringAlignment.Center,"Segoe UI");
          cx+=widths[i];
        }
        if(Focused && ShowFocusCues) FocusRing(g,1,1,w-2,h-2,r);
        return;
      }

      Box(g,1,1,w-2,h-2,r,btnFill);
      if(Enabled) ControlEdge(g,1,1,w-2,h-2,r,Primary);
      else Box(g,1,1,w-2,h-2,r,Color.Transparent,ControlStroke);
      if(Active && !Primary && Enabled) {
        float indW=Math.Min(16f,Math.Max(10f,w-12f));
        Box(g,(w-indW)/2f,h-5.5f,indW,3f,1.5f,Mint);
      }
      if(Focused && ShowFocusCues) FocusRing(g,1,1,w-2,h-2,r);

      bool hasIcon=!string.IsNullOrEmpty(Glyph);
      float glyphSize=16;
      if(hasIcon && Text=="") {
        StudioUi.Icon(g,Glyph,Active && !Primary && Enabled?Mint:btnInk,(w-glyphSize)/2,(h-glyphSize)/2,glyphSize);
      } else if(hasIcon) {
        float tw=MeasureText(g,Text,FontBody,false);
        float groupW=glyphSize+6+tw;
        float gx=Math.Max(10,(w-groupW)/2);
        StudioUi.Icon(g,Glyph,btnInk,gx,(h-glyphSize)/2,glyphSize);
        Label(g,Text,gx+glyphSize+6,0,w-(gx+glyphSize+6)-6,h,FontBody,btnInk,false,StringAlignment.Near);
      } else {
        Label(g,Text,4,0,w-8,h,FontBody,btnInk,false,StringAlignment.Center);
      }
    }
    protected override void Dispose(bool disposing){if(disposing)StudioAnimator.CancelAll(this);base.Dispose(disposing);}
  }
}
