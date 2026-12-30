using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using ScanTailor.Core.Dewarping;
using ScanTailor.Core.ImageProc;
using ScanTailor.Core.Math;

namespace ScanTailorPdnEffect.UI;

/// <summary>
/// Interactive canvas faithfully replicating ScanTailor Advanced's:
/// 1. deskew::ImageView (20px translucent blue grid, central crosshair, left/right +-45° rotation arcs,
///    two draggable aqua-sphere handles, Ctrl+Wheel 0.1°, Ctrl+Shift+Wheel 0.05°, ',' / '.' +-0.10°)
/// 2. output::DewarpingView (30x30 3D-projected blue cylindrical mesh grid, translucent white margin masks,
///    interactive Top &amp; Bottom XSplines with red control points, cyan hover add-point, D / Right-Click delete,
///    and smart endpoint rotate+scale / Ctrl-Shift axis lock)
/// </summary>
[DesignerCategory("Code")]
public sealed class ScanTailorCanvasControl : Control
{
    public const double MaxRotationDeg = 45.0;
    private static readonly double MaxRotationSin = System.Math.Sin(MaxRotationDeg * System.Math.PI / 180.0);
    private const double Deg2Rad = System.Math.PI / 180.0;
    private const double Rad2Deg = 180.0 / System.Math.PI;

    private const float DeskewHandleRadiusPx = 8.5f;
    private const float DeskewHandleHitRadiusPx = 16.0f;
    private const float SplinePointHitRadiusPx = 11.0f;
    private const float SplineCurveProximityPx = 12.0f;

    private Bitmap? _sourceBitmap;
    private Bitmap? _deskewedBitmap;
    private Bitmap? _previewResultBitmap;

    private int _imageWidth = 1;
    private int _imageHeight = 1;

    // Viewport pan & zoom
    private float _zoom = 1.0f;
    private PointF _panOffset = PointF.Empty;
    private bool _autoFitPending = true;

    // Mode & parameters
    private ActiveFilterTab _activeTab = ActiveFilterTab.Deskew;
    private bool _showFinalPreview;
    private double _deskewAngleDeg;
    private int _gridCellSize = 20;
    private DewarpingMode _dewarpingMode = DewarpingMode.Off;
    private double _depthPerception = CylindricalSurfaceDewarper.DefaultDepthPerception;

    private XSpline _topSpline = new();
    private XSpline _bottomSpline = new();

    // Interaction state
    private enum DragKind
    {
        None,
        PanCanvas,
        DeskewHandle,
        SplineControlPoint
    }

    private DragKind _dragKind = DragKind.None;
    private Point _lastMousePos;
    private bool _spacePressed;

    // Deskew handle hover/drag (0 = left handle, 1 = right handle)
    private int _hoveredDeskewHandle = -1;
    private int _draggingDeskewHandle = -1;

    // Dewarp spline hover/drag (curveIdx: 0 = top, 1 = bottom)
    private int _hoveredCurveIdx = -1;
    private int _hoveredPointIdx = -1;
    private bool _hasCurveAddPreview;
    private int _addPreviewCurveIdx = -1;
    private PointF _addPreviewScreenPt;
    private Vec2d _addPreviewImagePt;
    private double _addPreviewT;

    private int _draggingCurveIdx = -1;
    private int _draggingPointIdx = -1;

    public event EventHandler<double>? DeskewAngleDragging;
    public event EventHandler<double>? DeskewAngleCommitted;
    public event EventHandler? DistortionModelDragging;
    public event EventHandler? DistortionModelCommitted;
    public event EventHandler<string>? StatusTipChanged;
    public event EventHandler? ViewportChanged;

