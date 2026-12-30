using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using PaintDotNet.Effects;
using PaintDotNet.Imaging;
using ScanTailor.Core;
using ScanTailor.Core.Deskew;
using ScanTailor.Core.Dewarping;
using ScanTailor.Core.ImageProc;
using ScanTailor.Core.Math;
using ScanTailor.Core.SelectContent;

namespace ScanTailorPdnEffect.UI;

/// <summary>
/// Paint.NET 5.2+ EffectConfigForm designed with Apple macOS Dark Studio aesthetics,
/// integrating ScanTailor Advanced's 3 interactive stages:
/// 1. Deskew (傾斜糾偏)
/// 2. Select Content (內容選取 — Page Box with Manual A4 210 × 297 mm preset + Content Box)
/// 3. Dewarping (書頁曲面展平)
/// </summary>
[DesignerCategory("Code")]
public sealed class ScanTailorConfigForm : EffectConfigForm<ScanTailorEffect, ScanTailorConfigToken>
{
    private BgraImage? _sourceImage;
    private BgraImage? _deskewedCache;
    private double _deskewedCacheAngle = double.NaN;
    private Bgra32 _autoPaperColor = Bgra32.White;
    private Bgra32 _secondaryColor = Bgra32.White;
    private double _docDpiX = 300.0;
    private double _docDpiY = 300.0;

    private bool _suppressUiEvents;
    private bool _autoBoxesNeedRefresh;
    private DeskewMode _deskewMode = DeskewMode.Auto;
    private bool _fineTunePageCorners = true;
    private PageBoxOutputMode _pageBoxOutputMode = PageBoxOutputMode.CleanMarginsKeepScale;
    private double _lastSkewConfidence;
    private SkewResult? _cachedInitialAutoSkew;

    // Top macOS toolbar controls
    private AppleSegmentedControl? _stageSegmented;
    private AppleButton? _previewResultBtn;
    private AppleButton? _zoomOutBtn;
    private AppleButton? _zoom100Btn;
    private AppleButton? _zoomInBtn;
    private AppleButton? _zoomFitBtn;
    private Label? _zoomLabel;

    // Main interactive canvas
    private ScanTailorCanvasControl _canvas = null!;

    // Bottom status bar
    private Label? _statusTipLabel;
    private Label? _coordLabel;

    // Stage inspector cards
    private AppleCardPanel _deskewCard = null!;
    private AppleCardPanel _pageBoxCard = null!;
    private AppleCardPanel _contentBoxCard = null!;
    private AppleCardPanel _dewarpCard = null!;
    private AppleCardPanel _outputCard = null!;

    // Stage 1 — Deskew controls
    private AppleSegmentedControl _deskewModeSeg = null!;
    private Label _skewConfidenceLabel = null!;
    private NumericUpDown _angleSpinBox = null!;
    private AppleSlider _angleSlider = null!;
    private AppleButton _nudgeLeftBtn = null!;
    private AppleButton _resetZeroBtn = null!;
    private AppleButton _nudgeRightBtn = null!;
    private NumericUpDown _gridSizeSpinBox = null!;

    // Stage 2A — Page Box controls (matching ScanTailor select_content + A4 210x297mm)
    private AppleSegmentedControl _pageModeSeg = null!;
    private Panel _pageAutoPanel = null!;
    private AppleToggleSwitch _fineTuneCornersSwitch = null!;
    private Label _pageAutoSizeLabel = null!;

    private Panel _pageManualOptionsPanel = null!;
    private NumericUpDown _pageWidthMmSpin = null!;
    private NumericUpDown _pageHeightMmSpin = null!;
    private AppleButton _pageA4Btn = null!;
    private AppleButton _pageSwapOrientBtn = null!;
    private NumericUpDown _dpiSpinBox = null!;
    private AppleButton _pageCenterBtn = null!;

    private Panel _pageFramingPanel = null!;
    private ComboBox _pageOutputModeCombo = null!;

    // Stage 2B — Content Box controls
    private AppleSegmentedControl _contentModeSeg = null!;
    private Label _contentSizeLabel = null!;
    private AppleButton _contentRedetectBtn = null!;
    private AppleButton _contentClearOrCreateBtn = null!;

    // Stage 3 — Dewarping controls
    private AppleSegmentedControl _dewarpModeSeg = null!;
    private NumericUpDown _depthSpinBox = null!;
    private AppleSlider _depthSlider = null!;
    private AppleButton _resetCurvesBtn = null!;

    // Common Output & Pipeline Summary controls
    private Label _pipelineSummaryLabel = null!;
    private ComboBox _bgFillCombo = null!;
    private AppleToggleSwitch _clearOutsideSwitch = null!;
    private AppleToggleSwitch _livePdnSyncSwitch = null!;

    // Footer buttons
    private AppleButton _okBtn = null!;
    private AppleButton _cancelBtn = null!;

    // Debounce timer for live Paint.NET canvas token updates
    private Timer _syncTimer = null!;

    protected override bool UseAppThemeColorsDefault => false;

    public ScanTailorConfigForm()
    {
        UseAppThemeColors = false;
        InitializeLayout();
    }

    private double EffectiveDpiX => _dpiSpinBox != null && _dpiSpinBox.Value >= 36m ? (double)_dpiSpinBox.Value : _docDpiX;
    private double EffectiveDpiY => _dpiSpinBox != null && _dpiSpinBox.Value >= 36m ? (double)_dpiSpinBox.Value : _docDpiY;

    protected override EffectConfigToken OnCreateInitialToken()
    {
        return new ScanTailorConfigToken
        {
            Initialized = false,
            ActiveTab = ActiveFilterTab.Deskew,
            DeskewMode = DeskewMode.Auto,
            DeskewAngleDeg = 0.0,
            GridCellSize = 20,
            PageBoxMode = BoxDetectMode.Disabled,
            FineTunePageCorners = true,
            PageBoxOutputMode = PageBoxOutputMode.CleanMarginsKeepScale,
            ContentBoxMode = BoxDetectMode.Disabled,
            DewarpingMode = DewarpingMode.Off,
            DepthPerception = CylindricalSurfaceDewarper.DefaultDepthPerception,
            BackgroundFillMode = BackgroundFillMode.AutoPaperColor,
            ClearOutsideDewarpBounds = false
        };
    }

    protected override void OnLoaded()
    {
        base.OnLoaded();
        EnsureSourceImageLoaded();

        if (Token is ScanTailorConfigToken current && !current.Initialized && _sourceImage != null)
        {
            SkewResult res = GetOrComputeInitialAutoSkew();
            _lastSkewConfidence = res.Confidence;
            _deskewMode = DeskewMode.Auto;
            double angle = res.IsConfident ? res.DeskewAngleDeg : 0.0;
            SetAngleInternal(angle, switchToManual: false);
            UpdateSkewConfidenceText();

            DistortionModel curModel = _canvas.GetDistortionModel();
            if (!curModel.IsValid())
            {
                _canvas.SetDistortionModel(DistortionModel.CreateDefault(_sourceImage.Width, _sourceImage.Height));
            }

            RebuildDeskewedImageIfNeeded();
            RefreshAllStageUiState();
            UpdateTokenFromDialog();
        }

        _canvas.FitToViewport();
        _canvas.Focus();
    }

    protected override void OnUpdateDialogFromToken(ScanTailorConfigToken token)
    {
        EnsureSourceImageLoaded();
        if (_sourceImage == null)
        {
            return;
        }

        _suppressUiEvents = true;
        try
        {
            _deskewMode = token.DeskewMode;
            _fineTunePageCorners = token.FineTunePageCorners;
            _pageBoxOutputMode = token.PageBoxOutputMode;

            double dpi = token.EffectiveDpiX > 10.0 ? token.EffectiveDpiX : _docDpiX;
            _dpiSpinBox.Value = ClampDecimal(dpi, 36m, 4800m);
            _canvas.DpiX = (double)_dpiSpinBox.Value;
            _canvas.DpiY = (double)_dpiSpinBox.Value;

            double angle = token.DeskewAngleDeg;
            if (!token.Initialized && token.DeskewMode == DeskewMode.Auto)
            {
                SkewResult res = GetOrComputeInitialAutoSkew();
                _lastSkewConfidence = res.Confidence;
                angle = res.IsConfident ? res.DeskewAngleDeg : 0.0;
            }

            _canvas.ActiveTab = token.ActiveTab;
            _canvas.DeskewAngleDeg = angle;
            _canvas.GridCellSize = token.GridCellSize;

            _canvas.PageBoxMode = token.PageBoxMode;
            _canvas.PageRect = token.PageRect;
            _canvas.ContentBoxMode = token.ContentBoxMode;
            _canvas.ContentRect = token.ContentRect;

            _canvas.DewarpingMode = token.DewarpingMode;
            _canvas.DepthPerception = token.DepthPerception;

            DistortionModel? model = token.BuildDistortionModel();
            if (model == null || !model.IsValid())
            {
                model = DistortionModel.CreateDefault(_sourceImage.Width, _sourceImage.Height, token.DewarpingMode);
            }
            _canvas.SetDistortionModel(model);

            _angleSpinBox.Value = ClampDecimal(angle, -45m, 45m);
            _angleSlider.Value = angle;
            _gridSizeSpinBox.Value = System.Math.Clamp(token.GridCellSize, 10, 80);

            _fineTuneCornersSwitch.Checked = _fineTunePageCorners;
            _pageOutputModeCombo.SelectedIndex = System.Math.Clamp((int)_pageBoxOutputMode, 0, 2);

            _depthSpinBox.Value = ClampDecimal(token.DepthPerception, 0.1m, 3.0m);
            _depthSlider.Value = token.DepthPerception;

            _bgFillCombo.SelectedIndex = System.Math.Clamp((int)token.BackgroundFillMode, 0, 3);
            _clearOutsideSwitch.Checked = token.ClearOutsideDewarpBounds;

            RebuildDeskewedImageIfNeeded();
            SyncSelectContentSpinBoxesFromCanvas();
            RefreshAllStageUiState();

            if (_canvas.ShowFinalPreview)
            {
                RebuildPreviewResultImage();
            }
        }
        finally
        {
            _suppressUiEvents = false;
        }
    }

