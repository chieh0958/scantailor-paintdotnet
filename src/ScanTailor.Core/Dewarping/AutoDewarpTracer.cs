using System;
using System.Collections.Generic;
using System.Linq;
using ScanTailor.Core.ImageProc;
using ScanTailor.Core.Math;

namespace ScanTailor.Core.Dewarping;

/// <summary>
/// Port of ScanTailor Advanced's automatic distortion model builder:
/// - Auto mode: Wolf adaptive binarization -> vertical content bounds -> curved text-line tracing
///   (second directional derivative / column-strip ridge linking) -> XSpline extension -> RANSAC best top/bottom model selection!
/// - Marginal mode: Top &amp; bottom physical page edge tracing against dark scanner background (TopBottomEdgeTracer style)!
/// </summary>
public static class AutoDewarpTracer
{
    private sealed record CandidateCurve(
        List<Vec2d> TrimmedPolyline,
        XSpline ExtendedSpline,
        List<Vec2d> ExtendedPolyline,
        double OrderY);

    public static DistortionModel BuildAutoModel(BgraImage src, DewarpingMode mode, double depthPerception = 2.0)
    {
        if (mode == DewarpingMode.Marginal)
        {
            DistortionModel? marginal = TryTraceMarginalPageEdges(src);
            if (marginal != null && marginal.IsValid())
            {
                return marginal;
            }
        }

        DistortionModel? textModel = TryBuildFromTextLines(src, depthPerception);
        if (textModel != null && textModel.IsValid())
        {
            return textModel;
        }

        if (mode == DewarpingMode.Auto)
        {
            DistortionModel? fallbackMarginal = TryTraceMarginalPageEdges(src);
            if (fallbackMarginal != null && fallbackMarginal.IsValid())
            {
                return fallbackMarginal;
            }
        }

        return DistortionModel.CreateDefault(src.Width, src.Height, mode);
    }

