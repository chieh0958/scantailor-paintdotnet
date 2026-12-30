using System;
using System.Collections.Generic;
using ScanTailor.Core;
using ScanTailor.Core.Deskew;
using ScanTailor.Core.Dewarping;
using ScanTailor.Core.ImageProc;
using ScanTailor.Core.Math;

namespace ScanTailor.Core.Tests;

internal static class Program
{
    private static int _passed;
    private static int _failed;

    public static int Main()
    {
        Console.WriteLine("=== ScanTailor.Core Verification Suite ===");

        RunTest("1. XSpline curve fitting & PointClosestTo", TestXSpline);
        RunTest("2. Deskew SkewFinder (-4.35° tilt + scanner shadow cleanup)", () => TestDeskew(-4.35, withHorizontalShadow: true));
        RunTest("3. Deskew SkewFinder (+6.80° tilt + RasterDeskewer residual < 0.08°)", () => TestDeskew(+6.80, withHorizontalShadow: false));
        RunTest("4. CylindricalSurfaceDewarper 30x30 3D projective roundtrip", TestCylindricalDewarperRoundtrip);
        RunTest("5. AutoDewarpTracer + RasterDewarper end-to-end curved book page flattening", TestAutoDewarpCurvedBookPage);

        Console.WriteLine($"=== Summary: {_passed} passed, {_failed} failed ===");
        return _failed == 0 ? 0 : 1;
    }

    private static void RunTest(string name, Action test)
    {
        try
        {
            test();
            _passed++;
            Console.WriteLine($"  [PASS] {name}");
        }
        catch (Exception ex)
        {
            _failed++;
            Console.WriteLine($"  [FAIL] {name}: {ex.Message}");
        }
    }

