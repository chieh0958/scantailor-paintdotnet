using System;
using System.Collections.Generic;

namespace ScanTailor.Core.Math;

/// <summary>
/// Faithful port of ScanTailor Advanced's XSpline (Blanc &amp; Schlick 1995 quintic X-Spline).
/// </summary>
public sealed class XSpline
{
    public record struct ControlPoint(Vec2d Position, double Tension);
    public readonly record struct LinearCoefficient(int ControlPointIdx, double Coeff);

    private readonly List<ControlPoint> _controlPoints = new();

    public XSpline()
    {
    }

    public XSpline(IEnumerable<ControlPoint> points)
    {
        _controlPoints.AddRange(points);
    }

    public int NumControlPoints => _controlPoints.Count;
    public int NumSegments => System.Math.Max(_controlPoints.Count - 1, 0);

    public IReadOnlyList<ControlPoint> ControlPoints => _controlPoints;

    public XSpline Clone() => new(_controlPoints);

    public double ControlPointIndexToT(int idx) =>
        _controlPoints.Count <= 1 ? 0.0 : (double)idx / (_controlPoints.Count - 1);

    public void AppendControlPoint(Vec2d pos, double tension) =>
        _controlPoints.Add(new ControlPoint(pos, tension));

    public void InsertControlPoint(int idx, Vec2d pos, double tension) =>
        _controlPoints.Insert(idx, new ControlPoint(pos, tension));

    public void EraseControlPoint(int idx) =>
        _controlPoints.RemoveAt(idx);

    public void Clear() => _controlPoints.Clear();

    public Vec2d ControlPointPosition(int idx) => _controlPoints[idx].Position;

    public void MoveControlPoint(int idx, Vec2d pos)
    {
        var cp = _controlPoints[idx];
        _controlPoints[idx] = cp with { Position = pos };
    }

    public double ControlPointTension(int idx) => _controlPoints[idx].Tension;

    public void SetControlPointTension(int idx, double tension)
    {
        var cp = _controlPoints[idx];
        _controlPoints[idx] = cp with { Tension = tension };
    }

    public Vec2d PointAt(double t)
    {
        int numSegments = NumSegments;
        if (numSegments == 0)
        {
            return _controlPoints.Count == 1 ? _controlPoints[0].Position : Vec2d.Zero;
        }

        t = System.Math.Clamp(t, 0.0, 1.0);
        if (t >= 1.0)
        {
            return PointAtImpl(numSegments - 1, 1.0);
        }

        double t2 = t * numSegments;
        int segment = (int)System.Math.Floor(t2);
        return PointAtImpl(segment, t2 - segment);
    }

    private Vec2d PointAtImpl(int segment, double t)
    {
        Span<LinearCoefficient> coeffs = stackalloc LinearCoefficient[4];
        int count = LinearCombinationFor(coeffs, segment, t);
        Vec2d pt = Vec2d.Zero;
        for (int i = 0; i < count; i++)
        {
            pt += _controlPoints[coeffs[i].ControlPointIdx].Position * coeffs[i].Coeff;
        }
        return pt;
    }

    public int LinearCombinationAt(double t, Span<LinearCoefficient> coeffs)
    {
        int numSegments = NumSegments;
        t = System.Math.Clamp(t, 0.0, 1.0);
        if (t >= 1.0)
        {
            return LinearCombinationFor(coeffs, numSegments - 1, 1.0);
        }

        double t2 = t * numSegments;
        int segment = (int)System.Math.Floor(t2);
        return LinearCombinationFor(coeffs, segment, t2 - segment);
    }

