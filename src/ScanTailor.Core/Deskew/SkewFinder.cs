using System;
using ScanTailor.Core.ImageProc;

namespace ScanTailor.Core.Deskew;

public readonly record struct SkewResult(double DeskewAngleDeg, double Confidence)
{
    public const double GoodConfidence = 2.0;
    public bool IsConfident => Confidence >= GoodConfidence;
}

/// <summary>
/// Faithful port of ScanTailor Advanced's imageproc::SkewFinder + deskew::Task::cleanup.
/// Positive DeskewAngleDeg means rotating the image CLOCKWISE around its center straightens the page.
/// </summary>
public sealed class SkewFinder
{
    public const double DefaultMaxAngle = 15.0; // Extended from 7° to 15° for general Paint.NET scans
    public const double DefaultMinAngle = 0.05;
    public const double DefaultAccuracy = 0.02;
    private const double LowScore = 1000.0;
    private const double Deg2Rad = System.Math.PI / 180.0;

    public double MaxAngle { get; set; } = DefaultMaxAngle;
    public double MinAngle { get; set; } = DefaultMinAngle;
    public double Accuracy { get; set; } = DefaultAccuracy;
    public double ResolutionRatio { get; set; } = 1.0;
    public int CoarseReduction { get; set; } = 2;
    public int FineReduction { get; set; } = 1;

    /// <summary>
    /// Full ScanTailor Advanced Deskew pipeline:
    /// 1. Grayscale + Otsu binarization
    /// 2. Horizontal shadow morphological cleanup (deskew::Task::cleanup)
    /// 3. Coarse 1° linear search + Fine binary search vertical shear variance maximization
    /// </summary>
    public SkewResult EstimateDeskewAngle(BgraImage src, double dpiX = 300.0, double dpiY = 300.0)
    {
        GrayImage gray = src.ToGrayscale();
        BinaryImage binary = gray.ToBinaryOtsu();
        CleanupHorizontalShadows(binary, dpiX, dpiY);

        if (dpiX > 0 && dpiY > 0)
        {
            ResolutionRatio = dpiX / dpiY;
        }

        return FindSkew(binary);
    }

