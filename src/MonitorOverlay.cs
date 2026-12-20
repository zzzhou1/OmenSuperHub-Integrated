using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace OmenSuperHub {
  internal sealed partial class MonitorOverlay : Form {
    private const int Edge = 14;
    private static readonly Color LabelInk = Color.FromArgb(0xC2, 0xCB, 0xD6);
    private static readonly Color ValueInk = Color.FromArgb(0xF0, 0xF4, 0xF9);
    private static readonly Color PowerInk = Color.FromArgb(0xD0, 0xD8, 0xE2);
    private static readonly Color Cool = Color.FromArgb(0x7F, 0xDC, 0xC8);
    private static readonly Color Warm = Color.FromArgb(0xF6, 0xC8, 0x6E);
    private static readonly Color Hot = Color.FromArgb(0xFF, 0x90, 0x78);
    internal static volatile string StyleKey = "none";

    // Lock-free single-slot pool of reusable GDI+ rendering resources (0 per-frame GDI+ churn, thread-safe).
    private sealed class RenderScratch : IDisposable {
      internal readonly Font LabelFont = new Font("Microsoft YaHei UI", 11, GraphicsUnit.Pixel);
      internal readonly Font ValueFont = new Font("Consolas", 13, GraphicsUnit.Pixel);
      internal readonly Font PowerFont = new Font("Consolas", 12, GraphicsUnit.Pixel);
      internal readonly FontFamily LabelFamily, ValueFamily, PowerFamily;
      internal readonly float LabelAscent, ValueAscent, PowerAscent;
      internal readonly FontFamily SegoeFamily = new FontFamily("Segoe UI");
      internal readonly float[] SegoeAscentRatio = new float[4];
      internal readonly StringFormat Format = (StringFormat)StringFormat.GenericTypographic.Clone();
      internal readonly GraphicsPath Path = new GraphicsPath();
      internal readonly GraphicsPath PillPath = new GraphicsPath();
      internal readonly Matrix Matrix = new Matrix();
      internal readonly SolidBrush Brush = new SolidBrush(Color.White);
      internal readonly SolidBrush PillBg = new SolidBrush(Color.FromArgb(204, 15, 22, 33));
      internal readonly Pen OutlinePen = new Pen(Color.FromArgb(200, 0, 0, 0), 1.2f);
      internal readonly Pen DivShadow = new Pen(Color.FromArgb(140, 0, 0, 0), 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
      internal readonly Pen DivLight = new Pen(Color.FromArgb(140, 0xC2, 0xCB, 0xD6), 0.9f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
      internal readonly Pen DivPill = new Pen(Color.FromArgb(80, 0xC2, 0xCB, 0xD6), 0.9f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
      internal readonly Pen PillBorder = new Pen(Color.FromArgb(82, 205, 220, 238), 0.9f);
      internal readonly Pen FlatPen = new Pen(Color.White, 1f);
      internal readonly Pen GlyphPen = new Pen(Color.White, 1.85f) { LineJoin = LineJoin.Round };
      internal readonly Pen RoundCapPen = new Pen(Color.White, 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
      internal readonly Pen RoundAllPen = new Pen(Color.White, 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };

      internal RenderScratch() {
        LabelFamily = LabelFont.FontFamily;
        ValueFamily = ValueFont.FontFamily;
        PowerFamily = PowerFont.FontFamily;
        LabelAscent = LabelFont.Size * LabelFamily.GetCellAscent(LabelFont.Style) / LabelFamily.GetEmHeight(LabelFont.Style);
        ValueAscent = ValueFont.Size * ValueFamily.GetCellAscent(ValueFont.Style) / ValueFamily.GetEmHeight(ValueFont.Style);
        PowerAscent = PowerFont.Size * PowerFamily.GetCellAscent(PowerFont.Style) / PowerFamily.GetEmHeight(PowerFont.Style);
        for (int s = 0; s < 4; s++) {
          var fs = (FontStyle)s;
          SegoeAscentRatio[s] = (float)SegoeFamily.GetCellAscent(fs) / SegoeFamily.GetEmHeight(fs);
        }
        OutlinePen.LineJoin = LineJoin.Round;
        OutlinePen.SetLineCap(LineCap.Round, LineCap.Round, DashCap.Round);
        float x = 1.5f, y = 2.0f, w = 267f, h = 26f, d = h;
        PillPath.AddArc(x, y, d, d, 90, 180);
        PillPath.AddArc(x + w - d, y, d, d, 270, 180);
        PillPath.CloseFigure();
      }

      public void Dispose() {
        LabelFont.Dispose(); ValueFont.Dispose(); PowerFont.Dispose();
        LabelFamily.Dispose(); ValueFamily.Dispose(); PowerFamily.Dispose();
        SegoeFamily.Dispose(); Format.Dispose(); Path.Dispose(); PillPath.Dispose();
        Matrix.Dispose(); Brush.Dispose(); PillBg.Dispose();
        OutlinePen.Dispose(); DivShadow.Dispose(); DivLight.Dispose(); DivPill.Dispose();
        PillBorder.Dispose(); FlatPen.Dispose(); GlyphPen.Dispose(); RoundCapPen.Dispose(); RoundAllPen.Dispose();
      }
    }

    private static RenderScratch scratchPool;
    private static RenderScratch RentScratch() {
      return Interlocked.Exchange(ref scratchPool, null) ?? new RenderScratch();
    }
    private static void ReturnScratch(RenderScratch s) {
      if (Interlocked.CompareExchange(ref scratchPool, s, null) != null) s.Dispose();
    }

    private sealed class Row {
      internal readonly string CpuTemp, GpuTemp, CpuPower, GpuPower, Ram;
      internal readonly Color CpuInk, GpuInk, RamInk;
      internal readonly int CpuLevel, GpuLevel, RamLevel;
      static int Level(double? n) => n.HasValue ? (int)Math.Round(Math.Min(100, Math.Max(0, n.Value))) : -1;

      internal Row(MonitorSample sample) {
        CpuLevel = Level(sample.CpuTemp); GpuLevel = Level(sample.GpuTemp); RamLevel = Level(sample.Ram);
        CpuTemp = Format(sample.CpuTemp, "\u00B0", "--");
        GpuTemp = Format(sample.GpuTemp, "\u00B0", "--");
        CpuPower = Format(sample.CpuPower, "W", "");
        GpuPower = Format(sample.GpuPower, "W", "");
        Ram = Format(sample.Ram, "%", "--");
        CpuInk = TemperatureInk(sample.CpuTemp);
        GpuInk = TemperatureInk(sample.GpuTemp);
        RamInk = sample.Ram >= 80 ? Hot : Cool;
      }

      private static string Format(double? value, string unit, string missing) {
        return value.HasValue
          ? Math.Round(value.Value).ToString(CultureInfo.InvariantCulture) + unit
          : missing;
      }

      private static Color TemperatureInk(double? value) {
        if (!value.HasValue) return ValueInk;
        return value >= 84 ? Hot : value >= 72 ? Warm : Cool;
      }

      internal bool Matches(Row other) {
        return other != null && CpuTemp == other.CpuTemp && GpuTemp == other.GpuTemp
          && CpuPower == other.CpuPower && GpuPower == other.GpuPower && Ram == other.Ram
          && CpuInk == other.CpuInk && GpuInk == other.GpuInk && RamInk == other.RamInk;
      }
    }

    private Row displayed;
    private float displayedScale;
    private string displayedStyle;
    private bool hasKey;
    private int keyCpuT, keyGpuT, keyCpuP, keyGpuP, keyRam, keyCpuTier, keyGpuTier, keyRamTier;
    private string keyLoc;
    private Rectangle keyArea, keyTarget;
    private int keyTextSize;
    private float keyDpiScale;

    // Persistent top-down 32bpp DIB surface + HDC to avoid per-second Bitmap/GetHbitmap/DC churn.
    private IntPtr surfaceDc, surfaceHbmp, surfacePrev, surfaceBits;
    private Bitmap surfaceBmp;
    private Size surfaceSize;

    internal MonitorOverlay() {
      AutoScaleMode = AutoScaleMode.None;
      FormBorderStyle = FormBorderStyle.None;
      StartPosition = FormStartPosition.Manual;
      ShowInTaskbar = false;
      // Form.TopMost can activate a new HWND before ShowWithoutActivation runs.
    }

    protected override bool ShowWithoutActivation { get { return true; } }

    protected override CreateParams CreateParams {
      get {
        var cp = base.CreateParams;
        cp.ExStyle |= WS_EX_TOPMOST | WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE;
        return cp;
      }
    }

    private void ReleaseSurface() {
      if (surfaceBmp != null) { surfaceBmp.Dispose(); surfaceBmp = null; }
      if (surfaceDc != IntPtr.Zero) {
        if (surfacePrev != IntPtr.Zero) { SelectObject(surfaceDc, surfacePrev); surfacePrev = IntPtr.Zero; }
        DeleteDC(surfaceDc);
        surfaceDc = IntPtr.Zero;
      }
      if (surfaceHbmp != IntPtr.Zero) { DeleteObject(surfaceHbmp); surfaceHbmp = IntPtr.Zero; }
      surfaceBits = IntPtr.Zero;
      surfaceSize = Size.Empty;
    }

    private bool EnsureSurface(Size size) {
      if (surfaceBmp != null && surfaceSize == size) return true;
      ReleaseSurface();
      IntPtr dc = CreateCompatibleDC(IntPtr.Zero);
      if (dc == IntPtr.Zero) return false;
      var bmi = new BitmapInfoHeader {
        biSize = 40,
        biWidth = size.Width,
        biHeight = -size.Height, // top-down
        biPlanes = 1,
        biBitCount = 32,
        biCompression = 0
      };
      IntPtr bits;
      IntPtr hbmp = CreateDIBSection(dc, ref bmi, 0, out bits, IntPtr.Zero, 0);
      if (hbmp == IntPtr.Zero || bits == IntPtr.Zero) {
        if (hbmp != IntPtr.Zero) DeleteObject(hbmp);
        DeleteDC(dc);
        return false;
      }
      IntPtr prev = SelectObject(dc, hbmp);
      if (prev == IntPtr.Zero) {
        DeleteObject(hbmp);
        DeleteDC(dc);
        return false;
      }
      try {
        surfaceBmp = new Bitmap(size.Width, size.Height, size.Width * 4, PixelFormat.Format32bppPArgb, bits);
      } catch {
        SelectObject(dc, prev);
        DeleteObject(hbmp);
        DeleteDC(dc);
        throw;
      }
      surfaceDc = dc;
      surfaceHbmp = hbmp;
      surfacePrev = prev;
      surfaceBits = bits;
      surfaceSize = size;
      return true;
    }

    protected override void OnHandleDestroyed(EventArgs e) {
      displayed = null;
      hasKey = false;
      ReleaseSurface();
      base.OnHandleDestroyed(e);
    }

    protected override void Dispose(bool disposing) {
      if (disposing) ReleaseSurface();
      base.Dispose(disposing);
    }

    private static int RoundKey(double? v) => v.HasValue ? (int)Math.Round(v.Value) : int.MinValue;
    private static int TempTier(double? v) => !v.HasValue ? 0 : v >= 84 ? 3 : v >= 72 ? 2 : 1;

    internal void UpdateReading(MonitorSample sample, string loc, Screen screen, int textSize) {
      var area = (screen ?? Screen.PrimaryScreen).WorkingArea;
      float dpiScale = GetScale(area);
      string style = StyleKey;

      int cT = RoundKey(sample.CpuTemp), gT = RoundKey(sample.GpuTemp);
      int cP = RoundKey(sample.CpuPower), gP = RoundKey(sample.GpuPower);
      int ram = sample.Ram ?? int.MinValue;
      int cTier = TempTier(sample.CpuTemp), gTier = TempTier(sample.GpuTemp);
      int rTier = sample.Ram >= 80 ? 2 : 1;

      // Zero-allocation fast path when readings, layout inputs, and style are unchanged.
      if (Visible && hasKey && style == displayedStyle && textSize == keyTextSize &&
          dpiScale == keyDpiScale && area == keyArea && Bounds == keyTarget &&
          string.Equals(loc, keyLoc, StringComparison.Ordinal) &&
          cT == keyCpuT && gT == keyGpuT && cP == keyCpuP && gP == keyGpuP && ram == keyRam &&
          cTier == keyCpuTier && gTier == keyGpuTier && rTier == keyRamTier) {
        SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0,
          SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);
        return;
      }

      float scale;
      var target = GetTarget(area, loc, textSize, dpiScale, out scale);

      // Windows retains the last layered surface until the HWND is destroyed.
      var row = new Row(sample);
      if (!Visible || scale != displayedScale || style != displayedStyle || Bounds != target || !row.Matches(displayed)) {
        if (!PresentDirect(row, scale, style, target.Location)) return;
        // UpdateLayeredWindow can move the native window without updating
        // WinForms' cached Bounds. Keep the next redraw comparison accurate.
        if (Bounds != target) UpdateBounds();
        displayed = row;
        displayedScale = scale;
        displayedStyle = style;
        if (!Visible) Show();
      }
      keyCpuT = cT; keyGpuT = gT; keyCpuP = cP; keyGpuP = gP; keyRam = ram;
      keyCpuTier = cTier; keyGpuTier = gTier; keyRamTier = rTier;
      keyLoc = loc; keyArea = area; keyTarget = target; keyTextSize = textSize; keyDpiScale = dpiScale;
      hasKey = true;

      SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0,
        SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);
    }

    private bool PresentDirect(Row row, float scale, string style, Point position) {
      var size = FrameSize(scale);
      if (!EnsureSurface(size)) {
        using (var fallback = DrawStyledRow(row, scale, style))
          return Present(fallback, position);
      }
      string key = NormalizeStyle(style);
      byte[] staticPixels = GetStaticLayer(key, size, scale);
      Marshal.Copy(staticPixels, 0, surfaceBits, staticPixels.Length);
      DrawDynamicInto(surfaceBmp, row, scale, key);
      var source = Point.Empty;
      var blend = new BlendFunction { SourceConstantAlpha = 255, AlphaFormat = AC_SRC_ALPHA };
      return UpdateLayeredWindow(Handle, IntPtr.Zero, ref position, ref size, surfaceDc,
        ref source, 0, ref blend, ULW_ALPHA);
    }

    internal static Rectangle GetTarget(Rectangle area, string loc, int textSize, float dpiScale, out float scale) {
      scale = dpiScale * (textSize <= 0 ? 1f : Math.Min(72, Math.Max(24, textSize)) / 40f);
      scale = Math.Min(scale, Math.Min(area.Width / 270f, area.Height / 30f));
      return OverlayPlacement.Resolve(area, FrameSize(scale), Pixels(Edge, dpiScale), loc);
    }

    internal static float GetScale(Rectangle area) {
      try {
        uint x, y;
        IntPtr monitor = MonitorFromPoint(area.Location, 2);
        if (GetDpiForMonitor(monitor, 0, out x, out y) == 0 && x > 0) return x / 96f;
      } catch (DllNotFoundException) {
        // Older Windows versions use a single desktop DPI.
      } catch (EntryPointNotFoundException) { }
      using (var desktop = Graphics.FromHwnd(IntPtr.Zero)) return desktop.DpiX / 96f;
    }

    private static int Pixels(int logical, float scale) {
      return Math.Max(1, (int)Math.Round(logical * scale, MidpointRounding.AwayFromZero));
    }

    private static Size FrameSize(float scale) {
      return new Size(Pixels(270, scale), Pixels(30, scale));
    }

    internal static Bitmap Render(MonitorSample sample, float scale) {
      return RenderStyle(sample, scale, StyleKey);
    }

    private static void DrawDivider(Graphics g, RenderScratch s, float x, bool pill) {
      if (!pill) {
        g.DrawLine(s.DivShadow, x, 10.5f, x, 19.0f);
        g.DrawLine(s.DivLight, x, 10.5f, x, 19.0f);
      } else {
        g.DrawLine(s.DivPill, x, 10.0f, x, 19.5f);
      }
    }

    private static void DrawRowStatic(Bitmap image, RenderScratch s, float scale, bool pill) {
      using (var g = Graphics.FromImage(image)) {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        // Align GDI+ coverage with the Qt reference in device pixels.
        g.TranslateTransform(-0.125f, -0.125f);
        g.ScaleTransform(scale, scale);
        if (pill) {
          g.FillPath(s.PillBg, s.PillPath);
          g.DrawPath(s.PillBorder, s.PillPath);
        }
        DrawText(g, s, s.LabelFont, s.LabelFamily, s.LabelAscent, 8, "CPU", LabelInk, false, pill);
        DrawDivider(g, s, 98f, pill);
        DrawText(g, s, s.LabelFont, s.LabelFamily, s.LabelAscent, 104, "GPU", LabelInk, false, pill);
        DrawDivider(g, s, 196f, pill);
        DrawText(g, s, s.LabelFont, s.LabelFamily, s.LabelAscent, 202, "RAM", LabelInk, false, pill);
      }
    }

    private static void DrawRowDynamic(Bitmap image, RenderScratch s, Row row, float scale, bool pill) {
      using (var g = Graphics.FromImage(image)) {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.TranslateTransform(-0.125f, -0.125f);
        g.ScaleTransform(scale, scale);
        // Power is left-aligned 4px after temperature so the gap stays compact for 1/2/3-digit watts.
        DrawText(g, s, s.ValueFont, s.ValueFamily, s.ValueAscent, 63, row.CpuTemp, row.CpuInk, true, pill);
        DrawText(g, s, s.PowerFont, s.PowerFamily, s.PowerAscent, 67, row.CpuPower, PowerInk, false, pill);
        DrawText(g, s, s.ValueFont, s.ValueFamily, s.ValueAscent, 160, row.GpuTemp, row.GpuInk, true, pill);
        DrawText(g, s, s.PowerFont, s.PowerFamily, s.PowerAscent, 164, row.GpuPower, PowerInk, false, pill);
        DrawText(g, s, s.ValueFont, s.ValueFamily, s.ValueAscent, 261, row.Ram, row.RamInk, true, pill);
      }
    }

    private static void DrawText(Graphics g, RenderScratch s, Font font, FontFamily family, float ascent,
        int x, string text, Color ink, bool right, bool pill) {
      if (text.Length == 0) return;
      s.Path.Reset();
      s.Brush.Color = ink;
      if (right) x -= (int)Math.Round(g.MeasureString(text, font, PointF.Empty, s.Format).Width);
      // All three fonts share a baseline at y=19 in the original 30-pixel row.
      s.Path.AddString(text, family, (int)font.Style, font.Size, new PointF(x, 19 - ascent), s.Format);
      if (!pill) g.DrawPath(s.OutlinePen, s.Path);
      g.FillPath(s.Brush, s.Path);
    }

    private bool Present(Bitmap image, Point position) {
      var size = image.Size;
      var source = Point.Empty;
      var blend = new BlendFunction { SourceConstantAlpha = 255, AlphaFormat = AC_SRC_ALPHA };
      IntPtr dc = CreateCompatibleDC(IntPtr.Zero);
      if (dc == IntPtr.Zero) return false;
      IntPtr bitmap = IntPtr.Zero, previous = IntPtr.Zero;
      try {
        bitmap = image.GetHbitmap(Color.FromArgb(0));
        previous = SelectObject(dc, bitmap);
        if (previous == IntPtr.Zero) return false;
        return UpdateLayeredWindow(Handle, IntPtr.Zero, ref position, ref size, dc,
          ref source, 0, ref blend, ULW_ALPHA);
      } finally {
        if (previous != IntPtr.Zero) SelectObject(dc, previous);
        DeleteDC(dc);
        if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
      }
    }

    private const int WS_EX_TOPMOST = 0x00000008, WS_EX_LAYERED = 0x80000, WS_EX_TRANSPARENT = 0x20, WS_EX_NOACTIVATE = 0x08000000;
    private const uint SWP_NOSIZE = 1, SWP_NOMOVE = 2, SWP_NOACTIVATE = 0x10;
    private const uint ULW_ALPHA = 2;
    private const byte AC_SRC_ALPHA = 1;

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct BlendFunction {
      public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader {
      public uint biSize;
      public int biWidth, biHeight;
      public ushort biPlanes, biBitCount;
      public uint biCompression, biSizeImage;
      public int biXPelsPerMeter, biYPelsPerMeter;
      public uint biClrUsed, biClrImportant;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(Point point, uint flags);
    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y,
      int width, int height, uint flags);
    [DllImport("user32.dll")]
    private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr dest, ref Point position,
      ref Size size, IntPtr dc, ref Point source, uint key, ref BlendFunction blend, uint flags);
    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BitmapInfoHeader pbmi, uint iUsage,
      out IntPtr ppvBits, IntPtr hSection, uint dwOffset);
    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr obj);
  }
}
