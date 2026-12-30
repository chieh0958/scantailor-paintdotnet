using System;
using System.ComponentModel;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using PaintDotNet.Effects;
using PaintDotNet.Imaging;
using ScanTailor.Core;
using ScanTailor.Core.Deskew;
using ScanTailor.Core.Dewarping;
using ScanTailor.Core.ImageProc;

namespace ScanTailorPdnEffect.UI;

/// <summary>
/// Custom Paint.NET 5.2+ EffectConfigForm replicating ScanTailor Advanced's Deskew &amp; Dewarping
/// sidebar OptionsWidget + interactive grid viewport.
/// </summary>
[DesignerCategory("Code")]
public sealed class ScanTailorConfigForm : EffectConfigForm<ScanTailorEffect, ScanTailorConfigToken>
{
    private BgraImage? _sourceImage;
    private BgraImage? _deskewedCache;
    private double _deskewedCacheAngle = double.NaN;
    private Bgra32 _autoPaperColor = Bgra32.White;
    private Bgra32 _secondaryColor = Bgra32.White;
    private double _dpiX = 300.0;
    private double _dpiY = 300.0;

    private bool _suppressUiEvents;
    private DeskewMode _deskewMode = DeskewMode.Auto;
    private double _lastSkewConfidence;
    private SkewResult? _cachedInitialAutoSkew;

    // Top bar controls
    private Button? _tabDeskewBtn;
    private Button? _tabDewarpBtn;
    private CheckBox? _previewResultToggle;
    private Button? _zoomOutBtn;
    private Button? _zoom100Btn;
    private Button? _zoomInBtn;
    private Button? _zoomFitBtn;
    private Label? _zoomLabel;

    // Main interactive canvas
    private ScanTailorCanvasControl _canvas = null!;

    // Status bar
    private Label? _statusTipLabel;
    private Label? _coordLabel;

    // Right sidebar — Deskew section (matching deskew::OptionsWidget)
    private Button _deskewAutoBtn = null!;
    private Button _deskewManualBtn = null!;
    private NumericUpDown _angleSpinBox = null!;
    private TrackBar _angleSlider = null!;
    private Button _nudgeLeftBtn = null!;
    private Button _resetZeroBtn = null!;
    private Button _nudgeRightBtn = null!;
    private NumericUpDown _gridSizeSpinBox = null!;
    private Label _skewConfidenceLabel = null!;

    // Right sidebar — Dewarping section (matching output::OptionsWidget Dewarping panel)
    private Button _dewarpOffBtn = null!;
    private Button _dewarpAutoBtn = null!;
    private Button _dewarpManualBtn = null!;
    private Button _dewarpMarginalBtn = null!;
    private NumericUpDown _depthSpinBox = null!;
    private TrackBar _depthSlider = null!;
    private Button _resetCurvesBtn = null!;

    // Right sidebar — Output & Background Fill
    private ComboBox _bgFillCombo = null!;
    private CheckBox _clearOutsideCheck = null!;
    private CheckBox _livePdnSyncCheck = null!;

    // Footer buttons
    private Button _okBtn = null!;
    private Button _cancelBtn = null!;

    // Debounce timer for live Paint.NET canvas token updates & preview rebuilds
    private Timer _syncTimer = null!;

    protected override bool UseAppThemeColorsDefault => false;

    public ScanTailorConfigForm()
    {
        UseAppThemeColors = false;
        InitializeLayout();
    }

