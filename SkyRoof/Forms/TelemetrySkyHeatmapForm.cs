using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using VE3NEA;

namespace SkyRoof
{
  // polar sky heatmap of successfully decoded telemetry: hotter where the SNR was higher
  internal sealed class TelemetrySkyHeatmapForm : Form
  {
    private readonly Panel drawPanel = new();
    private readonly Label statusLabel = new();
    private List<(double AzimuthDeg, double ElevationDeg, double SnrDb)> points = new();
    private List<(DateTime Utc, double AzimuthDeg, double ElevationDeg, double? SnrDb)> passPoints = new();
    private Bitmap? heatmap;
    private int packetCount;
    private int skippedCount;
    private bool passMode;
    private double snrMin;
    private double snrMax;

    public TelemetrySkyHeatmapForm()
    {
      Text = "Telemetry Sky Map";
      StartPosition = FormStartPosition.CenterParent;
      ShowInTaskbar = false;
      MinimizeBox = false;
      MinimumSize = new Size(420, 480);
      ClientSize = new Size(560, 620);
      Font = new Font("Segoe UI", 9F);

      statusLabel.Dock = DockStyle.Bottom;
      statusLabel.Height = 48;
      statusLabel.Padding = new Padding(8, 6, 8, 6);
      statusLabel.TextAlign = ContentAlignment.MiddleLeft;

      drawPanel.Dock = DockStyle.Fill;
      drawPanel.BackColor = Color.FromArgb(10, 14, 24);
      Utils.SetDoubleBuffered(drawPanel, true);
      drawPanel.Paint += DrawPanel_Paint;
      drawPanel.Resize += (_, _) => drawPanel.Invalidate();

      Controls.Add(drawPanel);
      Controls.Add(statusLabel);
    }

    public void ShowPoints(IReadOnlyList<(double AzimuthDeg, double ElevationDeg, double SnrDb)> skyPoints,
      int visibleFrames, int missingSky, int missingSnr)
    {
      passMode = false;
      Text = "Telemetry Sky Map";
      points = skyPoints.ToList();
      passPoints.Clear();
      packetCount = points.Count;
      skippedCount = missingSky;
      SetSnrRange(points.Select(p => p.SnrDb));
      heatmap?.Dispose();
      heatmap = packetCount > 0 ? BuildHeatmap(points) : null;
      statusLabel.Text = packetCount == 0
        ? "No visible frames have a successful decode, a saved azimuth/elevation, and an SNR."
        : $"{packetCount} successful packets from the visible telemetry, colored by SNR" +
          SnrRangeText() +
          (missingSky > 0 ? $"; {missingSky} visible frames had no sky position" : "") +
          (missingSnr > 0 ? $"; {missingSnr} had no SNR" : "") +
          $". {visibleFrames} frames are in the current view.";
      drawPanel.Invalidate();
    }

    public void ShowPassTrack(string passTitle,
      IReadOnlyList<(DateTime Utc, double AzimuthDeg, double ElevationDeg, double? SnrDb)> skyPoints, int missingSky)
    {
      passMode = true;
      Text = "Pass Sky Map";
      passPoints = skyPoints.ToList();
      points.Clear();
      packetCount = passPoints.Count;
      skippedCount = missingSky;
      SetSnrRange(passPoints.Where(p => p.SnrDb is double).Select(p => p.SnrDb!.Value));
      heatmap?.Dispose();
      heatmap = null;
      int missingSnr = passPoints.Count(p => p.SnrDb == null);
      statusLabel.Text = packetCount == 0
        ? $"{passTitle}: no successful packets in this pass have a saved azimuth/elevation."
        : $"{passTitle}: {packetCount} packets, colored by SNR" + SnrRangeText() +
          ". Arrows show the direction of travel." +
          (missingSky > 0 ? $" {missingSky} frames had no sky position." : "") +
          (missingSnr > 0 ? $" {missingSnr} packets had no SNR." : "");
      drawPanel.Invalidate();
    }

    private void SetSnrRange(IEnumerable<double> snrs)
    {
      var values = snrs.ToList();
      if (values.Count == 0)
      {
        snrMin = 0;
        snrMax = 0;
        return;
      }
      snrMin = values.Min();
      snrMax = values.Max();
    }

    private string SnrRangeText() =>
      snrMax > snrMin ? $" ({snrMin:F1} to {snrMax:F1} dB)" :
      packetCount > 0 ? $" ({snrMin:F1} dB)" : "";

    private float SnrT(double snr)
    {
      if (snrMax <= snrMin) return 1;
      return 0.15f + 0.85f * (float)((snr - snrMin) / (snrMax - snrMin));
    }

    protected override void Dispose(bool disposing)
    {
      if (disposing) heatmap?.Dispose();
      base.Dispose(disposing);
    }

    private void DrawPanel_Paint(object? sender, PaintEventArgs e)
    {
      var g = e.Graphics;
      g.SmoothingMode = SmoothingMode.AntiAlias;
      g.Clear(drawPanel.BackColor);

      var sizeN = g.MeasureString("N", Font);
      float legendWidth = 28;
      float pad = 16;
      float radius = Math.Min(
        (drawPanel.Width - legendWidth - pad * 3 - sizeN.Width * 2) / 2,
        (drawPanel.Height - pad * 2 - sizeN.Height * 2) / 2);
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
        DrawPassPackets(g, center, radius);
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

      DrawLegend(g, drawPanel.Width - legendWidth - pad, center.Y - radius, legendWidth, radius * 2);
    }

    private void DrawPassPackets(Graphics g, PointF center, float radius)
    {
      if (passPoints.Count == 0) return;

      var xy = new PointF[passPoints.Count];
      for (int i = 0; i < passPoints.Count; i++)
        xy[i] = SkyToXY(center, radius, passPoints[i].AzimuthDeg, passPoints[i].ElevationDeg);

      float dot = Math.Max(9f, radius / 28f);

      if (xy.Length > 1)
      {
        using var track = new Pen(Color.FromArgb(90, 220, 230, 240), 1.2f);
        g.DrawLines(track, xy);
        DrawTrackArrows(g, xy, dot);
      }

      DrawPassMarker(g, xy[0], Color.Lime, "start", dot);
      if (xy.Length > 1) DrawPassMarker(g, xy[^1], Color.OrangeRed, "end", dot);

      using var outline = new Pen(Color.FromArgb(220, 8, 10, 16), 1.2f);
      for (int i = 0; i < xy.Length; i++)
      {
        Color color = passPoints[i].SnrDb is double snr
          ? Color.FromArgb(255, HeatColor(SnrT(snr)))
          : Color.FromArgb(255, 160, 160, 160);
        using var brush = new SolidBrush(color);
        g.FillEllipse(brush, xy[i].X - dot / 2, xy[i].Y - dot / 2, dot, dot);
        g.DrawEllipse(outline, xy[i].X - dot / 2, xy[i].Y - dot / 2, dot, dot);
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

    private void DrawLegend(Graphics g, float x, float y, float width, float height)
    {
      using var bmp = new Bitmap(1, 64);
      for (int i = 0; i < 64; i++)
        bmp.SetPixel(0, 63 - i, HeatColor(0.15f + 0.85f * i / 63f));
      g.DrawImage(bmp, x, y, width, height);
      using var pen = new Pen(Color.FromArgb(160, 190, 210));
      g.DrawRectangle(pen, x, y, width, height);
      using var brush = new SolidBrush(Color.FromArgb(210, 220, 230));
      g.DrawString("high", Font, brush, x - 4, y - 16);
      g.DrawString("low", Font, brush, x - 2, y + height + 2);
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
