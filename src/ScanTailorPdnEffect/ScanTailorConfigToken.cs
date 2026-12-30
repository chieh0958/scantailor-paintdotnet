using System;
using System.Collections.Generic;
using System.Linq;
using PaintDotNet.Effects;
using ScanTailor.Core;
using ScanTailor.Core.Dewarping;
using ScanTailor.Core.Math;

namespace ScanTailorPdnEffect;

public enum ActiveFilterTab
{
    Deskew = 0,
    Dewarping = 1
}

/// <summary>
/// Immutable/cloneable configuration token holding both ScanTailor Deskew and Dewarping parameters.
/// </summary>
public sealed class ScanTailorConfigToken : EffectConfigToken
{
    public bool Initialized { get; set; }
    public ActiveFilterTab ActiveTab { get; set; } = ActiveFilterTab.Deskew;

    // Deskew settings
    public DeskewMode DeskewMode { get; set; } = DeskewMode.Auto;
    public double DeskewAngleDeg { get; set; }
    public int GridCellSize { get; set; } = 20;

    // Dewarping settings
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
        DewarpingMode = copyMe.DewarpingMode;
        DepthPerception = copyMe.DepthPerception;
        TopSplinePoints = new List<XSpline.ControlPoint>(copyMe.TopSplinePoints);
        BottomSplinePoints = new List<XSpline.ControlPoint>(copyMe.BottomSplinePoints);
        ClearOutsideDewarpBounds = copyMe.ClearOutsideDewarpBounds;
        BackgroundFillMode = copyMe.BackgroundFillMode;
    }

    public override object Clone() => new ScanTailorConfigToken(this);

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
        return $"{Initialized}|{DeskewMode}|{DeskewAngleDeg:F4}|{DewarpingMode}|{DepthPerception:F3}|{ClearOutsideDewarpBounds}|{BackgroundFillMode}|{topStr}|{botStr}";
    }
}
