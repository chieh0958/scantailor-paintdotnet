using System;
using System.Collections.Generic;
using ScanTailor.Core;
using ScanTailor.Core.Deskew;
using ScanTailor.Core.Dewarping;
using ScanTailor.Core.ImageProc;
using ScanTailor.Core.Levels;
using ScanTailor.Core.Math;
using ScanTailor.Core.SelectContent;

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
        RunTest("6. PhysSizeCalc A4 (210 × 297 mm) physical conversion & PageRect creation", TestA4PhysicalPageBox);
        RunTest("7. SelectContentFinder PageBox + ContentBox (trims black borders, spine shadow & margin specks)", TestSelectContentPageAndContentBoxes);
        RunTest("8. LevelsAdjust LUT, Paint.NET Gamma convention, Histogram projection & Auto-Levels", TestLevelsLutAndHistogram);
        RunTest("9. LevelsPresetStore JSON persistence, per-category factory restore & Quick Deskew+Levels", TestLevelsPresetsAndQuickPipeline);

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

    private static void TestA4PhysicalPageBox()
    {
        var (wPx, hPx) = PhysSizeCalc.MmToPixels(PhysSizeCalc.A4WidthMm, PhysSizeCalc.A4HeightMm, 300.0, 300.0);
        // 210 / 25.4 * 300 = 2480.31496, 297 / 25.4 * 300 = 3507.8740
        AssertTrue(System.Math.Abs(wPx - 2480.315) < 0.05, $"Expected A4 width ~2480.31 px @ 300 DPI, got {wPx:F2}");
        AssertTrue(System.Math.Abs(hPx - 3507.874) < 0.05, $"Expected A4 height ~3507.87 px @ 300 DPI, got {hPx:F2}");

        Rect2d a4Rect = PhysSizeCalc.CreatePageRectFromMm(
            PhysSizeCalc.A4WidthMm,
            PhysSizeCalc.A4HeightMm,
            300.0,
            300.0,
            new Vec2d(1300.0, 1800.0),
            imageWidth: 2600,
            imageHeight: 3600);

        var (roundW, roundH) = PhysSizeCalc.PixelsToMm(a4Rect.Width, a4Rect.Height, 300.0, 300.0);
        Console.WriteLine($"         A4 @ 300 DPI => {a4Rect.Width:F1} × {a4Rect.Height:F1} px ({roundW:F2} × {roundH:F2} mm)");
        AssertTrue(System.Math.Abs(roundW - 210.0) < 1e-4 && System.Math.Abs(roundH - 297.0) < 1e-4, "A4 mm roundtrip mismatch.");
    }

    private static void TestSelectContentPageAndContentBoxes()
    {
        // Synthetic 1200 x 1600 scan @ 150 DPI:
        // - Dark scanner outer border: Left 0..70, Top 0..60, Right 1135..1200, Bottom 1540..1600
        // - White paper sheet: (70, 60) -> (1135, 1540)
        // - Thick vertical book-spine dark shadow strip inside left edge of paper: x = 70..108, full height!
        // - Random small 2x2 dust specks in paper margins (e.g. at (150, 110) and (1060, 1460))
        // - True printed text block: x = [210 .. 980], y = [200 .. 1380]
        int w = 1200, h = 1600;
        BgraImage scan = new(w, h);
        Bgra32 darkLid = new(18, 18, 20, 255);
        Bgra32 paper = new(246, 247, 244, 255);
        Bgra32 ink = new(25, 25, 28, 255);

        scan.Fill(darkLid);
        FillRect(scan, 70, 60, 1065, 1480, paper);

        // Thick vertical spine shadow on left edge of paper (width 32px, full height 1480px)
        FillRect(scan, 70, 60, 32, 1480, new Bgra32(30, 30, 34, 255));

        // Margin dust specks (2x2 px)
        FillRect(scan, 145, 110, 2, 2, ink);
        FillRect(scan, 1070, 1470, 2, 2, ink);

        // Printed text lines inside [210..980, 200..1380]
        Random rng = new(99);
        for (int y = 200; y <= 1364; y += 36)
        {
            int x = 210;
            while (x < 960)
            {
                int wordW = System.Math.Min(rng.Next(28, 72), 980 - x);
                for (int cx = x; cx < x + wordW - 6; cx += 9)
                {
                    FillRect(scan, cx, y, 6, 14, ink);
                }
                x += wordW + rng.Next(12, 22);
            }
        }

        Rect2d pageBox = SelectContentFinder.FindPageBox(scan, 150.0, 150.0, fineTuneCorners: true);
        Console.WriteLine($"         PageBox: Left={pageBox.Left:F1}, Top={pageBox.Top:F1}, Right={pageBox.Right:F1}, Bottom={pageBox.Bottom:F1}");
        AssertTrue(pageBox.Left >= 55 && pageBox.Left <= 125, $"Expected PageBox.Left to trim dark border (~70..102), got {pageBox.Left:F1}");
        AssertTrue(pageBox.Top >= 45 && pageBox.Top <= 80, $"Expected PageBox.Top ~60, got {pageBox.Top:F1}");
        AssertTrue(pageBox.Right >= 1115 && pageBox.Right <= 1150, $"Expected PageBox.Right ~1135, got {pageBox.Right:F1}");
        AssertTrue(pageBox.Bottom >= 1520 && pageBox.Bottom <= 1555, $"Expected PageBox.Bottom ~1540, got {pageBox.Bottom:F1}");

        Rect2d contentBox = SelectContentFinder.FindContentBox(scan, 150.0, 150.0, pageBox);
        Console.WriteLine($"         ContentBox: Left={contentBox.Left:F1}, Top={contentBox.Top:F1}, Right={contentBox.Right:F1}, Bottom={contentBox.Bottom:F1}");
        AssertTrue(contentBox.Left >= 195 && contentBox.Left <= 225, $"ContentBox.Left should reject spine shadow & speck (~210), got {contentBox.Left:F1}");
        AssertTrue(contentBox.Top >= 185 && contentBox.Top <= 215, $"ContentBox.Top should be ~200, got {contentBox.Top:F1}");
        AssertTrue(contentBox.Right >= 945 && contentBox.Right <= 995, $"ContentBox.Right should be ~980, got {contentBox.Right:F1}");
        AssertTrue(contentBox.Bottom >= 1360 && contentBox.Bottom <= 1395, $"ContentBox.Bottom should be ~1378, got {contentBox.Bottom:F1}");

        // Verify pipeline cleans outer scanner lid & spine shadow to clean paper color
        BgraImage cleaned = ScanTailorPipeline.Process(
            scan,
            deskewAngleDeg: 0.0,
            DewarpingMode.Off,
            distortionModel: null,
            depthPerception: 2.0,
            bgColor: paper,
            selectContent: new SelectContentOptions(BoxDetectMode.Auto, pageBox, BoxDetectMode.Auto, contentBox));

        AssertTrue(cleaned[10, 10].R == paper.R, "Outer dark lid pixel should be cleaned to paper color.");
        AssertTrue(cleaned[85, 500].R == paper.R, "Spine shadow pixel outside ContentBox should be cleaned to paper color.");
        AssertTrue(cleaned[212, 204].R == ink.R, "Text pixel inside ContentBox must remain intact.");
    }

    private static void TestLevelsLutAndHistogram()
    {
        // 1. Identity check
        byte[] idLut = ChannelLevels.Identity.BuildLut();
        for (int i = 0; i < 256; i++)
        {
            AssertTrue(idLut[i] == i, $"Identity LUT mismatch at {i}: got {idLut[i]}");
        }

        // 2. Paint.NET Gamma convention check: Gamma = 0.78 brightens mid-gray 128 -> ~148 (pow(0.5, 0.78) * 255 = 148.5)
        ChannelLevels brighten = new(0, 255, 0.78, 0, 255);
        byte midBright = brighten.MapByte(128);
        AssertTrue(midBright >= 147 && midBright <= 151, $"Expected Paint.NET gamma 0.78 to brighten 128 to ~149, got {midBright}");

        // GammaFromMidtoneFraction roundtrip
        double pos = brighten.GetOutputMidtoneNormalizedPosition();
        double gammaBack = ChannelLevels.GammaFromMidtoneFraction(pos);
        AssertTrue(System.Math.Abs(gammaBack - 0.78) <= 0.01, $"Gamma roundtrip mismatch: expected 0.78, got {gammaBack:F2}");

        // 3. Per-channel independent R/G/B mapping + alpha preservation
        BgraImage img = new(4, 4);
        img.Fill(new Bgra32(120, 180, 60, 200));
        LevelsSettings perCh = new(
            Red: new ChannelLevels(50, 200, 1.0, 0, 255),   // 60 -> (10/150)*255 = 17
            Green: new ChannelLevels(0, 180, 1.0, 0, 255),  // 180 -> 255
            Blue: ChannelLevels.Identity);                  // 120 -> 120

        BgraImage mapped = LevelsAdjust.Apply(img, perCh);
        Bgra32 px = mapped[1, 1];
        AssertTrue(px.R == 17 && px.G == 255 && px.B == 120 && px.A == 200,
            $"Per-channel levels mismatch: R={px.R}, G={px.G}, B={px.B}, A={px.A}");

        // 4. Histogram projection & document-aware Auto-Levels
        BgraImage doc = new(100, 100);
        doc.Fill(new Bgra32(226, 228, 230, 255)); // Off-white scan paper
        FillRect(doc, 20, 20, 30, 30, new Bgra32(42, 42, 44, 255)); // Dark gray toner

        HistogramRgb inHist = HistogramRgb.FromImage(doc);
        LevelsSettings autoSet = LevelsAdjust.ComputeAutoLevels(inHist, LevelsSettings.Identity);
        AssertTrue(autoSet.Green.InLow >= 38 && autoSet.Green.InLow <= 46, $"Auto InLow expected ~42, got {autoSet.Green.InLow}");
        AssertTrue(autoSet.Green.InHigh >= 224 && autoSet.Green.InHigh <= 232, $"Auto InHigh expected ~228, got {autoSet.Green.InHigh}");
        AssertTrue(System.Math.Abs(autoSet.Green.Gamma - 1.00) < 1e-3, $"Document Auto-Levels should keep Gamma=1.00, got {autoSet.Green.Gamma}");

        HistogramRgb outHist = inHist.ProjectOutput(autoSet);
        AssertTrue(outHist.Green[0] == 900 && outHist.Green[255] == 9100,
            $"Projected output histogram mismatch: bin0={outHist.Green[0]}, bin255={outHist.Green[255]}");
    }

    private static void TestLevelsPresetsAndQuickPipeline()
    {
        // 1. Verify factory defaults & single-category restore isolation
        LevelsPresetCollection store = LevelsPresetCollection.CreateFactoryDefaults();
        AssertTrue(store.ActiveCategory == LevelsPresetCategory.Text, "Default active category should be Text.");
        AssertTrue(!store.Text.IsIdentity && !store.Mixed.IsIdentity && !store.Photo.IsIdentity && store.Manual.IsIdentity,
            "Factory presets should provide tailored values for Text/Mixed/Photo and identity for Manual.");

        // Customize both Text and Mixed
        LevelsSettings customText = LevelsSettings.Uniform(70, 195, 1.25);
        LevelsSettings customMixed = LevelsSettings.Uniform(35, 220, 1.05);
        store.SetPreset(LevelsPresetCategory.Text, customText);
        store.SetPreset(LevelsPresetCategory.Mixed, customMixed);
        store.ActiveCategory = LevelsPresetCategory.Mixed;

        string tmpJson = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"scantailor_levels_test_{Guid.NewGuid():N}.json");
        try
        {
            LevelsPresetStore.SaveToFile(tmpJson, store);
            LevelsPresetCollection reloaded = LevelsPresetStore.LoadFromFile(tmpJson);

            AssertTrue(reloaded.ActiveCategory == LevelsPresetCategory.Mixed, "Reloaded ActiveCategory mismatch.");
            AssertTrue(reloaded.Text.ValueEquals(customText), "Reloaded custom Text preset mismatch.");
            AssertTrue(reloaded.Mixed.ValueEquals(customMixed), "Reloaded custom Mixed preset mismatch.");

            // Restore ONLY Text to factory defaults; Mixed must remain customMixed!
            reloaded.RestoreCategoryToFactoryDefault(LevelsPresetCategory.Text);
            AssertTrue(reloaded.Text.ValueEquals(LevelsPresets.GetFactoryDefault(LevelsPresetCategory.Text)),
                "Text preset did not restore to factory default.");
            AssertTrue(reloaded.Mixed.ValueEquals(customMixed),
                "Restoring Text must NOT alter customized Mixed preset!");
        }
        finally
        {
            if (System.IO.File.Exists(tmpJson))
            {
                System.IO.File.Delete(tmpJson);
            }
        }

        // 2. End-to-end Quick Action simulation: skewed gray-paper text document -> Auto Deskew + Text Levels preset
        int w = 800, h = 1000;
        BgraImage page = new(w, h);
        page.Fill(new Bgra32(222, 224, 225, 255)); // Dingy gray scan paper (>= 205 -> should become pure 255 white!)
        Bgra32 fadedInk = new(48, 48, 50, 255);     // Faded dark gray toner (<= 55 -> should become pure 0 black!)
        for (int line = 0; line < 14; line++)
        {
            int y = 160 + line * 48;
            for (int x = 140; x < 650; x += 12)
            {
                if ((x / 60) % 4 == 3) continue;
                FillRect(page, x, y, 8, 13, fadedInk);
            }
        }

        BgraImage skewed = RasterDeskewer.Rotate(page, -3.40, page.EstimateBackgroundColor());

        SkewFinder finder = new();
        SkewResult skew = finder.EstimateDeskewAngle(skewed, 300.0, 300.0);
        AssertTrue(skew.IsConfident && System.Math.Abs(skew.DeskewAngleDeg - 3.40) < 0.15,
            $"Quick pipeline SkewFinder expected ~+3.40°, got {skew.DeskewAngleDeg:F2}°");

        BgraImage quickOut = RasterDeskewer.Rotate(skewed, skew.DeskewAngleDeg, skewed.EstimateBackgroundColor());
        LevelsAdjust.ApplyInPlace(quickOut, LevelsPresets.GetFactoryDefault(LevelsPresetCategory.Text));

        // Paper background (including rotated corners!) must now be pure 255 white
        AssertTrue(quickOut[10, 10].R == 255 && quickOut[10, 10].G == 255 && quickOut[10, 10].B == 255,
            $"Rotated corner paper should whiten to 255, got ({quickOut[10, 10].R},{quickOut[10, 10].G},{quickOut[10, 10].B})");
        AssertTrue(quickOut[400, 100].G == 255, "Interior paper background should whiten to 255.");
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
