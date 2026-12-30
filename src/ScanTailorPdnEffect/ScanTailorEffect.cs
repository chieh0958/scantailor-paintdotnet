using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using PaintDotNet;
using PaintDotNet.ComponentModel;
using PaintDotNet.Effects;
using PaintDotNet.Imaging;
using PaintDotNet.Rendering;
using ScanTailor.Core;
using ScanTailor.Core.Deskew;
using ScanTailor.Core.Dewarping;
using ScanTailor.Core.ImageProc;
using ScanTailor.Core.Math;
using ScanTailor.Core.SelectContent;
using ScanTailorPdnEffect.UI;

namespace ScanTailorPdnEffect;

public sealed class ScanTailorPluginSupportInfo : IPluginSupportInfo
{
    private static readonly Uri StaticWebsiteUri = new("https://github.com/chieh0958/scantailor-paintdotnet");

    public string DisplayName => "ScanTailor Deskew, Select Content & Dewarp";
    public string Author => "chieh0958 (based on ScanTailor Advanced)";
    public string Copyright => "GPLv3 — Ported from ScanTailor Advanced";
    public Version Version => typeof(ScanTailorEffect).Assembly.GetName().Version ?? new Version(1, 1, 0, 0);
    public Uri WebsiteUri => StaticWebsiteUri;
}

[PluginSupportInfo(typeof(ScanTailorPluginSupportInfo))]
public sealed class ScanTailorEffect : BitmapEffect<ScanTailorConfigToken>
{
    private readonly object _renderCacheLock = new();
    private BgraImage? _sourceBgra;
    private Bgra32 _cachedAutoPaperColor = Bgra32.White;
    private Bgra32 _secondaryColor = Bgra32.White;
    private double _dpiX = 300.0;
    private double _dpiY = 300.0;

    private string? _cachedSignature;
    private BgraImage? _cachedOutput;

    public static string StaticName => "ScanTailor 自動糾偏・內容選取與曲面展平";
    public static Bitmap StaticIcon => CreatePluginIcon();

    public ScanTailorEffect()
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

    protected override IEffectConfigForm OnCreateConfigForm() => new ScanTailorConfigForm();

    protected override void OnInitializeRenderInfo(IBitmapEffectRenderInfo renderInfo)
    {
        renderInfo.OutputPixelFormat = PixelFormats.Bgra32;
        renderInfo.Schedule = BitmapEffectRenderingSchedule.SquareTiles;

        IEffectEnvironment effectEnv = ((IEffect)this).Environment;
        using (IEffectEnvironment2 env2 = effectEnv.CreateRef<IEffectEnvironment2>())
        {
            ColorBgra32 sec = env2.SecondaryColor.GetBgra32(env2.Document.ColorContext);
            _secondaryColor = new Bgra32(sec.B, sec.G, sec.R, sec.A);
        }

        (_dpiX, _dpiY) = ExtractDpi(effectEnv.Document.Resolution);

        _sourceBgra = ExtractSourceBgraImage(effectEnv);
        _cachedAutoPaperColor = _sourceBgra.EstimateBackgroundColor();
        _cachedSignature = null;
        _cachedOutput = null;

        base.OnInitializeRenderInfo(renderInfo);
    }

    internal static (double DpiX, double DpiY) ExtractDpi(Resolution res)
    {
        double dx = res.X;
        double dy = res.Y;
        if (res.Units == MeasurementUnit.Centimeter)
        {
            dx *= 2.54;
            dy *= 2.54;
        }
        else if (res.Units != MeasurementUnit.Inch)
        {
            return (300.0, 300.0);
        }

        return (dx is >= 36.0 and <= 4800.0 && dy is >= 36.0 and <= 4800.0)
            ? (dx, dy)
            : (300.0, 300.0);
    }

