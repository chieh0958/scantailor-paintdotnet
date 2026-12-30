using System;
using System.Collections.Generic;
using ScanTailor.Core.ImageProc;
using ScanTailor.Core.Math;

namespace ScanTailor.Core.SelectContent;

public enum BoxDetectMode
{
    Disabled = 0,
    Auto = 1,
    Manual = 2
}

public enum PageBoxOutputMode
{
    CleanMarginsKeepScale = 0,
    CenterOnCanvasKeepScale = 1,
    FitPageBoxToCanvas = 2
}

/// <summary>
/// Port of ScanTailor Advanced's select_content::PhysSizeCalc &amp; standard paper presets.
/// </summary>
public static class PhysSizeCalc
{
    public const double MmPerInch = 25.4;
    public const double A4WidthMm = 210.0;
    public const double A4HeightMm = 297.0;

    public static (double WidthMm, double HeightMm) PixelsToMm(double widthPx, double heightPx, double dpiX, double dpiY)
    {
        double safeDpiX = dpiX > 10.0 ? dpiX : 300.0;
        double safeDpiY = dpiY > 10.0 ? dpiY : 300.0;
        return (widthPx * MmPerInch / safeDpiX, heightPx * MmPerInch / safeDpiY);
    }

    public static (double WidthPx, double HeightPx) MmToPixels(double widthMm, double heightMm, double dpiX, double dpiY)
    {
        double safeDpiX = dpiX > 10.0 ? dpiX : 300.0;
        double safeDpiY = dpiY > 10.0 ? dpiY : 300.0;
        return (widthMm * safeDpiX / MmPerInch, heightMm * safeDpiY / MmPerInch);
    }

    /// <summary>
    /// Resizes a Page Box to exact target physical dimensions (in mm), keeping it centered around
    /// anchorCenter (e.g. current PageBox or ContentBox center) and shifting inside image bounds when possible.
    /// </summary>
    public static Rect2d CreatePageRectFromMm(
        double widthMm,
        double heightMm,
        double dpiX,
        double dpiY,
        Vec2d anchorCenter,
        int imageWidth,
        int imageHeight)
    {
        var (wPx, hPx) = MmToPixels(System.Math.Max(10.0, widthMm), System.Math.Max(10.0, heightMm), dpiX, dpiY);
        double left = anchorCenter.X - 0.5 * wPx;
        double top = anchorCenter.Y - 0.5 * hPx;

        // Gently keep within [0..imageWidth, 0..imageHeight] if smaller than image
        if (wPx <= imageWidth)
        {
            left = System.Math.Clamp(left, 0.0, imageWidth - wPx);
        }
        if (hPx <= imageHeight)
        {
            top = System.Math.Clamp(top, 0.0, imageHeight - hPx);
        }

        return new Rect2d(left, top, wPx, hPx);
    }
}

/// <summary>
/// Port of ScanTailor Advanced's select_content::PageFinder and select_content::ContentBoxFinder.
/// </summary>
public static class SelectContentFinder
{
    /// <summary>
    /// Detects the physical paper sheet bounding box inside a scanned image by trimming dark outer scanner borders
    /// and optionally fine-tuning dark corner triangles (port of PageFinder::findPageBox).
    /// </summary>
    public static Rect2d FindPageBox(BgraImage src, double dpiX = 300.0, double dpiY = 300.0, bool fineTuneCorners = true)
    {
        int origW = src.Width;
        int origH = src.Height;
        if (origW < 16 || origH < 16)
        {
            return new Rect2d(0, 0, origW, origH);
        }

        GrayImage fullGray = src.ToGrayscale();
        // Scale to ~150 DPI equivalent (or max ~1000 px)
        int targetMax = System.Math.Clamp((int)System.Math.Round(System.Math.Max(origW, origH) * (150.0 / System.Math.Max(72.0, System.Math.Max(dpiX, dpiY)))), 400, 1200);
        GrayImage gray = fullGray.DownscaleToMaxDimension(targetMax);
        int w = gray.Width;
        int h = gray.Height;

        BinaryImage otsu = gray.ToBinaryOtsu();
        BinaryImage wolf = gray.ToBinaryWolf(31, 0.25);

        Rect2d rOtsu = DetectPaperBordersFromBinary(otsu, fineTuneCorners);
        Rect2d rWolf = DetectPaperBordersFromBinary(wolf, fineTuneCorners);

        // Prefer the detection that trimmed dark borders without collapsing (< 25% area is suspicious)
        double minValidArea = w * h * 0.20;
        double areaOtsu = rOtsu.Width * rOtsu.Height;
        double areaWolf = rWolf.Width * rWolf.Height;

        Rect2d chosen;
        if (areaOtsu >= minValidArea && areaWolf >= minValidArea)
        {
            // Otsu is cleaner for dark scanner lid borders; intersect slightly if consistent
            chosen = areaOtsu <= areaWolf ? rOtsu : rWolf;
        }
        else if (areaOtsu >= minValidArea)
        {
            chosen = rOtsu;
        }
        else if (areaWolf >= minValidArea)
        {
            chosen = rWolf;
        }
        else
        {
            return new Rect2d(0, 0, origW, origH);
        }

        double sx = (double)origW / w;
        double sy = (double)origH / h;
        double left = System.Math.Clamp(chosen.Left * sx, 0.0, origW - 10.0);
        double top = System.Math.Clamp(chosen.Top * sy, 0.0, origH - 10.0);
        double right = System.Math.Clamp(chosen.Right * sx, left + 10.0, origW);
        double bottom = System.Math.Clamp(chosen.Bottom * sy, top + 10.0, origH);
        return new Rect2d(left, top, right - left, bottom - top);
    }

