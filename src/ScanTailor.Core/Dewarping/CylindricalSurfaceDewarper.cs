using System;
using System.Collections.Generic;
using ScanTailor.Core.Math;

namespace ScanTailor.Core.Dewarping;

public enum DewarpingMode
{
    Off = 0,
    Auto = 1,
    Manual = 2,
    Marginal = 3
}

/// <summary>
/// Port of ScanTailor Advanced's dewarping::Curve.
/// </summary>
public sealed class Curve
{
    public XSpline XSpline { get; }
    public IReadOnlyList<Vec2d> Polyline { get; }

    public Curve()
    {
        XSpline = new XSpline();
        Polyline = Array.Empty<Vec2d>();
    }

    public Curve(IReadOnlyList<Vec2d> polyline)
    {
        XSpline = XSpline.FitFromPolyline(polyline, 5);
        Polyline = polyline;
    }

    public Curve(XSpline xspline)
    {
        XSpline = xspline.Clone();
        Polyline = XSpline.ToPolyline();
    }

    public bool IsValid =>
        Polyline.Count > 1 && (Polyline[0] - Polyline[^1]).SquaredNorm > 1e-6;

    public static bool SplineHasLoops(XSpline spline)
    {
        int n = spline.NumControlPoints;
        if (n < 2) return false;
        Vec2d mainDir = spline.PointAt(1.0) - spline.PointAt(0.0);
        for (int i = 1; i < n; i++)
        {
            Vec2d seg = spline.ControlPointPosition(i) - spline.ControlPointPosition(i - 1);
            if (seg.Dot(mainDir) < 0.0)
            {
                return true;
            }
        }
        return false;
    }
}

/// <summary>
/// Port of ScanTailor Advanced's dewarping::DistortionModel.
/// </summary>
public sealed class DistortionModel
{
    public Curve TopCurve { get; set; } = new();
    public Curve BottomCurve { get; set; } = new();

    public bool IsValid()
    {
        if (!TopCurve.IsValid || !BottomCurve.IsValid)
        {
            return false;
        }

        Span<Vec2d> poly = stackalloc Vec2d[4]
        {
            TopCurve.Polyline[0],
            TopCurve.Polyline[^1],
            BottomCurve.Polyline[^1],
            BottomCurve.Polyline[0]
        };

        double minDot = double.MaxValue;
        double maxDot = double.MinValue;

        for (int i = 0; i < 4; i++)
        {
            Vec2d cur = poly[i];
            Vec2d prev = poly[(i + 3) & 3];
            Vec2d next = poly[(i + 1) & 3];

            Vec2d d = cur - prev;
            Vec2d prevNormal = new(-d.Y, d.X);
            double dot = prevNormal.Dot(next - cur);
            if (dot < minDot) minDot = dot;
            if (dot > maxDot) maxDot = dot;
        }

        if (minDot * maxDot <= 0.0)
        {
            return false; // Not convex
        }

        if (System.Math.Abs(minDot) < 0.01 || System.Math.Abs(maxDot) < 0.01)
        {
            return false;
        }

        return true;
    }

    public Rect2d BoundingBox()
    {
        double left = double.MaxValue, top = double.MaxValue;
        double right = double.MinValue, bottom = double.MinValue;

        foreach (Vec2d pt in TopCurve.Polyline)
        {
            if (pt.X < left) left = pt.X;
            if (pt.X > right) right = pt.X;
            if (pt.Y < top) top = pt.Y;
            if (pt.Y > bottom) bottom = pt.Y;
        }
        foreach (Vec2d pt in BottomCurve.Polyline)
        {
            if (pt.X < left) left = pt.X;
            if (pt.X > right) right = pt.X;
            if (pt.Y < top) top = pt.Y;
            if (pt.Y > bottom) bottom = pt.Y;
        }

        return (top >= bottom || left >= right)
            ? new Rect2d(0, 0, 0, 0)
            : new Rect2d(left, top, right - left, bottom - top);
    }