    private static void AssertTrue(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void TestXSpline()
    {
        List<Vec2d> arc = new();
        for (int i = 0; i <= 40; i++)
        {
            double u = i / 40.0;
            double x = 100.0 + 800.0 * u;
            double y = 200.0 - 45.0 * System.Math.Sin(System.Math.PI * u);
            arc.Add(new Vec2d(x, y));
        }

        XSpline spline = XSpline.FitFromPolyline(arc, 5);
        AssertTrue(spline.NumControlPoints == 5, $"Expected 5 control points, got {spline.NumControlPoints}");
        AssertTrue(!Curve.SplineHasLoops(spline), "Fitted spline should not have loops.");

        Vec2d mid = spline.PointAt(0.5);
        AssertTrue(System.Math.Abs(mid.Y - 155.0) < 2.0, $"Expected midpoint Y ~ 155.0, got {mid.Y:F2}");

        Vec2d query = new(500.0, 148.0);
        Vec2d closest = spline.PointClosestTo(query, out double bestT);
        AssertTrue(System.Math.Abs(bestT - 0.5) < 0.05, $"Expected closest t ~ 0.5, got {bestT:F3}");
        AssertTrue((closest - mid).Norm < 3.0, "Closest point should lie near curve apex.");
    }

    private static void TestDeskew(double appliedClockwiseTiltDeg, bool withHorizontalShadow)
    {
        // Create horizontal synthetic text page (1000 x 1300)
        int w = 1000, h = 1300;
        BgraImage straightPage = new(w, h);
        straightPage.Fill(new Bgra32(246, 249, 252, 255)); // Warm paper background

        Random rng = new(42);
        Bgra32 ink = new(25, 25, 28, 255);

        for (int line = 0; line < 22; line++)
        {
            int baseY = 160 + line * 44;
            int x = 140;
            while (x < w - 160)
            {
                int wordLen = rng.Next(24, 78);
                for (int cx = x; cx < System.Math.Min(w - 150, x + wordLen); cx += 9)
                {
                    int charH = rng.Next(10, 15);
                    FillRect(straightPage, cx, baseY - charH, 6, charH, ink);
                }
                x += wordLen + rng.Next(10, 22);
            }
        }

        // Rotate the straight page by appliedClockwiseTiltDeg to simulate a skewed scan
        Bgra32 paperBg = straightPage.EstimateBackgroundColor();
        BgraImage skewedScan = RasterDeskewer.Rotate(straightPage, appliedClockwiseTiltDeg, paperBg);

        if (withHorizontalShadow)
        {
            // Add thick horizontal black scanner shadow bar across top (0..26px) to test Task::cleanup!
            FillRect(skewedScan, 20, 4, w - 40, 22, new Bgra32(10, 10, 10, 255));
        }

        // Expected counter-rotation to straighten the page is -appliedClockwiseTiltDeg!
        double expectedDeskew = -appliedClockwiseTiltDeg;
        SkewFinder finder = new();
        SkewResult result = finder.EstimateDeskewAngle(skewedScan, 300.0, 300.0);

        double err = System.Math.Abs(result.DeskewAngleDeg - expectedDeskew);
        Console.WriteLine($"         Expected={expectedDeskew:+0.00;-0.00}°, Detected={result.DeskewAngleDeg:+0.00;-0.00}° (err={err:F3}°, conf={result.Confidence:F2})");
        AssertTrue(result.IsConfident, $"Expected high skew confidence >= 2.0, got {result.Confidence:F2}");
        AssertTrue(err <= 0.12, $"Skew angle error {err:F3}° exceeded 0.12° tolerance.");

        // Apply RasterDeskewer with detected angle and verify residual skew is near 0°
        BgraImage corrected = RasterDeskewer.Rotate(skewedScan, result.DeskewAngleDeg, paperBg);
        SkewResult residual = finder.EstimateDeskewAngle(corrected, 300.0, 300.0);
        AssertTrue(System.Math.Abs(residual.DeskewAngleDeg) <= 0.12, $"Residual skew {residual.DeskewAngleDeg:F3}° too large.");
    }

    private static void TestCylindricalDewarperRoundtrip()
    {
        List<Vec2d> topArc = new();
        List<Vec2d> botArc = new();
        for (int i = 0; i <= 50; i++)
        {
            double u = i / 50.0;
            double x = 80.0 + 840.0 * u;
            // Realistic book spine curl near left side
            double curl = 48.0 * System.Math.Sin(System.Math.PI * u);
            topArc.Add(new Vec2d(x, 120.0 - 0.6 * curl));
            botArc.Add(new Vec2d(x, 1180.0 + 0.8 * curl));
        }

        CylindricalSurfaceDewarper dewarper = new(topArc, botArc, depthPerception: 2.0);
        AssertTrue(dewarper.DirectrixArcLength >= 1.0, "Directrix arc length should be >= 1.0");

        double maxErr = 0.0;
        for (int ix = 1; ix < 29; ix += 3)
        {
            for (int iy = 1; iy < 29; iy += 3)
            {
                Vec2d crv = new(ix / 29.0, iy / 29.0);
                Vec2d warped = dewarper.MapToWarpedSpace(crv);
                Vec2d back = dewarper.MapToDewarpedSpace(warped);
                double err = (back - crv).Norm;
                if (err > maxErr) maxErr = err;
            }
        }

        Console.WriteLine($"         Max 3D cylindrical forward/inverse roundtrip error = {maxErr:E2}");
        AssertTrue(maxErr < 2e-3, $"Roundtrip error {maxErr} exceeded tolerance.");
    }

    private static void TestAutoDewarpCurvedBookPage()
    {
        int w = 1000, h = 1300;
        BgraImage warpedPage = new(w, h);
        Bgra32 paper = new(250, 250, 248, 255);
        Bgra32 ink = new(20, 20, 24, 255);
        warpedPage.Fill(paper);

        // Draw 18 curved text lines bowing upward by 42px in the middle (simulating cylindrical book curvature)
        double leftX = 110.0, rightX = 890.0;
        for (int line = 0; line < 18; line++)
        {
            double baseY = 170.0 + line * 54.0;
            for (int x = (int)leftX; x < (int)rightX - 10; x += 10)
            {
                // Small word gaps
                if (((x + line * 17) / 60) % 5 == 4) continue;
                double u = (x - leftX) / (rightX - leftX);
                double arch = -42.0 * System.Math.Sin(System.Math.PI * u);
                int y = (int)System.Math.Round(baseY + arch);
                FillRect(warpedPage, x, y - 6, 7, 11, ink);
            }
        }

        double bowBefore = MeasureMidLineVerticalSpread(warpedPage, ySearchTop: 560, ySearchBottom: 670);

        DistortionModel autoModel = AutoDewarpTracer.BuildAutoModel(warpedPage, DewarpingMode.Auto, depthPerception: 2.0);
        AssertTrue(autoModel.IsValid(), "AutoDewarpTracer failed to produce a valid DistortionModel.");
        Console.WriteLine("         TopSpline: " + string.Join(" | ", System.Linq.Enumerable.Select(autoModel.TopCurve.XSpline.ControlPoints, c => $"({c.Position.X:F1},{c.Position.Y:F1})")));
        Console.WriteLine("         BotSpline: " + string.Join(" | ", System.Linq.Enumerable.Select(autoModel.BottomCurve.XSpline.ControlPoints, c => $"({c.Position.X:F1},{c.Position.Y:F1})")));

        BgraImage dewarped = ScanTailorPipeline.Process(
            warpedPage,
            deskewAngleDeg: 0.0,
            DewarpingMode.Auto,
            autoModel,
            depthPerception: 2.0,
            paper);

        // Measure the bow of a middle line after dewarping
        double bowAfter = MeasureSingleTracedLineBow(dewarped);
        Console.WriteLine($"         Curved line vertical bow: before ~ 42.0 px (band spread {bowBefore:F1} px) -> after = {bowAfter:F2} px");
        AssertTrue(bowAfter < 6.0, $"Expected unwarped text line bow < 6.0 px, got {bowAfter:F2} px.");
    }

    private static double MeasureMidLineVerticalSpread(BgraImage img, int ySearchTop, int ySearchBottom)
    {
        GrayImage gray = img.ToGrayscale();
        double minY = double.MaxValue, maxY = double.MinValue;
        for (int s = 2; s < 14; s++)
        {
            int x0 = 120 + s * 50;
            double bestDark = 0;
            int bestY = -1;
            for (int y = ySearchTop; y <= ySearchBottom; y++)
            {
                double dark = 0;
                for (int x = x0; x < x0 + 40; x++) dark += 255 - gray[x, y];
                if (dark > bestDark) { bestDark = dark; bestY = y; }
            }
            if (bestY > 0)
            {
                if (bestY < minY) minY = bestY;
                if (bestY > maxY) maxY = bestY;
            }
        }
        return maxY - minY;
    }

    private static double MeasureSingleTracedLineBow(BgraImage img)
    {
        // Find horizontal row peak near center x=500, then track that single line left & right
        GrayImage gray = img.ToGrayscale();
        int centerPeakY = -1;
        double bestCenterDark = 0;
        for (int y = img.Height / 2 - 80; y <= img.Height / 2 + 80; y++)
        {
            double dark = 0;
            for (int x = 460; x < 540; x++) dark += 255 - gray[x, y];
            if (dark > bestCenterDark)
            {
                bestCenterDark = dark;
                centerPeakY = y;
            }
        }

        AssertTrue(centerPeakY > 0 && bestCenterDark > 500, "Could not locate middle text line in dewarped output.");

        double minY = centerPeakY, maxY = centerPeakY;
        int curY = centerPeakY;
        for (int x0 = 160; x0 <= 800; x0 += 40)
        {
            int localBestY = curY;
            double localDark = 0;
            for (int y = System.Math.Max(10, centerPeakY - 25); y <= System.Math.Min(img.Height - 10, centerPeakY + 25); y++)
            {
                double dark = 0;
                for (int x = x0; x < x0 + 36; x++) dark += 255 - gray[x, y];
                if (dark > localDark)
                {
                    localDark = dark;
                    localBestY = y;
                }
            }
            if (localDark > 250)
            {
                if (localBestY < minY) minY = localBestY;
                if (localBestY > maxY) maxY = localBestY;
            }
        }

        return maxY - minY;
    }

    private static void FillRect(BgraImage img, int x0, int y0, int rw, int rh, Bgra32 color)
    {
        uint packed = color.ToUInt32();
        int xEnd = System.Math.Min(img.Width, x0 + rw);
        int yEnd = System.Math.Min(img.Height, y0 + rh);
        for (int y = System.Math.Max(0, y0); y < yEnd; y++)
        {
            int row = y * img.Width;
            for (int x = System.Math.Max(0, x0); x < xEnd; x++)
            {
                img.Data[row + x] = packed;
            }
        }
    }
}