    private static Rect2d DetectPaperBordersFromBinary(BinaryImage bw, bool fineTune)
    {
        int w = bw.Width;
        int h = bw.Height;

        int left = DetectDarkBorderEdge(bw, start: 0, end: w - 1, inc: 1, isVerticalScan: false);
        int top = DetectDarkBorderEdge(bw, start: 0, end: h - 1, inc: 1, isVerticalScan: true);
        int right = DetectDarkBorderEdge(bw, start: w - 1, end: left, inc: -1, isVerticalScan: false);
        int bottom = DetectDarkBorderEdge(bw, start: h - 1, end: top, inc: -1, isVerticalScan: true);

        if (right <= left + 8 || bottom <= top + 8)
        {
            return new Rect2d(0, 0, w, h);
        }

        if (fineTune)
        {
            FineTuneDarkCorners(bw, ref left, ref top, ref right, ref bottom);
        }

        return new Rect2d(left, top, right - left + 1, bottom - top + 1);
    }

    /// <summary>
    /// Port of PageFinder::detectEdge — walks inward while >= 90% of pixels along the edge are black (dark scanner lid).
    /// </summary>
    private static int DetectDarkBorderEdge(BinaryImage bw, int start, int end, int inc, bool isVerticalScan)
    {
        int spanLen = isVerticalScan ? bw.Width : bw.Height;
        int minBlack = (int)(spanLen * 0.90);
        int maxGap = System.Math.Max(6, (isVerticalScan ? bw.Height : bw.Width) / 60);

        int gap = 0;
        int edge = start;
        for (int i = start; i != end; i += inc)
        {
            int blackCount = 0;
            if (isVerticalScan)
            {
                for (int x = 0; x < spanLen; x++)
                {
                    if (bw.GetPixel(x, i)) blackCount++;
                }
            }
            else
            {
                for (int y = 0; y < spanLen; y++)
                {
                    if (bw.GetPixel(i, y)) blackCount++;
                }
            }

            if (blackCount < minBlack)
            {
                gap++;
                if (gap > maxGap)
                {
                    break;
                }
            }
            else
            {
                gap = 0;
                edge = i + inc;
            }
        }

        return System.Math.Clamp(edge, 0, (isVerticalScan ? bw.Height : bw.Width) - 1);
    }

    private static void FineTuneDarkCorners(BinaryImage bw, ref int l, ref int t, ref int r, ref int b)
    {
        int minW = (r - l) * 3 / 4;
        int minH = (b - t) * 3 / 4;
        int guard = 0;
        bool moved = true;

        while (moved && guard++ < 150)
        {
            moved = false;
            if (r - l > minW && b - t > minH && bw.GetPixel(l, t)) { l++; t++; moved = true; }
            if (r - l > minW && b - t > minH && bw.GetPixel(r, t)) { r--; t++; moved = true; }
            if (r - l > minW && b - t > minH && bw.GetPixel(l, b)) { l++; b--; moved = true; }
            if (r - l > minW && b - t > minH && bw.GetPixel(r, b)) { r--; b--; moved = true; }
        }
    }

    /// <summary>
    /// Port of ScanTailor Advanced's ContentBoxFinder::findContentBox:
    /// 1. Downscale to ~150 DPI
    /// 2. Wolf local adaptive binarization (51x51)
    /// 3. Mask outside pageRect
    /// 4. Remove horizontal (200x14) and vertical (14x300) dark border/spine shadows via morphological opening + 8-connected reconstruction
    /// 5. Despeckle isolated margin dust/specks via 8-connected component filtering
    /// 6. Extract tight content bounding box!
    /// </summary>
    public static Rect2d FindContentBox(BgraImage src, double dpiX, double dpiY, Rect2d? pageRect = null) =>
        FindContentBox(src, pageRect ?? new Rect2d(0, 0, src.Width, src.Height), dpiX, dpiY);

