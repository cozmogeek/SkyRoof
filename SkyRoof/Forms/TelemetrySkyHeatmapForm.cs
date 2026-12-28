using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using VE3NEA;

namespace SkyRoof
{
  // polar sky heatmap of successfully decoded telemetry: hotter where the SNR was higher
  internal sealed class TelemetrySkyHeatmapForm : Form
  {
    private readonly Settings settings;
    private readonly Panel drawPanel = new();
    private readonly Panel optionsPanel = new();
    private readonly FlowLayoutPanel scaleRow = new();
    private readonly FlowLayoutPanel filterRow = new();
    private readonly Label statusLabel = new();
    private readonly ComboBox graphCombo = new();
    private readonly ComboBox scaleCombo = new();
    private readonly NumericUpDown minBox = new();
    private readonly NumericUpDown maxBox = new();
    private readonly Label graphLabel = new();
    private readonly Label scaleLabel = new();
    private readonly Label minLabel = new();
    private readonly Label maxLabel = new();
    private readonly Label minDbLabel = new();
    private readonly Label maxDbLabel = new();
    private readonly ComboBox filterCombo = new();
    private readonly NumericUpDown angleBox = new();
    private readonly Label packetsLabel = new();
    private readonly Label angleLabel = new();
    private readonly Label angleDegLabel = new();
    private List<(double AzimuthDeg, double ElevationDeg, double SnrDb, bool RotatorTracked, double? RotatorAzimuthDeg, double? RotatorElevationDeg, TelemetryHeatmapBand Band)> sourcePoints = new();
    private List<(DateTime Utc, double AzimuthDeg, double ElevationDeg, double? SnrDb, bool RotatorTracked, double? RotatorAzimuthDeg, double? RotatorElevationDeg, TelemetryHeatmapBand Band)> sourcePassPoints = new();
    private List<(double AzimuthDeg, double ElevationDeg, double SnrDb)> points = new();
    private List<(DateTime Utc, double AzimuthDeg, double ElevationDeg, double? SnrDb)> passPoints = new();
    private List<(double PhiDeg, double ThetaDeg, double SnrDb, TelemetryHeatmapBand Band)> antennaPoints = new();
    private List<(DateTime Utc, double PhiDeg, double ThetaDeg, double? SnrDb, TelemetryHeatmapBand Band)> antennaPassPoints = new();
    private string passTitle = "";
    private int visibleFrames;
    private int missingSky;
    private int missingSnr;
    private int missingRotator;
    private Bitmap? heatmap;
    private readonly Dictionary<(TelemetryHeatmapBand Band, bool Rear), Bitmap> antennaHeatmaps = new();
    private int packetCount;
    private int skippedCount;
    private bool passMode;
    private bool loadingOptions;
    private int busyDepth;
    private bool previousAppWaitCursor;
    private double scaleMin;
    private double scaleMax;

    public TelemetrySkyHeatmapForm(Settings settings)
    {
      this.settings = settings;
      Text = "Telemetry Sky Map";
      StartPosition = FormStartPosition.CenterParent;
      ShowInTaskbar = false;
      MinimizeBox = false;
      MinimumSize = new Size(720, 560);
      ClientSize = new Size(980, 760);
      Font = new Font("Segoe UI", 9F);
      AutoScaleDimensions = new SizeF(7F, 15F);
      AutoScaleMode = AutoScaleMode.Font;

      optionsPanel.Dock = DockStyle.Top;
      optionsPanel.AutoSize = true;
      optionsPanel.AutoSizeMode = AutoSizeMode.GrowAndShrink;
      optionsPanel.BackColor = Color.FromArgb(18, 24, 36);

      void StyleOptionRow(FlowLayoutPanel row)
      {
        row.Dock = DockStyle.Top;
        row.AutoSize = true;
        row.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        row.WrapContents = true;
        row.FlowDirection = FlowDirection.LeftToRight;
        row.Padding = new Padding(10, 6, 10, 6);
        row.BackColor = optionsPanel.BackColor;
      }
      StyleOptionRow(scaleRow);
      StyleOptionRow(filterRow);

      Color optionText = Color.FromArgb(210, 220, 230);
      void StyleOptionLabel(Label label, string text, Padding margin)
      {
        label.Text = text;
        label.AutoSize = true;
        label.ForeColor = optionText;
        label.Margin = margin;
        label.Anchor = AnchorStyles.Left;
      }

      StyleOptionLabel(graphLabel, "Graph", new Padding(0, 6, 8, 0));
      StyleOptionLabel(scaleLabel, "Scale", new Padding(16, 6, 8, 0));
      StyleOptionLabel(minLabel, "Min", new Padding(16, 6, 8, 0));
      StyleOptionLabel(minDbLabel, "dB", new Padding(4, 6, 0, 0));
      StyleOptionLabel(maxLabel, "Max", new Padding(16, 6, 8, 0));
      StyleOptionLabel(maxDbLabel, "dB", new Padding(4, 6, 0, 0));
      StyleOptionLabel(packetsLabel, "Packets", new Padding(0, 6, 8, 0));
      StyleOptionLabel(angleLabel, "Angle", new Padding(16, 6, 8, 0));
      StyleOptionLabel(angleDegLabel, "°", new Padding(4, 6, 0, 0));

      graphCombo.DropDownStyle = ComboBoxStyle.DropDownList;
      graphCombo.Items.AddRange(["Sky SNR", "Antenna-relative SNR"]);
      graphCombo.Width = 200;
      graphCombo.Margin = new Padding(0, 2, 0, 2);
      graphCombo.SelectedIndexChanged += (_, _) => GraphChanged();

      scaleCombo.DropDownStyle = ComboBoxStyle.DropDownList;
      scaleCombo.Items.AddRange(["Fixed", "Percentile", "Full range"]);
      scaleCombo.Width = 140;
      scaleCombo.Margin = new Padding(0, 2, 0, 2);
      scaleCombo.SelectedIndexChanged += (_, _) => ScaleOptionsChanged();

      minBox.DecimalPlaces = 1;
      minBox.Minimum = -20;
      minBox.Maximum = 60;
      minBox.Increment = 0.5M;
      minBox.Width = 88;
      minBox.Margin = new Padding(0, 2, 0, 2);
      minBox.ValueChanged += (_, _) => ScaleOptionsChanged();

      maxBox.DecimalPlaces = 1;
      maxBox.Minimum = -20;
      maxBox.Maximum = 60;
      maxBox.Increment = 0.5M;
      maxBox.Width = 88;
      maxBox.Margin = new Padding(0, 2, 0, 2);
      maxBox.ValueChanged += (_, _) => ScaleOptionsChanged();

      filterCombo.DropDownStyle = ComboBoxStyle.DropDownList;
      filterCombo.Width = 280;
      filterCombo.Margin = new Padding(0, 2, 0, 2);
      filterCombo.SelectedIndexChanged += (_, _) => PacketFilterChanged();

      angleBox.DecimalPlaces = 1;
      angleBox.Minimum = 0;
      angleBox.Maximum = 180;
      angleBox.Increment = 1;
      angleBox.Width = 72;
      angleBox.Margin = new Padding(0, 2, 0, 2);
      angleBox.ValueChanged += (_, _) => PacketFilterChanged();

      scaleRow.Controls.AddRange([
        graphLabel, graphCombo, scaleLabel, scaleCombo, minLabel, minBox, minDbLabel, maxLabel, maxBox, maxDbLabel
      ]);
      filterRow.Controls.AddRange([
        packetsLabel, filterCombo, angleLabel, angleBox, angleDegLabel
      ]);
      optionsPanel.Controls.Add(filterRow);
      optionsPanel.Controls.Add(scaleRow);
      UpdateFilterItems();

      statusLabel.Dock = DockStyle.Bottom;
      statusLabel.Height = 88;
      statusLabel.Padding = new Padding(8, 6, 8, 6);
      statusLabel.TextAlign = ContentAlignment.MiddleLeft;

      drawPanel.Dock = DockStyle.Fill;
      drawPanel.BackColor = Color.FromArgb(10, 14, 24);
      Utils.SetDoubleBuffered(drawPanel, true);
      drawPanel.Paint += DrawPanel_Paint;
      drawPanel.Resize += (_, _) => drawPanel.Invalidate();

      Controls.Add(drawPanel);
      Controls.Add(optionsPanel);
      Controls.Add(statusLabel);
      LoadScaleOptions();
    }