    public SkewResult FindSkew(BinaryImage image)
    {
        if (image.Width < 4 || image.Height < 4)
        {
            return new SkewResult(0.0, 0.0);
        }

        int maxAllowedReduction = 0;
        int minDim = System.Math.Min(image.Width, image.Height);
        while ((minDim >> (maxAllowedReduction + 1)) >= 400 && maxAllowedReduction < 4)
        {
            maxAllowedReduction++;
        }

        int coarseRed = System.Math.Min(CoarseReduction, System.Math.Max(1, maxAllowedReduction));
        if (minDim < 500) coarseRed = 0;
        int fineRed = image.Width <= 1800 ? 0 : System.Math.Min(FineReduction, maxAllowedReduction);
        int minRed = System.Math.Min(coarseRed, fineRed);

        BinaryImage coarseImg = image;
        for (int i = 0; i < minRed; i++)
        {
            coarseImg = coarseImg.ReduceThreshold(i == 0 ? 1 : 2);
        }

        BinaryImage fineImg = coarseImg;
        for (int i = minRed; i < coarseRed; i++)
        {
            coarseImg = coarseImg.ReduceThreshold(i == 0 ? 1 : 2);
        }

        for (int i = minRed; i < fineRed; i++)
        {
            fineImg = fineImg.ReduceThreshold(i == 0 ? 1 : 2);
        }

        BinaryImage skewed = new(coarseImg.Width, coarseImg.Height);
        const double coarseStep = 1.0;

        int numCoarseScores = 0;
        double sumCoarseScores = 0.0;
        double bestCoarseScore = 0.0;
        double bestCoarseAngle = -MaxAngle;

        for (double angle = -MaxAngle; angle <= MaxAngle + 1e-9; angle += coarseStep)
        {
            double score = ProcessShearScore(coarseImg, skewed, angle);
            sumCoarseScores += score;
            numCoarseScores++;
            if (score > bestCoarseScore)
            {
                bestCoarseAngle = angle;
                bestCoarseScore = score;
            }
        }

        if (Accuracy >= coarseStep)
        {
            double conf = numCoarseScores > 1 ? bestCoarseScore / sumCoarseScores * numCoarseScores : 1.0;
            return new SkewResult(bestCoarseAngle, System.Math.Max(0.0, conf - 1.0));
        }

        if (coarseRed != fineRed)
        {
            skewed = new BinaryImage(fineImg.Width, fineImg.Height);
        }

        // Golden-section unimodal search on [bestCoarseAngle - 0.75°, bestCoarseAngle + 0.75°]
        // (avoids endpoint-comparison bias near 0° while retaining exact sub-0.02° peak precision!)
        const double invPhi = 0.6180339887498949;
        double left = System.Math.Max(-MaxAngle, bestCoarseAngle - 0.75 * coarseStep);
        double right = System.Math.Min(MaxAngle, bestCoarseAngle + 0.75 * coarseStep);

        double m1 = right - invPhi * (right - left);
        double m2 = left + invPhi * (right - left);
        double s1 = ProcessShearScore(fineImg, skewed, m1);
        double s2 = ProcessShearScore(fineImg, skewed, m2);
        double fineScore1 = s1;
        double fineScore2 = s2;

        while (right - left > Accuracy)
        {
            if (s1 < s2)
            {
                left = m1;
                m1 = m2;
                s1 = s2;
                m2 = left + invPhi * (right - left);
                s2 = ProcessShearScore(fineImg, skewed, m2);
            }
            else
            {
                right = m2;
                m2 = m1;
                s2 = s1;
                m1 = right - invPhi * (right - left);
                s1 = ProcessShearScore(fineImg, skewed, m1);
            }
        }

        double bestAngle = 0.5 * (left + right);
        double bestScore = ProcessShearScore(fineImg, skewed, bestAngle);

        if (System.Math.Abs(bestAngle) < MinAngle)
        {
            return new SkewResult(0.0, SkewResult.GoodConfidence);
        }
        if (bestScore <= LowScore)
        {
            return new SkewResult(0.0, 0.0);
        }

        double confidence;
        if (numCoarseScores > 1)
        {
            // Compare on the same resolution scale using fine baseline when fineImg != coarseImg
            double fineCenterScore = bestScore;
            if (coarseRed != fineRed)
            {
                double scaleFactor = ProcessShearScore(coarseImg, new BinaryImage(coarseImg.Width, coarseImg.Height), bestAngle);
                confidence = sumCoarseScores > 0 ? scaleFactor / sumCoarseScores * numCoarseScores : 1.0;
            }
            else
            {
                confidence = sumCoarseScores > 0 ? fineCenterScore / sumCoarseScores * numCoarseScores : 1.0;
            }
        }
        else
        {
            double sumScores = sumCoarseScores + fineScore1 + fineScore2;
            confidence = bestScore / sumScores * (numCoarseScores + 2);
        }

        // Note: In SkewFinder.cpp, findSkew returns Skew(-bestAngle), and deskew::Task sets
        // effectiveDeskewAngle = -skew.angle() = +bestAngle (clockwise post-rotation in degrees).
        return new SkewResult(bestAngle, System.Math.Max(0.0, confidence - 1.0));
    }

    private double ProcessShearScore(BinaryImage src, BinaryImage dst, double angleDeg)
    {
        double tg = System.Math.Tan(angleDeg * Deg2Rad);
        double xCenter = 0.5 * dst.Width;
        src.VerticalShearInto(dst, tg / ResolutionRatio, xCenter);
        return dst.CalcSkewScore();
    }

    /// <summary>
    /// Port of deskew::Task::cleanup — removes thick horizontal shadows (from book edges / scanner lid)
    /// so they don't bias SkewFinder towards 0°.
    /// </summary>
    public static void CleanupHorizontalShadows(BinaryImage image, double dpiX, double dpiY)
    {
        double reducedDpiX = dpiX > 10 ? dpiX : 300.0;
        double reducedDpiY = dpiY > 10 ? dpiY : 300.0;

        BinaryImage reduced = image;
        while (reducedDpiX >= 200.0 && reducedDpiY >= 200.0 && reduced.Width >= 64 && reduced.Height >= 64)
        {
            reduced = reduced.ReduceThreshold(2);
            reducedDpiX *= 0.5;
            reducedDpiY *= 0.5;
        }

        int brickW = System.Math.Max(1, (int)System.Math.Round(200.0 * reducedDpiX / 150.0));
        int brickH = System.Math.Max(1, (int)System.Math.Round(14.0 * reducedDpiY / 150.0));
        if (brickW >= reduced.Width || brickH >= reduced.Height)
        {
            return;
        }

        BinaryImage opened = reduced.OpenBrickBlack(brickW, brickH);
        BinaryImage seed = ReferenceEquals(reduced, image)
            ? opened
            : opened.UpscaleTo(image.Width, image.Height);

        image.SubtractConnectedGarbage(seed);
    }
}
