using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Windows.Forms;
using ScanTailor.Core.Dewarping;
using ScanTailor.Core.ImageProc;
using ScanTailor.Core.Math;
using ScanTailor.Core.SelectContent;

namespace ScanTailorPdnEffect.UI;

/// <summary>
/// Interactive viewport replicating ScanTailor Advanced's 3 core interactive views with Apple Studio dark styling:
/// 1. deskew::ImageView (20px translucent blue grid, central crosshair, +-45° rotation arcs &amp; aqua-sphere handles)
/// 2. select_content::ImageView (Orange Page Box with live mm / A4 badge + Blue Content Box, corner/edge resize,
///    Shift+drag box move, double-click local content edge snap, Right-Click / Del / Ins create or remove Content Box)
/// 3. output::DewarpingView (30x30 3D-projected cylindrical mesh grid, interactive Top &amp; Bottom XSplines)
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
    private const float BoxCornerHitRadiusPx = 11.0f;
    private const float BoxEdgeHitTolerancePx = 7.5f;

    [Flags]
    private enum BoxEdgeMask
    {
        None = 0,
        Left = 1,
        Right = 2,
        Top = 4,
        Bottom = 8,
        MoveAll = 16
    }

    private enum BoxTarget
    {
        None = 0,
        Content = 1,
        Page = 2
    }

    private const int BitmapPadPx = 24;

    private Bitmap? _sourceBitmap;
    private Bitmap? _deskewedBitmap;
    private Bitmap? _previewResultBitmap;
    private BgraImage? _deskewedBgraRef;
    private bool _sourceHasAlpha;
    private bool _deskewedHasAlpha;
    private bool _previewHasAlpha;

    private int _imageWidth = 1;
    private int _imageHeight = 1;
    private double _dpiX = 300.0;
    private double _dpiY = 300.0;

    // Viewport pan & zoom
    private float _zoom = 1.0f;
    private PointF _panOffset = PointF.Empty;
    private bool _autoFitPending = true;

    // Active tab & parameters
    private ActiveFilterTab _activeTab = ActiveFilterTab.Deskew;
    private bool _showFinalPreview;

    // Stage 1: Deskew
    private double _deskewAngleDeg;
    private int _gridCellSize = 20;

    // Stage 2: Select Content (Page Box & Content Box)
    private BoxDetectMode _pageBoxMode = BoxDetectMode.Disabled;
    private Rect2d _pageRect;
    private BoxDetectMode _contentBoxMode = BoxDetectMode.Disabled;
    private Rect2d _contentRect;

    // Stage 3: Dewarping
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
        SelectBoxResizeOrMove,
        SplineControlPoint
    }

    private DragKind _dragKind = DragKind.None;
    private Point _mouseDownPos;
    private Point _lastMousePos;
    private bool _spacePressed;
    private bool _pannedDuringMouseDown;

    // Deskew hover/drag (0 = left handle, 1 = right handle)
    private int _hoveredDeskewHandle = -1;
    private int _draggingDeskewHandle = -1;

    // Select Content hover/drag
    private BoxTarget _hoveredBoxTarget = BoxTarget.None;
    private BoxEdgeMask _hoveredBoxEdges = BoxEdgeMask.None;
    private BoxTarget _draggingBoxTarget = BoxTarget.None;
    private BoxEdgeMask _draggingBoxEdges = BoxEdgeMask.None;
    private Rect2d _dragStartRect;
    private Vec2d _dragStartMouseImg;
    private readonly ContextMenuStrip _contentContextMenu;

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

    public event EventHandler<Rect2d>? PageRectDragging;
    public event EventHandler<Rect2d>? PageRectCommitted;
    public event EventHandler<Rect2d>? ContentRectDragging;
    public event EventHandler<Rect2d>? ContentRectCommitted;
    public event EventHandler<Vec2d>? CreateContentBoxRequested;
    public event EventHandler? RemoveContentBoxRequested;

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
        BackColor = AppleTheme.CanvasBg;
        TabStop = true;

        _contentContextMenu = new ContextMenuStrip
        {
            BackColor = AppleTheme.CardBg,
            ForeColor = AppleTheme.TextPrimary,
            ShowImageMargin = false
        };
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
    public BoxDetectMode PageBoxMode
    {
        get => _pageBoxMode;
        set
        {
            if (_pageBoxMode != value)
            {
                _pageBoxMode = value;
                Invalidate();
            }
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Rect2d PageRect
    {
        get => _pageRect;
        set
        {
            _pageRect = value;
            Invalidate();
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public BoxDetectMode ContentBoxMode
    {
        get => _contentBoxMode;
        set
        {
            if (_contentBoxMode != value)
            {
                _contentBoxMode = value;
                Invalidate();
            }
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Rect2d ContentRect
    {
        get => _contentRect;
        set
        {
            _contentRect = value;
            Invalidate();
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public double DpiX
    {
        get => _dpiX;
        set
        {
            _dpiX = value > 10.0 ? value : 300.0;
            Invalidate();
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public double DpiY
    {
        get => _dpiY;
        set
        {
            _dpiY = value > 10.0 ? value : 300.0;
            Invalidate();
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

    public int ImageWidth => _imageWidth;
    public int ImageHeight => _imageHeight;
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
        _sourceBitmap = BgraImageToPaddedPArgbBitmap(src, out _sourceHasAlpha);
        _imageWidth = src.Width;
        _imageHeight = src.Height;
        _autoFitPending = true;
        FitToViewport();
        Invalidate();
    }

    public void SetDeskewedImage(BgraImage deskewed)
    {
        _deskewedBgraRef = deskewed;
        _deskewedBitmap?.Dispose();
        _deskewedBitmap = BgraImageToPaddedPArgbBitmap(deskewed, out _deskewedHasAlpha);
        Invalidate();
    }

    public void SetPreviewResultImage(BgraImage? preview)
    {
        _previewResultBitmap?.Dispose();
        if (preview != null)
        {
            _previewResultBitmap = BgraImageToPaddedPArgbBitmap(preview, out _previewHasAlpha);
        }
        else
        {
            _previewResultBitmap = null;
            _previewHasAlpha = false;
        }
        Invalidate();
    }

    public void FitToViewport()
    {
        if (ClientSize.Width <= 20 || ClientSize.Height <= 20 || _imageWidth <= 0 || _imageHeight <= 0)
        {
            _autoFitPending = true;
            return;
        }

        // Include PageRect extent if PageBox is larger than image (e.g. A4 framing on smaller image)
        double spanW = _imageWidth;
        double spanH = _imageHeight;
        if (_activeTab == ActiveFilterTab.SelectContent && _pageBoxMode != BoxDetectMode.Disabled && !_pageRect.IsEmpty)
        {
            spanW = System.Math.Max(spanW, _pageRect.Width);
            spanH = System.Math.Max(spanH, _pageRect.Height);
        }

        float margin = 48f;
        float availW = System.Math.Max(32f, ClientSize.Width - margin * 2f);
        float availH = System.Math.Max(32f, ClientSize.Height - margin * 2f);
        _zoom = System.Math.Clamp(System.Math.Min(availW / (float)spanW, availH / (float)spanH), 0.05f, 16.0f);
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

        float ratio = clamped / _zoom;
        _panOffset = new PointF(
            (anchor.X - center.X) * (1f - ratio) + _panOffset.X * ratio,
            (anchor.Y - center.Y) * (1f - ratio) + _panOffset.Y * ratio);
        _zoom = clamped;

        ViewportChanged?.Invoke(this, EventArgs.Empty);
        Invalidate();
    }

    /// <summary>
    /// Surrounds the image with a 24px transparent (0x00000000) premultiplied-alpha border in Format32bppPArgb.
    /// This shifts GDI+ DrawImage's aliased quad clip out into empty transparent air so HighQualityBilinear
    /// smoothly antialiases all 4 outer edges of the rotated document across 1 full screen pixel at every zoom level.
    /// </summary>
    public static unsafe Bitmap BgraImageToPaddedPArgbBitmap(BgraImage img, out bool hasTransparency)
    {
        int w = img.Width;
        int h = img.Height;
        int paddedW = w + BitmapPadPx * 2;
        int paddedH = h + BitmapPadPx * 2;
        bool foundAlpha = false;

        Bitmap bmp = new(paddedW, paddedH, PixelFormat.Format32bppPArgb);
        BitmapData data = bmp.LockBits(
            new Rectangle(0, 0, paddedW, paddedH),
            ImageLockMode.WriteOnly,
            PixelFormat.Format32bppPArgb);
        try
        {
            byte* dstBase = (byte*)data.Scan0;
            int dstStride = data.Stride;
            long totalBytes = (long)dstStride * paddedH;
            new Span<byte>(dstBase, (int)totalBytes).Clear();

            fixed (uint* srcBase = img.Data)
            {
                for (int y = 0; y < h; y++)
                {
                    uint* srcRow = srcBase + (long)y * w;
                    uint* dstRow = (uint*)(dstBase + (long)(y + BitmapPadPx) * dstStride) + BitmapPadPx;

                    for (int x = 0; x < w; x++)
                    {
                        uint px = srcRow[x];
                        uint a = px >> 24;
                        if (a == 255)
                        {
                            dstRow[x] = px;
                        }
                        else if (a == 0)
                        {
                            foundAlpha = true;
                            dstRow[x] = 0;
                        }
                        else
                        {
                            foundAlpha = true;
                            uint b = ((px & 0xFF) * a + 127) / 255;
                            uint g = (((px >> 8) & 0xFF) * a + 127) / 255;
                            uint r = (((px >> 16) & 0xFF) * a + 127) / 255;
                            dstRow[x] = (a << 24) | (r << 16) | (g << 8) | b;
                        }
                    }
                }
            }
        }
        finally
        {
            bmp.UnlockBits(data);
        }

        hasTransparency = foundAlpha;
        return bmp;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _sourceBitmap?.Dispose();
            _deskewedBitmap?.Dispose();
            _previewResultBitmap?.Dispose();
            _contentContextMenu.Dispose();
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
        if (keyCode is Keys.Oemcomma or Keys.OemPeriod or Keys.D or Keys.Delete or Keys.Insert or Keys.N
            or Keys.Left or Keys.Right or Keys.Up or Keys.Down)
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

        if (_showFinalPreview)
        {
            return;
        }

        // Deskew shortcuts: ',' -> -0.10°, '.' -> +0.10°
        if (_activeTab == ActiveFilterTab.Deskew)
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

        // Select Content shortcuts: Delete removes Content Box, Insert / N creates Content Box
        if (_activeTab == ActiveFilterTab.SelectContent)
        {
            if (e.KeyCode == Keys.Delete && _contentBoxMode != BoxDetectMode.Disabled && !_contentRect.IsEmpty)
            {
                RemoveContentBoxRequested?.Invoke(this, EventArgs.Empty);
                e.Handled = true;
                return;
            }
            if (e.KeyCode is Keys.Insert or Keys.N && (_contentBoxMode == BoxDetectMode.Disabled || _contentRect.IsEmpty))
            {
                CreateContentBoxRequested?.Invoke(this, ScreenToImage(_lastMousePos));
                e.Handled = true;
                return;
            }
        }

        // Dewarping shortcut: 'D' deletes interior control point under mouse
        if (_activeTab == ActiveFilterTab.Dewarping && e.KeyCode == Keys.D)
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
        else if (e.KeyCode == Keys.ShiftKey && _activeTab == ActiveFilterTab.SelectContent && _dragKind == DragKind.None)
        {
            UpdateHover(_lastMousePos);
        }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);

        Keys mods = ModifierKeys;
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
        _mouseDownPos = e.Location;
        _lastMousePos = e.Location;
        _pannedDuringMouseDown = false;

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

        if (!_showFinalPreview && _activeTab == ActiveFilterTab.SelectContent && e.Button == MouseButtons.Left)
        {
            HitTestSelectContentBoxes(e.Location, ModifierKeys, out BoxTarget target, out BoxEdgeMask edges);
            if (target != BoxTarget.None && edges != BoxEdgeMask.None)
            {
                _dragKind = DragKind.SelectBoxResizeOrMove;
                _draggingBoxTarget = target;
                _draggingBoxEdges = edges;
                _dragStartRect = target == BoxTarget.Content ? _contentRect : _pageRect;
                _dragStartMouseImg = ScreenToImage(e.Location);
                Cursor = GetCursorForBoxEdges(edges);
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
                int dx = e.X - prevPos.X;
                int dy = e.Y - prevPos.Y;
                if (System.Math.Abs(e.X - _mouseDownPos.X) > 3 || System.Math.Abs(e.Y - _mouseDownPos.Y) > 3)
                {
                    _pannedDuringMouseDown = true;
                }
                _panOffset = new PointF(_panOffset.X + dx, _panOffset.Y + dy);
                ViewportChanged?.Invoke(this, EventArgs.Empty);
                Invalidate();
                return;

            case DragKind.DeskewHandle:
                HandleDeskewMoveRequest(_draggingDeskewHandle, e.Location);
                return;

            case DragKind.SelectBoxResizeOrMove:
                HandleSelectBoxDrag(e.Location);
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
        else if (_dragKind == DragKind.SelectBoxResizeOrMove)
        {
            BoxTarget target = _draggingBoxTarget;
            _dragKind = DragKind.None;
            _draggingBoxTarget = BoxTarget.None;
            _draggingBoxEdges = BoxEdgeMask.None;

            if (target == BoxTarget.Page)
            {
                PageRectCommitted?.Invoke(this, _pageRect);
            }
            else if (target == BoxTarget.Content)
            {
                ContentRectCommitted?.Invoke(this, _contentRect);
            }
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

            // Right-click without panning in Select Content tab opens ScanTailor's Create / Remove Content Box menu
            if (e.Button == MouseButtons.Right &&
                !_pannedDuringMouseDown &&
                !_showFinalPreview &&
                _activeTab == ActiveFilterTab.SelectContent)
            {
                ShowSelectContentContextMenu(e.Location);
            }
        }

        UpdateHover(e.Location);
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (e.Button == MouseButtons.Middle)
        {
            FitToViewport();
            return;
        }

        // ScanTailor select_content::ImageView::mouseDoubleClickEvent:
        // Double-clicking near or outside Content Box snaps/adjusts nearest edge to local foreground content!
        if (e.Button == MouseButtons.Left &&
            !_showFinalPreview &&
            _activeTab == ActiveFilterTab.SelectContent &&
            _contentBoxMode != BoxDetectMode.Disabled &&
            !_contentRect.IsEmpty &&
            _deskewedBgraRef != null)
        {
            TrySnapContentEdgeAtClick(e.Location, ModifierKeys);
        }
    }

    private void ShowSelectContentContextMenu(Point clickScreenPos)
    {
        _contentContextMenu.Items.Clear();
        Vec2d clickImgPos = ScreenToImage(clickScreenPos);

        if (_contentBoxMode != BoxDetectMode.Disabled && !_contentRect.IsEmpty)
        {
            ToolStripMenuItem removeItem = new("移除內容框 (Remove Content Box)   [Del]")
            {
                ForeColor = Color.FromArgb(255, 110, 105)
            };
            removeItem.Click += (_, _) => RemoveContentBoxRequested?.Invoke(this, EventArgs.Empty);
            _contentContextMenu.Items.Add(removeItem);
        }
        else
        {
            ToolStripMenuItem createItem = new("在此處建立內容框 (Create Content Box)   [Ins]")
            {
                ForeColor = Color.FromArgb(135, 205, 255)
            };
            createItem.Click += (_, _) => CreateContentBoxRequested?.Invoke(this, clickImgPos);
            _contentContextMenu.Items.Add(createItem);
        }

        _contentContextMenu.Show(this, clickScreenPos);
    }

    private void TrySnapContentEdgeAtClick(Point screenPos, Keys mods)
    {
        if (_deskewedBgraRef == null || _contentRect.IsEmpty)
        {
            return;
        }

        Vec2d pos = ScreenToImage(screenPos);
        double radiusImg = System.Math.Max(18.0, 28.0 / _zoom);
        Rect2d searchRect = new(pos.X - radiusImg, pos.Y - radiusImg, radiusImg * 2.0, radiusImg * 2.0);
        if (_pageBoxMode != BoxDetectMode.Disabled && !_pageRect.IsEmpty)
        {
            searchRect = SelectContentFinder.IntersectRects(searchRect, _pageRect);
        }

        Rect2d found = SelectContentFinder.FindLocalContentInArea(_deskewedBgraRef, searchRect);
        bool hasContent = !found.IsEmpty;

        bool ctrl = (mods & Keys.Control) != 0;
        bool shift = (mods & Keys.Shift) != 0;
        bool onlyHorizEdge = shift && !ctrl;
        bool onlyVertEdge = ctrl && !shift;

        double left = _contentRect.Left;
        double top = _contentRect.Top;
        double right = _contentRect.Right;
        double bottom = _contentRect.Bottom;

        double dLeft = onlyHorizEdge ? double.MaxValue : System.Math.Abs(pos.X - left);
        double dRight = onlyHorizEdge ? double.MaxValue : System.Math.Abs(pos.X - right);
        double dTop = onlyVertEdge ? double.MaxValue : System.Math.Abs(pos.Y - top);
        double dBottom = onlyVertEdge ? double.MaxValue : System.Math.Abs(pos.Y - bottom);

        double minDist = System.Math.Min(System.Math.Min(dLeft, dRight), System.Math.Min(dTop, dBottom));
        if (minDist == double.MaxValue)
        {
            return;
        }

        if (minDist == dLeft)
        {
            left = hasContent ? found.Left : pos.X;
        }
        else if (minDist == dRight)
        {
            right = hasContent ? found.Right : pos.X;
        }
        else if (minDist == dTop)
        {
            top = hasContent ? found.Top : pos.Y;
        }
        else
        {
            bottom = hasContent ? found.Bottom : pos.Y;
        }

        if (right - left >= 10.0 && bottom - top >= 10.0)
        {
            Rect2d updated = new(left, top, right - left, bottom - top);
            if (_pageBoxMode != BoxDetectMode.Disabled && !_pageRect.IsEmpty)
            {
                updated = SelectContentFinder.IntersectRects(updated, _pageRect);
            }
            if (!updated.IsEmpty)
            {
                _contentRect = updated;
                ContentRectCommitted?.Invoke(this, _contentRect);
                Invalidate();
            }
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(BackColor);

        Bitmap? activeBmp;
        bool activeHasAlpha;
        if (_showFinalPreview)
        {
            if (_previewResultBitmap != null)
            {
                activeBmp = _previewResultBitmap;
                activeHasAlpha = _previewHasAlpha;
            }
            else if (_deskewedBitmap != null)
            {
                activeBmp = _deskewedBitmap;
                activeHasAlpha = _deskewedHasAlpha;
            }
            else
            {
                activeBmp = _sourceBitmap;
                activeHasAlpha = _sourceHasAlpha;
            }
        }
        else if (_activeTab == ActiveFilterTab.Deskew)
        {
            activeBmp = _sourceBitmap;
            activeHasAlpha = _sourceHasAlpha;
        }
        else
        {
            activeBmp = _deskewedBitmap ?? _sourceBitmap;
            activeHasAlpha = _deskewedBitmap != null ? _deskewedHasAlpha : _sourceHasAlpha;
        }

        if (activeBmp == null)
        {
            return;
        }

        // 1. Draw the page bitmap in viewport coordinates with antialiased outer edges
        DrawPageBitmap(
            g,
            activeBmp,
            activeHasAlpha,
            rotateLiveForDeskew: !_showFinalPreview && _activeTab == ActiveFilterTab.Deskew);

        // 2. Draw interactive stage overlay
        if (_showFinalPreview)
        {
            DrawSubtlePreviewGrid(g);
            return;
        }

        switch (_activeTab)
        {
            case ActiveFilterTab.Deskew:
                DrawScanTailorDeskewOverlay(g);
                break;

            case ActiveFilterTab.SelectContent:
                DrawSelectContentOverlay(g);
                break;

            case ActiveFilterTab.Dewarping:
                DrawScanTailorDewarpOverlay(g);
                break;
        }
    }

    private void DrawPageBitmap(Graphics g, Bitmap bmp, bool hasAlpha, bool rotateLiveForDeskew)
    {
        GraphicsState state = g.Save();
        try
        {
            bool isTilted = rotateLiveForDeskew && System.Math.Abs(_deskewAngleDeg) > 1e-6;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = (_zoom < 2.5f || isTilted)
                ? InterpolationMode.HighQualityBilinear
                : InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            PointF viewCenter = new(ClientSize.Width * 0.5f + _panOffset.X, ClientSize.Height * 0.5f + _panOffset.Y);
            g.TranslateTransform(viewCenter.X, viewCenter.Y);
            g.ScaleTransform(_zoom, _zoom);
            if (isTilted)
            {
                g.RotateTransform((float)_deskewAngleDeg);
            }
            g.TranslateTransform(-_imageWidth * 0.5f, -_imageHeight * 0.5f);

            // Soft Apple studio drop shadow under scanned page
            using (SolidBrush shadow = new(Color.FromArgb(135, 0, 0, 0)))
            {
                g.FillRectangle(shadow, 5f / _zoom, 6f / _zoom, _imageWidth, _imageHeight);
            }

            // Only draw checkerboard backdrop when image actually contains transparent pixels
            if (hasAlpha)
            {
                using HatchBrush checker = new(HatchStyle.LargeCheckerBoard, Color.FromArgb(205, 205, 205), Color.FromArgb(238, 238, 238));
                g.FillRectangle(checker, 0, 0, _imageWidth, _imageHeight);
            }

            // Draw the 24px transparent-padded Format32bppPArgb bitmap so all 4 rotated edges are smoothly antialiased
            g.DrawImage(
                bmp,
                -BitmapPadPx,
                -BitmapPadPx,
                _imageWidth + BitmapPadPx * 2,
                _imageHeight + BitmapPadPx * 2);
        }
        finally
        {
            g.Restore(state);
        }
    }

    /// <summary>
    /// Renders ScanTailor's Select Content interactive boxes (Page Box in Apple System Orange + Content Box in Apple System Blue)
    /// with macOS Preview-style outside vignette dimming and live physical mm / A4 floating dimension badges.
    /// </summary>
    private void DrawSelectContentOverlay(Graphics g)
    {
        bool hasPage = _pageBoxMode != BoxDetectMode.Disabled && !_pageRect.IsEmpty;
        bool hasContent = _contentBoxMode != BoxDetectMode.Disabled && !_contentRect.IsEmpty;

        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        RectangleF imgScreen = RectImageToScreen(new Rect2d(0, 0, _imageWidth, _imageHeight));

        // 1. Subtle dark vignette outside active keep-area so cleaned scanner borders are immediately clear
        if (hasPage || hasContent)
        {
            Rect2d keep = new(0, 0, _imageWidth, _imageHeight);
            if (hasPage) keep = SelectContentFinder.IntersectRects(keep, _pageRect);
            if (hasContent) keep = SelectContentFinder.IntersectRects(keep, _contentRect);

            using Region dimRegion = new(imgScreen);
            if (!keep.IsEmpty)
            {
                dimRegion.Exclude(RectImageToScreen(keep));
            }
            using SolidBrush dimBrush = new(Color.FromArgb(120, 10, 10, 14));
            g.FillRegion(dimBrush, dimRegion);
        }

        // 2. Draw Page Box (Orange #FF9F0A)
        if (hasPage)
        {
            RectangleF pageScr = RectImageToScreen(_pageRect);

            using (Pen outerDash = new(Color.FromArgb(90, 255, 159, 10), 1f) { DashStyle = DashStyle.Dash })
            {
                DrawRuleOfThirdsTicks(g, pageScr, outerDash);
            }

            using (Pen pagePen = new(AppleTheme.AccentOrange, 2.0f))
            {
                g.DrawRectangle(pagePen, pageScr.X, pageScr.Y, pageScr.Width, pageScr.Height);
            }

            bool pageHovered = _hoveredBoxTarget == BoxTarget.Page || _draggingBoxTarget == BoxTarget.Page;
            BoxEdgeMask activeEdges = _draggingBoxTarget == BoxTarget.Page
                ? _draggingBoxEdges
                : (_hoveredBoxTarget == BoxTarget.Page ? _hoveredBoxEdges : BoxEdgeMask.None);
            DrawAppleBoxHandles(g, pageScr, AppleTheme.AccentOrange, pageHovered, activeEdges);

            var (wMm, hMm) = PhysSizeCalc.PixelsToMm(_pageRect.Width, _pageRect.Height, _dpiX, _dpiY);
            bool isA4Portrait = System.Math.Abs(wMm - 210.0) <= 0.6 && System.Math.Abs(hMm - 297.0) <= 0.6;
            bool isA4Landscape = System.Math.Abs(wMm - 297.0) <= 0.6 && System.Math.Abs(hMm - 210.0) <= 0.6;
            string a4Tag = isA4Portrait ? " · A4" : (isA4Landscape ? " · A4 橫向" : "");
            string modeTag = _pageBoxMode == BoxDetectMode.Auto ? "Auto" : "Manual";
            string badge = $"Page ({modeTag}) · {wMm:F1} × {hMm:F1} mm{a4Tag}";

            PointF badgePos = new(pageScr.Left, System.Math.Max(6f, pageScr.Top - 26f));
            DrawFloatingPillBadge(g, badge, badgePos, AppleTheme.AccentOrange, alignRight: false);
        }

        // 3. Draw Content Box (Apple System Blue #0A84FF, matching ScanTailor's blue content rect)
        if (hasContent)
        {
            RectangleF contentScr = RectImageToScreen(_contentRect);

            using (SolidBrush contentFill = new(Color.FromArgb(26, 10, 132, 255)))
            using (Pen contentPen = new(AppleTheme.AccentBlue, 1.85f))
            {
                g.FillRectangle(contentFill, contentScr);
                g.DrawRectangle(contentPen, contentScr.X, contentScr.Y, contentScr.Width, contentScr.Height);
            }

            bool contentHovered = _hoveredBoxTarget == BoxTarget.Content || _draggingBoxTarget == BoxTarget.Content;
            BoxEdgeMask activeEdges = _draggingBoxTarget == BoxTarget.Content
                ? _draggingBoxEdges
                : (_hoveredBoxTarget == BoxTarget.Content ? _hoveredBoxEdges : BoxEdgeMask.None);
            DrawAppleBoxHandles(g, contentScr, AppleTheme.AccentBlue, contentHovered, activeEdges);

            var (cwMm, chMm) = PhysSizeCalc.PixelsToMm(_contentRect.Width, _contentRect.Height, _dpiX, _dpiY);
            string modeTag = _contentBoxMode == BoxDetectMode.Auto ? "Auto" : "Manual";
            string badge = $"Content ({modeTag}) · {cwMm:F1} × {chMm:F1} mm";

            PointF badgePos = new(contentScr.Right, System.Math.Min(ClientSize.Height - 26f, contentScr.Bottom + 6f));
            DrawFloatingPillBadge(g, badge, badgePos, AppleTheme.AccentBlue, alignRight: true);
        }

        // If neither box is enabled yet, display a clean subtle Apple hint pill at top-center of viewport
        if (!hasPage && !hasContent)
        {
            const string hint = "請在右側選擇 Page Box（支援 Auto 與 Manual A4 210×297 mm）或 Content Box（Auto 自動框選正文）";
            using Font f = new("Segoe UI", 8.25F, FontStyle.Bold);
            SizeF sz = g.MeasureString(hint, f);
            PointF pos = new((ClientSize.Width - (sz.Width + 28f)) * 0.5f, 12f);
            DrawFloatingPillBadge(g, hint, pos, Color.FromArgb(150, 150, 160), alignRight: false);
        }
    }

    private static void DrawRuleOfThirdsTicks(Graphics g, RectangleF r, Pen pen)
    {
        if (r.Width < 40f || r.Height < 40f) return;
        float cx = r.Left + r.Width * 0.5f;
        float cy = r.Top + r.Height * 0.5f;
        g.DrawLine(pen, cx - 8f, cy, cx + 8f, cy);
        g.DrawLine(pen, cx, cy - 8f, cx, cy + 8f);
    }

    private static void DrawAppleBoxHandles(Graphics g, RectangleF r, Color accent, bool boxActive, BoxEdgeMask activeEdges)
    {
        // 4 corners
        DrawSingleBoxHandle(g, r.Left, r.Top, accent, activeEdges == (BoxEdgeMask.Left | BoxEdgeMask.Top));
        DrawSingleBoxHandle(g, r.Right, r.Top, accent, activeEdges == (BoxEdgeMask.Right | BoxEdgeMask.Top));
        DrawSingleBoxHandle(g, r.Right, r.Bottom, accent, activeEdges == (BoxEdgeMask.Right | BoxEdgeMask.Bottom));
        DrawSingleBoxHandle(g, r.Left, r.Bottom, accent, activeEdges == (BoxEdgeMask.Left | BoxEdgeMask.Bottom));

        // 4 mid-edge handles if box is wide/tall enough
        if (r.Width >= 36f)
        {
            float mx = r.Left + r.Width * 0.5f;
            DrawSingleBoxHandle(g, mx, r.Top, accent, activeEdges == BoxEdgeMask.Top, isMidEdge: true, horizontalEdge: true);
            DrawSingleBoxHandle(g, mx, r.Bottom, accent, activeEdges == BoxEdgeMask.Bottom, isMidEdge: true, horizontalEdge: true);
        }
        if (r.Height >= 36f)
        {
            float my = r.Top + r.Height * 0.5f;
            DrawSingleBoxHandle(g, r.Left, my, accent, activeEdges == BoxEdgeMask.Left, isMidEdge: true, horizontalEdge: false);
            DrawSingleBoxHandle(g, r.Right, my, accent, activeEdges == BoxEdgeMask.Right, isMidEdge: true, horizontalEdge: false);
        }

        if (boxActive && activeEdges == BoxEdgeMask.MoveAll)
        {
            float cx = r.Left + r.Width * 0.5f;
            float cy = r.Top + r.Height * 0.5f;
            DrawSingleBoxHandle(g, cx, cy, accent, isHighlighted: true);
        }
    }

    private static void DrawSingleBoxHandle(
        Graphics g,
        float x,
        float y,
        Color accent,
        bool isHighlighted,
        bool isMidEdge = false,
        bool horizontalEdge = false)
    {
        float hw = isMidEdge ? (horizontalEdge ? 7.5f : 3.5f) : 4.8f;
        float hh = isMidEdge ? (horizontalEdge ? 3.5f : 7.5f) : 4.8f;
        if (isHighlighted)
        {
            hw += 1.6f;
            hh += 1.6f;
        }

        RectangleF rect = new(x - hw, y - hh, hw * 2f, hh * 2f);
        using (SolidBrush shadow = new(Color.FromArgb(110, 0, 0, 0)))
        {
            RectangleF sRect = new(rect.X + 0.6f, rect.Y + 1.2f, rect.Width, rect.Height);
            using GraphicsPath sp = AppleTheme.CreateRoundRect(sRect, System.Math.Min(hw, hh));
            g.FillPath(shadow, sp);
        }

        using (GraphicsPath p = AppleTheme.CreateRoundRect(rect, System.Math.Min(hw, hh)))
        using (SolidBrush fill = new(isHighlighted ? accent : Color.White))
        using (Pen rim = new(isHighlighted ? Color.White : accent, 1.6f))
        {
            g.FillPath(fill, p);
            g.DrawPath(rim, p);
        }
    }

    private void DrawFloatingPillBadge(Graphics g, string text, PointF anchor, Color accent, bool alignRight)
    {
        using Font font = new("Segoe UI", 8.25F, FontStyle.Bold);
        SizeF sz = g.MeasureString(text, font);
        float w = sz.Width + 28f;
        float h = 22f;
        float rawX = alignRight ? (anchor.X - w) : anchor.X;
        float x = System.Math.Clamp(rawX, 6f, System.Math.Max(6f, ClientSize.Width - w - 6f));
        float y = System.Math.Clamp(anchor.Y, 6f, System.Math.Max(6f, ClientSize.Height - h - 6f));
        RectangleF pill = new(x, y, w, h);

        using (GraphicsPath path = AppleTheme.CreateRoundRect(pill, 11f))
        using (SolidBrush bg = new(Color.FromArgb(228, 24, 24, 28)))
        using (Pen border = new(Color.FromArgb(190, accent.R, accent.G, accent.B), 1.15f))
        {
            g.FillPath(bg, path);
            g.DrawPath(border, path);
        }

        // Accent dot on left
        using (SolidBrush dot = new(accent))
        {
            g.FillEllipse(dot, pill.X + 7.5f, pill.Y + (h - 6f) * 0.5f, 6f, 6f);
        }

        RectangleF textRect = new(pill.X + 17f, pill.Y, pill.Width - 20f, pill.Height);
        using SolidBrush textBrush = new(AppleTheme.TextPrimary);
        using StringFormat sf = new()
        {
            Alignment = StringAlignment.Near,
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap
        };
        g.DrawString(text, font, textBrush, textRect, sf);
    }

    private void HitTestSelectContentBoxes(Point mousePos, Keys mods, out BoxTarget target, out BoxEdgeMask edges)
    {
        target = BoxTarget.None;
        edges = BoxEdgeMask.None;

        bool hasContent = _contentBoxMode != BoxDetectMode.Disabled && !_contentRect.IsEmpty;
        bool hasPage = _pageBoxMode != BoxDetectMode.Disabled && !_pageRect.IsEmpty;

        RectangleF contentScr = hasContent ? RectImageToScreen(_contentRect) : RectangleF.Empty;
        RectangleF pageScr = hasPage ? RectImageToScreen(_pageRect) : RectangleF.Empty;

        // 1. Shift + drag inside box translates entire box
        if ((mods & Keys.Shift) != 0)
        {
            if (hasContent && contentScr.Contains(mousePos))
            {
                target = BoxTarget.Content;
                edges = BoxEdgeMask.MoveAll;
                return;
            }
            if (hasPage && pageScr.Contains(mousePos))
            {
                target = BoxTarget.Page;
                edges = BoxEdgeMask.MoveAll;
                return;
            }
        }

        // 2. Priority matching ScanTailor ImageView: Content corners -> Content edges -> Page corners -> Page edges
        if (hasContent)
        {
            BoxEdgeMask cCorners = HitTestBoxCorners(contentScr, mousePos);
            if (cCorners != BoxEdgeMask.None)
            {
                target = BoxTarget.Content;
                edges = cCorners;
                return;
            }
        }

        if (hasPage)
        {
            BoxEdgeMask pCorners = HitTestBoxCorners(pageScr, mousePos);
            if (pCorners != BoxEdgeMask.None)
            {
                target = BoxTarget.Page;
                edges = pCorners;
                return;
            }
        }

        if (hasContent)
        {
            BoxEdgeMask cEdges = HitTestBoxEdges(contentScr, mousePos);
            if (cEdges != BoxEdgeMask.None)
            {
                target = BoxTarget.Content;
                edges = cEdges;
                return;
            }
        }

        if (hasPage)
        {
            BoxEdgeMask pEdges = HitTestBoxEdges(pageScr, mousePos);
            if (pEdges != BoxEdgeMask.None)
            {
                target = BoxTarget.Page;
                edges = pEdges;
            }
        }
    }

    private static BoxEdgeMask HitTestBoxCorners(RectangleF r, Point pt)
    {
        float tol = BoxCornerHitRadiusPx;
        bool nearL = System.Math.Abs(pt.X - r.Left) <= tol;
        bool nearR = System.Math.Abs(pt.X - r.Right) <= tol;
        bool nearT = System.Math.Abs(pt.Y - r.Top) <= tol;
        bool nearB = System.Math.Abs(pt.Y - r.Bottom) <= tol;

        if (nearL && nearT) return BoxEdgeMask.Left | BoxEdgeMask.Top;
        if (nearR && nearT) return BoxEdgeMask.Right | BoxEdgeMask.Top;
        if (nearR && nearB) return BoxEdgeMask.Right | BoxEdgeMask.Bottom;
        if (nearL && nearB) return BoxEdgeMask.Left | BoxEdgeMask.Bottom;
        return BoxEdgeMask.None;
    }

    private static BoxEdgeMask HitTestBoxEdges(RectangleF r, Point pt)
    {
        float tol = BoxEdgeHitTolerancePx;
        bool inY = pt.Y >= r.Top - tol && pt.Y <= r.Bottom + tol;
        bool inX = pt.X >= r.Left - tol && pt.X <= r.Right + tol;

        if (inY && System.Math.Abs(pt.X - r.Left) <= tol) return BoxEdgeMask.Left;
        if (inY && System.Math.Abs(pt.X - r.Right) <= tol) return BoxEdgeMask.Right;
        if (inX && System.Math.Abs(pt.Y - r.Top) <= tol) return BoxEdgeMask.Top;
        if (inX && System.Math.Abs(pt.Y - r.Bottom) <= tol) return BoxEdgeMask.Bottom;
        return BoxEdgeMask.None;
    }

    private static Cursor GetCursorForBoxEdges(BoxEdgeMask edges)
    {
        return edges switch
        {
            BoxEdgeMask.MoveAll => Cursors.SizeAll,
            BoxEdgeMask.Left or BoxEdgeMask.Right => Cursors.SizeWE,
            BoxEdgeMask.Top or BoxEdgeMask.Bottom => Cursors.SizeNS,
            BoxEdgeMask.Left | BoxEdgeMask.Top => Cursors.SizeNWSE,
            BoxEdgeMask.Right | BoxEdgeMask.Bottom => Cursors.SizeNWSE,
            BoxEdgeMask.Right | BoxEdgeMask.Top => Cursors.SizeNESW,
            BoxEdgeMask.Left | BoxEdgeMask.Bottom => Cursors.SizeNESW,
            _ => Cursors.Default
        };
    }

    private void HandleSelectBoxDrag(Point mouseScreenPos)
    {
        Vec2d curImg = ScreenToImage(mouseScreenPos);
        Vec2d delta = curImg - _dragStartMouseImg;
        const double minBoxPx = 12.0;

        double left = _dragStartRect.Left;
        double top = _dragStartRect.Top;
        double right = _dragStartRect.Right;
        double bottom = _dragStartRect.Bottom;

        if (_draggingBoxEdges == BoxEdgeMask.MoveAll)
        {
            double w = _dragStartRect.Width;
            double h = _dragStartRect.Height;
            left += delta.X;
            top += delta.Y;

            if (_draggingBoxTarget == BoxTarget.Content && _pageBoxMode != BoxDetectMode.Disabled && !_pageRect.IsEmpty)
            {
                left = System.Math.Clamp(left, _pageRect.Left, System.Math.Max(_pageRect.Left, _pageRect.Right - w));
                top = System.Math.Clamp(top, _pageRect.Top, System.Math.Max(_pageRect.Top, _pageRect.Bottom - h));
            }
            else if (_draggingBoxTarget == BoxTarget.Content)
            {
                left = System.Math.Clamp(left, 0.0, System.Math.Max(0.0, _imageWidth - w));
                top = System.Math.Clamp(top, 0.0, System.Math.Max(0.0, _imageHeight - h));
            }

            right = left + w;
            bottom = top + h;
        }
        else
        {
            if ((_draggingBoxEdges & BoxEdgeMask.Left) != 0)
            {
                left = System.Math.Min(right - minBoxPx, left + delta.X);
            }
            if ((_draggingBoxEdges & BoxEdgeMask.Right) != 0)
            {
                right = System.Math.Max(left + minBoxPx, right + delta.X);
            }
            if ((_draggingBoxEdges & BoxEdgeMask.Top) != 0)
            {
                top = System.Math.Min(bottom - minBoxPx, top + delta.Y);
            }
            if ((_draggingBoxEdges & BoxEdgeMask.Bottom) != 0)
            {
                bottom = System.Math.Max(top + minBoxPx, bottom + delta.Y);
            }

            // Constrain Content Box within Page Box (or image bounds)
            if (_draggingBoxTarget == BoxTarget.Content)
            {
                Rect2d bound = (_pageBoxMode != BoxDetectMode.Disabled && !_pageRect.IsEmpty)
                    ? _pageRect
                    : new Rect2d(0, 0, _imageWidth, _imageHeight);
                left = System.Math.Clamp(left, bound.Left, bound.Right - minBoxPx);
                right = System.Math.Clamp(right, left + minBoxPx, bound.Right);
                top = System.Math.Clamp(top, bound.Top, bound.Bottom - minBoxPx);
                bottom = System.Math.Clamp(bottom, top + minBoxPx, bound.Bottom);
            }
        }

        Rect2d updated = new(left, top, right - left, bottom - top);
        if (_draggingBoxTarget == BoxTarget.Page)
        {
            _pageRect = updated;
            // Clamp ContentRect inside updated PageRect if active
            if (_contentBoxMode != BoxDetectMode.Disabled && !_contentRect.IsEmpty)
            {
                _contentRect = SelectContentFinder.IntersectRects(_contentRect, _pageRect);
            }
            PageRectDragging?.Invoke(this, _pageRect);
        }
        else if (_draggingBoxTarget == BoxTarget.Content)
        {
            _contentRect = updated;
            ContentRectDragging?.Invoke(this, _contentRect);
        }

        Invalidate();
    }

    /// <summary>
    /// Exact reproduction of ScanTailor Advanced's deskew::ImageView::onPaint.
    /// </summary>
    private void DrawScanTailorDeskewOverlay(Graphics g)
    {
        float w = ClientSize.Width;
        float h = ClientSize.Height;
        if (w < 10 || h < 10) return;

        PointF center = GetImageRotationOrigin();

        g.SmoothingMode = SmoothingMode.None;
        using (Pen gridPen = new(Color.FromArgb(95, 10, 110, 245), 1f))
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

        // Central crosshair
        using (Pen crossPen = new(Color.FromArgb(240, 10, 132, 255), 1.2f))
        {
            g.DrawLine(crossPen, 0.5f, center.Y, w - 0.5f, center.Y);
            g.DrawLine(crossPen, center.X, 0.5f, center.X, h - 0.5f);
        }

        // Left & right rotation arcs (  )
        RectangleF arcSquare = GetRotationArcSquare();
        if (arcSquare.Width > 24f && arcSquare.Height > 24f)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (Pen arcPen = new(Color.FromArgb(235, 10, 132, 255), 1.7f))
            {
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
            using Pen glowPen = new(Color.FromArgb(150, 64, 180, 255), 3f);
            g.DrawEllipse(glowPen, bounds.X - 2f, bounds.Y - 2f, bounds.Width + 4f, bounds.Height + 4f);
        }

        using (SolidBrush shadow = new(Color.FromArgb(100, 0, 0, 25)))
        {
            g.FillEllipse(shadow, bounds.X + 1.2f, bounds.Y + 1.6f, bounds.Width, bounds.Height);
        }

        using (GraphicsPath path = new())
        {
            path.AddEllipse(bounds);
            using PathGradientBrush pgb = new(path)
            {
                CenterPoint = new PointF(center.X - r * 0.28f, center.Y - r * 0.28f),
                CenterColor = Color.FromArgb(255, 195, 248, 255),
                SurroundColors = new[] { Color.FromArgb(255, 10, 115, 240) }
            };
            g.FillEllipse(pgb, bounds);
        }

        using (SolidBrush highlight = new(Color.FromArgb(200, 255, 255, 255)))
        {
            g.FillEllipse(highlight, center.X - r * 0.52f, center.Y - r * 0.58f, r * 0.65f, r * 0.45f);
        }

        using (Pen rim = new(Color.FromArgb(230, 255, 255, 255), 1.1f))
        {
            g.DrawEllipse(rim, bounds);
        }
    }

    /// <summary>
    /// Exact reproduction of ScanTailor Advanced's output::DewarpingView::onPaint.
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

        DrawTranslucentSideMargins(g, model);

        const int numVertGridLines = 30;
        const int numHorGridLines = 30;
        bool validModel = model.IsValid();

        using Pen gridPen = new(Color.FromArgb(225, 10, 120, 255), 1.25f);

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
            using Pen warnPen = new(Color.FromArgb(230, 255, 69, 58), 1.8f);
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

        using (Pen directrixPen = new(Color.FromArgb(255, 0, 85, 235), 2.1f))
        {
            PointF[] topPts = ToScreenArray(model.TopCurve.Polyline);
            PointF[] botPts = ToScreenArray(model.BottomCurve.Polyline);
            if (topPts.Length >= 2) g.DrawLines(directrixPen, topPts);
            if (botPts.Length >= 2) g.DrawLines(directrixPen, botPts);
        }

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

            using (SolidBrush halo = new(Color.FromArgb(235, 255, 255, 255)))
            {
                g.FillEllipse(halo, rect.X - 1.5f, rect.Y - 1.5f, rect.Width + 3f, rect.Height + 3f);
            }

            using (SolidBrush fill = new(isHovered ? Color.FromArgb(255, 255, 105, 55) : Color.FromArgb(255, 255, 59, 48)))
            {
                g.FillEllipse(fill, rect);
            }

            using (Pen border = new(Color.FromArgb(220, 120, 10, 10), 1.2f))
            {
                g.DrawEllipse(border, rect);
            }
        }

        if (_hasCurveAddPreview && _addPreviewCurveIdx == curveIdx && _dragKind == DragKind.None)
        {
            float r = 5.0f;
            RectangleF rect = new(_addPreviewScreenPt.X - r, _addPreviewScreenPt.Y - r, r * 2f, r * 2f);
            using SolidBrush cyanBrush = new(Color.FromArgb(255, 90, 245, 255));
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
        using Pen subtlePen = new(Color.FromArgb(45, 10, 132, 255), 1f);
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
            return false;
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
            StatusTipChanged?.Invoke(this, "預覽模式：滾輪縮放 · 拖曳平移 · 確認無誤後點擊右下角「套用校正」");
            return;
        }

        switch (_activeTab)
        {
            case ActiveFilterTab.Deskew:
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
                    StatusTipChanged?.Invoke(this, "拖曳藍色圓弧控制球以旋轉校正圖片");
                }
                else
                {
                    Cursor = Cursors.Default;
                    UpdateDefaultStatusTip();
                }
                break;
            }

            case ActiveFilterTab.SelectContent:
            {
                HitTestSelectContentBoxes(mousePos, ModifierKeys, out BoxTarget target, out BoxEdgeMask edges);
                if (target != _hoveredBoxTarget || edges != _hoveredBoxEdges)
                {
                    _hoveredBoxTarget = target;
                    _hoveredBoxEdges = edges;
                    Invalidate();
                }

                if (target != BoxTarget.None && edges != BoxEdgeMask.None)
                {
                    Cursor = GetCursorForBoxEdges(edges);
                    string boxName = target == BoxTarget.Page ? "橘色 Page Box (頁面框)" : "藍色 Content Box (內容框)";
                    StatusTipChanged?.Invoke(
                        this,
                        edges == BoxEdgeMask.MoveAll
                            ? $"拖曳以整體平移 {boxName}"
                            : $"拖曳邊緣或四角以調整 {boxName} 範圍");
                }
                else
                {
                    Cursor = Cursors.Default;
                    UpdateDefaultStatusTip();
                }
                break;
            }

            case ActiveFilterTab.Dewarping:
                UpdateDewarpHover(mousePos);
                break;
        }
    }

    private void UpdateDewarpHover(Point mousePos)
    {
        if (_dewarpingMode == DewarpingMode.Off)
        {
            ClearHoverState();
            Cursor = Cursors.Default;
            StatusTipChanged?.Invoke(this, "曲面展平目前已關閉（請在右側選擇 Auto / Manual / Marginal 啟用 30×30 曲面網格）");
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
        _hoveredBoxTarget = BoxTarget.None;
        _hoveredBoxEdges = BoxEdgeMask.None;
        _hoveredCurveIdx = -1;
        _hoveredPointIdx = -1;
        _hasCurveAddPreview = false;
        _addPreviewCurveIdx = -1;
    }

    private void UpdateDefaultStatusTip()
    {
        if (_showFinalPreview)
        {
            StatusTipChanged?.Invoke(this, "預覽模式：滾輪縮放 · 拖曳平移");
            return;
        }

        switch (_activeTab)
        {
            case ActiveFilterTab.Deskew:
                StatusTipChanged?.Invoke(this, "拖曳左右圓弧球點旋轉 | Ctrl+滾輪 0.10° | Ctrl+Shift+滾輪 0.05° | , / . 鍵微調");
                break;

            case ActiveFilterTab.SelectContent:
                StatusTipChanged?.Invoke(this, "拖曳橘框(Page)或藍框(Content)邊角調整範圍 | 按住 Shift+拖曳 整體平移框 | 雙擊吸附文字邊緣 | 右鍵建立/移除內容框");
                break;

            case ActiveFilterTab.Dewarping:
                StatusTipChanged?.Invoke(this, "拖曳紅點貼合彎曲文字行 | 點擊曲線新增控制點 | 游標移至紅點按 D 或右鍵刪除");
                break;
        }
    }

    public RectangleF RectImageToScreen(Rect2d r)
    {
        PointF tl = ImageToScreen(new Vec2d(r.Left, r.Top));
        PointF br = ImageToScreen(new Vec2d(r.Right, r.Bottom));
        return new RectangleF(
            System.Math.Min(tl.X, br.X),
            System.Math.Min(tl.Y, br.Y),
            System.Math.Abs(br.X - tl.X),
            System.Math.Abs(br.Y - tl.Y));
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