    private bool AntennaMode => settings.Telemetry.HeatmapGraph == TelemetryHeatmapGraph.AntennaRelative;

    private void LoadScaleOptions()
    {
      loadingOptions = true;
      try
      {
        graphCombo.SelectedIndex = settings.Telemetry.HeatmapGraph == TelemetryHeatmapGraph.AntennaRelative ? 1 : 0;
        scaleCombo.SelectedIndex = settings.Telemetry.HeatmapScale switch
        {
          TelemetryHeatmapScale.Percentile => 1,
          TelemetryHeatmapScale.FullRange => 2,
          _ => 0
        };
        minBox.Value = ClampBox(minBox, settings.Telemetry.HeatmapSnrMinDb);
        maxBox.Value = ClampBox(maxBox, settings.Telemetry.HeatmapSnrMaxDb);
        if (minBox.Value >= maxBox.Value)
        {
          minBox.Value = 0;
          maxBox.Value = 15;
        }
        if (settings.Telemetry.HeatmapRotatorTrackedOnly &&
            settings.Telemetry.HeatmapPacketFilter == TelemetryHeatmapPacketFilter.All)
          settings.Telemetry.HeatmapPacketFilter = TelemetryHeatmapPacketFilter.Tracked;
        angleBox.Value = ClampBox(angleBox, settings.Telemetry.HeatmapOffAxisDeg);
        UpdateFilterItems();
        filterCombo.SelectedIndex = settings.Telemetry.HeatmapPacketFilter switch
        {
          TelemetryHeatmapPacketFilter.Tracked => 1,
          TelemetryHeatmapPacketFilter.Untracked => 2,
          TelemetryHeatmapPacketFilter.OffAxisWithin => 3,
          TelemetryHeatmapPacketFilter.OffAxisGreater => 4,
          _ => 0
        };
        UpdateFixedInputs();
        UpdateFilterInputs();
        UpdateWindowTitle();
      }
      finally { loadingOptions = false; }
    }

    private static decimal ClampBox(NumericUpDown box, double value) =>
      Math.Clamp((decimal)value, box.Minimum, box.Maximum);

    private void UpdateFixedInputs()
    {
      bool fixedScale = scaleCombo.SelectedIndex == 0;
      minBox.Enabled = fixedScale;
      maxBox.Enabled = fixedScale;
      minLabel.Enabled = fixedScale;
      maxLabel.Enabled = fixedScale;
      minDbLabel.Enabled = fixedScale;
      maxDbLabel.Enabled = fixedScale;
    }

    private void UpdateFilterItems()
    {
      string angle = $"{angleBox.Value:0.#}";
      string[] items =
      [
        "All packets",
        "Tracked satellites only",
        "Untracked satellites only",
        $"Off-axis angle within {angle}°",
        $"Off-axis angle greater than {angle}°"
      ];
      int selected = filterCombo.SelectedIndex;
      filterCombo.Items.Clear();
      filterCombo.Items.AddRange(items);
      if (selected >= 0 && selected < items.Length) filterCombo.SelectedIndex = selected;
    }

    private void UpdateFilterInputs()
    {
      angleBox.Enabled = filterCombo.SelectedIndex is 3 or 4;
    }

    private void UpdateWindowTitle()
    {
      if (passMode)
        Text = AntennaMode ? "Pass Antenna-relative SNR" : "Pass Sky Map";
      else
        Text = AntennaMode ? "Antenna-relative SNR" : "Telemetry Sky Map";
    }

    private void GraphChanged()
    {
      if (loadingOptions) return;
      settings.Telemetry.HeatmapGraph = graphCombo.SelectedIndex == 1
        ? TelemetryHeatmapGraph.AntennaRelative
        : TelemetryHeatmapGraph.Sky;
      RunBusy(() =>
      {
        settings.SaveToFile();
        UpdateWindowTitle();
        RebuildPlot();
      });
    }