    private static DistortionModel? TryBuildFromTextLines(BgraImage src, double depthPerception)
    {
        GrayImage fullGray = src.ToGrayscale();
        // Work at ~1000-1400px working resolution (equivalent to ScanTailor's 200 DPI downscale)
        GrayImage workGray = fullGray.DownscaleToMaxDimension(1200);
        int w = workGray.Width;
        int h = workGray.Height;
        if (w < 40 || h < 40)
        {
            return null;
        }

        double scaleToOrigX = (double)src.Width / w;
        double scaleToOrigY = (double)src.Height / h;

        BinaryImage wolfBin = workGray.ToBinaryWolf(31, 0.28);

        // 1. Detect left & right content bounds (robust percentile + RANSAC vertical line envelope)
        if (!DetectVerticalContentBounds(wolfBin, out Line2d leftBound, out Line2d rightBound, out int contentTop, out int contentBottom))
        {
            return null;
        }

        // 2. Trace curved horizontal text lines across vertical strips
        List<List<Vec2d>> tracedPolylines = TraceCurvedTextLines(workGray, wolfBin, leftBound, rightBound, contentTop, contentBottom);
        if (tracedPolylines.Count < 2)
        {
            return null;
        }

        // Scale bounds and polylines back to original image coordinates
        Line2d origLeftBound = ScaleLine(leftBound, scaleToOrigX, scaleToOrigY);
        Line2d origRightBound = ScaleLine(rightBound, scaleToOrigX, scaleToOrigY);

        List<CandidateCurve> candidates = new();
        foreach (List<Vec2d> poly in tracedPolylines)
        {
            List<Vec2d> origPoly = poly.Select(p => new Vec2d(p.X * scaleToOrigX, p.Y * scaleToOrigY)).ToList();
            CandidateCurve? cand = FitAndExtendToBounds(origPoly, origLeftBound, origRightBound);
            if (cand != null)
            {
                candidates.Add(cand);
            }
        }

        if (candidates.Count < 2)
        {
            return null;
        }

        candidates.Sort((a, b) => a.OrderY.CompareTo(b.OrderY));

        // 3. RANSAC assessment matching DistortionModelBuilder::RansacAlgo::buildAndAssessModel:
        // Pick the (top, bottom) curve pair whose CylindricalSurfaceDewarper straightens ALL traced text lines with minimum linear regression residual!
        CandidateCurve? bestTop = null;
        CandidateCurve? bestBottom = null;
        double bestError = double.MaxValue;

        int n = candidates.Count;
        int topTry = System.Math.Min(4, n);
        int botStart = System.Math.Max(0, n - 4);

        void AssessPair(int i, int j)
        {
            if (i >= j) return;
            CandidateCurve topC = candidates[i];
            CandidateCurve botC = candidates[j];
            if (botC.OrderY - topC.OrderY < src.Height * 0.12)
            {
                return;
            }

            DistortionModel testModel = new()
            {
                TopCurve = new Curve(topC.ExtendedSpline),
                BottomCurve = new Curve(botC.ExtendedSpline)
            };
            if (!testModel.IsValid())
            {
                return;
            }

            try
            {
                CylindricalSurfaceDewarper dewarper = new(
                    testModel.TopCurve.Polyline,
                    testModel.BottomCurve.Polyline,
                    depthPerception);

                double totalErr = 0.0;
                foreach (CandidateCurve c in candidates)
                {
                    totalErr += ComputeDewarpedLineStraightnessError(dewarper, c.TrimmedPolyline);
                }

                if (totalErr < bestError)
                {
                    bestError = totalErr;
                    bestTop = topC;
                    bestBottom = botC;
                }
            }
            catch
            {
                // Ignore degenerate homography pairs
            }
        }

        for (int i = 0; i < topTry; i++)
        {
            for (int j = botStart; j < n; j++)
            {
                AssessPair(i, j);
            }
        }

        Random rng = new(0);
        for (int r = 0; r < 12; r++)
        {
            int i = rng.Next(n);
            int j = rng.Next(n);
            if (i > j) (i, j) = (j, i);
            AssessPair(i, j);
        }

        if (bestTop == null || bestBottom == null)
        {
            return null;
        }

        // Extrapolate top and bottom curves vertically to encompass the full detected vertical content bounds
        // while preserving the cylindrical perspective curvature!
        double minContentY = contentTop * scaleToOrigY;
        double maxContentY = contentBottom * scaleToOrigY;
        XSpline finalTop = ExtrapolateCurveToVerticalEdge(bestTop.ExtendedSpline, bestBottom.ExtendedSpline, minContentY, isTop: true, src.Height);
        XSpline finalBottom = ExtrapolateCurveToVerticalEdge(bestTop.ExtendedSpline, bestBottom.ExtendedSpline, maxContentY, isTop: false, src.Height);

        DistortionModel finalModel = new()
        {
            TopCurve = new Curve(finalTop),
            BottomCurve = new Curve(finalBottom)
        };

        return finalModel.IsValid() ? finalModel : new DistortionModel
        {
            TopCurve = new Curve(bestTop.ExtendedSpline),
            BottomCurve = new Curve(bestBottom.ExtendedSpline)
        };
    }