    /// <summary>
    /// Port of DistortionModel::modelDomain — vertically scales the bounding box inversely by
    /// directrixArcLength around the page center so curved areas uncurl with proper aspect ratio.
    /// </summary>
    public Rect2d ModelDomain(CylindricalSurfaceDewarper dewarper, Rect2d outputBounds)
    {
        Rect2d domain = BoundingBox();
        if (domain.IsEmpty)
        {
            return domain;
        }

        double arcLen = System.Math.Max(0.25, dewarper.DirectrixArcLength);
        double vertScale = 1.0 / arcLen;
        Vec2d scaleOrigin = outputBounds.Center;

        double newUpperPart = (scaleOrigin.Y - domain.Top) * vertScale;
        double newHeight = domain.Height * vertScale;
        return new Rect2d(domain.Left, scaleOrigin.Y - newUpperPart, domain.Width, newHeight);
    }

    public static DistortionModel CreateDefault(int imageWidth, int imageHeight, DewarpingMode mode = DewarpingMode.Manual)
    {
        double marginX = System.Math.Max(8.0, imageWidth * 0.04);
        double marginY = System.Math.Max(8.0, imageHeight * 0.04);
        Vec2d tl = new(marginX, marginY);
        Vec2d tr = new(imageWidth - marginX, marginY);
        Vec2d bl = new(marginX, imageHeight - marginY);
        Vec2d br = new(imageWidth - marginX, imageHeight - marginY);

        XSpline top = CreateInitialSpline(tl, tr, includeMidPoints: true);
        XSpline bottom = CreateInitialSpline(bl, br, includeMidPoints: true);

        return new DistortionModel
        {
            TopCurve = new Curve(top),
            BottomCurve = new Curve(bottom)
        };
    }

    public static XSpline CreateInitialSpline(Vec2d p1, Vec2d p2, bool includeMidPoints)
    {
        Line2d line = new(p1, p2);
        XSpline spline = new();
        spline.AppendControlPoint(p1, 0.0);
        if (includeMidPoints)
        {
            spline.AppendControlPoint(line.PointAt(0.25), 1.0);
            spline.AppendControlPoint(line.PointAt(0.50), 1.0);
            spline.AppendControlPoint(line.PointAt(0.75), 1.0);
        }
        spline.AppendControlPoint(p2, 0.0);
        return spline;
    }
}

/// <summary>
/// Faithful port of ScanTailor Advanced's dewarping::CylindricalSurfaceDewarper.
/// Models a curved scanned page as a 3D perspective projection of a generalized cylindrical surface.
/// </summary>
public sealed class CylindricalSurfaceDewarper
{
    public const double DefaultDepthPerception = 2.0;
    public const double MinDepthPerception = 0.1;
    public const double MaxDepthPerception = 3.0;

    public readonly record struct Generatrix(Line2d ImgLine, Homography1D Pln2Img);

    public sealed class State
    {
        internal readonly ArcLengthMapper.Hint ArcLengthHint = new();
        internal readonly PolylineIntersector.Hint IntersectionHint1 = new();
        internal readonly PolylineIntersector.Hint IntersectionHint2 = new();
    }

    private readonly Homography2D _pln2Img;
    private readonly Homography2D _img2Pln;
    private readonly double _depthPerception;
    private readonly double _plnStraightLineY;
    private readonly ArcLengthMapper _arcLengthMapper = new();
    private readonly PolylineIntersector _imgDirectrix1Intersector;
    private readonly PolylineIntersector _imgDirectrix2Intersector;

    public double DirectrixArcLength { get; private set; } = 1.0;

    public CylindricalSurfaceDewarper(
        IReadOnlyList<Vec2d> imgDirectrix1,
        IReadOnlyList<Vec2d> imgDirectrix2,
        double depthPerception = DefaultDepthPerception)
    {
        if (imgDirectrix1.Count < 2 || imgDirectrix2.Count < 2)
        {
            throw new ArgumentException("Directrix polylines must have at least 2 points.");
        }

        _pln2Img = CalcPlnToImgHomography(imgDirectrix1, imgDirectrix2);
        _img2Pln = _pln2Img.Inverse();
        _depthPerception = depthPerception;
        _plnStraightLineY = CalcPlnStraightLineY(imgDirectrix1, imgDirectrix2, _pln2Img, _img2Pln);
        _imgDirectrix1Intersector = new PolylineIntersector(imgDirectrix1);
        _imgDirectrix2Intersector = new PolylineIntersector(imgDirectrix2);

        InitArcLengthMapper(imgDirectrix1, imgDirectrix2);
    }