    private void ScaleOptionsChanged()
    {
      if (loadingOptions) return;
      if (minBox.Value >= maxBox.Value)
      {
        loadingOptions = true;
        try
        {
          if (minBox.Focused) maxBox.Value = Math.Min(maxBox.Maximum, minBox.Value + minBox.Increment);
          else minBox.Value = Math.Max(minBox.Minimum, maxBox.Value - maxBox.Increment);
        }
        finally { loadingOptions = false; }
      }

      settings.Telemetry.HeatmapScale = scaleCombo.SelectedIndex switch
      {
        1 => TelemetryHeatmapScale.Percentile,
        2 => TelemetryHeatmapScale.FullRange,
        _ => TelemetryHeatmapScale.Fixed
      };
      settings.Telemetry.HeatmapSnrMinDb = (double)minBox.Value;
      settings.Telemetry.HeatmapSnrMaxDb = (double)maxBox.Value;
      RunBusy(() =>
      {
        settings.SaveToFile();
        UpdateFixedInputs();
        RebuildPlot();
      });
    }

    private void PacketFilterChanged()
    {
      if (loadingOptions) return;
      settings.Telemetry.HeatmapPacketFilter = filterCombo.SelectedIndex switch
      {
        1 => TelemetryHeatmapPacketFilter.Tracked,
        2 => TelemetryHeatmapPacketFilter.Untracked,
        3 => TelemetryHeatmapPacketFilter.OffAxisWithin,
        4 => TelemetryHeatmapPacketFilter.OffAxisGreater,
        _ => TelemetryHeatmapPacketFilter.All
      };
      settings.Telemetry.HeatmapOffAxisDeg = (double)angleBox.Value;
      settings.Telemetry.HeatmapRotatorTrackedOnly = false;
      RunBusy(() =>
      {
        settings.SaveToFile();
        loadingOptions = true;
        try { UpdateFilterItems(); }
        finally { loadingOptions = false; }
        UpdateFilterInputs();
        RebuildPlot();
      });
    }

    private void RunBusy(Action action)
    {
      busyDepth++;
      if (busyDepth == 1)
      {
        previousAppWaitCursor = Application.UseWaitCursor;
        UseWaitCursor = true;
        Application.UseWaitCursor = true;
        Cursor.Current = Cursors.WaitCursor;
        if (IsHandleCreated) Update();
      }
      try
      {
        action();
        if (IsHandleCreated)
        {
          drawPanel.Update();
          Update();
        }
      }
      finally
      {
        busyDepth--;
        if (busyDepth == 0)
        {
          UseWaitCursor = false;
          Application.UseWaitCursor = previousAppWaitCursor;
          Cursor.Current = previousAppWaitCursor ? Cursors.WaitCursor : Cursors.Default;
        }
      }
    }

    public void ShowPoints(
      IReadOnlyList<(double AzimuthDeg, double ElevationDeg, double SnrDb, bool RotatorTracked, double? RotatorAzimuthDeg, double? RotatorElevationDeg, TelemetryHeatmapBand Band)> skyPoints,
      int visibleFrames, int missingSky, int missingSnr)
    {
      passMode = false;
      sourcePoints = skyPoints.ToList();
      sourcePassPoints.Clear();
      this.visibleFrames = visibleFrames;
      this.missingSky = missingSky;
      this.missingSnr = missingSnr;
      RunBusy(() =>
      {
        LoadScaleOptions();
        RebuildPlot();
      });
    }

    public void ShowPassTrack(string passTitle,
      IReadOnlyList<(DateTime Utc, double AzimuthDeg, double ElevationDeg, double? SnrDb, bool RotatorTracked, double? RotatorAzimuthDeg, double? RotatorElevationDeg, TelemetryHeatmapBand Band)> skyPoints,
      int missingSky)
    {
      passMode = true;
      this.passTitle = passTitle;
      sourcePassPoints = skyPoints.ToList();
      sourcePoints.Clear();
      this.missingSky = missingSky;
      RunBusy(() =>
      {
        LoadScaleOptions();
        RebuildPlot();
      });
    }

    private void RebuildPlot()
    {
      missingRotator = 0;
      if (AntennaMode) RebuildAntennaPlot();
      else RebuildSkyPlot();
      drawPanel.Invalidate();
    }

    private void RebuildSkyPlot()
    {
      antennaPoints.Clear();
      antennaPassPoints.Clear();
      ClearAntennaHeatmaps();
      if (passMode)
      {
        passPoints = sourcePassPoints
          .Where(p => PacketMatches(p.RotatorTracked, p.AzimuthDeg, p.ElevationDeg, p.RotatorAzimuthDeg, p.RotatorElevationDeg))
          .Select(p => (p.Utc, p.AzimuthDeg, p.ElevationDeg, p.SnrDb))
          .ToList();
        points.Clear();
        packetCount = passPoints.Count;
        skippedCount = missingSky;
        ApplyScale();
        heatmap?.Dispose();
        heatmap = null;
        int shownMissingSnr = passPoints.Count(p => p.SnrDb == null);
        statusLabel.Text = packetCount == 0
          ? $"{passTitle}: no {FilterNoun()} in this pass have a saved sky position."
          : $"{passTitle}: {packetCount} {FilterNoun()}, colored by SNR" +
            SnrRangeText() +
            ". Arrows show the direction of travel." +
            (skippedCount > 0 && FilterIsAll() ? $" {skippedCount} frames had no sky position." : "") +
            (shownMissingSnr > 0 ? $" {shownMissingSnr} packets had no SNR." : "");
      }
      else
      {
        points = sourcePoints
          .Where(p => PacketMatches(p.RotatorTracked, p.AzimuthDeg, p.ElevationDeg, p.RotatorAzimuthDeg, p.RotatorElevationDeg))
          .Select(p => (p.AzimuthDeg, p.ElevationDeg, p.SnrDb))
          .ToList();
        passPoints.Clear();
        packetCount = points.Count;
        skippedCount = missingSky;
        ApplyScale();
        heatmap?.Dispose();
        heatmap = packetCount > 0 ? BuildHeatmap(points) : null;
        statusLabel.Text = packetCount == 0
          ? (FilterIsAll()
            ? EmptySkyMessage(visibleFrames, missingSky, missingSnr)
            : $"No {FilterNoun()} in the current view have a saved sky position and SNR.")
          : $"{packetCount} successful {FilterNoun()} from the visible telemetry, colored by SNR" +
            SnrRangeText() +
            (FilterIsAll() && missingSky > 0 ? $"; {missingSky} visible frames had no sky position" : "") +
            (FilterIsAll() && missingSnr > 0 ? $"; {missingSnr} had no SNR" : "") +
            $". {visibleFrames} frames are in the current view.";
      }
    }