    private static bool DetectVerticalContentBounds(
        BinaryImage bin,
        out Line2d leftBound,
        out Line2d rightBound,
        out int contentTop,
        out int contentBottom)
    {
        int w = bin.Width;
        int h = bin.Height;
        int borderMarginX = System.Math.Max(2, w / 50);
        int borderMarginY = System.Math.Max(2, h / 50);

        List<Vec2d> leftPts = new();
        List<Vec2d> rightPts = new();
        int minY = h;
        int maxY = 0;

        int stripH = System.Math.Max(4, h / 60);
        for (int y0 = borderMarginY; y0 < h - borderMarginY; y0 += stripH)
        {
            int y1 = System.Math.Min(h - borderMarginY, y0 + stripH);
            int firstX = -1;
            int lastX = -1;

            for (int x = borderMarginX; x < w - borderMarginX; x++)
            {
                int blackInCol = 0;
                for (int y = y0; y < y1; y++)
                {
                    if (bin.GetPixel(x, y)) blackInCol++;
                }
                if (blackInCol >= 2)
                {
                    if (firstX < 0) firstX = x;
                    lastX = x;
                }
            }

            if (firstX >= 0 && lastX - firstX > w * 0.15)
            {
                double midY = 0.5 * (y0 + y1);
                leftPts.Add(new Vec2d(firstX, midY));
                rightPts.Add(new Vec2d(lastX, midY));
                if (y0 < minY) minY = y0;
                if (y1 > maxY) maxY = y1;
            }
        }

        if (leftPts.Count < 3 || rightPts.Count < 3)
        {
            double mx = w * 0.05;
            leftBound = new Line2d(new Vec2d(mx, 0), new Vec2d(mx, h));
            rightBound = new Line2d(new Vec2d(w - mx, 0), new Vec2d(w - mx, h));
            contentTop = (int)(h * 0.05);
            contentBottom = (int)(h * 0.95);
            return false;
        }

        contentTop = System.Math.Max(2, minY - stripH);
        contentBottom = System.Math.Min(h - 2, maxY + stripH);

        leftBound = FitRobustVerticalEdgeLine(leftPts, h, isLeft: true, marginPad: -System.Math.Max(3.0, w * 0.01));
        rightBound = FitRobustVerticalEdgeLine(rightPts, h, isLeft: false, marginPad: System.Math.Max(3.0, w * 0.01));
        return true;
    }

    private static Line2d FitRobustVerticalEdgeLine(List<Vec2d> pts, int height, bool isLeft, double marginPad)
    {
        // Fit x = a * y + b using RANSAC favoring outer envelope (smaller x for left margin, larger x for right margin)
        double bestScore = double.NegativeInfinity;
        double bestA = 0.0;
        double bestB = pts[0].X;
        double tol = System.Math.Max(4.0, height * 0.012);

        for (int i = 0; i < pts.Count; i++)
        {
            for (int j = i + 1; j < pts.Count; j++)
            {
                double dy = pts[j].Y - pts[i].Y;
                if (System.Math.Abs(dy) < height * 0.15) continue;
                double a = (pts[j].X - pts[i].X) / dy;
                if (System.Math.Abs(a) > 0.35) continue; // Vertical bound shouldn't tilt > ~20°
                double b = pts[i].X - a * pts[i].Y;

                double score = 0.0;
                foreach (Vec2d p in pts)
                {
                    double predX = a * p.Y + b;
                    double diff = p.X - predX;
                    if (System.Math.Abs(diff) <= tol)
                    {
                        score += 2.0 - System.Math.Abs(diff) / tol;
                    }
                    else if ((isLeft && diff < -tol) || (!isLeft && diff > tol))
                    {
                        // Penalize cutting into text!
                        score -= 1.5;
                    }
                }

                if (score > bestScore)
                {
                    bestScore = score;
                    bestA = a;
                    bestB = b;
                }
            }
        }

        if (double.IsNegativeInfinity(bestScore))
        {
            List<double> xs = pts.Select(p => p.X).OrderBy(x => x).ToList();
            bestA = 0.0;
            bestB = isLeft ? xs[xs.Count / 10] : xs[xs.Count * 9 / 10];
        }

        bestB += marginPad;
        return new Line2d(new Vec2d(bestA * 0.0 + bestB, 0.0), new Vec2d(bestA * height + bestB, height));
    }