    protected override void OnSetToken(ScanTailorConfigToken? newToken)
    {
        base.OnSetToken(newToken);
        if (newToken == null || _sourceBgra == null)
        {
            return;
        }

        double effDpiX = newToken.EffectiveDpiX > 10.0 ? newToken.EffectiveDpiX : _dpiX;
        double effDpiY = newToken.EffectiveDpiY > 10.0 ? newToken.EffectiveDpiY : _dpiY;

        // If invoked via Ctrl+F (Repeat Effect) before dialog initialization, run Auto Deskew automatically
        double deskewAngle = newToken.DeskewAngleDeg;
        if (!newToken.Initialized && newToken.DeskewMode == DeskewMode.Auto)
        {
            SkewFinder finder = new();
            SkewResult skew = finder.EstimateDeskewAngle(_sourceBgra, effDpiX, effDpiY);
            deskewAngle = skew.IsConfident ? skew.DeskewAngleDeg : 0.0;
        }

        string sig = $"{deskewAngle:F4}|{newToken.ComputeRenderSignature()}";
        lock (_renderCacheLock)
        {
            if (_cachedOutput != null && _cachedSignature == sig)
            {
                return;
            }

            Bgra32 bgColor = ScanTailorPipeline.ResolveBackgroundColor(
                _sourceBgra,
                newToken.BackgroundFillMode,
                _secondaryColor,
                _cachedAutoPaperColor);

            BgraImage? deskewedTemp = null;
            BgraImage GetDeskewedTemp() =>
                deskewedTemp ??= (System.Math.Abs(deskewAngle) > 1e-4
                    ? RasterDeskewer.Rotate(_sourceBgra, deskewAngle, bgColor)
                    : _sourceBgra);

            SelectContentOptions? selectContentOpts = null;
            if (newToken.PageBoxMode != BoxDetectMode.Disabled || newToken.ContentBoxMode != BoxDetectMode.Disabled)
            {
                Rect2d pageRect = newToken.PageRect;
                if (newToken.PageBoxMode == BoxDetectMode.Auto && (!newToken.Initialized || pageRect.IsEmpty))
                {
                    pageRect = SelectContentFinder.FindPageBox(GetDeskewedTemp(), effDpiX, effDpiY, newToken.FineTunePageCorners);
                }

                Rect2d contentRect = newToken.ContentRect;
                if (newToken.ContentBoxMode == BoxDetectMode.Auto && (!newToken.Initialized || contentRect.IsEmpty))
                {
                    Rect2d? constrainPage = newToken.PageBoxMode != BoxDetectMode.Disabled && !pageRect.IsEmpty ? pageRect : null;
                    contentRect = SelectContentFinder.FindContentBox(GetDeskewedTemp(), effDpiX, effDpiY, constrainPage);
                }

                selectContentOpts = new SelectContentOptions(
                    newToken.PageBoxMode,
                    pageRect,
                    newToken.ContentBoxMode,
                    contentRect,
                    newToken.PageBoxOutputMode);
            }

            DistortionModel? model = newToken.DewarpingMode == DewarpingMode.Off
                ? null
                : newToken.BuildDistortionModel();

            if (newToken.DewarpingMode != DewarpingMode.Off && (model == null || !model.IsValid()))
            {
                model = AutoDewarpTracer.BuildAutoModel(GetDeskewedTemp(), newToken.DewarpingMode, newToken.DepthPerception);
            }

            _cachedOutput = ScanTailorPipeline.Process(
                _sourceBgra,
                deskewAngle,
                newToken.DewarpingMode,
                model,
                newToken.DepthPerception,
                bgColor,
                newToken.ClearOutsideDewarpBounds,
                highQualityDeskew: true,
                selectContent: selectContentOpts);
            _cachedSignature = sig;
        }
    }

    protected override unsafe void OnRender(IBitmapEffectOutput output)
    {
        using IBitmapLock<ColorBgra32> outLock = output.LockBgra32();
        RegionPtr<ColorBgra32> outRegion = outLock.AsRegionPtr();

        BgraImage? rendered;
        lock (_renderCacheLock)
        {
            rendered = _cachedOutput ?? _sourceBgra;
        }

        if (rendered == null)
        {
            return;
        }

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

    internal static unsafe BgraImage ExtractSourceBgraImage(IEffectEnvironment env)
    {
        SizeInt32 size = env.Document.Size;
        int w = size.Width;
        int h = size.Height;
        BgraImage img = new(w, h);

        using IEffectInputBitmap<ColorBgra32> srcInput = env.GetSourceBitmapBgra32();
        using IBitmapLock<ColorBgra32> srcLock = srcInput.Lock(new RectInt32(0, 0, w, h));

        byte* basePtr = (byte*)srcLock.Buffer;
        int stride = srcLock.BufferStride;
        fixed (uint* dstBase = img.Data)
        {
            for (int y = 0; y < h; y++)
            {
                uint* srcRow = (uint*)(basePtr + (long)y * stride);
                uint* dstRow = dstBase + (long)y * w;
                Buffer.MemoryCopy(srcRow, dstRow, (long)w * sizeof(uint), (long)w * sizeof(uint));
            }
        }

        return img;
    }

    private static Bitmap CreatePluginIcon()
    {
        Bitmap bmp = new(16, 16);
        using Graphics g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        // Dark macOS squircle badge
        using (GraphicsPath sq = AppleTheme.CreateRoundRect(new RectangleF(0.5f, 0.5f, 15f, 15f), 3.8f))
        using (SolidBrush bg = new(Color.FromArgb(30, 32, 38)))
        {
            g.FillPath(bg, sq);
        }

        // Orange Page Box outline + Blue Content Box / Alignment crosshair
        using (Pen orangeBox = new(Color.FromArgb(255, 159, 10), 1.3f))
        {
            g.DrawRectangle(orangeBox, 2.5f, 2.2f, 11f, 11.6f);
        }

        using (SolidBrush contentFill = new(Color.FromArgb(80, 10, 132, 255)))
        using (Pen blueBox = new(Color.FromArgb(10, 132, 255), 1.2f))
        {
            g.FillRectangle(contentFill, 4.5f, 4.2f, 7f, 7.6f);
            g.DrawRectangle(blueBox, 4.5f, 4.2f, 7f, 7.6f);
        }

        return bmp;
    }
}