    private int LinearCombinationFor(Span<LinearCoefficient> coeffs, int segment, double t)
    {
        int lastIdx = _controlPoints.Count - 1;
        int idx0 = System.Math.Max(0, segment - 1);
        int idx1 = segment;
        int idx2 = segment + 1;
        int idx3 = System.Math.Min(segment + 2, lastIdx);

        TensionDerivedParams tdp = new(_controlPoints[idx1].Tension, _controlPoints[idx2].Tension);

        double a0 = t <= tdp.T0p
            ? new GBlendFunc(tdp.Q0, tdp.P0).Value((t - tdp.T0p) / (TensionDerivedParams.t0 - tdp.T0p))
            : new HBlendFunc(tdp.Q0).Value((t - tdp.T0p) / (TensionDerivedParams.t0 - tdp.T0p));

        double a1 = new GBlendFunc(tdp.Q1, tdp.P1).Value((t - tdp.T1p) / (TensionDerivedParams.t1 - tdp.T1p));
        double a2 = new GBlendFunc(tdp.Q2, tdp.P2).Value((t - tdp.T2m) / (TensionDerivedParams.t2 - tdp.T2m));

        double a3 = t >= tdp.T3m
            ? new GBlendFunc(tdp.Q3, tdp.P3).Value((t - tdp.T3m) / (TensionDerivedParams.t3 - tdp.T3m))
            : new HBlendFunc(tdp.Q3).Value((t - tdp.T3m) / (TensionDerivedParams.t3 - tdp.T3m));

        double sum = a0 + a1 + a2 + a3;
        if (System.Math.Abs(sum) > 1e-15)
        {
            double inv = 1.0 / sum;
            a0 *= inv;
            a1 *= inv;
            a2 *= inv;
            a3 *= inv;
        }

        int outIdx = 0;
        if (idx0 == idx1)
        {
            coeffs[outIdx++] = new LinearCoefficient(idx0, a0 + a1);
        }
        else
        {
            coeffs[outIdx++] = new LinearCoefficient(idx0, a0);
            coeffs[outIdx++] = new LinearCoefficient(idx1, a1);
        }

        if (idx2 == idx3)
        {
            coeffs[outIdx++] = new LinearCoefficient(idx2, a2 + a3);
        }
        else
        {
            coeffs[outIdx++] = new LinearCoefficient(idx2, a2);
            coeffs[outIdx++] = new LinearCoefficient(idx3, a3);
        }

        return outIdx;
    }

    public Vec2d PointClosestTo(Vec2d target, out double bestT, double accuracy = 0.2)
    {
        if (_controlPoints.Count == 0)
        {
            bestT = 0.0;
            return Vec2d.Zero;
        }

        int numSegments = NumSegments;
        if (numSegments == 0)
        {
            bestT = 0.0;
            return _controlPoints[0].Position;
        }

        Vec2d prevPt = PointAtImpl(0, 0.0);
        int bestSegment = 0;
        double bestSqDist = (target - prevPt).SquaredNorm;

        for (int seg = 0; seg < numSegments; seg++)
        {
            Vec2d nextPt = PointAtImpl(seg, 1.0);
            double sqDist = SqDistToSegment(target, new Line2d(prevPt, nextPt));
            if (sqDist < bestSqDist)
            {
                bestSegment = seg;
                bestSqDist = sqDist;
            }
            prevPt = nextPt;
        }

        double sqAccuracy = accuracy * accuracy;
        double prevT = 0.0;
        double nextT = 1.0;
        prevPt = PointAtImpl(bestSegment, prevT);
        Vec2d nextSegPt = PointAtImpl(bestSegment, nextT);

        int guard = 0;
        while ((prevPt - nextSegPt).SquaredNorm > sqAccuracy && guard++ < 32)
        {
            double midT = 0.5 * (prevT + nextT);
            Vec2d midPt = PointAtImpl(bestSegment, midT);

            ToLineProjector projector = new(new Line2d(prevPt, nextSegPt));
            double pt = projector.ProjectionScalar(target);
            double pm = projector.ProjectionScalar(midPt);
            if (pt < pm)
            {
                nextT = midT;
                nextSegPt = midPt;
            }
            else
            {
                prevT = midT;
                prevPt = midPt;
            }
        }

        if ((target - prevPt).SquaredNorm < (target - nextSegPt).SquaredNorm)
        {
            bestT = (bestSegment + prevT) / numSegments;
            return prevPt;
        }
        else
        {
            bestT = (bestSegment + nextT) / numSegments;
            return nextSegPt;
        }
    }

    public List<Vec2d> ToPolyline(double maxDistFromSpline = 0.2, double maxDistBetweenSamples = double.MaxValue)
    {
        List<Vec2d> polyline = new();
        if (_controlPoints.Count == 0)
        {
            return polyline;
        }

        int numSegments = NumSegments;
        Vec2d fromPt = PointAt(0.0);
        polyline.Add(fromPt);
        if (numSegments == 0)
        {
            return polyline;
        }

        Vec2d toPt = PointAt(1.0);
        double maxSqDistToSpline = maxDistFromSpline < 1e100 ? maxDistFromSpline * maxDistFromSpline : double.MaxValue;
        double maxSqDistBetween = maxDistBetweenSamples < 1e100 ? maxDistBetweenSamples * maxDistBetweenSamples : double.MaxValue;
        double rNumSegments = 1.0 / numSegments;

        MaybeAddMoreSamples(polyline, maxSqDistToSpline, maxSqDistBetween, numSegments, rNumSegments, 0.0, fromPt, 1.0, toPt);
        polyline.Add(toPt);
        return polyline;
    }

