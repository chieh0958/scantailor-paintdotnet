using System;

namespace ScanTailor.Core.Math;

public readonly record struct Vec2d(double X, double Y)
{
    public static Vec2d Zero => new(0.0, 0.0);

    public double SquaredNorm => X * X + Y * Y;
    public double Norm => System.Math.Sqrt(X * X + Y * Y);

    public double Dot(Vec2d other) => X * other.X + Y * other.Y;
    public double Cross(Vec2d other) => X * other.Y - Y * other.X;

    public Vec2d Normalized()
    {
        double len = Norm;
        return len > 1e-12 ? new Vec2d(X / len, Y / len) : Zero;
    }

    public static Vec2d operator +(Vec2d a, Vec2d b) => new(a.X + b.X, a.Y + b.Y);
    public static Vec2d operator -(Vec2d a, Vec2d b) => new(a.X - b.X, a.Y - b.Y);
    public static Vec2d operator -(Vec2d v) => new(-v.X, -v.Y);
    public static Vec2d operator *(Vec2d v, double s) => new(v.X * s, v.Y * s);
    public static Vec2d operator *(double s, Vec2d v) => new(v.X * s, v.Y * s);
    public static Vec2d operator /(Vec2d v, double s) => new(v.X / s, v.Y / s);
}

public readonly record struct Line2d(Vec2d P1, Vec2d P2)
{
    public Vec2d Vector => P2 - P1;
    public double Length => Vector.Norm;

    public Vec2d PointAt(double t) => P1 + (P2 - P1) * t;

    /// <summary>
    /// Matches Qt's QLineF::normalVector(): same origin P1, perpendicular vector (dy, -dx).
    /// </summary>
    public Line2d NormalVector()
    {
        Vec2d d = P2 - P1;
        return new Line2d(P1, new Vec2d(P1.X + d.Y, P1.Y - d.X));
    }

    /// <summary>
    /// Unbounded line-line intersection matching QLineF::intersect (UnboundedIntersection / BoundedIntersection).
    /// Returns false only if lines are parallel.
    /// </summary>
    public bool TryIntersect(Line2d other, out Vec2d intersection, out bool bounded)
    {
        Vec2d a = P2 - P1;
        Vec2d b = other.P1 - other.P2;
        Vec2d c = P1 - other.P1;

        double denom = a.Y * b.X - a.X * b.Y;
        if (System.Math.Abs(denom) < 1e-12)
        {
            intersection = default;
            bounded = false;
            return false;
        }

        double recip = 1.0 / denom;
        double na = (b.Y * c.X - b.X * c.Y) * recip;
        double nb = (a.X * c.Y - a.Y * c.X) * recip;

        intersection = PointAt(na);
        bounded = na >= 0.0 && na <= 1.0 && nb >= 0.0 && nb <= 1.0;
        return true;
    }

    public static double SidesOfLine(Line2d line, Vec2d p1, Vec2d p2)
    {
        Vec2d normal = new(line.P1.Y - line.P2.Y, line.P2.X - line.P1.X);
        double d1 = normal.Dot(p1 - line.P1);
        double d2 = normal.Dot(p2 - line.P1);
        return d1 * d2;
    }
}

public readonly record struct Rect2d(double Left, double Top, double Width, double Height)
{
    public double Right => Left + Width;
    public double Bottom => Top + Height;
    public bool IsEmpty => Width <= 0.0 || Height <= 0.0;
    public Vec2d Center => new(Left + 0.5 * Width, Top + 0.5 * Height);
}

/// <summary>
/// Port of ScanTailor Advanced's ToLineProjector.
/// </summary>
public readonly struct ToLineProjector
{
    private readonly Vec2d _origin;
    private readonly Vec2d _vec;
    private readonly Vec2d _mat;

    public ToLineProjector(Line2d line)
    {
        _origin = line.P1;
        _vec = line.P2 - line.P1;
        double ata = _vec.Dot(_vec);
        _mat = System.Math.Abs(ata) > double.Epsilon ? _vec / ata : Vec2d.Zero;
    }

    public double ProjectionScalar(Vec2d pt) => _mat.Dot(pt - _origin);

    public Vec2d ProjectionPoint(Vec2d pt) => _origin + _vec * ProjectionScalar(pt);

    public double ProjectionSqDist(Vec2d pt) => (ProjectionPoint(pt) - pt).SquaredNorm;

    public double ProjectionDist(Vec2d pt) => System.Math.Sqrt(ProjectionSqDist(pt));
}

public static class LinearSolver
{
    /// <summary>
    /// Solves A * x = b using Gaussian elimination with partial pivoting (row-major n x n).
    /// </summary>
    public static double[] Solve(double[,] a, double[] b)
    {
        int n = b.Length;
        double[,] m = (double[,])a.Clone();
        double[] rhs = (double[])b.Clone();

        for (int col = 0; col < n; col++)
        {
            int pivot = col;
            double maxVal = System.Math.Abs(m[col, col]);
            for (int row = col + 1; row < n; row++)
            {
                double val = System.Math.Abs(m[row, col]);
                if (val > maxVal)
                {
                    maxVal = val;
                    pivot = row;
                }
            }

            if (maxVal < 1e-13)
            {
                throw new InvalidOperationException("Singular matrix in LinearSolver.");
            }

            if (pivot != col)
            {
                for (int j = col; j < n; j++)
                {
                    (m[col, j], m[pivot, j]) = (m[pivot, j], m[col, j]);
                }
                (rhs[col], rhs[pivot]) = (rhs[pivot], rhs[col]);
            }

            double diag = m[col, col];
            for (int row = col + 1; row < n; row++)
            {
                double factor = m[row, col] / diag;
                m[row, col] = 0.0;
                for (int j = col + 1; j < n; j++)
                {
                    m[row, j] -= factor * m[col, j];
                }
                rhs[row] -= factor * rhs[col];
            }
        }

        double[] x = new double[n];
        for (int row = n - 1; row >= 0; row--)
        {
            double sum = rhs[row];
            for (int j = row + 1; j < n; j++)
            {
                sum -= m[row, j] * x[j];
            }
            x[row] = sum / m[row, row];
        }

        return x;
    }
}