    protected override void OnUpdateTokenFromDialog(ScanTailorConfigToken dstToken)
    {
        dstToken.Initialized = true;
        dstToken.ActiveTab = _canvas.ActiveTab;

        dstToken.DeskewMode = _deskewMode;
        dstToken.DeskewAngleDeg = _canvas.DeskewAngleDeg;
        dstToken.GridCellSize = _canvas.GridCellSize;

        dstToken.PageBoxMode = _canvas.PageBoxMode;
        dstToken.PageRect = _canvas.PageRect;
        dstToken.FineTunePageCorners = _fineTunePageCorners;
        dstToken.PageBoxOutputMode = _pageBoxOutputMode;

        dstToken.ContentBoxMode = _canvas.ContentBoxMode;
        dstToken.ContentRect = _canvas.ContentRect;
        dstToken.EffectiveDpiX = EffectiveDpiX;
        dstToken.EffectiveDpiY = EffectiveDpiY;

        dstToken.DewarpingMode = _canvas.DewarpingMode;
        dstToken.DepthPerception = _canvas.DepthPerception;
        dstToken.TopSplinePoints = _canvas.TopSpline.ControlPoints.ToList();
        dstToken.BottomSplinePoints = _canvas.BottomSpline.ControlPoints.ToList();
        dstToken.BackgroundFillMode = (BackgroundFillMode)System.Math.Clamp(_bgFillCombo.SelectedIndex, 0, 3);
        dstToken.ClearOutsideDewarpBounds = _clearOutsideSwitch.Checked;
    }

    protected override void OnDispose(bool disposing)
    {
        if (disposing)
        {
            _syncTimer?.Dispose();
        }
        base.OnDispose(disposing);
    }

    private SkewResult GetOrComputeInitialAutoSkew()
    {
        if (_cachedInitialAutoSkew.HasValue)
        {
            return _cachedInitialAutoSkew.Value;
        }
        if (_sourceImage == null)
        {
            return new SkewResult(0.0, 0.0);
        }

        SkewFinder finder = new();
        SkewResult res = finder.EstimateDeskewAngle(_sourceImage, _docDpiX, _docDpiY);
        _cachedInitialAutoSkew = res;
        return res;
    }

    private void EnsureSourceImageLoaded()
    {
        if (_sourceImage != null || Environment == null)
        {
            return;
        }

        ColorBgra32 sec = Environment.SecondaryColor.GetBgra32(Environment.Document.ColorContext);
        _secondaryColor = new Bgra32(sec.B, sec.G, sec.R, sec.A);
        (_docDpiX, _docDpiY) = ScanTailorEffect.ExtractDpi(Environment.Document.Resolution);

        _suppressUiEvents = true;
        _dpiSpinBox.Value = ClampDecimal(_docDpiX, 36m, 4800m);
        _suppressUiEvents = false;

        _canvas.DpiX = _docDpiX;
        _canvas.DpiY = _docDpiY;

        _sourceImage = ScanTailorEffect.ExtractSourceBgraImage(Environment);
        _autoPaperColor = _sourceImage.EstimateBackgroundColor();
        _canvas.SetSourceImage(_sourceImage);
    }

    private Bgra32 CurrentBackgroundColor()
    {
        if (_sourceImage == null) return Bgra32.White;
        BackgroundFillMode mode = (BackgroundFillMode)System.Math.Clamp(_bgFillCombo.SelectedIndex, 0, 3);
        return ScanTailorPipeline.ResolveBackgroundColor(_sourceImage, mode, _secondaryColor, _autoPaperColor);
    }

    private BgraImage GetOrBuildDeskewedWorkImage()
    {
        RebuildDeskewedImageIfNeeded();
        return _deskewedCache ?? _sourceImage!;
    }

    private void RebuildDeskewedImageIfNeeded()
    {
        if (_sourceImage == null) return;
        double angle = _canvas.DeskewAngleDeg;
        if (_deskewedCache != null && System.Math.Abs(_deskewedCacheAngle - angle) < 1e-4)
        {
            return;
        }

        _deskewedCache = System.Math.Abs(angle) > 1e-4
            ? RasterDeskewer.Rotate(_sourceImage, angle, CurrentBackgroundColor(), highQualityBicubic: true)
            : _sourceImage;
        _deskewedCacheAngle = angle;
        _canvas.SetDeskewedImage(_deskewedCache);

        if (_autoBoxesNeedRefresh)
        {
            _autoBoxesNeedRefresh = false;
            if (_canvas.PageBoxMode == BoxDetectMode.Auto)
            {
                RunAutoPageBox(syncAfter: false);
            }
            if (_canvas.ContentBoxMode == BoxDetectMode.Auto)
            {
                RunAutoContentBox(syncAfter: false);
            }
        }
    }

    private void RebuildPreviewResultImage()
    {
        if (_sourceImage == null || !_canvas.ShowFinalPreview)
        {
            return;
        }

        Cursor? prev = Cursor.Current;
        Cursor.Current = Cursors.WaitCursor;
        try
        {
            RebuildDeskewedImageIfNeeded();
            DistortionModel? model = _canvas.DewarpingMode == DewarpingMode.Off ? null : _canvas.GetDistortionModel();
            SelectContentOptions selectOpts = new(
                _canvas.PageBoxMode,
                _canvas.PageRect,
                _canvas.ContentBoxMode,
                _canvas.ContentRect,
                _pageBoxOutputMode);

            BgraImage result = ScanTailorPipeline.Process(
                _sourceImage,
                _canvas.DeskewAngleDeg,
                _canvas.DewarpingMode,
                model,
                _canvas.DepthPerception,
                CurrentBackgroundColor(),
                _clearOutsideSwitch.Checked,
                highQualityDeskew: true,
                selectContent: selectOpts);
            _canvas.SetPreviewResultImage(result);
        }
        finally
        {
            Cursor.Current = prev;
        }
    }

    private void RunAutoDeskew(bool updateCanvasAndToken = true)
    {
        if (_sourceImage == null) return;

        Cursor? prev = Cursor.Current;
        Cursor.Current = Cursors.WaitCursor;
        try
        {
            SkewFinder finder = new();
            SkewResult res = finder.EstimateDeskewAngle(_sourceImage, EffectiveDpiX, EffectiveDpiY);
            _lastSkewConfidence = res.Confidence;
            _deskewMode = DeskewMode.Auto;
            double angle = res.IsConfident ? res.DeskewAngleDeg : 0.0;

            SetAngleInternal(angle, switchToManual: false);
            UpdateSkewConfidenceText();
            _deskewedCache = null;
            _autoBoxesNeedRefresh = true;
            RefreshAllStageUiState();

            if (updateCanvasAndToken)
            {
                RebuildDeskewedImageIfNeeded();
                ScheduleTokenSync();
            }
        }
        finally
        {
            Cursor.Current = prev;
        }
    }

    private void RunAutoPageBox(bool syncAfter = true)
    {
        if (_sourceImage == null) return;
        BgraImage workImg = GetOrBuildDeskewedWorkImage();

        Cursor? prev = Cursor.Current;
        Cursor.Current = Cursors.WaitCursor;
        try
        {
            Rect2d detected = SelectContentFinder.FindPageBox(workImg, EffectiveDpiX, EffectiveDpiY, _fineTunePageCorners);
            _canvas.PageBoxMode = BoxDetectMode.Auto;
            _canvas.PageRect = detected;

            if (_canvas.ContentBoxMode == BoxDetectMode.Auto)
            {
                _canvas.ContentRect = SelectContentFinder.FindContentBox(workImg, EffectiveDpiX, EffectiveDpiY, detected);
            }
            else if (_canvas.ContentBoxMode == BoxDetectMode.Manual && !_canvas.ContentRect.IsEmpty)
            {
                _canvas.ContentRect = SelectContentFinder.IntersectRects(_canvas.ContentRect, detected);
            }

            SyncSelectContentSpinBoxesFromCanvas();
            RefreshAllStageUiState();
            if (syncAfter)
            {
                ScheduleTokenSync();
            }
        }
        finally
        {
            Cursor.Current = prev;
        }
    }

