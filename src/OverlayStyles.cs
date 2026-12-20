using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;

namespace OmenSuperHub {
  internal sealed partial class MonitorOverlay {
    // The two original values remain valid, including on a first run.
    internal static readonly string[][] StyleGroups = {
      new[] { "clear", "wire", "focus", "dial", "none", "sprint" },
      new[] { "clear-dark", "wire-dark", "focus-dark", "dial-dark" },
      new[] { "orbit", "track", "frost", "pill" }
    };
    internal static readonly string[] Styles = StyleGroups.SelectMany(group => group).ToArray();
    private static readonly string[] MetricLabels = { "CPU", "GPU", "RAM" };

    private struct StaticLayerKey : IEquatable<StaticLayerKey> {
      public readonly string Style;
      public readonly int Width, Height, ScaleBits;
      public StaticLayerKey(string style, int width, int height, int scaleBits) {
        Style = style; Width = width; Height = height; ScaleBits = scaleBits;
      }
      public bool Equals(StaticLayerKey o) =>
        Width == o.Width && Height == o.Height && ScaleBits == o.ScaleBits && Style == o.Style;
      public override bool Equals(object o) => o is StaticLayerKey k && Equals(k);
      public override int GetHashCode() {
        unchecked {
          int h = Style.GetHashCode();
          h = (h * 397) ^ Width;
          h = (h * 397) ^ Height;
          return (h * 397) ^ ScaleBits;
        }
      }
    }

    // Bounded cache of pre-rendered static backdrops (pure byte[], 0 GDI handles).
    private static readonly Dictionary<StaticLayerKey, byte[]> staticCache = new Dictionary<StaticLayerKey, byte[]>(32);

    internal static string NormalizeStyle(string key) {
      switch (key) {
        case "clear": case "wire": case "focus": case "dial": case "none": case "sprint":
        case "clear-dark": case "wire-dark": case "focus-dark": case "dial-dark":
        case "orbit": case "track": case "frost": case "pill":
          return key;
        default:
          return "none";
      }
    }
    internal static string StyleName(string key) {
      if (key != null && key.EndsWith("-dark", StringComparison.Ordinal))
        return StyleName(key.Substring(0, key.Length - 5)) + " · 深字";
      switch (key) {
        case "clear": return "清透单行";
        case "wire": return "线描图标";
        case "focus": return "温度特写";
        case "dial": return "细环刻度";
        case "orbit": return "夜航仪表";
        case "track": return "分段光轨";
        case "frost": return "霜白卡片";
        case "sprint": return "竞速透明";
        case "pill": return "半透明胶囊";
        default: return "经典透明";
      }
    }

    internal static Bitmap RenderStyle(MonitorSample sample, float scale, string key) {
      return DrawStyledRow(new Row(sample), scale, key);
    }

    static byte[] GetStaticLayer(string key, Size size, float scale) {
      int scaleBits = (key == "none" || key == "pill") ? BitConverter.ToInt32(BitConverter.GetBytes(scale), 0) : 0;
      var cacheKey = new StaticLayerKey(key, size.Width, size.Height, scaleBits);
      lock (staticCache) {
        if (staticCache.TryGetValue(cacheKey, out byte[] cached)) return cached;
      }
      byte[] rendered = RenderStaticLayer(key, size, scale);
      lock (staticCache) {
        if (staticCache.Count >= 32) staticCache.Clear();
        staticCache[cacheKey] = rendered;
      }
      return rendered;
    }

    static byte[] RenderStaticLayer(string key, Size size, float scale) {
      using (var bmp = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb)) {
        var s = RentScratch();
        try {
          if (key == "none" || key == "pill") {
            DrawRowStatic(bmp, s, scale, key == "pill");
          } else {
            using (var g = Graphics.FromImage(bmp)) {
              g.SmoothingMode = SmoothingMode.AntiAlias;
              g.PixelOffsetMode = PixelOffsetMode.Half;
              g.ScaleTransform(bmp.Width / 270f, bmp.Height / 30f);
              if (key != "orbit" && key != "track" && key != "frost" && key != "sprint") {
                DrawTransparentStatic(g, s, key);
              } else {
                if (key == "orbit") {
                  PanelFill(g, s, 1, 1, 268, 28, 10, Rgb(0x202F43, 249), Rgb(0x101925, 247), Rgb(0xAFC7E8, 75));
                  s.FlatPen.Color = Rgb(0xBAD1EF, 54);
                  s.FlatPen.Width = .7f;
                  g.DrawLine(s.FlatPen, 98, 8, 98, 22);
                  g.DrawLine(s.FlatPen, 196, 8, 196, 22);
                }
                for (int i = 0; i < 3; i++) MetricStatic(g, s, key, i, MetricLabels[i]);
              }
            }
          }
        } finally {
          ReturnScratch(s);
        }
        int rowBytes = size.Width * 4;
        byte[] pixels = new byte[rowBytes * size.Height];
        var data = bmp.LockBits(new Rectangle(0, 0, size.Width, size.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
        try {
          if (data.Stride == rowBytes) {
            Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
          } else {
            for (int y = 0; y < size.Height; y++)
              Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), pixels, y * rowBytes, rowBytes);
          }
        } finally {
          bmp.UnlockBits(data);
        }
        return pixels;
      }
    }

