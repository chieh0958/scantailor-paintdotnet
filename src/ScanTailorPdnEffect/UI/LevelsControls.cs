using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using ScanTailor.Core.Levels;

namespace ScanTailorPdnEffect.UI;

/// <summary>
/// Vertical 0..255 RGB Histogram matching Paint.NET's Input Histogram (right-to-left)
/// and Output Histogram (left-to-right), styled in Apple Dark Studio.
/// </summary>
[DesignerCategory("Code")]
internal sealed class LevelsHistogramControl : Control
{
    public const int VerticalPad = 12;

    private HistogramRgb? _histogram;
    private bool _growLeft;
    private bool _showRed = true;
    private bool _showGreen = true;
    private bool _showBlue = true;

    public LevelsHistogramControl()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.UserPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);
        BackColor = AppleTheme.CardBg;
        Size = new Size(150, 260);
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public HistogramRgb? Histogram
    {
        get => _histogram;
        set
        {
            _histogram = value;
            Invalidate();
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool GrowLeft
    {
        get => _growLeft;
        set
        {
            if (_growLeft != value)
            {
                _growLeft = value;
                Invalidate();
            }
        }
    }

    public void SetVisibleChannels(bool red, bool green, bool blue)
    {
        if (_showRed != red || _showGreen != green || _showBlue != blue)
        {
            _showRed = red;
            _showGreen = green;
            _showBlue = blue;
            Invalidate();
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(AppleTheme.ResolveOpaqueBackColor(this, AppleTheme.CardBg));
        if (ClientSize.Width <= 10 || ClientSize.Height <= VerticalPad * 2 + 10)
        {
            return;
        }

        AppleTheme.ConfigureHighQuality(g);

        RectangleF box = new(0.5f, 0.5f, ClientSize.Width - 1.5f, ClientSize.Height - 1.5f);
        using (GraphicsPath boxPath = AppleTheme.CreateRoundRect(box, 8f))
        using (SolidBrush bgFill = new(AppleTheme.InputBg))
        using (Pen borderPen = new(Color.FromArgb(64, 64, 70), 1f))
        {
            g.FillPath(bgFill, boxPath);
            g.DrawPath(borderPen, boxPath);

            Region oldClip = g.Clip;
            g.SetClip(boxPath, CombineMode.Intersect);
            DrawHistogramInside(g, box);
            g.Clip = oldClip;
        }
    }

    private void DrawHistogramInside(Graphics g, RectangleF box)
    {
        float topY = VerticalPad;
        float bottomY = ClientSize.Height - VerticalPad;
        float plotH = System.Math.Max(1f, bottomY - topY);
        float innerPadX = 5f;
        float plotW = System.Math.Max(1f, ClientSize.Width - innerPadX * 2f);
        float baseX = _growLeft ? (ClientSize.Width - innerPadX) : innerPadX;

        // Subtle horizontal quarter guide lines (0, 64, 128, 192, 255)
        using (Pen gridPen = new(Color.FromArgb(32, 255, 255, 255), 1f))
        {
            for (int q = 0; q <= 4; q++)
            {
                float gy = topY + plotH * (q / 4f);
                g.DrawLine(gridPen, innerPadX, gy, ClientSize.Width - innerPadX, gy);
            }
        }

        // Baseline spine
        using (Pen spinePen = new(Color.FromArgb(90, 255, 255, 255), 1f))
        {
            g.DrawLine(spinePen, baseX, topY, baseX, bottomY);
        }

        if (_histogram == null || _histogram.TotalPixels <= 0)
        {
            return;
        }

        double maxCount = _histogram.GetDisplayScaleMax();

        // Draw channels (dimmed if unchecked, vibrant if checked)
        DrawChannelCurve(g, _histogram.Blue, maxCount, baseX, topY, plotW, plotH,
            Color.FromArgb(10, 132, 255), _showBlue);
        DrawChannelCurve(g, _histogram.Green, maxCount, baseX, topY, plotW, plotH,
            Color.FromArgb(48, 209, 88), _showGreen);
        DrawChannelCurve(g, _histogram.Red, maxCount, baseX, topY, plotW, plotH,
            Color.FromArgb(255, 69, 58), _showRed);
    }

    private void DrawChannelCurve(
        Graphics g,
        long[] bins,
        double maxCount,
        float baseX,
        float topY,
        float plotW,
        float plotH,
        Color baseColor,
        bool active)
    {
        PointF[] poly = new PointF[258];
        poly[0] = new PointF(baseX, topY); // v = 255 at top

        for (int i = 0; i < 256; i++)
        {
            int binVal = 255 - i; // i=0 -> 255 (top), i=255 -> 0 (bottom)
            float y = topY + (i / 255f) * plotH;
            float norm = (float)System.Math.Clamp(bins[binVal] / maxCount, 0.0, 1.0);
            float dx = norm * (plotW - 2f);
            float x = _growLeft ? (baseX - dx) : (baseX + dx);
            poly[i + 1] = new PointF(x, y);
        }

        poly[257] = new PointF(baseX, topY + plotH); // v = 0 at bottom

        int fillAlpha = active ? 68 : 18;
        int lineAlpha = active ? 215 : 55;

        using SolidBrush fill = new(Color.FromArgb(fillAlpha, baseColor.R, baseColor.G, baseColor.B));
        using Pen outline = new(Color.FromArgb(lineAlpha, baseColor.R, baseColor.G, baseColor.B), active ? 1.25f : 0.9f);
        g.FillPolygon(fill, poly);

        // Stroke only the curve points [1..256] so baseline isn't triple-overdrawn
        PointF[] curvePts = new PointF[256];
        Array.Copy(poly, 1, curvePts, 0, 256);
        g.DrawLines(outline, curvePts);
    }
}

/// <summary>
/// Vertical gradient bar with draggable triangular handles matching Paint.NET's Input (2 handles)
/// and Output (3 handles: OutHigh, Gamma, OutLow) bars.
/// </summary>
[DesignerCategory("Code")]
internal sealed class LevelsGradientBarControl : Control
{
    private enum DragHandle
    {
        None = 0,
        High = 1,
        MidGamma = 2,
        Low = 3
    }

    private bool _isOutput;
    private LevelsSettings _settings = LevelsSettings.Identity;
    private bool _editRed = true;
    private bool _editGreen = true;
    private bool _editBlue = true;
    private DragHandle _dragging = DragHandle.None;
    private DragHandle _hovered = DragHandle.None;

    public event EventHandler<int>? HighPointDragged;
    public event EventHandler<int>? LowPointDragged;
    public event EventHandler<double>? GammaDragged;

    public LevelsGradientBarControl()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.UserPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.Selectable,
            true);
        BackColor = AppleTheme.CardBg;
        Size = new Size(42, 260);
        Cursor = Cursors.Hand;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool IsOutput
    {
        get => _isOutput;
        set
        {
            if (_isOutput != value)
            {
                _isOutput = value;
                Invalidate();
            }
        }
    }

    public void UpdateState(LevelsSettings settings, bool editRed, bool editGreen, bool editBlue)
    {
        _settings = settings.Sanitize();
        _editRed = editRed;
        _editGreen = editGreen;
        _editBlue = editBlue;
        Invalidate();
    }

    private ChannelLevels RepresentativeChannel()
    {
        int count = 0;
        double inLo = 0, inHi = 0, gam = 0, outLo = 0, outHi = 0;

        void Accum(ChannelLevels c)
        {
            inLo += c.InLow;
            inHi += c.InHigh;
            gam += c.Gamma;
            outLo += c.OutLow;
            outHi += c.OutHigh;
            count++;
        }

        if (_editRed) Accum(_settings.Red);
        if (_editGreen) Accum(_settings.Green);
        if (_editBlue) Accum(_settings.Blue);
        if (count == 0)
        {
            Accum(_settings.Red);
            Accum(_settings.Green);
            Accum(_settings.Blue);
        }

        return new ChannelLevels(
            (int)System.Math.Round(inLo / count),
            (int)System.Math.Round(inHi / count),
            System.Math.Round(gam / count, 2),
            (int)System.Math.Round(outLo / count),
            (int)System.Math.Round(outHi / count)).Sanitize();
    }

    private float Value255ToY(double val255)
    {
        float topY = LevelsHistogramControl.VerticalPad;
        float bottomY = ClientSize.Height - LevelsHistogramControl.VerticalPad;
        float h = System.Math.Max(1f, bottomY - topY);
        double t = 1.0 - System.Math.Clamp(val255 / 255.0, 0.0, 1.0);
        return topY + (float)(t * h);
    }

    private double YToValue255(int mouseY)
    {
        float topY = LevelsHistogramControl.VerticalPad;
        float bottomY = ClientSize.Height - LevelsHistogramControl.VerticalPad;
        float h = System.Math.Max(1f, bottomY - topY);
        double t = 1.0 - System.Math.Clamp((mouseY - topY) / h, 0.0, 1.0);
        return t * 255.0;
    }

    private DragHandle HitTestHandle(Point pt)
    {
        ChannelLevels rep = RepresentativeChannel();
        float yHigh = Value255ToY(_isOutput ? rep.OutHigh : rep.InHigh);
        float yLow = Value255ToY(_isOutput ? rep.OutLow : rep.InLow);
        float yMid = _isOutput ? Value255ToY(rep.GetOutputMidtoneNormalizedPosition() * 255.0) : -999f;

        float dHigh = System.Math.Abs(pt.Y - yHigh);
        float dLow = System.Math.Abs(pt.Y - yLow);
        float dMid = _isOutput ? System.Math.Abs(pt.Y - yMid) : float.MaxValue;

        float minD = System.Math.Min(dHigh, System.Math.Min(dLow, dMid));
        if (minD > 14f)
        {
            return DragHandle.None;
        }

        if (_isOutput && dMid <= dHigh && dMid <= dLow)
        {
            return DragHandle.MidGamma;
        }
        return dHigh <= dLow ? DragHandle.High : DragHandle.Low;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || !Enabled)
        {
            return;
        }

        DragHandle hit = HitTestHandle(e.Location);
        if (hit == DragHandle.None)
        {
            // Snap nearest handle when clicking anywhere along the bar
            ChannelLevels rep = RepresentativeChannel();
            float yHigh = Value255ToY(_isOutput ? rep.OutHigh : rep.InHigh);
            float yLow = Value255ToY(_isOutput ? rep.OutLow : rep.InLow);
            float yMid = _isOutput ? Value255ToY(rep.GetOutputMidtoneNormalizedPosition() * 255.0) : -999f;

            float dHigh = System.Math.Abs(e.Y - yHigh);
            float dLow = System.Math.Abs(e.Y - yLow);
            float dMid = _isOutput ? System.Math.Abs(e.Y - yMid) : float.MaxValue;

            if (_isOutput && dMid <= dHigh && dMid <= dLow) hit = DragHandle.MidGamma;
            else hit = dHigh <= dLow ? DragHandle.High : DragHandle.Low;
        }

        _dragging = hit;
        ApplyDragAtY(e.Y);
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragging != DragHandle.None)
        {
            ApplyDragAtY(e.Y);
            return;
        }

        DragHandle hov = HitTestHandle(e.Location);
        if (hov != _hovered)
        {
            _hovered = hov;
            Invalidate();
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_dragging != DragHandle.None)
        {
            _dragging = DragHandle.None;
            Invalidate();
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hovered != DragHandle.None)
        {
            _hovered = DragHandle.None;
            Invalidate();
        }
    }

    private void ApplyDragAtY(int mouseY)
    {
        ChannelLevels rep = RepresentativeChannel();
        double v255 = YToValue255(mouseY);
        int iv = System.Math.Clamp((int)System.Math.Round(v255), 0, 255);

        switch (_dragging)
        {
            case DragHandle.High:
                if (!_isOutput)
                {
                    iv = System.Math.Clamp(iv, rep.InLow + 1, 255);
                }
                HighPointDragged?.Invoke(this, iv);
                break;

            case DragHandle.Low:
                if (!_isOutput)
                {
                    iv = System.Math.Clamp(iv, 0, rep.InHigh - 1);
                }
                LowPointDragged?.Invoke(this, iv);
                break;

            case DragHandle.MidGamma:
                if (_isOutput)
                {
                    double span = rep.OutHigh - rep.OutLow;
                    if (System.Math.Abs(span) >= 2.0)
                    {
                        double frac = (v255 - rep.OutLow) / span;
                        double gamma = ChannelLevels.GammaFromMidtoneFraction(frac);
                        GammaDragged?.Invoke(this, gamma);
                    }
                }
                break;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(AppleTheme.ResolveOpaqueBackColor(this, AppleTheme.CardBg));
        if (ClientSize.Width <= 16 || ClientSize.Height <= LevelsHistogramControl.VerticalPad * 2 + 10)
        {
            return;
        }

        AppleTheme.ConfigureHighQuality(g);

        float topY = LevelsHistogramControl.VerticalPad;
        float bottomY = ClientSize.Height - LevelsHistogramControl.VerticalPad;
        int barH = System.Math.Max(2, (int)System.Math.Round(bottomY - topY));
        const float barW = 16f;
        float barX = (ClientSize.Width - barW) * 0.5f;
        RectangleF barRect = new(barX, topY, barW, barH);

        // Render vertical gradient strip pixel-accurately
        using (GraphicsPath barPath = AppleTheme.CreateRoundRect(barRect, 4f))
        {
            Region oldClip = g.Clip;
            g.SetClip(barPath, CombineMode.Intersect);

            if (!_isOutput)
            {
                // Input ramp: linear 255 (top) -> 0 (bottom), showing clamped white above InHigh and black below InLow
                for (int row = 0; row < barH; row++)
                {
                    int v = System.Math.Clamp((int)System.Math.Round(255.0 * (1.0 - row / (double)System.Math.Max(1, barH - 1))), 0, 255);
                    byte r = MapInputRamp(v, _settings.Red);
                    byte gr = MapInputRamp(v, _settings.Green);
                    byte b = MapInputRamp(v, _settings.Blue);
                    using Pen rowPen = new(Color.FromArgb(r, gr, b), 1.5f);
                    g.DrawLine(rowPen, barX, topY + row, barX + barW, topY + row);
                }
            }
            else
            {
                // Output ramp: displays output color from u = 1.0 (top) to u = 0.0 (bottom) through Gamma & OutLow..OutHigh
                for (int row = 0; row < barH; row++)
                {
                    double u = System.Math.Clamp(1.0 - row / (double)System.Math.Max(1, barH - 1), 0.0, 1.0);
                    byte r = MapOutputRamp(u, _settings.Red);
                    byte gr = MapOutputRamp(u, _settings.Green);
                    byte b = MapOutputRamp(u, _settings.Blue);
                    using Pen rowPen = new(Color.FromArgb(r, gr, b), 1.5f);
                    g.DrawLine(rowPen, barX, topY + row, barX + barW, topY + row);
                }
            }

            g.Clip = oldClip;

            using Pen rimPen = new(Color.FromArgb(105, 255, 255, 255), 1f);
            g.DrawPath(rimPen, barPath);
        }

        // Draw triangular markers matching Paint.NET's dual-side arrows
        ChannelLevels rep = RepresentativeChannel();
        DrawDualMarker(
            g,
            barX,
            barW,
            Value255ToY(_isOutput ? rep.OutHigh : rep.InHigh),
            Color.FromArgb(245, 245, 247),
            _dragging == DragHandle.High || _hovered == DragHandle.High);

        if (_isOutput)
        {
            DrawDualMarker(
                g,
                barX,
                barW,
                Value255ToY(rep.GetOutputMidtoneNormalizedPosition() * 255.0),
                Color.FromArgb(170, 175, 184),
                _dragging == DragHandle.MidGamma || _hovered == DragHandle.MidGamma);
        }

        DrawDualMarker(
            g,
            barX,
            barW,
            Value255ToY(_isOutput ? rep.OutLow : rep.InLow),
            Color.FromArgb(56, 56, 62),
            _dragging == DragHandle.Low || _hovered == DragHandle.Low);
    }

    private static byte MapInputRamp(int v, ChannelLevels ch)
    {
        ChannelLevels s = ch.Sanitize();
        if (v <= s.InLow) return 0;
        if (v >= s.InHigh) return 255;
        return (byte)System.Math.Clamp((int)System.Math.Round(255.0 * (v - s.InLow) / (s.InHigh - s.InLow)), 0, 255);
    }

    private static byte MapOutputRamp(double u, ChannelLevels ch)
    {
        ChannelLevels s = ch.Sanitize();
        double curved = System.Math.Abs(s.Gamma - 1.0) < 1e-4 ? u : System.Math.Pow(u, s.Gamma);
        return (byte)System.Math.Clamp((int)System.Math.Round(s.OutLow + (s.OutHigh - s.OutLow) * curved), 0, 255);
    }

    private static void DrawDualMarker(Graphics g, float barX, float barW, float y, Color fillCol, bool highlight)
    {
        const float triW = 7.5f;
        const float triH = 5.2f;

        // Left arrow pointing right ->|
        PointF[] leftTri =
        {
            new(barX - 1.5f, y),
            new(barX - 1.5f - triW, y - triH),
            new(barX - 1.5f - triW, y + triH)
        };

        // Right arrow pointing left |<-
        float rx = barX + barW + 1.5f;
        PointF[] rightTri =
        {
            new(rx, y),
            new(rx + triW, y - triH),
            new(rx + triW, y + triH)
        };

        Color strokeCol = highlight ? AppleTheme.AccentBlue : Color.FromArgb(220, 240, 240, 245);
        using SolidBrush fill = new(highlight ? AppleTheme.AccentBlueHover : fillCol);
        using Pen pen = new(strokeCol, highlight ? 1.4f : 1.0f);

        g.FillPolygon(fill, leftTri);
        g.DrawPolygon(pen, leftTri);
        g.FillPolygon(fill, rightTri);
        g.DrawPolygon(pen, rightTri);
    }
}

