using System;
using System.Collections.Generic;

namespace ScanTailor.Core.Math;

/// <summary>
/// Port of ScanTailor Advanced's ArcLengthMapper.
/// Maps between planar X coordinates and 3D cylindrical surface arc length.
/// </summary>
public sealed class ArcLengthMapper
{
    public sealed class Hint
    {
        internal int LastSegment;
        internal int Direction = 1;

        internal void Update(int newSegment)
        {
            Direction = newSegment < LastSegment ? -1 : 1;
            LastSegment = newSegment;
        }
    }

    private record struct Sample(double X, double ArcLen);

    private readonly List<Sample> _samples = new();
    private double _prevFx;

    public void AddSample(double x, double fx)
    {
        double arcLen = 0.0;
        if (_samples.Count > 0)
        {
            double dx = x - _samples[^1].X;
            double dy = fx - _prevFx;
            arcLen = _samples[^1].ArcLen + System.Math.Sqrt(dx * dx + dy * dy);
        }

        _samples.Add(new Sample(x, arcLen));
        _prevFx = fx;
    }

    public double TotalArcLength => _samples.Count < 2 ? 0.0 : _samples[^1].ArcLen;

    public void NormalizeRange(double totalArcLen)
    {
        if (_samples.Count <= 1 || System.Math.Abs(_samples[^1].ArcLen) < 1e-12)
        {
            return;
        }

        double scale = totalArcLen / _samples[^1].ArcLen;
        for (int i = 0; i < _samples.Count; i++)
        {
            _samples[i] = _samples[i] with { ArcLen = _samples[i].ArcLen * scale };
        }
    }

    public double ArcLenToX(double arcLen, Hint hint)
    {
        if (_samples.Count == 0) return 0.0;
        if (_samples.Count == 1) return _samples[0].X;

        if (arcLen < 0.0)
        {
            hint.Update(0);
            return InterpolateArcLen(arcLen, 0);
        }
        if (arcLen > _samples[^1].ArcLen)
        {
            hint.Update(_samples.Count - 2);
            return InterpolateArcLen(arcLen, hint.LastSegment);
        }

        if (CheckSegmentForArcLen(arcLen, hint.LastSegment))
        {
            return InterpolateArcLen(arcLen, hint.LastSegment);
        }
        if (CheckSegmentForArcLen(arcLen, hint.LastSegment + hint.Direction))
        {
            hint.Update(hint.LastSegment + hint.Direction);
            return InterpolateArcLen(arcLen, hint.LastSegment);
        }
        if (CheckSegmentForArcLen(arcLen, hint.LastSegment - hint.Direction))
        {
            hint.Update(hint.LastSegment - hint.Direction);
            return InterpolateArcLen(arcLen, hint.LastSegment);
        }

        int leftIdx = 0;
        int rightIdx = _samples.Count - 1;
        double leftArcLen = _samples[leftIdx].ArcLen;
        while (leftIdx + 1 < rightIdx)
        {
            int midIdx = (leftIdx + rightIdx) >> 1;
            double midArcLen = _samples[midIdx].ArcLen;
            if ((arcLen - midArcLen) * (arcLen - leftArcLen) <= 0.0)
            {
                rightIdx = midIdx;
            }
            else
            {
                leftIdx = midIdx;
                leftArcLen = midArcLen;
            }
        }

        hint.Update(leftIdx);
        return InterpolateArcLen(arcLen, leftIdx);
    }

    public double XToArcLen(double x, Hint hint)
    {
        if (_samples.Count == 0) return 0.0;
        if (_samples.Count == 1) return _samples[0].ArcLen;

        if (x < _samples[0].X)
        {
            hint.Update(0);
            return InterpolateX(x, 0);
        }
        if (x > _samples[^1].X)
        {
            hint.Update(_samples.Count - 2);
            return InterpolateX(x, hint.LastSegment);
        }

        if (CheckSegmentForX(x, hint.LastSegment))
        {
            return InterpolateX(x, hint.LastSegment);
        }
        if (CheckSegmentForX(x, hint.LastSegment + hint.Direction))
        {
            hint.Update(hint.LastSegment + hint.Direction);
            return InterpolateX(x, hint.LastSegment);
        }
        if (CheckSegmentForX(x, hint.LastSegment - hint.Direction))
        {
            hint.Update(hint.LastSegment - hint.Direction);
            return InterpolateX(x, hint.LastSegment);
        }

        int leftIdx = 0;
        int rightIdx = _samples.Count - 1;
        double leftX = _samples[leftIdx].X;
        while (leftIdx + 1 < rightIdx)
        {
            int midIdx = (leftIdx + rightIdx) >> 1;
            double midX = _samples[midIdx].X;
            if ((x - midX) * (x - leftX) <= 0.0)
            {
                rightIdx = midIdx;
            }
            else
            {
                leftIdx = midIdx;
                leftX = midX;
            }
        }

        hint.Update(leftIdx);
        return InterpolateX(x, leftIdx);
    }

    private bool CheckSegmentForArcLen(double arcLen, int seg)
    {
        if (seg < 0 || seg >= _samples.Count - 1) return false;
        return (arcLen - _samples[seg].ArcLen) * (arcLen - _samples[seg + 1].ArcLen) <= 0.0;
    }