    private void RebuildAntennaPlot()
    {
      points.Clear();
      passPoints.Clear();
      heatmap?.Dispose();
      heatmap = null;
      ClearAntennaHeatmaps();

      if (passMode)
      {
        antennaPassPoints = new();
        foreach (var p in sourcePassPoints)
        {
          if (!PacketMatches(p.RotatorTracked, p.AzimuthDeg, p.ElevationDeg, p.RotatorAzimuthDeg, p.RotatorElevationDeg))
            continue;
          if (!TryAntennaAngles(p.AzimuthDeg, p.ElevationDeg, p.RotatorAzimuthDeg, p.RotatorElevationDeg,
                out double theta, out double phi))
          {
            missingRotator++;
            continue;
          }
          antennaPassPoints.Add((p.Utc, phi, theta, p.SnrDb, p.Band));
        }
        antennaPoints.Clear();
        packetCount = antennaPassPoints.Count;
        skippedCount = missingSky;
        ApplyScale();
        int shownMissingSnr = antennaPassPoints.Count(p => p.SnrDb == null);
        statusLabel.Text = packetCount == 0
          ? $"{passTitle}: no {FilterNoun()} in this pass have a saved sky position and antenna pointing."
          : $"{passTitle}: {packetCount} {FilterNoun()} in antenna coordinates, colored by SNR" +
            SnrRangeText() +
            ". Front is 0–90° off boresight; rear is 90–180°. 2 m and 70 cm are drawn separately. Arrows show the direction of travel." +
            (skippedCount > 0 && FilterIsAll() ? $" {skippedCount} frames had no sky position." : "") +
            (missingRotator > 0 ? $" {missingRotator} packets had no antenna pointing." : "") +
            (shownMissingSnr > 0 ? $" {shownMissingSnr} packets had no SNR." : "");
      }
      else
      {
        antennaPoints = new();
        foreach (var p in sourcePoints)
        {
          if (!PacketMatches(p.RotatorTracked, p.AzimuthDeg, p.ElevationDeg, p.RotatorAzimuthDeg, p.RotatorElevationDeg))
            continue;
          if (!TryAntennaAngles(p.AzimuthDeg, p.ElevationDeg, p.RotatorAzimuthDeg, p.RotatorElevationDeg,
                out double theta, out double phi))
          {
            missingRotator++;
            continue;
          }
          antennaPoints.Add((phi, theta, p.SnrDb, p.Band));
        }
        antennaPassPoints.Clear();
        packetCount = antennaPoints.Count;
        skippedCount = missingSky;
        ApplyScale();
        foreach (var band in AntennaBands())
        {
          antennaHeatmaps[(band, false)] = BuildAntennaHeatmap(antennaPoints, band, rear: false);
          antennaHeatmaps[(band, true)] = BuildAntennaHeatmap(antennaPoints, band, rear: true);
        }
        statusLabel.Text = packetCount == 0
          ? EmptyAntennaMessage()
          : $"{packetCount} successful {FilterNoun()} in antenna coordinates, colored by SNR" +
            SnrRangeText() +
            ". Front maps cover 0–90° off boresight; rear maps cover 90–180°. 2 m and 70 cm are drawn separately" +
            (FilterIsAll() && missingSky > 0 ? $"; {missingSky} visible frames had no sky position" : "") +
            (FilterIsAll() && missingSnr > 0 ? $"; {missingSnr} had no SNR" : "") +
            (missingRotator > 0 ? $"; {missingRotator} had no antenna pointing" : "") +
            $". {visibleFrames} frames are in the current view.";
      }
    }

    private string EmptyAntennaMessage()
    {
      if (!FilterIsAll())
        return $"No {FilterNoun()} in the current view have a saved sky position, antenna pointing, and SNR.";
      if (visibleFrames == 0)
        return "No frames are in the current view.";
      if (missingRotator > 0 && missingSky == 0 && missingSnr == 0)
        return "Successful frames in this view have no saved antenna pointing.";
      return EmptySkyMessage(visibleFrames, missingSky, missingSnr);
    }

    private void ClearAntennaHeatmaps()
    {
      foreach (var bmp in antennaHeatmaps.Values) bmp.Dispose();
      antennaHeatmaps.Clear();
    }

    private bool FilterIsAll() => settings.Telemetry.HeatmapPacketFilter == TelemetryHeatmapPacketFilter.All;

    private string FilterNoun() => settings.Telemetry.HeatmapPacketFilter switch
    {
      TelemetryHeatmapPacketFilter.Tracked => "tracked-satellite packets",
      TelemetryHeatmapPacketFilter.Untracked => "untracked-satellite packets",
      TelemetryHeatmapPacketFilter.OffAxisWithin => $"packets within {settings.Telemetry.HeatmapOffAxisDeg:0.#}° of boresight",
      TelemetryHeatmapPacketFilter.OffAxisGreater => $"packets more than {settings.Telemetry.HeatmapOffAxisDeg:0.#}° off boresight",
      _ => "packets"
    };

    private bool PacketMatches(bool tracked, double satAz, double satEl, double? rotAz, double? rotEl) =>
      settings.Telemetry.HeatmapPacketFilter switch
      {
        TelemetryHeatmapPacketFilter.Tracked => tracked,
        TelemetryHeatmapPacketFilter.Untracked => !tracked,
        TelemetryHeatmapPacketFilter.OffAxisWithin =>
          OffAxisDeg(satAz, satEl, rotAz, rotEl) is double within && within <= settings.Telemetry.HeatmapOffAxisDeg,
        TelemetryHeatmapPacketFilter.OffAxisGreater =>
          OffAxisDeg(satAz, satEl, rotAz, rotEl) is double greater && greater > settings.Telemetry.HeatmapOffAxisDeg,
        _ => true
      };

    private static double? OffAxisDeg(double satAz, double satEl, double? rotAz, double? rotEl)
    {
      if (!TryAntennaAngles(satAz, satEl, rotAz, rotEl, out double theta, out _)) return null;
      return theta;
    }