    private void ApplyManualPageSizeMm(double widthMm, double heightMm, bool centerOnImage = false)
    {
        if (_sourceImage == null) return;
        BgraImage workImg = GetOrBuildDeskewedWorkImage();

        Vec2d anchor;
        if (centerOnImage)
        {
            anchor = new Vec2d(workImg.Width * 0.5, workImg.Height * 0.5);
        }
        else if (_canvas.ContentBoxMode != BoxDetectMode.Disabled && !_canvas.ContentRect.IsEmpty)
        {
            anchor = _canvas.ContentRect.Center;
        }
        else if (!_canvas.PageRect.IsEmpty)
        {
            anchor = _canvas.PageRect.Center;
        }
        else
        {
            anchor = new Vec2d(workImg.Width * 0.5, workImg.Height * 0.5);
        }

        Rect2d newPageRect = PhysSizeCalc.CreatePageRectFromMm(
            widthMm,
            heightMm,
            EffectiveDpiX,
            EffectiveDpiY,
            anchor,
            workImg.Width,
            workImg.Height);

        _canvas.PageBoxMode = BoxDetectMode.Manual;
        _canvas.PageRect = newPageRect;

        // Clamp Content Box inside explicit manual Page Box (e.g. A4 210x297mm) without inflating Page Box
        if (_canvas.ContentBoxMode != BoxDetectMode.Disabled && !_canvas.ContentRect.IsEmpty)
        {
            _canvas.ContentRect = SelectContentFinder.IntersectRects(_canvas.ContentRect, newPageRect);
        }

        _suppressUiEvents = true;
        _pageWidthMmSpin.Value = ClampDecimal(widthMm, 10m, 2500m);
        _pageHeightMmSpin.Value = ClampDecimal(heightMm, 10m, 2500m);
        _suppressUiEvents = false;

        RefreshAllStageUiState();

        // If the new Page Box extends beyond image bounds, gently re-fit viewport so the whole A4 frame is visible
        if (newPageRect.Left < -2 || newPageRect.Top < -2 ||
            newPageRect.Right > workImg.Width + 2 || newPageRect.Bottom > workImg.Height + 2)
        {
            _canvas.FitToViewport();
        }

        ScheduleTokenSync();
    }

    private void RunAutoContentBox(bool syncAfter = true)
    {
        if (_sourceImage == null) return;
        BgraImage workImg = GetOrBuildDeskewedWorkImage();

        Cursor? prev = Cursor.Current;
        Cursor.Current = Cursors.WaitCursor;
        try
        {
            Rect2d? pageBound = (_canvas.PageBoxMode != BoxDetectMode.Disabled && !_canvas.PageRect.IsEmpty)
                ? _canvas.PageRect
                : null;
            Rect2d detected = SelectContentFinder.FindContentBox(workImg, EffectiveDpiX, EffectiveDpiY, pageBound);
            _canvas.ContentBoxMode = BoxDetectMode.Auto;
            _canvas.ContentRect = detected;

            SyncSelectContentSpinBoxesFromCanvas();
            RefreshAllStageUiState();
            if (syncAfter)
            {
                ScheduleTokenSync();
            }
        }
        finally
        {
            Cursor.Current = prev;
        }
    }

    private void CreateManualContentBoxAt(Vec2d? clickCenter = null)
    {
        if (_sourceImage == null) return;
        BgraImage workImg = GetOrBuildDeskewedWorkImage();

        Rect2d bound = (_canvas.PageBoxMode != BoxDetectMode.Disabled && !_canvas.PageRect.IsEmpty)
            ? SelectContentFinder.IntersectRects(_canvas.PageRect, new Rect2d(0, 0, workImg.Width, workImg.Height))
            : new Rect2d(0, 0, workImg.Width, workImg.Height);
        if (bound.IsEmpty)
        {
            bound = new Rect2d(0, 0, workImg.Width, workImg.Height);
        }

        Rect2d created;
        if (clickCenter.HasValue)
        {
            double w = System.Math.Max(40.0, bound.Width * 0.70);
            double h = System.Math.Max(40.0, bound.Height * 0.70);
            double left = System.Math.Clamp(clickCenter.Value.X - w * 0.5, bound.Left, System.Math.Max(bound.Left, bound.Right - w));
            double top = System.Math.Clamp(clickCenter.Value.Y - h * 0.5, bound.Top, System.Math.Max(bound.Top, bound.Bottom - h));
            created = new Rect2d(left, top, w, h);
        }
        else
        {
            Rect2d autoGuess = SelectContentFinder.FindContentBox(workImg, EffectiveDpiX, EffectiveDpiY, bound);
            created = !autoGuess.IsEmpty
                ? autoGuess
                : new Rect2d(bound.Left + bound.Width * 0.08, bound.Top + bound.Height * 0.08, bound.Width * 0.84, bound.Height * 0.84);
        }

        _canvas.ContentBoxMode = BoxDetectMode.Manual;
        _canvas.ContentRect = created;
        SyncSelectContentSpinBoxesFromCanvas();
        RefreshAllStageUiState();
        ScheduleTokenSync();
    }

    private void RemoveManualContentBox()
    {
        _canvas.ContentBoxMode = BoxDetectMode.Manual;
        _canvas.ContentRect = new Rect2d(0, 0, 0, 0);
        SyncSelectContentSpinBoxesFromCanvas();
        RefreshAllStageUiState();
        ScheduleTokenSync();
    }

    private void SyncSelectContentSpinBoxesFromCanvas()
    {
        bool prevSuppress = _suppressUiEvents;
        _suppressUiEvents = true;
        try
        {
            Rect2d refPage = !_canvas.PageRect.IsEmpty
                ? _canvas.PageRect
                : new Rect2d(0, 0, System.Math.Max(1, _canvas.ImageWidth), System.Math.Max(1, _canvas.ImageHeight));

            var (pwMm, phMm) = PhysSizeCalc.PixelsToMm(refPage.Width, refPage.Height, EffectiveDpiX, EffectiveDpiY);
            _pageWidthMmSpin.Value = ClampDecimal(pwMm, 10m, 2500m);
            _pageHeightMmSpin.Value = ClampDecimal(phMm, 10m, 2500m);
            _pageAutoSizeLabel.Text = $"偵測紙張尺寸：{pwMm:F1} × {phMm:F1} mm ({refPage.Width:F0} × {refPage.Height:F0} px)";

            if (_canvas.ContentBoxMode == BoxDetectMode.Disabled)
            {
                _contentSizeLabel.Text = "狀態：未啟用（保留整頁原貌）";
                _contentSizeLabel.ForeColor = AppleTheme.TextSecondary;
            }
            else if (_canvas.ContentRect.IsEmpty)
            {
                _contentSizeLabel.Text = "狀態：內容框已移除（右鍵或按下方按鈕建立）";
                _contentSizeLabel.ForeColor = AppleTheme.AccentOrange;
            }
            else
            {
                var (cwMm, chMm) = PhysSizeCalc.PixelsToMm(_canvas.ContentRect.Width, _canvas.ContentRect.Height, EffectiveDpiX, EffectiveDpiY);
                _contentSizeLabel.Text = $"正文範圍：{cwMm:F1} × {chMm:F1} mm ({_canvas.ContentRect.Width:F0} × {_canvas.ContentRect.Height:F0} px)";
                _contentSizeLabel.ForeColor = Color.FromArgb(145, 205, 255);
            }
        }
        finally
        {
            _suppressUiEvents = prevSuppress;
        }
    }

    private void RunAutoDewarping(DewarpingMode mode)
    {
        if (_sourceImage == null) return;
        BgraImage workImg = GetOrBuildDeskewedWorkImage();

        Cursor? prev = Cursor.Current;
        Cursor.Current = Cursors.WaitCursor;
        try
        {
            _canvas.DewarpingMode = mode;
            if (mode is DewarpingMode.Auto or DewarpingMode.Marginal)
            {
                // If Select Content is active, trace text lines on a content-masked copy so scanner borders don't mislead curve tracing!
                BgraImage traceInput = workImg;
                if (_canvas.PageBoxMode != BoxDetectMode.Disabled || _canvas.ContentBoxMode != BoxDetectMode.Disabled)
                {
                    uint[] copy = new uint[workImg.Data.Length];
                    Array.Copy(workImg.Data, copy, copy.Length);
                    traceInput = new BgraImage(workImg.Width, workImg.Height, copy);
                    ScanTailorPipeline.ApplyContentAndPageMaskInPlace(
                        traceInput,
                        new SelectContentOptions(_canvas.PageBoxMode, _canvas.PageRect, _canvas.ContentBoxMode, _canvas.ContentRect),
                        CurrentBackgroundColor());
                }

                DistortionModel autoModel = AutoDewarpTracer.BuildAutoModel(traceInput, mode, _canvas.DepthPerception);
                _canvas.SetDistortionModel(autoModel);
            }
            else if (mode == DewarpingMode.Manual)
            {
                DistortionModel cur = _canvas.GetDistortionModel();
                if (!cur.IsValid())
                {
                    _canvas.SetDistortionModel(DistortionModel.CreateDefault(workImg.Width, workImg.Height));
                }
            }

            RefreshAllStageUiState();
            ScheduleTokenSync();
        }
        finally
        {
            Cursor.Current = prev;
        }
    }

    private void SetAngleInternal(double angleDeg, bool switchToManual)
    {
        double clamped = System.Math.Clamp(angleDeg, -45.0, 45.0);
        if (switchToManual)
        {
            _deskewMode = DeskewMode.Manual;
        }

        bool prevSuppress = _suppressUiEvents;
        _suppressUiEvents = true;
        try
        {
            _canvas.DeskewAngleDeg = clamped;
            _angleSpinBox.Value = ClampDecimal(clamped, -45m, 45m);
            _angleSlider.Value = clamped;
            RefreshAllStageUiState();
        }
        finally
        {
            _suppressUiEvents = prevSuppress;
        }
    }

    private void ScheduleTokenSync()
    {
        _syncTimer.Stop();
        _syncTimer.Start();
    }

    private void OnSyncTimerTick(object? sender, EventArgs e)
    {
        _syncTimer.Stop();
        if (_canvas.ActiveTab != ActiveFilterTab.Deskew || _autoBoxesNeedRefresh)
        {
            RebuildDeskewedImageIfNeeded();
        }
        if (_canvas.ShowFinalPreview)
        {
            RebuildPreviewResultImage();
        }
        if (_livePdnSyncSwitch.Checked)
        {
            UpdateTokenFromDialog();
        }
    }