/// <summary>
/// Rounded color swatch preview box (matching Paint.NET's 5 white/gray/black color boxes; double-click to pick color).
/// </summary>
[DesignerCategory("Code")]
internal sealed class LevelsSwatchBox : Control
{
    private Color _swatchColor = Color.White;
    private bool _hovered;

    public LevelsSwatchBox()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.UserPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);
        BackColor = AppleTheme.CardBg;
        Size = new Size(68, 22);
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color SwatchColor
    {
        get => _swatchColor;
        set
        {
            if (_swatchColor != value)
            {
                _swatchColor = value;
                Invalidate();
            }
        }
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        _hovered = true;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hovered = false;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(AppleTheme.ResolveOpaqueBackColor(this, AppleTheme.CardBg));
        if (ClientSize.Width <= 4 || ClientSize.Height <= 4)
        {
            return;
        }

        AppleTheme.ConfigureHighQuality(g);
        RectangleF rect = new(0.5f, 0.5f, ClientSize.Width - 1.5f, ClientSize.Height - 1.5f);
        using GraphicsPath path = AppleTheme.CreateRoundRect(rect, 5f);
        using SolidBrush fill = new(_swatchColor);
        Color border = (_hovered && Cursor == Cursors.Hand)
            ? AppleTheme.AccentBlue
            : Color.FromArgb(120, 255, 255, 255);
        using Pen pen = new(border, 1f);
        g.FillPath(fill, path);
        g.DrawPath(pen, path);
    }
}

