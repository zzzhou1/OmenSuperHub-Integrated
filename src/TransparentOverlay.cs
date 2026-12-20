using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace OmenSuperHub {
  internal sealed partial class MonitorOverlay {
    // No plate or filled background. The contrasting keyline follows the ink only.
    static void TransparentPalette(ref string key, out bool dark, out Color edge, out Color main, out Color secondary, out Color quiet) {
      dark = key.EndsWith("-dark", StringComparison.Ordinal);
      if (dark) key = key.Substring(0, key.Length - 5);
      edge = dark ? Rgb(0xFFFFFF, 213) : Rgb(0x030812, 226);
      main = dark ? Rgb(0x0F1B30) : Color.White;
      secondary = dark ? Rgb(0x293B50) : Rgb(0xE0E9F5);
      quiet = dark ? Rgb(0x576778) : Rgb(0xC1CDDC);
    }

    static Color TransparentAccent(bool dark, int i) =>
      dark ? Rgb(i == 0 ? 0x00685D : i == 1 ? 0x164E9E : 0x6932A0)
           : Rgb(i == 0 ? 0x83F7D7 : i == 1 ? 0x94D8FF : 0xD5BDFF);

    static void DrawTransparentStatic(Graphics g, RenderScratch s, string key) {
      TransparentPalette(ref key, out bool dark, out Color edge, out Color main, out Color secondary, out Color quiet);
      for (int i = 0; i < 3; i++) {
        float x = i * 98;
        bool ram = i == 2;
        string label = MetricLabels[i];
        Color accent = TransparentAccent(dark, i);
        switch (key) {
          case "clear":
            Glyph(g, s, label, x + 5, 24, 19.1f, 11, accent, true, edge: edge, thickness: 1.35f);
            if (!ram) {
              s.Brush.Color = quiet;
              g.FillEllipse(s.Brush, x + 95.5f, 14, 2.7f, 2.7f);
              s.FlatPen.Color = edge; s.FlatPen.Width = .8f;
              g.DrawEllipse(s.FlatPen, x + 95.5f, 14, 2.7f, 2.7f);
            }
            break;
          case "wire":
            DrawDevice(g, s, x + (ram ? 6 : 8), i, accent, edge);
            break;
          case "focus":
            Glyph(g, s, label, x + 6, ram ? 23 : 29, ram ? 19 : 13, 10.5f, secondary, true, edge: edge, thickness: 1.45f);
            if (!ram) {
              s.FlatPen.Color = edge; s.FlatPen.Width = 2.2f;
              g.DrawLine(s.FlatPen, x + 94, 8, x + 94, 22);
              s.FlatPen.Color = quiet; s.FlatPen.Width = 1.1f;
              g.DrawLine(s.FlatPen, x + 94, 8, x + 94, 22);
            }
            break;
          case "dial":
            var circle = new RectangleF(x + 3, 3.5f, 23, 23);
            s.RoundAllPen.Color = edge; s.RoundAllPen.Width = 3.15f;
            g.DrawArc(s.RoundAllPen, circle, 135, 270);
            s.RoundAllPen.Color = Color.FromArgb(105, quiet); s.RoundAllPen.Width = 1.65f;
            g.DrawArc(s.RoundAllPen, circle, 135, 270);
            Glyph(g, s, label, x + 6, 17, 18.3f, 8.6f, main, true, edge: edge, thickness: 1.2f);
            break;
        }
      }
    }

    static void DrawTransparentDynamic(Graphics g, RenderScratch s, Row row, string key) {
      TransparentPalette(ref key, out bool dark, out Color edge, out Color main, out Color secondary, out Color quiet);
      DrawTransparentGroupDynamic(g, s, key, dark, edge, main, secondary, quiet, 0, row.CpuTemp, row.CpuPower, row.CpuLevel, row.CpuInk);
      DrawTransparentGroupDynamic(g, s, key, dark, edge, main, secondary, quiet, 1, row.GpuTemp, row.GpuPower, row.GpuLevel, row.GpuInk);
      DrawTransparentGroupDynamic(g, s, key, dark, edge, main, secondary, quiet, 2, row.Ram, null, row.RamLevel, row.RamInk);
    }

    static void DrawTransparentGroupDynamic(Graphics g, RenderScratch s, string key, bool dark,
        Color edge, Color main, Color secondary, Color quiet,
        int i, string value, string watts, int level, Color heat) {
      float x = i * 98;
      bool ram = i == 2;
      Color accent = TransparentAccent(dark, i);
      bool warning = heat == Warm || heat == Hot;
      Color reading = level < 0 ? quiet :
        heat == Hot ? (dark ? Rgb(0xB21C13) : Rgb(0xFF9176)) :
        heat == Warm ? (dark ? Rgb(0x934500) : Rgb(0xFFD072)) : main;
      if (string.IsNullOrEmpty(watts)) watts = "–";

      switch (key) {
        case "clear":
          Glyph(g, s, value, x + 32, ram ? 37 : 30, 20.1f, 15, reading, true, edge: edge, thickness: 1.55f);
          if (!ram) Glyph(g, s, watts, x + 65, 25, 19.1f, 11.6f, secondary, false, edge: edge, thickness: 1.4f);
          break;
        case "wire":
          Glyph(g, s, value, x + 31, ram ? 37 : 32, 20.5f, 16, reading, true, edge: edge, thickness: 1.65f);
          if (!ram) Glyph(g, s, watts, x + 66, 26, 19.4f, 12, secondary, false, edge: edge, thickness: 1.5f);
          break;
        case "focus":
          if (!ram) Glyph(g, s, watts, x + 6, 29, 24.8f, 11, secondary, true, edge: edge, thickness: 1.45f);
          Glyph(g, s, value, x + (ram ? 32 : 38), ram ? 38 : 48, ram ? 21.6f : 22.6f,
                ram ? 18 : 21.8f, warning || level < 0 ? reading : accent, true, edge: edge, thickness: 1.85f);
          break;
        case "dial":
          if (level > 0) {
            s.RoundAllPen.Color = warning ? reading : accent; s.RoundAllPen.Width = 1.9f;
            g.DrawArc(s.RoundAllPen, new RectangleF(x + 3, 3.5f, 23, 23), 135, 2.7f * level);
          }
          Glyph(g, s, value, x + 30, ram ? 39 : 32, 20.4f, 15.6f, reading, true, edge: edge, thickness: 1.65f);
          if (!ram) Glyph(g, s, watts, x + 65, 26, 19.4f, 11.6f, secondary, false, edge: edge, thickness: 1.45f);
          break;
      }
    }

    static void AddSeg(GraphicsPath path, float x, float x1, float y1, float x2, float y2) {
      path.StartFigure();
      path.AddLine(x + x1, y1, x + x2, y2);
    }

    static void DrawDevice(Graphics g, RenderScratch s, float x, int index, Color color, Color edge) {
      var path = s.Path;
      path.Reset();
      if (index == 0) {
        path.AddRectangle(new RectangleF(x + 3, 9, 12, 12));
        path.AddRectangle(new RectangleF(x + 6.5f, 12.5f, 5, 5));
        for (int p = 5; p <= 13; p += 4) {
          AddSeg(path, x, p, 6.8f, p, 9); AddSeg(path, x, p, 21, p, 23.2f);
          AddSeg(path, x, .8f, p + 6, 3, p + 6); AddSeg(path, x, 15, p + 6, 17.2f, p + 6);
        }
      } else if (index == 1) {
        path.AddRectangle(new RectangleF(x, 9.5f, 19, 11));
        path.AddEllipse(x + 2.4f, 12.4f, 5.2f, 5.2f);
        path.AddEllipse(x + 11.4f, 12.4f, 5.2f, 5.2f);
        AddSeg(path, x, 0, 7, 0, 22); AddSeg(path, x, 4, 23, 13, 23);
      } else {
        path.AddRectangle(new RectangleF(x, 10, 20, 10));
        for (int p = 4; p <= 16; p += 4) AddSeg(path, x, p, 13, p, 17);
        AddSeg(path, x, 2, 22.6f, 7, 22.6f); AddSeg(path, x, 11, 22.6f, 18, 22.6f);
      }
      s.RoundAllPen.Color = edge; s.RoundAllPen.Width = 2.8f;
      g.DrawPath(s.RoundAllPen, path);
      s.RoundAllPen.Color = color; s.RoundAllPen.Width = 1.4f;
      g.DrawPath(s.RoundAllPen, path);
    }
  }
}
