using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using PaintDotNet;
using PaintDotNet.Effects;
using PaintDotNet.Imaging;
using PaintDotNet.Rendering;
using ScanTailor.Core.Deskew;
using ScanTailor.Core.ImageProc;
using ScanTailor.Core.Levels;
using ScanTailorPdnEffect.UI;

namespace ScanTailorPdnEffect;

/// <summary>
/// One-click Quick Action under the root Effects ("效果") menu:
/// Automatically estimates &amp; corrects page skew (ScanTailor SkewFinder + RasterDeskewer)
/// and applies the active pre-configured Levels preset (文字 / 圖文 / 照片 / 手動).
/// Can be repeated on subsequent pages via Ctrl+F.
/// </summary>
[PluginSupportInfo(typeof(ScanTailorPluginSupportInfo))]
public sealed class ScanTailorQuickDeskewLevelsEffect : BitmapEffect
{
    private BgraImage? _processedOutput;

    public static string StaticName => "ScanTailor 快速糾偏＋色階";
    public static Bitmap StaticIcon => CreateQuickIcon();

    public ScanTailorQuickDeskewLevelsEffect()
        : base(
            StaticName,
            StaticIcon,
            submenuName: null,
            BitmapEffectOptions.Create() with
            {
                IsConfigurable = false
            })
    {
    }

    protected override void OnInitializeRenderInfo(IBitmapEffectRenderInfo renderInfo)
    {
        renderInfo.OutputPixelFormat = PixelFormats.Bgra32;
        renderInfo.Schedule = BitmapEffectRenderingSchedule.SquareTiles;

        IEffectEnvironment effectEnv = ((IEffect)this).Environment;
        (double dpiX, double dpiY) = ScanTailorEffect.ExtractDpi(effectEnv.Document.Resolution);
        BgraImage source = ScanTailorEffect.ExtractSourceBgraImage(effectEnv);

        // 1. Automatic Deskew using ScanTailor Advanced SkewFinder
        SkewFinder finder = new();
        SkewResult skew = finder.EstimateDeskewAngle(source, dpiX, dpiY);
        double angle = skew.IsConfident ? skew.DeskewAngleDeg : 0.0;

        BgraImage working;
        if (System.Math.Abs(angle) > 1e-4)
        {
            Bgra32 paperBg = source.EstimateBackgroundColor();
            working = RasterDeskewer.Rotate(source, angle, paperBg, true);
        }
        else
        {
            working = source;
        }

        // 2. Apply pre-configured active Levels preset
        LevelsPresetCollection presets = LevelsPresetStore.LoadOrDefault();
        LevelsSettings activeLevels = presets.GetActiveSettings();
        LevelsAdjust.ApplyInPlace(working, activeLevels);

        _processedOutput = working;

        base.OnInitializeRenderInfo(renderInfo);
    }

    protected override void OnRender(IBitmapEffectOutput output)
    {
        BgraImage? rendered = _processedOutput;
        if (rendered == null)
        {
            return;
        }

        using IBitmapLock<ColorBgra32> outLock = output.LockBgra32();
        RegionPtr<ColorBgra32> outRegion = outLock.AsRegionPtr();

        RectInt32 bounds = output.Bounds;
        int imgW = rendered.Width;
        int imgH = rendered.Height;
        uint[] srcData = rendered.Data;

        for (int dy = 0; dy < outRegion.Height; dy++)
        {
            if (IsCancelRequested) return;
            int sy = bounds.Top + dy;
            if ((uint)sy >= (uint)imgH) continue;

            int srcRow = sy * imgW;
            var dstRow = outRegion.Rows[dy];
            for (int dx = 0; dx < outRegion.Width; dx++)
            {
                int sx = bounds.Left + dx;
                if ((uint)sx < (uint)imgW)
                {
                    dstRow[dx] = ColorBgra32.FromUInt32(srcData[srcRow + sx]);
                }
            }
        }
    }

    private static Bitmap CreateQuickIcon()
    {
        Bitmap bmp = new(16, 16);
        using Graphics g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        using (GraphicsPath sq = AppleTheme.CreateRoundRect(new RectangleF(0.5f, 0.5f, 15f, 15f), 3.8f))
        using (SolidBrush bg = new(Color.FromArgb(30, 32, 38)))
        {
            g.FillPath(bg, sq);
        }

        // Subtle straightened grid horizon + Apple yellow/orange lightning bolt
        using (Pen gridPen = new(Color.FromArgb(110, 10, 132, 255), 1.1f))
        {
            g.DrawLine(gridPen, 2.5f, 5.5f, 13.5f, 5.5f);
            g.DrawLine(gridPen, 2.5f, 10.5f, 13.5f, 10.5f);
        }

        PointF[] bolt =
        {
            new(9.2f, 2.0f),
            new(4.4f, 8.6f),
            new(8.0f, 8.6f),
            new(6.8f, 14.0f),
            new(11.6f, 7.4f),
            new(8.0f, 7.4f)
        };
        using (SolidBrush boltFill = new(Color.FromArgb(255, 179, 26)))
        {
            g.FillPolygon(boltFill, bolt);
        }

        return bmp;
    }
}