    // satellite az/el as a unit vector, rotated into the antenna frame: Forward along the boom,
    // Right horizontal, Up perpendicular to the boom. θ is the off-boresight angle, φ the roll around it
    private static bool TryAntennaAngles(
      double satAz, double satEl, double? rotAz, double? rotEl, out double thetaDeg, out double phiDeg)
    {
      thetaDeg = 0;
      phiDeg = 0;
      if (rotAz is not double antennaAz || rotEl is not double antennaEl) return false;

      double az1 = satAz * Math.PI / 180;
      double el1 = satEl * Math.PI / 180;
      double sx = Math.Cos(el1) * Math.Sin(az1);
      double sy = Math.Cos(el1) * Math.Cos(az1);
      double sz = Math.Sin(el1);

      double az2 = antennaAz * Math.PI / 180;
      double el2 = antennaEl * Math.PI / 180;
      double fx = Math.Cos(el2) * Math.Sin(az2);
      double fy = Math.Cos(el2) * Math.Cos(az2);
      double fz = Math.Sin(el2);
      double rx = Math.Cos(az2);
      double ry = -Math.Sin(az2);
      double rz = 0;
      double ux = ry * fz - rz * fy;
      double uy = rz * fx - rx * fz;
      double uz = rx * fy - ry * fx;

      double forward = sx * fx + sy * fy + sz * fz;
      double right = sx * rx + sy * ry + sz * rz;
      double up = sx * ux + sy * uy + sz * uz;
      thetaDeg = Math.Atan2(Math.Sqrt(right * right + up * up), forward) * 180 / Math.PI;
      phiDeg = Math.Atan2(right, up) * 180 / Math.PI;
      if (phiDeg < 0) phiDeg += 360;
      return true;
    }

    private static string EmptySkyMessage(int visibleFrames, int missingSky, int missingSnr)
    {
      if (visibleFrames == 0)
        return "No frames are in the current view.";
      if (missingSky == 0 && missingSnr == 0)
        return "None of the visible frames decoded successfully.";
      if (missingSnr == 0)
        return "Successful frames in this view have no saved azimuth and elevation.";
      if (missingSky == 0)
        return "Successful frames in this view have no SNR.";
      return "Successful frames in this view are missing a sky position or SNR.";
    }

    private void ApplyScale()
    {
      var values = CurrentSnrs();
      switch (settings.Telemetry.HeatmapScale)
      {
        case TelemetryHeatmapScale.Percentile when values.Count > 0:
          scaleMin = Percentile(values, 0.05);
          scaleMax = Percentile(values, 0.95);
          break;
        case TelemetryHeatmapScale.FullRange when values.Count > 0:
          scaleMin = values.Min();
          scaleMax = values.Max();
          break;
        default:
          scaleMin = settings.Telemetry.HeatmapSnrMinDb;
          scaleMax = settings.Telemetry.HeatmapSnrMaxDb;
          break;
      }
      if (scaleMax <= scaleMin) scaleMax = scaleMin + 0.1;
    }

    private List<double> CurrentSnrs() => AntennaMode
      ? (passMode
        ? antennaPassPoints.Where(p => p.SnrDb is double).Select(p => p.SnrDb!.Value).OrderBy(v => v).ToList()
        : antennaPoints.Select(p => p.SnrDb).OrderBy(v => v).ToList())
      : (passMode
        ? passPoints.Where(p => p.SnrDb is double).Select(p => p.SnrDb!.Value).OrderBy(v => v).ToList()
        : points.Select(p => p.SnrDb).OrderBy(v => v).ToList());

    private static double Percentile(List<double> sorted, double percentile)
    {
      if (sorted.Count == 1) return sorted[0];
      double index = percentile * (sorted.Count - 1);
      int lo = (int)Math.Floor(index);
      int hi = Math.Min(sorted.Count - 1, lo + 1);
      double frac = index - lo;
      return sorted[lo] + (sorted[hi] - sorted[lo]) * frac;
    }

    private string SnrRangeText()
    {
      var values = CurrentSnrs();
      if (values.Count == 0) return "";
      double lo = values[0];
      double hi = values[^1];
      return hi > lo ? $" ({lo:F1} to {hi:F1} dB)" : $" ({lo:F1} dB)";
    }

    private float SnrT(double snr)
    {
      if (snr <= scaleMin) return 0.15f;
      if (snr >= scaleMax) return 1;
      return 0.15f + 0.85f * (float)((snr - scaleMin) / (scaleMax - scaleMin));
    }

    protected override void Dispose(bool disposing)
    {
      if (disposing)
      {
        heatmap?.Dispose();
        ClearAntennaHeatmaps();
      }
      base.Dispose(disposing);
    }

    private void DrawPanel_Paint(object? sender, PaintEventArgs e)
    {
      var g = e.Graphics;
      g.SmoothingMode = SmoothingMode.AntiAlias;
      g.Clear(drawPanel.BackColor);
      if (AntennaMode) DrawAntennaMaps(g);
      else DrawSkyMap(g);
    }

    private void DrawSkyMap(Graphics g)
    {
      var sizeN = g.MeasureString("N", Font);
      var legendLabel = g.MeasureString($"{scaleMax:F1} dB", Font);
      float legendBar = 28;
      float legendWidth = Math.Max(legendBar,
        Math.Max(legendLabel.Width, g.MeasureString($"{scaleMin:F1} dB", Font).Width));
      float pad = 16;
      float labelBand = Math.Max(sizeN.Height, legendLabel.Height) + 6;
      float radius = Math.Min(
        (drawPanel.Width - legendWidth - pad * 3 - sizeN.Width * 2) / 2,
        (drawPanel.Height - pad * 2 - labelBand * 2) / 2);
      if (radius < 20) return;

      var center = new PointF(
        pad + sizeN.Width + radius,
        drawPanel.Height / 2f);
      var disk = new RectangleF(center.X - radius, center.Y - radius, radius * 2, radius * 2);

      using (var sky = new SolidBrush(Color.FromArgb(16, 22, 38)))
        g.FillEllipse(sky, disk);

      using var ringPen = new Pen(Color.FromArgb(160, 190, 210), 1);
      void DrawSkyGrid()
      {
        g.DrawEllipse(ringPen, disk);
        for (int el = 30; el <= 60; el += 30)
        {
          float r = radius * (1 - el / 90f);
          g.DrawEllipse(ringPen, center.X - r, center.Y - r, r * 2, r * 2);
        }
        g.DrawLine(ringPen, center.X - radius, center.Y, center.X + radius, center.Y);
        g.DrawLine(ringPen, center.X, center.Y - radius, center.X, center.Y + radius);
      }

      if (passMode)
      {
        DrawSkyGrid();
        g.SetClip(disk);
        DrawPassPackets(g, center, radius, passPoints.Select(p =>
          (SkyToXY(center, radius, p.AzimuthDeg, p.ElevationDeg), p.SnrDb)).ToList());
        g.ResetClip();
      }
      else
      {
        if (heatmap != null)
        {
          g.SetClip(disk);
          g.DrawImage(heatmap, disk);
          g.ResetClip();
        }
        DrawSkyGrid();
      }

      using var labelBrush = new SolidBrush(Color.FromArgb(210, 220, 230));
      g.DrawString("N", Font, labelBrush, center.X - sizeN.Width / 2, center.Y - radius - sizeN.Height - 2);
      g.DrawString("S", Font, labelBrush, center.X - sizeN.Width / 2, center.Y + radius + 2);
      g.DrawString("E", Font, labelBrush, center.X + radius + 4, center.Y - sizeN.Height / 2);
      g.DrawString("W", Font, labelBrush, center.X - radius - sizeN.Width - 4, center.Y - sizeN.Height / 2);

      float legendX = drawPanel.Width - legendWidth - pad;
      DrawLegend(g, legendX + (legendWidth - legendBar) / 2, center.Y - radius, legendBar, radius * 2, legendX, legendWidth);
    }

