using System;
using System.Threading.Tasks;
using ScanTailor.Core.Deskew;
using ScanTailor.Core.Dewarping;
using ScanTailor.Core.ImageProc;
using ScanTailor.Core.Math;
using ScanTailor.Core.SelectContent;

namespace ScanTailor.Core;

public enum DeskewMode
{
    Auto = 0,
    Manual = 1
}

public enum BackgroundFillMode
{
    AutoPaperColor = 0,
    White = 1,
    SecondaryColor = 2,
    Transparent = 3
}

public sealed record SelectContentOptions(
    BoxDetectMode PageBoxMode,
    Rect2d PageRect,
    BoxDetectMode ContentBoxMode,
    Rect2d ContentRect,
    PageBoxOutputMode OutputMode = PageBoxOutputMode.CleanMarginsKeepScale)
{
    public static SelectContentOptions Disabled { get; } = new(
        BoxDetectMode.Disabled,
        new Rect2d(0, 0, 0, 0),
        BoxDetectMode.Disabled,
        new Rect2d(0, 0, 0, 0),
        PageBoxOutputMode.CleanMarginsKeepScale);
}

public static class ScanTailorPipeline
{
    public static Bgra32 ResolveBackgroundColor(
        BgraImage source,
        BackgroundFillMode fillMode,
        Bgra32 secondaryColor,
        Bgra32? cachedAutoColor = null)
    {
        return fillMode switch
        {
            BackgroundFillMode.AutoPaperColor => cachedAutoColor ?? source.EstimateBackgroundColor(),
            BackgroundFillMode.White => Bgra32.White,
            BackgroundFillMode.SecondaryColor => secondaryColor,
            BackgroundFillMode.Transparent => Bgra32.Transparent,
            _ => Bgra32.White
        };
    }

    public static BgraImage Process(
        BgraImage source,
        double deskewAngleDeg,
        DewarpingMode dewarpingMode,
        DistortionModel? distortionModel,
        double depthPerception,
        Bgra32 bgColor,
        bool clearOutsideDewarpBounds = false,
        bool highQualityDeskew = true,
        SelectContentOptions? selectContent = null)
    {
        // Stage 1: Deskew
        BgraImage current = System.Math.Abs(deskewAngleDeg) > 1e-4
            ? RasterDeskewer.Rotate(source, deskewAngleDeg, bgColor, highQualityDeskew)
            : CloneImage(source);

        // Stage 2: Select Content — clean pixels outside Content Box / Page Box
        if (selectContent != null)
        {
            ApplyContentAndPageMaskInPlace(current, selectContent, bgColor);
        }

        // Stage 3: Cylindrical Dewarping (operates in deskewed coordinates before PageBox reframing)
        if (dewarpingMode != DewarpingMode.Off && distortionModel != null && distortionModel.IsValid())
        {
            try
            {
                CylindricalSurfaceDewarper dewarper = new(
                    distortionModel.TopCurve.Polyline,
                    distortionModel.BottomCurve.Polyline,
                    depthPerception);

                Rect2d outBounds = new(0, 0, current.Width, current.Height);
                Rect2d modelDomain = distortionModel.ModelDomain(dewarper, outBounds);
                if (!modelDomain.IsEmpty)
                {
                    current = RasterDewarper.Dewarp(
                        current,
                        current.Width,
                        current.Height,
                        dewarper,
                        modelDomain,
                        bgColor,
                        clearOutsideDewarpBounds);
                }
            }
            catch
            {
                // Keep deskewed + masked image if user spline is degenerate
            }
        }

        // Stage 4: Page Box Output Framing (e.g., Center or Fit A4 210x297mm Page Box onto canvas)
        if (selectContent != null &&
            selectContent.PageBoxMode != BoxDetectMode.Disabled &&
            !selectContent.PageRect.IsEmpty &&
            selectContent.OutputMode != PageBoxOutputMode.CleanMarginsKeepScale)
        {
            current = FramePageBoxOntoCanvas(current, selectContent.PageRect, selectContent.OutputMode, bgColor);
        }

        return current;
    }

    public static void ApplyContentAndPageMaskInPlace(BgraImage img, SelectContentOptions opts, Bgra32 bgColor)
    {
        bool hasContent = opts.ContentBoxMode != BoxDetectMode.Disabled;
        bool hasPage = opts.PageBoxMode != BoxDetectMode.Disabled && !opts.PageRect.IsEmpty;

        if (!hasContent && !hasPage)
        {
            return;
        }

        uint bgPacked = bgColor.ToUInt32();

        // In ScanTailor, if Content Box is Manual and empty (user pressed Delete / Remove Content Box), the page has no content (all background)
        if (hasContent && opts.ContentRect.IsEmpty)
        {
            img.Fill(bgColor);
            return;
        }

        Rect2d keepRect = new(0, 0, img.Width, img.Height);
        if (hasPage)
        {
            keepRect = SelectContentFinder.IntersectRects(keepRect, opts.PageRect);
        }
        if (hasContent)
        {
            keepRect = SelectContentFinder.IntersectRects(keepRect, opts.ContentRect);
        }

        if (keepRect.IsEmpty)
        {
            img.Fill(bgColor);
            return;
        }

        int x0 = System.Math.Clamp((int)System.Math.Floor(keepRect.Left), 0, img.Width);
        int y0 = System.Math.Clamp((int)System.Math.Floor(keepRect.Top), 0, img.Height);
        int x1 = System.Math.Clamp((int)System.Math.Ceiling(keepRect.Right), x0, img.Width);
        int y1 = System.Math.Clamp((int)System.Math.Ceiling(keepRect.Bottom), y0, img.Height);

        int w = img.Width;
        int h = img.Height;
        uint[] data = img.Data;

        // Top margin
        for (int y = 0; y < y0; y++)
        {
            Array.Fill(data, bgPacked, y * w, w);
        }

        // Left & right margins
        for (int y = y0; y < y1; y++)
        {
            int row = y * w;
            if (x0 > 0) Array.Fill(data, bgPacked, row, x0);
            if (x1 < w) Array.Fill(data, bgPacked, row + x1, w - x1);
        }

        // Bottom margin
        for (int y = y1; y < h; y++)
        {
            Array.Fill(data, bgPacked, y * w, w);
        }
    }