    private static List<List<Vec2d>> TraceCurvedTextLines(
        GrayImage gray,
        BinaryImage bin,
        Line2d leftBound,
        Line2d rightBound,
        int contentTop,
        int contentBottom)
    {
        int w = gray.Width;
        int h = gray.Height;

        double leftXMid = leftBound.PointAt(0.5).X;
        double rightXMid = rightBound.PointAt(0.5).X;
        int xMin = System.Math.Clamp((int)System.Math.Floor(System.Math.Min(leftBound.P1.X, leftBound.P2.X)), 2, w - 3);
        int xMax = System.Math.Clamp((int)System.Math.Ceiling(System.Math.Max(rightBound.P1.X, rightBound.P2.X)), xMin + 10, w - 2);

        int spanW = xMax - xMin;
        int numSlices = System.Math.Clamp(spanW / 24, 14, 36);
        double sliceStep = (double)spanW / numSlices;

        // Compute horizontal ink density profile in each vertical slice, smoothed vertically to merge characters into text-line bands
        double[][] sliceProfiles = new double[numSlices][];
        double[] sliceCentersX = new double[numSlices];
        List<double>[] slicePeaksY = new List<double>[numSlices];

        for (int s = 0; s < numSlices; s++)
        {
            int sx0 = System.Math.Clamp((int)System.Math.Round(xMin + s * sliceStep), 1, w - 2);
            int sx1 = System.Math.Clamp((int)System.Math.Round(xMin + (s + 1) * sliceStep), sx0 + 1, w - 1);
            sliceCentersX[s] = 0.5 * (sx0 + sx1);

            double[] raw = new double[h];
            for (int y = contentTop; y <= contentBottom; y++)
            {
                double darkSum = 0.0;
                for (int x = sx0; x < sx1; x++)
                {
                    // Combine binary foreground weight + continuous darkness gradient
                    darkSum += (bin.GetPixel(x, y) ? 1.0 : 0.0) + (255 - gray[x, y]) / 255.0 * 0.5;
                }
                raw[y] = darkSum / (sx1 - sx0);
            }

            // Smooth vertically with radius 2 to get clean text-line baseline/center peaks
            double[] smooth = new double[h];
            for (int y = contentTop + 2; y <= contentBottom - 2; y++)
            {
                smooth[y] = 0.1 * raw[y - 2] + 0.2 * raw[y - 1] + 0.4 * raw[y] + 0.2 * raw[y + 1] + 0.1 * raw[y + 2];
            }
            sliceProfiles[s] = smooth;

            // Find local maxima representing text lines in this slice
            double maxVal = 0.0;
            for (int y = contentTop; y <= contentBottom; y++)
            {
                if (smooth[y] > maxVal) maxVal = smooth[y];
            }

            List<double> peaks = new();
            double thresh = System.Math.Max(0.08, maxVal * 0.22);
            int minPeakDist = System.Math.Max(5, h / 120);

            for (int y = contentTop + 2; y <= contentBottom - 2; y++)
            {
                if (smooth[y] >= thresh &&
                    smooth[y] >= smooth[y - 1] && smooth[y] > smooth[y + 1] &&
                    smooth[y] >= smooth[y - 2] && smooth[y] >= smooth[y + 2])
                {
                    // Parabolic subpixel peak interpolation
                    double denom = smooth[y - 1] - 2.0 * smooth[y] + smooth[y + 1];
                    double offset = System.Math.Abs(denom) > 1e-6
                        ? 0.5 * (smooth[y - 1] - smooth[y + 1]) / denom
                        : 0.0;
                    double subY = y + System.Math.Clamp(offset, -0.5, 0.5);

                    if (peaks.Count == 0 || subY - peaks[^1] >= minPeakDist)
                    {
                        peaks.Add(subY);
                    }
                    else if (smooth[y] > smooth[(int)System.Math.Round(peaks[^1])])
                    {
                        peaks[^1] = subY;
                    }
                }
            }
            slicePeaksY[s] = peaks;
        }

        // Seed from middle slices (like TextLineTracer::findMidLineSeeds) and trace both left and right!
        int midSlice = numSlices / 2;
        List<List<Vec2d>> polylines = new();
        double maxJumpY = System.Math.Max(6.0, sliceStep * 0.55);

        foreach (int seedSlice in new[] { midSlice, System.Math.Max(0, midSlice - 3), System.Math.Min(numSlices - 1, midSlice + 3) })
        {
            foreach (double seedY in slicePeaksY[seedSlice])
            {
                List<Vec2d> leftChain = TraceSide(sliceCentersX, slicePeaksY, seedSlice, seedY, dir: -1, maxJumpY);
                List<Vec2d> rightChain = TraceSide(sliceCentersX, slicePeaksY, seedSlice, seedY, dir: +1, maxJumpY);

                leftChain.Reverse();
                List<Vec2d> full = new(leftChain.Count + 1 + rightChain.Count);
                full.AddRange(leftChain);
                full.Add(new Vec2d(sliceCentersX[seedSlice], seedY));
                full.AddRange(rightChain);

                // Must span at least 45% of content width and have consistent curvature (no S-shape jumps)
                if (full.Count >= System.Math.Max(5, numSlices / 3) &&
                    (full[^1].X - full[0].X) >= (rightXMid - leftXMid) * 0.45 &&
                    IsCurvatureConsistent(full))
                {
                    polylines.Add(full);
                }
            }
            if (polylines.Count >= 12) break;
        }

        return polylines;
    }