    protected override EffectConfigToken OnCreateInitialToken()
    {
        return new ScanTailorConfigToken
        {
            Initialized = false,
            ActiveTab = ActiveFilterTab.Deskew,
            DeskewMode = DeskewMode.Auto,
            DeskewAngleDeg = 0.0,
            GridCellSize = 20,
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
            _canvas.DewarpingMode = token.DewarpingMode;
            _canvas.DepthPerception = token.DepthPerception;

            DistortionModel? model = token.BuildDistortionModel();
            if (model == null || !model.IsValid())
            {
                model = DistortionModel.CreateDefault(_sourceImage.Width, _sourceImage.Height, token.DewarpingMode);
            }
            _canvas.SetDistortionModel(model);

            _angleSpinBox.Value = ClampDecimal(angle, -45m, 45m);
            _angleSlider.Value = System.Math.Clamp((int)System.Math.Round(angle * 100.0), -4500, 4500);
            _gridSizeSpinBox.Value = System.Math.Clamp(token.GridCellSize, 10, 80);

            _depthSpinBox.Value = ClampDecimal(token.DepthPerception, 0.1m, 3.0m);
            _depthSlider.Value = System.Math.Clamp((int)System.Math.Round(token.DepthPerception * 10.0), 1, 30);

            _bgFillCombo.SelectedIndex = System.Math.Clamp((int)token.BackgroundFillMode, 0, 3);
            _clearOutsideCheck.Checked = token.ClearOutsideDewarpBounds;

            RefreshToggleButtonStyles();
            UpdateSkewConfidenceText();
            RebuildDeskewedImageIfNeeded();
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
        dstToken.DewarpingMode = _canvas.DewarpingMode;
        dstToken.DepthPerception = _canvas.DepthPerception;
        dstToken.TopSplinePoints = _canvas.TopSpline.ControlPoints.ToList();
        dstToken.BottomSplinePoints = _canvas.BottomSpline.ControlPoints.ToList();
        dstToken.BackgroundFillMode = (BackgroundFillMode)System.Math.Clamp(_bgFillCombo.SelectedIndex, 0, 3);
        dstToken.ClearOutsideDewarpBounds = _clearOutsideCheck.Checked;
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
        SkewResult res = finder.EstimateDeskewAngle(_sourceImage, _dpiX, _dpiY);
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
        (_dpiX, _dpiY) = ScanTailorEffect.ExtractDpi(Environment.Document.Resolution);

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
            DistortionModel? model = _canvas.DewarpingMode == DewarpingMode.Off ? null : _canvas.GetDistortionModel();
            BgraImage result = ScanTailorPipeline.Process(
                _sourceImage,
                _canvas.DeskewAngleDeg,
                _canvas.DewarpingMode,
                model,
                _canvas.DepthPerception,
                CurrentBackgroundColor(),
                _clearOutsideCheck.Checked,
                highQualityDeskew: true);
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
            SkewResult res = finder.EstimateDeskewAngle(_sourceImage, _dpiX, _dpiY);
            _lastSkewConfidence = res.Confidence;
            _deskewMode = DeskewMode.Auto;
            double angle = res.IsConfident ? res.DeskewAngleDeg : 0.0;

            SetAngleInternal(angle, switchToManual: false);
            UpdateSkewConfidenceText();
            RefreshToggleButtonStyles();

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

    private void RunAutoDewarping(DewarpingMode mode)
    {
        if (_sourceImage == null) return;
        RebuildDeskewedImageIfNeeded();
        BgraImage workImg = _deskewedCache ?? _sourceImage;

        Cursor? prev = Cursor.Current;
        Cursor.Current = Cursors.WaitCursor;
        try
        {
            _canvas.DewarpingMode = mode;
            if (mode is DewarpingMode.Auto or DewarpingMode.Marginal)
            {
                DistortionModel autoModel = AutoDewarpTracer.BuildAutoModel(workImg, mode, _canvas.DepthPerception);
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

            RefreshToggleButtonStyles();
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

        _suppressUiEvents = true;
        try
        {
            _canvas.DeskewAngleDeg = clamped;
            _angleSpinBox.Value = ClampDecimal(clamped, -45m, 45m);
            _angleSlider.Value = System.Math.Clamp((int)System.Math.Round(clamped * 100.0), -4500, 4500);
            RefreshToggleButtonStyles();
        }
        finally
        {
            _suppressUiEvents = false;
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
        if (_canvas.ActiveTab == ActiveFilterTab.Dewarping)
        {
            RebuildDeskewedImageIfNeeded();
        }
        if (_canvas.ShowFinalPreview)
        {
            RebuildPreviewResultImage();
        }
        if (_livePdnSyncCheck.Checked)
        {
            UpdateTokenFromDialog();
        }
    }

    private void UpdateSkewConfidenceText()
    {
        if (_deskewMode == DeskewMode.Manual)
        {
            _skewConfidenceLabel.Text = $"模式：手動微調 ({_canvas.DeskewAngleDeg:+0.00;-0.00;0.00}°)";
            _skewConfidenceLabel.ForeColor = Color.FromArgb(180, 210, 255);
        }
        else if (_lastSkewConfidence >= SkewResult.GoodConfidence)
        {
            _skewConfidenceLabel.Text = $"自動偵測：{_canvas.DeskewAngleDeg:+0.00;-0.00;0.00}° (信賴度 {_lastSkewConfidence:F1} ✓)";
            _skewConfidenceLabel.ForeColor = Color.FromArgb(130, 235, 155);
        }
        else
        {
            _skewConfidenceLabel.Text = $"自動偵測：未檢出明顯傾斜 (信賴度 {_lastSkewConfidence:F1})";
            _skewConfidenceLabel.ForeColor = Color.FromArgb(215, 200, 130);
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

        Text = "ScanTailor Advanced — 自動糾偏與書頁曲面展平 (Paint.NET Plugin)";
        MinimumSize = new Size(1020, 680);
        Size = new Size(1220, 780);
        StartPosition = FormStartPosition.CenterParent;
        KeyPreview = true;
        BackColor = Color.FromArgb(32, 34, 38);
        ForeColor = Color.FromArgb(235, 238, 245);
        Font = new Font("Segoe UI", 9F, FontStyle.Regular);

        _syncTimer = new Timer { Interval = 140 };
        _syncTimer.Tick += OnSyncTimerTick;

        // Build all child panels and controls FIRST so no layout/resize event ever sees an uninitialized control
        Panel topBar = BuildTopToolbar();
        Panel statusBar = BuildStatusBar();
        Panel rightSidebar = BuildRightSidebar();
        _canvas = new ScanTailorCanvasControl { Dock = DockStyle.Fill };

        // Wire canvas events AFTER all labels/controls exist
        _canvas.DeskewAngleDragging += (_, angle) =>
        {
            SetAngleInternal(angle, switchToManual: true);
            UpdateSkewConfidenceText();
        };
        _canvas.DeskewAngleCommitted += (_, angle) =>
        {
            SetAngleInternal(angle, switchToManual: true);
            UpdateSkewConfidenceText();
            _deskewedCache = null; // Invalidate deskewed cache for Dewarping tab
            ScheduleTokenSync();
        };
        _canvas.DistortionModelDragging += (_, _) =>
        {
            if (_canvas.DewarpingMode is DewarpingMode.Auto or DewarpingMode.Marginal)
            {
                _canvas.DewarpingMode = DewarpingMode.Manual;
                RefreshToggleButtonStyles();
            }
        };
        _canvas.DistortionModelCommitted += (_, _) =>
        {
            if (_canvas.DewarpingMode is DewarpingMode.Auto or DewarpingMode.Marginal)
            {
                _canvas.DewarpingMode = DewarpingMode.Manual;
                RefreshToggleButtonStyles();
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
                var pt = _canvas.LastMouseImageCoord;
                _coordLabel.Text = $"X: {pt.X:F0}, Y: {pt.Y:F0}";
            }
        };

        // Root layout: Left workspace (Top toolbar + Canvas + Bottom status) | Right sidebar (316px)
        TableLayoutPanel root = new()
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Color.FromArgb(32, 34, 38)
        };
        root.SuspendLayout();
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 316F));

        // Left workspace
        TableLayoutPanel leftWorkspace = new()
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Margin = new Padding(0)
        };
        leftWorkspace.SuspendLayout();
        leftWorkspace.RowStyles.Add(new RowStyle(SizeType.Absolute, 44F));
        leftWorkspace.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        leftWorkspace.RowStyles.Add(new RowStyle(SizeType.Absolute, 28F));

        leftWorkspace.Controls.Add(topBar, 0, 0);
        leftWorkspace.Controls.Add(_canvas, 0, 1);
        leftWorkspace.Controls.Add(statusBar, 0, 2);

        root.Controls.Add(leftWorkspace, 0, 0);
        root.Controls.Add(rightSidebar, 1, 0);
        Controls.Add(root);

        AcceptButton = _okBtn;
        CancelButton = _cancelBtn;

        RefreshToggleButtonStyles();

        leftWorkspace.ResumeLayout(performLayout: false);
        root.ResumeLayout(performLayout: false);
        ResumeLayout(performLayout: true);
    }

    private Panel BuildTopToolbar()
    {
        Panel bar = new()
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(26, 28, 32),
            Padding = new Padding(8, 6, 8, 6)
        };

        FlowLayoutPanel leftFlow = new()
        {
            Dock = DockStyle.Left,
            AutoSize = true,
            WrapContents = false,
            FlowDirection = FlowDirection.LeftToRight
        };

        _tabDeskewBtn = CreateToolbarButton("1. 傾斜糾偏 (Deskew)", 160);
        _tabDeskewBtn.Click += (_, _) => SwitchActiveTab(ActiveFilterTab.Deskew);

        _tabDewarpBtn = CreateToolbarButton("2. 曲面展平 (Dewarping)", 175);
        _tabDewarpBtn.Click += (_, _) => SwitchActiveTab(ActiveFilterTab.Dewarping);

        _previewResultToggle = new CheckBox
        {
            Appearance = Appearance.Button,
            Text = "預覽校正結果",
            AutoSize = false,
            Size = new Size(120, 30),
            TextAlign = ContentAlignment.MiddleCenter,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(45, 48, 55),
            ForeColor = Color.FromArgb(230, 235, 245),
            Margin = new Padding(12, 0, 0, 0)
        };
        _previewResultToggle.FlatAppearance.BorderColor = Color.FromArgb(75, 82, 95);
        _previewResultToggle.CheckedChanged += (_, _) =>
        {
            _canvas.ShowFinalPreview = _previewResultToggle.Checked;
            RefreshToggleButtonStyles();
            if (_previewResultToggle.Checked)
            {
                RebuildPreviewResultImage();
            }
        };

        leftFlow.Controls.Add(_tabDeskewBtn);
        leftFlow.Controls.Add(_tabDewarpBtn);
        leftFlow.Controls.Add(_previewResultToggle);

        FlowLayoutPanel rightFlow = new()
        {
            Dock = DockStyle.Right,
            AutoSize = true,
            WrapContents = false,
            FlowDirection = FlowDirection.LeftToRight
        };

        _zoomOutBtn = CreateToolbarButton("−", 32);
        _zoomOutBtn.Click += (_, _) => _canvas.SetZoom(_canvas.Zoom / 1.2f);

        _zoomLabel = new Label
        {
            Text = "100%",
            AutoSize = false,
            Size = new Size(52, 30),
            TextAlign = ContentAlignment.MiddleCenter,
            ForeColor = Color.FromArgb(210, 215, 225)
        };

        _zoomInBtn = CreateToolbarButton("+", 32);
        _zoomInBtn.Click += (_, _) => _canvas.SetZoom(_canvas.Zoom * 1.2f);

        _zoom100Btn = CreateToolbarButton("100%", 52);
        _zoom100Btn.Click += (_, _) => _canvas.SetZoom(1.0f);

        _zoomFitBtn = CreateToolbarButton("適合視窗", 74);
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
            BackColor = Color.FromArgb(24, 26, 30),
            Padding = new Padding(10, 4, 10, 4)
        };

        _statusTipLabel = new Label
        {
            Dock = DockStyle.Fill,
            Text = "拖曳左右藍色圓弧球點旋轉 | Ctrl+滾輪 旋轉 0.10° | Ctrl+Shift+滾輪 細微旋轉 0.05° | , / . 鍵微調",
            TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = Color.FromArgb(185, 195, 210)
        };

        _coordLabel = new Label
        {
            Dock = DockStyle.Right,
            Width = 130,
            Text = "X: 0, Y: 0",
            TextAlign = ContentAlignment.MiddleRight,
            ForeColor = Color.FromArgb(150, 160, 175)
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
            BackColor = Color.FromArgb(36, 38, 44),
            Padding = new Padding(10)
        };

        // Footer OK / Cancel buttons docked at bottom
        Panel footer = new()
        {
            Dock = DockStyle.Bottom,
            Height = 44,
            Padding = new Padding(0, 6, 0, 0)
        };

        _okBtn = new Button
        {
            Text = "確定套用 (OK)",
            DialogResult = DialogResult.OK,
            Width = 144,
            Height = 36,
            Dock = DockStyle.Left,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(0, 110, 215),
            ForeColor = Color.White,
            Font = new Font("Segoe UI", 9.5F, FontStyle.Bold)
        };
        _okBtn.FlatAppearance.BorderSize = 0;
        _okBtn.Click += (_, _) =>
        {
            UpdateTokenFromDialog();
            DialogResult = DialogResult.OK;
            Close();
        };

        _cancelBtn = new Button
        {
            Text = "取消 (Cancel)",
            DialogResult = DialogResult.Cancel,
            Width = 138,
            Height = 36,
            Dock = DockStyle.Right,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(56, 60, 68),
            ForeColor = Color.FromArgb(230, 235, 242)
        };
        _cancelBtn.FlatAppearance.BorderColor = Color.FromArgb(85, 90, 100);
        _cancelBtn.Click += (_, _) =>
        {
            DialogResult = DialogResult.Cancel;
            Close();
        };

        footer.Controls.Add(_okBtn);
        footer.Controls.Add(_cancelBtn);

        // Scrollable stack of ScanTailor GroupBoxes
        FlowLayoutPanel stack = new()
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true
        };