    private void MaybeAddMoreSamples(
        List<Vec2d> sink,
        double maxSqDistToSpline,
        double maxSqDistBetween,
        double numSegments,
        double rNumSegments,
        double prevT,
        Vec2d prevPt,
        double nextT,
        Vec2d nextPt)
    {
        double prevNextSqDist = (nextPt - prevPt).SquaredNorm;
        if (prevNextSqDist < 1e-6)
        {
            return;
        }

        bool isJunction = false;
        double midT = 0.5 * (prevT + nextT);
        double nearbyJunctionT = System.Math.Floor(midT * numSegments + 0.5) * rNumSegments;
        if ((nearbyJunctionT - prevT) * (nextT - prevT) > 0.0 &&
            (nearbyJunctionT - nextT) * (prevT - nextT) > 0.0)
        {
            midT = nearbyJunctionT;
            isJunction = true;
        }

        Vec2d midPt = PointAt(midT);
        if (!isJunction && prevNextSqDist <= maxSqDistBetween)
        {
            Vec2d proj = new ToLineProjector(new Line2d(prevPt, nextPt)).ProjectionPoint(midPt);
            if ((midPt - proj).SquaredNorm <= maxSqDistToSpline)
            {
                return;
            }
        }

        MaybeAddMoreSamples(sink, maxSqDistToSpline, maxSqDistBetween, numSegments, rNumSegments, prevT, prevPt, midT, midPt);
        sink.Add(midPt);
        MaybeAddMoreSamples(sink, maxSqDistToSpline, maxSqDistBetween, numSegments, rNumSegments, midT, midPt, nextT, nextPt);
    }

    /// <summary>
    /// Creates a 5-control-point XSpline fitted to an ordered polyline with fixed endpoints
    /// (matching DewarpingView::initNewSpline + fitSpline).
    /// </summary>
    public static XSpline FitFromPolyline(IReadOnlyList<Vec2d> polyline, int numControlPoints = 5, double regWeight = 1e-3)
    {
        if (polyline.Count == 0)
        {
            return new XSpline();
        }
        if (polyline.Count == 1)
        {
            XSpline single = new();
            single.AppendControlPoint(polyline[0], 0.0);
            return single;
        }

        Vec2d pStart = polyline[0];
        Vec2d pEnd = polyline[^1];
        Line2d chord = new(pStart, pEnd);

        XSpline spline = new();
        spline.AppendControlPoint(pStart, 0.0);
        for (int i = 1; i < numControlPoints - 1; i++)
        {
            spline.AppendControlPoint(chord.PointAt((double)i / (numControlPoints - 1)), 1.0);
        }
        spline.AppendControlPoint(pEnd, 0.0);

        if (numControlPoints <= 2 || polyline.Count <= 2)
        {
            return spline;
        }

        // Compute arc-length parameterization t_k in [0, 1] along the target polyline,
        // and solve regularized linear least squares for interior control points 1..(M-2).
        int m = numControlPoints;
        int interior = m - 2;
        double[] cumLen = new double[polyline.Count];
        for (int k = 1; k < polyline.Count; k++)
        {
            cumLen[k] = cumLen[k - 1] + (polyline[k] - polyline[k - 1]).Norm;
        }
        double totalLen = cumLen[^1];
        if (totalLen < 1e-6)
        {
            return spline;
        }

        double[,] ata = new double[interior, interior];
        double[] rhsX = new double[interior];
        double[] rhsY = new double[interior];
        Span<LinearCoefficient> coeffs = stackalloc LinearCoefficient[4];
        double[] w = new double[m];

        for (int k = 0; k < polyline.Count; k++)
        {
            double t = cumLen[k] / totalLen;
            Array.Clear(w, 0, m);
            int cCount = spline.LinearCombinationAt(t, coeffs);
            for (int c = 0; c < cCount; c++)
            {
                w[coeffs[c].ControlPointIdx] += coeffs[c].Coeff;
            }

            Vec2d target = polyline[k] - pStart * w[0] - pEnd * w[m - 1];
            for (int i = 0; i < interior; i++)
            {
                double wi = w[i + 1];
                rhsX[i] += wi * target.X;
                rhsY[i] += wi * target.Y;
                for (int j = 0; j < interior; j++)
                {
                    ata[i, j] += wi * w[j + 1];
                }
            }
        }

        // Second-difference smoothness regularization (controlPointsAttractionForce equivalent)
        double reg = regWeight * polyline.Count;
        for (int seg = 0; seg < m - 1; seg++)
        {
            // Term: reg * ||P_{seg+1} - P_{seg}||^2
            int aIdx = seg - 1;     // interior index (-1 means pStart)
            int bIdx = seg;         // interior index (interior means pEnd)

            if (aIdx >= 0 && aIdx < interior)
            {
                ata[aIdx, aIdx] += reg;
                if (bIdx == interior)
                {
                    rhsX[aIdx] += reg * pEnd.X;
                    rhsY[aIdx] += reg * pEnd.Y;
                }
            }
            if (bIdx >= 0 && bIdx < interior)
            {
                ata[bIdx, bIdx] += reg;
                if (aIdx == -1)
                {
                    rhsX[bIdx] += reg * pStart.X;
                    rhsY[bIdx] += reg * pStart.Y;
                }
            }
            if (aIdx >= 0 && aIdx < interior && bIdx >= 0 && bIdx < interior)
            {
                ata[aIdx, bIdx] -= reg;
                ata[bIdx, aIdx] -= reg;
            }
        }

        try
        {
            double[] solX = LinearSolver.Solve(ata, rhsX);
            double[] solY = LinearSolver.Solve(ata, rhsY);
            for (int i = 0; i < interior; i++)
            {
                spline.MoveControlPoint(i + 1, new Vec2d(solX[i], solY[i]));
            }
        }
        catch (InvalidOperationException)
        {
            // Keep chord initialization if degenerate.
        }

        return spline;
    }