    private static List<Vec2d> TraceSide(
        double[] sliceCentersX,
        List<double>[] slicePeaksY,
        int startSlice,
        double startY,
        int dir,
        double maxJumpY)
    {
        List<Vec2d> pts = new();
        double curY = startY;
        double slope = 0.0;
        double prevX = sliceCentersX[startSlice];
        int gapCount = 0;

        for (int s = startSlice + dir; s >= 0 && s < sliceCentersX.Length; s += dir)
        {
            double dx = sliceCentersX[s] - prevX;
            double predictedY = curY + slope * dx;

            double bestDist = double.MaxValue;
            double bestPeak = double.NaN;
            foreach (double py in slicePeaksY[s])
            {
                double d = System.Math.Abs(py - predictedY);
                if (d < bestDist)
                {
                    bestDist = d;
                    bestPeak = py;
                }
            }

            if (bestDist <= maxJumpY * (1.0 + 0.35 * gapCount))
            {
                double instantSlope = (bestPeak - curY) / dx;
                slope = 0.55 * slope + 0.45 * instantSlope;
                curY = bestPeak;
                prevX = sliceCentersX[s];
                pts.Add(new Vec2d(prevX, curY));
                gapCount = 0;
            }
            else
            {
                gapCount++;
                if (gapCount > 2) break;
            }
        }

        return pts;
    }

    /// <summary>
    /// Rejects curves with conflicting inflection / sharp kinks (port of TextLineTracer::isCurvatureConsistent).
    /// </summary>
    private static bool IsCurvatureConsistent(List<Vec2d> poly)
    {
        if (poly.Count < 3) return poly.Count == 2;

        // Fit quadratic y = a*x^2 + b*x + c and check max residual vs line height
        double x0 = poly[0].X;
        double scaleX = System.Math.Max(1.0, poly[^1].X - x0);
        double[,] ata = new double[3, 3];
        double[] atb = new double[3];

        Span<double> row = stackalloc double[3];
        foreach (Vec2d p in poly)
        {
            double u = (p.X - x0) / scaleX;
            double u2 = u * u;
            row[0] = u2;
            row[1] = u;
            row[2] = 1.0;
            for (int r = 0; r < 3; r++)
            {
                atb[r] += row[r] * p.Y;
                for (int c = 0; c < 3; c++)
                {
                    ata[r, c] += row[r] * row[c];
                }
            }
        }

        try
        {
            double[] coeff = LinearSolver.Solve(ata, atb);
            double sumAbsErr = 0.0;
            double maxErr = 0.0;
            foreach (Vec2d p in poly)
            {
                double u = (p.X - x0) / scaleX;
                double pred = coeff[0] * u * u + coeff[1] * u + coeff[2];
                double err = System.Math.Abs(p.Y - pred);
                sumAbsErr += err;
                if (err > maxErr) maxErr = err;
            }

            double meanErr = sumAbsErr / poly.Count;
            return meanErr <= scaleX * 0.012 && maxErr <= scaleX * 0.03;
        }
        catch
        {
            return false;
        }
    }

