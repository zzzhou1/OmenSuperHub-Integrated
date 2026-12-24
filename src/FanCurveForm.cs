using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using System.Windows.Forms.DataVisualization.Charting;

namespace OmenSuperHub {
  internal enum FanCurveEditorResult {
    Cancelled,
    Saved,
    SavedAndApplied
  }

  public sealed class FanCurveForm : Form {
    private const string SeriesName = "FanSpeed";
    private const string BaselineSeriesName = "Baseline";
    private const string LiveSeriesName = "LivePoint";
    internal static Func<Tuple<double?, double?>> LiveTempProvider;

    private readonly Chart cpuChart;
    private readonly Chart gpuChart;
    private readonly int cpuTemperatureMaximum;
    private readonly int gpuTemperatureMaximum;
    private readonly int fanSpeedMaximum;
    private readonly Action<FanCurveProfile> saveProfile;
    private readonly bool libraryMode;
    private readonly bool preview;
    private readonly float scale;
    private readonly Font actionFont;
    private readonly Font axisFont;
    private readonly Font hintFont;
    private readonly ToolTip pointToolTip;
    private readonly Timer livePointTimer = new Timer { Interval = 1000 };
    private readonly Stack<FanCurveProfile> undoStack = new Stack<FanCurveProfile>();
    private readonly Stack<FanCurveProfile> redoStack = new Stack<FanCurveProfile>();
    private StudioButton undoButton, redoButton;
    private Button primarySaveButton;

    private Chart draggingChart;
    private DataPoint draggingPoint;
    private int dragMinTemp, dragMaxTemp, dragStartTemp, dragStartRpm, dragLastTemp, dragLastRpm;
    private FanCurveProfile dragBeforeSnapshot;

    internal FanCurveEditorResult EditorResult { get; private set; }

    internal FanCurveForm(
        FanCurveProfile initialProfile,
        int cpuTemperatureMaximum,
        int gpuTemperatureMaximum,
        int fanSpeedMaximum,
        string customFilePath,
        string windowTitle)
        : this(initialProfile, cpuTemperatureMaximum, gpuTemperatureMaximum, fanSpeedMaximum,
               windowTitle, profile => profile.Save(customFilePath), false, false) { }

    internal FanCurveForm(
        FanCurveProfile initialProfile,
        int cpuTemperatureMaximum,
        int gpuTemperatureMaximum,
        int fanSpeedMaximum,
        string windowTitle,
        Action<FanCurveProfile> saveProfile,
        bool preview,
        bool libraryMode = true) {
      this.cpuTemperatureMaximum = Math.Max(1, cpuTemperatureMaximum);
      this.gpuTemperatureMaximum = Math.Max(1, gpuTemperatureMaximum);
      this.fanSpeedMaximum = Math.Max(100, fanSpeedMaximum);
      this.saveProfile = saveProfile ?? throw new ArgumentNullException(nameof(saveProfile));
      this.libraryMode = libraryMode;
      this.preview = preview;
      ValidateProfileForMachine(initialProfile, requireSafetyFloor: false);

      AutoScaleMode = AutoScaleMode.None;
      scale = StudioUi.Dpi();
      StudioUi.CaptionTheme(this);
      actionFont = StudioUi.MakeUiFont(StudioUi.FontBody, scale);
      axisFont = StudioUi.MakeUiFont(StudioUi.FontCaption, scale, false, "Segoe UI");
      hintFont = StudioUi.MakeUiFont(StudioUi.FontCaption, scale);

      pointToolTip = new ToolTip {
        AutomaticDelay = 0,
        AutoPopDelay = 2000,
        InitialDelay = 0,
        ReshowDelay = 0,
        ShowAlways = true,
        OwnerDraw = true,
        BackColor = StudioUi.Rail,
        ForeColor = StudioUi.Ink
      };
      pointToolTip.Popup += (sender, args) => {
        Size text = TextRenderer.MeasureText("100 °C   ·   10000 RPM", actionFont);
        args.ToolTipSize = new Size(text.Width + Px(22), text.Height + Px(12));
      };
      pointToolTip.Draw += (sender, args) => {
        var g = args.Graphics;
        args.DrawBackground();
        StudioUi.Begin(g, scale);
        float w = args.Bounds.Width / scale, h = args.Bounds.Height / scale;
        Color accent = args.AssociatedControl == gpuChart ? StudioUi.Violet : StudioUi.Mint;
        StudioUi.Box(g, 1, 1, w - 2, h - 2, 6, StudioUi.Rail, accent);
        StudioUi.Label(g, args.ToolTipText, 0, 0, w, h, 13, StudioUi.Ink, true, StringAlignment.Center);
      };

      Text = windowTitle;
      Icon = Properties.Resources.fan;
      StartPosition = libraryMode ? FormStartPosition.CenterParent : FormStartPosition.CenterScreen;
      FormBorderStyle = FormBorderStyle.Sizable;
      MaximizeBox = true;
      MinimizeBox = true;
      BackColor = StudioUi.Page;
      ForeColor = StudioUi.Ink;

      Rectangle work = Screen.FromPoint(System.Windows.Forms.Cursor.Position).WorkingArea;
      MinimumSize = new Size(Math.Min(Px(950), work.Width), Math.Min(Px(520), work.Height));
      Size = new Size(Math.Min(work.Width, Px(1100)), Math.Min(work.Height, Px(640)));

      var rootLayout = BuildRootLayout();

      cpuChart = CreateChart("CPU", this.cpuTemperatureMaximum);
      gpuChart = CreateChart("GPU", this.gpuTemperatureMaximum);

      rootLayout.Controls.Add(BuildChartCard(cpuChart, "CPU", StudioUi.Mint, true), 0, 1);
      rootLayout.Controls.Add(BuildChartCard(gpuChart, "GPU", StudioUi.Violet, false), 1, 1);

      Panel actions = BuildActionPanel(out Button saveButton, out Button saveAndApplyButton, out Button cancelButton, out Button loadButton);
      rootLayout.Controls.Add(actions, 0, 2);
      rootLayout.SetColumnSpan(actions, 2);

      Controls.Add(rootLayout);

      // Never bind Enter to Save in a drag-heavy curve editor (prevents accidental save-and-close).
      AcceptButton = null;
      CancelButton = cancelButton;
      primarySaveButton = saveButton;

      saveButton.Click += (sender, args) => SaveAndClose(FanCurveEditorResult.Saved);
      if (!libraryMode)
        saveAndApplyButton.Click += (sender, args) => SaveAndClose(FanCurveEditorResult.SavedAndApplied);
      cancelButton.Click += (sender, args) => {
        DialogResult = DialogResult.Cancel;
        Close();
      };
      if (!preview) loadButton.Click += LoadButton_Click;

      SetSeriesPoints(cpuChart, initialProfile.CpuPoints);
      SetSeriesPoints(gpuChart, initialProfile.GpuPoints);
      SetBaselinePoints(cpuChart, initialProfile.CpuPoints);
      SetBaselinePoints(gpuChart, initialProfile.GpuPoints);
      SyncHistoryButtons();

      livePointTimer.Tick += (s, e) => UpdateLiveOperatingPoints();
      Shown += (s, e) => SyncLivePointTimer();
      Resize += (s, e) => SyncLivePointTimer();
      VisibleChanged += (s, e) => SyncLivePointTimer();
    }