        stack.Controls.Add(BuildDeskewGroupBox());
        stack.Controls.Add(BuildDewarpGroupBox());
        stack.Controls.Add(BuildOutputGroupBox());

        container.Controls.Add(stack);
        container.Controls.Add(footer);
        return container;
    }

    private GroupBox BuildDeskewGroupBox()
    {
        GroupBox box = CreateStyledGroupBox("1. 傾斜糾偏 (Deskew)", 238);

        // Auto / Manual buttons (matching deskew::OptionsWidget.ui)
        _deskewAutoBtn = CreateToggleOptionButton("Auto (自動)", 128, 30);
        _deskewAutoBtn.Location = new Point(12, 24);
        _deskewAutoBtn.Click += (_, _) =>
        {
            SwitchActiveTab(ActiveFilterTab.Deskew);
            RunAutoDeskew(updateCanvasAndToken: true);
        };

        _deskewManualBtn = CreateToggleOptionButton("Manual (手動)", 128, 30);
        _deskewManualBtn.Location = new Point(146, 24);
        _deskewManualBtn.Click += (_, _) =>
        {
            SwitchActiveTab(ActiveFilterTab.Deskew);
            _deskewMode = DeskewMode.Manual;
            UpdateSkewConfidenceText();
            RefreshToggleButtonStyles();
            ScheduleTokenSync();
        };

        _skewConfidenceLabel = new Label
        {
            Text = "自動偵測就緒",
            Location = new Point(12, 59),
            Size = new Size(262, 18),
            ForeColor = Color.FromArgb(145, 225, 165),
            Font = new Font("Segoe UI", 8.25F)
        };

        Label angleLbl = new()
        {
            Text = "旋轉角度 (°)：",
            Location = new Point(12, 86),
            Size = new Size(95, 24),
            TextAlign = ContentAlignment.MiddleLeft
        };

        _angleSpinBox = new NumericUpDown
        {
            Location = new Point(112, 85),
            Size = new Size(162, 26),
            DecimalPlaces = 2,
            Increment = 0.01m,
            Minimum = -45.00m,
            Maximum = 45.00m,
            TextAlign = HorizontalAlignment.Right,
            BackColor = Color.FromArgb(26, 28, 32),
            ForeColor = Color.White
        };
        _angleSpinBox.ValueChanged += (_, _) =>
        {
            if (_suppressUiEvents) return;
            SetAngleInternal((double)_angleSpinBox.Value, switchToManual: true);
            UpdateSkewConfidenceText();
            _deskewedCache = null;
            ScheduleTokenSync();
        };

        _angleSlider = new TrackBar
        {
            Location = new Point(8, 115),
            Size = new Size(270, 32),
            Minimum = -4500,
            Maximum = 4500,
            TickFrequency = 500,
            SmallChange = 10,
            LargeChange = 100,
            AutoSize = false
        };
        _angleSlider.Scroll += (_, _) =>
        {
            if (_suppressUiEvents) return;
            SetAngleInternal(_angleSlider.Value / 100.0, switchToManual: true);
            UpdateSkewConfidenceText();
            _deskewedCache = null;
            ScheduleTokenSync();
        };

        _nudgeLeftBtn = CreateToggleOptionButton("−0.10°", 82, 26);
        _nudgeLeftBtn.Location = new Point(12, 152);
        _nudgeLeftBtn.Click += (_, _) => ApplyAngleStep(-0.10);

        _resetZeroBtn = CreateToggleOptionButton("歸零 0.00°", 90, 26);
        _resetZeroBtn.Location = new Point(99, 152);
        _resetZeroBtn.Click += (_, _) =>
        {
            SetAngleInternal(0.0, switchToManual: true);
            UpdateSkewConfidenceText();
            _deskewedCache = null;
            ScheduleTokenSync();
        };

        _nudgeRightBtn = CreateToggleOptionButton("+0.10°", 82, 26);
        _nudgeRightBtn.Location = new Point(194, 152);
        _nudgeRightBtn.Click += (_, _) => ApplyAngleStep(+0.10);

        Label gridLbl = new()
        {
            Text = "藍色對齊網格間距 (px)：",
            Location = new Point(12, 194),
            Size = new Size(165, 24),
            TextAlign = ContentAlignment.MiddleLeft
        };

        _gridSizeSpinBox = new NumericUpDown
        {
            Location = new Point(184, 193),
            Size = new Size(90, 25),
            Minimum = 10,
            Maximum = 80,
            Value = 20,
            Increment = 2,
            TextAlign = HorizontalAlignment.Right,
            BackColor = Color.FromArgb(26, 28, 32),
            ForeColor = Color.White
        };
        _gridSizeSpinBox.ValueChanged += (_, _) =>
        {
            if (_suppressUiEvents) return;
            _canvas.GridCellSize = (int)_gridSizeSpinBox.Value;
        };

        box.Controls.AddRange(new Control[]
        {
            _deskewAutoBtn, _deskewManualBtn, _skewConfidenceLabel,
            angleLbl, _angleSpinBox, _angleSlider,
            _nudgeLeftBtn, _resetZeroBtn, _nudgeRightBtn,
            gridLbl, _gridSizeSpinBox
        });
        return box;
    }

    private GroupBox BuildDewarpGroupBox()
    {
        GroupBox box = CreateStyledGroupBox("2. 書頁曲面展平 (Dewarping)", 236);

        _dewarpOffBtn = CreateToggleOptionButton("Off (關閉)", 128, 28);
        _dewarpOffBtn.Location = new Point(12, 24);
        _dewarpOffBtn.Click += (_, _) =>
        {
            _canvas.DewarpingMode = DewarpingMode.Off;
            RefreshToggleButtonStyles();
            ScheduleTokenSync();
        };

        _dewarpAutoBtn = CreateToggleOptionButton("Auto (自動文字行)", 128, 28);
        _dewarpAutoBtn.Location = new Point(146, 24);
        _dewarpAutoBtn.Click += (_, _) =>
        {
            SwitchActiveTab(ActiveFilterTab.Dewarping);
            RunAutoDewarping(DewarpingMode.Auto);
        };

        _dewarpManualBtn = CreateToggleOptionButton("Manual (手動網格)", 128, 28);
        _dewarpManualBtn.Location = new Point(12, 57);
        _dewarpManualBtn.Click += (_, _) =>
        {
            SwitchActiveTab(ActiveFilterTab.Dewarping);
            RunAutoDewarping(DewarpingMode.Manual);
        };

        _dewarpMarginalBtn = CreateToggleOptionButton("Marginal (頁邊追蹤)", 128, 28);
        _dewarpMarginalBtn.Location = new Point(146, 57);
        _dewarpMarginalBtn.Click += (_, _) =>
        {
            SwitchActiveTab(ActiveFilterTab.Dewarping);
            RunAutoDewarping(DewarpingMode.Marginal);
        };

        Label depthLbl = new()
        {
            Text = "深度感知 (Depth Perception)：",
            Location = new Point(12, 98),
            Size = new Size(182, 24),
            TextAlign = ContentAlignment.MiddleLeft
        };

        _depthSpinBox = new NumericUpDown
        {
            Location = new Point(198, 97),
            Size = new Size(76, 25),
            DecimalPlaces = 1,
            Increment = 0.1m,
            Minimum = 0.1m,
            Maximum = 3.0m,
            Value = 2.0m,
            TextAlign = HorizontalAlignment.Right,
            BackColor = Color.FromArgb(26, 28, 32),
            ForeColor = Color.White
        };
        _depthSpinBox.ValueChanged += (_, _) =>
        {
            if (_suppressUiEvents) return;
            double val = (double)_depthSpinBox.Value;
            _suppressUiEvents = true;
            _depthSlider.Value = System.Math.Clamp((int)System.Math.Round(val * 10.0), 1, 30);
            _suppressUiEvents = false;
            _canvas.DepthPerception = val;
            ScheduleTokenSync();
        };

        _depthSlider = new TrackBar
        {
            Location = new Point(8, 126),
            Size = new Size(270, 30),
            Minimum = 1,
            Maximum = 30,
            Value = 20,
            TickFrequency = 5,
            SmallChange = 1,
            LargeChange = 5,
            AutoSize = false
        };
        _depthSlider.Scroll += (_, _) =>
        {
            if (_suppressUiEvents) return;
            double val = _depthSlider.Value / 10.0;
            _suppressUiEvents = true;
            _depthSpinBox.Value = ClampDecimal(val, 0.1m, 3.0m);
            _suppressUiEvents = false;
            _canvas.DepthPerception = val;
            ScheduleTokenSync();
        };

        _resetCurvesBtn = CreateToggleOptionButton("重設上下 5 點基準曲線 (Reset Splines)", 262, 28);
        _resetCurvesBtn.Location = new Point(12, 160);
        _resetCurvesBtn.Click += (_, _) =>
        {
            if (_sourceImage == null) return;
            SwitchActiveTab(ActiveFilterTab.Dewarping);
            _canvas.DewarpingMode = DewarpingMode.Manual;
            _canvas.SetDistortionModel(DistortionModel.CreateDefault(_sourceImage.Width, _sourceImage.Height));
            RefreshToggleButtonStyles();
            ScheduleTokenSync();
        };

        Label hintLbl = new()
        {
            Text = "提示：點擊藍線新增紅點 · 按 D 或右鍵刪點 · Ctrl/Shift 拖端點鎖軸",
            Location = new Point(12, 194),
            Size = new Size(266, 34),
            ForeColor = Color.FromArgb(165, 175, 192),
            Font = new Font("Segoe UI", 8F)
        };

        box.Controls.AddRange(new Control[]
        {
            _dewarpOffBtn, _dewarpAutoBtn, _dewarpManualBtn, _dewarpMarginalBtn,
            depthLbl, _depthSpinBox, _depthSlider,
            _resetCurvesBtn, hintLbl
        });
        return box;
    }

    private GroupBox BuildOutputGroupBox()
    {
        GroupBox box = CreateStyledGroupBox("3. 邊緣填色與即時同步 (Output)", 142);

        Label bgLbl = new()
        {
            Text = "空白邊角填色：",
            Location = new Point(12, 27),
            Size = new Size(100, 24),
            TextAlign = ContentAlignment.MiddleLeft
        };

        _bgFillCombo = new ComboBox
        {
            Location = new Point(114, 26),
            Size = new Size(160, 26),
            DropDownStyle = ComboBoxStyle.DropDownList,
            BackColor = Color.FromArgb(26, 28, 32),
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat
        };
        _bgFillCombo.Items.AddRange(new object[]
        {
            "自動偵測紙張底色",
            "純白 (White)",
            "Paint.NET 副色",
            "透明 (Transparent)"
        });
        _bgFillCombo.SelectedIndex = 0;
        _bgFillCombo.SelectedIndexChanged += (_, _) =>
        {
            if (_suppressUiEvents) return;
            _deskewedCache = null;
            ScheduleTokenSync();
        };

        _clearOutsideCheck = new CheckBox
        {
            Text = "清除曲面網格外殘留邊緣",
            Location = new Point(14, 62),
            Size = new Size(260, 24),
            ForeColor = Color.FromArgb(220, 225, 235)
        };
        _clearOutsideCheck.CheckedChanged += (_, _) =>
        {
            if (_suppressUiEvents) return;
            ScheduleTokenSync();
        };

        _livePdnSyncCheck = new CheckBox
        {
            Text = "即時同步預覽至 Paint.NET 主畫布",
            Location = new Point(14, 92),
            Size = new Size(260, 24),
            Checked = true,
            ForeColor = Color.FromArgb(220, 225, 235)
        };
        _livePdnSyncCheck.CheckedChanged += (_, _) =>
        {
            if (!_suppressUiEvents && _livePdnSyncCheck.Checked)
            {
                UpdateTokenFromDialog();
            }
        };

        box.Controls.AddRange(new Control[] { bgLbl, _bgFillCombo, _clearOutsideCheck, _livePdnSyncCheck });
        return box;
    }

    private void SwitchActiveTab(ActiveFilterTab tab)
    {
        if (tab == ActiveFilterTab.Dewarping)
        {
            RebuildDeskewedImageIfNeeded();
        }
        _canvas.ActiveTab = tab;
        if (_previewResultToggle is { Checked: true })
        {
            _previewResultToggle.Checked = false;
        }
        RefreshToggleButtonStyles();
    }

    private void ApplyAngleStep(double delta)
    {
        SwitchActiveTab(ActiveFilterTab.Deskew);
        SetAngleInternal(_canvas.DeskewAngleDeg + delta, switchToManual: true);
        UpdateSkewConfidenceText();
        _deskewedCache = null;
        ScheduleTokenSync();
    }

    private void RefreshToggleButtonStyles()
    {
        StyleActiveButton(_tabDeskewBtn, !_canvas.ShowFinalPreview && _canvas.ActiveTab == ActiveFilterTab.Deskew);
        StyleActiveButton(_tabDewarpBtn, !_canvas.ShowFinalPreview && _canvas.ActiveTab == ActiveFilterTab.Dewarping);

        if (_previewResultToggle != null)
        {
            _previewResultToggle.BackColor = _previewResultToggle.Checked
                ? Color.FromArgb(16, 130, 85)
                : Color.FromArgb(45, 48, 55);
        }

        StyleActiveButton(_deskewAutoBtn, _deskewMode == DeskewMode.Auto);
        StyleActiveButton(_deskewManualBtn, _deskewMode == DeskewMode.Manual);

        StyleActiveButton(_dewarpOffBtn, _canvas.DewarpingMode == DewarpingMode.Off);
        StyleActiveButton(_dewarpAutoBtn, _canvas.DewarpingMode == DewarpingMode.Auto);
        StyleActiveButton(_dewarpManualBtn, _canvas.DewarpingMode == DewarpingMode.Manual);
        StyleActiveButton(_dewarpMarginalBtn, _canvas.DewarpingMode == DewarpingMode.Marginal);
    }

    private static void StyleActiveButton(Button? btn, bool active)
    {
        if (btn == null) return;
        btn.BackColor = active ? Color.FromArgb(0, 108, 212) : Color.FromArgb(50, 54, 62);
        btn.ForeColor = active ? Color.White : Color.FromArgb(220, 225, 235);
        btn.FlatAppearance.BorderColor = active ? Color.FromArgb(60, 165, 255) : Color.FromArgb(78, 84, 96);
    }

    private static GroupBox CreateStyledGroupBox(string title, int height)
    {
        return new GroupBox
        {
            Text = title,
            Size = new Size(286, height),
            Margin = new Padding(0, 0, 0, 10),
            ForeColor = Color.FromArgb(235, 240, 250),
            BackColor = Color.FromArgb(42, 45, 52)
        };
    }

    private static Button CreateToolbarButton(string text, int width)
    {
        Button btn = new()
        {
            Text = text,
            Size = new Size(width, 30),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(45, 48, 55),
            ForeColor = Color.FromArgb(230, 235, 245),
            Margin = new Padding(0, 0, 6, 0)
        };
        btn.FlatAppearance.BorderColor = Color.FromArgb(75, 82, 95);
        return btn;
    }

    private static Button CreateToggleOptionButton(string text, int width, int height)
    {
        Button btn = new()
        {
            Text = text,
            Size = new Size(width, height),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(50, 54, 62),
            ForeColor = Color.FromArgb(225, 230, 240)
        };
        btn.FlatAppearance.BorderColor = Color.FromArgb(78, 84, 96);
        return btn;
    }

    private static decimal ClampDecimal(double v, decimal min, decimal max)
    {
        decimal dv = (decimal)System.Math.Round(v, 3);
        return System.Math.Clamp(dv, min, max);
    }
}