    private void DrawAntennaMaps(Graphics g)
    {
      var bands = AntennaBands();
      var upSize = g.MeasureString("Up", Font);
      float sideLabel = Math.Max(
        Math.Max(g.MeasureString("Right", Font).Width, g.MeasureString("Left", Font).Width),
        Math.Max(g.MeasureString("Down", Font).Width, upSize.Width));
      var legendLabel = g.MeasureString($"{scaleMax:F1} dB", Font);
      float legendBar = 28;
      float legendWidth = Math.Max(legendBar,
        Math.Max(legendLabel.Width, g.MeasureString($"{scaleMin:F1} dB", Font).Width));
      float pad = 16;
      float bandLabelWidth = Math.Max(g.MeasureString("70 cm", Font).Width, g.MeasureString("Unknown band", Font).Width) + 8;
      float titleBand = g.MeasureString("Front 0–90°", Font).Height + 6;
      float labelBand = upSize.Height + 6;
      float cellW = (drawPanel.Width - legendWidth - pad * 3 - bandLabelWidth) / 2f;
      float cellH = (drawPanel.Height - pad * 2) / Math.Max(1, bands.Count);
      float radius = Math.Min(
        (cellW - sideLabel * 2 - 8) / 2f,
        (cellH - titleBand - labelBand * 2) / 2f);
      if (radius < 16) return;

      using var labelBrush = new SolidBrush(Color.FromArgb(210, 220, 230));
      using var ringPen = new Pen(Color.FromArgb(160, 190, 210), 1);
      using var sky = new SolidBrush(Color.FromArgb(16, 22, 38));

      for (int row = 0; row < bands.Count; row++)
      {
        var band = bands[row];
        float rowTop = pad + row * cellH;
        g.DrawString(BandLabel(band), Font, labelBrush, pad, rowTop + cellH / 2f - upSize.Height / 2f);

        for (int col = 0; col < 2; col++)
        {
          bool rear = col == 1;
          float cellLeft = pad + bandLabelWidth + col * cellW;
          var center = new PointF(
            cellLeft + cellW / 2f,
            rowTop + titleBand + labelBand + radius);
          var disk = new RectangleF(center.X - radius, center.Y - radius, radius * 2, radius * 2);
          string title = rear ? "Rear 90–180°" : "Front 0–90°";
          var titleSize = g.MeasureString(title, Font);
          g.DrawString(title, Font, labelBrush, center.X - titleSize.Width / 2, rowTop + 2);

          g.FillEllipse(sky, disk);
          if (!passMode && antennaHeatmaps.TryGetValue((band, rear), out var bmp))
          {
            g.SetClip(disk);
            g.DrawImage(bmp, disk);
            g.ResetClip();
          }

          g.DrawEllipse(ringPen, disk);
          for (int step = 30; step <= 60; step += 30)
          {
            float r = radius * (1 - step / 90f);
            g.DrawEllipse(ringPen, center.X - r, center.Y - r, r * 2, r * 2);
          }
          g.DrawLine(ringPen, center.X - radius, center.Y, center.X + radius, center.Y);
          g.DrawLine(ringPen, center.X, center.Y - radius, center.X, center.Y + radius);

          if (passMode)
          {
            g.SetClip(disk);
            DrawAntennaPassPackets(g, center, radius, band, rear);
            g.ResetClip();
          }

          g.DrawString("Up", Font, labelBrush, center.X - upSize.Width / 2, center.Y - radius - upSize.Height - 2);
          var downSize = g.MeasureString("Down", Font);
          g.DrawString("Down", Font, labelBrush, center.X - downSize.Width / 2, center.Y + radius + 2);
          var rightSize = g.MeasureString("Right", Font);
          g.DrawString("Right", Font, labelBrush, center.X + radius + 4, center.Y - rightSize.Height / 2);
          var leftSize = g.MeasureString("Left", Font);
          g.DrawString("Left", Font, labelBrush, center.X - radius - leftSize.Width - 4, center.Y - leftSize.Height / 2);
        }
      }

      float legendX = drawPanel.Width - legendWidth - pad;
      float legendH = Math.Min(drawPanel.Height - pad * 2 - labelBand * 2, Math.Max(80, radius * 2));
      float legendY = (drawPanel.Height - legendH) / 2f;
      DrawLegend(g, legendX + (legendWidth - legendBar) / 2, legendY, legendBar, legendH, legendX, legendWidth);
    }

    private List<TelemetryHeatmapBand> AntennaBands()
    {
      var present = passMode
        ? antennaPassPoints.Select(p => p.Band).ToHashSet()
        : antennaPoints.Select(p => p.Band).ToHashSet();
      var bands = new List<TelemetryHeatmapBand>
      {
        TelemetryHeatmapBand.TwoMeter,
        TelemetryHeatmapBand.SeventyCm
      };
      if (present.Contains(TelemetryHeatmapBand.Other)) bands.Add(TelemetryHeatmapBand.Other);
      if (present.Contains(TelemetryHeatmapBand.Unknown)) bands.Add(TelemetryHeatmapBand.Unknown);
      return bands;
    }

    private static string BandLabel(TelemetryHeatmapBand band) => band switch
    {
      TelemetryHeatmapBand.TwoMeter => "2 m",
      TelemetryHeatmapBand.SeventyCm => "70 cm",
      TelemetryHeatmapBand.Other => "Other",
      _ => "Unknown band"
    };