    private void SyncLivePointTimer() {
      bool want = !IsDisposed && !Disposing && Visible && WindowState != FormWindowState.Minimized;
      if (want) {
        UpdateLiveOperatingPoints();
        if (!livePointTimer.Enabled) livePointTimer.Start();
      } else if (livePointTimer.Enabled) {
        livePointTimer.Stop();
      }
    }

    private int Px(int value) { return (int)Math.Round(value * scale); }

    protected override void Dispose(bool disposing) {
      if (disposing) {
        livePointTimer.Stop();
        livePointTimer.Dispose();
      }
      base.Dispose(disposing);
      if (disposing) {
        pointToolTip?.Dispose();
        actionFont?.Dispose();
        axisFont?.Dispose();
        hintFont?.Dispose();
      }
    }

    protected override void OnFormClosing(FormClosingEventArgs e) {
      if (e.CloseReason == CloseReason.UserClosing && EditorResult == FanCurveEditorResult.Cancelled && undoStack.Count > 0) {
        if (StudioDialog.Show(this,
            "当前风扇曲线还有未保存的修改。\n\n直接关闭将放弃这些改动，确定要关闭吗？",
            "放弃未保存修改", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) {
          e.Cancel = true;
          DialogResult = DialogResult.None;
          return;
        }
      }
      base.OnFormClosing(e);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData) {
      if (keyData == Keys.Escape && draggingChart != null && draggingPoint != null) {
        CancelActiveDrag();
        return true;
      }
      if (keyData == (Keys.Control | Keys.Z)) { PerformUndo(); return true; }
      if (keyData == (Keys.Control | Keys.Y) || keyData == (Keys.Control | Keys.Shift | Keys.Z)) { PerformRedo(); return true; }
      return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override CreateParams CreateParams {
      get {
        CreateParams cp = base.CreateParams;
        cp.ExStyle |= 0x02000000; // WS_EX_COMPOSITED
        return cp;
      }
    }

    private TableLayoutPanel BuildRootLayout() {
      var rootLayout = new TableLayoutPanel {
        Size = ClientSize,
        Dock = DockStyle.Fill,
        ColumnCount = 2,
        RowCount = 3,
        Padding = new Padding(Px(24), Px(16), Px(24), Px(20)),
        BackColor = StudioUi.Page
      };

      rootLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
      rootLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
      rootLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, Px(76)));
      rootLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
      rootLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, Px(58)));

