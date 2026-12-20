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
    private readonly ToolTip pointToolTip;

    private Chart draggingChart;
    private DataPoint draggingPoint;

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
      ValidateProfileForMachine(initialProfile);

      AutoScaleMode = AutoScaleMode.None;
      scale = StudioUi.Dpi();
      StudioUi.CaptionTheme(this);
      actionFont = new Font("Microsoft YaHei UI", 9.75F);
      axisFont = new Font("Segoe UI", 9F);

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

      AcceptButton = saveButton;
      CancelButton = cancelButton;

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
    }

    private int Px(int value) { return (int)Math.Round(value * scale); }

    protected override void Dispose(bool disposing) {
      base.Dispose(disposing);
      if (disposing) {
        pointToolTip?.Dispose();
        actionFont?.Dispose();
        axisFont?.Dispose();
      }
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
        StudioUi.Label(g, Text, 0, 0, w, 36, 24, StudioUi.Ink, true);
        StudioUi.Label(g, Strings.FanCurveInstructions, 0, 37, w, 24, 13, StudioUi.Muted);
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
        string limits = $"0–{GetTemperatureMaximum(chart)} °C    ·    0–{fanSpeedMaximum} RPM";
        StudioUi.Label(g, limits, 100, 10, w - 120, 36, 12, StudioUi.Muted, false, StringAlignment.Far);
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
        ColumnCount = 5, RowCount = 1,
        BackColor = StudioUi.Page
      };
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

      panel.Controls.Add(loadButton, 0, 0);
      panel.Controls.Add(cancelButton, 2, 0);
      panel.Controls.Add(saveAndApplyButton, 3, 0);
      panel.Controls.Add(saveButton, 4, 0);
      if (preview) {
        panel.Controls.Add(new Label {
          Text = "试用模式  ·  不写入文件，不控制风扇",
          Dock = DockStyle.Fill, Margin = Padding.Empty, TextAlign = ContentAlignment.MiddleLeft,
          Font = actionFont, ForeColor = StudioUi.Mint
        }, 1, 0);
      }

      return panel;
    }

    private StudioButton CreateActionButton(string text) {
      return new StudioButton(scale, text, null, null) {
        Width = Px(94), Height = Px(40),
        Margin = new Padding(Px(10), 0, 0, 0),
        Anchor = AnchorStyles.Left,
        Font = actionFont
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

      chart.MouseDown += Chart_MouseDown;
      chart.MouseMove += Chart_MouseMove;
      chart.MouseUp += Chart_MouseUp;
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
      SetSeriesPoints(cpuChart, profile.CpuPoints);
      SetSeriesPoints(gpuChart, profile.GpuPoints);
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
          pointToolTip.Hide(chart);
          chart.Series[SeriesName].Points.Remove(point);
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

      DataPoint newPoint = CreateDataPoint(roundedTemperature, roundedFanSpeed);
      InsertPointSorted(chart.Series[SeriesName].Points, newPoint);
      chart.Invalidate();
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
      Chart chart = sender as Chart;
      if (chart != null) chart.Cursor = Cursors.Cross;
      draggingChart = null;
      draggingPoint = null;
    }

    private void DragPoint(Chart chart, Point location) {
      double temperature;
      double fanSpeed;
      if (!TryGetChartValues(chart, location, out temperature, out fanSpeed)) return;

      Series series = chart.Series[SeriesName];
      List<DataPoint> orderedPoints = series.Points.OrderBy(item => item.XValue).ToList();
      int pointIndex = orderedPoints.IndexOf(draggingPoint);
      if (pointIndex < 0) return;

      int minimumTemperature = pointIndex == 0
          ? 0
          : (int)Math.Round(orderedPoints[pointIndex - 1].XValue) + 1;

      int maximumTemperature = pointIndex == orderedPoints.Count - 1
          ? GetTemperatureMaximum(chart)
          : (int)Math.Round(orderedPoints[pointIndex + 1].XValue) - 1;

      draggingPoint.XValue = Clamp((int)Math.Round(temperature), minimumTemperature, maximumTemperature);
      draggingPoint.YValues[0] = Clamp(RoundFanSpeed(fanSpeed), 0, fanSpeedMaximum);

      series.Points.Remove(draggingPoint);
      InsertPointSorted(series.Points, draggingPoint);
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
        ValidateProfileForMachine(profile);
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
      MessageBox.Show(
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

    private void ValidateProfileForMachine(FanCurveProfile profile) {
      if (libraryMode) {
        CurveLibrary.Validate(profile, cpuTemperatureMaximum, gpuTemperatureMaximum, fanSpeedMaximum);
        return;
      }
      // Legacy profiles can exceed a subsequently detected temperature limit.
      ValidateLegacyPoints(profile.CpuPoints);
      ValidateLegacyPoints(profile.GpuPoints);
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
      draggingChart = chart;
      draggingPoint = point;
      chart.Cursor = Cursors.SizeAll;
    }

    private static int Clamp(int value, int minimum, int maximum) {
      return Math.Max(minimum, Math.Min(maximum, value));
    }
  }
}