    private void UpdateSkewConfidenceText()
    {
        if (_deskewMode == DeskewMode.Manual)
        {
            _skewConfidenceLabel.Text = $"手動微調模式 · {_canvas.DeskewAngleDeg:+0.00;-0.00;0.00}°";
            _skewConfidenceLabel.ForeColor = Color.FromArgb(140, 200, 255);
        }
        else if (_lastSkewConfidence >= SkewResult.GoodConfidence)
        {
            _skewConfidenceLabel.Text = $"自動檢出傾斜 {_canvas.DeskewAngleDeg:+0.00;-0.00;0.00}°（信賴度 {_lastSkewConfidence:F1} ✓）";
            _skewConfidenceLabel.ForeColor = AppleTheme.AccentGreen;
        }
        else
        {
            _skewConfidenceLabel.Text = $"未檢出明顯傾斜（信賴度 {_lastSkewConfidence:F1}）";
            _skewConfidenceLabel.ForeColor = AppleTheme.TextSecondary;
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || ActiveControl is NumericUpDown)
        {
            return;
        }

        if (_canvas.ActiveTab == ActiveFilterTab.Deskew && !_canvas.ShowFinalPreview)
        {
            if (e.KeyCode == Keys.Oemcomma)
            {
                ApplyAngleStep(-0.10);
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.OemPeriod)
            {
                ApplyAngleStep(+0.10);
                e.Handled = true;
            }
        }
    }