    static Bitmap DrawStyledRow(Row row, float scale, string key) {
      key = NormalizeStyle(key);
      var size = FrameSize(scale);
      byte[] staticPixels = GetStaticLayer(key, size, scale);
      var image = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
      try {
        int rowBytes = size.Width * 4;
        var data = image.LockBits(new Rectangle(0, 0, size.Width, size.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
        try {
          if (data.Stride == rowBytes) {
            Marshal.Copy(staticPixels, 0, data.Scan0, staticPixels.Length);
          } else {
            for (int y = 0; y < size.Height; y++)
              Marshal.Copy(staticPixels, y * rowBytes, IntPtr.Add(data.Scan0, y * data.Stride), rowBytes);
          }
        } finally {
          image.UnlockBits(data);
        }
        DrawDynamicInto(image, row, scale, key);
        return image;
      } catch {
        image.Dispose();
        throw;
      }
    }

    static void DrawDynamicInto(Bitmap image, Row row, float scale, string key) {
      var s = RentScratch();
      try {
        if (key == "none" || key == "pill") {
          DrawRowDynamic(image, s, row, scale, key == "pill");
          return;
        }
        using (var g = Graphics.FromImage(image)) {
          g.SmoothingMode = SmoothingMode.AntiAlias;
          g.PixelOffsetMode = PixelOffsetMode.Half;
          g.ScaleTransform(image.Width / 270f, image.Height / 30f);
          if (key != "orbit" && key != "track" && key != "frost" && key != "sprint") {
            DrawTransparentDynamic(g, s, row, key);
            return;
          }
          MetricDynamic(g, s, key, 0, row.CpuTemp, row.CpuPower, row.CpuLevel, row.CpuInk);
          MetricDynamic(g, s, key, 1, row.GpuTemp, row.GpuPower, row.GpuLevel, row.GpuInk);
          MetricDynamic(g, s, key, 2, row.Ram, null, row.RamLevel, row.RamInk);
        }
      } finally {
        ReturnScratch(s);
      }
    }

    static Color Rgb(int rgb, int alpha = 255) => Color.FromArgb(alpha, Color.FromArgb(rgb));

    static void PanelFill(Graphics g, RenderScratch s, float x, float y, float w, float h, float r, Color top, Color bottom, Color rim) {
      float d = 2 * r;
      s.Path.Reset();
      s.Path.AddArc(x, y, d, d, 180, 90);
      s.Path.AddArc(x + w - d, y, d, d, 270, 90);
      s.Path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
      s.Path.AddArc(x, y + h - d, d, d, 90, 90);
      s.Path.CloseFigure();
      if (top == bottom) {
        s.Brush.Color = top;
        g.FillPath(s.Brush, s.Path);
      } else {
        using (var fill = new LinearGradientBrush(new RectangleF(x, y - 1, w, h + 2), top, bottom, 90f))
          g.FillPath(fill, s.Path);
      }
      if (rim.A > 0) {
        s.FlatPen.Color = rim;
        s.FlatPen.Width = .7f;
        g.DrawPath(s.FlatPen, s.Path);
      }
    }

    // Position the actual glyph outlines inside fixed columns. Never let a third
    // digit change another metric's origin or extend beyond the frame.
    static void Glyph(Graphics g, RenderScratch s, string text, float x, float width, float baseline,
                      float em, Color ink, bool bold, bool stroke = false, bool italic = false, Color? edge = null, float thickness = 1.85f) {
      int styleIdx = (bold ? 1 : 0) | (italic ? 2 : 0);
      float ascent = em * s.SegoeAscentRatio[styleIdx];
      s.Path.Reset();
      s.Path.AddString(text, s.SegoeFamily, styleIdx, em, new PointF(0, -ascent), s.Format);
      var box = s.Path.GetBounds();
      if (box.Width <= 0) return;
      float k = Math.Min(1, width / box.Width);
      s.Matrix.Reset();
      s.Matrix.Translate(x + (width - box.Width * k) / 2 - box.X * k, baseline);
      s.Matrix.Scale(k, 1);
      s.Path.Transform(s.Matrix);
      if (stroke || edge.HasValue) {
        s.GlyphPen.Color = edge ?? Rgb(0x060A12, 235);
        s.GlyphPen.Width = thickness;
        g.DrawPath(s.GlyphPen, s.Path);
      }
      s.Brush.Color = ink;
      g.FillPath(s.Brush, s.Path);
    }

    static void MetricStatic(Graphics g, RenderScratch s, string key, int index, string label) {
      bool ram = index == 2;
      float x = index * 98, w = ram ? 74 : 98;
      Color accent = Rgb(index == 0 ? 0x63E8CA : index == 1 ? 0x79BDFF : 0xC3A6FF);
      if (key == "orbit") {
        s.RoundCapPen.Color = Rgb(0x415065); s.RoundCapPen.Width = 2.3f;
        g.DrawArc(s.RoundCapPen, new RectangleF(x + 8, 7, 16, 16), 135, 270);
        Glyph(g, s, label, x + 28, ram ? 38 : 27, 12.7f, 9.4f, accent, true);
        return;
      }
      if (key == "track") {
        PanelFill(g, s, x + 1.4f, 2, w - 2.8f, 26, 5, Rgb(0x141A27, 246), Rgb(0x0C111A, 246), Rgb(0x98ABC7, 77));
        s.RoundCapPen.Color = Rgb(0x384250); s.RoundCapPen.Width = 1.9f;
        g.DrawLine(s.RoundCapPen, x + 8, 23, x + w - 8, 23);
        Glyph(g, s, label, x + 7, 23, 17.2f, 10.5f, accent, true);
        return;
      }
      if (key == "frost") {
        Color ink = Rgb(index == 0 ? 0x006D60 : index == 1 ? 0x1553A3 : 0x6434A3);
        Color tint = Rgb(index == 0 ? 0xCCF6EC : index == 1 ? 0xD5E9FF : 0xE9DFFF);
        PanelFill(g, s, x + 1.4f, 2, w - 2.8f, 26, 9, Rgb(0xFFFFFF, 252), Rgb(0xF3F6FB, 246), Rgb(0x263550, 115));
        PanelFill(g, s, x + 5, 6, 27, 18, 6, tint, tint, Color.Transparent);
        Glyph(g, s, label, x + 8, 21, 18.6f, 9.8f, ink, true);
        return;
      }
      // Transparent sprint version: heavy silhouette for changing scenes, no backing panel.
      s.FlatPen.Color = Rgb(0x060A12, 232); s.FlatPen.Width = 4.2f;
      g.DrawLine(s.FlatPen, x + 3, 21, x + 7, 9);
      s.FlatPen.Color = accent; s.FlatPen.Width = 2.5f;
      g.DrawLine(s.FlatPen, x + 3, 21, x + 7, 9);
      Glyph(g, s, label, x + 10, 23, 19.5f, 11.3f, Color.White, true, true, true);
    }

    static void MetricDynamic(Graphics g, RenderScratch s, string key, int index, string value,
                              string watts, int level, Color original) {
      bool ram = index == 2;
      float x = index * 98, w = ram ? 74 : 98;
      Color accent = Rgb(index == 0 ? 0x63E8CA : index == 1 ? 0x79BDFF : 0xC3A6FF);
      bool hot = original == Hot, warm = original == Warm;
      Color signal = level < 0 ? Rgb(0x9DABBC) : hot ? Rgb(0xFF886D) : warm ? Rgb(0xFFD076) : accent;
      if (string.IsNullOrEmpty(watts)) watts = "–";
      if (key == "orbit") {
        if (level > 0) {
          s.RoundCapPen.Color = signal; s.RoundCapPen.Width = 2.3f;
          g.DrawArc(s.RoundCapPen, new RectangleF(x + 8, 7, 16, 16), 135, level * 2.7f);
        }
        if (level >= 0) {
          s.Brush.Color = signal;
          g.FillEllipse(s.Brush, x + 14.5f, 13.5f, 3, 3);
        }
        if (!ram) Glyph(g, s, watts, x + 28, 27, 23, 11.4f, Rgb(0xD7E2F1), false);
        Glyph(g, s, value, x + (ram ? 28 : 58), ram ? 38 : 33, ram ? 24 : 21.2f,
              ram ? 13.5f : 17, hot || warm ? signal : Color.White, true);
        return;
      }
      if (key == "track") {
        if (level > 0) {
          s.RoundCapPen.Color = signal; s.RoundCapPen.Width = 1.9f;
          g.DrawLine(s.RoundCapPen, x + 8, 23, x + 8 + (w - 16) * level / 100, 23);
        }
        Glyph(g, s, value, x + 32, ram ? 35 : 30, 17.2f, 14, hot || warm ? signal : Color.White, true);
        if (!ram) Glyph(g, s, watts, x + 65, 26, 17.2f, 11.4f, Rgb(0xD0D9E6), false);
        return;
      }
      if (key == "frost") {
        Glyph(g, s, value, x + 35, ram ? 33 : 28, 20, 14, hot ? Rgb(0xBD2C16) : warm ? Rgb(0x955100) : Rgb(0x13223A), true);
        if (!ram) Glyph(g, s, watts, x + 67, 24, 19.1f, 11, Rgb(0x445169), false);
        return;
      }
      Glyph(g, s, value, x + 37, ram ? 34 : 28, 20, 15, signal, true, true, true);
      if (!ram) Glyph(g, s, watts, x + 69, 24, 19.5f, 11.3f, Rgb(0xE6EEF9), true, true, true);
    }
  }
}
