using System;
using System.ComponentModel;
using System.Drawing;
using System.Windows.Forms;
using PaintDotNet.Effects;
using ScanTailor.Core.ImageProc;
using ScanTailor.Core.Levels;

namespace ScanTailorPdnEffect.UI;

/// <summary>
/// Apple Dark Studio Levels &amp; Scanner Preset configuration dialog mirroring Paint.NET's Levels layout:
/// - Scanner presets: 文字 (Text), 圖文 (Mixed), 照片 (Photo), 手動 (Manual)
/// - Prompts before overwriting a modified scanner preset; supports per-category factory restore ("復原預設值")
/// - Vertical Input Histogram, Input Black/White spinboxes + swatches + gradient bar,
///   Output White/Gamma/Black spinboxes + swatches + gradient bar, Output Histogram, R/G/B channel toggles, Auto &amp; Reset.
/// </summary>
[DesignerCategory("Code")]
public sealed class LevelsConfigForm : EffectConfigForm<ScanTailorLevelsSettingsEffect, LevelsConfigToken>
{
    private BgraImage? _sourceImage;
    private HistogramRgb? _inputHistogram;

    private LevelsPresetCollection _store = LevelsPresetCollection.CreateFactoryDefaults();
    private LevelsPresetCategory _activeCategory = LevelsPresetCategory.Text;
    private LevelsSettings _workingSettings = LevelsPresets.GetFactoryDefault(LevelsPresetCategory.Text);

    private bool _suppressUiEvents;
    private bool _storeLoaded;

    // Top preset card controls
    private AppleCardPanel _presetCard = null!;
    private AppleSegmentedControl _presetSeg = null!;
    private AppleButton _restoreFactoryBtn = null!;
    private Label _presetDescLabel = null!;

    // Main Paint.NET-style 4-column Levels card controls
    private AppleCardPanel _levelsCard = null!;
    private LevelsHistogramControl _inputHistCtrl = null!;
    private LevelsHistogramControl _outputHistCtrl = null!;
    private LevelsGradientBarControl _inputBarCtrl = null!;
    private LevelsGradientBarControl _outputBarCtrl = null!;

    private NumericUpDown _inHighSpin = null!;
    private LevelsSwatchBox _inHighSwatch = null!;
    private LevelsSwatchBox _inLowSwatch = null!;
    private NumericUpDown _inLowSpin = null!;

    private NumericUpDown _outHighSpin = null!;
    private LevelsSwatchBox _outHighSwatch = null!;
    private NumericUpDown _gammaSpin = null!;
    private LevelsSwatchBox _midSwatch = null!;
    private LevelsSwatchBox _outLowSwatch = null!;
    private NumericUpDown _outLowSpin = null!;

    private AppleChannelCheckBox _chkRed = null!;
    private AppleChannelCheckBox _chkGreen = null!;
    private AppleChannelCheckBox _chkBlue = null!;

    // Footer buttons
    private AppleButton _autoBtn = null!;
    private AppleButton _resetBtn = null!;
    private AppleButton _saveOnlyBtn = null!;
    private AppleButton _okBtn = null!;
    private AppleButton _cancelBtn = null!;

    private ToolTip _toolTip = null!;
    private Timer _syncTimer = null!;

    protected override bool UseAppThemeColorsDefault => false;

    public LevelsConfigForm()
    {
        UseAppThemeColors = false;
        LoadStoreOnce();
        InitializeLayout();
    }

    private void LoadStoreOnce()
    {
        if (_storeLoaded)
        {
            return;
        }
        _store = LevelsPresetStore.LoadOrDefault();
        _activeCategory = _store.ActiveCategory;
        _workingSettings = _store.GetPreset(_activeCategory);
        _storeLoaded = true;
    }

    private bool IsCurrentCategoryDirty => !_workingSettings.ValueEquals(_store.GetPreset(_activeCategory));

    private bool EditRed => _chkRed == null || _chkRed.Checked;
    private bool EditGreen => _chkGreen == null || _chkGreen.Checked;
    private bool EditBlue => _chkBlue == null || _chkBlue.Checked;
    private bool AnyChannelChecked => EditRed || EditGreen || EditBlue;

    protected override EffectConfigToken OnCreateInitialToken()
    {
        LoadStoreOnce();
        return new LevelsConfigToken
        {
            Initialized = true,
            ActiveCategory = _activeCategory,
            Settings = _workingSettings.Sanitize()
        };
    }

    protected override void OnLoaded()
    {
        base.OnLoaded();
        EnsureSourceHistogramLoaded();
        RefreshAllUiFromWorkingSettings();
        PushTokenImmediate();
    }

    protected override void OnUpdateDialogFromToken(LevelsConfigToken token)
    {
        EnsureSourceHistogramLoaded();
        if (!token.Initialized)
        {
            LoadStoreOnce();
        }
        else
        {
            // Keep persisted presets from disk, only sync active working preview if token already initialized
            if (!_storeLoaded)
            {
                LoadStoreOnce();
            }
            else
            {
                _activeCategory = token.ActiveCategory;
                _workingSettings = token.Settings.Sanitize();
            }
        }

        RefreshAllUiFromWorkingSettings();
    }

    protected override void OnUpdateTokenFromDialog(LevelsConfigToken dstToken)
    {
        dstToken.Initialized = true;
        dstToken.ActiveCategory = _activeCategory;
        dstToken.Settings = _workingSettings.Sanitize();
    }