/// <summary>
/// 1D Projective Transform: y = (H0 * x + H1) / (H2 * x + H3).
/// Matches ScanTailor's HomographicTransform&lt;1, double&gt;.
/// </summary>
public readonly struct Homography1D
{
    public readonly double H0, H1, H2, H3;

    public Homography1D(double h0, double h1, double h2, double h3)
    {
        H0 = h0;
        H1 = h1;
        H2 = h2;
        H3 = h3;
    }

    public double Map(double x) => (H0 * x + H1) / (H2 * x + H3);

    public Homography1D Inverse()
    {
        double det = H0 * H3 - H1 * H2;
        if (System.Math.Abs(det) < 1e-14)
        {
            throw new InvalidOperationException("Singular 1D homography.");
        }
        return new Homography1D(H3 / det, -H1 / det, -H2 / det, H0 / det);
    }

    public static Homography1D FromThreePoints(
        (double From, double To) p0,
        (double From, double To) p1,
        (double From, double To) p2)
    {
        Span<(double From, double To)> pairs = stackalloc[] { p0, p1, p2 };
        double[,] a = new double[3, 3];
        double[] b = new double[3];

        for (int i = 0; i < 3; i++)
        {
            double from = pairs[i].From;
            double to = pairs[i].To;
            a[i, 0] = -from;
            a[i, 1] = -1.0;
            a[i, 2] = from * to;
            b[i] = -to;
        }

        double[] h = LinearSolver.Solve(a, b);
        return new Homography1D(h[0], h[1], h[2], 1.0);
    }
}

/// <summary>
/// 2D Projective Transform (row-major 3x3 matrix).
/// Matches ScanTailor's HomographicTransform&lt;2, double&gt;.
/// </summary>
public readonly struct Homography2D
{
    public readonly double M00, M01, M02;
    public readonly double M10, M11, M12;
    public readonly double M20, M21, M22;

    public Homography2D(
        double m00, double m01, double m02,
        double m10, double m11, double m12,
        double m20, double m21, double m22)
    {
        M00 = m00; M01 = m01; M02 = m02;
        M10 = m10; M11 = m11; M12 = m12;
        M20 = m20; M21 = m21; M22 = m22;
    }

    public Vec2d Map(Vec2d pt)
    {
        double w = M20 * pt.X + M21 * pt.Y + M22;
        double x = (M00 * pt.X + M01 * pt.Y + M02) / w;
        double y = (M10 * pt.X + M11 * pt.Y + M12) / w;
        return new Vec2d(x, y);
    }

    public Homography2D Inverse()
    {
        double c00 = M11 * M22 - M12 * M21;
        double c01 = -(M10 * M22 - M12 * M20);
        double c02 = M10 * M21 - M11 * M20;

        double c10 = -(M01 * M22 - M02 * M21);
        double c11 = M00 * M22 - M02 * M20;
        double c12 = -(M00 * M21 - M01 * M20);

        double c20 = M01 * M12 - M02 * M11;
        double c21 = -(M00 * M12 - M02 * M10);
        double c22 = M00 * M11 - M01 * M10;

        double det = M00 * c00 + M01 * c01 + M02 * c02;
        if (System.Math.Abs(det) < 1e-14)
        {
            throw new InvalidOperationException("Singular 2D homography.");
        }

        double invDet = 1.0 / det;
        return new Homography2D(
            c00 * invDet, c10 * invDet, c20 * invDet,
            c01 * invDet, c11 * invDet, c21 * invDet,
            c02 * invDet, c12 * invDet, c22 * invDet);
    }

    public static Homography2D FromFourPoints(
        (Vec2d From, Vec2d To) p0,
        (Vec2d From, Vec2d To) p1,
        (Vec2d From, Vec2d To) p2,
        (Vec2d From, Vec2d To) p3)
    {
        Span<(Vec2d From, Vec2d To)> pairs = stackalloc[] { p0, p1, p2, p3 };
        double[,] a = new double[8, 8];
        double[] b = new double[8];

        for (int i = 0; i < 4; i++)
        {
            Vec2d from = pairs[i].From;
            Vec2d to = pairs[i].To;
            int r0 = i * 2;
            int r1 = r0 + 1;

            a[r0, 0] = -from.X;
            a[r0, 1] = -from.Y;
            a[r0, 2] = -1.0;
            a[r0, 6] = to.X * from.X;
            a[r0, 7] = to.X * from.Y;
            b[r0] = -to.X;

            a[r1, 3] = -from.X;
            a[r1, 4] = -from.Y;
            a[r1, 5] = -1.0;
            a[r1, 6] = to.Y * from.X;
            a[r1, 7] = to.Y * from.Y;
            b[r1] = -to.Y;
        }

        double[] h = LinearSolver.Solve(a, b);
        return new Homography2D(
            h[0], h[1], h[2],
            h[3], h[4], h[5],
            h[6], h[7], 1.0);
    }
}