    public Generatrix MapGeneratrix(double crvX, State state)
    {
        double plnX = _arcLengthMapper.ArcLenToX(crvX, state.ArcLengthHint);

        Vec2d imgTopPt = _pln2Img.Map(new Vec2d(plnX, 0.0));
        Vec2d imgBottomPt = _pln2Img.Map(new Vec2d(plnX, 1.0));
        Line2d imgGeneratrix = new(imgTopPt, imgBottomPt);
        ToLineProjector projector = new(imgGeneratrix);

        Vec2d imgDirectrix1Pt = _imgDirectrix1Intersector.Intersect(imgGeneratrix, state.IntersectionHint1);
        Vec2d imgDirectrix2Pt = _imgDirectrix2Intersector.Intersect(imgGeneratrix, state.IntersectionHint2);
        double safeStraightY = double.IsFinite(_plnStraightLineY) ? _plnStraightLineY : 0.5;
        Vec2d imgStraightLinePt = _pln2Img.Map(new Vec2d(plnX, safeStraightY));

        double imgDirectrix1Proj = projector.ProjectionScalar(imgDirectrix1Pt);
        double imgDirectrix2Proj = projector.ProjectionScalar(imgDirectrix2Pt);
        double imgStraightLineProj = projector.ProjectionScalar(imgStraightLinePt);

        (double, double) p0 = (0.0, imgDirectrix1Proj);
        (double, double) p1 = (1.0, imgDirectrix2Proj);
        bool useLinearMidpoint =
            !double.IsFinite(_plnStraightLineY) ||
            System.Math.Abs(_plnStraightLineY) > 20.0 ||
            System.Math.Abs(_plnStraightLineY) < 0.05 ||
            System.Math.Abs(_plnStraightLineY - 1.0) < 0.05;

        (double, double) p2 = useLinearMidpoint
            ? (0.5, 0.5 * (imgDirectrix1Proj + imgDirectrix2Proj))
            : (_plnStraightLineY, imgStraightLineProj);

        Homography1D h = Homography1D.FromThreePoints(p0, p1, p2);
        return new Generatrix(imgGeneratrix, h);
    }

    public Vec2d MapToDewarpedSpace(Vec2d imgPt)
    {
        State state = new();
        double plnX = _img2Pln.Map(imgPt).X;
        double crvX = _arcLengthMapper.XToArcLen(plnX, state.ArcLengthHint);

        Vec2d imgTopPt = _pln2Img.Map(new Vec2d(plnX, 0.0));
        Vec2d imgBottomPt = _pln2Img.Map(new Vec2d(plnX, 1.0));
        Line2d imgGeneratrix = new(imgTopPt, imgBottomPt);
        ToLineProjector projector = new(imgGeneratrix);

        Vec2d imgDirectrix1Pt = _imgDirectrix1Intersector.Intersect(imgGeneratrix, state.IntersectionHint1);
        Vec2d imgDirectrix2Pt = _imgDirectrix2Intersector.Intersect(imgGeneratrix, state.IntersectionHint2);
        double safeStraightY = double.IsFinite(_plnStraightLineY) ? _plnStraightLineY : 0.5;
        Vec2d imgStraightLinePt = _pln2Img.Map(new Vec2d(plnX, safeStraightY));

        double imgDirectrix1Proj = projector.ProjectionScalar(imgDirectrix1Pt);
        double imgDirectrix2Proj = projector.ProjectionScalar(imgDirectrix2Pt);
        double imgStraightLineProj = projector.ProjectionScalar(imgStraightLinePt);

        bool useLinearMidpoint =
            !double.IsFinite(_plnStraightLineY) ||
            System.Math.Abs(_plnStraightLineY) > 20.0 ||
            System.Math.Abs(_plnStraightLineY) < 0.05 ||
            System.Math.Abs(_plnStraightLineY - 1.0) < 0.05;

        (double, double) p0 = (imgDirectrix1Proj, 0.0);
        (double, double) p1 = (imgDirectrix2Proj, 1.0);
        (double, double) p2 = useLinearMidpoint
            ? (0.5 * (imgDirectrix1Proj + imgDirectrix2Proj), 0.5)
            : (imgStraightLineProj, _plnStraightLineY);

        Homography1D h = Homography1D.FromThreePoints(p0, p1, p2);
        double imgPtProj = projector.ProjectionScalar(imgPt);
        double crvY = h.Map(imgPtProj);
        return new Vec2d(crvX, crvY);
    }