    private void InitializeLayout()
    {
        SuspendLayout();

        Text = "ScanTailor Studio — 自動糾偏・內容選取 (A4) 與曲面展平";
        MinimumSize = new Size(1060, 700);
        Size = new Size(1260, 800);
        StartPosition = FormStartPosition.CenterParent;
        KeyPreview = true;
        BackColor = AppleTheme.WindowBg;
        ForeColor = AppleTheme.TextPrimary;
        Font = new Font("Segoe UI", 9F, FontStyle.Regular);

        _syncTimer = new Timer { Interval = 130 };
        _syncTimer.Tick += OnSyncTimerTick;

        // CRITICAL: Instantiate all child panels and controls FIRST while layout is suspended
        Panel topBar = BuildTopToolbar();
        Panel statusBar = BuildStatusBar();
        Panel rightSidebar = BuildRightSidebar();
        _canvas = new ScanTailorCanvasControl { Dock = DockStyle.Fill };

        // Wire canvas events AFTER every control & label exists
        _canvas.DeskewAngleDragging += (_, angle) =>
        {
            SetAngleInternal(angle, switchToManual: true);
            UpdateSkewConfidenceText();
        };
        _canvas.DeskewAngleCommitted += (_, angle) =>
        {
            SetAngleInternal(angle, switchToManual: true);
            UpdateSkewConfidenceText();
            _deskewedCache = null;
            _autoBoxesNeedRefresh = true;
            ScheduleTokenSync();
        };

        _canvas.PageRectDragging += (_, _) =>
        {
            if (_canvas.PageBoxMode != BoxDetectMode.Manual)
            {
                _canvas.PageBoxMode = BoxDetectMode.Manual;
            }
            SyncSelectContentSpinBoxesFromCanvas();
            RefreshAllStageUiState();
        };
        _canvas.PageRectCommitted += (_, _) =>
        {
            _canvas.PageBoxMode = BoxDetectMode.Manual;
            SyncSelectContentSpinBoxesFromCanvas();
            RefreshAllStageUiState();
            ScheduleTokenSync();
        };

        _canvas.ContentRectDragging += (_, _) =>
        {
            if (_canvas.ContentBoxMode != BoxDetectMode.Manual)
            {
                _canvas.ContentBoxMode = BoxDetectMode.Manual;
            }
            SyncSelectContentSpinBoxesFromCanvas();
            RefreshAllStageUiState();
        };
        _canvas.ContentRectCommitted += (_, _) =>
        {
            _canvas.ContentBoxMode = BoxDetectMode.Manual;
            SyncSelectContentSpinBoxesFromCanvas();
            RefreshAllStageUiState();
            ScheduleTokenSync();
        };
        _canvas.CreateContentBoxRequested += (_, imgPt) => CreateManualContentBoxAt(imgPt);
        _canvas.RemoveContentBoxRequested += (_, _) => RemoveManualContentBox();

        _canvas.DistortionModelDragging += (_, _) =>
        {
            if (_canvas.DewarpingMode is DewarpingMode.Auto or DewarpingMode.Marginal)
            {
                _canvas.DewarpingMode = DewarpingMode.Manual;
                RefreshAllStageUiState();
            }
        };
        _canvas.DistortionModelCommitted += (_, _) =>
        {
            if (_canvas.DewarpingMode is DewarpingMode.Auto or DewarpingMode.Marginal)
            {
                _canvas.DewarpingMode = DewarpingMode.Manual;
                RefreshAllStageUiState();
            }
            ScheduleTokenSync();
        };

        _canvas.StatusTipChanged += (_, tip) =>
        {
            if (_statusTipLabel != null)
            {
                _statusTipLabel.Text = tip;
            }
        };
        _canvas.ViewportChanged += (_, _) =>
        {
            if (_zoomLabel != null)
            {
                _zoomLabel.Text = $"{_canvas.Zoom * 100f:F0}%";
            }
            if (_coordLabel != null)
            {
                Vec2d pt = _canvas.LastMouseImageCoord;
                var (xMm, yMm) = PhysSizeCalc.PixelsToMm(pt.X, pt.Y, EffectiveDpiX, EffectiveDpiY);
                _coordLabel.Text = $"{pt.X:F0}, {pt.Y:F0} px  ({xMm:F0}, {yMm:F0} mm)";
            }
        };

        // Root two-column Apple Studio layout: Left viewport | Right 340px Inspector
        TableLayoutPanel root = new()
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = AppleTheme.WindowBg,
            Margin = new Padding(0)
        };
        root.SuspendLayout();
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 344F));

        TableLayoutPanel leftWorkspace = new()
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Margin = new Padding(0),
            BackColor = AppleTheme.CanvasBg
        };
        leftWorkspace.SuspendLayout();
        leftWorkspace.RowStyles.Add(new RowStyle(SizeType.Absolute, 48F));
        leftWorkspace.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        leftWorkspace.RowStyles.Add(new RowStyle(SizeType.Absolute, 28F));

        leftWorkspace.Controls.Add(topBar, 0, 0);
        leftWorkspace.Controls.Add(_canvas, 0, 1);
        leftWorkspace.Controls.Add(statusBar, 0, 2);

        root.Controls.Add(leftWorkspace, 0, 0);
        root.Controls.Add(rightSidebar, 1, 0);
        Controls.Add(root);

        RefreshAllStageUiState();

        leftWorkspace.ResumeLayout(performLayout: false);
        root.ResumeLayout(performLayout: false);
        ResumeLayout(performLayout: true);
    }

    private Panel BuildTopToolbar()
    {
        Panel bar = new()
        {
            Dock = DockStyle.Fill,
            BackColor = AppleTheme.ToolbarBg,
            Padding = new Padding(12, 8, 12, 8)
        };

        // Bottom hairline border
        bar.Paint += (_, e) =>
        {
            using Pen hairline = new(AppleTheme.Hairline, 1f);
            e.Graphics.DrawLine(hairline, 0, bar.Height - 1, bar.Width, bar.Height - 1);
        };

        FlowLayoutPanel leftFlow = new()
        {
            Dock = DockStyle.Left,
            AutoSize = true,
            WrapContents = false,
            FlowDirection = FlowDirection.LeftToRight,
            BackColor = AppleTheme.ToolbarBg
        };

        _stageSegmented = new AppleSegmentedControl
        {
            Items = new[] { "1. 傾斜糾偏", "2. 內容選取", "3. 曲面展平" },
            Size = new Size(342, 32),
            SelectedIndex = 0,
            ActivePillColor = AppleTheme.AccentBlue,
            CornerRadius = 8.5f,
            Margin = new Padding(0, 0, 10, 0)
        };
        _stageSegmented.SelectedIndexChanged += (_, _) =>
        {
            if (_suppressUiEvents) return;
            ActiveFilterTab target = (ActiveFilterTab)System.Math.Clamp(_stageSegmented.SelectedIndex, 0, 2);
            SwitchActiveTab(target);
        };

        _previewResultBtn = new AppleButton
        {
            Text = "預覽成品",
            Size = new Size(92, 32),
            IsToggle = true,
            ButtonStyle = AppleButtonStyle.Secondary,
            CornerRadius = 8.5f,
            Margin = new Padding(0)
        };
        _previewResultBtn.CheckedChanged += (_, _) =>
        {
            if (_suppressUiEvents) return;
            _canvas.ShowFinalPreview = _previewResultBtn.IsChecked;
            RefreshAllStageUiState();
            if (_previewResultBtn.IsChecked)
            {
                RebuildPreviewResultImage();
            }
        };

        leftFlow.Controls.Add(_stageSegmented);
        leftFlow.Controls.Add(_previewResultBtn);

        FlowLayoutPanel rightFlow = new()
        {
            Dock = DockStyle.Right,
            AutoSize = true,
            WrapContents = false,
            FlowDirection = FlowDirection.LeftToRight,
            BackColor = AppleTheme.ToolbarBg
        };

        _zoomOutBtn = new AppleButton { Text = "−", Size = new Size(30, 30), ButtonStyle = AppleButtonStyle.Subtle, Margin = new Padding(0, 1, 4, 0) };
        _zoomOutBtn.Click += (_, _) => _canvas.SetZoom(_canvas.Zoom / 1.2f);

        _zoomLabel = new Label
        {
            Text = "100%",
            AutoSize = false,
            Size = new Size(50, 32),
            TextAlign = ContentAlignment.MiddleCenter,
            ForeColor = AppleTheme.TextSecondary,
            Font = new Font("Segoe UI", 8.5F, FontStyle.Bold)
        };

        _zoomInBtn = new AppleButton { Text = "+", Size = new Size(30, 30), ButtonStyle = AppleButtonStyle.Subtle, Margin = new Padding(4, 1, 6, 0) };
        _zoomInBtn.Click += (_, _) => _canvas.SetZoom(_canvas.Zoom * 1.2f);

        _zoom100Btn = new AppleButton { Text = "100%", Size = new Size(48, 30), ButtonStyle = AppleButtonStyle.Subtle, Margin = new Padding(0, 1, 4, 0) };
        _zoom100Btn.Click += (_, _) => _canvas.SetZoom(1.0f);

        _zoomFitBtn = new AppleButton { Text = "適合視窗", Size = new Size(72, 30), ButtonStyle = AppleButtonStyle.Subtle, Margin = new Padding(0, 1, 0, 0) };
        _zoomFitBtn.Click += (_, _) => _canvas.FitToViewport();

        rightFlow.Controls.Add(_zoomOutBtn);
        rightFlow.Controls.Add(_zoomLabel);
        rightFlow.Controls.Add(_zoomInBtn);
        rightFlow.Controls.Add(_zoom100Btn);
        rightFlow.Controls.Add(_zoomFitBtn);

        bar.Controls.Add(rightFlow);
        bar.Controls.Add(leftFlow);
        return bar;
    }

    private Panel BuildStatusBar()
    {
        Panel bar = new()
        {
            Dock = DockStyle.Fill,
            BackColor = AppleTheme.StatusBarBg,
            Padding = new Padding(12, 4, 12, 4)
        };
        bar.Paint += (_, e) =>
        {
            using Pen hairline = new(AppleTheme.Hairline, 1f);
            e.Graphics.DrawLine(hairline, 0, 0, bar.Width, 0);
        };

        _statusTipLabel = new Label
        {
            Dock = DockStyle.Fill,
            Text = "拖曳左右圓弧球點旋轉 | Ctrl+滾輪 0.10° | Ctrl+Shift+滾輪 0.05° | , / . 鍵微調",
            TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = AppleTheme.TextSecondary,
            Font = new Font("Segoe UI", 8.25F)
        };

        _coordLabel = new Label
        {
            Dock = DockStyle.Right,
            Width = 205,
            Text = "0, 0 px  (0, 0 mm)",
            TextAlign = ContentAlignment.MiddleRight,
            ForeColor = AppleTheme.TextMuted,
            Font = new Font("Segoe UI", 8.25F)
        };

        bar.Controls.Add(_statusTipLabel);
        bar.Controls.Add(_coordLabel);
        return bar;
    }

    private Panel BuildRightSidebar()
    {
        Panel container = new()
        {
            Dock = DockStyle.Fill,
            BackColor = AppleTheme.SidebarBg,
            Padding = new Padding(12, 10, 12, 10)
        };
        container.Paint += (_, e) =>
        {
            using Pen hairline = new(AppleTheme.Hairline, 1f);
            e.Graphics.DrawLine(hairline, 0, 0, 0, container.Height);
        };

        // Bottom macOS dialog action bar (Cancel on left, Primary Blue Apply on right)
        Panel footer = new()
        {
            Dock = DockStyle.Bottom,
            Height = 46,
            Padding = new Padding(0, 8, 0, 0),
            BackColor = AppleTheme.SidebarBg
        };

        _cancelBtn = new AppleButton
        {
            Text = "取消",
            Width = 112,
            Height = 36,
            Dock = DockStyle.Left,
            ButtonStyle = AppleButtonStyle.Secondary,
            CornerRadius = 9f
        };
        _cancelBtn.Click += (_, _) =>
        {
            DialogResult = DialogResult.Cancel;
            Close();
        };

        _okBtn = new AppleButton
        {
            Text = "套用校正",
            Width = 196,
            Height = 36,
            Dock = DockStyle.Right,
            ButtonStyle = AppleButtonStyle.Primary,
            CornerRadius = 9f,
            Font = new Font("Segoe UI", 9.5F, FontStyle.Bold)
        };
        _okBtn.Click += (_, _) =>
        {
            UpdateTokenFromDialog();
            DialogResult = DialogResult.OK;
            Close();
        };

        footer.Controls.Add(_cancelBtn);
        footer.Controls.Add(_okBtn);

        // Scrollable stack of contextual Apple cards
        FlowLayoutPanel stack = new()
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true,
            BackColor = AppleTheme.SidebarBg
        };

        _deskewCard = BuildDeskewCard();
        _pageBoxCard = BuildPageBoxCard();
        _contentBoxCard = BuildContentBoxCard();
        _dewarpCard = BuildDewarpCard();
        _outputCard = BuildOutputCard();

        stack.Controls.Add(_deskewCard);
        stack.Controls.Add(_pageBoxCard);
        stack.Controls.Add(_contentBoxCard);
        stack.Controls.Add(_dewarpCard);
        stack.Controls.Add(_outputCard);

        container.Controls.Add(stack);
        container.Controls.Add(footer);
        return container;
    }

    private AppleCardPanel BuildDeskewCard()
    {
        AppleCardPanel card = new()
        {
            Title = "傾斜糾偏 · Deskew",
            BadgeText = "Auto",
            BadgeColor = AppleTheme.AccentBlue,
            Size = new Size(316, 232),
            Margin = new Padding(0, 0, 0, 10)
        };

        _deskewModeSeg = new AppleSegmentedControl
        {
            Items = new[] { "Auto (自動偵測)", "Manual (手動微調)" },
            Location = new Point(12, 36),
            Size = new Size(292, 30),
            SelectedIndex = 0,
            ActivePillColor = AppleTheme.AccentBlue
        };
        _deskewModeSeg.SelectedIndexChanged += (_, _) =>
        {
            if (_suppressUiEvents) return;
            SwitchActiveTab(ActiveFilterTab.Deskew);
            if (_deskewModeSeg.SelectedIndex == 0)
            {
                RunAutoDeskew(updateCanvasAndToken: true);
            }
            else
            {
                _deskewMode = DeskewMode.Manual;
                UpdateSkewConfidenceText();
                RefreshAllStageUiState();
                ScheduleTokenSync();
            }
        };

        _skewConfidenceLabel = new Label
        {
            Text = "自動偵測就緒",
            Location = new Point(14, 71),
            Size = new Size(288, 18),
            ForeColor = AppleTheme.AccentGreen,
            BackColor = AppleTheme.CardBg,
            Font = new Font("Segoe UI", 8.25F)
        };

        Label angleLbl = CreateCardLabel("旋轉角度 (°)", 14, 96, 110);
        _angleSpinBox = CreateDarkNumeric(192, 95, 112, decimals: 2, min: -45m, max: 45m, inc: 0.01m, val: 0m);
        _angleSpinBox.ValueChanged += (_, _) =>
        {
            if (_suppressUiEvents) return;
            SetAngleInternal((double)_angleSpinBox.Value, switchToManual: true);
            UpdateSkewConfidenceText();
            _deskewedCache = null;
            _autoBoxesNeedRefresh = true;
            ScheduleTokenSync();
        };

        _angleSlider = new AppleSlider
        {
            Location = new Point(10, 124),
            Size = new Size(296, 24),
            Minimum = -45.0,
            Maximum = 45.0,
            Value = 0.0,
            CenterOrigin = true
        };
        _angleSlider.ValueChanged += (_, _) =>
        {
            if (_suppressUiEvents) return;
            SetAngleInternal(_angleSlider.Value, switchToManual: true);
            UpdateSkewConfidenceText();
        };
        _angleSlider.ValueCommitted += (_, _) =>
        {
            if (_suppressUiEvents) return;
            _deskewedCache = null;
            _autoBoxesNeedRefresh = true;
            ScheduleTokenSync();
        };

        _nudgeLeftBtn = new AppleButton { Text = "−0.10°", Location = new Point(12, 154), Size = new Size(92, 27) };
        _nudgeLeftBtn.Click += (_, _) => ApplyAngleStep(-0.10);

        _resetZeroBtn = new AppleButton { Text = "歸零 0.00°", Location = new Point(110, 154), Size = new Size(96, 27) };
        _resetZeroBtn.Click += (_, _) =>
        {
            SetAngleInternal(0.0, switchToManual: true);
            UpdateSkewConfidenceText();
            _deskewedCache = null;
            _autoBoxesNeedRefresh = true;
            ScheduleTokenSync();
        };

        _nudgeRightBtn = new AppleButton { Text = "+0.10°", Location = new Point(212, 154), Size = new Size(92, 27) };
        _nudgeRightBtn.Click += (_, _) => ApplyAngleStep(+0.10);

        Label gridLbl = CreateCardLabel("對齊網格間距 (px)", 14, 194, 155);
        _gridSizeSpinBox = CreateDarkNumeric(214, 193, 90, decimals: 0, min: 10m, max: 80m, inc: 2m, val: 20m);
        _gridSizeSpinBox.ValueChanged += (_, _) =>
        {
            if (_suppressUiEvents) return;
            _canvas.GridCellSize = (int)_gridSizeSpinBox.Value;
        };

        card.Controls.AddRange(new Control[]
        {
            _deskewModeSeg, _skewConfidenceLabel,
            angleLbl, _angleSpinBox, _angleSlider,
            _nudgeLeftBtn, _resetZeroBtn, _nudgeRightBtn,
            gridLbl, _gridSizeSpinBox
        });
        return card;
    }

    /// <summary>
    /// Replicates ScanTailor Advanced's Select Content -> Page Box panel (Disable / Auto / Manual + Options: Width &amp; Height in mm)
    /// plus the requested A4 (210 × 297 mm) one-click button inside Manual Options.
    /// </summary>
    private AppleCardPanel BuildPageBoxCard()
    {
        AppleCardPanel card = new()
        {
            Title = "Page Box · 頁面邊界框",
            BadgeText = "Disable",
            BadgeColor = AppleTheme.AccentOrange,
            Size = new Size(316, 258),
            Margin = new Padding(0, 0, 0, 10)
        };

        _pageModeSeg = new AppleSegmentedControl
        {
            Items = new[] { "Disable", "Auto", "Manual" },
            Location = new Point(12, 36),
            Size = new Size(292, 30),
            SelectedIndex = 0,
            ActivePillColor = AppleTheme.AccentOrange
        };
        _pageModeSeg.SelectedIndexChanged += (_, _) =>
        {
            if (_suppressUiEvents) return;
            SwitchActiveTab(ActiveFilterTab.SelectContent);
            BoxDetectMode targetMode = (BoxDetectMode)System.Math.Clamp(_pageModeSeg.SelectedIndex, 0, 2);

            if (targetMode == BoxDetectMode.Disabled)
            {
                _canvas.PageBoxMode = BoxDetectMode.Disabled;
                RefreshAllStageUiState();
                ScheduleTokenSync();
            }
            else if (targetMode == BoxDetectMode.Auto)
            {
                RunAutoPageBox(syncAfter: true);
            }
            else
            {
                // Manual Page Box
                if (_canvas.PageRect.IsEmpty && _sourceImage != null)
                {
                    BgraImage workImg = GetOrBuildDeskewedWorkImage();
                    _canvas.PageRect = SelectContentFinder.FindPageBox(workImg, EffectiveDpiX, EffectiveDpiY, _fineTunePageCorners);
                }
                _canvas.PageBoxMode = BoxDetectMode.Manual;
                SyncSelectContentSpinBoxesFromCanvas();
                RefreshAllStageUiState();
                ScheduleTokenSync();
            }
        };

        // --- Sub-panel for Auto mode ---
        _pageAutoPanel = new Panel
        {
            Location = new Point(12, 74),
            Size = new Size(292, 56),
            BackColor = AppleTheme.CardBg,
            Visible = false
        };

        _fineTuneCornersSwitch = new AppleToggleSwitch
        {
            Text = "微調紙張邊角 (Fine-tune Corners)",
            Location = new Point(2, 2),
            Size = new Size(288, 24),
            Checked = true
        };
        _fineTuneCornersSwitch.CheckedChanged += (_, _) =>
        {
            if (_suppressUiEvents) return;
            _fineTunePageCorners = _fineTuneCornersSwitch.Checked;
            if (_canvas.PageBoxMode == BoxDetectMode.Auto)
            {
                RunAutoPageBox(syncAfter: true);
            }
        };

        _pageAutoSizeLabel = new Label
        {
            Text = "偵測紙張尺寸：—",
            Location = new Point(2, 32),
            Size = new Size(288, 18),
            ForeColor = AppleTheme.TextSecondary,
            Font = new Font("Segoe UI", 8.25F)
        };
        _pageAutoPanel.Controls.AddRange(new Control[] { _fineTuneCornersSwitch, _pageAutoSizeLabel });

        // --- Sub-panel for Manual mode ("Options" box matching user's screenshot + A4 210x297mm preset!) ---
        _pageManualOptionsPanel = new Panel
        {
            Location = new Point(12, 74),
            Size = new Size(292, 130),
            BackColor = AppleTheme.CardBg,
            Visible = false
        };
        _pageManualOptionsPanel.Paint += (_, e) =>
        {
            if (_pageManualOptionsPanel.Width <= 12 || _pageManualOptionsPanel.Height <= 16)
            {
                return;
            }
            AppleTheme.ConfigureHighQuality(e.Graphics);
            RectangleF boxRect = new(0.5f, 8f, _pageManualOptionsPanel.Width - 1.5f, _pageManualOptionsPanel.Height - 9f);
            using GraphicsPath path = AppleTheme.CreateRoundRect(boxRect, 8f);
            using SolidBrush subBg = new(Color.FromArgb(35, 35, 38));
            using Pen border = new(AppleTheme.CardBorder, 1f);
            e.Graphics.FillPath(subBg, path);
            e.Graphics.DrawPath(border, path);

            // "Options" caption matching ScanTailor's Page Box -> Manual -> Options group
            using SolidBrush captionBg = new(Color.FromArgb(35, 35, 38));
            using Font capFont = new("Segoe UI", 7.75F, FontStyle.Bold);
            using SolidBrush capText = new(AppleTheme.TextSecondary);
            e.Graphics.FillRectangle(captionBg, 10f, 1f, 76f, 14f);
            e.Graphics.DrawString("Options (mm)", capFont, capText, new PointF(12f, 0f));
        };

        Label wLbl = new()
        {
            Text = "Width",
            Location = new Point(10, 25),
            Size = new Size(44, 22),
            TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = AppleTheme.TextSecondary,
            BackColor = Color.FromArgb(35, 35, 38),
            Font = new Font("Segoe UI", 8.5F)
        };
        _pageWidthMmSpin = CreateDarkNumeric(54, 24, 84, decimals: 1, min: 10m, max: 2500m, inc: 1.0m, val: 210.0m);
        _pageWidthMmSpin.ValueChanged += (_, _) =>
        {
            if (_suppressUiEvents) return;
            ApplyManualPageSizeMm((double)_pageWidthMmSpin.Value, (double)_pageHeightMmSpin.Value);
        };

        Label hLbl = new()
        {
            Text = "Height",
            Location = new Point(148, 25),
            Size = new Size(48, 22),
            TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = AppleTheme.TextSecondary,
            BackColor = Color.FromArgb(35, 35, 38),
            Font = new Font("Segoe UI", 8.5F)
        };
        _pageHeightMmSpin = CreateDarkNumeric(198, 24, 84, decimals: 1, min: 10m, max: 2500m, inc: 1.0m, val: 297.0m);
        _pageHeightMmSpin.ValueChanged += (_, _) =>
        {
            if (_suppressUiEvents) return;
            ApplyManualPageSizeMm((double)_pageWidthMmSpin.Value, (double)_pageHeightMmSpin.Value);
        };

        // Requested A4 one-click button -> sets 210 × 297 mm immediately!
        _pageA4Btn = new AppleButton
        {
            Text = "A4 (210 × 297 mm)",
            Location = new Point(10, 58),
            Size = new Size(192, 30),
            ButtonStyle = AppleButtonStyle.TintedOrange,
            CornerRadius = 7.5f
        };
        _pageA4Btn.Click += (_, _) =>
        {
            SwitchActiveTab(ActiveFilterTab.SelectContent);
            ApplyManualPageSizeMm(PhysSizeCalc.A4WidthMm, PhysSizeCalc.A4HeightMm);
        };

        _pageSwapOrientBtn = new AppleButton
        {
            Text = "↔ 轉橫向",
            Location = new Point(208, 58),
            Size = new Size(74, 30),
            ButtonStyle = AppleButtonStyle.Secondary,
            CornerRadius = 7.5f
        };
        _pageSwapOrientBtn.Click += (_, _) =>
        {
            double curW = (double)_pageWidthMmSpin.Value;
            double curH = (double)_pageHeightMmSpin.Value;
            ApplyManualPageSizeMm(curH, curW);
        };

        Label dpiLbl = new()
        {
            Text = "參考 DPI：",
            Location = new Point(10, 97),
            Size = new Size(68, 22),
            TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = AppleTheme.TextSecondary,
            BackColor = Color.FromArgb(35, 35, 38),
            Font = new Font("Segoe UI", 8.25F)
        };
        _dpiSpinBox = CreateDarkNumeric(78, 96, 76, decimals: 0, min: 36m, max: 4800m, inc: 50m, val: 300m);
        _dpiSpinBox.ValueChanged += (_, _) =>
        {
            if (_suppressUiEvents) return;
            double dpi = (double)_dpiSpinBox.Value;
            _canvas.DpiX = dpi;
            _canvas.DpiY = dpi;
            if (_canvas.PageBoxMode == BoxDetectMode.Manual)
            {
                ApplyManualPageSizeMm((double)_pageWidthMmSpin.Value, (double)_pageHeightMmSpin.Value);
            }
            else
            {
                SyncSelectContentSpinBoxesFromCanvas();
            }
        };

        _pageCenterBtn = new AppleButton
        {
            Text = "置中於影像",
            Location = new Point(162, 95),
            Size = new Size(120, 26),
            ButtonStyle = AppleButtonStyle.Subtle
        };
        _pageCenterBtn.Click += (_, _) =>
        {
            ApplyManualPageSizeMm((double)_pageWidthMmSpin.Value, (double)_pageHeightMmSpin.Value, centerOnImage: true);
        };

        _pageManualOptionsPanel.Controls.AddRange(new Control[]
        {
            wLbl, _pageWidthMmSpin, hLbl, _pageHeightMmSpin,
            _pageA4Btn, _pageSwapOrientBtn,
            dpiLbl, _dpiSpinBox, _pageCenterBtn
        });

        // --- Framing dropdown shown whenever Page Box is Auto or Manual ---
        _pageFramingPanel = new Panel
        {
            Location = new Point(12, 210),
            Size = new Size(292, 34),
            BackColor = AppleTheme.CardBg,
            Visible = false
        };

        Label frameLbl = CreateCardLabel("頁面輸出：", 2, 5, 74);
        _pageOutputModeCombo = CreateDarkCombo(78, 4, 214, new[]
        {
            "清除框外雜訊 (1:1 原比例)",
            "將頁面框置中至畫布 (1:1)",
            "縮放頁面框以填滿畫布 (Fit)"
        });
        _pageOutputModeCombo.SelectedIndexChanged += (_, _) =>
        {
            if (_suppressUiEvents) return;
            _pageBoxOutputMode = (PageBoxOutputMode)System.Math.Clamp(_pageOutputModeCombo.SelectedIndex, 0, 2);
            ScheduleTokenSync();
        };
        _pageFramingPanel.Controls.AddRange(new Control[] { frameLbl, _pageOutputModeCombo });

        card.Controls.AddRange(new Control[]
        {
            _pageModeSeg,
            _pageAutoPanel,
            _pageManualOptionsPanel,
            _pageFramingPanel
        });
        return card;
    }

    /// <summary>
    /// Replicates ScanTailor Advanced's Select Content -> Content Box panel (Disable / Auto / Manual).
    /// </summary>
    private AppleCardPanel BuildContentBoxCard()
    {
        AppleCardPanel card = new()
        {
            Title = "Content Box · 正文內容框",
            BadgeText = "Disable",
            BadgeColor = AppleTheme.AccentBlue,
            Size = new Size(316, 168),
            Margin = new Padding(0, 0, 0, 10)
        };

        _contentModeSeg = new AppleSegmentedControl
        {
            Items = new[] { "Disable", "Auto", "Manual" },
            Location = new Point(12, 36),
            Size = new Size(292, 30),
            SelectedIndex = 0,
            ActivePillColor = AppleTheme.AccentBlue
        };
        _contentModeSeg.SelectedIndexChanged += (_, _) =>
        {
            if (_suppressUiEvents) return;
            SwitchActiveTab(ActiveFilterTab.SelectContent);
            BoxDetectMode targetMode = (BoxDetectMode)System.Math.Clamp(_contentModeSeg.SelectedIndex, 0, 2);

            if (targetMode == BoxDetectMode.Disabled)
            {
                _canvas.ContentBoxMode = BoxDetectMode.Disabled;
                SyncSelectContentSpinBoxesFromCanvas();
                RefreshAllStageUiState();
                ScheduleTokenSync();
            }
            else if (targetMode == BoxDetectMode.Auto)
            {
                RunAutoContentBox(syncAfter: true);
            }
            else
            {
                if (_canvas.ContentRect.IsEmpty)
                {
                    CreateManualContentBoxAt(null);
                }
                else
                {
                    _canvas.ContentBoxMode = BoxDetectMode.Manual;
                    SyncSelectContentSpinBoxesFromCanvas();
                    RefreshAllStageUiState();
                    ScheduleTokenSync();
                }
            }
        };

        _contentSizeLabel = new Label
        {
            Text = "狀態：未啟用（保留整頁原貌）",
            Location = new Point(14, 73),
            Size = new Size(288, 20),
            ForeColor = AppleTheme.TextSecondary,
            BackColor = AppleTheme.CardBg,
            Font = new Font("Segoe UI", 8.25F)
        };

        _contentRedetectBtn = new AppleButton
        {
            Text = "自動框選正文",
            Location = new Point(12, 99),
            Size = new Size(142, 28),
            ButtonStyle = AppleButtonStyle.TintedBlue
        };
        _contentRedetectBtn.Click += (_, _) =>
        {
            SwitchActiveTab(ActiveFilterTab.SelectContent);
            RunAutoContentBox(syncAfter: true);
        };

        _contentClearOrCreateBtn = new AppleButton
        {
            Text = "手動建立內容框",
            Location = new Point(162, 99),
            Size = new Size(142, 28),
            ButtonStyle = AppleButtonStyle.Secondary
        };
        _contentClearOrCreateBtn.Click += (_, _) =>
        {
            SwitchActiveTab(ActiveFilterTab.SelectContent);
            if (_canvas.ContentBoxMode != BoxDetectMode.Disabled && !_canvas.ContentRect.IsEmpty)
            {
                RemoveManualContentBox();
            }
            else
            {
                CreateManualContentBoxAt(null);
            }
        };

        Label tipLbl = new()
        {
            Text = "雙擊靠近文字處可自動吸附邊緣 · Shift+拖曳整體平移",
            Location = new Point(14, 134),
            Size = new Size(288, 22),
            ForeColor = AppleTheme.TextMuted,
            BackColor = AppleTheme.CardBg,
            Font = new Font("Segoe UI", 7.85F)
        };

        card.Controls.AddRange(new Control[]
        {
            _contentModeSeg,
            _contentSizeLabel,
            _contentRedetectBtn,
            _contentClearOrCreateBtn,
            tipLbl
        });
        return card;
    }

    private AppleCardPanel BuildDewarpCard()
    {
        AppleCardPanel card = new()
        {
            Title = "書頁曲面展平 · Dewarping",
            BadgeText = "Off",
            BadgeColor = AppleTheme.AccentBlue,
            Size = new Size(316, 212),
            Margin = new Padding(0, 0, 0, 10)
        };

        _dewarpModeSeg = new AppleSegmentedControl
        {
            Items = new[] { "Off", "Auto", "Manual", "Marginal" },
            Location = new Point(12, 36),
            Size = new Size(292, 30),
            SelectedIndex = 0,
            ActivePillColor = AppleTheme.AccentBlue
        };
        _dewarpModeSeg.SelectedIndexChanged += (_, _) =>
        {
            if (_suppressUiEvents) return;
            DewarpingMode mode = (DewarpingMode)System.Math.Clamp(_dewarpModeSeg.SelectedIndex, 0, 3);
            SwitchActiveTab(ActiveFilterTab.Dewarping);
            if (mode == DewarpingMode.Off)
            {
                _canvas.DewarpingMode = DewarpingMode.Off;
                RefreshAllStageUiState();
                ScheduleTokenSync();
            }
            else
            {
                RunAutoDewarping(mode);
            }
        };

        Label depthLbl = CreateCardLabel("深度感知 (Depth Perception)", 14, 78, 195);
        _depthSpinBox = CreateDarkNumeric(222, 77, 82, decimals: 1, min: 0.1m, max: 3.0m, inc: 0.1m, val: 2.0m);
        _depthSpinBox.ValueChanged += (_, _) =>
        {
            if (_suppressUiEvents) return;
            double val = (double)_depthSpinBox.Value;
            _suppressUiEvents = true;
            _depthSlider.Value = val;
            _suppressUiEvents = false;
            _canvas.DepthPerception = val;
            ScheduleTokenSync();
        };

        _depthSlider = new AppleSlider
        {
            Location = new Point(10, 106),
            Size = new Size(296, 24),
            Minimum = 0.1,
            Maximum = 3.0,
            Value = 2.0,
            CenterOrigin = false
        };
        _depthSlider.ValueChanged += (_, _) =>
        {
            if (_suppressUiEvents) return;
            double val = System.Math.Round(_depthSlider.Value, 2);
            _suppressUiEvents = true;
            _depthSpinBox.Value = ClampDecimal(val, 0.1m, 3.0m);
            _suppressUiEvents = false;
            _canvas.DepthPerception = val;
        };
        _depthSlider.ValueCommitted += (_, _) =>
        {
            if (_suppressUiEvents) return;
            ScheduleTokenSync();
        };

        _resetCurvesBtn = new AppleButton
        {
            Text = "重設上下 5 點基準曲線",
            Location = new Point(12, 138),
            Size = new Size(292, 29),
            ButtonStyle = AppleButtonStyle.Secondary
        };
        _resetCurvesBtn.Click += (_, _) =>
        {
            if (_sourceImage == null) return;
            SwitchActiveTab(ActiveFilterTab.Dewarping);
            _canvas.DewarpingMode = DewarpingMode.Manual;
            _canvas.SetDistortionModel(DistortionModel.CreateDefault(_sourceImage.Width, _sourceImage.Height));
            RefreshAllStageUiState();
            ScheduleTokenSync();
        };

        Label hintLbl = new()
        {
            Text = "點擊藍線新增紅點 · 按 D 或右鍵刪點 · Ctrl/Shift 拖端點鎖軸",
            Location = new Point(14, 174),
            Size = new Size(288, 28),
            ForeColor = AppleTheme.TextMuted,
            BackColor = AppleTheme.CardBg,
            Font = new Font("Segoe UI", 7.85F)
        };

        card.Controls.AddRange(new Control[]
        {
            _dewarpModeSeg,
            depthLbl, _depthSpinBox, _depthSlider,
            _resetCurvesBtn, hintLbl
        });
        return card;
    }

    private AppleCardPanel BuildOutputCard()
    {
        AppleCardPanel card = new()
        {
            Title = "輸出與流程總覽 · Output",
            BadgeText = "Live",
            BadgeColor = AppleTheme.AccentGreen,
            Size = new Size(316, 166),
            Margin = new Padding(0, 0, 0, 4)
        };

        _pipelineSummaryLabel = new Label
        {
            Text = "糾偏 0.00° · 內容框 Off · 展平 Off",
            Location = new Point(14, 36),
            Size = new Size(288, 20),
            ForeColor = Color.FromArgb(165, 210, 255),
            BackColor = AppleTheme.CardBg,
            Font = new Font("Segoe UI", 8.25F, FontStyle.Bold)
        };

        Label bgLbl = CreateCardLabel("邊緣底色：", 14, 65, 76);
        _bgFillCombo = CreateDarkCombo(94, 63, 210, new[]
        {
            "自動偵測紙張底色",
            "純白 (White)",
            "Paint.NET 副色",
            "透明 (Transparent)"
        });
        _bgFillCombo.SelectedIndexChanged += (_, _) =>
        {
            if (_suppressUiEvents) return;
            _deskewedCache = null;
            ScheduleTokenSync();
        };

        _clearOutsideSwitch = new AppleToggleSwitch
        {
            Text = "清除曲面網格外殘留邊緣",
            Location = new Point(14, 99),
            Size = new Size(288, 24),
            Checked = false
        };
        _clearOutsideSwitch.CheckedChanged += (_, _) =>
        {
            if (_suppressUiEvents) return;
            ScheduleTokenSync();
        };

        _livePdnSyncSwitch = new AppleToggleSwitch
        {
            Text = "即時同步預覽至 Paint.NET 畫布",
            Location = new Point(14, 129),
            Size = new Size(288, 24),
            Checked = true
        };
        _livePdnSyncSwitch.CheckedChanged += (_, _) =>
        {
            _outputCard.BadgeText = _livePdnSyncSwitch.Checked ? "Live" : "Manual";
            _outputCard.BadgeColor = _livePdnSyncSwitch.Checked ? AppleTheme.AccentGreen : AppleTheme.TextMuted;
            if (!_suppressUiEvents && _livePdnSyncSwitch.Checked)
            {
                UpdateTokenFromDialog();
            }
        };

        card.Controls.AddRange(new Control[]
        {
            _pipelineSummaryLabel,
            bgLbl, _bgFillCombo,
            _clearOutsideSwitch,
            _livePdnSyncSwitch
        });
        return card;
    }

    private void SwitchActiveTab(ActiveFilterTab tab)
    {
        if (tab != ActiveFilterTab.Deskew)
        {
            RebuildDeskewedImageIfNeeded();
        }

        _canvas.ActiveTab = tab;
        if (_previewResultBtn is { IsChecked: true })
        {
            bool prev = _suppressUiEvents;
            _suppressUiEvents = true;
            _previewResultBtn.IsChecked = false;
            _suppressUiEvents = false;
            _canvas.ShowFinalPreview = false;
        }

        RefreshAllStageUiState();
    }

    private void ApplyAngleStep(double delta)
    {
        SwitchActiveTab(ActiveFilterTab.Deskew);
        SetAngleInternal(_canvas.DeskewAngleDeg + delta, switchToManual: true);
        UpdateSkewConfidenceText();
        _deskewedCache = null;
        _autoBoxesNeedRefresh = true;
        ScheduleTokenSync();
    }

    /// <summary>
    /// Synchronizes all Apple segmented controls, contextual card visibility, dynamic Page Box height,
    /// badges, and pipeline summary in one atomic pass.
    /// </summary>
    private void RefreshAllStageUiState()
    {
        if (_canvas == null) return;

        bool prevSuppress = _suppressUiEvents;
        _suppressUiEvents = true;
        try
        {
            if (_stageSegmented != null)
            {
                _stageSegmented.SelectedIndex = (int)_canvas.ActiveTab;
            }
            if (_previewResultBtn != null)
            {
                _previewResultBtn.IsChecked = _canvas.ShowFinalPreview;
            }

            // Contextual card visibility matching the selected stage tab (zero scroll clutter on 1080p!)
            bool onDeskew = _canvas.ActiveTab == ActiveFilterTab.Deskew;
            bool onSelect = _canvas.ActiveTab == ActiveFilterTab.SelectContent;
            bool onDewarp = _canvas.ActiveTab == ActiveFilterTab.Dewarping;

            _deskewCard.Visible = onDeskew;
            _deskewCard.IsActiveStage = onDeskew;

            _pageBoxCard.Visible = onSelect;
            _pageBoxCard.IsActiveStage = onSelect;

            _contentBoxCard.Visible = onSelect;
            _contentBoxCard.IsActiveStage = onSelect;

            _dewarpCard.Visible = onDewarp;
            _dewarpCard.IsActiveStage = onDewarp;

            // 1. Deskew state
            _deskewModeSeg.SelectedIndex = _deskewMode == DeskewMode.Auto ? 0 : 1;
            _deskewCard.BadgeText = $"{(_deskewMode == DeskewMode.Auto ? "Auto" : "Manual")} {_canvas.DeskewAngleDeg:+0.00;-0.00;0.00}°";

            // 2A. Page Box dynamic layout & badge
            _pageModeSeg.SelectedIndex = (int)_canvas.PageBoxMode;
            bool pageAuto = _canvas.PageBoxMode == BoxDetectMode.Auto;
            bool pageManual = _canvas.PageBoxMode == BoxDetectMode.Manual;
            bool pageActive = pageAuto || pageManual;

            _pageAutoPanel.Visible = pageAuto;
            _pageManualOptionsPanel.Visible = pageManual;
            _pageFramingPanel.Visible = pageActive;

            if (!pageActive)
            {
                _pageBoxCard.Height = 82;
                _pageBoxCard.BadgeText = "Off";
            }
            else if (pageAuto)
            {
                _pageFramingPanel.Location = new Point(12, 134);
                _pageBoxCard.Height = 178;
                var (wMm, hMm) = PhysSizeCalc.PixelsToMm(_canvas.PageRect.Width, _canvas.PageRect.Height, EffectiveDpiX, EffectiveDpiY);
                _pageBoxCard.BadgeText = $"Auto · {wMm:F0}×{hMm:F0}mm";
            }
            else
            {
                _pageFramingPanel.Location = new Point(12, 210);
                _pageBoxCard.Height = 254;
                var (wMm, hMm) = PhysSizeCalc.PixelsToMm(_canvas.PageRect.Width, _canvas.PageRect.Height, EffectiveDpiX, EffectiveDpiY);
                bool isA4 = (System.Math.Abs(wMm - 210.0) <= 0.6 && System.Math.Abs(hMm - 297.0) <= 0.6) ||
                            (System.Math.Abs(wMm - 297.0) <= 0.6 && System.Math.Abs(hMm - 210.0) <= 0.6);
                _pageBoxCard.BadgeText = isA4 ? "A4 · 210×297" : $"{wMm:F0}×{hMm:F0} mm";
            }

            // 2B. Content Box state & badge
            _contentModeSeg.SelectedIndex = (int)_canvas.ContentBoxMode;
            bool hasContentBox = _canvas.ContentBoxMode != BoxDetectMode.Disabled && !_canvas.ContentRect.IsEmpty;
            _contentClearOrCreateBtn.Text = hasContentBox ? "移除內容框 (Del)" : "建立內容框 (Ins)";
            _contentBoxCard.BadgeText = _canvas.ContentBoxMode switch
            {
                BoxDetectMode.Disabled => "Off",
                BoxDetectMode.Auto => "Auto",
                _ => _canvas.ContentRect.IsEmpty ? "Empty" : "Manual"
            };

            // 3. Dewarp state & badge
            _dewarpModeSeg.SelectedIndex = (int)_canvas.DewarpingMode;
            _dewarpCard.BadgeText = _canvas.DewarpingMode.ToString();

            // 4. Pipeline summary pill line
            string pageSummary = _canvas.PageBoxMode == BoxDetectMode.Disabled
                ? "Page:Off"
                : $"Page:{_pageBoxCard.BadgeText}";
            string contentSummary = _canvas.ContentBoxMode == BoxDetectMode.Disabled
                ? "Content:Off"
                : $"Content:{_contentBoxCard.BadgeText}";
            _pipelineSummaryLabel.Text = $"糾偏 {_canvas.DeskewAngleDeg:+0.00;-0.00;0.00}° · {pageSummary} · {contentSummary} · 展平:{_canvas.DewarpingMode}";
        }
        finally
        {
            _suppressUiEvents = prevSuppress;
        }
    }

    private static Label CreateCardLabel(string text, int x, int y, int width)
    {
        return new Label
        {
            Text = text,
            Location = new Point(x, y),
            Size = new Size(width, 22),
            TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = AppleTheme.TextPrimary,
            BackColor = AppleTheme.CardBg,
            Font = new Font("Segoe UI", 8.75F)
        };
    }

    private static NumericUpDown CreateDarkNumeric(
        int x,
        int y,
        int width,
        int decimals,
        decimal min,
        decimal max,
        decimal inc,
        decimal val)
    {
        return new NumericUpDown
        {
            Location = new Point(x, y),
            Size = new Size(width, 24),
            DecimalPlaces = decimals,
            Minimum = min,
            Maximum = max,
            Increment = inc,
            Value = val,
            TextAlign = HorizontalAlignment.Right,
            BackColor = AppleTheme.InputBg,
            ForeColor = AppleTheme.TextPrimary,
            BorderStyle = BorderStyle.FixedSingle
        };
    }

    private static ComboBox CreateDarkCombo(int x, int y, int width, object[] items)
    {
        ComboBox combo = new()
        {
            Location = new Point(x, y),
            Size = new Size(width, 24),
            DropDownStyle = ComboBoxStyle.DropDownList,
            BackColor = AppleTheme.InputBg,
            ForeColor = AppleTheme.TextPrimary,
            FlatStyle = FlatStyle.Flat
        };
        combo.Items.AddRange(items);
        combo.SelectedIndex = 0;
        return combo;
    }

    private static decimal ClampDecimal(double v, decimal min, decimal max)
    {
        decimal dv = (decimal)System.Math.Round(v, 3);
        return System.Math.Clamp(dv, min, max);
    }
}
