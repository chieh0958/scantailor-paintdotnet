using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace ScanTailorPdnEffect.UI;

/// <summary>
/// Apple Human Interface Guidelines (macOS Dark Studio / Inspector) color tokens and GDI+ helpers.
/// </summary>
internal static class AppleTheme
{
    public static readonly Color WindowBg = Color.FromArgb(22, 22, 24);         // #161618
    public static readonly Color ToolbarBg = Color.FromArgb(28, 28, 31);        // #1C1C1F
    public static readonly Color StatusBarBg = Color.FromArgb(22, 22, 25);      // #161619
    public static readonly Color CanvasBg = Color.FromArgb(17, 17, 19);         // #111113
    public static readonly Color SidebarBg = Color.FromArgb(28, 28, 30);        // #1C1C1E
    public static readonly Color CardBg = Color.FromArgb(44, 44, 46);           // #2C2C2E
    public static readonly Color CardBorder = Color.FromArgb(62, 62, 66);       // #3E3E42
    public static readonly Color InputBg = Color.FromArgb(28, 28, 30);          // #1C1C1E
    public static readonly Color ControlBg = Color.FromArgb(58, 58, 60);        // #3A3A3C
    public static readonly Color ControlHover = Color.FromArgb(74, 74, 78);     // #4A4A4E
    public static readonly Color ControlPressed = Color.FromArgb(88, 88, 92);   // #58585C
    public static readonly Color Hairline = Color.FromArgb(54, 54, 58);         // #36363A

    public static readonly Color AccentBlue = Color.FromArgb(10, 132, 255);     // #0A84FF
    public static readonly Color AccentBlueHover = Color.FromArgb(64, 156, 255);// #409CFF
    public static readonly Color AccentBluePressed = Color.FromArgb(0, 112, 224);
    public static readonly Color AccentOrange = Color.FromArgb(255, 159, 10);   // #FF9F0A
    public static readonly Color AccentGreen = Color.FromArgb(48, 209, 88);     // #30D158

    public static readonly Color TextPrimary = Color.FromArgb(245, 245, 247);   // #F5F5F7
    public static readonly Color TextSecondary = Color.FromArgb(158, 158, 166); // #9E9EA6
    public static readonly Color TextMuted = Color.FromArgb(115, 115, 122);

    public static GraphicsPath CreateRoundRect(RectangleF rect, float radius)
    {
        GraphicsPath path = new();
        if (rect.Width <= 0f || rect.Height <= 0f)
        {
            return path;
        }

        float d = System.Math.Clamp(radius * 2f, 0f, System.Math.Min(rect.Width, rect.Height));
        if (d <= 0.5f)
        {
            path.AddRectangle(rect);
            return path;
        }

        path.AddArc(rect.X, rect.Y, d, d, 180f, 90f);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270f, 90f);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0f, 90f);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90f, 90f);
        path.CloseFigure();
        return path;
    }

    public static void ConfigureHighQuality(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
    }

    public static Color ResolveOpaqueBackColor(Control ctrl, Color fallback)
    {
        Control? p = ctrl.Parent;
        while (p != null)
        {
            Color bc = p.BackColor;
            if (bc.A == 255)
            {
                return bc;
            }
            p = p.Parent;
        }
        return fallback;
    }
}

public enum AppleButtonStyle
{
    Secondary = 0,
    Primary = 1,
    TintedOrange = 2,
    TintedBlue = 3,
    Subtle = 4
}

/// <summary>
/// Rounded macOS-style inspector card with header title, optional pill badge, and subtle border.
/// </summary>
[DesignerCategory("Code")]
public sealed class AppleCardPanel : Panel
{
    private string _title = string.Empty;
    private string _badgeText = string.Empty;
    private Color _badgeColor = AppleTheme.AccentBlue;
    private bool _isActiveStage;