    private bool CheckSegmentForX(double x, int seg)
    {
        if (seg < 0 || seg >= _samples.Count - 1) return false;
        return (x - _samples[seg].X) * (x - _samples[seg + 1].X) <= 0.0;
    }

    private double InterpolateArcLen(double arcLen, int seg)
    {
        double x0 = _samples[seg].X;
        double a0 = _samples[seg].ArcLen;
        double x1 = _samples[seg + 1].X;
        double a1 = _samples[seg + 1].ArcLen;
        double da = a1 - a0;
        return System.Math.Abs(da) < 1e-12 ? x0 : x0 + (arcLen - a0) * (x1 - x0) / da;
    }

    private double InterpolateX(double x, int seg)
    {
        double x0 = _samples[seg].X;
        double a0 = _samples[seg].ArcLen;
        double x1 = _samples[seg + 1].X;
        double a1 = _samples[seg + 1].ArcLen;
        double dx = x1 - x0;
        return System.Math.Abs(dx) < 1e-12 ? a0 : a0 + (a1 - a0) * (x - x0) / dx;
    }
}

/// <summary>
/// Port of ScanTailor Advanced's PolylineIntersector.
/// </summary>
public sealed class PolylineIntersector
{
    public sealed class Hint
    {
        internal int LastSegment;
        internal int Direction = 1;

        internal void Update(int newSegment)
        {
            Direction = newSegment < LastSegment ? -1 : 1;
            LastSegment = newSegment;
        }
    }

    private readonly IReadOnlyList<Vec2d> _polyline;
    private readonly int _numSegments;

    public PolylineIntersector(IReadOnlyList<Vec2d> polyline)
    {
        _polyline = polyline;
        _numSegments = System.Math.Max(0, polyline.Count - 1);
    }

    public Vec2d Intersect(Line2d line, Hint hint)
    {
        if (_polyline.Count == 0) return Vec2d.Zero;
        if (_numSegments == 0) return _polyline[0];

        Line2d normal = line.NormalVector();

        if (IntersectsSegment(normal, hint.LastSegment))
        {
            return IntersectWithSegment(line, hint.LastSegment);
        }

        int segment = hint.LastSegment + hint.Direction;
        if (IntersectsSegment(normal, segment))
        {
            hint.Update(segment);
            return IntersectWithSegment(line, segment);
        }

        segment = hint.LastSegment - hint.Direction;
        if (IntersectsSegment(normal, segment))
        {
            hint.Update(segment);
            return IntersectWithSegment(line, segment);
        }

        if (TryIntersectingOutsideOfPolyline(line, out Vec2d outsideIntersection, hint))
        {
            return outsideIntersection;
        }

        Vec2d origin = normal.P1;
        Vec2d nv = normal.P2 - normal.P1;
        int leftIdx = 0;
        int rightIdx = _polyline.Count - 1;
        double leftDot = nv.Dot(_polyline[leftIdx] - origin);

        while (leftIdx + 1 < rightIdx)
        {
            int midIdx = (leftIdx + rightIdx) >> 1;
            double midDot = nv.Dot(_polyline[midIdx] - origin);
            if (midDot * leftDot <= 0.0)
            {
                rightIdx = midIdx;
            }
            else
            {
                leftIdx = midIdx;
                leftDot = midDot;
            }
        }

        hint.Update(leftIdx);
        return IntersectWithSegment(line, leftIdx);
    }

    private bool IntersectsSegment(Line2d normal, int segment)
    {
        if (segment < 0 || segment >= _numSegments) return false;
        Vec2d v1 = normal.P2 - normal.P1;
        Vec2d v2 = _polyline[segment] - normal.P1;
        Vec2d v3 = _polyline[segment + 1] - normal.P1;
        return v1.Dot(v2) * v1.Dot(v3) <= 0.0;
    }

    private Vec2d IntersectWithSegment(Line2d line, int segment)
    {
        Line2d segLine = new(_polyline[segment], _polyline[segment + 1]);
        if (!line.TryIntersect(segLine, out Vec2d intersection, out _))
        {
            return segLine.PointAt(0.5);
        }
        return intersection;
    }

    private bool TryIntersectingOutsideOfPolyline(Line2d line, out Vec2d intersection, Hint hint)
    {
        Line2d normal = line.NormalVector();
        Vec2d origin = normal.P1;
        Vec2d nv = normal.P2 - normal.P1;

        double frontDot = nv.Dot(_polyline[0] - origin);
        double backDot = nv.Dot(_polyline[^1] - origin);
        if (frontDot * backDot <= 0.0)
        {
            intersection = default;
            return false;
        }

        ToLineProjector proj = new(line);
        if (System.Math.Abs(frontDot) < System.Math.Abs(backDot))
        {
            hint.Update(-1);
            intersection = proj.ProjectionPoint(_polyline[0]);
        }
        else
        {
            hint.Update(_numSegments);
            intersection = proj.ProjectionPoint(_polyline[^1]);
        }
        return true;
    }
}