    public ScanTailorCanvasControl()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.UserPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.Selectable,
            true);
        BackColor = Color.FromArgb(42, 44, 48);
        TabStop = true;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public ActiveFilterTab ActiveTab
    {
        get => _activeTab;
        set
        {
            if (_activeTab != value)
            {
                _activeTab = value;
                ClearHoverState();
                UpdateDefaultStatusTip();
                Invalidate();
            }
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool ShowFinalPreview
    {
        get => _showFinalPreview;
        set
        {
            if (_showFinalPreview != value)
            {
                _showFinalPreview = value;
                ClearHoverState();
                UpdateDefaultStatusTip();
                Invalidate();
            }
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public double DeskewAngleDeg
    {
        get => _deskewAngleDeg;
        set
        {
            double clamped = System.Math.Clamp(value, -MaxRotationDeg, MaxRotationDeg);
            if (System.Math.Abs(_deskewAngleDeg - clamped) > 1e-6)
            {
                _deskewAngleDeg = clamped;
                Invalidate();
            }
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int GridCellSize
    {
        get => _gridCellSize;
        set
        {
            int clamped = System.Math.Clamp(value, 10, 80);
            if (_gridCellSize != clamped)
            {
                _gridCellSize = clamped;
                Invalidate();
            }
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public DewarpingMode DewarpingMode
    {
        get => _dewarpingMode;
        set
        {
            if (_dewarpingMode != value)
            {
                _dewarpingMode = value;
                Invalidate();
            }
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public double DepthPerception
    {
        get => _depthPerception;
        set
        {
            double clamped = System.Math.Clamp(
                value,
                CylindricalSurfaceDewarper.MinDepthPerception,
                CylindricalSurfaceDewarper.MaxDepthPerception);
            if (System.Math.Abs(_depthPerception - clamped) > 1e-6)
            {
                _depthPerception = clamped;
                Invalidate();
            }
        }
    }

    public float Zoom => _zoom;
    public Point LastMousePosition => _lastMousePos;
    public Vec2d LastMouseImageCoord => ScreenToImage(_lastMousePos);

    public XSpline TopSpline => _topSpline;
    public XSpline BottomSpline => _bottomSpline;

    public DistortionModel GetDistortionModel() => new()
    {
        TopCurve = new Curve(_topSpline),
        BottomCurve = new Curve(_bottomSpline)
    };

    public void SetDistortionModel(DistortionModel model)
    {
        _topSpline = model.TopCurve.XSpline.Clone();
        _bottomSpline = model.BottomCurve.XSpline.Clone();
        Invalidate();
    }

    public void SetSourceImage(BgraImage src)
    {
        _sourceBitmap?.Dispose();
        _sourceBitmap = BgraImageToBitmap(src);
        _imageWidth = src.Width;
        _imageHeight = src.Height;
        _autoFitPending = true;
        FitToViewport();
        Invalidate();
    }

    public void SetDeskewedImage(BgraImage deskewed)
    {
        _deskewedBitmap?.Dispose();
        _deskewedBitmap = BgraImageToBitmap(deskewed);
        Invalidate();
    }

    public void SetPreviewResultImage(BgraImage? preview)
    {
        _previewResultBitmap?.Dispose();
        _previewResultBitmap = preview != null ? BgraImageToBitmap(preview) : null;
        Invalidate();
    }

    public void FitToViewport()
    {
        if (ClientSize.Width <= 20 || ClientSize.Height <= 20 || _imageWidth <= 0 || _imageHeight <= 0)
        {
            _autoFitPending = true;
            return;
        }

        float margin = 44f;
        float availW = System.Math.Max(32f, ClientSize.Width - margin * 2f);
        float availH = System.Math.Max(32f, ClientSize.Height - margin * 2f);
        _zoom = System.Math.Clamp(System.Math.Min(availW / _imageWidth, availH / _imageHeight), 0.05f, 16.0f);
        _panOffset = PointF.Empty;
        _autoFitPending = false;
        ViewportChanged?.Invoke(this, EventArgs.Empty);
        Invalidate();
    }

    public void SetZoom(float newZoom, PointF? anchorScreenPt = null)
    {
        float clamped = System.Math.Clamp(newZoom, 0.05f, 16.0f);
        if (System.Math.Abs(clamped - _zoom) < 1e-5f)
        {
            return;
        }

        PointF center = new(ClientSize.Width * 0.5f, ClientSize.Height * 0.5f);
        PointF anchor = anchorScreenPt ?? center;

        // Keep the point under anchor stationary during zoom
        float ratio = clamped / _zoom;
        _panOffset = new PointF(
            (anchor.X - center.X) * (1f - ratio) + _panOffset.X * ratio,
            (anchor.Y - center.Y) * (1f - ratio) + _panOffset.Y * ratio);
        _zoom = clamped;

        ViewportChanged?.Invoke(this, EventArgs.Empty);
        Invalidate();
    }

    public static unsafe Bitmap BgraImageToBitmap(BgraImage img)
    {
        Bitmap bmp = new(img.Width, img.Height, PixelFormat.Format32bppArgb);
        BitmapData data = bmp.LockBits(
            new Rectangle(0, 0, img.Width, img.Height),
            ImageLockMode.WriteOnly,
            PixelFormat.Format32bppArgb);
        try
        {
            long rowBytes = (long)img.Width * sizeof(uint);
            byte* dstBase = (byte*)data.Scan0;
            int dstStride = data.Stride;

            fixed (uint* srcBase = img.Data)
            {
                if (dstStride == rowBytes)
                {
                    long totalBytes = rowBytes * img.Height;
                    Buffer.MemoryCopy(srcBase, dstBase, totalBytes, totalBytes);
                }
                else
                {
                    for (int y = 0; y < img.Height; y++)
                    {
                        Buffer.MemoryCopy(
                            srcBase + (long)y * img.Width,
                            dstBase + (long)y * dstStride,
                            rowBytes,
                            rowBytes);
                    }
                }
            }
        }
        finally
        {
            bmp.UnlockBits(data);
        }
        return bmp;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _sourceBitmap?.Dispose();
            _deskewedBitmap?.Dispose();
            _previewResultBitmap?.Dispose();
        }
        base.Dispose(disposing);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (_autoFitPending && ClientSize.Width > 20 && ClientSize.Height > 20)
        {
            FitToViewport();
        }
    }

    protected override bool IsInputKey(Keys keyData)
    {
        Keys keyCode = keyData & Keys.KeyCode;
        if (keyCode is Keys.Oemcomma or Keys.OemPeriod or Keys.D or Keys.Left or Keys.Right or Keys.Up or Keys.Down)
        {
            return true;
        }
        return base.IsInputKey(keyData);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        if (e.KeyCode == Keys.Space)
        {
            _spacePressed = true;
            if (_dragKind == DragKind.None)
            {
                Cursor = Cursors.SizeAll;
            }
            return;
        }

        // ScanTailor Deskew shortcuts: ',' -> -0.10°, '.' -> +0.10°
        if (_activeTab == ActiveFilterTab.Deskew && !_showFinalPreview)
        {
            if (e.KeyCode == Keys.Oemcomma)
            {
                StepDeskewAngle(-0.10);
                e.Handled = true;
                return;
            }
            if (e.KeyCode == Keys.OemPeriod)
            {
                StepDeskewAngle(+0.10);
                e.Handled = true;
                return;
            }
        }

        // ScanTailor Dewarping shortcut: 'D' deletes interior control point under mouse
        if (_activeTab == ActiveFilterTab.Dewarping && !_showFinalPreview && e.KeyCode == Keys.D)
        {
            if (TryDeleteControlPointAt(_hoveredCurveIdx, _hoveredPointIdx))
            {
                e.Handled = true;
            }
        }
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (e.KeyCode == Keys.Space)
        {
            _spacePressed = false;
            UpdateHover(_lastMousePos);
        }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);

        Keys mods = ModifierKeys;
        // ScanTailor Deskew wheel rotation: Ctrl+Wheel = 0.10°, Ctrl+Shift+Wheel = 0.05°
        if (_activeTab == ActiveFilterTab.Deskew && !_showFinalPreview && (mods & Keys.Control) != 0)
        {
            double step = (mods & Keys.Shift) != 0 ? 0.05 : 0.10;
            double deltaDeg = step * (e.Delta / 120.0);
            StepDeskewAngle(-deltaDeg);
            return;
        }

        float zoomFactor = e.Delta > 0 ? 1.15f : (1f / 1.15f);
        SetZoom(_zoom * zoomFactor, e.Location);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        _lastMousePos = e.Location;

        // Middle mouse or Space+Left always pans viewport
        if (e.Button == MouseButtons.Middle || (_spacePressed && e.Button == MouseButtons.Left))
        {
            _dragKind = DragKind.PanCanvas;
            Cursor = Cursors.SizeAll;
            return;
        }

        if (!_showFinalPreview && _activeTab == ActiveFilterTab.Deskew && e.Button == MouseButtons.Left)
        {
            int handleIdx = HitTestDeskewHandles(e.Location);
            if (handleIdx >= 0)
            {
                _dragKind = DragKind.DeskewHandle;
                _draggingDeskewHandle = handleIdx;
                Cursor = Cursors.Hand;
                return;
            }
        }

        if (!_showFinalPreview && _activeTab == ActiveFilterTab.Dewarping && _dewarpingMode != DewarpingMode.Off)
        {
            UpdateDewarpHover(e.Location);

            if (e.Button == MouseButtons.Right && _hoveredCurveIdx >= 0 && _hoveredPointIdx > 0)
            {
                if (TryDeleteControlPointAt(_hoveredCurveIdx, _hoveredPointIdx))
                {
                    return;
                }
            }

            if (e.Button == MouseButtons.Left)
            {
                if (_hoveredCurveIdx >= 0 && _hoveredPointIdx >= 0)
                {
                    _dragKind = DragKind.SplineControlPoint;
                    _draggingCurveIdx = _hoveredCurveIdx;
                    _draggingPointIdx = _hoveredPointIdx;
                    Cursor = Cursors.Cross;
                    return;
                }

                if (_hasCurveAddPreview && _addPreviewCurveIdx >= 0)
                {
                    XSpline targetSpline = _addPreviewCurveIdx == 0 ? _topSpline : _bottomSpline;
                    int seg = System.Math.Clamp((int)(_addPreviewT * targetSpline.NumSegments), 0, System.Math.Max(0, targetSpline.NumSegments - 1));
                    int insertIdx = seg + 1;
                    targetSpline.InsertControlPoint(insertIdx, _addPreviewImagePt, 1.0);

                    _dragKind = DragKind.SplineControlPoint;
                    _draggingCurveIdx = _addPreviewCurveIdx;
                    _draggingPointIdx = insertIdx;
                    _hasCurveAddPreview = false;
                    DistortionModelDragging?.Invoke(this, EventArgs.Empty);
                    Invalidate();
                    return;
                }
            }
        }

        // Default left/right drag on background pans canvas (just like ScanTailor's DragHandler)
        if (e.Button is MouseButtons.Left or MouseButtons.Right)
        {
            _dragKind = DragKind.PanCanvas;
            Cursor = Cursors.SizeAll;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        Point prevPos = _lastMousePos;
        _lastMousePos = e.Location;
        base.OnMouseMove(e);

        switch (_dragKind)
        {
            case DragKind.PanCanvas:
                _panOffset = new PointF(
                    _panOffset.X + (e.X - prevPos.X),
                    _panOffset.Y + (e.Y - prevPos.Y));
                ViewportChanged?.Invoke(this, EventArgs.Empty);
                Invalidate();
                return;

            case DragKind.DeskewHandle:
                HandleDeskewMoveRequest(_draggingDeskewHandle, e.Location);
                return;

            case DragKind.SplineControlPoint:
                HandleSplineControlPointMove(_draggingCurveIdx, _draggingPointIdx, e.Location, ModifierKeys);
                return;
        }

        ViewportChanged?.Invoke(this, EventArgs.Empty);
        UpdateHover(e.Location);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);

        if (_dragKind == DragKind.DeskewHandle)
        {
            _dragKind = DragKind.None;
            _draggingDeskewHandle = -1;
            DeskewAngleCommitted?.Invoke(this, _deskewAngleDeg);
        }
        else if (_dragKind == DragKind.SplineControlPoint)
        {
            _dragKind = DragKind.None;
            _draggingCurveIdx = -1;
            _draggingPointIdx = -1;
            DistortionModelCommitted?.Invoke(this, EventArgs.Empty);
        }
        else if (_dragKind == DragKind.PanCanvas)
        {
            _dragKind = DragKind.None;
        }

        UpdateHover(e.Location);
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (e.Button == MouseButtons.Middle)
        {
            FitToViewport();
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(BackColor);

        Bitmap? activeBmp = _showFinalPreview
            ? (_previewResultBitmap ?? _deskewedBitmap ?? _sourceBitmap)
            : (_activeTab == ActiveFilterTab.Deskew ? _sourceBitmap : (_deskewedBitmap ?? _sourceBitmap));

        if (activeBmp == null)
        {
            return;
        }

        // 1. Draw the page bitmap in viewport coordinates
        DrawPageBitmap(g, activeBmp, rotateLiveForDeskew: !_showFinalPreview && _activeTab == ActiveFilterTab.Deskew);

        // 2. Draw overlays
        if (_showFinalPreview)
        {
            // Light subtle horizontal reference lines so user can verify straightness of text lines
            DrawSubtlePreviewGrid(g);
            return;
        }

        if (_activeTab == ActiveFilterTab.Deskew)
        {
            DrawScanTailorDeskewOverlay(g);
        }
        else
        {
            DrawScanTailorDewarpOverlay(g);
        }
    }

    private void DrawPageBitmap(Graphics g, Bitmap bmp, bool rotateLiveForDeskew)
    {
        GraphicsState state = g.Save();
        try
        {
            g.InterpolationMode = _zoom < 1.0f ? InterpolationMode.HighQualityBilinear : InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;

            PointF viewCenter = new(ClientSize.Width * 0.5f + _panOffset.X, ClientSize.Height * 0.5f + _panOffset.Y);
            g.TranslateTransform(viewCenter.X, viewCenter.Y);
            g.ScaleTransform(_zoom, _zoom);
            if (rotateLiveForDeskew && System.Math.Abs(_deskewAngleDeg) > 1e-6)
            {
                g.RotateTransform((float)_deskewAngleDeg);
            }
            g.TranslateTransform(-_imageWidth * 0.5f, -_imageHeight * 0.5f);

            // Subtle drop shadow under scanned page
            using (SolidBrush shadow = new(Color.FromArgb(90, 0, 0, 0)))
            {
                g.FillRectangle(shadow, 4f / _zoom, 4f / _zoom, _imageWidth, _imageHeight);
            }

            // Checkerboard backdrop for transparent corners
            using (HatchBrush checker = new(HatchStyle.LargeCheckerBoard, Color.FromArgb(205, 205, 205), Color.FromArgb(238, 238, 238)))
            {
                g.FillRectangle(checker, 0, 0, _imageWidth, _imageHeight);
            }

            g.DrawImage(bmp, 0, 0, _imageWidth, _imageHeight);
        }
        finally
        {
            g.Restore(state);
        }
    }

    /// <summary>
    /// Exact reproduction of ScanTailor Advanced's deskew::ImageView::onPaint:
    /// - 20px semi-transparent blue grid: rgba(0, 0, 0xd1, 90)
    /// - Solid blue central crosshair: rgb(0, 0, 0xd1)
    /// - Left &amp; right rotation arcs (  ) spanning +-45°
    /// - Two glossy aqua-sphere handles on the arcs
    /// </summary>
    private void DrawScanTailorDeskewOverlay(Graphics g)
    {
        float w = ClientSize.Width;
        float h = ClientSize.Height;
        if (w < 10 || h < 10) return;

        PointF center = GetImageRotationOrigin();

        g.SmoothingMode = SmoothingMode.None;
        using (Pen gridPen = new(Color.FromArgb(90, 0, 0, 0xD1), 1f))
        {
            for (float y = center.Y - _gridCellSize; y > 0f; y -= _gridCellSize)
            {
                g.DrawLine(gridPen, 0.5f, y, w - 0.5f, y);
            }
            for (float y = center.Y + _gridCellSize; y < h; y += _gridCellSize)
            {
                g.DrawLine(gridPen, 0.5f, y, w - 0.5f, y);
            }
            for (float x = center.X - _gridCellSize; x > 0f; x -= _gridCellSize)
            {
                g.DrawLine(gridPen, x, 0.5f, x, h - 0.5f);
            }
            for (float x = center.X + _gridCellSize; x < w; x += _gridCellSize)
            {
                g.DrawLine(gridPen, x, 0.5f, x, h - 0.5f);
            }
        }

        // Bold central crosshair
        using (Pen crossPen = new(Color.FromArgb(255, 0, 0, 0xD1), 1f))
        {
            g.DrawLine(crossPen, 0.5f, center.Y, w - 0.5f, center.Y);
            g.DrawLine(crossPen, center.X, 0.5f, center.X, h - 0.5f);
        }

        // Left & right rotation arcs (  )
        RectangleF arcSquare = GetRotationArcSquare();
        if (arcSquare.Width > 24f && arcSquare.Height > 24f)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (Pen arcPen = new(Color.FromArgb(255, 0, 0, 0xD1), 1.6f))
            {
                // In GDI+, DrawArc angles are clockwise from +X (right):
                // Right arc: -45° to +45°; Left arc: 135° to 225°
                g.DrawArc(arcPen, arcSquare, (float)(-MaxRotationDeg), (float)(2.0 * MaxRotationDeg));
                g.DrawArc(arcPen, arcSquare, (float)(180.0 - MaxRotationDeg), (float)(2.0 * MaxRotationDeg));
            }

            var (leftHandle, rightHandle) = GetRotationHandles(arcSquare);
            DrawAquaSphereHandle(g, leftHandle, isHovered: _hoveredDeskewHandle == 0 || _draggingDeskewHandle == 0);
            DrawAquaSphereHandle(g, rightHandle, isHovered: _hoveredDeskewHandle == 1 || _draggingDeskewHandle == 1);
        }
    }

    private static void DrawAquaSphereHandle(Graphics g, PointF center, bool isHovered)
    {
        float r = isHovered ? DeskewHandleRadiusPx + 1.5f : DeskewHandleRadiusPx;
        RectangleF bounds = new(center.X - r, center.Y - r, r * 2f, r * 2f);

        if (isHovered)
        {
            using Pen glowPen = new(Color.FromArgb(140, 0, 210, 255), 3f);
            g.DrawEllipse(glowPen, bounds.X - 2f, bounds.Y - 2f, bounds.Width + 4f, bounds.Height + 4f);
        }

        // Drop shadow
        using (SolidBrush shadow = new(Color.FromArgb(90, 0, 0, 40)))
        {
            g.FillEllipse(shadow, bounds.X + 1.2f, bounds.Y + 1.5f, bounds.Width, bounds.Height);
        }

        // Glossy aqua sphere gradient matching ScanTailor's aqua-sphere.svg
        using (GraphicsPath path = new())
        {
            path.AddEllipse(bounds);
            using PathGradientBrush pgb = new(path)
            {
                CenterPoint = new PointF(center.X - r * 0.28f, center.Y - r * 0.28f),
                CenterColor = Color.FromArgb(255, 175, 245, 255),
                SurroundColors = new[] { Color.FromArgb(255, 0, 95, 215) }
            };
            g.FillEllipse(pgb, bounds);
        }

        // Specular highlight
        using (SolidBrush highlight = new(Color.FromArgb(190, 255, 255, 255)))
        {
            g.FillEllipse(highlight, center.X - r * 0.52f, center.Y - r * 0.58f, r * 0.65f, r * 0.45f);
        }

        using (Pen rim = new(Color.FromArgb(230, 0, 45, 135), 1.1f))
        {
            g.DrawEllipse(rim, bounds);
        }
    }

    /// <summary>
    /// Exact reproduction of ScanTailor Advanced's output::DewarpingView::onPaint:
    /// - Translucent white left/right margin masks: rgba(255, 255, 255, 150)
    /// - 30x30 blue 3D-projected cylindrical mesh grid (numVertGridLines = 30, numHorGridLines = 30)
    /// - Interactive Top &amp; Bottom XSpline red control points + cyan hover new-point indicator
    /// </summary>
    private void DrawScanTailorDewarpOverlay(Graphics g)
    {
        if (_dewarpingMode == DewarpingMode.Off)
        {
            DrawSubtlePreviewGrid(g);
            return;
        }

        DistortionModel model = GetDistortionModel();
        if (model.TopCurve.Polyline.Count < 2 || model.BottomCurve.Polyline.Count < 2)
        {
            return;
        }

        g.SmoothingMode = SmoothingMode.AntiAlias;

        // 1. Translucent white shading outside left and right vertical boundaries
        DrawTranslucentSideMargins(g, model);

        // 2. 30 x 30 blue cylindrical surface grid
        const int numVertGridLines = 30;
        const int numHorGridLines = 30;
        bool validModel = model.IsValid();

        using Pen gridPen = new(Color.FromArgb(225, 0, 50, 235), 1.25f);

        if (validModel)
        {
            try
            {
                PointF[][] horCurves = new PointF[numHorGridLines][];
                for (int i = 0; i < numHorGridLines; i++)
                {
                    horCurves[i] = new PointF[numVertGridLines];
                }

                CylindricalSurfaceDewarper dewarper = new(
                    model.TopCurve.Polyline,
                    model.BottomCurve.Polyline,
                    _depthPerception);
                CylindricalSurfaceDewarper.State state = new();

                for (int j = 0; j < numVertGridLines; j++)
                {
                    double x = j / (numVertGridLines - 1.0);
                    var gtx = dewarper.MapGeneratrix(x, state);
                    PointF gtxP0 = ImageToScreen(gtx.ImgLine.PointAt(gtx.Pln2Img.Map(0.0)));
                    PointF gtxP1 = ImageToScreen(gtx.ImgLine.PointAt(gtx.Pln2Img.Map(1.0)));
                    g.DrawLine(gridPen, gtxP0, gtxP1);

                    for (int i = 0; i < numHorGridLines; i++)
                    {
                        double y = i / (numHorGridLines - 1.0);
                        Vec2d ptImg = gtx.ImgLine.PointAt(gtx.Pln2Img.Map(y));
                        horCurves[i][j] = ImageToScreen(ptImg);
                    }
                }

                for (int i = 0; i < numHorGridLines; i++)
                {
                    g.DrawLines(gridPen, horCurves[i]);
                }
            }
            catch
            {
                validModel = false;
            }
        }

        if (!validModel)
        {
            using Pen warnPen = new(Color.FromArgb(220, 220, 40, 40), 1.6f);
            PointF[] topPts = ToScreenArray(model.TopCurve.Polyline);
            PointF[] botPts = ToScreenArray(model.BottomCurve.Polyline);
            if (topPts.Length >= 2 && botPts.Length >= 2)
            {
                g.DrawLine(warnPen, topPts[0], botPts[0]);
                g.DrawLine(warnPen, topPts[^1], botPts[^1]);
                g.DrawLines(warnPen, topPts);
                g.DrawLines(warnPen, botPts);
            }
        }

        // Bold top & bottom spline highlight so directrices stand out clearly
        using (Pen directrixPen = new(Color.FromArgb(255, 0, 25, 190), 2.0f))
        {
            PointF[] topPts = ToScreenArray(model.TopCurve.Polyline);
            PointF[] botPts = ToScreenArray(model.BottomCurve.Polyline);
            if (topPts.Length >= 2) g.DrawLines(directrixPen, topPts);
            if (botPts.Length >= 2) g.DrawLines(directrixPen, botPts);
        }

        // 3. Draw XSpline red control points & cyan hover point
        PaintXSplineHandles(g, _topSpline, curveIdx: 0);
        PaintXSplineHandles(g, _bottomSpline, curveIdx: 1);
    }

    private void DrawTranslucentSideMargins(Graphics g, DistortionModel model)
    {
        Vec2d imgTL = new(0, 0);
        Vec2d imgTR = new(_imageWidth, 0);
        Vec2d imgBR = new(_imageWidth, _imageHeight);
        Vec2d imgBL = new(0, _imageHeight);

        Vec2d topLeft = model.TopCurve.Polyline[0];
        Vec2d botLeft = model.BottomCurve.Polyline[0];
        Vec2d topRight = model.TopCurve.Polyline[^1];
        Vec2d botRight = model.BottomCurve.Polyline[^1];

        using SolidBrush maskBrush = new(Color.FromArgb(145, 255, 255, 255));

        // Left margin quad clipped to page left side
        Line2d leftLine = new(topLeft, botLeft);
        if (leftLine.TryIntersect(new Line2d(imgTL, imgTR), out Vec2d lTopHit, out _) &&
            leftLine.TryIntersect(new Line2d(imgBL, imgBR), out Vec2d lBotHit, out _))
        {
            lTopHit = new Vec2d(System.Math.Clamp(lTopHit.X, 0, _imageWidth), 0);
            lBotHit = new Vec2d(System.Math.Clamp(lBotHit.X, 0, _imageWidth), _imageHeight);
            PointF[] leftPoly =
            {
                ImageToScreen(imgTL),
                ImageToScreen(lTopHit),
                ImageToScreen(lBotHit),
                ImageToScreen(imgBL)
            };
            g.FillPolygon(maskBrush, leftPoly);
        }

        // Right margin quad clipped to page right side
        Line2d rightLine = new(topRight, botRight);
        if (rightLine.TryIntersect(new Line2d(imgTL, imgTR), out Vec2d rTopHit, out _) &&
            rightLine.TryIntersect(new Line2d(imgBL, imgBR), out Vec2d rBotHit, out _))
        {
            rTopHit = new Vec2d(System.Math.Clamp(rTopHit.X, 0, _imageWidth), 0);
            rBotHit = new Vec2d(System.Math.Clamp(rBotHit.X, 0, _imageWidth), _imageHeight);
            PointF[] rightPoly =
            {
                ImageToScreen(rTopHit),
                ImageToScreen(imgTR),
                ImageToScreen(imgBR),
                ImageToScreen(rBotHit)
            };
            g.FillPolygon(maskBrush, rightPoly);
        }
    }

    private void PaintXSplineHandles(Graphics g, XSpline spline, int curveIdx)
    {
        int n = spline.NumControlPoints;
        for (int i = 0; i < n; i++)
        {
            PointF pt = ImageToScreen(spline.ControlPointPosition(i));
            bool isEndpoint = (i == 0 || i == n - 1);
            bool isHovered = (_hoveredCurveIdx == curveIdx && _hoveredPointIdx == i) ||
                             (_draggingCurveIdx == curveIdx && _draggingPointIdx == i);

            float r = isHovered ? 6.5f : (isEndpoint ? 5.5f : 4.8f);
            RectangleF rect = new(pt.X - r, pt.Y - r, r * 2f, r * 2f);

            using (SolidBrush halo = new(Color.FromArgb(230, 255, 255, 255)))
            {
                g.FillEllipse(halo, rect.X - 1.5f, rect.Y - 1.5f, rect.Width + 3f, rect.Height + 3f);
            }

            using (SolidBrush fill = new(isHovered ? Color.FromArgb(255, 255, 60, 0) : Color.Red))
            {
                g.FillEllipse(fill, rect);
            }

            using (Pen border = new(Color.FromArgb(220, 110, 0, 0), 1.2f))
            {
                g.DrawEllipse(border, rect);
            }
        }

        // Cyan hover point when cursor is close to the curve (DewarpingView.cpp line 261: 0x00ffff)
        if (_hasCurveAddPreview && _addPreviewCurveIdx == curveIdx && _dragKind == DragKind.None)
        {
            float r = 5.0f;
            RectangleF rect = new(_addPreviewScreenPt.X - r, _addPreviewScreenPt.Y - r, r * 2f, r * 2f);
            using SolidBrush cyanBrush = new(Color.FromArgb(255, 0, 255, 255));
            using Pen darkRim = new(Color.FromArgb(220, 0, 90, 120), 1.3f);
            g.FillEllipse(cyanBrush, rect);
            g.DrawEllipse(darkRim, rect);
        }
    }

    private void DrawSubtlePreviewGrid(Graphics g)
    {
        float w = ClientSize.Width;
        float h = ClientSize.Height;
        PointF center = GetImageRotationOrigin();
        g.SmoothingMode = SmoothingMode.None;
        using Pen subtlePen = new(Color.FromArgb(45, 0, 110, 220), 1f);
        for (float y = center.Y; y > 0; y -= _gridCellSize)
        {
            g.DrawLine(subtlePen, 0, y, w, y);
        }
        for (float y = center.Y + _gridCellSize; y < h; y += _gridCellSize)
        {
            g.DrawLine(subtlePen, 0, y, w, y);
        }
    }

    private PointF GetImageRotationOrigin() =>
        new(MathF.Floor(0.5f * ClientSize.Width) + 0.5f, MathF.Floor(0.5f * ClientSize.Height) + 0.5f);

    private RectangleF GetRotationArcSquare()
    {
        float margin = DeskewHandleRadiusPx + 14f;
        RectangleF reduced = new(
            margin,
            margin,
            System.Math.Max(10f, ClientSize.Width - 2f * margin),
            System.Math.Max(10f, ClientSize.Height - 2f * margin));

        // Scale (1.0, m_maxRotationSin) into reduced keeping aspect ratio (exact port of ImageView::getRotationArcSquare)
        float scale = System.Math.Min(reduced.Width / 1.0f, reduced.Height / (float)MaxRotationSin);
        float side = scale;
        PointF c = new(reduced.Left + reduced.Width * 0.5f, reduced.Top + reduced.Height * 0.5f);
        return new RectangleF(c.X - side * 0.5f, c.Y - side * 0.5f, side, side);
    }

    private (PointF Left, PointF Right) GetRotationHandles(RectangleF arcSquare)
    {
        double rad = _deskewAngleDeg * Deg2Rad;
        float rotSin = (float)System.Math.Sin(rad);
        float rotCos = (float)System.Math.Cos(rad);
        float arcRadius = 0.5f * arcSquare.Width;
        PointF arcCenter = new(arcSquare.Left + arcRadius, arcSquare.Top + 0.5f * arcSquare.Height);

        PointF left = new(arcCenter.X - rotCos * arcRadius, arcCenter.Y - rotSin * arcRadius);
        PointF right = new(arcCenter.X + rotCos * arcRadius, arcCenter.Y + rotSin * arcRadius);
        return (left, right);
    }

    private int HitTestDeskewHandles(Point pt)
    {
        var (left, right) = GetRotationHandles(GetRotationArcSquare());
        float hitSq = DeskewHandleHitRadiusPx * DeskewHandleHitRadiusPx;

        float dxL = pt.X - left.X, dyL = pt.Y - left.Y;
        if (dxL * dxL + dyL * dyL <= hitSq) return 0;

        float dxR = pt.X - right.X, dyR = pt.Y - right.Y;
        if (dxR * dxR + dyR * dyR <= hitSq) return 1;

        return -1;
    }

    private void HandleDeskewMoveRequest(int idx, Point pos)
    {
        RectangleF arcSquare = GetRotationArcSquare();
        double arcRadius = 0.5 * arcSquare.Width;
        if (arcRadius < 5.0) return;

        double centerY = arcSquare.Top + 0.5 * arcSquare.Height;
        double relY = System.Math.Clamp(pos.Y - centerY, -arcRadius, arcRadius);
        double angleRad = System.Math.Asin(relY / arcRadius);
        if (idx == 0)
        {
            angleRad = -angleRad;
        }

        double angleDeg = System.Math.Clamp(angleRad * Rad2Deg, -MaxRotationDeg, MaxRotationDeg);
        if (System.Math.Abs(angleDeg - _deskewAngleDeg) > 1e-4)
        {
            _deskewAngleDeg = angleDeg;
            DeskewAngleDragging?.Invoke(this, _deskewAngleDeg);
            Invalidate();
        }
    }

    private void StepDeskewAngle(double deltaDeg)
    {
        double next = System.Math.Clamp(_deskewAngleDeg + deltaDeg, -MaxRotationDeg, MaxRotationDeg);
        if (System.Math.Abs(next - _deskewAngleDeg) > 1e-6)
        {
            _deskewAngleDeg = next;
            DeskewAngleCommitted?.Invoke(this, _deskewAngleDeg);
            Invalidate();
        }
    }

    /// <summary>
    /// Exact port of ScanTailor Advanced's InteractiveXSpline::controlPointMoveRequest:
    /// - Interior points move freely
    /// - Endpoints rotate and scale the entire spline relative to the opposite endpoint,
    ///   OR translate along Y / X axis when holding Ctrl / Shift!
    /// </summary>
    private void HandleSplineControlPointMove(int curveIdx, int pointIdx, Point screenPos, Keys modifiers)
    {
        XSpline spline = curveIdx == 0 ? _topSpline : _bottomSpline;
        int n = spline.NumControlPoints;
        if (pointIdx < 0 || pointIdx >= n) return;

        Vec2d storagePt = ScreenToImage(screenPos);
        storagePt = new Vec2d(
            System.Math.Clamp(storagePt.X, -_imageWidth * 0.25, _imageWidth * 1.25),
            System.Math.Clamp(storagePt.Y, -_imageHeight * 0.25, _imageHeight * 1.25));

        bool ctrl = (modifiers & Keys.Control) != 0;
        bool shift = (modifiers & Keys.Shift) != 0;
        bool modified = ctrl || shift;

        if (pointIdx > 0 && pointIdx < n - 1)
        {
            spline.MoveControlPoint(pointIdx, storagePt);
        }
        else
        {
            int originIdx = pointIdx == 0 ? n - 1 : 0;
            Vec2d origin = spline.ControlPointPosition(originIdx);
            Vec2d oldPos = spline.ControlPointPosition(pointIdx);
            Vec2d from = oldPos - origin;
            Vec2d to = storagePt - origin;

            if (from.SquaredNorm > 1.0)
            {
                if (!modified)
                {
                    // Similarity transform (rotation + uniform scale) mapping 'from' -> 'to' around 'origin'
                    double denom = from.SquaredNorm;
                    double cosS = (from.X * to.X + from.Y * to.Y) / denom;
                    double sinS = (from.X * to.Y - from.Y * to.X) / denom;

                    for (int i = 0; i < n; i++)
                    {
                        Vec2d rel = spline.ControlPointPosition(i) - origin;
                        Vec2d transformed = new(
                            cosS * rel.X - sinS * rel.Y,
                            sinS * rel.X + cosS * rel.Y);
                        spline.MoveControlPoint(i, origin + transformed);
                    }
                }
                else
                {
                    // Ctrl = vertical shift only; Shift = horizontal shift only
                    Vec2d shiftVec = storagePt - oldPos;
                    for (int i = 0; i < n; i++)
                    {
                        Vec2d cur = spline.ControlPointPosition(i);
                        Vec2d nextPt = shift
                            ? new Vec2d(cur.X + shiftVec.X, cur.Y)
                            : new Vec2d(cur.X, cur.Y + shiftVec.Y);
                        spline.MoveControlPoint(i, nextPt);
                    }
                }
            }
            else
            {
                Line2d line = new(origin, storagePt);
                for (int i = 0; i < n; i++)
                {
                    spline.MoveControlPoint(i, line.PointAt((double)i / (n - 1)));
                }
            }
        }

        DistortionModelDragging?.Invoke(this, EventArgs.Empty);
        Invalidate();
    }

    private bool TryDeleteControlPointAt(int curveIdx, int pointIdx)
    {
        if (curveIdx < 0) return false;
        XSpline spline = curveIdx == 0 ? _topSpline : _bottomSpline;
        if (pointIdx <= 0 || pointIdx >= spline.NumControlPoints - 1)
        {
            return false; // Endpoints cannot be deleted
        }

        spline.EraseControlPoint(pointIdx);
        _hoveredPointIdx = -1;
        DistortionModelCommitted?.Invoke(this, EventArgs.Empty);
        UpdateHover(_lastMousePos);
        Invalidate();
        return true;
    }

    private void UpdateHover(Point mousePos)
    {
        if (_spacePressed)
        {
            Cursor = Cursors.SizeAll;
            return;
        }

        if (_showFinalPreview)
        {
            Cursor = Cursors.Default;
            StatusTipChanged?.Invoke(this, "結果預覽模式：滾輪縮放、拖曳平移，確認文字行已完全水平後點擊「確定套用」");
            return;
        }

        if (_activeTab == ActiveFilterTab.Deskew)
        {
            int hit = HitTestDeskewHandles(mousePos);
            if (hit != _hoveredDeskewHandle)
            {
                _hoveredDeskewHandle = hit;
                Invalidate();
            }

            if (hit >= 0)
            {
                Cursor = Cursors.Hand;
                StatusTipChanged?.Invoke(this, "拖曳此藍色球形控制點以旋轉校正圖片");
            }
            else
            {
                Cursor = Cursors.Default;
                UpdateDefaultStatusTip();
            }
        }
        else
        {
            UpdateDewarpHover(mousePos);
        }
    }

    private void UpdateDewarpHover(Point mousePos)
    {
        if (_dewarpingMode == DewarpingMode.Off)
        {
            ClearHoverState();
            Cursor = Cursors.Default;
            StatusTipChanged?.Invoke(this, "曲面展平目前已關閉（請在右側面板選擇 Auto / Manual / Marginal 啟用 30×30 曲面網格）");
            return;
        }

        int prevCurve = _hoveredCurveIdx;
        int prevPt = _hoveredPointIdx;
        bool prevAdd = _hasCurveAddPreview;
        PointF prevAddPt = _addPreviewScreenPt;

        _hoveredCurveIdx = -1;
        _hoveredPointIdx = -1;
        _hasCurveAddPreview = false;
        _addPreviewCurveIdx = -1;

        float bestPtSq = SplinePointHitRadiusPx * SplinePointHitRadiusPx;
        XSpline[] splines = { _topSpline, _bottomSpline };

        for (int c = 0; c < 2; c++)
        {
            int n = splines[c].NumControlPoints;
            for (int i = 0; i < n; i++)
            {
                PointF sp = ImageToScreen(splines[c].ControlPointPosition(i));
                float dx = mousePos.X - sp.X;
                float dy = mousePos.Y - sp.Y;
                float sq = dx * dx + dy * dy;
                if (sq <= bestPtSq)
                {
                    bestPtSq = sq;
                    _hoveredCurveIdx = c;
                    _hoveredPointIdx = i;
                }
            }
        }

        if (_hoveredCurveIdx >= 0)
        {
            Cursor = Cursors.Hand;
            XSpline sp = splines[_hoveredCurveIdx];
            bool isEndpoint = _hoveredPointIdx == 0 || _hoveredPointIdx == sp.NumControlPoints - 1;
            StatusTipChanged?.Invoke(
                this,
                isEndpoint
                    ? "拖曳端點可整體旋轉/縮放曲線；按住 Ctrl 鎖定垂直平移、按住 Shift 鎖定水平平移"
                    : "拖曳紅點調整局部彎曲度；按 D 鍵或滑鼠右鍵可刪除此控制點");
        }
        else
        {
            // Check curve proximity for adding a new cyan control point
            Vec2d mouseImg = ScreenToImage(mousePos);
            float bestCurveSq = SplineCurveProximityPx * SplineCurveProximityPx;

            for (int c = 0; c < 2; c++)
            {
                if (splines[c].NumControlPoints < 2) continue;
                Vec2d closestImg = splines[c].PointClosestTo(mouseImg, out double t);
                PointF closestScreen = ImageToScreen(closestImg);
                float dx = mousePos.X - closestScreen.X;
                float dy = mousePos.Y - closestScreen.Y;
                float sq = dx * dx + dy * dy;
                if (sq <= bestCurveSq)
                {
                    bestCurveSq = sq;
                    _hasCurveAddPreview = true;
                    _addPreviewCurveIdx = c;
                    _addPreviewImagePt = closestImg;
                    _addPreviewScreenPt = closestScreen;
                    _addPreviewT = t;
                }
            }

            if (_hasCurveAddPreview)
            {
                Cursor = Cursors.Hand;
                StatusTipChanged?.Invoke(this, "點擊青色標記處以新增曲線控制點並立即拖曳");
            }
            else
            {
                Cursor = Cursors.Default;
                UpdateDefaultStatusTip();
            }
        }

        if (prevCurve != _hoveredCurveIdx ||
            prevPt != _hoveredPointIdx ||
            prevAdd != _hasCurveAddPreview ||
            (_hasCurveAddPreview && (System.Math.Abs(prevAddPt.X - _addPreviewScreenPt.X) > 0.5f ||
                                     System.Math.Abs(prevAddPt.Y - _addPreviewScreenPt.Y) > 0.5f)))
        {
            Invalidate();
        }
    }

    private void ClearHoverState()
    {
        _hoveredDeskewHandle = -1;
        _hoveredCurveIdx = -1;
        _hoveredPointIdx = -1;
        _hasCurveAddPreview = false;
        _addPreviewCurveIdx = -1;
    }

    private void UpdateDefaultStatusTip()
    {
        if (_showFinalPreview)
        {
            StatusTipChanged?.Invoke(this, "結果預覽模式：滾輪縮放、拖曳平移");
        }
        else if (_activeTab == ActiveFilterTab.Deskew)
        {
            StatusTipChanged?.Invoke(this, "拖曳左右藍色圓弧球點旋轉 | Ctrl+滾輪 旋轉 0.10° | Ctrl+Shift+滾輪 細微旋轉 0.05° | , / . 鍵微調");
        }
        else
        {
            StatusTipChanged?.Invoke(this, "拖曳紅點貼合彎曲文字行 | 點擊曲線新增控制點 | 游標移至紅點按 D 或右鍵刪除 | 滾輪縮放 · 拖曳平移");
        }
    }

    public PointF ImageToScreen(Vec2d imgPt)
    {
        float cx = ClientSize.Width * 0.5f + _panOffset.X;
        float cy = ClientSize.Height * 0.5f + _panOffset.Y;
        return new PointF(
            cx + (float)(imgPt.X - _imageWidth * 0.5) * _zoom,
            cy + (float)(imgPt.Y - _imageHeight * 0.5) * _zoom);
    }

    public Vec2d ScreenToImage(PointF screenPt)
    {
        float cx = ClientSize.Width * 0.5f + _panOffset.X;
        float cy = ClientSize.Height * 0.5f + _panOffset.Y;
        return new Vec2d(
            (screenPt.X - cx) / _zoom + _imageWidth * 0.5,
            (screenPt.Y - cy) / _zoom + _imageHeight * 0.5);
    }

    private PointF[] ToScreenArray(IReadOnlyList<Vec2d> poly)
    {
        PointF[] arr = new PointF[poly.Count];
        for (int i = 0; i < poly.Count; i++)
        {
            arr[i] = ImageToScreen(poly[i]);
        }
        return arr;
    }
}
