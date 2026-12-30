using System;
using System.Collections.Generic;
using System.Linq;
using PaintDotNet.Effects;
using ScanTailor.Core;
using ScanTailor.Core.Dewarping;
using ScanTailor.Core.Math;
using ScanTailor.Core.SelectContent;

namespace ScanTailorPdnEffect;

public enum ActiveFilterTab
{
    Deskew = 0,
    SelectContent = 1,
    Dewarping = 2
}

/// <summary>
/// Immutable/cloneable configuration token holding ScanTailor Deskew, Select Content (Page Box / Content Box), and Dewarping parameters.
/// </summary>
public sealed class ScanTailorConfigToken : EffectConfigToken
{
    public bool Initialized { get; set; }
    public ActiveFilterTab ActiveTab { get; set; } = ActiveFilterTab.Deskew;

    // 1. Deskew settings
    public DeskewMode DeskewMode { get; set; } = DeskewMode.Auto;
    public double DeskewAngleDeg { get; set; }
    public int GridCellSize { get; set; } = 20;

    // 2. Select Content settings (Page Box & Content Box)
    public BoxDetectMode PageBoxMode { get; set; } = BoxDetectMode.Disabled;
    public Rect2d PageRect { get; set; }
    public bool FineTunePageCorners { get; set; } = true;
    public PageBoxOutputMode PageBoxOutputMode { get; set; } = PageBoxOutputMode.CleanMarginsKeepScale;

    public BoxDetectMode ContentBoxMode { get; set; } = BoxDetectMode.Disabled;
    public Rect2d ContentRect { get; set; }

    // Reference DPI for physical mm <-> px conversion (0 = use Paint.NET document DPI, fallback 300)
    public double EffectiveDpiX { get; set; }
    public double EffectiveDpiY { get; set; }

    // 3. Dewarping settings
    public DewarpingMode DewarpingMode { get; set; } = DewarpingMode.Off;
    public double DepthPerception { get; set; } = CylindricalSurfaceDewarper.DefaultDepthPerception;
    public List<XSpline.ControlPoint> TopSplinePoints { get; set; } = new();
    public List<XSpline.ControlPoint> BottomSplinePoints { get; set; } = new();
    public bool ClearOutsideDewarpBounds { get; set; }

    // Background fill & preview options
    public BackgroundFillMode BackgroundFillMode { get; set; } = BackgroundFillMode.AutoPaperColor;

    public ScanTailorConfigToken()
    {
    }

    private ScanTailorConfigToken(ScanTailorConfigToken copyMe)
        : base(copyMe)
    {
        Initialized = copyMe.Initialized;
        ActiveTab = copyMe.ActiveTab;
        DeskewMode = copyMe.DeskewMode;
        DeskewAngleDeg = copyMe.DeskewAngleDeg;
        GridCellSize = copyMe.GridCellSize;

        PageBoxMode = copyMe.PageBoxMode;
        PageRect = copyMe.PageRect;
        FineTunePageCorners = copyMe.FineTunePageCorners;
        PageBoxOutputMode = copyMe.PageBoxOutputMode;
        ContentBoxMode = copyMe.ContentBoxMode;
        ContentRect = copyMe.ContentRect;
        EffectiveDpiX = copyMe.EffectiveDpiX;
        EffectiveDpiY = copyMe.EffectiveDpiY;

        DewarpingMode = copyMe.DewarpingMode;
        DepthPerception = copyMe.DepthPerception;
        TopSplinePoints = new List<XSpline.ControlPoint>(copyMe.TopSplinePoints);
        BottomSplinePoints = new List<XSpline.ControlPoint>(copyMe.BottomSplinePoints);
        ClearOutsideDewarpBounds = copyMe.ClearOutsideDewarpBounds;
        BackgroundFillMode = copyMe.BackgroundFillMode;
    }

    public override object Clone() => new ScanTailorConfigToken(this);

    public SelectContentOptions BuildSelectContentOptions() => new(
        PageBoxMode,
        PageRect,
        ContentBoxMode,
        ContentRect,
        PageBoxOutputMode);

    public DistortionModel? BuildDistortionModel()
    {
        if (TopSplinePoints.Count < 2 || BottomSplinePoints.Count < 2)
        {
            return null;
        }

        XSpline top = new(TopSplinePoints);
        XSpline bottom = new(BottomSplinePoints);
        return new DistortionModel
        {
            TopCurve = new Curve(top),
            BottomCurve = new Curve(bottom)
        };
    }

    public void SetDistortionModel(DistortionModel model)
    {
        TopSplinePoints = model.TopCurve.XSpline.ControlPoints.ToList();
        BottomSplinePoints = model.BottomCurve.XSpline.ControlPoints.ToList();
    }

    public string ComputeRenderSignature()
    {
        string topStr = DewarpingMode == DewarpingMode.Off
            ? ""
            : string.Join(";", TopSplinePoints.Select(p => $"{p.Position.X:F2},{p.Position.Y:F2},{p.Tension:F2}"));
        string botStr = DewarpingMode == DewarpingMode.Off
            ? ""
            : string.Join(";", BottomSplinePoints.Select(p => $"{p.Position.X:F2},{p.Position.Y:F2},{p.Tension:F2}"));

        string pageStr = PageBoxMode == BoxDetectMode.Disabled
            ? "off"
            : $"{PageBoxMode}:{PageRect.Left:F2},{PageRect.Top:F2},{PageRect.Width:F2},{PageRect.Height:F2}:{FineTunePageCorners}:{PageBoxOutputMode}";
        string contentStr = ContentBoxMode == BoxDetectMode.Disabled
            ? "off"
            : $"{ContentBoxMode}:{ContentRect.Left:F2},{ContentRect.Top:F2},{ContentRect.Width:F2},{ContentRect.Height:F2}";

        return $"{Initialized}|{DeskewMode}|{DeskewAngleDeg:F4}|{pageStr}|{contentStr}|{EffectiveDpiX:F1},{EffectiveDpiY:F1}|{DewarpingMode}|{DepthPerception:F3}|{ClearOutsideDewarpBounds}|{BackgroundFillMode}|{topStr}|{botStr}";
    }
}
