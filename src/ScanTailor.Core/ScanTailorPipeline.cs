using System;
using ScanTailor.Core.Deskew;
using ScanTailor.Core.Dewarping;
using ScanTailor.Core.ImageProc;
using ScanTailor.Core.Math;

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
        bool highQualityDeskew = true)
    {
        BgraImage current = System.Math.Abs(deskewAngleDeg) > 1e-4
            ? RasterDeskewer.Rotate(source, deskewAngleDeg, bgColor, highQualityDeskew)
            : source;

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
                // Fallback to deskewed image if user dragged spline into a singular homography
            }
        }

        if (ReferenceEquals(current, source))
        {
            uint[] copy = new uint[source.Data.Length];
            Array.Copy(source.Data, copy, source.Data.Length);
            return new BgraImage(source.Width, source.Height, copy);
        }

        return current;
    }
}
