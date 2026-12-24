using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace OmenSuperHub {
  internal sealed class MonitorHistoryForm : Form {
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly string[] Fields = {
      "cpu_temp", "gpu_temp", "cpu_power", "gpu_power", "fan_rpm",
      "cpu_clock", "gpu_clock", "raw_cpu_temp", "raw_gpu_temp"
    };
    private static readonly string[] Modes = { "温度", "功耗", "风扇", "频率", "原始温度" };
    private static readonly string[] Units = { "°C", "W", "RPM", "MHz", "°C" };
    private static readonly int[] FirstField = { 0, 2, 4, 5, 7 };
    private static readonly string[] Periods = { "近 15 分钟", "近 1 小时", "近 6 小时", "近 24 小时", "近 7 天" };
    private static readonly int[] Seconds = { 900, 3600, 21600, 86400, 0 };
    private static readonly string[] Devices = { "CPU", "GPU" };
    // This form is also built standalone by the history reader tests (pure neutral Fluent 2 Dark/Light).
    private static bool lightMode;
    private static Color Page { get { return lightMode ? Color.FromArgb(243, 243, 243) : Color.FromArgb(32, 32, 32); } }
    private static Color Card { get { return lightMode ? Color.FromArgb(255, 255, 255) : Color.FromArgb(44, 44, 44); } }
    private static Color ControlFill { get { return lightMode ? Color.FromArgb(251, 251, 251) : Color.FromArgb(55, 55, 55); } }
    private static Color CardStroke { get { return lightMode ? Color.FromArgb(15, 0, 0, 0) : Color.FromArgb(52, 0, 0, 0); } }
    private static Color Edge { get { return lightMode ? Color.FromArgb(16, 0, 0, 0) : Color.FromArgb(18, 255, 255, 255); } }
    private static Color EdgeBevel { get { return lightMode ? Color.FromArgb(42, 0, 0, 0) : Color.FromArgb(30, 255, 255, 255); } }
    private static Color Divider { get { return lightMode ? Color.FromArgb(15, 0, 0, 0) : Color.FromArgb(21, 255, 255, 255); } }
    private static Color Grid { get { return lightMode ? Color.FromArgb(14, 0, 0, 0) : Color.FromArgb(16, 255, 255, 255); } }
    private static Color GridOpaque { get { return lightMode ? Color.FromArgb(232, 232, 232) : Color.FromArgb(58, 58, 58); } }
    private static Color Ink { get { return lightMode ? Color.FromArgb(26, 26, 26) : Color.FromArgb(255, 255, 255); } }
    private static Color Muted { get { return lightMode ? Color.FromArgb(96, 96, 96) : Color.FromArgb(200, 200, 200); } }
    private static Color Soft { get { return lightMode ? Color.FromArgb(138, 138, 138) : Color.FromArgb(154, 154, 154); } }
    private static Color Header { get { return Card; } }
    private static Color HoverSurface { get { return lightMode ? Color.FromArgb(245, 245, 245) : Color.FromArgb(62, 62, 62); } }
    private static Color AltRow { get { return Card; } }
    private static Color Selected { get { return lightMode ? Color.FromArgb(231, 241, 250) : Color.FromArgb(39, 52, 62); } }
    private static Color TipBg { get { return lightMode ? Color.FromArgb(255, 255, 255) : Color.FromArgb(50, 50, 50); } }
    private static Color TipBorder { get { return lightMode ? Color.FromArgb(214, 214, 214) : Color.FromArgb(74, 74, 74); } }
    private static readonly Color[] DarkSeries = { Color.FromArgb(96, 205, 255), Color.FromArgb(180, 160, 255) };
    private static readonly Color[] LightSeries = { Color.FromArgb(0, 95, 184), Color.FromArgb(107, 92, 231) };
    private static Color[] Series { get { return lightMode ? LightSeries : DarkSeries; } }
    private static readonly string NumFace = HasFont("Segoe UI Semibold") ? "Segoe UI Semibold" : "Segoe UI";
    private static bool HasFont(string name) {
      foreach (FontFamily f in FontFamily.Families) if (f.Name == name) return true;
      return false;
    }

    private readonly string directory;
    private readonly Dictionary<string, string> names;
    private readonly ToolTip tip = new ToolTip();
    private readonly ComboBox mode = new DarkPicker();
    private readonly ComboBox period = new DarkPicker();
    private readonly Label titleLabel = new Label();
    private readonly Label subtitleLabel = new Label();
    private readonly Label compTitle = new Label();
    private readonly Label caption = new Label();
    private readonly Label status = new Label();
    private readonly Button refreshBtn = new RefreshButton();
    private readonly DataGridView table = new DataGridView();
    private readonly Panel comparison = new Panel();
    private readonly Trend trend;
    private readonly float scale;
    private readonly Font heading;
    private readonly Font bold;
    private readonly Font regular;
    private readonly Font reading;
    private readonly Font unitFont;
    private readonly Font axisFont;
    private readonly Font headerFont;
    private readonly Font numCellFont;
    private readonly Font numCellBold;
    private History history;
    private CancellationTokenSource pending;

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(Point point, uint flags);
    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);
    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr hWnd, string pszSubAppName, string pszSubIdList);
    private static void ApplyScrollChrome(Control c) {
      if (c == null || c.IsDisposed || !c.IsHandleCreated) return;
      try {
        string theme = SystemInformation.HighContrast ? null : (lightMode ? "Explorer" : "DarkMode_Explorer");
        SetWindowTheme(c.Handle, theme, null);
      }
      catch (DllNotFoundException) { } catch (EntryPointNotFoundException) { }
    }
    private static float DetectDpi() {
      try {
        uint x, y;
        IntPtr monitor = MonitorFromPoint(Cursor.Position, 2);
        if (GetDpiForMonitor(monitor, 0, out x, out y) == 0 && x >= 96) return x / 96f;
      } catch (DllNotFoundException) { } catch (EntryPointNotFoundException) { }
      using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) return g.DpiX / 96f;
    }

    internal MonitorHistoryForm(string historyDirectory, Dictionary<string, string> presetNames) {
      directory = historyDirectory;
      names = new Dictionary<string, string> {
        { "PresetCustom1", "办公" }, { "PresetCustom2", "日常" }, { "PresetCustom3", "游戏" },
        { "PresetCustom4", "续航" }, { "PresetCustom5", "性能" }, { "Unknown", "未知" }
      };
      if (presetNames != null) {
        foreach (var pair in presetNames) {
          if (!string.IsNullOrWhiteSpace(pair.Value)) names[pair.Key] = pair.Value;
        }
      }

      SuspendLayout();
      AutoScaleMode = AutoScaleMode.None;
      scale = DetectDpi();
      Text = "硬件历史  ·  OMEN Monitor";
      StartPosition = FormStartPosition.CenterScreen;
      BackColor = Page;
      ForeColor = Ink;
      regular = new Font("Microsoft YaHei UI", 13 * scale, FontStyle.Regular, GraphicsUnit.Pixel);
      heading = new Font(regular.FontFamily, 24 * scale, FontStyle.Bold, GraphicsUnit.Pixel);
      bold = new Font(regular.FontFamily, 15 * scale, FontStyle.Bold, GraphicsUnit.Pixel);
      reading = new Font(NumFace, 28 * scale, NumFace == "Segoe UI" ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
      unitFont = new Font("Segoe UI", 14 * scale, FontStyle.Regular, GraphicsUnit.Pixel);
      axisFont = new Font("Segoe UI", 11 * scale, FontStyle.Regular, GraphicsUnit.Pixel);
      headerFont = new Font("Microsoft YaHei UI", 12 * scale, FontStyle.Regular, GraphicsUnit.Pixel);
      numCellFont = new Font("Segoe UI", 13 * scale, FontStyle.Regular, GraphicsUnit.Pixel);
      numCellBold = new Font(NumFace, 13 * scale, NumFace == "Segoe UI" ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
      Font = regular;
      MinimumSize = SizeFromClientSize(new Size(Px(740), Px(460)));
      ClientSize = new Size(Px(1020), Px(680));
      Rectangle work = Screen.FromPoint(Cursor.Position).WorkingArea;
      Size = new Size(Math.Min(Width, work.Width), Math.Min(Height, work.Height));

      titleLabel.Text = "硬件历史"; titleLabel.Font = heading;
      Place(titleLabel, 22, 12, 210, 36);
      subtitleLabel.Text = "查看采样趋势与不同预设的表现"; subtitleLabel.ForeColor = Muted;
      Place(subtitleLabel, 22, 48, 232, 22);
      // Owner-drawn Fluent 2 dark/light tooltip (replaces harsh yellow Win32 tooltip, standalone-compilable)
      tip.OwnerDraw = true;
      tip.Popup += (s, e) => {
        string text = tip.GetToolTip(e.AssociatedControl);
        if (string.IsNullOrEmpty(text)) return;
        Size sz = TextRenderer.MeasureText(text, regular, new Size(Px(380), 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        e.ToolTipSize = new Size(sz.Width + Px(18), sz.Height + Px(12));
      };
      tip.Draw += (s, e) => {
        bool hc = SystemInformation.HighContrast;
        Color bgCol = hc ? SystemColors.Info : TipBg;
        Color bdCol = hc ? SystemColors.WindowFrame : TipBorder;
        Color fgCol = hc ? SystemColors.InfoText : Ink;
        using (var bg = new SolidBrush(bgCol)) e.Graphics.FillRectangle(bg, e.Bounds);
        using (var pen = new Pen(bdCol, 1f))
          e.Graphics.DrawRectangle(pen, e.Bounds.X, e.Bounds.Y, e.Bounds.Width - 1, e.Bounds.Height - 1);
        Rectangle tr = new Rectangle(e.Bounds.X + Px(9), e.Bounds.Y + Px(6), Math.Max(1, e.Bounds.Width - Px(18)), Math.Max(1, e.Bounds.Height - Px(12)));
        TextRenderer.DrawText(e.Graphics, e.ToolTipText, regular, tr, fgCol, bgCol, TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
      };
      // Leave the middle of the header free for IntegratedEntry.AttachPreview.
      SetupPicker(mode, Modes, 0, 394, "指标");
      SetupPicker(period, Periods, 4, 254, "时间范围");
      refreshBtn.Text = "刷新"; refreshBtn.Font = regular; refreshBtn.Cursor = Cursors.Hand;
      refreshBtn.Click += (s, e) => UpdateView(true);
      tip.SetToolTip(refreshBtn, "重新读取历史文件  (F5)");
      Place(refreshBtn, -114, 23, 90, 36);

      trend = new Trend(scale, bold, reading, unitFont, axisFont);
      Controls.Add(trend);
      comparison.Paint += (s, e) => DrawCard(e.Graphics, comparison.ClientSize, scale);
      comparison.Resize += (s, e) => comparison.Invalidate();
      Controls.Add(comparison);
      compTitle.Text = "预设对比"; compTitle.Font = bold; compTitle.BackColor = Card;
      compTitle.TextAlign = ContentAlignment.MiddleLeft;
      compTitle.Bounds = new Rectangle(Px(18), Px(8), Px(79), Px(28));
      comparison.Controls.Add(compTitle);
      caption.BackColor = Card;
      caption.ForeColor = Muted;
      caption.TextAlign = ContentAlignment.MiddleLeft;
      caption.SetBounds(Px(100), Px(8), Px(400), Px(28));
      comparison.Controls.Add(caption);
      SetupTable();
      status.ForeColor = Muted;
      status.AutoEllipsis = true;
      status.TextAlign = ContentAlignment.MiddleLeft;
      Controls.Add(status);
      ClientSizeChanged += (s, e) => LayoutCards();
      LayoutCards();
      ResumeLayout();
    }

    private void LayoutCards() {
      if (WindowState == FormWindowState.Minimized || ClientSize.Height < Px(340)) return;
      int width = Math.Max(Px(240), ClientSize.Width - Px(48));
      int row = table.RowTemplate.Height;
      int available = (ClientSize.Height - Px(414)) / row;
      int visible = Math.Max(2, Math.Min(Math.Min(6, Math.Max(3, table.Rows.Count)), available));
      int gridHeight = table.ColumnHeadersHeight + visible * row + 1;
      int top = ClientSize.Height - Px(96) - gridHeight;
      trend.SetBounds(Px(24), Px(84), width, top - Px(98));
      comparison.SetBounds(Px(24), top, width, gridHeight + Px(56));
      table.SetBounds(Px(16), Px(44), width - Px(32), gridHeight);
      status.SetBounds(Px(24), ClientSize.Height - Px(36), width, Px(30));
    }

    private int Px(int value) { return (int)Math.Round(value * scale); }

    private void Place(Control control, int x, int y, int width, int height) {
      if (control is Label) ((Label)control).TextAlign = ContentAlignment.MiddleLeft;
      control.SetBounds((x < 0 ? ClientSize.Width : 0) + Px(x),
                        (y < 0 ? ClientSize.Height : 0) + Px(y), Px(width), Px(height));
      control.Anchor = (x < 0 ? AnchorStyles.Right : AnchorStyles.Left) |
                       (y < 0 ? AnchorStyles.Bottom : AnchorStyles.Top);
      Controls.Add(control);
    }

    private sealed class RefreshButton : Button {
      internal RefreshButton() {
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        DoubleBuffered = true;
      }

      protected override void OnPaint(PaintEventArgs e) {
        Graphics g = e.Graphics;
        g.Clear(Page);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float s = Height / 36f;
        bool hover = ClientRectangle.Contains(PointToClient(Cursor.Position));
        using (var path = RoundedRectPath(0.5f, 0.5f, Width - 1f, Height - 1f, 8 * s))
        using (var brush = new SolidBrush(hover ? HoverSurface : ControlFill))
        using (var border = new Pen(Edge, 1f))
        using (var bevel = new Pen(EdgeBevel, 1f))
        using (var pen = new Pen(Ink, 1.4f * s) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round }) {
          g.FillPath(brush, path);
          g.DrawPath(border, path);
          var clip = g.Save();
          g.SetClip(lightMode ? new RectangleF(0, Height - 2f, Width, 3f) : new RectangleF(0, 0, Width, 2f));
          g.DrawPath(bevel, path);
          g.Restore(clip);
          if (Focused && ShowFocusCues) {
            using (var fp = new Pen(Series[0], 1.5f)) g.DrawPath(fp, path);
          }
          g.DrawArc(pen, 16*s, 11*s, 14*s, 14*s, 205, 306);
          g.DrawLines(pen, new[] { new PointF(16*s, 10*s), new PointF(16*s, 16*s), new PointF(22*s, 16*s) });
        }
        int left = (int)(38 * s);
        TextRenderer.DrawText(g, Text, Font, new Rectangle(left, 0, Width - left, Height), Ink,
          TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
      }
    }

    private sealed class DarkPicker : ComboBox {
      internal DarkPicker() {
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
      }

      protected override void OnSelectedIndexChanged(EventArgs e) {
        base.OnSelectedIndexChanged(e);
        Invalidate();
      }

      protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); Invalidate(); }
      protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); Invalidate(); }

      protected override void OnPaint(PaintEventArgs e) {
        Graphics g = e.Graphics;
        g.Clear(Page);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int d = Height * 2 / 5;
        bool hover = ClientRectangle.Contains(PointToClient(Cursor.Position)) || (Focused && ShowFocusCues);
        float s = Height / 36f;
        using (var path = RoundedRectPath(0.5f, 0.5f, Width - 1f, Height - 1f, 8 * s))
        using (var brush = new SolidBrush(hover ? HoverSurface : ControlFill))
        using (var pen = new Pen(Edge, 1f))
        using (var bevel = new Pen(EdgeBevel, 1f)) {
          g.FillPath(brush, path);
          g.DrawPath(pen, path);
          var clip = g.Save();
          g.SetClip(lightMode ? new RectangleF(0, Height - 2f, Width, 3f) : new RectangleF(0, 0, Width, 2f));
          g.DrawPath(bevel, path);
          g.Restore(clip);
        }
        TextRenderer.DrawText(g, Text, Font, new Rectangle(d, 0, Width - 2 * d, Height),
          ForeColor, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        int x = Width - d, y = Height / 2, r = Math.Max(2, Height / 8);
        using (var pen = new Pen(Soft, 1.2f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round }) {
          g.DrawLines(pen, new[] { new Point(x - r, y - r / 2),
            new Point(x, y + r / 2), new Point(x + r, y - r / 2) });
        }
      }
    }

    private void SetupPicker(ComboBox box, string[] items, int index, int right, string name) {
      box.DropDownStyle = ComboBoxStyle.DropDownList;
      box.FlatStyle = FlatStyle.Flat;
      box.AccessibleName = name;
      box.BackColor = Card;
      box.Cursor = Cursors.Hand;
      box.ForeColor = ForeColor;
      box.DrawMode = DrawMode.OwnerDrawFixed;
      box.ItemHeight = Px(36) - 6;
      box.DrawItem += (sender, e) => {
        if (e.Index < 0) return;
        Color bg = (e.State & DrawItemState.Selected) == 0 ? Header : Selected;
        using (var brush = new SolidBrush(bg)) e.Graphics.FillRectangle(brush, e.Bounds);
        Rectangle r = e.Bounds;
        r.X += Px(10);
        TextRenderer.DrawText(e.Graphics, items[e.Index], Font, r, ForeColor,
          TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
      };
      box.Items.AddRange(items);
      box.SelectedIndex = index;
      box.SelectedIndexChanged += (s, e) => UpdateView(false);
      Place(box, -right, 23, 128, 36);
    }

    private void SetupTable() {
      table.BackgroundColor = Card;
      table.BorderStyle = BorderStyle.None;
      table.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
      table.GridColor = GridOpaque;
      table.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
      table.EnableHeadersVisualStyles = false;
      table.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle {
        BackColor = Header, ForeColor = Muted, Font = headerFont,
        SelectionBackColor = Header, SelectionForeColor = Muted,
        Alignment = DataGridViewContentAlignment.MiddleCenter
      };
      table.DefaultCellStyle = new DataGridViewCellStyle {
        BackColor = Card, ForeColor = Ink, SelectionBackColor = Selected,
        SelectionForeColor = Ink, Alignment = DataGridViewContentAlignment.MiddleCenter
      };
      table.RowsDefaultCellStyle = new DataGridViewCellStyle {
        BackColor = Card, ForeColor = Ink, SelectionBackColor = Selected, SelectionForeColor = Ink
      };
      table.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
      table.ColumnHeadersHeight = Px(32);
      table.RowTemplate.Height = Px(32);
      table.AlternatingRowsDefaultCellStyle = new DataGridViewCellStyle {
        BackColor = AltRow, ForeColor = Ink, SelectionBackColor = Selected, SelectionForeColor = Ink
      };
      table.RowHeadersVisible = false;
      table.ReadOnly = true;
      table.AllowUserToAddRows = table.AllowUserToDeleteRows = false;
      table.AllowUserToResizeRows = table.AllowUserToResizeColumns = false;
      for (int i = 0; i < 6; ++i) {
        var column = new DataGridViewTextBoxColumn {
          Name = "value" + i, SortMode = DataGridViewColumnSortMode.NotSortable
        };
        if (i >= 1) column.DefaultCellStyle.Font = numCellFont;
        table.Columns.Add(column);
      }
      table.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
      table.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
      table.Columns[0].FillWeight = 128;
      table.Columns[0].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
      table.Columns[0].HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleLeft;
      table.Columns[0].DefaultCellStyle.Padding = table.Columns[0].HeaderCell.Style.Padding = new Padding(Px(12), 0, 0, 0);
      table.CellPainting += PaintTableHeader;
      table.HandleCreated += (s, e) => ApplyScrollChrome(table);
      comparison.Controls.Add(table);
    }

    private void PaintTableHeader(object sender, DataGridViewCellPaintingEventArgs e) {
      if (e.RowIndex != -1 || e.ColumnIndex < 0) return;
      SmoothingMode prevSmooth = e.Graphics.SmoothingMode;
      try {
        e.Graphics.SmoothingMode = SmoothingMode.Default;
        using (var bg = new SolidBrush(Card)) e.Graphics.FillRectangle(bg, e.CellBounds);
        string text = Convert.ToString(e.FormattedValue);
        TextFormatFlags align = e.ColumnIndex == 0 ? TextFormatFlags.Left : TextFormatFlags.HorizontalCenter;
        Rectangle r = e.CellBounds;
        if (e.ColumnIndex == 0) { r.X += Px(12); r.Width -= Px(12); }
        if (e.ColumnIndex == 2 || e.ColumnIndex == 4) {
          Size sz = TextRenderer.MeasureText(e.Graphics, text, headerFont, r.Size, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
          int dotD = Math.Max(4, Px(6));
          int gap = Px(6);
          int totalW = dotD + gap + sz.Width;
          int startX = r.X + Math.Max(0, (r.Width - totalW) / 2);
          int cy = r.Y + r.Height / 2;
          e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
          using (var b = new SolidBrush(Series[(e.ColumnIndex - 2) / 2]))
            e.Graphics.FillEllipse(b, startX, cy - dotD / 2f, dotD, dotD);
          e.Graphics.SmoothingMode = SmoothingMode.Default;
          TextRenderer.DrawText(e.Graphics, text, headerFont, new Rectangle(startX + dotD + gap, r.Y, sz.Width + Px(6), r.Height),
            Muted, Card, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        } else {
          TextRenderer.DrawText(e.Graphics, text, headerFont, r, Muted, Card,
            align | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }
        using (var pen = new Pen(Divider, 1f))
          e.Graphics.DrawLine(pen, e.CellBounds.Left, e.CellBounds.Bottom - 1, e.CellBounds.Right, e.CellBounds.Bottom - 1);
      } finally {
        e.Graphics.SmoothingMode = prevSmooth;
      }
      e.Handled = true;
    }

    protected override void OnShown(EventArgs e) {
      base.OnShown(e);
      UpdateView(true);
    }

    protected override void OnSystemColorsChanged(EventArgs e) {
      base.OnSystemColorsChanged(e);
      if (!IsDisposed && !Disposing) {
        ApplyScrollChrome(table);
        Invalidate(true);
      }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData) {
      if (keyData != Keys.F5) return base.ProcessCmdKey(ref msg, keyData);
      UpdateView(true);
      return true;
    }

    protected override void Dispose(bool disposing) {
      if (disposing) {
        if (pending != null) pending.Cancel();
        history = null;
        tip.Dispose();
      }
      base.Dispose(disposing);
      if (disposing) {
        heading.Dispose();
        regular.Dispose();
        bold.Dispose();
        reading.Dispose();
        unitFont.Dispose();
        axisFont.Dispose();
        headerFont.Dispose();
        numCellFont.Dispose();
        numCellBold.Dispose();
      }
    }

    internal void ApplyTheme(bool light) {
      lightMode = light;
      BackColor = Page;
      ForeColor = Ink;
      titleLabel.BackColor = Page; titleLabel.ForeColor = Ink;
      subtitleLabel.BackColor = Page; subtitleLabel.ForeColor = Muted;
      compTitle.BackColor = Card; compTitle.ForeColor = Ink;
      caption.BackColor = Card; caption.ForeColor = Muted;
      status.BackColor = Page; status.ForeColor = Muted;
      mode.BackColor = Card; mode.ForeColor = Ink; mode.Invalidate();
      period.BackColor = Card; period.ForeColor = Ink; period.Invalidate();
      refreshBtn.Invalidate();
      comparison.BackColor = Page; comparison.Invalidate();
      table.BackgroundColor = Card;
      table.GridColor = GridOpaque;
      table.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle {
        BackColor = Header, ForeColor = Muted, Font = headerFont,
        SelectionBackColor = Header, SelectionForeColor = Muted,
        Alignment = DataGridViewContentAlignment.MiddleCenter
      };
      table.DefaultCellStyle = new DataGridViewCellStyle {
        BackColor = Card, ForeColor = Ink, SelectionBackColor = Selected,
        SelectionForeColor = Ink, Alignment = DataGridViewContentAlignment.MiddleCenter
      };
      table.RowsDefaultCellStyle = new DataGridViewCellStyle {
        BackColor = Card, ForeColor = Ink, SelectionBackColor = Selected,
        SelectionForeColor = Ink
      };
      table.AlternatingRowsDefaultCellStyle = new DataGridViewCellStyle {
        BackColor = AltRow, ForeColor = Ink, SelectionBackColor = Selected,
        SelectionForeColor = Ink
      };
      if (table.Rows.Count > 0) StyleSummaryRow(table.Rows[0]);
      ApplyScrollChrome(table);
      table.Invalidate();
      trend.RefreshTheme();
    }

    private void StyleSummaryRow(DataGridViewRow row) {
      row.DefaultCellStyle.Font = bold;
      for (int i = 1; i < row.Cells.Count; i++) {
        row.Cells[i].Style.Font = numCellBold;
        if (i >= 2) row.Cells[i].Style.ForeColor = row.Cells[i].Style.SelectionForeColor = Series[(i - 2) / 2];
      }
    }

    private static void DrawCard(Graphics g, Size size, float scale) {
      g.SmoothingMode = SmoothingMode.AntiAlias;
      using (var path = RoundedRectPath(0.5f, 0.5f, size.Width - 1f, size.Height - 1f, 16 * scale))
      using (var brush = new SolidBrush(Card))
      using (var pen = new Pen(CardStroke, 1f)) {
        g.FillPath(brush, path);
        g.DrawPath(pen, path);
      }
    }

    private static GraphicsPath RoundedRectPath(float x, float y, float w, float h, float d) {
      var path = new GraphicsPath();
      path.AddArc(x, y, d, d, 180, 90);
      path.AddArc(x + w - d, y, d, d, 270, 90);
      path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
      path.AddArc(x, y + h - d, d, d, 90, 90);
      path.CloseFigure();
      return path;
    }

    // A new selection supersedes any in-flight calculation. Only publish a complete view.
    private void UpdateView(bool reload) {
      if (IsDisposed || Disposing) return;
      if (pending != null) {
        pending.Cancel();
        pending = null;
      }
      int metric = mode.SelectedIndex;
      int range = period.SelectedIndex;
      if (reload) history = null;
      History current = history;
      if (current != null) {
        // Data is already in memory; compute and publish immediately without ThreadPool round-trip.
        try {
          PublishView(new View(current, metric, range, CancellationToken.None), current, metric);
        } catch (Exception ex) {
          if (!IsDisposed) {
            status.Text = "历史文件读取异常，请查看提示。";
            tip.SetToolTip(status, ex.Message);
          }
        }
        return;
      }
      var source = new CancellationTokenSource();
      pending = source;
      CancellationToken token = source.Token;
      status.Text = "正在读取历史记录…";
      Task.Run(() => {
        History loaded = ReadHistory(token);
        return new KeyValuePair<History, View>(loaded, new View(loaded, metric, range, token));
      }, token).ContinueWith(done => {
        // Use the actual window's queue, including when the host's current
        // SynchronizationContext isn't a WindowsFormsSynchronizationContext.
        if (done.IsFaulted) { var observed = done.Exception; }
        try {
          if (!token.IsCancellationRequested && IsHandleCreated && !IsDisposed) {
            BeginInvoke(new Action(() => ApplyView(done, metric, source)));
            return;
          }
        } catch (InvalidOperationException) { } // window closed while queuing
        source.Dispose();
      }, TaskScheduler.Default);
    }

    private void ApplyView(Task<KeyValuePair<History, View>> done, int metric, CancellationTokenSource source) {
      var token = source.Token;
      try {
        if (token.IsCancellationRequested || pending != source || IsDisposed) return;
        var pair = done.GetAwaiter().GetResult();
        history = pair.Key;
        PublishView(pair.Value, pair.Key, metric);
      } catch (OperationCanceledException) {
        // Superseded by a refresh or closed.
      } catch (Exception ex) {
        if (!token.IsCancellationRequested && !IsDisposed) {
          status.Text = "历史文件读取异常，请查看提示。";
          tip.SetToolTip(status, ex.Message);
        }
      } finally {
        if (pending == source) pending = null;
        source.Dispose();
      }
    }

    private void PublishView(View data, History current, int metric) {
      trend.SetView(data);
      caption.Text = Modes[metric] + "（" + Units[metric] + "）  ·  缺测值不参与统计";
      table.SuspendLayout();
      try {
        table.Rows.Clear();
        int devices = data.Labels.Length;
        int colCount = 2 + devices * 2;
        table.Columns[0].Visible = true; table.Columns[0].HeaderText = "预设";
        table.Columns[1].Visible = true; table.Columns[1].HeaderText = "样本数";
        for (int i = 0; i < devices; i++) {
          table.Columns[2 + i * 2].Visible = true;
          table.Columns[2 + i * 2].HeaderText = data.Labels[i] + " 平均";
          table.Columns[3 + i * 2].Visible = true;
          table.Columns[3 + i * 2].HeaderText = data.Labels[i] + " 峰值";
        }
        for (int i = colCount; i < table.Columns.Count; i++) table.Columns[i].Visible = false;
        foreach (Stats group in data.Groups) {
          int row = table.Rows.Add(group.Cells(devices));
          table.Rows[row].Cells[0].ToolTipText = group.Name;
          if (row == 0) StyleSummaryRow(table.Rows[row]);
        }
        table.ClearSelection();
      } finally {
        table.ResumeLayout();
      }
      LayoutCards();
      status.Text = data.Status;
      tip.SetToolTip(status, current.Errors.Count == 0 ? directory : string.Join(Environment.NewLine, current.Errors));
    }

    private sealed class History {
      internal double[] Times = new double[256];
      internal int[] PresetIds = new int[256];
      internal readonly double[][] Values = new double[Fields.Length][];
      internal int Count;
      internal readonly List<string> PresetNames = new List<string>();
      internal readonly List<string> Errors = new List<string>();
      internal readonly double Now = (DateTime.UtcNow - Epoch).TotalSeconds;

      internal History() {
        for (int i = 0; i < Values.Length; i++) Values[i] = new double[256];
      }

      internal void EnsureCapacity(int needed) {
        if (needed <= Times.Length) return;
        int next = Times.Length * 2;
        if (next < needed) next = needed;
        Array.Resize(ref Times, next);
        Array.Resize(ref PresetIds, next);
        for (int i = 0; i < Values.Length; i++) Array.Resize(ref Values[i], next);
      }

      internal void SortByTime() {
        int n = Count;
        if (n <= 1) return;
        int[] order = new int[n];
        for (int i = 0; i < n; i++) order[i] = i;
        double[] times = Times;
        Array.Sort(times, order, 0, n);
        int[] newPresets = new int[n];
        for (int i = 0; i < n; i++) newPresets[i] = PresetIds[order[i]];
        PresetIds = newPresets;
        for (int f = 0; f < Values.Length; f++) {
          double[] src = Values[f];
          double[] dst = new double[n];
          for (int i = 0; i < n; i++) dst[i] = src[order[i]];
          Values[f] = dst;
        }
      }
    }

    private static double ParseFastDouble(string s, int start, int length) {
      int end = start + length;
      while (start < end && char.IsWhiteSpace(s[start])) start++;
      while (end > start && char.IsWhiteSpace(s[end - 1])) end--;
      if (start >= end) return double.NaN;

      int i = start;
      bool neg = false;
      char c = s[i];
      if (c == '-') { neg = true; i++; }
      else if (c == '+') { i++; }
      if (i >= end) return double.NaN;

      long intPart = 0;
      int intDigits = 0;
      while (i < end) {
        int d = s[i] - '0';
        if ((uint)d > 9u) break;
        if (intDigits < 15) intPart = intPart * 10 + d;
        else goto Slow;
        intDigits++;
        i++;
      }

      long fracPart = 0;
      int fracDigits = 0;
      if (i < end && s[i] == '.') {
        i++;
        while (i < end) {
          int d = s[i] - '0';
          if ((uint)d > 9u) break;
          if (fracDigits < 9) { fracPart = fracPart * 10 + d; fracDigits++; }
          else goto Slow;
          i++;
        }
      }

      if (i == end && (intDigits > 0 || fracDigits > 0)) {
        double val = intPart;
        if (fracDigits > 0) val += fracPart * InvPow10[fracDigits];
        return neg ? -val : val;
      }

    Slow:
      double parsed;
      return double.TryParse(s.Substring(start, end - start), NumberStyles.Float, Invariant, out parsed) && !double.IsInfinity(parsed)
        ? parsed : double.NaN;
    }

    private static readonly double[] InvPow10 = {
      1.0, 1e-1, 1e-2, 1e-3, 1e-4, 1e-5, 1e-6, 1e-7, 1e-8, 1e-9
    };

    // Telemetry writes one line per sample. Accept quoted columns and escaped quotes too.
    private static string[] SplitRow(string line) {
      if (line.IndexOf('"') < 0) return line.Split(',');
      var fields = new List<string>();
      var value = new StringBuilder();
      bool quoted = false;
      for (int i = 0; i < line.Length; i++) {
        char c = line[i];
        if (c == '"') {
          if (quoted && i + 1 < line.Length && line[i + 1] == '"') {
            value.Append('"');
            i++;
          } else quoted = !quoted;
        } else if (c == ',' && !quoted) {
          fields.Add(value.ToString());
          value.Clear();
        } else value.Append(c);
      }
      if (quoted) return new string[0];
      fields.Add(value.ToString());
      return fields.ToArray();
    }

    private History ReadHistory(CancellationToken token) {
      var result = new History();
      DateTime today = Epoch.AddSeconds(result.Now).ToLocalTime().Date;
      double start = (today.AddDays(-6).ToUniversalTime() - Epoch).TotalSeconds;
      var presetMap = new Dictionary<string, int>(StringComparer.Ordinal);
      string lastPresetKey = null;
      int lastPresetId = -1;
      bool sorted = true;
      double prevTime = double.NegativeInfinity;
      int[] colStarts = new int[32];
      int[] colLens = new int[32];

      for (int day = -6; day <= 0; day++) {
        token.ThrowIfCancellationRequested();
        string file = today.AddDays(day).ToString("yyyy-MM-dd", Invariant) + ".csv";
        try {
          using (var stream = new FileStream(Path.Combine(directory, file), FileMode.Open,
                   FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536))
          using (var reader = new StreamReader(stream, new UTF8Encoding(false, true), true, 65536)) {
            string[] header = SplitRow(reader.ReadLine() ?? "");
            int ts = Array.IndexOf(header, "ts");
            int preset = Array.IndexOf(header, "preset");
            if (ts < 0 || preset < 0) {
              result.Errors.Add(file);
              continue;
            }
            if (stream.CanSeek) {
              int est = (int)Math.Min(200000L, stream.Length / 60L);
              if (est > 0) result.EnsureCapacity(result.Count + est);
            }
            int headerLen = header.Length;
            if (colStarts.Length < headerLen + 4) {
              colStarts = new int[headerLen + 8];
              colLens = new int[headerLen + 8];
            }
            int[] indices = Array.ConvertAll(Fields, field => Array.IndexOf(header, field));
            string line;
            int lineNum = 0;
            while ((line = reader.ReadLine()) != null) {
              if ((++lineNum & 255) == 0) token.ThrowIfCancellationRequested();
              double time;
              int presetId;
              int idx = result.Count;
              if (line.IndexOf('"') < 0) {
                int cols = 0, pos = 0, len = line.Length;
                while (true) {
                  int comma = line.IndexOf(',', pos);
                  if (cols < colStarts.Length) {
                    colStarts[cols] = pos;
                    colLens[cols] = (comma < 0 ? len : comma) - pos;
                  }
                  cols++;
                  if (comma < 0) break;
                  pos = comma + 1;
                }
                if (cols < headerLen) continue;
                time = ParseFastDouble(line, colStarts[ts], colLens[ts]);
                if (!(time >= start && time <= result.Now)) continue;

                int pStart = colStarts[preset], pEnd = pStart + colLens[preset];
                while (pStart < pEnd && char.IsWhiteSpace(line[pStart])) pStart++;
                while (pEnd > pStart && char.IsWhiteSpace(line[pEnd - 1])) pEnd--;
                int pLen = pEnd - pStart;
                if (lastPresetKey != null && pLen == lastPresetKey.Length &&
                    string.CompareOrdinal(line, pStart, lastPresetKey, 0, pLen) == 0) {
                  presetId = lastPresetId;
                } else {
                  string key = pLen == 0 ? "" : line.Substring(pStart, pLen);
                  if (!presetMap.TryGetValue(key, out presetId)) {
                    presetId = result.PresetNames.Count;
                    string name;
                    if (!names.TryGetValue(key, out name)) name = key.Length == 0 ? "未知" : key;
                    presetMap.Add(key, presetId);
                    result.PresetNames.Add(name);
                  }
                  lastPresetKey = key;
                  lastPresetId = presetId;
                }

                result.EnsureCapacity(idx + 1);
                result.Times[idx] = time;
                result.PresetIds[idx] = presetId;
                for (int f = 0; f < indices.Length; f++) {
                  int ci = indices[f];
                  result.Values[f][idx] = ci < 0 ? double.NaN : ParseFastDouble(line, colStarts[ci], colLens[ci]);
                }
              } else {
                string[] columns = SplitRow(line);
                if (columns.Length < headerLen) continue;
                time = ParseFastDouble(columns[ts], 0, columns[ts].Length);
                if (!(time >= start && time <= result.Now)) continue;
                string key = columns[preset].Trim();
                if (!presetMap.TryGetValue(key, out presetId)) {
                  presetId = result.PresetNames.Count;
                  string name;
                  if (!names.TryGetValue(key, out name)) name = key.Length == 0 ? "未知" : key;
                  presetMap.Add(key, presetId);
                  result.PresetNames.Add(name);
                }
                lastPresetKey = key;
                lastPresetId = presetId;

                result.EnsureCapacity(idx + 1);
                result.Times[idx] = time;
                result.PresetIds[idx] = presetId;
                for (int f = 0; f < indices.Length; f++) {
                  int ci = indices[f];
                  result.Values[f][idx] = ci < 0 ? double.NaN : ParseFastDouble(columns[ci], 0, columns[ci].Length);
                }
              }
              if (time < prevTime) sorted = false;
              prevTime = time;
              result.Count = idx + 1;
            }
          }
        } catch (FileNotFoundException) {
        } catch (DirectoryNotFoundException) {
        } catch (Exception ex) {
          if (!(ex is IOException || ex is UnauthorizedAccessException ||
                ex is DecoderFallbackException || ex is System.Security.SecurityException)) throw;
          result.Errors.Add(file);
        }
      }
      if (!sorted) result.SortByTime();
      return result;
    }

    private static string Stamp(double time, string format = "MM-dd HH:mm:ss") {
      return Epoch.AddTicks((long)(time * TimeSpan.TicksPerSecond)).ToLocalTime().ToString(format, Invariant);
    }

    private static string Display(double value) {
      return double.IsNaN(value) ? "—" : value.ToString("N1", Invariant);
    }

    private sealed class Stats {
      internal readonly string Name;
      internal int Count;
      internal readonly double[] sum = new double[2];
      internal readonly int[] valid = new int[2];
      internal readonly double[] peak = { double.NegativeInfinity, double.NegativeInfinity };

      internal Stats(string name) { Name = name; }

      internal void Add(int i, double value) {
        sum[i] += value;
        valid[i]++;
        if (value > peak[i]) peak[i] = value;
      }

      internal void MergeFrom(Stats other, int devices) {
        Count += other.Count;
        for (int i = 0; i < devices; i++) {
          if (other.valid[i] == 0) continue;
          sum[i] += other.sum[i];
          valid[i] += other.valid[i];
          if (other.peak[i] > peak[i]) peak[i] = other.peak[i];
        }
      }

      internal object[] Cells(int devices) {
        var cells = new object[2 + devices * 2];
        cells[0] = Name;
        cells[1] = Count.ToString("N0", Invariant);
        for (int i = 0; i < devices; i++) {
          cells[2 + i * 2] = valid[i] == 0 ? "—" : Display(sum[i] / valid[i]);
          cells[3 + i * 2] = valid[i] == 0 ? "—" : Display(peak[i]);
        }
        return cells;
      }
    }

    private sealed class View {
      internal readonly History Data;
      internal readonly int Offset, Count;
      internal readonly List<Stats> Groups = new List<Stats> { new Stats("全部") };
      internal readonly List<int>[] Lines = { new List<int>(), new List<int>() };
      internal readonly string[] Labels;
      internal readonly string Unit, Empty, Status, Title, Range;
      internal readonly int Field;
      internal readonly double Start, Span, Low, High;

      internal View(History data, int mode, int range, CancellationToken token) {
        Data = data;
        Field = FirstField[mode];
        Labels = Field == 4 ? new[] { "风扇" } : Devices;
        Unit = Units[mode];
        Title = Modes[mode] + "趋势";
        Range = Periods[range];
        if (Seconds[range] == 0 || data.Count == 0) {
          Offset = 0;
          Count = data.Count;
        } else {
          double cutoff = data.Now - Seconds[range];
          int lo = 0, hi = data.Count;
          double[] times = data.Times;
          while (lo < hi) {
            int mid = lo + ((hi - lo) >> 1);
            if (times[mid] < cutoff) lo = mid + 1;
            else hi = mid;
          }
          Offset = lo;
          Count = data.Count - lo;
        }

        Status = "读取于 " + Stamp(data.Now, "HH:mm:ss") + "　 ·　 F5 刷新";
        if (data.Errors.Count > 0) {
          Status += "　 ·　 " + data.Errors.Count + " 个文件读取异常，详见提示";
        } else if (Count > 0) {
          Status += "　 ·　 " + Stamp(data.Times[Offset]) + " 至 " + Stamp(data.Times[Offset + Count - 1]);
          Status += Count == 1 ? "　 ·　 仅有一个样本" : "　 ·　 移动鼠标查看采样值";
        }
        if (Count == 0) {
          Empty = data.Count > 0 ? "此时段没有样本，请扩大时间范围。"
            : data.Errors.Count > 0 ? "历史文件读取不完整，请检查底部提示。"
            : "还没有历史记录。请启动监控，等待采样后点击刷新。";
          return;
        }

        double duration = data.Times[Offset + Count - 1] - data.Times[Offset];
        Span = Math.Max(10, duration);
        Start = data.Times[Offset] - (Span - duration) / 2;

        int presetCount = data.PresetNames.Count;
        Stats[] byPreset = new Stats[presetCount];
        int[] presetIds = data.PresetIds;
        int devices = Labels.Length;
        double[] col0 = data.Values[Field];
        double[] col1 = devices > 1 ? data.Values[Field + 1] : null;
        double min = double.PositiveInfinity, max = double.NegativeInfinity;
        int end = Offset + Count;

        for (int idx = Offset; idx < end; idx++) {
          if ((idx & 1023) == 0) token.ThrowIfCancellationRequested();
          int pid = presetIds[idx];
          Stats group = byPreset[pid];
          if (group == null) {
            group = new Stats(data.PresetNames[pid]);
            byPreset[pid] = group;
            Groups.Add(group);
          }
          group.Count++;
          double v0 = col0[idx];
          if (!double.IsNaN(v0)) {
            group.Add(0, v0);
            if (v0 < min) min = v0;
            if (v0 > max) max = v0;
          }
          if (col1 != null) {
            double v1 = col1[idx];
            if (!double.IsNaN(v1)) {
              group.Add(1, v1);
              if (v1 < min) min = v1;
              if (v1 > max) max = v1;
            }
          }
        }
        Stats all = Groups[0];
        for (int g = 1; g < Groups.Count; g++) all.MergeFrom(Groups[g], devices);

        if (double.IsInfinity(min)) {
          Empty = "这段时间没有该指标的有效读数，请切换指标。";
          return;
        }
        double pad = Math.Max(2, (max - min) * 0.1);
        Low = min >= 0 ? Math.Max(0, Math.Floor(min - pad)) : Math.Floor(min - pad);
        High = Math.Ceiling(max + pad);
        for (int i = 0; i < devices; i++) BuildLine(Lines[i], Field + i, token);
      }

      // Each bucket keeps first, last and both extrema, in chronological order.
      // A -1 separates runs so a missing reading can never be interpolated.
      private void BuildLine(List<int> line, int field, CancellationToken token) {
        int count = Count;
        int offset = Offset;
        double[] times = Data.Times;
        double[] vals = Data.Values[field];
        double bucketSpan = Span / 1500.0;
        int est = Math.Min(count + 2, 6200);
        if (line.Capacity < est) line.Capacity = est;

        int first = -1, min = -1, max = -1;
        double minVal = 0, maxVal = 0;
        for (int i = 0; i <= count; i++) {
          if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
          double v = i == count ? double.NaN : vals[offset + i];
          bool missing = i == count || double.IsNaN(v);
          if (first >= 0) {
            bool gap = missing || times[offset + i] - times[offset + i - 1] > 10;
            if (gap || times[offset + i] - times[offset + first] >= bucketSpan) {
              int last = i - 1;
              if (last - first < 4) {
                for (int j = first; j <= last; j++) line.Add(j);
              } else {
                // Emit distinct {first, min, max, last} in strict chronological order in O(1).
                line.Add(first);
                int a = min, b = max;
                if (a > b) { int t = a; a = b; b = t; }
                if (a > first && a < last) line.Add(a);
                if (b > a && b > first && b < last) line.Add(b);
                if (last > first) line.Add(last);
              }
              if (gap) line.Add(-1);
              first = -1;
            }
          }
          if (missing) continue;
          if (first < 0) {
            first = min = max = i;
            minVal = maxVal = v;
          } else {
            if (v < minVal) { min = i; minVal = v; }
            if (v > maxVal) { max = i; maxVal = v; }
          }
        }
      }

      internal int NearestIndex(double time) {
        int lo = 0, hi = Count - 1;
        double[] times = Data.Times;
        int off = Offset;
        while (lo < hi) {
          int mid = lo + ((hi - lo) >> 1);
          if (times[off + mid] < time) lo = mid + 1;
          else hi = mid;
        }
        if (lo > 0 && time - times[off + lo - 1] <= times[off + lo] - time) lo--;
        return off + lo;
      }
    }

    private sealed class Trend : Control {
      private readonly float scale;
      private readonly Font bold, reading, unitFont, axisFont;
      private readonly Pen dashPen;
      private readonly List<PointF> runBuffer = new List<PointF>(256);
      private View data;
      private Bitmap background;
      private bool backgroundDirty = true;
      private int lastHoverIndex = -1;

      internal Trend(float scale, Font bold, Font reading, Font unitFont, Font axisFont) {
        this.scale = scale;
        this.bold = bold;
        this.reading = reading;
        this.unitFont = unitFont;
        this.axisFont = axisFont;
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = Page;
        dashPen = new Pen(Soft, 1f) { DashPattern = new[] { 2f, 3f } };
      }

      internal void SetView(View view) {
        data = view;
        lastHoverIndex = -1;
        backgroundDirty = true;
        Invalidate();
      }

      private void ReleaseBitmap() {
        if (background != null) background.Dispose();
        background = null;
        backgroundDirty = true;
      }

      protected override void Dispose(bool disposing) {
        if (disposing) {
          data = null;
          ReleaseBitmap();
          dashPen.Dispose();
        }
        base.Dispose(disposing);
      }

      protected override void OnSizeChanged(EventArgs e) {
        lastHoverIndex = -1;
        if (background != null && (background.Width != Width || background.Height != Height)) ReleaseBitmap();
        else backgroundDirty = true;
        base.OnSizeChanged(e);
      }

      protected override void OnMouseMove(MouseEventArgs e) {
        base.OnMouseMove(e);
        int idx = -1;
        if (data != null && data.Empty == null && Plot.Contains(e.Location))
          idx = data.NearestIndex(data.Start + (e.X - Plot.Left) * data.Span / Plot.Width);
        if (idx == lastHoverIndex) return;
        lastHoverIndex = idx;
        Invalidate();
      }

      protected override void OnMouseLeave(EventArgs e) {
        base.OnMouseLeave(e);
        lastHoverIndex = -1;
        Invalidate();
      }

      private RectangleF Plot {
        get { return new RectangleF(72 * scale, 94 * scale, Width - 132 * scale, Height - 132 * scale); }
      }

      private float X(double time) {
        return Plot.Left + Plot.Width * (float)((time - data.Start) / data.Span);
      }

      private float Y(double value) {
        return Plot.Top + Plot.Height * (float)((data.High - value) / (data.High - data.Low));
      }

      private void LabelAt(Graphics g, string text, Color color, float x, float y, float w,
                           TextFormatFlags align = TextFormatFlags.Left, Font face = null) {
        float half = (face == reading ? 20 : 12) * scale;
        Rectangle rect = Rectangle.Round(new RectangleF(x, y - half, w, 2 * half));
        TextRenderer.DrawText(g, text, face ?? Font, rect, color, Card, align | TextFormatFlags.NoPadding |
          TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter |
          TextFormatFlags.EndEllipsis);
      }

      internal void RefreshTheme() {
        BackColor = Page;
        dashPen.Color = Soft;
        backgroundDirty = true;
        Invalidate();
      }

      private static double NiceStep(double span, int n) {
        if (span <= 0) return 1;
        double raw = span / Math.Max(1, n);
        double mag = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        double r = raw / mag;
        double step = r <= 1 ? 1 : r <= 2 ? 2 : r <= 2.5 ? 2.5 : r <= 5 ? 5 : 10;
        return step * mag;
      }

      private static float FontAscentPx(Font f) {
        return f.Size * f.FontFamily.GetCellAscent(f.Style) / f.FontFamily.GetEmHeight(f.Style);
      }

      private void DrawBackground(Graphics g) {
        g.Clear(BackColor);
        DrawCard(g, ClientSize, scale);
        if (data != null) {
          float titleWidth = (data.Title.Length * 15 + 20) * scale;
          LabelAt(g, data.Title, Ink, 20 * scale, 24 * scale, titleWidth, TextFormatFlags.Left, bold);
          LabelAt(g, data.Range + "  ·  " + data.Count.ToString("N0", Invariant) + " 个样本", Muted,
            20 * scale + titleWidth, 24 * scale, 210 * scale);
        }
        if (data == null || data.Empty != null) {
          float cx = Width / 2f, cy = Height / 2f - 18 * scale;
          float box = 48 * scale;
          g.SmoothingMode = SmoothingMode.AntiAlias;
          using (var badge = RoundedRectPath(cx - box / 2, cy - box / 2, box, box, 16 * scale))
          using (var fill = new SolidBrush(Selected))
          using (var stroke = new Pen(CardStroke, 1f)) {
            g.FillPath(fill, badge);
            g.DrawPath(stroke, badge);
          }
          float r = 10 * scale;
          using (var pen = new Pen(Series[0], 1.5f * scale) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round }) {
            g.DrawArc(pen, cx - r, cy - r, r * 2, r * 2, 209, 308);
            g.DrawLines(pen, new[] { new PointF(cx - r, cy - r), new PointF(cx - r, cy - 4 * scale), new PointF(cx - 4 * scale, cy - 4 * scale) });
            g.DrawLines(pen, new[] { new PointF(cx, cy - 5 * scale), new PointF(cx, cy), new PointF(cx + 4 * scale, cy + 2.5f * scale) });
          }
          LabelAt(g, data == null ? "正在读取历史记录" : "暂无历史记录", Ink,
            24 * scale, cy + 44 * scale, Width - 48 * scale, TextFormatFlags.HorizontalCenter, bold);
          LabelAt(g, data == null ? "请稍候…" : data.Empty, Muted,
            24 * scale, cy + 70 * scale, Width - 48 * scale, TextFormatFlags.HorizontalCenter);
          return;
        }
        RectangleF plot = Plot;
        int intervals = plot.Height < 100 * scale ? 2 : 4;
        double step = NiceStep(data.High - data.Low, intervals);
        double firstTick = Math.Ceiling(data.Low / step) * step;
        using (var gridPen = new Pen(Grid, 1f))
        using (var basePen = new Pen(Divider, 1f)) {
          g.DrawLine(basePen, plot.Left, (float)Math.Round(plot.Bottom), plot.Right, (float)Math.Round(plot.Bottom));
          for (double value = firstTick; value <= data.High + 1e-9; value += step) {
            float y = (float)Math.Round(Y(value));
            if (y < plot.Top - 1 || y > plot.Bottom + 1) continue;
            g.DrawLine(Math.Abs(y - plot.Bottom) < 1.5f ? basePen : gridPen, plot.Left, y, plot.Right, y);
            LabelAt(g, value.ToString("0.#", Invariant), Soft, 6 * scale, y, 54 * scale, TextFormatFlags.Right, axisFont);
          }
        }
        for (int i = 0; i <= 4; i++) {
          double time = data.Start + data.Span * i / 4;
          LabelAt(g, Stamp(time, data.Span >= 86400 ? "MM-dd HH:mm" : "HH:mm:ss"),
            Soft, X(time) - 55 * scale, Height - 18 * scale, 110 * scale, TextFormatFlags.HorizontalCenter, axisFont);
        }
        double[] times = data.Data.Times;
        int off = data.Offset;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        for (int i = 0; i < data.Labels.Length; i++) {
          double[] vals = data.Data.Values[data.Field + i];
          using (var pen = new Pen(Series[i], 1.5f * scale) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
          using (var fade = new LinearGradientBrush(plot, Color.FromArgb(lightMode ? 32 : 44, Series[i]),
                   Color.FromArgb(0, Series[i]), LinearGradientMode.Vertical)) {
            runBuffer.Clear();
            foreach (int index in data.Lines[i]) {
              if (index >= 0) {
                int abs = off + index;
                runBuffer.Add(new PointF(X(times[abs]), Y(vals[abs])));
              } else {
                int rc = runBuffer.Count;
                if (rc == 1) {
                  float r = 2.4f * scale;
                  g.DrawEllipse(pen, runBuffer[0].X - r, runBuffer[0].Y - r, r * 2, r * 2);
                } else if (rc > 1) {
                  // Only fill primary series (i == 0) to prevent muddy overlapping gray washes.
                  if (i == 0 && rc <= plot.Width * 2 && runBuffer[rc - 1].X - runBuffer[0].X > 2 * scale) {
                    runBuffer.Add(new PointF(runBuffer[rc - 1].X, plot.Bottom));
                    runBuffer.Add(new PointF(runBuffer[0].X, plot.Bottom));
                    g.FillPolygon(fade, runBuffer.ToArray());
                    runBuffer.RemoveRange(rc, 2);
                  }
                  g.DrawLines(pen, runBuffer.ToArray());
                }
                runBuffer.Clear();
              }
            }
          }
        }
      }

      protected override void OnPaint(PaintEventArgs e) {
        if (Plot.Width <= 0 || Plot.Height <= 0) return;
        if (background == null || background.Width != Width || background.Height != Height) {
          if (background != null) background.Dispose();
          background = new Bitmap(Width, Height, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
          backgroundDirty = true;
        }
        if (backgroundDirty) {
          using (Graphics cache = Graphics.FromImage(background)) DrawBackground(cache);
          backgroundDirty = false;
        }
        Graphics g = e.Graphics;
        g.CompositingMode = CompositingMode.SourceCopy;
        g.DrawImage(background, new Rectangle(0, 0, Width, Height), 0, 0, Width, Height, GraphicsUnit.Pixel);
        g.CompositingMode = CompositingMode.SourceOver;
        if (data == null || data.Empty != null) return;

        bool hover = lastHoverIndex >= 0;
        int sampleIdx = hover ? lastHoverIndex : data.Offset + data.Count - 1;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        double sampleTime = data.Data.Times[sampleIdx];
        float x = X(sampleTime);
        if (hover) g.DrawLine(dashPen, x, Plot.Top, x, Plot.Bottom);
        string samplePreset = data.Data.PresetNames[data.Data.PresetIds[sampleIdx]];
        LabelAt(g, (hover ? "选中样本   " : "最新样本   ") + Stamp(sampleTime) + "  ·  " + samplePreset,
          hover ? Ink : Muted, 350 * scale, 24 * scale, Width - 370 * scale, TextFormatFlags.Right);
        float groupWidth = Math.Min(420 * scale, (Width - 40 * scale) / data.Labels.Length);
        for (int i = 0; i < data.Labels.Length; i++) {
          double value = data.Data.Values[data.Field + i][sampleIdx];
          float left = 20 * scale + i * groupWidth;
          using (var dot = new SolidBrush(Series[i]))
          using (var center = new SolidBrush(Card)) {
            g.FillEllipse(dot, left, 58 * scale, 8 * scale, 8 * scale);
            if (!double.IsNaN(value)) {
              float y = Y(value);
              using (var halo = new SolidBrush(Color.FromArgb(lightMode ? 32 : 40, Series[i])))
                g.FillEllipse(halo, x - 10 * scale, y - 10 * scale, 20 * scale, 20 * scale);
              g.FillEllipse(dot, x - 5.5f * scale, y - 5.5f * scale, 11 * scale, 11 * scale);
              g.FillEllipse(center, x - 3 * scale, y - 3 * scale, 6 * scale, 6 * scale);
            }
          }
          LabelAt(g, data.Labels[i], Series[i], left + 16 * scale, 62 * scale, 41 * scale, TextFormatFlags.Left, bold);
          string numStr = Display(value);
          float baseline = 72 * scale;
          TextFormatFlags metricFlags = TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
          Size numSz = TextRenderer.MeasureText(g, numStr, reading, new Size(int.MaxValue, int.MaxValue), metricFlags);
          int valTop = (int)Math.Round(baseline - FontAscentPx(reading));
          int unitTop = (int)Math.Round(baseline - FontAscentPx(unitFont));
          int valX = (int)Math.Round(left + 61 * scale);
          TextRenderer.DrawText(g, numStr, reading, new Point(valX, valTop), Ink, Card, metricFlags);
          int unitX = valX + numSz.Width + (int)Math.Round(3.4f * scale);
          Size unitSz = TextRenderer.MeasureText(g, data.Unit, unitFont, new Size(int.MaxValue, int.MaxValue), metricFlags);
          TextRenderer.DrawText(g, data.Unit, unitFont, new Point(unitX, unitTop), Muted, Card, metricFlags);
          float peakX = Math.Max(unitX + unitSz.Width + 14 * scale, left + (data.Field == 4 || data.Field == 5 ? 210 : 178) * scale);
          Stats all = data.Groups[0];
          string peak = all.valid[i] == 0 ? "—" : Display(all.peak[i]);
          if (peakX < left + groupWidth - 40 * scale)
            LabelAt(g, "峰值  " + peak, Muted, peakX, 63 * scale, left + groupWidth - peakX - 8 * scale);
        }
      }
    }
  }
}