    private static CandidateCurve? FitAndExtendToBounds(List<Vec2d> polyline, Line2d leftBound, Line2d rightBound)
    {
        if (polyline.Count < 2) return null;
        if (polyline[0].X > polyline[^1].X)
        {
            polyline.Reverse();
        }

        // Extend endpoints smoothly to intersect leftBound and rightBound using local endpoint tangent
        List<Vec2d> extendedPts = new(polyline.Count + 2);

        int tangentSpan = System.Math.Min(3, polyline.Count - 1);
        Line2d leftTangent = new(polyline[0], polyline[tangentSpan]);
        if (leftBound.TryIntersect(leftTangent, out Vec2d leftHit, out _) && leftHit.X <= polyline[0].X + 5.0)
        {
            extendedPts.Add(leftHit);
        }

        for (int i = 0; i < polyline.Count; i++)
        {
            if (extendedPts.Count == 0 || polyline[i].X > extendedPts[^1].X + 1.0)
            {
                extendedPts.Add(polyline[i]);
            }
        }

        Line2d rightTangent = new(polyline[polyline.Count - 1 - tangentSpan], polyline[^1]);
        if (rightBound.TryIntersect(rightTangent, out Vec2d rightHit, out _) && rightHit.X >= extendedPts[^1].X - 5.0)
        {
            if ((rightHit - extendedPts[^1]).SquaredNorm < 1.0)
            {
                extendedPts[^1] = rightHit;
            }
            else
            {
                extendedPts.Add(rightHit);
            }
        }

        if (extendedPts.Count < 2) return null;

        XSpline spline = XSpline.FitFromPolyline(extendedPts, numControlPoints: 5, regWeight: 2e-3);
        if (Curve.SplineHasLoops(spline))
        {
            return null;
        }

        double avgY = polyline.Average(p => p.Y);
        return new CandidateCurve(polyline, spline, spline.ToPolyline(), avgY);
    }

    private static double ComputeDewarpedLineStraightnessError(CylindricalSurfaceDewarper dewarper, List<Vec2d> polyline)
    {
        int n = polyline.Count;
        if (n < 3) return 0.0;

        double sumX = 0, sumY = 0, sumXX = 0, sumXY = 0;
        Span<Vec2d> dewarped = n <= 64 ? stackalloc Vec2d[n] : new Vec2d[n];

        for (int i = 0; i < n; i++)
        {
            Vec2d dp = dewarper.MapToDewarpedSpace(polyline[i]);
            dewarped[i] = dp;
            sumX += dp.X;
            sumY += dp.Y;
            sumXX += dp.X * dp.X;
            sumXY += dp.X * dp.Y;
        }

        double denom = n * sumXX - sumX * sumX;
        if (System.Math.Abs(denom) < 1e-12)
        {
            return 1000.0;
        }

        double a = (n * sumXY - sumX * sumY) / denom;
        double b = (sumY - a * sumX) / n;

        double sumAbsErr = 0.0;
        for (int i = 0; i < n; i++)
        {
            sumAbsErr += System.Math.Abs(dewarped[i].Y - (a * dewarped[i].X + b));
        }

        // Also include mild penalty for residual tilt |a| so horizontal text lines become horizontal
        return sumAbsErr / n + 0.15 * System.Math.Abs(a);
    }

