using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using static OmenSuperHub.StudioUi;

namespace OmenSuperHub {
  // Per-pixel alpha anti-aliased layered floating popup (UpdateLayeredWindow) with soft drop shadow and zero focus steal.
  // Used by both StudioToast and StudioSlider drag value bubbles.
  internal sealed class LayeredPillWindow : Form {
    const int WsExLayered = 0x00080000;
    const int WsExTransparent = 0x00000020;
    const int WsExNoActivate = 0x08000000;
    const int WsExToolWindow = 0x00000080;
    const uint UlwAlpha = 2;
    const byte AcSrcAlpha = 1;

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    struct BlendFunction {
      public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat;
    }

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr dest, ref Point position,
      ref Size size, IntPtr dc, ref Point source, uint key, ref BlendFunction blend, uint flags);
    [DllImport("gdi32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern bool DeleteObject(IntPtr obj);

    Bitmap currentImage;
    Point currentPos;

    internal LayeredPillWindow() {
      FormBorderStyle = FormBorderStyle.None;
      StartPosition = FormStartPosition.Manual;
      ShowInTaskbar = false;
      TopMost = false;
      SetStyle(ControlStyles.Selectable, false);
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams {
      get {
        var cp = base.CreateParams;
        cp.ExStyle |= WsExLayered | WsExTransparent | WsExNoActivate | WsExToolWindow;
        return cp;
      }
    }

    internal static void DrawSoftShadow(Graphics g, float x, float y, float w, float h, float r, float spread, bool light) {
      int layers = 5;
      float maxA = light ? 20f : 44f;
      for (int i = layers; i >= 1; i--) {
        float frac = (float)i / layers;
        float pad = spread * frac;
        float yOff = 1.5f + 2.5f * frac;
        int a = Math.Max(1, (int)Math.Round(maxA * (1f - frac * 0.72f) / layers));
        using (var path = Round(x - pad * 0.65f, y - pad * 0.35f + yOff, w + pad * 1.3f, h + pad * 0.85f, r + pad * 0.5f))
        using (var br = new SolidBrush(Color.FromArgb(a, 0, 0, 0)))
          g.FillPath(br, path);
      }
    }

    internal void Present(Form owner, Bitmap image, Point screenPos, byte alpha = 255) {
      if (IsDisposed || Disposing || image == null) return;
      if (!ReferenceEquals(currentImage, image)) {
        currentImage?.Dispose();
        currentImage = image;
      }
      currentPos = screenPos;
      bool wantTopMost = owner != null && !owner.IsDisposed && owner.TopMost;
      if (TopMost != wantTopMost) TopMost = wantTopMost;
      if (!Visible) {
        if (owner != null && !owner.IsDisposed && owner.IsHandleCreated) {
          try { Show(owner); } catch { Show(); }
        } else {
          Show();
        }
      } else if (owner != null && !owner.IsDisposed && owner.IsHandleCreated && Owner != owner) {
        try { Owner = owner; } catch { }
      }
      PushLayered(currentImage, currentPos, alpha);
    }

    internal void RepositionAndFade(Point screenPos, byte alpha) {
      if (IsDisposed || Disposing || !IsHandleCreated || !Visible || currentImage == null) return;
      currentPos = screenPos;
      PushLayered(currentImage, currentPos, alpha);
    }

    internal void HidePopup() {
      if (!IsDisposed && Visible) Hide();
    }

    void PushLayered(Bitmap image, Point pos, byte alpha) {
      var size = image.Size;
      var src = Point.Empty;
      var blend = new BlendFunction { SourceConstantAlpha = alpha, AlphaFormat = AcSrcAlpha };
      IntPtr dc = CreateCompatibleDC(IntPtr.Zero);
      if (dc == IntPtr.Zero) return;
      IntPtr hbmp = IntPtr.Zero, old = IntPtr.Zero;
      try {
        hbmp = image.GetHbitmap(Color.FromArgb(0));
        old = SelectObject(dc, hbmp);
        if (old == IntPtr.Zero) return;
        UpdateLayeredWindow(Handle, IntPtr.Zero, ref pos, ref size, dc, ref src, 0, ref blend, UlwAlpha);
      } finally {
        if (old != IntPtr.Zero) SelectObject(dc, old);
        DeleteDC(dc);
        if (hbmp != IntPtr.Zero) DeleteObject(hbmp);
      }
    }

    protected override void Dispose(bool disposing) {
      if (disposing) {
        currentImage?.Dispose();
        currentImage = null;
      }
      base.Dispose(disposing);
    }
  }

  // Theme-aware Fluent 2 OwnerDraw ToolTip (follows Dark/Light theme with crisp Microsoft YaHei UI text).
  internal sealed class StudioToolTip : ToolTip {
    readonly float dpi;
    Font tipFont;

    internal StudioToolTip(int initialDelay = 320, int reshowDelay = 120) {
      dpi = Dpi();
      OwnerDraw = true;
      InitialDelay = initialDelay;
      ReshowDelay = reshowDelay;
      AutoPopDelay = 9000;
      ShowAlways = false;
      tipFont = new Font("Microsoft YaHei UI", (float)Math.Round(12f * dpi), FontStyle.Regular, GraphicsUnit.Pixel);
      Popup += OnPopup;
      Draw += OnDraw;
    }

    int Px(float v) => (int)Math.Round(v * dpi);

    void OnPopup(object sender, PopupEventArgs e) {
      string text = GetToolTip(e.AssociatedControl);
      if (string.IsNullOrEmpty(text)) {
        e.ToolTipSize = new Size(1, 1);
        return;
      }
      int maxW = Math.Max(180, Px(330));
      var flags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl;
      var measured = TextRenderer.MeasureText(text, tipFont, new Size(maxW, int.MaxValue), flags);
      int padX = Px(10), padY = Px(7);
      e.ToolTipSize = new Size(
        Math.Max(Px(44), Math.Min(maxW, measured.Width) + padX * 2 + 2),
        Math.Max(Px(26), measured.Height + padY * 2 + 2));
    }

    void OnDraw(object sender, DrawToolTipEventArgs e) {
      var g = e.Graphics;
      Color bg = IsLight ? Hex(0xFFFFFF) : Hex(0x2C2C2C);
      Color border = IsLight ? Hex(0xD8D8D8) : Hex(0x464646);
      using (var br = new SolidBrush(bg)) g.FillRectangle(br, e.Bounds);
      using (var pen = new Pen(border, 1f))
        g.DrawRectangle(pen, e.Bounds.X, e.Bounds.Y, e.Bounds.Width - 1, e.Bounds.Height - 1);
      int padX = Px(10), padY = Px(7);
      var textRect = new Rectangle(
        e.Bounds.X + padX, e.Bounds.Y + padY,
        Math.Max(10, e.Bounds.Width - padX * 2),
        Math.Max(10, e.Bounds.Height - padY * 2));
      TextRenderer.DrawText(g, e.ToolTipText, tipFont, textRect, Ink,
        TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl);
    }

    protected override void Dispose(bool disposing) {
      if (disposing) {
        Popup -= OnPopup;
        Draw -= OnDraw;
        tipFont?.Dispose();
        tipFont = null;
      }
      base.Dispose(disposing);
    }
  }

  // Borderless Win11 Fluent 2 TextBox wrapper: rounded ControlFill container + 2px Mint bottom focus bar.
  internal sealed class StudioTextBox : Control {
    readonly float dpi;
    readonly TextBox inner;
    Font boxFont;
    bool hover;

    internal TextBox InnerBox => inner;
    public override string Text { get => inner.Text; set => inner.Text = value ?? ""; }
    internal int MaxLength { get => inner.MaxLength; set => inner.MaxLength = value; }
    internal bool ReadOnly { get => inner.ReadOnly; set => inner.ReadOnly = value; }

    internal StudioTextBox(float scale, string initial = "") {
      dpi = scale;
      DoubleBuffered = true;
      BackColor = Page;
      TabStop = false;
      boxFont = new Font("Microsoft YaHei UI", (float)Math.Round(13.5f * dpi), FontStyle.Regular, GraphicsUnit.Pixel);
      inner = new TextBox {
        BorderStyle = BorderStyle.None,
        Font = boxFont,
        Text = initial ?? "",
        BackColor = IsLight ? Hex(0xFFFFFF) : Hex(0x2D2D2D),
        ForeColor = Ink
      };
      inner.GotFocus += (s, e) => { SyncInnerColor(); Invalidate(); };
      inner.LostFocus += (s, e) => { SyncInnerColor(); Invalidate(); };
      inner.MouseEnter += (s, e) => { hover = true; Invalidate(); };
      inner.MouseLeave += (s, e) => { hover = false; Invalidate(); };
      inner.TextChanged += (s, e) => OnTextChanged(e);
      Controls.Add(inner);
      LayoutInner();
    }

    internal void SelectAllAndFocus() {
      inner.Focus();
      inner.SelectAll();
    }

    internal void RefreshTheme() {
      SyncInnerColor();
      Invalidate();
    }

    void SyncInnerColor() {
      if (inner == null || inner.IsDisposed) return;
      inner.BackColor = inner.Focused
        ? (IsLight ? Hex(0xFFFFFF) : Hex(0x1F1F1F))
        : (IsLight ? Hex(0xFFFFFF) : Hex(0x2D2D2D));
      inner.ForeColor = Ink;
    }

    void LayoutInner() {
      if (inner == null) return;
      int padX = (int)Math.Round(11 * dpi);
      int ih = inner.PreferredHeight;
      int top = Math.Max(4, (Height - ih) / 2);
      inner.SetBounds(padX, top, Math.Max(20, Width - padX * 2), ih);
    }

    protected override void OnResize(EventArgs e) {
      base.OnResize(e);
      LayoutInner();
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); inner.Focus(); }

    protected override void OnPaint(PaintEventArgs e) {
      var g = e.Graphics;
      using (var bg = new SolidBrush(BackColor)) g.FillRectangle(bg, ClientRectangle);
      Begin(g, dpi);
      float w = Width / dpi, h = Height / dpi;
      bool focused = inner.Focused;
      Color fill = focused
        ? (IsLight ? Hex(0xFFFFFF) : Hex(0x1F1F1F))
        : (hover ? (IsLight ? Hex(0xFAFAFA) : Hex(0x323232)) : (IsLight ? Hex(0xFFFFFF) : Hex(0x2D2D2D)));
      Box(g, 1, 1, w - 2, h - 2, ControlRadius, fill, ControlStroke);
      if (focused) {
        using (var clip = Round(1, 1, w - 2, h - 2, ControlRadius)) {
          var st = g.Save();
          g.SetClip(clip);
          using (var br = new SolidBrush(Mint)) g.FillRectangle(br, 1, h - 3f, w - 2, 2.2f);
          g.Restore(st);
        }
      } else {
        ControlEdge(g, 1, 1, w - 2, h - 2, ControlRadius);
      }
    }

    protected override void Dispose(bool disposing) {
      if (disposing) {
        boxFont?.Dispose();
        boxFont = null;
      }
      base.Dispose(disposing);
    }
  }

  // Theme-aware Win11 Fluent 2 modal dialog replacing classic light MessageBox.Show.
  internal static class StudioDialog {
    internal static DialogResult Show(
        IWin32Window owner,
        string message,
        string title,
        MessageBoxButtons buttons = MessageBoxButtons.OK,
        MessageBoxIcon icon = MessageBoxIcon.None,
        MessageBoxDefaultButton defaultButton = MessageBoxDefaultButton.Button1) {
      float dpi = Dpi();
      int Px(float v) => (int)Math.Round(v * dpi);

      string bodyText = (message ?? "").Replace("\r\n", "\n").Trim();
      string capTitle = string.IsNullOrWhiteSpace(title) ? "OSH" : title;
      bool hasIcon = icon != MessageBoxIcon.None;

      int logicalW = 432;
      int textLeft = hasIcon ? 68 : 24;
      int textW = logicalW - textLeft - 24;

      int bodyLogicalH;
      using (var mf = new Font("Microsoft YaHei UI", (float)Math.Round(FontBody * dpi), FontStyle.Regular, GraphicsUnit.Pixel)) {
        var sz = TextRenderer.MeasureText(bodyText, mf, new Size(Px(textW), int.MaxValue),
          TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl);
        bodyLogicalH = Math.Max(44, (int)Math.Ceiling(sz.Height / dpi) + 6);
      }

      var work = ResolveWorkingArea(owner);
      int maxBodyH = Math.Max(140, (int)Math.Floor(work.Height / dpi) - 180);
      bool needsScroll = bodyLogicalH > maxBodyH;
      int shownBodyH = Math.Min(bodyLogicalH, maxBodyH);
      int footerH = 60;
      int topPad = 22, botPad = 20;
      int contentH = topPad + shownBodyH + botPad;
      int logicalH = contentH + footerH;

      using (var dlg = new Form {
        Text = capTitle,
        FormBorderStyle = FormBorderStyle.FixedDialog,
        MaximizeBox = false,
        MinimizeBox = false,
        ShowInTaskbar = false,
        AutoScaleMode = AutoScaleMode.None,
        StartPosition = owner != null ? FormStartPosition.CenterParent : FormStartPosition.CenterScreen,
        BackColor = Page,
        ForeColor = Ink,
        ClientSize = new Size(Px(logicalW), Px(logicalH))
      }) {
        CaptionTheme(dlg);
        try { dlg.Icon = Properties.Resources.fan; } catch { }

        string glyph = "info";
        Color accent = Mint;
        if (icon == MessageBoxIcon.Warning || icon == MessageBoxIcon.Exclamation) {
          glyph = "warn";
          accent = Warn;
        } else if (icon == MessageBoxIcon.Error || icon == MessageBoxIcon.Hand || icon == MessageBoxIcon.Stop) {
          glyph = "error";
          accent = Danger;
        } else if (icon == MessageBoxIcon.Question) {
          glyph = "question";
          accent = Mint;
        }

        if (needsScroll) {
          var scrollPanel = new Panel {
            AutoScroll = true,
            BackColor = Page,
            Bounds = new Rectangle(Px(textLeft), Px(topPad), Px(textW + 12), Px(shownBodyH))
          };
          scrollPanel.HandleCreated += (s, e) => ApplyScrollTheme(scrollPanel);
          var lbl = new Label {
            Text = bodyText,
            ForeColor = Ink,
            BackColor = Page,
            AutoSize = false,
            Font = new Font("Microsoft YaHei UI", (float)Math.Round(FontBody * dpi), FontStyle.Regular, GraphicsUnit.Pixel),
            Bounds = new Rectangle(0, 0, Px(textW - 14), Px(bodyLogicalH))
          };
          scrollPanel.Controls.Add(lbl);
          dlg.Controls.Add(scrollPanel);
          dlg.Disposed += (s, e) => lbl.Font?.Dispose();
        }

        dlg.Paint += (s, e) => {
          var g = e.Graphics;
          Begin(g, dpi);
          // Footer surface bar
          using (var fb = new SolidBrush(SurfaceAlt)) g.FillRectangle(fb, 0, contentH, logicalW, footerH);
          using (var pen = new Pen(Divider, Hair(g))) g.DrawLine(pen, 0, contentH, logicalW, contentH);

          if (hasIcon) {
            Box(g, 22, topPad, 34, 34, 17, Color.FromArgb(IsLight ? 24 : 36, accent));
            Icon(g, glyph, accent, 31, topPad + 9, 16);
          }

          if (!needsScroll) {
            var st = g.Save();
            g.ResetTransform();
            using (var bf = new Font("Microsoft YaHei UI", (float)Math.Round(FontBody * dpi), FontStyle.Regular, GraphicsUnit.Pixel)) {
              var rect = new Rectangle(Px(textLeft), Px(topPad), Px(textW), Px(shownBodyH + 4));
              TextRenderer.DrawText(g, bodyText, bf, rect, Ink,
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl);
            }
            g.Restore(st);
          }
        };

        int btnY = contentH + (footerH - BtnHeight) / 2;
        bool preferSecond = defaultButton == MessageBoxDefaultButton.Button2;

        StudioButton MakeBtn(string text, DialogResult res, int x, int w, bool primary) {
          var b = new StudioButton(dpi, text, null, () => { dlg.DialogResult = res; dlg.Close(); }) {
            Primary = primary,
            BackColor = SurfaceAlt,
            DialogResult = res
          };
          b.SetBounds(Px(x), Px(btnY), Px(w), Px(BtnHeight));
          dlg.Controls.Add(b);
          return b;
        }

        if (buttons == MessageBoxButtons.YesNo) {
          var yesBtn = MakeBtn("确定", DialogResult.Yes, logicalW - 24 - 88 - 8 - 88, 88, !preferSecond);
          var noBtn = MakeBtn("取消", DialogResult.No, logicalW - 24 - 88, 88, preferSecond);
          dlg.AcceptButton = preferSecond ? noBtn : yesBtn;
          dlg.CancelButton = noBtn;
          dlg.Shown += (s, e) => (preferSecond ? noBtn : yesBtn).Focus();
        } else if (buttons == MessageBoxButtons.OKCancel) {
          var okBtn = MakeBtn("确定", DialogResult.OK, logicalW - 24 - 88 - 8 - 88, 88, !preferSecond);
          var cancelBtn = MakeBtn("取消", DialogResult.Cancel, logicalW - 24 - 88, 88, preferSecond);
          dlg.AcceptButton = preferSecond ? cancelBtn : okBtn;
          dlg.CancelButton = cancelBtn;
          dlg.Shown += (s, e) => (preferSecond ? cancelBtn : okBtn).Focus();
        } else {
          var okBtn = MakeBtn("知道了", DialogResult.OK, logicalW - 24 - 96, 96, true);
          dlg.AcceptButton = okBtn;
          dlg.CancelButton = okBtn;
          dlg.Shown += (s, e) => okBtn.Focus();
        }

        var result = owner != null ? dlg.ShowDialog(owner) : dlg.ShowDialog();
        if (result == DialogResult.Cancel && buttons == MessageBoxButtons.YesNo) return DialogResult.No;
        return result;
      }
    }
  }
}