/// <summary>
/// Apple Dark Studio channel checkbox pill ([✓] 紅 / [✓] 綠 / [✓] 藍).
/// </summary>
[DesignerCategory("Code")]
internal sealed class AppleChannelCheckBox : Control
{
    private bool _checked = true;
    private bool _hovered;
    private Color _channelAccent = AppleTheme.AccentBlue;

    public event EventHandler? CheckedChanged;

    public AppleChannelCheckBox()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.UserPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.Selectable,
            true);
        Size = new Size(76, 28);
        Font = new Font("Segoe UI", 9F, FontStyle.Bold);
        Cursor = Cursors.Hand;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Checked
    {
        get => _checked;
        set
        {
            if (_checked != value)
            {
                _checked = value;
                Invalidate();
                CheckedChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color ChannelAccent
    {
        get => _channelAccent;
        set
        {
            if (_channelAccent != value)
            {
                _channelAccent = value;
                Invalidate();
            }
        }
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        _hovered = true;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hovered = false;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left && Enabled)
        {
            Checked = !_checked;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(AppleTheme.ResolveOpaqueBackColor(this, AppleTheme.CardBg));
        if (ClientSize.Width <= 10 || ClientSize.Height <= 8)
        {
            return;
        }

        AppleTheme.ConfigureHighQuality(g);

        RectangleF pill = new(0.5f, 0.5f, ClientSize.Width - 1.5f, ClientSize.Height - 1.5f);
        Color bg = _checked
            ? Color.FromArgb(_hovered ? 58 : 42, _channelAccent.R, _channelAccent.G, _channelAccent.B)
            : (_hovered ? AppleTheme.ControlHover : AppleTheme.InputBg);
        Color border = _checked
            ? Color.FromArgb(175, _channelAccent.R, _channelAccent.G, _channelAccent.B)
            : Color.FromArgb(72, 72, 78);

        using (GraphicsPath pillPath = AppleTheme.CreateRoundRect(pill, 7f))
        using (SolidBrush bgBrush = new(bg))
        using (Pen borderPen = new(border, 1f))
        {
            g.FillPath(bgBrush, pillPath);
            g.DrawPath(borderPen, pillPath);
        }

        // Checkbox square on left
        float boxSize = 15f;
        float boxX = 8f;
        float boxY = (ClientSize.Height - boxSize) * 0.5f;
        RectangleF chkRect = new(boxX, boxY, boxSize, boxSize);
        using (GraphicsPath chkPath = AppleTheme.CreateRoundRect(chkRect, 4f))
        {
            if (_checked)
            {
                using SolidBrush chkFill = new(_channelAccent);
                g.FillPath(chkFill, chkPath);

                using Pen tickPen = new(Color.White, 1.8f)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round,
                    LineJoin = LineJoin.Round
                };
                g.DrawLines(tickPen, new[]
                {
                    new PointF(boxX + 3.5f, boxY + 7.8f),
                    new PointF(boxX + 6.5f, boxY + 11.0f),
                    new PointF(boxX + 11.6f, boxY + 4.4f)
                });
            }
            else
            {
                using SolidBrush emptyFill = new(Color.FromArgb(24, 24, 27));
                using Pen emptyPen = new(Color.FromArgb(92, 92, 100), 1f);
                g.FillPath(emptyFill, chkPath);
                g.DrawPath(emptyPen, chkPath);
            }
        }

        if (!string.IsNullOrEmpty(Text))
        {
            Font drawFont = Font ?? DefaultFont;
            RectangleF txtRect = new(boxX + boxSize + 4f, 0f, ClientSize.Width - (boxX + boxSize + 6f), ClientSize.Height);
            using SolidBrush txtBrush = new(_checked ? AppleTheme.TextPrimary : AppleTheme.TextSecondary);
            using StringFormat sf = new()
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center,
                FormatFlags = StringFormatFlags.NoWrap
            };
            g.DrawString(Text, drawFont, txtBrush, txtRect, sf);
        }
    }
}