    private static bool InHemisphere(double thetaDeg, bool rear) => rear ? thetaDeg > 90 : thetaDeg <= 90;

    private void DrawPassPackets(Graphics g, PointF center, float radius,
      List<(PointF Xy, double? SnrDb)> plotted)
    {
      if (plotted.Count == 0) return;

      var xy = plotted.Select(p => p.Xy).ToArray();
      float dot = Math.Max(9f, radius / 28f);

      if (xy.Length > 1)
      {
        using var track = new Pen(Color.FromArgb(90, 220, 230, 240), 1.2f);
        g.DrawLines(track, xy);
        DrawTrackArrows(g, xy, dot);
      }

      DrawPassMarker(g, xy[0], Color.Lime, "start", dot);
      if (xy.Length > 1) DrawPassMarker(g, xy[^1], Color.OrangeRed, "end", dot);
      DrawPassDots(g, plotted, dot);
    }

    private void DrawAntennaPassPackets(Graphics g, PointF center, float radius,
      TelemetryHeatmapBand band, bool rear)
    {
      var bandPoints = antennaPassPoints.Where(p => p.Band == band).ToList();
      if (bandPoints.Count == 0) return;

      float dot = Math.Max(9f, radius / 28f);
      using var track = new Pen(Color.FromArgb(90, 220, 230, 240), 1.2f);
      var segment = new List<PointF>();
      void FlushSegment()
      {
        if (segment.Count > 1)
        {
          var xy = segment.ToArray();
          g.DrawLines(track, xy);
          DrawTrackArrows(g, xy, dot);
        }
        segment.Clear();
      }

      var plotted = new List<(PointF Xy, double? SnrDb)>();
      foreach (var point in bandPoints)
      {
        if (!InHemisphere(point.ThetaDeg, rear))
        {
          FlushSegment();
          continue;
        }
        var xy = AntennaToXY(center, radius, point.ThetaDeg, point.PhiDeg, rear);
        segment.Add(xy);
        plotted.Add((xy, point.SnrDb));
      }
      FlushSegment();
      if (plotted.Count == 0) return;

      if (InHemisphere(bandPoints[0].ThetaDeg, rear))
        DrawPassMarker(g, AntennaToXY(center, radius, bandPoints[0].ThetaDeg, bandPoints[0].PhiDeg, rear),
          Color.Lime, "start", dot);
      if (bandPoints.Count > 1 && InHemisphere(bandPoints[^1].ThetaDeg, rear))
        DrawPassMarker(g, AntennaToXY(center, radius, bandPoints[^1].ThetaDeg, bandPoints[^1].PhiDeg, rear),
          Color.OrangeRed, "end", dot);
      DrawPassDots(g, plotted, dot);
    }

    private void DrawPassDots(Graphics g, List<(PointF Xy, double? SnrDb)> plotted, float dot)
    {
      using var outline = new Pen(Color.FromArgb(220, 8, 10, 16), 1.2f);
      for (int i = 0; i < plotted.Count; i++)
      {
        Color color = plotted[i].SnrDb is double snr
          ? Color.FromArgb(255, HeatColor(SnrT(snr)))
          : Color.FromArgb(255, 160, 160, 160);
        using var brush = new SolidBrush(color);
        g.FillEllipse(brush, plotted[i].Xy.X - dot / 2, plotted[i].Xy.Y - dot / 2, dot, dot);
        g.DrawEllipse(outline, plotted[i].Xy.X - dot / 2, plotted[i].Xy.Y - dot / 2, dot, dot);
      }
    }

    private void DrawTrackArrows(Graphics g, PointF[] xy, float dot)
    {
      int step = Math.Max(1, xy.Length / 8);
      using var brush = new SolidBrush(Color.FromArgb(230, 240, 240, 240));
      float clear = dot * 0.7f + 6f;
      for (int i = step; i < xy.Length; i += step)
      {
        float dx = xy[i].X - xy[i - 1].X;
        float dy = xy[i].Y - xy[i - 1].Y;
        float len = MathF.Sqrt(dx * dx + dy * dy);
        if (len < clear * 2) continue;
        dx /= len;
        dy /= len;
        var tip = new PointF(
          (xy[i].X + xy[i - 1].X) / 2 + dx * 4,
          (xy[i].Y + xy[i - 1].Y) / 2 + dy * 4);
        var left = new PointF(tip.X - dx * 9 - dy * 4.5f, tip.Y - dy * 9 + dx * 4.5f);
        var right = new PointF(tip.X - dx * 9 + dy * 4.5f, tip.Y - dy * 9 - dx * 4.5f);
        g.FillPolygon(brush, [tip, left, right]);
      }
    }

    private void DrawPassMarker(Graphics g, PointF point, Color color, string label, float dot)
    {
      float ring = dot + 8f;
      using var pen = new Pen(color, 2);
      g.DrawEllipse(pen, point.X - ring / 2, point.Y - ring / 2, ring, ring);
      using var brush = new SolidBrush(color);
      g.DrawString(label, Font, brush, point.X + ring / 2 + 2, point.Y - 8);
    }

    private static PointF SkyToXY(PointF center, float radius, double azimuthDeg, double elevationDeg)
    {
      double az = azimuthDeg % 360;
      if (az < 0) az += 360;
      double el = Math.Clamp(elevationDeg, 0, 90);
      double ro = 1 - el / 90;
      double phi = Math.PI / 2 - az * Math.PI / 180;
      return new PointF(
        center.X + (float)(radius * ro * Math.Cos(phi)),
        center.Y - (float)(radius * ro * Math.Sin(phi)));
    }

    // φ = 0 is Up, φ = 90° is Right. Front maps put boresight at the center; rear maps put the
    // back axis at the center so the rear pattern is not stretched around the rim
    private static PointF AntennaToXY(PointF center, float radius, double thetaDeg, double phiDeg, bool rear)
    {
      double mappedEl = rear ? thetaDeg - 90 : 90 - thetaDeg;
      return SkyToXY(center, radius, phiDeg, mappedEl);
    }