      var header = new Panel {
        Dock = DockStyle.Fill, Margin = Padding.Empty,
        AccessibleName = Text, AccessibleDescription = Strings.FanCurveInstructions
      };
      header.Resize += (sender, args) => header.Invalidate();
      header.Paint += (sender, args) => {
        var g = args.Graphics;
        StudioUi.Begin(g, scale);
        float w = header.Width / scale;
        StudioUi.Label(g, Text, 0, 0, w - (preview ? 150 : 0), 38, StudioUi.FontTitle, StudioUi.Ink, true);
        if (preview) {
          string pBadge = "只读试用 · 不写文件";
          float bw = StudioUi.BadgeWidth(g, pBadge, 180);
          StudioUi.Badge(g, pBadge, w - bw, 6, StudioUi.Mint, StudioUi.AccentText, 180);
        }
        StudioUi.Label(g, Strings.FanCurveInstructions, 0, 40, w, 24, StudioUi.FontBody, StudioUi.Muted);
      };

      rootLayout.Controls.Add(header, 0, 0);
      rootLayout.SetColumnSpan(header, 2);

      return rootLayout;
    }

    private Panel BuildChartCard(Chart chart, string name, Color accent, bool left) {
      var card = new Panel {
        Size = new Size(Px(410), Px(260)),
        Dock = DockStyle.Fill,
        Margin = left ? new Padding(0, 0, Px(8), 0) : new Padding(Px(8), 0, 0, 0),
        Padding = new Padding(Px(12), Px(52), Px(12), Px(12)),
        BackColor = StudioUi.Page
      };
      card.Resize += (sender, args) => card.Invalidate();
      card.Paint += (sender, args) => {
        var g = args.Graphics;
        StudioUi.Begin(g, scale);
        float w = card.Width / scale, h = card.Height / scale;
        if (w < 4 || h < 4) return;
        StudioUi.FluentCard(g, 1, 1, w - 2, h - 2, 8);
        StudioUi.Dot(g, accent, 24, 28, 4);
        StudioUi.Label(g, name, 35, 10, 65, 36, 17, accent, true);
        // Orange live-operating-point diamond legend + axis range on card header right
        string limits = $"0–{GetTemperatureMaximum(chart)} °C  ·  0–{fanSpeedMaximum} RPM";
        float limW = StudioUi.MeasureText(g, limits, StudioUi.FontCaption, false, "Segoe UI") + 8f;
        StudioUi.Label(g, limits, w - 18f - limW, 10, limW, 36, StudioUi.FontCaption, StudioUi.Muted, false, StringAlignment.Far, "Segoe UI");
        float legX = w - 18f - limW - 60f;
        if (legX > 105f) {
          PointF[] dia = {
            new PointF(legX + 4f, 23.5f), new PointF(legX + 8.5f, 28f),
            new PointF(legX + 4f, 32.5f), new PointF(legX - 0.5f, 28f)
          };
          using (var db = new SolidBrush(StudioUi.Warn)) g.FillPolygon(db, dia);
          StudioUi.Label(g, "实时", legX + 12f, 10, 38f, 36, StudioUi.FontCaption, StudioUi.Soft);
        }
      };
      // A zero-sized docking pass during parenting is invalid for WinForms Chart.
      chart.MinimumSize = new Size(1,1);
      card.Controls.Add(chart);
      return card;
    }

    private Panel BuildActionPanel(
        out Button saveButton,
        out Button saveAndApplyButton,
        out Button cancelButton,
        out Button loadButton) {
      var panel = new TableLayoutPanel {
        Dock = DockStyle.Fill,
        Margin = Padding.Empty,
        Padding = new Padding(0, Px(18), 0, 0),
        ColumnCount = 7, RowCount = 1,
        BackColor = StudioUi.Page
      };
      panel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
      panel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
      panel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
      panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
      panel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
      panel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
      panel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
      panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

      var primary = CreateActionButton(preview ? "保留试用修改" : Strings.FanCurveSave);
      primary.Primary = true;
      primary.Glyph = "check";
      primary.Width = Px(preview ? 142 : 104);
      saveButton = primary;
      saveAndApplyButton = CreateActionButton(Strings.FanCurveSaveAndApply);
      saveAndApplyButton.Width = Px(140);
      saveAndApplyButton.Visible = !libraryMode;
      cancelButton = CreateActionButton(Strings.FanCurveCancel);
      loadButton = CreateActionButton(Strings.FanCurveLoad);
      loadButton.Margin = Padding.Empty;
      loadButton.Visible = !preview;

      undoButton = CreateActionButton("撤销");
      undoButton.Glyph = "undo";
      undoButton.Width = Px(84);
      undoButton.Click += (s, e) => PerformUndo();

      redoButton = CreateActionButton("重做");
      redoButton.Glyph = "redo";
      redoButton.Width = Px(84);
      redoButton.Click += (s, e) => PerformRedo();

      panel.Controls.Add(loadButton, 0, 0);
      panel.Controls.Add(undoButton, 1, 0);
      panel.Controls.Add(redoButton, 2, 0);
      panel.Controls.Add(cancelButton, 4, 0);
      panel.Controls.Add(saveAndApplyButton, 5, 0);
      panel.Controls.Add(saveButton, 6, 0);
      panel.Controls.Add(new Label {
        Text = "虚线为原曲线 · 双击节点可精确输入 · Ctrl+Z 撤销 · Esc 取消拖动",
        Dock = DockStyle.Fill, Margin = new Padding(Px(12), 0, 0, 0), TextAlign = ContentAlignment.MiddleLeft,
        Font = hintFont, ForeColor = StudioUi.Muted
      }, 3, 0);

      return panel;
    }

    private StudioButton CreateActionButton(string text) {
      return new StudioButton(scale, text, null, null) {
        Width = Px(94), Height = Px(StudioUi.BtnHeight),
        Margin = new Padding(Px(10), 0, 0, 0),
        Anchor = AnchorStyles.Left
      };
    }

    private void StyleAxis(Axis axis, int maximum, int interval, string title, string labelFormat = null) {
      axis.Minimum = 0;
      axis.Maximum = maximum;
      axis.Interval = interval;
      axis.Title = title;
      if (labelFormat != null) axis.LabelStyle.Format = labelFormat;
      axis.LineColor = StudioUi.Divider;
      axis.MajorGrid.LineColor = StudioUi.GridLine;
      axis.MajorGrid.LineDashStyle = ChartDashStyle.Solid;
      axis.MajorTickMark.Enabled = false;
      axis.LabelStyle.ForeColor = StudioUi.Soft;
      axis.LabelStyle.Font = axisFont;
      axis.TitleForeColor = StudioUi.Soft;
      axis.TitleFont = actionFont;
    }

    private Chart CreateChart(string cpuOrGpu, int temperatureMaximum) {
      var chart = new Chart {
        Dock = DockStyle.Fill,
        BackColor = StudioUi.Card,
        Margin = Padding.Empty,
        AccessibleName = cpuOrGpu + " " + Strings.FanCurveEditorTitle,
        Cursor = Cursors.Cross
      };

      chart.AntiAliasing = AntiAliasingStyles.All;
      chart.TextAntiAliasingQuality = TextAntiAliasingQuality.High;

      var chartArea = new ChartArea("FanSpeedArea") { BackColor = StudioUi.Card };
      StyleAxis(chartArea.AxisX, temperatureMaximum, 10, Strings.FanCurveTemperatureAxis);
      StyleAxis(chartArea.AxisY, fanSpeedMaximum, GetFanSpeedInterval(fanSpeedMaximum), Strings.FanCurveFanSpeedAxis, "0");
      chart.ChartAreas.Add(chartArea);

      Color accent = cpuOrGpu == "CPU" ? StudioUi.Mint : StudioUi.Violet;
      var baseline = new Series(BaselineSeriesName) {
        ChartType = SeriesChartType.Line,
        BorderWidth = Math.Max(1, Px(1)),
        BorderDashStyle = ChartDashStyle.Dash,
        Color = Color.FromArgb(StudioUi.IsLight ? 95 : 105, accent),
        MarkerStyle = MarkerStyle.None
      };
      chart.Series.Add(baseline);

      var series = new Series(SeriesName) {
        ChartType = SeriesChartType.Line,
        BorderWidth = Px(2),
        Color = accent,
        MarkerStyle = MarkerStyle.Circle,
        MarkerSize = Px(10),
        MarkerColor = accent,
        MarkerBorderColor = StudioUi.Card,
        MarkerBorderWidth = Px(2)
      };
      chart.Series.Add(series);

      var liveSeries = new Series(LiveSeriesName) {
        ChartType = SeriesChartType.Point,
        Color = StudioUi.Warn,
        MarkerStyle = MarkerStyle.Diamond,
        MarkerSize = Px(11),
        MarkerColor = StudioUi.Warn,
        MarkerBorderColor = StudioUi.Card,
        MarkerBorderWidth = Px(2)
      };
      chart.Series.Add(liveSeries);

      chart.MouseDown += Chart_MouseDown;
      chart.MouseMove += Chart_MouseMove;
      chart.MouseUp += Chart_MouseUp;
      chart.MouseDoubleClick += Chart_MouseDoubleClick;
      chart.MouseCaptureChanged += (sender, args) => { if (draggingChart == chart) EndDrag(commit: true); };
      chart.MouseLeave += (sender, args) => pointToolTip.Hide(chart);

      return chart;
    }

    private static int GetFanSpeedInterval(int maximum) {
      if (maximum <= 3000) return 500;
      if (maximum <= 7000) return 1000;
      return 2000;
    }

    private void ApplyProfile(FanCurveProfile profile) {
      ValidateProfileForMachine(profile);
      PushUndoSnapshot();
      SetSeriesPoints(cpuChart, profile.CpuPoints);
      SetSeriesPoints(gpuChart, profile.GpuPoints);
      UpdateLiveOperatingPoints();
    }

    private static void SetBaselinePoints(Chart chart, IEnumerable<FanCurvePoint> points) {
      Series series = chart.Series[BaselineSeriesName];
      series.Points.Clear();
      foreach (FanCurvePoint point in points.OrderBy(item => item.Temperature))
        series.Points.Add(CreateDataPoint(point.Temperature, point.FanSpeed));
    }

    private void PushUndoSnapshot(FanCurveProfile snapshot = null) {
      undoStack.Push(snapshot ?? GetProfile());
      redoStack.Clear();
      SyncHistoryButtons();
    }

    private void SyncHistoryButtons() {
      if (undoButton != null) { undoButton.Enabled = undoStack.Count > 0; undoButton.Invalidate(); }
      if (redoButton != null) { redoButton.Enabled = redoStack.Count > 0; redoButton.Invalidate(); }
    }

    private void PerformUndo() {
      if (undoStack.Count == 0) return;
      CancelActiveDrag();
      redoStack.Push(GetProfile());
      var prev = undoStack.Pop();
      SetSeriesPoints(cpuChart, prev.CpuPoints);
      SetSeriesPoints(gpuChart, prev.GpuPoints);
      UpdateLiveOperatingPoints();
      SyncHistoryButtons();
    }

    private void PerformRedo() {
      if (redoStack.Count == 0) return;
      CancelActiveDrag();
      undoStack.Push(GetProfile());
      var next = redoStack.Pop();
      SetSeriesPoints(cpuChart, next.CpuPoints);
      SetSeriesPoints(gpuChart, next.GpuPoints);
      UpdateLiveOperatingPoints();
      SyncHistoryButtons();
    }

    private static double? EvalSeriesRpm(Series series, double temp) {
      if (series == null || series.Points.Count == 0) return null;
      var pts = series.Points;
      if (temp <= pts[0].XValue) return pts[0].YValues[0];
      if (temp >= pts[pts.Count - 1].XValue) return pts[pts.Count - 1].YValues[0];
      for (int i = 1; i < pts.Count; i++) {
        if (temp <= pts[i].XValue) {
          double t0 = pts[i - 1].XValue, t1 = pts[i].XValue;
          if (t1 <= t0) return pts[i].YValues[0];
          return pts[i - 1].YValues[0] + (pts[i].YValues[0] - pts[i - 1].YValues[0]) * (temp - t0) / (t1 - t0);
        }
      }
      return pts[pts.Count - 1].YValues[0];
    }

    private void UpdateLiveOperatingPoints() {
      if (IsDisposed || Disposing || !Visible || WindowState == FormWindowState.Minimized || LiveTempProvider == null) return;
      Tuple<double?, double?> pair = null;
      try { pair = LiveTempProvider(); } catch { }
      UpdateSingleLivePoint(cpuChart, pair?.Item1, cpuTemperatureMaximum);
      UpdateSingleLivePoint(gpuChart, pair?.Item2, gpuTemperatureMaximum);
    }

    private void UpdateSingleLivePoint(Chart chart, double? temp, int maxT) {
      Series live = chart.Series[LiveSeriesName];
      live.Points.Clear();
      if (!temp.HasValue || temp.Value <= 0) return;
      double clampedT = Math.Max(0, Math.Min(maxT, temp.Value));
      double? rpm = EvalSeriesRpm(chart.Series[SeriesName], clampedT);
      if (rpm.HasValue) live.Points.Add(CreateDataPoint((int)Math.Round(clampedT), (int)Math.Round(rpm.Value)));
    }

    private static void SetSeriesPoints(Chart chart, IEnumerable<FanCurvePoint> points) {
      Series series = chart.Series[SeriesName];
      series.Points.Clear();

      foreach (FanCurvePoint point in points.OrderBy(item => item.Temperature)) {
        series.Points.Add(CreateDataPoint(point.Temperature, point.FanSpeed));
      }

      chart.Invalidate();
    }

    private static DataPoint CreateDataPoint(int temperature, int fanSpeed) {
      var point = new DataPoint {
        XValue = temperature
      };
      point.YValues = new double[] { fanSpeed };
      return point;
    }

    private void Chart_MouseDown(object sender, MouseEventArgs e) {
      Chart chart = sender as Chart;
      if (chart == null) return;

      DataPoint point = FindPoint(chart, e.Location);

      if (e.Button == MouseButtons.Right) {
        if (point != null && chart.Series[SeriesName].Points.Count > 2) {
          PushUndoSnapshot();
          pointToolTip.Hide(chart);
          chart.Series[SeriesName].Points.Remove(point);
          UpdateLiveOperatingPoints();
          chart.Invalidate();
        }
        return;
      }

      if (e.Button != MouseButtons.Left) return;

      if (point != null) {
        StartDrag(chart, point);
        return;
      }

      double temperature;
      double fanSpeed;
      if (!TryGetChartValues(chart, e.Location, out temperature, out fanSpeed)) return;

      int roundedTemperature = Clamp((int)Math.Round(temperature), 0, GetTemperatureMaximum(chart));
      int roundedFanSpeed = Clamp(RoundFanSpeed(fanSpeed), 0, fanSpeedMaximum);

      DataPoint existingPoint = chart.Series[SeriesName].Points
          .FirstOrDefault(candidate => (int)Math.Round(candidate.XValue) == roundedTemperature);

      if (existingPoint != null) {
        StartDrag(chart, existingPoint);
        return;
      }

      PushUndoSnapshot();
      DataPoint newPoint = CreateDataPoint(roundedTemperature, roundedFanSpeed);
      InsertPointSorted(chart.Series[SeriesName].Points, newPoint);
      UpdateLiveOperatingPoints();
      chart.Invalidate();
    }

    private void Chart_MouseDoubleClick(object sender, MouseEventArgs e) {
      Chart chart = sender as Chart;
      if (chart == null || e.Button != MouseButtons.Left) return;
      DataPoint point = FindPoint(chart, e.Location);
      if (point == null) return;
      CancelActiveDrag();
      PromptEditPoint(chart, point);
    }

    private void PromptEditPoint(Chart chart, DataPoint point) {
      Series series = chart.Series[SeriesName];
      int idx = series.Points.IndexOf(point);
      if (idx < 0) return;
      int minT = idx == 0 ? 0 : (int)Math.Round(series.Points[idx - 1].XValue) + 1;
      int maxT = idx == series.Points.Count - 1 ? GetTemperatureMaximum(chart) : (int)Math.Round(series.Points[idx + 1].XValue) - 1;
      int curT = (int)Math.Round(point.XValue);
      int curR = (int)Math.Round(point.YValues[0]);

      using (var dlg = new Form {
        Text = "精确编辑曲线节点",
        FormBorderStyle = FormBorderStyle.FixedDialog,
        MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false,
        AutoScaleMode = AutoScaleMode.None, StartPosition = FormStartPosition.CenterParent,
        BackColor = StudioUi.Page, ForeColor = StudioUi.Ink,
        ClientSize = new Size(Px(360), Px(196))
      }) {
        StudioUi.CaptionTheme(dlg);
        dlg.Icon = Properties.Resources.fan;
        dlg.Paint += (s, ev) => {
          var g = ev.Graphics;
          StudioUi.Begin(g, scale);
          StudioUi.Label(g, $"温度 (°C，范围 {minT}–{maxT})", 20, 16, 150, 22, StudioUi.FontCaption, StudioUi.Muted);
          StudioUi.Label(g, $"转速 (RPM，0–{fanSpeedMaximum})", 186, 16, 154, 22, StudioUi.FontCaption, StudioUi.Muted);
          StudioUi.Label(g, "转速自动按 100 RPM 步进对齐", 20, 92, 320, 22, StudioUi.FontSmall, StudioUi.Soft);
          using (var fb = new SolidBrush(StudioUi.SurfaceAlt)) g.FillRectangle(fb, 0, 132, 360, 64);
          using (var pen = new Pen(StudioUi.Divider, StudioUi.Hair(g))) g.DrawLine(pen, 0, 132, 360, 132);
        };
        var boxT = new StudioTextBox(scale, curT.ToString()) { MaxLength = 3, BackColor = StudioUi.Page };
        boxT.SetBounds(Px(20), Px(44), Px(150), Px(36));
        var boxR = new StudioTextBox(scale, curR.ToString()) { MaxLength = 5, BackColor = StudioUi.Page };
        boxR.SetBounds(Px(186), Px(44), Px(154), Px(36));
        var ok = new StudioButton(scale, "应用", "check", () => { dlg.DialogResult = DialogResult.OK; dlg.Close(); }) { Primary = true, BackColor = StudioUi.SurfaceAlt, DialogResult = DialogResult.OK };
        ok.SetBounds(Px(170), Px(148), Px(82), Px(StudioUi.BtnHeight));
        var cancel = new StudioButton(scale, "取消", null, () => { dlg.DialogResult = DialogResult.Cancel; dlg.Close(); }) { BackColor = StudioUi.SurfaceAlt, DialogResult = DialogResult.Cancel };
        cancel.SetBounds(Px(260), Px(148), Px(80), Px(StudioUi.BtnHeight));
        dlg.Controls.AddRange(new Control[] { boxT, boxR, ok, cancel });
        dlg.AcceptButton = ok; dlg.CancelButton = cancel;
        dlg.Shown += (s, ev) => boxT.SelectAllAndFocus();
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        if (!int.TryParse(boxT.Text.Trim(), out int nextT) || !int.TryParse(boxR.Text.Trim(), out int nextR)) {
          StudioDialog.Show(this, "请输入有效的整数温度与转速。", "精确编辑节点", MessageBoxButtons.OK, MessageBoxIcon.Warning);
          return;
        }
        nextT = Clamp(nextT, minT, maxT);
        nextR = Clamp(RoundFanSpeed(nextR), 0, fanSpeedMaximum);
        if (nextT == curT && nextR == curR) return;
        PushUndoSnapshot();
        point.XValue = nextT;
        point.YValues[0] = nextR;
        UpdateLiveOperatingPoints();
        chart.Invalidate();
      }
    }

    private void Chart_MouseMove(object sender, MouseEventArgs e) {
      Chart chart = sender as Chart;
      if (chart == null) return;

      if (draggingChart == chart && draggingPoint != null) {
        DragPoint(chart, e.Location);
        ShowPointTip(chart, draggingPoint, e.Location);
        return;
      }

      DataPoint point = FindPoint(chart, e.Location);
      if (point == null) {
        pointToolTip.Hide(chart);
        chart.Cursor = Cursors.Cross;
        return;
      }

      chart.Cursor = Cursors.Hand;
      ShowPointTip(chart, point, e.Location);
    }

    private void ShowPointTip(Chart chart, DataPoint point, Point location) {
      pointToolTip.Show(
          $"{(int)Math.Round(point.XValue)} °C   ·   {(int)Math.Round(point.YValues[0])} RPM",
          chart,
          location.X + Px(14),
          location.Y - Px(43),
          800);
    }

    private void Chart_MouseUp(object sender, MouseEventArgs e) {
      EndDrag(commit: true);
    }

    private void EndDrag(bool commit) {
      if (draggingChart == null || draggingPoint == null) return;
      var chart = draggingChart;
      var pt = draggingPoint;
      var before = dragBeforeSnapshot;
      bool changed = (int)Math.Round(pt.XValue) != dragStartTemp || (int)Math.Round(pt.YValues[0]) != dragStartRpm;
      chart.Cursor = Cursors.Cross;
      draggingChart = null;
      draggingPoint = null;
      dragBeforeSnapshot = null;
      if (commit && changed && before != null) {
        PushUndoSnapshot(before);
        UpdateLiveOperatingPoints();
      }
    }

    private void CancelActiveDrag() {
      if (draggingChart == null || draggingPoint == null) return;
      var chart = draggingChart;
      draggingPoint.XValue = dragStartTemp;
      draggingPoint.YValues[0] = dragStartRpm;
      chart.Cursor = Cursors.Cross;
      draggingChart = null;
      draggingPoint = null;
      dragBeforeSnapshot = null;
      pointToolTip.Hide(chart);
      chart.Invalidate();
    }

    private void DragPoint(Chart chart, Point location) {
      double temperature;
      double fanSpeed;
      if (!TryGetChartValues(chart, location, out temperature, out fanSpeed)) return;

      int nextTemp = Clamp((int)Math.Round(temperature), dragMinTemp, dragMaxTemp);
      int nextRpm = Clamp(RoundFanSpeed(fanSpeed), 0, fanSpeedMaximum);
      if (nextTemp == dragLastTemp && nextRpm == dragLastRpm) return;

      // In-place update within neighbor bounds (zero OrderBy/Remove/Insert churn per mouse move).
      dragLastTemp = nextTemp;
      dragLastRpm = nextRpm;
      draggingPoint.XValue = nextTemp;
      draggingPoint.YValues[0] = nextRpm;
      chart.Invalidate();
    }

    private static void InsertPointSorted(DataPointCollection points, DataPoint newPoint) {
      int insertIndex = 0;
      while (insertIndex < points.Count && points[insertIndex].XValue < newPoint.XValue) {
        insertIndex++;
      }
      points.Insert(insertIndex, newPoint);
    }

    private DataPoint FindPoint(Chart chart, Point mouseLocation) {
      foreach (DataPoint point in chart.Series[SeriesName].Points) {
        double pointX = chart.ChartAreas[0].AxisX.ValueToPixelPosition(point.XValue);
        double pointY = chart.ChartAreas[0].AxisY.ValueToPixelPosition(point.YValues[0]);

        double dx = pointX - mouseLocation.X;
        double dy = pointY - mouseLocation.Y;
        double distanceSquared = dx * dx + dy * dy;

        if (distanceSquared <= Px(12) * Px(12)) {
          return point;
        }
      }

      return null;
    }

    private static bool TryGetChartValues(Chart chart, Point location, out double xValue, out double yValue) {
      xValue = 0;
      yValue = 0;

      try {
        ChartArea area = chart.ChartAreas[0];
        xValue = area.AxisX.PixelPositionToValue(location.X);
        yValue = area.AxisY.PixelPositionToValue(location.Y);

        return xValue >= area.AxisX.Minimum &&
               xValue <= area.AxisX.Maximum &&
               yValue >= area.AxisY.Minimum &&
               yValue <= area.AxisY.Maximum;
      } catch (ArgumentException) {
        return false;
      }
    }

    private void LoadButton_Click(object sender, EventArgs e) {
      using (var dialog = new OpenFileDialog {
        Filter = Strings.FanCurveFileFilter,
        InitialDirectory = AppDomain.CurrentDomain.BaseDirectory,
        CheckFileExists = true,
        Multiselect = false
      }) {
        if (dialog.ShowDialog(this) != DialogResult.OK) return;

        try {
          ApplyProfile(FanCurveProfile.Load(dialog.FileName));
        } catch (Exception ex) when (
            ex is IOException ||
            ex is UnauthorizedAccessException ||
            ex is InvalidDataException) {
          ShowError(Strings.FanCurveLoadFailed, ex);
        }
      }
    }

    private void SaveAndClose(FanCurveEditorResult result) {
      try {
        FanCurveProfile profile = GetProfile();
        ValidateProfileForMachine(profile, requireSafetyFloor: true);
        saveProfile(profile);

        EditorResult = result;
        DialogResult = DialogResult.OK;
        Close();
      } catch (Exception ex) when (
          ex is IOException ||
          ex is UnauthorizedAccessException ||
          ex is InvalidDataException) {
        ShowError(Strings.FanCurveSaveFailed, ex);
      }
    }

    private void ShowError(string message, Exception ex) {
      StudioDialog.Show(
          this,
          message + Environment.NewLine + ex.Message,
          Strings.Error,
          MessageBoxButtons.OK,
          MessageBoxIcon.Error);
    }

    private FanCurveProfile GetProfile() {
      return new FanCurveProfile(GetPoints(cpuChart), GetPoints(gpuChart));
    }

    private static List<FanCurvePoint> GetPoints(Chart chart) {
      return chart.Series[SeriesName].Points
          .Select(point => new FanCurvePoint(
              (int)Math.Round(point.XValue),
              (int)Math.Round(point.YValues[0])))
          .OrderBy(point => point.Temperature)
          .ToList();
    }

    private void ValidateProfileForMachine(FanCurveProfile profile, bool requireSafetyFloor = true) {
      if (libraryMode) {
        CurveLibrary.Validate(profile, cpuTemperatureMaximum, gpuTemperatureMaximum, fanSpeedMaximum, requireSafetyFloor);
        return;
      }
      // Legacy profiles can exceed a subsequently detected temperature limit; enforce structural + safety floor on save.
      ValidateLegacyPoints(profile.CpuPoints);
      ValidateLegacyPoints(profile.GpuPoints);
      if (requireSafetyFloor) FanCurveProfile.ValidateSafeCurve(profile);
    }

    private static void ValidateLegacyPoints(IList<FanCurvePoint> points) {
      if (points.Count < 2 ||
          points.Any(point => point.FanSpeed < 0) ||
          points.GroupBy(point => point.Temperature).Any(group => group.Count() > 1)) {
        throw new InvalidDataException(Strings.FanCurveOutOfRange);
      }
    }

    private int GetTemperatureMaximum(Chart chart) {
      return chart == cpuChart ? cpuTemperatureMaximum : gpuTemperatureMaximum;
    }

    private static int RoundFanSpeed(double fanSpeed) {
      return (int)(Math.Round(fanSpeed / 100D) * 100D);
    }

    private void StartDrag(Chart chart, DataPoint point) {
      Series series = chart.Series[SeriesName];
      int idx = series.Points.IndexOf(point);
      if (idx < 0) return;
      dragMinTemp = idx == 0 ? 0 : (int)Math.Round(series.Points[idx - 1].XValue) + 1;
      dragMaxTemp = idx == series.Points.Count - 1 ? GetTemperatureMaximum(chart) : (int)Math.Round(series.Points[idx + 1].XValue) - 1;
      dragStartTemp = dragLastTemp = (int)Math.Round(point.XValue);
      dragStartRpm = dragLastRpm = (int)Math.Round(point.YValues[0]);
      dragBeforeSnapshot = GetProfile();
      draggingChart = chart;
      draggingPoint = point;
      chart.Cursor = Cursors.SizeAll;
    }

    private static int Clamp(int value, int minimum, int maximum) {
      return Math.Max(minimum, Math.Min(maximum, value));
    }
  }
}