    private static double SqDistToSegment(Vec2d pt, Line2d seg)
    {
        ToLineProjector proj = new(seg);
        double p = proj.ProjectionScalar(pt);
        Vec2d closest = p <= 0.0 ? seg.P1 : p >= 1.0 ? seg.P2 : seg.PointAt(p);
        return (pt - closest).SquaredNorm;
    }

    private readonly struct TensionDerivedParams
    {
        public const double t0 = -1.0;
        public const double t1 = 0.0;
        public const double t2 = 1.0;
        public const double t3 = 2.0;

        public readonly double T0p, T1p, T2m, T3m;
        public readonly double Q0, Q1, Q2, Q3;
        public readonly double P0, P1, P2, P3;

        public TensionDerivedParams(double tension1, double tension2)
        {
            double s1 = System.Math.Max(tension1, 0.0);
            double s2 = System.Math.Max(tension2, 0.0);
            T0p = t1 + s1;
            T1p = t2 + s2;
            T2m = t1 - s1;
            T3m = t2 - s2;

            double s1Neg = -0.5 * System.Math.Min(tension1, 0.0);
            double s2Neg = -0.5 * System.Math.Min(tension2, 0.0);
            Q0 = s1Neg;
            Q1 = s2Neg;
            Q2 = s1Neg;
            Q3 = s2Neg;

            P0 = 2.0 * Square(t0 - T0p);
            P1 = 2.0 * Square(t1 - T1p);
            P2 = 2.0 * Square(t2 - T2m);
            P3 = 2.0 * Square(t3 - T3m);
        }

        private static double Square(double v) => v * v;
    }

    private readonly struct GBlendFunc
    {
        private readonly double _c1, _c2, _c3, _c4, _c5;

        public GBlendFunc(double q, double p)
        {
            _c1 = q;
            _c2 = 2.0 * q;
            _c3 = 10.0 - 12.0 * q - p;
            _c4 = 2.0 * p + 14.0 * q - 15.0;
            _c5 = 6.0 - 5.0 * q - p;
        }

        public double Value(double u)
        {
            double u2 = u * u;
            double u3 = u2 * u;
            double u4 = u3 * u;
            double u5 = u4 * u;
            return _c1 * u + _c2 * u2 + _c3 * u3 + _c4 * u4 + _c5 * u5;
        }
    }

    private readonly struct HBlendFunc
    {
        private readonly double _c1, _c2, _c4, _c5;

        public HBlendFunc(double q)
        {
            _c1 = q;
            _c2 = 2.0 * q;
            _c4 = -2.0 * q;
            _c5 = -q;
        }

        public double Value(double u)
        {
            double u2 = u * u;
            double u4 = u2 * u2;
            double u5 = u4 * u;
            return _c1 * u + _c2 * u2 + _c4 * u4 + _c5 * u5;
        }
    }
}