    private static XSpline ExtrapolateCurveToVerticalEdge(
        XSpline topSpline,
        XSpline bottomSpline,
        double targetEdgeY,
        bool isTop,
        int imageHeight)
    {
        int n = topSpline.NumControlPoints;
        if (n != bottomSpline.NumControlPoints || n < 2)
        {
            return isTop ? topSpline.Clone() : bottomSpline.Clone();
        }

        double topMeanY = 0, botMeanY = 0;
        for (int i = 0; i < n; i++)
        {
            topMeanY += topSpline.ControlPointPosition(i).Y;
            botMeanY += bottomSpline.ControlPointPosition(i).Y;
        }
        topMeanY /= n;
        botMeanY /= n;
        double spanY = botMeanY - topMeanY;
        if (spanY < 20.0)
        {
            return isTop ? topSpline.Clone() : bottomSpline.Clone();
        }

        // Parameter alpha: 0 = topSpline, 1 = bottomSpline
        double alpha = isTop
            ? System.Math.Clamp((targetEdgeY - topMeanY) / spanY, -0.35, 0.0)
            : System.Math.Clamp((targetEdgeY - topMeanY) / spanY, 1.0, 1.35);

        XSpline result = new();
        for (int i = 0; i < n; i++)
        {
            Vec2d pTop = topSpline.ControlPointPosition(i);
            Vec2d pBot = bottomSpline.ControlPointPosition(i);
            Vec2d p = pTop + (pBot - pTop) * alpha;
            p = new Vec2d(p.X, System.Math.Clamp(p.Y, 2.0, imageHeight - 3.0));
            double tension = (i == 0 || i == n - 1) ? 0.0 : 1.0;
            result.AppendControlPoint(p, tension);
        }

        return Curve.SplineHasLoops(result)
            ? (isTop ? topSpline.Clone() : bottomSpline.Clone())
            : result;
    }

    /// <summary>
    /// Marginal mode: traces physical top &amp; bottom bright paper edges against darker scanner background
    /// (ScanTailor Advanced's Marginal dewarping / TopBottomEdgeTracer).
    /// </summary>
    private static DistortionModel? TryTraceMarginalPageEdges(BgraImage src)
    {
        GrayImage gray = src.ToGrayscale();
        GrayImage work = gray.DownscaleToMaxDimension(1000);
        int w = work.Width;
        int h = work.Height;
        if (w < 40 || h < 40) return null;

        byte otsu = work.ComputeOtsuThreshold();
        int marginX = System.Math.Max(4, (int)(w * 0.05));
        int numCols = 32;

        List<Vec2d> topPts = new();
        List<Vec2d> botPts = new();

        for (int c = 0; c < numCols; c++)
        {
            int x = marginX + c * (w - 2 * marginX) / (numCols - 1);

            // Find top transition from dark background (< otsu) to bright paper (> otsu)
            int topY = -1;
            for (int y = 2; y < h / 2; y++)
            {
                if (work[x, y] > otsu && work[x, System.Math.Min(h - 1, y + 3)] > otsu)
                {
                    topY = y;
                    break;
                }
            }

            int botY = -1;
            for (int y = h - 3; y > h / 2; y--)
            {
                if (work[x, y] > otsu && work[x, System.Math.Max(0, y - 3)] > otsu)
                {
                    botY = y;
                    break;
                }
            }

            if (topY > 3 && topY < h * 0.4)
            {
                topPts.Add(new Vec2d((double)x * src.Width / w, (double)topY * src.Height / h));
            }
            if (botY > h * 0.6 && botY < h - 4)
            {
                botPts.Add(new Vec2d((double)x * src.Width / w, (double)botY * src.Height / h));
            }
        }

        if (topPts.Count < 8 || botPts.Count < 8)
        {
            return null;
        }

        XSpline topSpline = XSpline.FitFromPolyline(topPts, 5, 5e-3);
        XSpline botSpline = XSpline.FitFromPolyline(botPts, 5, 5e-3);

        DistortionModel model = new()
        {
            TopCurve = new Curve(topSpline),
            BottomCurve = new Curve(botSpline)
        };
        return model.IsValid() ? model : null;
    }

    private static Line2d ScaleLine(Line2d line, double sx, double sy) =>
        new(new Vec2d(line.P1.X * sx, line.P1.Y * sy), new Vec2d(line.P2.X * sx, line.P2.Y * sy));
}