/// <summary>
/// Configurable Levels &amp; Scanner Preset Settings dialog under the root Effects ("效果") menu.
/// Previews Levels live on the canvas and persists presets for ScanTailorQuickDeskewLevelsEffect.
/// </summary>
[PluginSupportInfo(typeof(ScanTailorPluginSupportInfo))]
public sealed class ScanTailorLevelsSettingsEffect : BitmapEffect<LevelsConfigToken>
{
    private readonly object _lutLock = new();
    private BgraImage? _sourceBgra;
    private byte[] _lutR = BuildIdentityLut();
    private byte[] _lutG = BuildIdentityLut();
    private byte[] _lutB = BuildIdentityLut();

    public static string StaticName => "ScanTailor 色階預設設定";
    public static Bitmap StaticIcon => CreateLevelsIcon();

    public ScanTailorLevelsSettingsEffect()
        : base(
            StaticName,
            StaticIcon,
            submenuName: null,
            BitmapEffectOptions.Create() with
            {
                IsConfigurable = true
            })
    {
    }

    protected override IEffectConfigForm OnCreateConfigForm() => new LevelsConfigForm();

    protected override void OnInitializeRenderInfo(IBitmapEffectRenderInfo renderInfo)
    {
        renderInfo.OutputPixelFormat = PixelFormats.Bgra32;
        renderInfo.Schedule = BitmapEffectRenderingSchedule.SquareTiles;

        IEffectEnvironment effectEnv = ((IEffect)this).Environment;
        _sourceBgra = ScanTailorEffect.ExtractSourceBgraImage(effectEnv);

        base.OnInitializeRenderInfo(renderInfo);
    }

    protected override void OnSetToken(LevelsConfigToken? newToken)
    {
        base.OnSetToken(newToken);
        if (newToken == null)
        {
            return;
        }

        LevelsSettings settings = newToken.Initialized
            ? newToken.Settings
            : LevelsPresetStore.LoadOrDefault().GetActiveSettings();

        LevelsSettings clean = settings.Sanitize();
        byte[] r = clean.Red.BuildLut();
        byte[] g = clean.Green.BuildLut();
        byte[] b = clean.Blue.BuildLut();

        lock (_lutLock)
        {
            _lutR = r;
            _lutG = g;
            _lutB = b;
        }
    }

    protected override void OnRender(IBitmapEffectOutput output)
    {
        BgraImage? src = _sourceBgra;
        if (src == null)
        {
            return;
        }

        byte[] lutR;
        byte[] lutG;
        byte[] lutB;
        lock (_lutLock)
        {
            lutR = _lutR;
            lutG = _lutG;
            lutB = _lutB;
        }

        using IBitmapLock<ColorBgra32> outLock = output.LockBgra32();
        RegionPtr<ColorBgra32> outRegion = outLock.AsRegionPtr();

        RectInt32 bounds = output.Bounds;
        int imgW = src.Width;
        int imgH = src.Height;
        uint[] srcData = src.Data;

        for (int dy = 0; dy < outRegion.Height; dy++)
        {
            if (IsCancelRequested) return;
            int sy = bounds.Top + dy;
            if ((uint)sy >= (uint)imgH) continue;

            int srcRow = sy * imgW;
            var dstRow = outRegion.Rows[dy];
            for (int dx = 0; dx < outRegion.Width; dx++)
            {
                int sx = bounds.Left + dx;
                if ((uint)sx < (uint)imgW)
                {
                    uint p = srcData[srcRow + sx];
                    uint a = p & 0xFF000000u;
                    uint b = lutB[p & 0xFFu];
                    uint g = lutG[(p >> 8) & 0xFFu];
                    uint r = lutR[(p >> 16) & 0xFFu];
                    dstRow[dx] = ColorBgra32.FromUInt32(a | (r << 16) | (g << 8) | b);
                }
            }
        }
    }

    private static byte[] BuildIdentityLut()
    {
        byte[] lut = new byte[256];
        for (int i = 0; i < 256; i++)
        {
            lut[i] = (byte)i;
        }
        return lut;
    }

    private static Bitmap CreateLevelsIcon()
    {
        Bitmap bmp = new(16, 16);
        using Graphics g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        using (GraphicsPath sq = AppleTheme.CreateRoundRect(new RectangleF(0.5f, 0.5f, 15f, 15f), 3.8f))
        using (SolidBrush bg = new(Color.FromArgb(30, 32, 38)))
        {
            g.FillPath(bg, sq);
        }

        // RGB vertical histogram bars
        using (SolidBrush rBar = new(Color.FromArgb(255, 69, 58)))
        using (SolidBrush gBar = new(Color.FromArgb(48, 209, 88)))
        using (SolidBrush bBar = new(Color.FromArgb(10, 132, 255)))
        {
            g.FillRectangle(rBar, 3.0f, 7.5f, 2.6f, 5.5f);
            g.FillRectangle(gBar, 6.7f, 3.5f, 2.6f, 9.5f);
            g.FillRectangle(bBar, 10.4f, 5.5f, 2.6f, 7.5f);
        }

        return bmp;
    }
}