    private void DrawLegend(Graphics g, float x, float y, float width, float height, float labelX, float labelWidth)
    {
      using var bmp = new Bitmap(1, 64);
      for (int i = 0; i < 64; i++)
        bmp.SetPixel(0, 63 - i, HeatColor(0.15f + 0.85f * i / 63f));
      g.DrawImage(bmp, x, y, width, height);
      using var pen = new Pen(Color.FromArgb(160, 190, 210));
      g.DrawRectangle(pen, x, y, width, height);
      using var brush = new SolidBrush(Color.FromArgb(210, 220, 230));
      string high = $"{scaleMax:F1} dB";
      string low = $"{scaleMin:F1} dB";
      var highSize = g.MeasureString(high, Font);
      var lowSize = g.MeasureString(low, Font);
      g.DrawString(high, Font, brush, labelX + labelWidth / 2 - highSize.Width / 2, y - highSize.Height - 4);
      g.DrawString(low, Font, brush, labelX + labelWidth / 2 - lowSize.Width / 2, y + height + 4);
    }

    private Bitmap BuildHeatmap(List<(double AzimuthDeg, double ElevationDeg, double SnrDb)> skyPoints)
    {
      const int azBins = 72;
      const int elBins = 36;
      var snrSum = new float[azBins, elBins];
      var counts = new float[azBins, elBins];
      foreach (var point in skyPoints)
      {
        double az = point.AzimuthDeg % 360;
        if (az < 0) az += 360;
        double el = Math.Clamp(point.ElevationDeg, 0, 89.999);
        int ia = Math.Min(azBins - 1, (int)(az / 360 * azBins));
        int ie = Math.Min(elBins - 1, (int)(el / 90 * elBins));
        snrSum[ia, ie] += (float)point.SnrDb;
        counts[ia, ie]++;
      }

      return RasterizeHeatmap(snrSum, counts);
    }

    private Bitmap BuildAntennaHeatmap(
      List<(double PhiDeg, double ThetaDeg, double SnrDb, TelemetryHeatmapBand Band)> antennaPts,
      TelemetryHeatmapBand band, bool rear)
    {
      var mapped = antennaPts
        .Where(p => p.Band == band && InHemisphere(p.ThetaDeg, rear))
        .Select(p => (AzimuthDeg: p.PhiDeg, ElevationDeg: rear ? p.ThetaDeg - 90 : 90 - p.ThetaDeg, p.SnrDb))
        .ToList();
      return BuildHeatmap(mapped);
    }

    private Bitmap RasterizeHeatmap(float[,] snrSum, float[,] counts)
    {
      snrSum = Blur(snrSum);
      counts = Blur(counts);

      const int size = 360;
      var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
      float radius = size / 2f;
      for (int y = 0; y < size; y++)
      {
        for (int x = 0; x < size; x++)
        {
          float dx = x + 0.5f - radius;
          float dy = radius - (y + 0.5f);
          float ro = MathF.Sqrt(dx * dx + dy * dy) / radius;
          if (ro > 1)
          {
            bmp.SetPixel(x, y, Color.Transparent);
            continue;
          }

          double el = (1 - ro) * 90;
          double az = Math.Atan2(dx, dy) * 180 / Math.PI;
          if (az < 0) az += 360;
          float count = Sample(counts, az, el);
          if (count < 0.02f)
          {
            bmp.SetPixel(x, y, Color.FromArgb(0, 16, 22, 38));
            continue;
          }
          float meanSnr = Sample(snrSum, az, el) / count;
          bmp.SetPixel(x, y, HeatColor(SnrT(meanSnr)));
        }
      }
      return bmp;
    }

    private static float[,] Blur(float[,] bins)
    {
      int azBins = bins.GetLength(0);
      int elBins = bins.GetLength(1);
      var tmp = new float[azBins, elBins];
      for (int ia = 0; ia < azBins; ia++)
      {
        for (int ie = 0; ie < elBins; ie++)
        {
          float sum = 0, weight = 0;
          for (int da = -2; da <= 2; da++)
          {
            for (int de = -2; de <= 2; de++)
            {
              int ja = (ia + da + azBins) % azBins;
              int je = ie + de;
              if (je < 0 || je >= elBins) continue;
              float w = 1f / (1 + da * da + de * de);
              sum += bins[ja, je] * w;
              weight += w;
            }
          }
          tmp[ia, ie] = sum / weight;
        }
      }
      return tmp;
    }

    private static float Sample(float[,] bins, double az, double el)
    {
      int azBins = bins.GetLength(0);
      int elBins = bins.GetLength(1);
      double fa = az / 360 * azBins - 0.5;
      double fe = el / 90 * elBins - 0.5;
      int a0 = (int)Math.Floor(fa);
      int e0 = (int)Math.Floor(fe);
      double ta = fa - a0;
      double te = fe - e0;
      float v00 = Bin(bins, a0, e0);
      float v10 = Bin(bins, a0 + 1, e0);
      float v01 = Bin(bins, a0, e0 + 1);
      float v11 = Bin(bins, a0 + 1, e0 + 1);
      float v0 = (float)(v00 + (v10 - v00) * ta);
      float v1 = (float)(v01 + (v11 - v01) * ta);
      return (float)(v0 + (v1 - v0) * te);
    }

    private static float Bin(float[,] bins, int ia, int ie)
    {
      int azBins = bins.GetLength(0);
      int elBins = bins.GetLength(1);
      ia = (ia % azBins + azBins) % azBins;
      ie = Math.Clamp(ie, 0, elBins - 1);
      return bins[ia, ie];
    }

    private static Color HeatColor(float t)
    {
      t = Math.Clamp(t, 0, 1);
      // cold sky stays dark; hotter bins run blue → cyan → yellow → red
      if (t <= 0) return Color.FromArgb(0, 16, 22, 38);
      Color c = t < 0.25f ? Lerp(Color.FromArgb(20, 40, 120), Color.FromArgb(0, 180, 220), t / 0.25f)
        : t < 0.5f ? Lerp(Color.FromArgb(0, 180, 220), Color.FromArgb(80, 200, 60), (t - 0.25f) / 0.25f)
        : t < 0.75f ? Lerp(Color.FromArgb(80, 200, 60), Color.FromArgb(240, 210, 40), (t - 0.5f) / 0.25f)
        : Lerp(Color.FromArgb(240, 210, 40), Color.FromArgb(220, 40, 30), (t - 0.75f) / 0.25f);
      int alpha = (int)(80 + 175 * t);
      return Color.FromArgb(alpha, c);
    }

    private static Color Lerp(Color a, Color b, float t) => Color.FromArgb(
      (int)(a.R + (b.R - a.R) * t),
      (int)(a.G + (b.G - a.G) * t),
      (int)(a.B + (b.B - a.B) * t));
  }
}