    private static BgraImage FramePageBoxOntoCanvas(
        BgraImage src,
        Rect2d pageRect,
        PageBoxOutputMode outputMode,
        Bgra32 bgColor)
    {
        int dstW = src.Width;
        int dstH = src.Height;
        BgraImage dst = new(dstW, dstH);
        uint bgPacked = bgColor.ToUInt32();
        dst.Fill(bgColor);

        if (pageRect.Width < 4.0 || pageRect.Height < 4.0)
        {
            return src;
        }

        double scale = outputMode == PageBoxOutputMode.FitPageBoxToCanvas
            ? System.Math.Min(dstW / pageRect.Width, dstH / pageRect.Height)
            : 1.0;

        double targetW = pageRect.Width * scale;
        double targetH = pageRect.Height * scale;
        double dstLeft = 0.5 * (dstW - targetW);
        double dstTop = 0.5 * (dstH - targetH);

        int outX0 = System.Math.Max(0, (int)System.Math.Floor(dstLeft));
        int outY0 = System.Math.Max(0, (int)System.Math.Floor(dstTop));
        int outX1 = System.Math.Min(dstW, (int)System.Math.Ceiling(dstLeft + targetW));
        int outY1 = System.Math.Min(dstH, (int)System.Math.Ceiling(dstTop + targetH));

        double invScale = 1.0 / scale;
        uint[] srcData = src.Data;
        uint[] dstData = dst.Data;
        int sw = src.Width;
        int sh = src.Height;

        Parallel.For(outY0, outY1, dy =>
        {
            double sy = pageRect.Top + (dy + 0.5 - dstTop) * invScale - 0.5;
            int iy = (int)System.Math.Floor(sy);
            double fy = sy - iy;
            int dstRow = dy * dstW;

            for (int dx = outX0; dx < outX1; dx++)
            {
                double sx = pageRect.Left + (dx + 0.5 - dstLeft) * invScale - 0.5;
                if (sx < pageRect.Left - 0.5 || sx > pageRect.Right - 0.5 ||
                    sy < pageRect.Top - 0.5 || sy > pageRect.Bottom - 0.5)
                {
                    dstData[dstRow + dx] = bgPacked;
                    continue;
                }

                int ix = (int)System.Math.Floor(sx);
                double fx = sx - ix;

                Bgra32 c00 = SampleClamped(srcData, sw, sh, ix, iy, bgColor);
                Bgra32 c10 = SampleClamped(srcData, sw, sh, ix + 1, iy, bgColor);
                Bgra32 c01 = SampleClamped(srcData, sw, sh, ix, iy + 1, bgColor);
                Bgra32 c11 = SampleClamped(srcData, sw, sh, ix + 1, iy + 1, bgColor);

                double w00 = (1.0 - fx) * (1.0 - fy);
                double w10 = fx * (1.0 - fy);
                double w01 = (1.0 - fx) * fy;
                double w11 = fx * fy;

                byte b = (byte)System.Math.Clamp((int)System.Math.Round(c00.B * w00 + c10.B * w10 + c01.B * w01 + c11.B * w11), 0, 255);
                byte g = (byte)System.Math.Clamp((int)System.Math.Round(c00.G * w00 + c10.G * w10 + c01.G * w01 + c11.G * w11), 0, 255);
                byte r = (byte)System.Math.Clamp((int)System.Math.Round(c00.R * w00 + c10.R * w10 + c01.R * w01 + c11.R * w11), 0, 255);
                byte a = (byte)System.Math.Clamp((int)System.Math.Round(c00.A * w00 + c10.A * w10 + c01.A * w01 + c11.A * w11), 0, 255);
                dstData[dstRow + dx] = new Bgra32(b, g, r, a).ToUInt32();
            }
        });

        return dst;
    }

    private static Bgra32 SampleClamped(uint[] src, int w, int h, int x, int y, Bgra32 bg) =>
        (x < 0 || x >= w || y < 0 || y >= h) ? bg : Bgra32.FromUInt32(src[y * w + x]);

    private static BgraImage CloneImage(BgraImage src)
    {
        uint[] copy = new uint[src.Data.Length];
        Array.Copy(src.Data, copy, src.Data.Length);
        return new BgraImage(src.Width, src.Height, copy);
    }
}