    private void EnsureSourceHistogramLoaded()
    {
        if (_sourceImage != null && _inputHistogram != null)
        {
            return;
        }

        try
        {
            _sourceImage = ScanTailorEffect.ExtractSourceBgraImage(Environment);
            _inputHistogram = HistogramRgb.FromImage(_sourceImage);
            if (_inputHistCtrl != null)
            {
                _inputHistCtrl.Histogram = _inputHistogram;
            }
        }
        catch
        {
            // Safe fallback if environment is not yet ready
        }
    }

    private void InitializeLayout()
    {
        SuspendLayout();

        Text = "ScanTailor 色階預設設定 (Levels & Scanner Presets)";
        ClientSize = new Size(700, 566);
        MinimumSize = new Size(660, 546);
        StartPosition = FormStartPosition.CenterParent;
        BackColor = AppleTheme.WindowBg;
        ForeColor = AppleTheme.TextPrimary;
        Font = new Font("Segoe UI", 9F, FontStyle.Regular);

        _toolTip = new ToolTip
        {
            InitialDelay = 250,
            ReshowDelay = 150,
            AutoPopDelay = 8000
        };

        _syncTimer = new Timer { Interval = 55 };
        _syncTimer.Tick += (_, _) =>
        {
            _syncTimer.Stop();
            UpdateTokenFromDialog();
        };

        // =========================================================
        // 1. Top Card: Scanner Presets (文字 / 圖文 / 照片 / 手動 + 復原預設值)
        // =========================================================
        _presetCard = new AppleCardPanel
        {
            Title = "掃描器色階預設模式",
            BadgeText = "快速執行套用中",
            BadgeColor = AppleTheme.AccentGreen,
            IsActiveStage = true,
            Dock = DockStyle.Fill,
            BackColor = AppleTheme.WindowBg,
            Padding = new Padding(14, 38, 14, 10)
        };

        _presetSeg = new AppleSegmentedControl
        {
            Items = new[] { "文字", "圖文", "照片", "手動" },
            SelectedIndex = (int)_activeCategory,
            ActivePillColor = AppleTheme.AccentBlue,
            Dock = DockStyle.Fill,
            Height = 32
        };

        _restoreFactoryBtn = new AppleButton
        {
            Text = "復原預設值",
            ButtonStyle = AppleButtonStyle.TintedOrange,
            Size = new Size(108, 32),
            Dock = DockStyle.Right,
            Margin = new Padding(10, 0, 0, 0)
        };
        _toolTip.SetToolTip(_restoreFactoryBtn, "只將目前選取的類別（如「文字」）還原為原廠預設色階，不會影響其他類別。");

        TableLayoutPanel presetTopRow = new()
        {
            ColumnCount = 2,
            RowCount = 1,
            Dock = DockStyle.Top,
            Height = 34,
            BackColor = AppleTheme.CardBg,
            Margin = new Padding(0)
        };
        presetTopRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        presetTopRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 118f));
        presetTopRow.Controls.Add(_presetSeg, 0, 0);
        presetTopRow.Controls.Add(_restoreFactoryBtn, 1, 0);

        _presetDescLabel = new Label
        {
            Dock = DockStyle.Fill,
            ForeColor = AppleTheme.TextSecondary,
            BackColor = AppleTheme.CardBg,
            Font = new Font("Segoe UI", 8.5F, FontStyle.Regular),
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(2, 4, 2, 0),
            Text = LevelsPresets.GetDescription(_activeCategory)
        };

        Panel presetInner = new()
        {
            Dock = DockStyle.Fill,
            BackColor = AppleTheme.CardBg
        };
        presetInner.Controls.Add(_presetDescLabel);
        presetInner.Controls.Add(presetTopRow);
        _presetCard.Controls.Add(presetInner);

        // =========================================================
        // 2. Middle Card: Paint.NET 4-Column Levels Layout
        //    [輸入圖表]  |  [輸入: 255/Swatch .. Swatch/0 + Bar]  |  [輸出: Bar + 255/Swatch .. 1.00/Swatch .. Swatch/0]  |  [輸出圖表]
        // =========================================================
        _levelsCard = new AppleCardPanel
        {
            Title = "色階調整 (比照 Paint.NET 色階配置)",
            BadgeText = "R / G / B",
            BadgeColor = AppleTheme.AccentBlue,
            IsActiveStage = false,
            Dock = DockStyle.Fill,
            BackColor = AppleTheme.WindowBg,
            Padding = new Padding(14, 36, 14, 10)
        };

        _inputHistCtrl = new LevelsHistogramControl { GrowLeft = true, Dock = DockStyle.Fill, Margin = new Padding(0, 2, 6, 2) };
        _outputHistCtrl = new LevelsHistogramControl { GrowLeft = false, Dock = DockStyle.Fill, Margin = new Padding(6, 2, 0, 2) };
        _toolTip.SetToolTip(_inputHistCtrl, "輸入圖表：顯示原始圖片中 R / G / B 各通道的亮度分布（上方 255 為白，下方 0 為黑）。");
        _toolTip.SetToolTip(_outputHistCtrl, "輸出圖表：顯示套用色階調整後的亮度分布預覽。");

        _inputBarCtrl = new LevelsGradientBarControl { IsOutput = false, Dock = DockStyle.Fill, Margin = new Padding(2, 2, 4, 2) };
        _outputBarCtrl = new LevelsGradientBarControl { IsOutput = true, Dock = DockStyle.Fill, Margin = new Padding(4, 2, 2, 2) };
        _toolTip.SetToolTip(_inputBarCtrl, "拖曳上方三角調整輸入白點、下方三角調整輸入黑點。");
        _toolTip.SetToolTip(_outputBarCtrl, "拖曳上／中／下三角分別調整輸出白點、中間調 (Gamma) 與輸出黑點。");

        _inHighSpin = CreateDarkSpinBox(0m, 255m, 1m, 0, 255m);
        _inHighSwatch = new LevelsSwatchBox { SwatchColor = Color.White, Dock = DockStyle.Top, Height = 22, Cursor = Cursors.Hand };
        _inLowSwatch = new LevelsSwatchBox { SwatchColor = Color.Black, Dock = DockStyle.Bottom, Height = 22, Cursor = Cursors.Hand };
        _inLowSpin = CreateDarkSpinBox(0m, 255m, 1m, 0, 0m);

        _outHighSpin = CreateDarkSpinBox(0m, 255m, 1m, 0, 255m);
        _outHighSwatch = new LevelsSwatchBox { SwatchColor = Color.White, Dock = DockStyle.Top, Height = 22, Cursor = Cursors.Hand };
        _gammaSpin = CreateDarkSpinBox(0.10m, 10.00m, 0.05m, 2, 1.00m);
        _midSwatch = new LevelsSwatchBox { SwatchColor = Color.FromArgb(128, 128, 128), Height = 22, Width = 70 };
        _outLowSwatch = new LevelsSwatchBox { SwatchColor = Color.Black, Dock = DockStyle.Bottom, Height = 22, Cursor = Cursors.Hand };
        _outLowSpin = CreateDarkSpinBox(0m, 255m, 1m, 0, 0m);

        _toolTip.SetToolTip(_inHighSpin, "輸入白點 (1 ~ 255)：大於等於此亮度的像素（如紙張底色）將變為輸出白點。");
        _toolTip.SetToolTip(_inLowSpin, "輸入黑點 (0 ~ 254)：小於等於此亮度的像素（如文字墨跡）將變為輸出黑點。");
        _toolTip.SetToolTip(_outHighSpin, "輸出白點 (0 ~ 255)");
        _toolTip.SetToolTip(_gammaSpin, "中間調 Gamma (0.10 ~ 10.00)：小於 1.00 提亮中間調，大於 1.00 加深中間調與字跡。");
        _toolTip.SetToolTip(_outLowSpin, "輸出黑點 (0 ~ 255)");
        _toolTip.SetToolTip(_inHighSwatch, "連點兩下可自訂各通道輸入白點顏色");
        _toolTip.SetToolTip(_inLowSwatch, "連點兩下可自訂各通道輸入黑點顏色");
        _toolTip.SetToolTip(_outHighSwatch, "連點兩下可自訂各通道輸出白點顏色");
        _toolTip.SetToolTip(_outLowSwatch, "連點兩下可自訂各通道輸出黑點顏色");

        Panel inputFieldsCol = BuildInputFieldsColumn();
        Panel outputFieldsCol = BuildOutputFieldsColumn();

        // 6-column inner grid: [InputHist %] [InputFields 76] [InputBar 44] [OutputBar 44] [OutputFields 76] [OutputHist %]
        TableLayoutPanel columnsGrid = new()
        {
            ColumnCount = 6,
            RowCount = 2,
            Dock = DockStyle.Fill,
            BackColor = AppleTheme.CardBg,
            Margin = new Padding(0)
        };
        columnsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        columnsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 78f));
        columnsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 44f));
        columnsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 44f));
        columnsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 78f));
        columnsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));

        columnsGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 22f));
        columnsGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        Label lblInHist = CreateSectionHeader("輸入圖表", ContentAlignment.MiddleLeft);
        Label lblInput = CreateSectionHeader("輸入", ContentAlignment.MiddleCenter);
        Label lblOutput = CreateSectionHeader("輸出", ContentAlignment.MiddleCenter);
        Label lblOutHist = CreateSectionHeader("輸出圖表", ContentAlignment.MiddleRight);

        columnsGrid.Controls.Add(lblInHist, 0, 0);
        columnsGrid.Controls.Add(lblInput, 1, 0);
        columnsGrid.SetColumnSpan(lblInput, 2);
        columnsGrid.Controls.Add(lblOutput, 3, 0);
        columnsGrid.SetColumnSpan(lblOutput, 2);
        columnsGrid.Controls.Add(lblOutHist, 5, 0);

        columnsGrid.Controls.Add(_inputHistCtrl, 0, 1);
        columnsGrid.Controls.Add(inputFieldsCol, 1, 1);
        columnsGrid.Controls.Add(_inputBarCtrl, 2, 1);
        columnsGrid.Controls.Add(_outputBarCtrl, 3, 1);
        columnsGrid.Controls.Add(outputFieldsCol, 4, 1);
        columnsGrid.Controls.Add(_outputHistCtrl, 5, 1);

        // Channel checkboxes row ([✓] 紅  [✓] 綠  [✓] 藍)
        _chkRed = new AppleChannelCheckBox
        {
            Text = "紅 (R)",
            Checked = true,
            ChannelAccent = Color.FromArgb(255, 69, 58),
            Size = new Size(84, 28),
            Margin = new Padding(6, 0, 6, 0)
        };
        _chkGreen = new AppleChannelCheckBox
        {
            Text = "綠 (G)",
            Checked = true,
            ChannelAccent = Color.FromArgb(48, 209, 88),
            Size = new Size(84, 28),
            Margin = new Padding(6, 0, 6, 0)
        };
        _chkBlue = new AppleChannelCheckBox
        {
            Text = "藍 (B)",
            Checked = true,
            ChannelAccent = Color.FromArgb(10, 132, 255),
            Size = new Size(84, 28),
            Margin = new Padding(6, 0, 6, 0)
        };

        TableLayoutPanel channelBar = new()
        {
            ColumnCount = 5,
            RowCount = 1,
            Dock = DockStyle.Bottom,
            Height = 36,
            BackColor = AppleTheme.CardBg,
            Padding = new Padding(0, 6, 0, 0)
        };
        channelBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        channelBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96f));
        channelBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96f));
        channelBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96f));
        channelBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        channelBar.Controls.Add(_chkRed, 1, 0);
        channelBar.Controls.Add(_chkGreen, 2, 0);
        channelBar.Controls.Add(_chkBlue, 3, 0);

        Panel levelsInner = new()
        {
            Dock = DockStyle.Fill,
            BackColor = AppleTheme.CardBg
        };
        levelsInner.Controls.Add(columnsGrid);
        levelsInner.Controls.Add(channelBar);
        _levelsCard.Controls.Add(levelsInner);

        // =========================================================
        // 3. Bottom Footer Row: [自動] [重設]  ...  [僅儲存預設] [確定（套用）] [取消]
        // =========================================================
        _autoBtn = new AppleButton
        {
            Text = "自動",
            ButtonStyle = AppleButtonStyle.Secondary,
            Size = new Size(84, 32),
            Margin = new Padding(0, 0, 8, 0)
        };
        _toolTip.SetToolTip(_autoBtn, "依目前圖片的亮度分布自動計算勾選通道的黑白點與中間調。");

        _resetBtn = new AppleButton
        {
            Text = "重設",
            ButtonStyle = AppleButtonStyle.Secondary,
            Size = new Size(84, 32),
            Margin = new Padding(0)
        };
        _toolTip.SetToolTip(_resetBtn, "將勾選通道設為無調整 (0 / 1.00 / 255)。若要還原類別原廠預設請點上方「復原預設值」。");

        _saveOnlyBtn = new AppleButton
        {
            Text = "僅儲存預設",
            ButtonStyle = AppleButtonStyle.TintedBlue,
            Size = new Size(106, 32),
            Margin = new Padding(0, 0, 8, 0)
        };
        _toolTip.SetToolTip(_saveOnlyBtn, "儲存所選預設類別供「ScanTailor 快速糾偏＋色階」使用，但不修改目前畫布圖層。");

        _okBtn = new AppleButton
        {
            Text = "確定",
            ButtonStyle = AppleButtonStyle.Primary,
            Size = new Size(92, 32),
            Margin = new Padding(0, 0, 8, 0)
        };
        _toolTip.SetToolTip(_okBtn, "儲存所選預設類別供「快速糾偏＋色階」使用，並立即將色階套用至目前圖片。");

        _cancelBtn = new AppleButton
        {
            Text = "取消",
            ButtonStyle = AppleButtonStyle.Secondary,
            Size = new Size(80, 32),
            Margin = new Padding(0)
        };

        FlowLayoutPanel leftFooterFlow = new()
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Dock = DockStyle.Fill,
            BackColor = AppleTheme.WindowBg,
            Margin = new Padding(0),
            Padding = new Padding(0, 4, 0, 0)
        };
        leftFooterFlow.Controls.Add(_autoBtn);
        leftFooterFlow.Controls.Add(_resetBtn);

        FlowLayoutPanel rightFooterFlow = new()
        {
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            Dock = DockStyle.Fill,
            BackColor = AppleTheme.WindowBg,
            Margin = new Padding(0),
            Padding = new Padding(0, 4, 0, 0)
        };
        rightFooterFlow.Controls.Add(_cancelBtn);
        rightFooterFlow.Controls.Add(_okBtn);
        rightFooterFlow.Controls.Add(_saveOnlyBtn);

        TableLayoutPanel footerGrid = new()
        {
            ColumnCount = 2,
            RowCount = 1,
            Dock = DockStyle.Fill,
            BackColor = AppleTheme.WindowBg,
            Margin = new Padding(0)
        };
        footerGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42f));
        footerGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58f));
        footerGrid.Controls.Add(leftFooterFlow, 0, 0);
        footerGrid.Controls.Add(rightFooterFlow, 1, 0);

        // =========================================================
        // 4. Root Layout
        // =========================================================
        TableLayoutPanel root = new()
        {
            ColumnCount = 1,
            RowCount = 3,
            Dock = DockStyle.Fill,
            BackColor = AppleTheme.WindowBg,
            Padding = new Padding(14, 12, 14, 12)
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 114f));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 44f));

        _presetCard.Margin = new Padding(0, 0, 0, 10);
        _levelsCard.Margin = new Padding(0, 0, 0, 8);

        root.Controls.Add(_presetCard, 0, 0);
        root.Controls.Add(_levelsCard, 0, 1);
        root.Controls.Add(footerGrid, 0, 2);

        Controls.Add(root);

        WireEvents();

        ResumeLayout(performLayout: true);
    }

    private static NumericUpDown CreateDarkSpinBox(decimal min, decimal max, decimal inc, int decimals, decimal val)
    {
        return new NumericUpDown
        {
            Minimum = min,
            Maximum = max,
            Increment = inc,
            DecimalPlaces = decimals,
            Value = val,
            BackColor = AppleTheme.InputBg,
            ForeColor = AppleTheme.TextPrimary,
            BorderStyle = BorderStyle.FixedSingle,
            TextAlign = HorizontalAlignment.Right,
            Font = new Font("Segoe UI", 9.25F, FontStyle.Regular),
            Width = 70
        };
    }

    private static Label CreateSectionHeader(string text, ContentAlignment align)
    {
        return new Label
        {
            Text = text,
            Dock = DockStyle.Fill,
            ForeColor = AppleTheme.TextSecondary,
            BackColor = AppleTheme.CardBg,
            Font = new Font("Segoe UI", 8.25F, FontStyle.Bold),
            TextAlign = align,
            Margin = new Padding(2, 0, 2, 0)
        };
    }

    private Panel BuildInputFieldsColumn()
    {
        TableLayoutPanel col = new()
        {
            ColumnCount = 1,
            RowCount = 3,
            Dock = DockStyle.Fill,
            BackColor = AppleTheme.CardBg,
            Padding = new Padding(2, LevelsHistogramControl.VerticalPad - 2, 2, LevelsHistogramControl.VerticalPad - 2),
            Margin = new Padding(0)
        };
        col.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        col.RowStyles.Add(new RowStyle(SizeType.Absolute, 54f));
        col.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        col.RowStyles.Add(new RowStyle(SizeType.Absolute, 54f));

        Panel topGroup = new() { Dock = DockStyle.Fill, BackColor = AppleTheme.CardBg };
        _inHighSpin.Dock = DockStyle.Top;
        _inHighSwatch.Dock = DockStyle.Bottom;
        topGroup.Controls.Add(_inHighSpin);
        topGroup.Controls.Add(_inHighSwatch);

        Panel bottomGroup = new() { Dock = DockStyle.Fill, BackColor = AppleTheme.CardBg };
        _inLowSwatch.Dock = DockStyle.Top;
        _inLowSpin.Dock = DockStyle.Bottom;
        bottomGroup.Controls.Add(_inLowSwatch);
        bottomGroup.Controls.Add(_inLowSpin);

        col.Controls.Add(topGroup, 0, 0);
        col.Controls.Add(bottomGroup, 0, 2);
        return col;
    }

    private Panel BuildOutputFieldsColumn()
    {
        TableLayoutPanel col = new()
        {
            ColumnCount = 1,
            RowCount = 5,
            Dock = DockStyle.Fill,
            BackColor = AppleTheme.CardBg,
            Padding = new Padding(2, LevelsHistogramControl.VerticalPad - 2, 2, LevelsHistogramControl.VerticalPad - 2),
            Margin = new Padding(0)
        };
        col.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        col.RowStyles.Add(new RowStyle(SizeType.Absolute, 54f));
        col.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));
        col.RowStyles.Add(new RowStyle(SizeType.Absolute, 54f));
        col.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));
        col.RowStyles.Add(new RowStyle(SizeType.Absolute, 54f));

        Panel topGroup = new() { Dock = DockStyle.Fill, BackColor = AppleTheme.CardBg };
        _outHighSpin.Dock = DockStyle.Top;
        _outHighSwatch.Dock = DockStyle.Bottom;
        topGroup.Controls.Add(_outHighSpin);
        topGroup.Controls.Add(_outHighSwatch);

        Panel midGroup = new() { Dock = DockStyle.Fill, BackColor = AppleTheme.CardBg };
        _gammaSpin.Dock = DockStyle.Top;
        _midSwatch.Dock = DockStyle.Bottom;
        midGroup.Controls.Add(_gammaSpin);
        midGroup.Controls.Add(_midSwatch);

        Panel bottomGroup = new() { Dock = DockStyle.Fill, BackColor = AppleTheme.CardBg };
        _outLowSwatch.Dock = DockStyle.Top;
        _outLowSpin.Dock = DockStyle.Bottom;
        bottomGroup.Controls.Add(_outLowSwatch);
        bottomGroup.Controls.Add(_outLowSpin);

        col.Controls.Add(topGroup, 0, 0);
        col.Controls.Add(midGroup, 0, 2);
        col.Controls.Add(bottomGroup, 0, 4);
        return col;
    }

    private void WireEvents()
    {
        // Preset segmented control with overwrite prompt when leaving a modified preset
        _presetSeg.SelectedIndexChanged += OnPresetSegmentSelectedIndexChanged;

        // Restore factory defaults ONLY for the active category
        _restoreFactoryBtn.Click += OnRestoreFactoryDefaultClicked;

        // Spinboxes
        _inHighSpin.ValueChanged += (_, _) =>
        {
            if (_suppressUiEvents || !AnyChannelChecked) return;
            ApplyChannelMutation(ch =>
            {
                int hi = System.Math.Clamp((int)_inHighSpin.Value, 1, 255);
                int lo = System.Math.Min(ch.InLow, hi - 1);
                return ch with { InLow = lo, InHigh = hi };
            });
        };

        _inLowSpin.ValueChanged += (_, _) =>
        {
            if (_suppressUiEvents || !AnyChannelChecked) return;
            ApplyChannelMutation(ch =>
            {
                int lo = System.Math.Clamp((int)_inLowSpin.Value, 0, 254);
                int hi = System.Math.Max(ch.InHigh, lo + 1);
                return ch with { InLow = lo, InHigh = hi };
            });
        };

        _outHighSpin.ValueChanged += (_, _) =>
        {
            if (_suppressUiEvents || !AnyChannelChecked) return;
            int outHi = System.Math.Clamp((int)_outHighSpin.Value, 0, 255);
            ApplyChannelMutation(ch => ch with { OutHigh = outHi });
        };

        _gammaSpin.ValueChanged += (_, _) =>
        {
            if (_suppressUiEvents || !AnyChannelChecked) return;
            double g = System.Math.Round(System.Math.Clamp((double)_gammaSpin.Value, ChannelLevels.MinGamma, ChannelLevels.MaxGamma), 2);
            ApplyChannelMutation(ch => ch with { Gamma = g });
        };

        _outLowSpin.ValueChanged += (_, _) =>
        {
            if (_suppressUiEvents || !AnyChannelChecked) return;
            int outLo = System.Math.Clamp((int)_outLowSpin.Value, 0, 255);
            ApplyChannelMutation(ch => ch with { OutLow = outLo });
        };

        // Gradient bar drag handles
        _inputBarCtrl.HighPointDragged += (_, val) =>
        {
            if (!AnyChannelChecked) return;
            ApplyChannelMutation(ch =>
            {
                int hi = System.Math.Clamp(val, 1, 255);
                int lo = System.Math.Min(ch.InLow, hi - 1);
                return ch with { InLow = lo, InHigh = hi };
            });
        };

        _inputBarCtrl.LowPointDragged += (_, val) =>
        {
            if (!AnyChannelChecked) return;
            ApplyChannelMutation(ch =>
            {
                int lo = System.Math.Clamp(val, 0, 254);
                int hi = System.Math.Max(ch.InHigh, lo + 1);
                return ch with { InLow = lo, InHigh = hi };
            });
        };

        _outputBarCtrl.HighPointDragged += (_, val) =>
        {
            if (!AnyChannelChecked) return;
            ApplyChannelMutation(ch => ch with { OutHigh = System.Math.Clamp(val, 0, 255) });
        };

        _outputBarCtrl.LowPointDragged += (_, val) =>
        {
            if (!AnyChannelChecked) return;
            ApplyChannelMutation(ch => ch with { OutLow = System.Math.Clamp(val, 0, 255) });
        };

        _outputBarCtrl.GammaDragged += (_, gamma) =>
        {
            if (!AnyChannelChecked) return;
            ApplyChannelMutation(ch => ch with { Gamma = gamma });
        };

        // Swatch double-clicks (matching Paint.NET's double-click color picker)
        _inHighSwatch.DoubleClick += (_, _) => PickColorForPoint(
            _inHighSwatch.SwatchColor,
            c =>
            {
                _workingSettings = new LevelsSettings(
                    _workingSettings.Red with { InHigh = System.Math.Max(_workingSettings.Red.InLow + 1, (int)c.R) },
                    _workingSettings.Green with { InHigh = System.Math.Max(_workingSettings.Green.InLow + 1, (int)c.G) },
                    _workingSettings.Blue with { InHigh = System.Math.Max(_workingSettings.Blue.InLow + 1, (int)c.B) }).Sanitize();
            });

        _inLowSwatch.DoubleClick += (_, _) => PickColorForPoint(
            _inLowSwatch.SwatchColor,
            c =>
            {
                _workingSettings = new LevelsSettings(
                    _workingSettings.Red with { InLow = System.Math.Min(_workingSettings.Red.InHigh - 1, (int)c.R) },
                    _workingSettings.Green with { InLow = System.Math.Min(_workingSettings.Green.InHigh - 1, (int)c.G) },
                    _workingSettings.Blue with { InLow = System.Math.Min(_workingSettings.Blue.InHigh - 1, (int)c.B) }).Sanitize();
            });

        _outHighSwatch.DoubleClick += (_, _) => PickColorForPoint(
            _outHighSwatch.SwatchColor,
            c =>
            {
                _workingSettings = new LevelsSettings(
                    _workingSettings.Red with { OutHigh = c.R },
                    _workingSettings.Green with { OutHigh = c.G },
                    _workingSettings.Blue with { OutHigh = c.B }).Sanitize();
            });

        _outLowSwatch.DoubleClick += (_, _) => PickColorForPoint(
            _outLowSwatch.SwatchColor,
            c =>
            {
                _workingSettings = new LevelsSettings(
                    _workingSettings.Red with { OutLow = c.R },
                    _workingSettings.Green with { OutLow = c.G },
                    _workingSettings.Blue with { OutLow = c.B }).Sanitize();
            });

        // Channel toggles
        EventHandler onChannelToggle = (_, _) =>
        {
            if (_suppressUiEvents) return;
            RefreshAllUiFromWorkingSettings();
        };
        _chkRed.CheckedChanged += onChannelToggle;
        _chkGreen.CheckedChanged += onChannelToggle;
        _chkBlue.CheckedChanged += onChannelToggle;

        // Auto & Reset
        _autoBtn.Click += (_, _) =>
        {
            if (!AnyChannelChecked) return;
            EnsureSourceHistogramLoaded();
            if (_inputHistogram == null) return;

            _workingSettings = LevelsAdjust.ComputeAutoLevels(
                _inputHistogram,
                _workingSettings,
                EditRed,
                EditGreen,
                EditBlue);
            RefreshAllUiFromWorkingSettings();
            ScheduleTokenSync();
        };

        _resetBtn.Click += (_, _) =>
        {
            if (!AnyChannelChecked) return;
            ApplyChannelMutation(_ => ChannelLevels.Identity);
        };

        // Footer commit / save-only / cancel
        _saveOnlyBtn.Click += OnSavePresetOnlyClicked;
        _okBtn.Click += OnOkClicked;
        _cancelBtn.Click += (_, _) =>
        {
            DialogResult = DialogResult.Cancel;
            Close();
        };
    }

    private void PickColorForPoint(Color initial, Action<Color> applyColor)
    {
        using ColorDialog dlg = new()
        {
            Color = initial,
            FullOpen = true
        };
        if (dlg.ShowDialog(this) == DialogResult.OK)
        {
            applyColor(dlg.Color);
            RefreshAllUiFromWorkingSettings();
            ScheduleTokenSync();
        }
    }

    private void ApplyChannelMutation(Func<ChannelLevels, ChannelLevels> mutator)
    {
        ChannelLevels r = EditRed ? mutator(_workingSettings.Red).Sanitize() : _workingSettings.Red;
        ChannelLevels g = EditGreen ? mutator(_workingSettings.Green).Sanitize() : _workingSettings.Green;
        ChannelLevels b = EditBlue ? mutator(_workingSettings.Blue).Sanitize() : _workingSettings.Blue;
        _workingSettings = new LevelsSettings(r, g, b).Sanitize();

        RefreshAllUiFromWorkingSettings();
        ScheduleTokenSync();
    }

    private void OnPresetSegmentSelectedIndexChanged(object? sender, EventArgs e)
    {
        if (_suppressUiEvents)
        {
            return;
        }

        int idx = System.Math.Clamp(_presetSeg.SelectedIndex, 0, 3);
        LevelsPresetCategory requestedCategory = (LevelsPresetCategory)idx;
        if (requestedCategory == _activeCategory)
        {
            return;
        }

        if (IsCurrentCategoryDirty)
        {
            if (LevelsPresets.IsNamedScannerPreset(_activeCategory))
            {
                string prevName = LevelsPresets.GetDisplayName(_activeCategory);
                DialogResult ans = MessageBox.Show(
                    this,
                    $"您已修改「{prevName}」預設值的色階參數。\n是否要儲存並覆蓋「{prevName}」預設值？",
                    "儲存覆蓋預設值",
                    MessageBoxButtons.YesNoCancel,
                    MessageBoxIcon.Question);

                if (ans == DialogResult.Cancel)
                {
                    _suppressUiEvents = true;
                    try
                    {
                        _presetSeg.SelectedIndex = (int)_activeCategory;
                    }
                    finally
                    {
                        _suppressUiEvents = false;
                    }
                    return;
                }

                if (ans == DialogResult.Yes)
                {
                    _store.SetPreset(_activeCategory, _workingSettings);
                    LevelsPresetStore.Save(_store);
                }
            }
            else
            {
                // Keep manual edits in Manual slot automatically when switching tabs
                _store.SetPreset(LevelsPresetCategory.Manual, _workingSettings);
            }
        }

        _activeCategory = requestedCategory;
        _workingSettings = _store.GetPreset(_activeCategory);
        RefreshAllUiFromWorkingSettings();
        ScheduleTokenSync();
    }

    private void OnRestoreFactoryDefaultClicked(object? sender, EventArgs e)
    {
        string catName = LevelsPresets.GetDisplayName(_activeCategory);
        _store.RestoreCategoryToFactoryDefault(_activeCategory);
        _store.ActiveCategory = _activeCategory;
        LevelsPresetStore.Save(_store);

        _workingSettings = _store.GetPreset(_activeCategory);
        RefreshAllUiFromWorkingSettings();
        _presetDescLabel.Text = $"✓ 已將「{catName}」復原為原廠預設值（其他類別不受影響） — {FormatSummary(_workingSettings)}";
        ScheduleTokenSync();
    }

    private bool TryConfirmAndPersistPresetsBeforeClose(bool isSaveOnly)
    {
        if (IsCurrentCategoryDirty && LevelsPresets.IsNamedScannerPreset(_activeCategory))
        {
            string catName = LevelsPresets.GetDisplayName(_activeCategory);
            DialogResult ans = MessageBox.Show(
                this,
                $"您已修改「{catName}」預設值的色階參數。\n是否要儲存並覆蓋「{catName}」預設值？",
                "儲存覆蓋預設值",
                MessageBoxButtons.YesNoCancel,
                MessageBoxIcon.Question);

            if (ans == DialogResult.Cancel)
            {
                return false;
            }

            if (ans == DialogResult.Yes)
            {
                _store.SetPreset(_activeCategory, _workingSettings);
            }
            else if (isSaveOnly)
            {
                // User chose "僅儲存預設" without overwriting the named preset -> save custom values under Manual and set active to Manual?
                // Or keep active category pointing to its un-overwritten preset: keep named preset untouched and reload its saved value.
                _workingSettings = _store.GetPreset(_activeCategory);
            }
        }
        else if (_activeCategory == LevelsPresetCategory.Manual)
        {
            _store.SetPreset(LevelsPresetCategory.Manual, _workingSettings);
        }

        _store.ActiveCategory = _activeCategory;
        LevelsPresetStore.Save(_store);
        return true;
    }

    private void OnSavePresetOnlyClicked(object? sender, EventArgs e)
    {
        if (!TryConfirmAndPersistPresetsBeforeClose(isSaveOnly: true))
        {
            return;
        }

        // Cancel Paint.NET effect transaction so current canvas pixels remain untouched, while JSON preset is saved on disk!
        DialogResult = DialogResult.Cancel;
        Close();
    }

    private void OnOkClicked(object? sender, EventArgs e)
    {
        if (!TryConfirmAndPersistPresetsBeforeClose(isSaveOnly: false))
        {
            return;
        }

        PushTokenImmediate();
        DialogResult = DialogResult.OK;
        Close();
    }

    private void RefreshAllUiFromWorkingSettings()
    {
        _suppressUiEvents = true;
        try
        {
            _presetSeg.SelectedIndex = (int)_activeCategory;

            bool dirty = IsCurrentCategoryDirty;
            string catName = LevelsPresets.GetDisplayName(_activeCategory);
            if (dirty && LevelsPresets.IsNamedScannerPreset(_activeCategory))
            {
                _presetCard.BadgeText = $"「{catName}」已修改 *";
                _presetCard.BadgeColor = AppleTheme.AccentOrange;
            }
            else
            {
                _presetCard.BadgeText = $"快速執行套用：{catName}";
                _presetCard.BadgeColor = AppleTheme.AccentGreen;
            }

            _presetDescLabel.Text = $"{LevelsPresets.GetDescription(_activeCategory)}  [{FormatSummary(_workingSettings)}]";

            bool hasCh = AnyChannelChecked;
            _inHighSpin.Enabled = hasCh;
            _inLowSpin.Enabled = hasCh;
            _outHighSpin.Enabled = hasCh;
            _gammaSpin.Enabled = hasCh;
            _outLowSpin.Enabled = hasCh;
            _inputBarCtrl.Enabled = hasCh;
            _outputBarCtrl.Enabled = hasCh;
            _autoBtn.Enabled = hasCh;
            _resetBtn.Enabled = hasCh;

            ChannelLevels rep = GetRepresentativeChannel(_workingSettings);
            _inHighSpin.Value = System.Math.Clamp(rep.InHigh, 0, 255);
            _inLowSpin.Value = System.Math.Clamp(rep.InLow, 0, 255);
            _outHighSpin.Value = System.Math.Clamp(rep.OutHigh, 0, 255);
            _gammaSpin.Value = System.Math.Clamp((decimal)rep.Gamma, 0.10m, 10.00m);
            _outLowSpin.Value = System.Math.Clamp(rep.OutLow, 0, 255);

            // Update 5 color swatches (reflecting true RGB combination across all 3 channels)
            LevelsSettings s = _workingSettings.Sanitize();
            _inHighSwatch.SwatchColor = Color.FromArgb(s.Red.InHigh, s.Green.InHigh, s.Blue.InHigh);
            _inLowSwatch.SwatchColor = Color.FromArgb(s.Red.InLow, s.Green.InLow, s.Blue.InLow);
            _outHighSwatch.SwatchColor = Color.FromArgb(s.Red.OutHigh, s.Green.OutHigh, s.Blue.OutHigh);
            _outLowSwatch.SwatchColor = Color.FromArgb(s.Red.OutLow, s.Green.OutLow, s.Blue.OutLow);
            _midSwatch.SwatchColor = Color.FromArgb(
                s.Red.MapByte(128),
                s.Green.MapByte(128),
                s.Blue.MapByte(128));

            string chBadge = $"{(EditRed ? "R" : "·")}/{(EditGreen ? "G" : "·")}/{(EditBlue ? "B" : "·")}";
            _levelsCard.BadgeText = chBadge;

            _inputBarCtrl.UpdateState(s, EditRed, EditGreen, EditBlue);
            _outputBarCtrl.UpdateState(s, EditRed, EditGreen, EditBlue);

            _inputHistCtrl.SetVisibleChannels(EditRed, EditGreen, EditBlue);
            _outputHistCtrl.SetVisibleChannels(EditRed, EditGreen, EditBlue);
            if (_inputHistogram != null)
            {
                _inputHistCtrl.Histogram = _inputHistogram;
                _outputHistCtrl.Histogram = _inputHistogram.ProjectOutput(s);
            }
        }
        finally
        {
            _suppressUiEvents = false;
        }
    }

    private ChannelLevels GetRepresentativeChannel(LevelsSettings s)
    {
        int count = 0;
        double inLo = 0, inHi = 0, gam = 0, outLo = 0, outHi = 0;

        void Add(ChannelLevels c)
        {
            inLo += c.InLow;
            inHi += c.InHigh;
            gam += c.Gamma;
            outLo += c.OutLow;
            outHi += c.OutHigh;
            count++;
        }

        if (EditRed) Add(s.Red);
        if (EditGreen) Add(s.Green);
        if (EditBlue) Add(s.Blue);
        if (count == 0)
        {
            Add(s.Red);
            Add(s.Green);
            Add(s.Blue);
        }

        return new ChannelLevels(
            (int)System.Math.Round(inLo / count),
            (int)System.Math.Round(inHi / count),
            System.Math.Round(gam / count, 2),
            (int)System.Math.Round(outLo / count),
            (int)System.Math.Round(outHi / count)).Sanitize();
    }

    private static string FormatSummary(LevelsSettings s)
    {
        ChannelLevels c = s.Green; // concise summary
        if (s.Red == s.Green && s.Green == s.Blue)
        {
            return $"輸入 {c.InLow}~{c.InHigh} | γ {c.Gamma:F2} | 輸出 {c.OutLow}~{c.OutHigh}";
        }
        return $"R({s.Red.InLow}~{s.Red.InHigh}, γ{s.Red.Gamma:F2}) G({s.Green.InLow}~{s.Green.InHigh}, γ{s.Green.Gamma:F2}) B({s.Blue.InLow}~{s.Blue.InHigh}, γ{s.Blue.Gamma:F2})";
    }

    private void ScheduleTokenSync()
    {
        _syncTimer.Stop();
        _syncTimer.Start();
    }

    private void PushTokenImmediate()
    {
        _syncTimer.Stop();
        UpdateTokenFromDialog();
    }

    protected override void OnDispose(bool disposing)
    {
        if (disposing)
        {
            _syncTimer?.Stop();
            _syncTimer?.Dispose();
            _toolTip?.Dispose();
        }
        base.OnDispose(disposing);
    }
}