    public AppleCardPanel()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.UserPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);
        BackColor = AppleTheme.SidebarBg;
        ForeColor = AppleTheme.TextPrimary;
        Padding = new Padding(12, 36, 12, 12);
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Title
    {
        get => _title;
        set
        {
            if (_title != value)
            {
                _title = value;
                Invalidate();
            }
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string BadgeText
    {
        get => _badgeText;
        set
        {
            if (_badgeText != value)
            {
                _badgeText = value;
                Invalidate();
            }
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color BadgeColor
    {
        get => _badgeColor;
        set
        {
            if (_badgeColor != value)
            {
                _badgeColor = value;
                Invalidate();
            }
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool IsActiveStage
    {
        get => _isActiveStage;
        set
        {
            if (_isActiveStage != value)
            {
                _isActiveStage = value;
                Invalidate();
            }
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(AppleTheme.ResolveOpaqueBackColor(this, AppleTheme.SidebarBg));
        if (ClientSize.Width <= 4 || ClientSize.Height <= 4)
        {
            return;
        }

        AppleTheme.ConfigureHighQuality(g);

        RectangleF cardRect = new(0.5f, 0.5f, ClientSize.Width - 1.5f, ClientSize.Height - 1.5f);
        using (GraphicsPath path = AppleTheme.CreateRoundRect(cardRect, 11f))
        {
            using (SolidBrush fill = new(AppleTheme.CardBg))
            {
                g.FillPath(fill, path);
            }

            Color borderCol = _isActiveStage
                ? Color.FromArgb(145, _badgeColor.R, _badgeColor.G, _badgeColor.B)
                : AppleTheme.CardBorder;
            using (Pen borderPen = new(borderCol, _isActiveStage ? 1.3f : 1.0f))
            {
                g.DrawPath(borderPen, path);
            }
        }

        // Card header title
        if (!string.IsNullOrEmpty(_title))
        {
            using Font titleFont = new("Segoe UI", 9.25F, FontStyle.Bold);
            using SolidBrush titleBrush = new(AppleTheme.TextPrimary);
            g.DrawString(_title, titleFont, titleBrush, new PointF(12f, 10f));
        }

        // Optional status pill badge on top right
        if (!string.IsNullOrEmpty(_badgeText))
        {
            using Font badgeFont = new("Segoe UI", 7.75F, FontStyle.Bold);
            SizeF textSize = g.MeasureString(_badgeText, badgeFont);
            float pillW = textSize.Width + 12f;
            float pillH = 18f;
            RectangleF pillRect = new(ClientSize.Width - pillW - 11f, 9f, pillW, pillH);

            using GraphicsPath pillPath = AppleTheme.CreateRoundRect(pillRect, 9f);
            using SolidBrush pillFill = new(Color.FromArgb(42, _badgeColor.R, _badgeColor.G, _badgeColor.B));
            using Pen pillBorder = new(Color.FromArgb(130, _badgeColor.R, _badgeColor.G, _badgeColor.B), 1f);
            g.FillPath(pillFill, pillPath);
            g.DrawPath(pillBorder, pillPath);

            using SolidBrush badgeTextBrush = new(Color.FromArgb(
                255,
                System.Math.Min(255, _badgeColor.R + 45),
                System.Math.Min(255, _badgeColor.G + 45),
                System.Math.Min(255, _badgeColor.B + 45)));
            using StringFormat sf = new()
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center
            };
            g.DrawString(_badgeText, badgeFont, badgeTextBrush, pillRect, sf);
        }
    }
}

/// <summary>
/// macOS pill-style Segmented Control supporting 2 to 5 options.
/// </summary>
[DesignerCategory("Code")]
public sealed class AppleSegmentedControl : Control
{
    private string[] _items = Array.Empty<string>();
    private int _selectedIndex;
    private int _hoveredIndex = -1;
    private Color _activePillColor = AppleTheme.AccentBlue;
    private float _cornerRadius = 8f;

    public event EventHandler? SelectedIndexChanged;

    public AppleSegmentedControl()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.UserPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.Selectable,
            true);
        Size = new Size(260, 30);
        Font = new Font("Segoe UI", 8.75F, FontStyle.Regular);
        Cursor = Cursors.Hand;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string[] Items
    {
        get => _items;
        set
        {
            _items = value ?? Array.Empty<string>();
            if (_selectedIndex >= _items.Length)
            {
                _selectedIndex = System.Math.Max(0, _items.Length - 1);
            }
            Invalidate();
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            int clamped = _items.Length == 0 ? -1 : System.Math.Clamp(value, -1, _items.Length - 1);
            if (_selectedIndex != clamped)
            {
                _selectedIndex = clamped;
                Invalidate();
            }
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color ActivePillColor
    {
        get => _activePillColor;
        set
        {
            if (_activePillColor != value)
            {
                _activePillColor = value;
                Invalidate();
            }
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public float CornerRadius
    {
        get => _cornerRadius;
        set
        {
            _cornerRadius = System.Math.Max(4f, value);
            Invalidate();
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int idx = HitTestSegment(e.Location);
        if (idx != _hoveredIndex)
        {
            _hoveredIndex = idx;
            Invalidate();
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoveredIndex != -1)
        {
            _hoveredIndex = -1;
            Invalidate();
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left)
        {
            return;
        }

        int idx = HitTestSegment(e.Location);
        if (idx >= 0 && idx < _items.Length && idx != _selectedIndex)
        {
            _selectedIndex = idx;
            Invalidate();
            SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
        }
        else if (idx >= 0 && idx == _selectedIndex)
        {
            // Still notify if caller cleared active preview mode and clicked current tab
            SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private int HitTestSegment(Point pt)
    {
        if (_items.Length == 0 || ClientSize.Width <= 4)
        {
            return -1;
        }
        float segW = (ClientSize.Width - 4f) / _items.Length;
        if (segW <= 1f)
        {
            return -1;
        }
        int idx = (int)((pt.X - 2f) / segW);
        return System.Math.Clamp(idx, 0, _items.Length - 1);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(AppleTheme.ResolveOpaqueBackColor(this, AppleTheme.CardBg));
        if (ClientSize.Width <= 6 || ClientSize.Height <= 6 || _items.Length == 0)
        {
            return;
        }

        AppleTheme.ConfigureHighQuality(g);

        RectangleF outer = new(0.5f, 0.5f, ClientSize.Width - 1.5f, ClientSize.Height - 1.5f);
        using (GraphicsPath outerPath = AppleTheme.CreateRoundRect(outer, _cornerRadius))
        using (SolidBrush trackFill = new(AppleTheme.InputBg))
        using (Pen trackBorder = new(Color.FromArgb(70, 70, 76), 1f))
        {
            g.FillPath(trackFill, outerPath);
            g.DrawPath(trackBorder, outerPath);
        }

        float pad = 2.5f;
        float innerW = ClientSize.Width - pad * 2f;
        float innerH = ClientSize.Height - pad * 2f;
        float segW = innerW / _items.Length;

        // Subtle separators between unselected segments
        using (Pen sepPen = new(Color.FromArgb(55, 255, 255, 255), 1f))
        {
            for (int i = 1; i < _items.Length; i++)
            {
                if (i == _selectedIndex || i - 1 == _selectedIndex)
                {
                    continue;
                }
                float sx = pad + i * segW;
                g.DrawLine(sepPen, sx, pad + 5f, sx, pad + innerH - 5f);
            }
        }

        // Hover highlight on unselected segment
        if (_hoveredIndex >= 0 && _hoveredIndex < _items.Length && _hoveredIndex != _selectedIndex)
        {
            RectangleF hovRect = new(pad + _hoveredIndex * segW + 0.5f, pad, segW - 1f, innerH - 0.5f);
            using GraphicsPath hovPath = AppleTheme.CreateRoundRect(hovRect, System.Math.Max(4f, _cornerRadius - 2f));
            using SolidBrush hovBrush = new(Color.FromArgb(36, 255, 255, 255));
            g.FillPath(hovBrush, hovPath);
        }

        // Active pill
        if (_selectedIndex >= 0 && _selectedIndex < _items.Length)
        {
            RectangleF pillRect = new(pad + _selectedIndex * segW + 0.5f, pad, segW - 1f, innerH - 0.5f);
            using GraphicsPath pillPath = AppleTheme.CreateRoundRect(pillRect, System.Math.Max(4f, _cornerRadius - 2f));
            using SolidBrush pillBrush = new(_activePillColor);
            g.FillPath(pillBrush, pillPath);

            using Pen highlightRim = new(Color.FromArgb(55, 255, 255, 255), 1f);
            g.DrawPath(highlightRim, pillPath);
        }

        // Segment labels
        Font baseFont = Font ?? DefaultFont;
        using Font activeFont = new(baseFont, FontStyle.Bold);
        using SolidBrush activeText = new(Color.White);
        using SolidBrush inactiveText = new(AppleTheme.TextSecondary);
        using StringFormat sf = new()
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap,
            Trimming = StringTrimming.EllipsisCharacter
        };

        for (int i = 0; i < _items.Length; i++)
        {
            RectangleF textRect = new(pad + i * segW, pad, segW, innerH);
            bool active = i == _selectedIndex;
            g.DrawString(
                _items[i],
                active ? activeFont : baseFont,
                active ? activeText : inactiveText,
                textRect,
                sf);
        }
    }
}

/// <summary>
/// Rounded macOS push / toggle button with Primary, Secondary, and Tinted (e.g. A4 Orange) variants.
/// </summary>
[DesignerCategory("Code")]
public sealed class AppleButton : Control
{
    private AppleButtonStyle _buttonStyle = AppleButtonStyle.Secondary;
    private bool _isToggle;
    private bool _isChecked;
    private bool _hovered;
    private bool _pressed;
    private float _cornerRadius = 7.5f;

    public event EventHandler? CheckedChanged;

    public AppleButton()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.UserPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.Selectable,
            true);
        Size = new Size(100, 30);
        Font = new Font("Segoe UI", 8.75F, FontStyle.Regular);
        Cursor = Cursors.Hand;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public AppleButtonStyle ButtonStyle
    {
        get => _buttonStyle;
        set
        {
            if (_buttonStyle != value)
            {
                _buttonStyle = value;
                Invalidate();
            }
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool IsToggle
    {
        get => _isToggle;
        set
        {
            _isToggle = value;
            Invalidate();
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (_isChecked != value)
            {
                _isChecked = value;
                Invalidate();
                CheckedChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public float CornerRadius
    {
        get => _cornerRadius;
        set
        {
            _cornerRadius = System.Math.Max(4f, value);
            Invalidate();
        }
    }

    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        Invalidate();
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        Invalidate();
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
        _pressed = false;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left && Enabled)
        {
            _pressed = true;
            Invalidate();
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        bool wasPressed = _pressed;
        _pressed = false;
        Invalidate();

        if (wasPressed && e.Button == MouseButtons.Left && Enabled && ClientRectangle.Contains(e.Location))
        {
            if (_isToggle)
            {
                IsChecked = !_isChecked;
            }
        }
        base.OnMouseUp(e);
    }

    protected override void OnClick(EventArgs e)
    {
        if (Enabled)
        {
            base.OnClick(e);
        }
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

        Color fill;
        Color border;
        Color textCol;
        bool bold = false;

        if (!Enabled)
        {
            fill = Color.FromArgb(38, 38, 41);
            border = Color.FromArgb(52, 52, 56);
            textCol = AppleTheme.TextMuted;
        }
        else if (_isToggle && _isChecked)
        {
            fill = _hovered ? Color.FromArgb(58, 218, 98) : AppleTheme.AccentGreen;
            border = Color.FromArgb(110, 255, 255, 255);
            textCol = Color.FromArgb(15, 28, 18);
            bold = true;
        }
        else
        {
            switch (_buttonStyle)
            {
                case AppleButtonStyle.Primary:
                    fill = _pressed
                        ? AppleTheme.AccentBluePressed
                        : (_hovered ? AppleTheme.AccentBlueHover : AppleTheme.AccentBlue);
                    border = Color.FromArgb(70, 255, 255, 255);
                    textCol = Color.White;
                    bold = true;
                    break;

                case AppleButtonStyle.TintedOrange:
                    fill = _pressed
                        ? Color.FromArgb(85, 255, 159, 10)
                        : (_hovered ? Color.FromArgb(62, 255, 159, 10) : Color.FromArgb(40, 255, 159, 10));
                    border = Color.FromArgb(_hovered ? 220 : 165, 255, 159, 10);
                    textCol = Color.FromArgb(255, 196, 88);
                    bold = true;
                    break;

                case AppleButtonStyle.TintedBlue:
                    fill = _pressed
                        ? Color.FromArgb(85, 10, 132, 255)
                        : (_hovered ? Color.FromArgb(60, 10, 132, 255) : Color.FromArgb(38, 10, 132, 255));
                    border = Color.FromArgb(_hovered ? 210 : 150, 10, 132, 255);
                    textCol = Color.FromArgb(125, 195, 255);
                    bold = true;
                    break;

                case AppleButtonStyle.Subtle:
                    fill = _pressed
                        ? AppleTheme.ControlPressed
                        : (_hovered ? Color.FromArgb(52, 52, 56) : Color.FromArgb(38, 38, 42));
                    border = Color.FromArgb(62, 62, 68);
                    textCol = AppleTheme.TextPrimary;
                    break;

                default:
                    fill = _pressed
                        ? AppleTheme.ControlPressed
                        : (_hovered ? AppleTheme.ControlHover : AppleTheme.ControlBg);
                    border = Color.FromArgb(82, 82, 88);
                    textCol = AppleTheme.TextPrimary;
                    break;
            }
        }

        RectangleF rect = new(0.5f, 0.5f, ClientSize.Width - 1.5f, ClientSize.Height - 1.5f);
        using (GraphicsPath path = AppleTheme.CreateRoundRect(rect, _cornerRadius))
        using (SolidBrush fillBrush = new(fill))
        using (Pen borderPen = new(border, 1f))
        {
            g.FillPath(fillBrush, path);
            g.DrawPath(borderPen, path);
        }

        if (!string.IsNullOrEmpty(Text))
        {
            Font baseFont = Font ?? DefaultFont;
            using Font? ownedBoldFont = (bold && !baseFont.Bold)
                ? new Font(baseFont, FontStyle.Bold)
                : null;
            Font drawFont = ownedBoldFont ?? baseFont;

            using SolidBrush textBrush = new(textCol);
            using StringFormat sf = new()
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center,
                FormatFlags = StringFormatFlags.NoWrap,
                Trimming = StringTrimming.EllipsisCharacter
            };
            g.DrawString(Text, drawFont, textBrush, rect, sf);
        }
    }
}

/// <summary>
/// Slim macOS / iPadOS slider with rounded 4px track, optional bipolar center-zero fill, and white circular knob.
/// </summary>
[DesignerCategory("Code")]
public sealed class AppleSlider : Control
{
    private double _minimum;
    private double _maximum = 100.0;
    private double _value;
    private bool _centerOrigin;
    private bool _dragging;
    private bool _hovered;

    public event EventHandler? ValueChanged;
    public event EventHandler? ValueCommitted;

    public AppleSlider()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.UserPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.Selectable,
            true);
        Size = new Size(260, 26);
        Cursor = Cursors.Hand;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public double Minimum
    {
        get => _minimum;
        set
        {
            _minimum = value;
            if (_maximum <= _minimum) _maximum = _minimum + 1.0;
            _value = System.Math.Clamp(_value, _minimum, _maximum);
            Invalidate();
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public double Maximum
    {
        get => _maximum;
        set
        {
            _maximum = System.Math.Max(_minimum + 1e-6, value);
            _value = System.Math.Clamp(_value, _minimum, _maximum);
            Invalidate();
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public double Value
    {
        get => _value;
        set
        {
            double clamped = System.Math.Clamp(value, _minimum, _maximum);
            if (System.Math.Abs(_value - clamped) > 1e-6)
            {
                _value = clamped;
                Invalidate();
            }
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool CenterOrigin
    {
        get => _centerOrigin;
        set
        {
            if (_centerOrigin != value)
            {
                _centerOrigin = value;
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
            Focus();
            _dragging = true;
            UpdateValueFromMouse(e.X);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragging)
        {
            UpdateValueFromMouse(e.X);
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_dragging)
        {
            _dragging = false;
            Invalidate();
            ValueCommitted?.Invoke(this, EventArgs.Empty);
        }
    }

    private void UpdateValueFromMouse(int mouseX)
    {
        const float pad = 9f;
        float trackW = System.Math.Max(1f, ClientSize.Width - pad * 2f);
        double t = System.Math.Clamp((mouseX - pad) / trackW, 0.0, 1.0);
        double next = _minimum + t * (_maximum - _minimum);
        if (System.Math.Abs(next - _value) > 1e-5)
        {
            _value = next;
            Invalidate();
            ValueChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(AppleTheme.ResolveOpaqueBackColor(this, AppleTheme.CardBg));
        if (ClientSize.Width <= 18 || ClientSize.Height <= 8)
        {
            return;
        }

        AppleTheme.ConfigureHighQuality(g);

        const float pad = 9f;
        float trackW = ClientSize.Width - pad * 2f;
        float trackH = 4.5f;
        float cy = ClientSize.Height * 0.5f;
        RectangleF trackRect = new(pad, cy - trackH * 0.5f, trackW, trackH);

        using (GraphicsPath trackPath = AppleTheme.CreateRoundRect(trackRect, 2.25f))
        using (SolidBrush trackBrush = new(AppleTheme.InputBg))
        {
            g.FillPath(trackBrush, trackPath);
        }

        double span = System.Math.Max(1e-6, _maximum - _minimum);
        float tVal = (float)System.Math.Clamp((_value - _minimum) / span, 0.0, 1.0);
        float thumbX = pad + tVal * trackW;

        // Filled progress bar
        float fillStart = _centerOrigin
            ? pad + (float)System.Math.Clamp((0.0 - _minimum) / span, 0.0, 1.0) * trackW
            : pad;
        float fillLeft = System.Math.Min(fillStart, thumbX);
        float fillWidth = System.Math.Abs(thumbX - fillStart);
        if (fillWidth >= 1.5f)
        {
            RectangleF fillRect = new(fillLeft, cy - trackH * 0.5f, fillWidth, trackH);
            using GraphicsPath fillPath = AppleTheme.CreateRoundRect(fillRect, 2.25f);
            using SolidBrush fillBrush = new(AppleTheme.AccentBlue);
            g.FillPath(fillBrush, fillPath);
        }

        if (_centerOrigin)
        {
            using Pen zeroTick = new(Color.FromArgb(120, 255, 255, 255), 1f);
            g.DrawLine(zeroTick, fillStart, cy - 5f, fillStart, cy + 5f);
        }

        // Circular white thumb with soft shadow
        float r = (_dragging || _hovered) ? 8.0f : 7.2f;
        RectangleF knobRect = new(thumbX - r, cy - r, r * 2f, r * 2f);
        using (SolidBrush shadow = new(Color.FromArgb(95, 0, 0, 0)))
        {
            g.FillEllipse(shadow, knobRect.X + 0.5f, knobRect.Y + 1.4f, knobRect.Width, knobRect.Height);
        }
        using (SolidBrush white = new(Color.FromArgb(250, 250, 252)))
        using (Pen rim = new(Color.FromArgb(70, 0, 0, 0), 1f))
        {
            g.FillEllipse(white, knobRect);
            g.DrawEllipse(rim, knobRect);
        }
    }
}

/// <summary>
/// macOS / iOS capsule Toggle Switch with full-row label.
/// </summary>
[DesignerCategory("Code")]
public sealed class AppleToggleSwitch : Control
{
    private bool _checked;
    private bool _hovered;

    public event EventHandler? CheckedChanged;

    public AppleToggleSwitch()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.UserPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.Selectable,
            true);
        Size = new Size(260, 24);
        Font = new Font("Segoe UI", 8.75F, FontStyle.Regular);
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

    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        Invalidate();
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
        if (ClientSize.Width <= 40 || ClientSize.Height <= 10)
        {
            return;
        }

        AppleTheme.ConfigureHighQuality(g);

        const float swW = 36f;
        const float swH = 20f;
        float swX = ClientSize.Width - swW - 2f;
        float swY = (ClientSize.Height - swH) * 0.5f;
        RectangleF pillRect = new(swX, swY, swW, swH);

        Color trackCol = _checked
            ? (_hovered ? Color.FromArgb(65, 222, 102) : AppleTheme.AccentGreen)
            : (_hovered ? AppleTheme.ControlHover : AppleTheme.InputBg);

        using (GraphicsPath path = AppleTheme.CreateRoundRect(pillRect, swH * 0.5f))
        using (SolidBrush brush = new(trackCol))
        {
            g.FillPath(brush, path);
            if (!_checked)
            {
                using Pen border = new(Color.FromArgb(75, 75, 82), 1f);
                g.DrawPath(border, path);
            }
        }

        const float knobD = 16f;
        float knobX = _checked ? (swX + swW - knobD - 2f) : (swX + 2f);
        float knobY = swY + 2f;
        RectangleF knobRect = new(knobX, knobY, knobD, knobD);

        using (SolidBrush shadow = new(Color.FromArgb(75, 0, 0, 0)))
        {
            g.FillEllipse(shadow, knobRect.X, knobRect.Y + 1f, knobD, knobD);
        }
        using (SolidBrush knobBrush = new(Color.White))
        {
            g.FillEllipse(knobBrush, knobRect);
        }

        if (!string.IsNullOrEmpty(Text))
        {
            Font drawFont = Font ?? DefaultFont;
            RectangleF labelRect = new(0f, 0f, swX - 8f, ClientSize.Height);
            using SolidBrush textBrush = new(Enabled ? AppleTheme.TextPrimary : AppleTheme.TextMuted);
            using StringFormat sf = new()
            {
                Alignment = StringAlignment.Near,
                LineAlignment = StringAlignment.Center,
                FormatFlags = StringFormatFlags.NoWrap,
                Trimming = StringTrimming.EllipsisCharacter
            };
            g.DrawString(Text, drawFont, textBrush, labelRect, sf);
        }
    }
}