    public Vec2d MapToWarpedSpace(Vec2d crvPt)
    {
        State state = new();
        Generatrix gtx = MapGeneratrix(crvPt.X, state);
        return gtx.ImgLine.PointAt(gtx.Pln2Img.Map(crvPt.Y));
    }

    private static Homography2D CalcPlnToImgHomography(
        IReadOnlyList<Vec2d> imgDirectrix1,
        IReadOnlyList<Vec2d> imgDirectrix2)
    {
        return Homography2D.FromFourPoints(
            (new Vec2d(0.0, 0.0), imgDirectrix1[0]),
            (new Vec2d(1.0, 0.0), imgDirectrix1[^1]),
            (new Vec2d(0.0, 1.0), imgDirectrix2[0]),
            (new Vec2d(1.0, 1.0), imgDirectrix2[^1]));
    }

    private static double CalcPlnStraightLineY(
        IReadOnlyList<Vec2d> imgDirectrix1,
        IReadOnlyList<Vec2d> imgDirectrix2,
        Homography2D pln2Img,
        Homography2D img2Pln)
    {
        double plnYAccum = 0.0;
        double weightAccum = 0.0;

        CoupledPolylinesIterator it = new(imgDirectrix1, imgDirectrix2, pln2Img, img2Pln);
        while (it.Next(out Vec2d imgCurve1Pt, out Vec2d imgCurve2Pt, out double plnX))
        {
            Line2d imgGeneratrix = new(imgCurve1Pt, imgCurve2Pt);
            Vec2d imgLine1Pt = pln2Img.Map(new Vec2d(plnX, 0.0));
            Vec2d imgLine2Pt = pln2Img.Map(new Vec2d(plnX, 1.0));
            ToLineProjector projector = new(imgGeneratrix);

            const double p1 = 0.0;
            double p2 = projector.ProjectionScalar(imgLine1Pt);
            double p3 = projector.ProjectionScalar(imgLine2Pt);
            const double p4 = 1.0;
            double dp1 = p2 - p1;
            double dp2 = p4 - p3;
            double weight = System.Math.Abs(dp1 + dp2);
            if (weight < 0.01)
            {
                continue;
            }

            double p0 = (p3 * dp1 + p2 * dp2) / (dp1 + dp2);
            Vec2d imgPt = imgGeneratrix.PointAt(p0);
            plnYAccum += img2Pln.Map(imgPt).Y * weight;
            weightAccum += weight;
        }

        // When weightAccum == 0, top and bottom directrices curve in parallel (horizon at infinity).
        return weightAccum == 0.0 ? double.PositiveInfinity : plnYAccum / weightAccum;
    }

    private void InitArcLengthMapper(
        IReadOnlyList<Vec2d> imgDirectrix1,
        IReadOnlyList<Vec2d> imgDirectrix2)
    {
        CoupledPolylinesIterator it = new(imgDirectrix1, imgDirectrix2, _pln2Img, _img2Pln);
        double prevPlnX = double.NegativeInfinity;

        while (it.Next(out Vec2d imgCurve1Pt, out Vec2d imgCurve2Pt, out double plnX))
        {
            if (plnX <= prevPlnX)
            {
                continue;
            }

            Line2d imgGeneratrix = new(imgCurve1Pt, imgCurve2Pt);
            Vec2d imgLine1Pt = _pln2Img.Map(new Vec2d(plnX, 0.0));
            Vec2d imgLine2Pt = _pln2Img.Map(new Vec2d(plnX, 1.0));

            ToLineProjector projector = new(imgGeneratrix);
            double y1 = projector.ProjectionScalar(imgLine1Pt);
            double y2 = projector.ProjectionScalar(imgLine2Pt);

            double elevation = _depthPerception * (1.0 - (y2 - y1));
            elevation = System.Math.Clamp(elevation, -0.5, 0.5);

            _arcLengthMapper.AddSample(plnX, elevation);
            prevPlnX = plnX;
        }

        DirectrixArcLength = _arcLengthMapper.TotalArcLength;
        if (DirectrixArcLength <= 1e-6)
        {
            DirectrixArcLength = 1.0;
        }
        _arcLengthMapper.NormalizeRange(1.0);
    }