    public static Rect2d FindContentBox(BgraImage src, Rect2d pageRect, double dpiX = 300.0, double dpiY = 300.0)
    {
        int origW = src.Width;
        int origH = src.Height;
        if (pageRect.IsEmpty)
        {
            pageRect = new Rect2d(0, 0, origW, origH);
        }

        GrayImage fullGray = src.ToGrayscale();
        double maxDpi = System.Math.Max(72.0, System.Math.Max(dpiX, dpiY));
        int targetMax = System.Math.Clamp((int)System.Math.Round(System.Math.Max(origW, origH) * (150.0 / maxDpi)), 450, 1200);
        GrayImage gray150 = fullGray.DownscaleToMaxDimension(targetMax);

        int w = gray150.Width;
        int h = gray150.Height;
        double scaleX = (double)w / origW;
        double scaleY = (double)h / origH;
        double effDpiX = 150.0;
        double effDpiY = 150.0;
        if (origW > 0 && dpiX > 10) effDpiX = dpiX * scaleX;
        if (origH > 0 && dpiY > 10) effDpiY = dpiY * scaleY;

        BinaryImage bw = gray150.ToBinaryWolf(41, 0.30);

        // Compute pageRect in working coordinates (with tiny 2px inward trim to shed paper cut edge artifacts)
        int pLeft = System.Math.Clamp((int)System.Math.Floor(pageRect.Left * scaleX) + 2, 0, w - 1);
        int pTop = System.Math.Clamp((int)System.Math.Floor(pageRect.Top * scaleY) + 2, 0, h - 1);
        int pRight = System.Math.Clamp((int)System.Math.Ceiling(pageRect.Right * scaleX) - 2, pLeft + 1, w);
        int pBottom = System.Math.Clamp((int)System.Math.Ceiling(pageRect.Bottom * scaleY) - 2, pTop + 1, h);

        // Fill outside pageRect with BLACK first so border-touching shadows connect to outer border and get stripped cleanly!
        for (int y = 0; y < h; y++)
        {
            bool outY = y < pTop || y >= pBottom;
            for (int x = 0; x < w; x++)
            {
                if (outY || x < pLeft || x >= pRight)
                {
                    bw.SetBlack(x, y);
                }
            }
        }

        // Remove horizontal (200x14 @ 150dpi) and vertical (14x300 @ 150dpi) scanner/spine shadows
        int horW = System.Math.Max(12, (int)System.Math.Round(200.0 * effDpiX / 150.0));
        int horH = System.Math.Max(4, (int)System.Math.Round(14.0 * effDpiY / 150.0));
        int verW = System.Math.Max(4, (int)System.Math.Round(14.0 * effDpiX / 150.0));
        int verH = System.Math.Max(12, (int)System.Math.Round(300.0 * effDpiY / 150.0));

        if (horW < w && horH < h)
        {
            BinaryImage horSeed = bw.OpenBrickBlack(horW, horH);
            bw.SubtractConnectedGarbage(horSeed);
        }

        if (verW < w && verH < h)
        {
            BinaryImage verSeed = bw.OpenBrickBlack(verW, verH);
            bw.SubtractConnectedGarbage(verSeed);
        }

        // Also clear anything remaining outside the inner pageRect
        for (int y = 0; y < h; y++)
        {
            bool outY = y < pTop || y >= pBottom;
            for (int x = 0; x < w; x++)
            {
                if (outY || x < pLeft || x >= pRight)
                {
                    bw.SetWhite(x, y);
                }
            }
        }

        // Despeckle isolated small dust components (< minArea pixels)
        int minCompPixels = System.Math.Max(5, (w * h) / 45000);
        DespeckleSmallComponents(bw, pLeft, pTop, pRight, pBottom, minCompPixels);

        // Compute tight bounding box of remaining content pixels
        int minX = w, minY = h, maxX = -1, maxY = -1;
        for (int y = pTop; y < pBottom; y++)
        {
            for (int x = pLeft; x < pRight; x++)
            {
                if (bw.GetPixel(x, y))
                {
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
        }

        if (maxX < minX || maxY < minY)
        {
            // Blank page fallback: 80% centered inside pageRect
            return new Rect2d(
                pageRect.Left + pageRect.Width * 0.1,
                pageRect.Top + pageRect.Height * 0.1,
                pageRect.Width * 0.8,
                pageRect.Height * 0.8);
        }

        // Add subtle 2px @ 150dpi breathing room so anti-aliased glyph serifs are never clipped
        double padX = 2.0 / scaleX;
        double padY = 2.0 / scaleY;
        double outLeft = System.Math.Max(pageRect.Left, minX / scaleX - padX);
        double outTop = System.Math.Max(pageRect.Top, minY / scaleY - padY);
        double outRight = System.Math.Min(pageRect.Right, (maxX + 1) / scaleX + padX);
        double outBottom = System.Math.Min(pageRect.Bottom, (maxY + 1) / scaleY + padY);

        if (outRight <= outLeft + 4.0 || outBottom <= outTop + 4.0)
        {
            return pageRect;
        }

        return new Rect2d(outLeft, outTop, outRight - outLeft, outBottom - outTop);
    }

    /// <summary>
    /// Port of ContentMask::findContentInArea for double-click edge/content snapping on the canvas.
    /// </summary>
    public static Rect2d FindLocalContentInArea(BgraImage src, Rect2d searchArea)
    {
        int x0 = System.Math.Clamp((int)System.Math.Floor(searchArea.Left), 0, src.Width - 1);
        int y0 = System.Math.Clamp((int)System.Math.Floor(searchArea.Top), 0, src.Height - 1);
        int x1 = System.Math.Clamp((int)System.Math.Ceiling(searchArea.Right), x0 + 1, src.Width);
        int y1 = System.Math.Clamp((int)System.Math.Ceiling(searchArea.Bottom), y0 + 1, src.Height);

        GrayImage gray = src.ToGrayscale();
        byte otsu = gray.ComputeOtsuThreshold();

        int minX = x1, minY = y1, maxX = -1, maxY = -1;
        for (int y = y0; y < y1; y++)
        {
            for (int x = x0; x < x1; x++)
            {
                if (gray[x, y] <= otsu)
                {
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
        }

        return maxX < minX
            ? new Rect2d(0, 0, 0, 0)
            : new Rect2d(minX, minY, maxX - minX + 1, maxY - minY + 1);
    }

    public static Rect2d IntersectRects(Rect2d a, Rect2d b)
    {
        double l = System.Math.Max(a.Left, b.Left);
        double t = System.Math.Max(a.Top, b.Top);
        double r = System.Math.Min(a.Right, b.Right);
        double bot = System.Math.Min(a.Bottom, b.Bottom);
        return (r > l && bot > t) ? new Rect2d(l, t, r - l, bot - t) : new Rect2d(0, 0, 0, 0);
    }

    public static Rect2d UnionRects(Rect2d a, Rect2d b)
    {
        if (a.IsEmpty) return b;
        if (b.IsEmpty) return a;
        double l = System.Math.Min(a.Left, b.Left);
        double t = System.Math.Min(a.Top, b.Top);
        double r = System.Math.Max(a.Right, b.Right);
        double bot = System.Math.Max(a.Bottom, b.Bottom);
        return new Rect2d(l, t, r - l, bot - t);
    }

    private static void DespeckleSmallComponents(BinaryImage bw, int x0, int y0, int x1, int y1, int minPixels)
    {
        int w = bw.Width;
        int h = bw.Height;
        bool[] visited = new bool[w * h];
        List<(int X, int Y)> component = new(64);
        Queue<(int X, int Y)> queue = new();

        for (int y = y0; y < y1; y++)
        {
            for (int x = x0; x < x1; x++)
            {
                int idx = y * w + x;
                if (visited[idx] || !bw.GetPixel(x, y))
                {
                    continue;
                }

                component.Clear();
                visited[idx] = true;
                queue.Enqueue((x, y));

                while (queue.Count > 0)
                {
                    var (cx, cy) = queue.Dequeue();
                    component.Add((cx, cy));

                    for (int dy = -1; dy <= 1; dy++)
                    {
                        int ny = cy + dy;
                        if (ny < y0 || ny >= y1) continue;
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int nx = cx + dx;
                            if (nx < x0 || nx >= x1) continue;
                            int nIdx = ny * w + nx;
                            if (!visited[nIdx] && bw.GetPixel(nx, ny))
                            {
                                visited[nIdx] = true;
                                queue.Enqueue((nx, ny));
                            }
                        }
                    }
                }

                if (component.Count < minPixels)
                {
                    foreach (var (px, py) in component)
                    {
                        bw.SetWhite(px, py);
                    }
                }
            }
        }
    }
}
