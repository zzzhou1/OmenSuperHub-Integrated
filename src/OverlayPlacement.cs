using System;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace OmenSuperHub {
  internal static class OverlayPlacement {
    // Store fractions of the available travel, excluding the row itself.
    private const int Units = 1000000;
    private const string Prefix = "custom:";

    private static bool TryParseDigits(string s, int start, int end, out int value) {
      value = 0;
      if (start >= end) return false;
      int v = 0;
      for (int i = start; i < end; i++) {
        int d = s[i] - '0';
        if ((uint)d > 9u) return false;
        v = v * 10 + d;
        if (v > Units) return false;
      }
      value = v;
      return true;
    }

    private static bool TryDecode(string loc, out int x, out int y) {
      x = y = 0;
      if (loc == null || loc.Length > Prefix.Length + 15 || !loc.StartsWith(Prefix, StringComparison.Ordinal))
        return false;
      int comma = loc.IndexOf(',', Prefix.Length);
      if (comma < 0 || loc.IndexOf(',', comma + 1) >= 0) return false;
      return TryParseDigits(loc, Prefix.Length, comma, out x) &&
             TryParseDigits(loc, comma + 1, loc.Length, out y);
    }

    internal static bool IsCustom(string loc) {
      int x, y;
      return TryDecode(loc, out x, out y);
    }

    private static int Fraction(int offset, int travel) {
      if (travel <= 0) return 0;
      return (int)Math.Round(Math.Min(travel, Math.Max(0, offset)) * (double)Units / travel);
    }

    internal static string Encode(Rectangle working, Rectangle bounds) {
      return string.Format(CultureInfo.InvariantCulture, Prefix + "{0},{1}",
        Fraction(bounds.Left - working.Left, working.Width - bounds.Width),
        Fraction(bounds.Top - working.Top, working.Height - bounds.Height));
    }

    internal static Rectangle Resolve(Rectangle working, Size size, int edge, string loc) {
      int dx = Math.Max(0, working.Width - size.Width);
      int dy = Math.Max(0, working.Height - size.Height);
      int x, y;
      if (TryDecode(loc, out x, out y)) {
        x = (int)Math.Round(dx * (double)x / Units);
        y = (int)Math.Round(dy * (double)y / Units);
      } else {
        bool left = loc == "left" || loc == "bottomLeft";
        bool bottom = loc == "bottomLeft" || loc == "bottomRight";
        int marginX = Math.Min(edge, dx / 2), marginY = Math.Min(edge, dy / 2);
        x = left ? marginX : dx - marginX;
        y = bottom ? dy - marginY : marginY;
      }
      return new Rectangle(working.Left + x, working.Top + y, size.Width, size.Height);
    }

    internal static bool TryMove(MonitorSample sample, string loc, Screen screen, int textSize,
        out string newLoc, out string newScreen) {
      return TryMoveLayout(sample,loc,screen,textSize,null,out newLoc,out newScreen);
    }

    internal static bool TryMoveLayout(MonitorSample sample,string loc,Screen screen,int textSize,OverlayLayout layout,
        out string newLoc,out string newScreen) {
      newLoc = newScreen = null;
      using (var dialog = new MoveDialog(sample ?? new MonitorSample(), textSize)) {
        dialog.CustomLayout = layout;
        dialog.StartAt(loc, screen ?? Screen.PrimaryScreen);
        if (dialog.ShowDialog() != DialogResult.OK) return false;
        newLoc = Encode(dialog.Working, dialog.Target);
        newScreen = dialog.DeviceName;
        return true;
      }
    }

    // Only this temporary form receives input. Never change the live overlay's extended styles.
    private sealed class MoveDialog : Form {
      internal OverlayLayout CustomLayout;
      private readonly MonitorSample sample;
      private readonly int textSize;
      private readonly StudioButton save,cancel;
      private readonly string hint = Strings.Current == AppLanguage.English ? "Drag or use arrow keys" :
        Strings.Current == AppLanguage.TraditionalChinese ? "拖曳或用方向鍵微調" : "拖动或用方向键微调";
      private readonly Timer displayCheck = new Timer { Interval = 500 };
      private readonly Font uiFont;

      private Bitmap row;
      private Rectangle rowClient, hintClient;
      private float dpiScale;
      private PointF? grab;
      internal Rectangle Working, Target;
      internal string DeviceName;

      internal MoveDialog(MonitorSample sample, int textSize) {
        this.sample = sample;
        this.textSize = textSize;
        Text = Strings.FloatingBar;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        BackColor=StudioUi.Card;
        ForeColor=StudioUi.Muted;
        Font=uiFont=new Font("Microsoft YaHei UI",9.5f);
        save=new StudioButton(StudioUi.Dpi(),Strings.FanCurveSave,null,null){Primary=true,BackColor=BackColor,DialogResult=DialogResult.OK};
        cancel=new StudioButton(StudioUi.Dpi(),Strings.Cancel+" (Esc)",null,null){BackColor=BackColor,DialogResult=DialogResult.Cancel};
        Controls.Add(save);
        Controls.Add(cancel);
        AcceptButton = save;
        CancelButton = cancel;
        displayCheck.Tick += (sender, args) => CheckDisplay();
        Shown += (sender, args) => displayCheck.Start();
      }

      internal void StartAt(string loc, Screen screen) {
        Working = screen.WorkingArea;
        DeviceName = screen.DeviceName;
        dpiScale = MonitorOverlay.GetScale(Working);
        float scale;
        Target = OverlayLayout.Target(CustomLayout, Working, loc, textSize, dpiScale, out scale);
        row?.Dispose();
        row = OverlayLayout.RenderPreview(CustomLayout, sample, scale);
        Place();
      }

      private void CheckDisplay() {
        var screen = Array.Find(Screen.AllScreens, s => s.DeviceName == DeviceName) ?? Screen.PrimaryScreen;
        if (screen.DeviceName != DeviceName || screen.WorkingArea != Working ||
            MonitorOverlay.GetScale(screen.WorkingArea) != dpiScale)
          StartAt(Encode(Working, Target), screen);
      }

      private void Place() {
        // The toolbar can flip above the row, so even the bottom edge is reachable.
        int gap = (int)Math.Ceiling(8 * dpiScale);
        int padX = (int)Math.Ceiling(12 * dpiScale);
        int padY = (int)Math.Ceiling(5 * dpiScale);
        var saveSize = TextRenderer.MeasureText(save.Text, save.Font);
        var cancelSize = TextRenderer.MeasureText(cancel.Text, cancel.Font);
        int saveW = saveSize.Width + 2 * padX;
        int cancelW = cancelSize.Width + 2 * padX;
        int buttonHeight = Math.Max(saveSize.Height, cancelSize.Height) + 2 * padY;
        int toolbar = buttonHeight + 2 * gap;
        int buttons = saveW + cancelW + 3 * gap;
        int width = Math.Max(Target.Width, buttons + TextRenderer.MeasureText(hint, uiFont).Width + gap);
        width = Math.Min(width, Working.Width);
        int x = Math.Min(Target.Left, Working.Right - width);
        bool above = Target.Bottom + toolbar > Working.Bottom;
        int y = above ? Math.Max(Working.Top,Target.Top - toolbar) : Target.Top;
        int barTop = above ? 0 : Target.Height;
        rowClient = new Rectangle(Target.Left - x, Target.Top - y, Target.Width, Target.Height);
        Bounds = new Rectangle(x, y, width, Math.Min(Working.Bottom-y,Target.Height + toolbar));
        cancel.SetBounds(width - gap - cancelW, barTop + gap, cancelW, buttonHeight);
        save.SetBounds(cancel.Left - gap - saveW, barTop + gap, saveW, buttonHeight);
        hintClient = new Rectangle(gap, barTop, Math.Max(0, save.Left - 2 * gap), toolbar);
        Invalidate();
      }

      protected override void OnPaint(PaintEventArgs e) {
        base.OnPaint(e);
        if (row == null) return;
        using (var border = new Pen(StudioUi.Border))
        using (var accent = new Pen(StudioUi.Mint)) {
          e.Graphics.DrawRectangle(border, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
          e.Graphics.DrawImageUnscaled(row, rowClient.Location);
          e.Graphics.DrawRectangle(accent, rowClient.X, rowClient.Y, rowClient.Width - 1, rowClient.Height - 1);
        }
        TextRenderer.DrawText(e.Graphics, hint, uiFont, hintClient, ForeColor,
          TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
      }

      protected override void OnMouseDown(MouseEventArgs e) {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || !rowClient.Contains(e.Location)) return;
        grab = new PointF((e.X - rowClient.Left) / (float)row.Width, (e.Y - rowClient.Top) / (float)row.Height);
        Capture = true;
      }

      protected override void OnMouseMove(MouseEventArgs e) {
        base.OnMouseMove(e);
        Cursor = grab.HasValue || rowClient.Contains(e.Location) ? Cursors.SizeAll : Cursors.Default;
        if (!grab.HasValue || !Capture || e.Button != MouseButtons.Left) return;
        var point = PointToScreen(e.Location);
        var screen = Screen.FromPoint(point);
        if (screen.DeviceName != DeviceName) StartAt(null, screen);
        int x = point.X - (int)Math.Round(grab.Value.X * row.Width);
        int y = point.Y - (int)Math.Round(grab.Value.Y * row.Height);
        MoveRow(x, y);
      }

      protected override bool ProcessCmdKey(ref Message msg, Keys keyData) {
        if (grab.HasValue || (keyData & (Keys.Alt | Keys.Control)) != 0)
          return base.ProcessCmdKey(ref msg, keyData);
        int step = (keyData & Keys.Shift) != 0 ? 10 : 1;
        switch (keyData & Keys.KeyCode) {
          case Keys.Left: MoveRow(Target.Left - step, Target.Top); break;
          case Keys.Right: MoveRow(Target.Left + step, Target.Top); break;
          case Keys.Up: MoveRow(Target.Left, Target.Top - step); break;
          case Keys.Down: MoveRow(Target.Left, Target.Top + step); break;
          default: return base.ProcessCmdKey(ref msg, keyData);
        }
        return true;
      }

      private void MoveRow(int x, int y) {
        Target.Location = new Point(Math.Max(Working.Left, Math.Min(x, Working.Right - row.Width)),
          Math.Max(Working.Top, Math.Min(y, Working.Bottom - row.Height)));
        Place();
      }

      protected override void OnMouseCaptureChanged(EventArgs e) {
        if (!Capture) grab = null;
        base.OnMouseCaptureChanged(e);
      }

      protected override void OnMouseUp(MouseEventArgs e) {
        grab = null;
        Capture = false;
        base.OnMouseUp(e);
      }

      protected override void Dispose(bool disposing) {
        if (disposing) {
          displayCheck.Dispose();
          row?.Dispose();
        }
        base.Dispose(disposing);
        if (disposing) {
          uiFont.Dispose();
        }
      }
    }
  }
}