    private sealed class CoupledPolylinesIterator
    {
        private readonly IReadOnlyList<Vec2d> _seq1;
        private readonly IReadOnlyList<Vec2d> _seq2;
        private readonly Homography2D _pln2Img;
        private readonly Homography2D _img2Pln;
        private int _idx1;
        private int _idx2;
        private Vec2d _prevImgPt1;
        private Vec2d _prevImgPt2;
        private Vec2d _nextImgPt1;
        private Vec2d _nextImgPt2;
        private double _nextPlnX1;
        private double _nextPlnX2;

        public CoupledPolylinesIterator(
            IReadOnlyList<Vec2d> seq1,
            IReadOnlyList<Vec2d> seq2,
            Homography2D pln2Img,
            Homography2D img2Pln)
        {
            _seq1 = seq1;
            _seq2 = seq2;
            _pln2Img = pln2Img;
            _img2Pln = img2Pln;
            _prevImgPt1 = seq1[0];
            _prevImgPt2 = seq2[0];
            _nextImgPt1 = _prevImgPt1;
            _nextImgPt2 = _prevImgPt2;
            _nextPlnX1 = 0.0;
            _nextPlnX2 = 0.0;
        }

        public bool Next(out Vec2d imgPt1, out Vec2d imgPt2, out double plnX)
        {
            if (_nextPlnX1 < _nextPlnX2 && _idx1 < _seq1.Count)
            {
                Next1(out imgPt1, out imgPt2, out plnX);
                return true;
            }
            if (_idx2 < _seq2.Count)
            {
                Next2(out imgPt1, out imgPt2, out plnX);
                return true;
            }
            imgPt1 = default;
            imgPt2 = default;
            plnX = 0.0;
            return false;
        }

        private void Next1(out Vec2d imgPt1, out Vec2d imgPt2, out double plnX)
        {
            Vec2d plnPt1 = _img2Pln.Map(_nextImgPt1);
            plnX = plnPt1.X;
            imgPt1 = _nextImgPt1;

            Vec2d imgPtx = _pln2Img.Map(new Vec2d(plnPt1.X, plnPt1.Y + 1.0));
            if (!new Line2d(imgPt1, imgPtx).TryIntersect(new Line2d(_nextImgPt2, _prevImgPt2), out imgPt2, out _))
            {
                imgPt2 = _nextImgPt2;
            }

            Advance1();
            if (_idx2 < _seq2.Count && (_nextImgPt2 - imgPt2).SquaredNorm < 1.0)
            {
                Advance2();
            }
        }

        private void Next2(out Vec2d imgPt1, out Vec2d imgPt2, out double plnX)
        {
            Vec2d plnPt2 = _img2Pln.Map(_nextImgPt2);
            plnX = plnPt2.X;
            imgPt2 = _nextImgPt2;

            Vec2d imgPtx = _pln2Img.Map(new Vec2d(plnPt2.X, plnPt2.Y + 1.0));
            if (!new Line2d(imgPt2, imgPtx).TryIntersect(new Line2d(_nextImgPt1, _prevImgPt1), out imgPt1, out _))
            {
                imgPt1 = _nextImgPt1;
            }

            Advance2();
            if (_idx1 < _seq1.Count && (_nextImgPt1 - imgPt1).SquaredNorm < 1.0)
            {
                Advance1();
            }
        }

        private void Advance1()
        {
            _idx1++;
            if (_idx1 >= _seq1.Count) return;
            _prevImgPt1 = _nextImgPt1;
            _nextImgPt1 = _seq1[_idx1];
            _nextPlnX1 = _img2Pln.Map(_nextImgPt1).X;
        }

        private void Advance2()
        {
            _idx2++;
            if (_idx2 >= _seq2.Count) return;
            _prevImgPt2 = _nextImgPt2;
            _nextImgPt2 = _seq2[_idx2];
            _nextPlnX2 = _img2Pln.Map(_nextImgPt2).X;
        }
    }
}
