using System;
using System.Collections.Generic;
using System.Numerics;

namespace ScanTailor.Core.ImageProc;

public readonly record struct Bgra32(byte B, byte G, byte R, byte A)
{
    public static Bgra32 White => new(255, 255, 255, 255);
    public static Bgra32 Transparent => new(255, 255, 255, 0);

    public uint ToUInt32() => (uint)(B | (G << 8) | (R << 16) | (A << 24));

    public static Bgra32 FromUInt32(uint v) =>
        new((byte)(v & 0xFF), (byte)((v >> 8) & 0xFF), (byte)((v >> 16) & 0xFF), (byte)((v >> 24) & 0xFF));

    public byte ToGray() => (byte)((R * 77 + G * 150 + B * 29 + 128) >> 8);
}

public sealed class BgraImage
{
    public int Width { get; }
    public int Height { get; }
    public uint[] Data { get; }

    public BgraImage(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        Width = width;
        Height = height;
        Data = new uint[width * height];
    }

    public BgraImage(int width, int height, uint[] data)
    {
        Width = width;
        Height = height;
        Data = data;
    }

    public Bgra32 this[int x, int y]
    {
        get => Bgra32.FromUInt32(Data[y * Width + x]);
        set => Data[y * Width + x] = value.ToUInt32();
    }

    public void Fill(Bgra32 color) => Array.Fill(Data, color.ToUInt32());

    public GrayImage ToGrayscale(Bgra32? transparentBackdrop = null)
    {
        Bgra32 backdrop = transparentBackdrop ?? Bgra32.White;
        GrayImage gray = new(Width, Height);
        byte[] dst = gray.Data;
        uint[] src = Data;
        for (int i = 0; i < src.Length; i++)
        {
            Bgra32 c = Bgra32.FromUInt32(src[i]);
            if (c.A == 255)
            {
                dst[i] = c.ToGray();
            }
            else if (c.A == 0)
            {
                dst[i] = backdrop.ToGray();
            }
            else
            {
                int a = c.A;
                int invA = 255 - a;
                int r = (c.R * a + backdrop.R * invA + 127) / 255;
                int g = (c.G * a + backdrop.G * invA + 127) / 255;
                int b = (c.B * a + backdrop.B * invA + 127) / 255;
                dst[i] = (byte)((r * 77 + g * 150 + b * 29 + 128) >> 8);
            }
        }
        return gray;
    }

    /// <summary>
    /// Estimates the dominant paper background color (similar to ScanTailor's BackgroundColorCalculator).
    /// </summary>
    public Bgra32 EstimateBackgroundColor()
    {
        Span<int> histLuma = stackalloc int[256];
        int stepY = System.Math.Max(1, Height / 200);
        int stepX = System.Math.Max(1, Width / 200);

        for (int y = 0; y < Height; y += stepY)
        {
            int row = y * Width;
            for (int x = 0; x < Width; x += stepX)
            {
                Bgra32 c = Bgra32.FromUInt32(Data[row + x]);
                if (c.A >= 128)
                {
                    histLuma[c.ToGray()]++;
                }
            }
        }

        // Find dominant bright peak (upper 60% of histogram or overall peak)
        int bestBucket = 255;
        int bestCount = -1;
        for (int b = 96; b < 256; b++)
        {
            int smoothed = histLuma[System.Math.Max(0, b - 1)] + 2 * histLuma[b] + histLuma[System.Math.Min(255, b + 1)];
            if (smoothed >= bestCount)
            {
                bestCount = smoothed;
                bestBucket = b;
            }
        }

        if (bestCount <= 0)
        {
            return Bgra32.White;
        }

        long sumR = 0, sumG = 0, sumB = 0, count = 0;
        for (int y = 0; y < Height; y += stepY)
        {
            int row = y * Width;
            for (int x = 0; x < Width; x += stepX)
            {
                Bgra32 c = Bgra32.FromUInt32(Data[row + x]);
                if (c.A >= 128 && System.Math.Abs(c.ToGray() - bestBucket) <= 10)
                {
                    sumR += c.R;
                    sumG += c.G;
                    sumB += c.B;
                    count++;
                }
            }
        }

        return count == 0
            ? Bgra32.White
            : new Bgra32((byte)(sumB / count), (byte)(sumG / count), (byte)(sumR / count), 255);
    }
}

public sealed class GrayImage
{
    public int Width { get; }
    public int Height { get; }
    public byte[] Data { get; }

    public GrayImage(int width, int height)
    {
        Width = width;
        Height = height;
        Data = new byte[width * height];
    }

    public byte this[int x, int y]
    {
        get => Data[y * Width + x];
        set => Data[y * Width + x] = value;
    }

    public byte ComputeOtsuThreshold()
    {
        Span<int> hist = stackalloc int[256];
        foreach (byte v in Data)
        {
            hist[v]++;
        }

        long total = Data.Length;
        double sumAll = 0.0;
        for (int i = 0; i < 256; i++)
        {
            sumAll += (double)i * hist[i];
        }

        double sumB = 0.0;
        long wB = 0;
        double maxVar = -1.0;
        int threshold = 128;

        for (int t = 0; t < 256; t++)
        {
            wB += hist[t];
            if (wB == 0) continue;
            long wF = total - wB;
            if (wF == 0) break;

            sumB += (double)t * hist[t];
            double mB = sumB / wB;
            double mF = (sumAll - sumB) / wF;
            double diff = mB - mF;
            double between = (double)wB * wF * diff * diff;
            if (between > maxVar)
            {
                maxVar = between;
                threshold = t;
            }
        }

        return (byte)threshold;
    }

    public BinaryImage ToBinaryOtsu()
    {
        byte threshold = ComputeOtsuThreshold();
        BinaryImage bin = new(Width, Height);
        for (int y = 0; y < Height; y++)
        {
            int row = y * Width;
            for (int x = 0; x < Width; x++)
            {
                if (Data[row + x] <= threshold)
                {
                    bin.SetBlack(x, y);
                }
            }
        }
        return bin;
    }

    /// <summary>
    /// Adaptive Sauvola/Wolf local binarization using integral images (matching ScanTailor's binarizeWolf).
    /// </summary>
    public BinaryImage ToBinaryWolf(int windowSize = 31, double k = 0.3)
    {
        int w = Width;
        int h = Height;
        int stride = w + 1;
        long[] integral = new long[(w + 1) * (h + 1)];
        long[] integralSq = new long[(w + 1) * (h + 1)];

        byte minGray = 255;
        for (int y = 0; y < h; y++)
        {
            long rowSum = 0;
            long rowSumSq = 0;
            int srcRow = y * w;
            int prevIntRow = y * stride;
            int curIntRow = (y + 1) * stride;
            for (int x = 0; x < w; x++)
            {
                byte g = Data[srcRow + x];
                if (g < minGray) minGray = g;
                rowSum += g;
                rowSumSq += g * g;
                integral[curIntRow + x + 1] = integral[prevIntRow + x + 1] + rowSum;
                integralSq[curIntRow + x + 1] = integralSq[prevIntRow + x + 1] + rowSumSq;
            }
        }

        int half = windowSize / 2;
        float[] means = new float[w * h];
        float[] stds = new float[w * h];
        double maxStd = 1e-5;

        for (int y = 0; y < h; y++)
        {
            int y0 = System.Math.Max(0, y - half);
            int y1 = System.Math.Min(h, y + half + 1);
            for (int x = 0; x < w; x++)
            {
                int x0 = System.Math.Max(0, x - half);
                int x1 = System.Math.Min(w, x + half + 1);
                int area = (x1 - x0) * (y1 - y0);

                long sum = integral[y1 * stride + x1] - integral[y0 * stride + x1] - integral[y1 * stride + x0] + integral[y0 * stride + x0];
                long sumSq = integralSq[y1 * stride + x1] - integralSq[y0 * stride + x1] - integralSq[y1 * stride + x0] + integralSq[y0 * stride + x0];

                double mean = (double)sum / area;
                double variance = System.Math.Max(0.0, (double)sumSq / area - mean * mean);
                double std = System.Math.Sqrt(variance);
                if (std > maxStd) maxStd = std;

                int idx = y * w + x;
                means[idx] = (float)mean;
                stds[idx] = (float)std;
            }
        }

        BinaryImage bin = new(w, h);
        for (int y = 0; y < h; y++)
        {
            int row = y * w;
            for (int x = 0; x < w; x++)
            {
                int idx = row + x;
                double m = means[idx];
                double s = stds[idx];
                double thresh = m - k * (1.0 - s / maxStd) * (m - minGray);
                if (Data[idx] < thresh)
                {
                    bin.SetBlack(x, y);
                }
            }
        }
        return bin;
    }

    public GrayImage DownscaleToMaxDimension(int maxDim)
    {
        int maxCur = System.Math.Max(Width, Height);
        if (maxCur <= maxDim)
        {
            GrayImage copy = new(Width, Height);
            Array.Copy(Data, copy.Data, Data.Length);
            return copy;
        }

        double scale = (double)maxDim / maxCur;
        int dstW = System.Math.Max(1, (int)System.Math.Round(Width * scale));
        int dstH = System.Math.Max(1, (int)System.Math.Round(Height * scale));
        GrayImage dst = new(dstW, dstH);

        for (int dy = 0; dy < dstH; dy++)
        {
            int sy0 = dy * Height / dstH;
            int sy1 = System.Math.Max(sy0 + 1, (dy + 1) * Height / dstH);
            for (int dx = 0; dx < dstW; dx++)
            {
                int sx0 = dx * Width / dstW;
                int sx1 = System.Math.Max(sx0 + 1, (dx + 1) * Width / dstW);
                int sum = 0;
                int cnt = 0;
                for (int sy = sy0; sy < sy1; sy++)
                {
                    int row = sy * Width;
                    for (int sx = sx0; sx < sx1; sx++)
                    {
                        sum += Data[row + sx];
                        cnt++;
                    }
                }
                dst.Data[dy * dstW + dx] = (byte)(sum / System.Math.Max(1, cnt));
            }
        }
        return dst;
    }
}

/// <summary>
/// Packed 32-bit MSB-first BinaryImage matching ScanTailor Advanced's imageproc::BinaryImage
/// (1 = BLACK / foreground ink, 0 = WHITE / background paper).
/// </summary>
public sealed class BinaryImage
{
    public int Width { get; }
    public int Height { get; }
    public int WordsPerLine { get; }
    public uint[] Data { get; }

    public BinaryImage(int width, int height)
    {
        Width = width;
        Height = height;
        WordsPerLine = (width + 31) >> 5;
        Data = new uint[WordsPerLine * height];
    }

    private BinaryImage(int width, int height, int wpl, uint[] data)
    {
        Width = width;
        Height = height;
        WordsPerLine = wpl;
        Data = data;
    }

    public BinaryImage Clone()
    {
        uint[] copy = new uint[Data.Length];
        Array.Copy(Data, copy, Data.Length);
        return new BinaryImage(Width, Height, WordsPerLine, copy);
    }

    public void Clear() => Array.Clear(Data, 0, Data.Length);

    public bool GetPixel(int x, int y) =>
        (Data[y * WordsPerLine + (x >> 5)] & (0x80000000u >> (x & 31))) != 0;

    public void SetBlack(int x, int y) =>
        Data[y * WordsPerLine + (x >> 5)] |= 0x80000000u >> (x & 31);

    public void SetWhite(int x, int y) =>
        Data[y * WordsPerLine + (x >> 5)] &= ~(0x80000000u >> (x & 31));

    /// <summary>
    /// 2x downsampling with black pixel count threshold in [1..4] per 2x2 block.
    /// Exact match to ScanTailor's ReduceThreshold::reduce.
    /// </summary>
    public BinaryImage ReduceThreshold(int threshold)
    {
        if (Width < 2 || Height < 2)
        {
            return Clone();
        }

        int dstW = Width / 2;
        int dstH = Height / 2;
        BinaryImage dst = new(dstW, dstH);

        for (int dy = 0; dy < dstH; dy++)
        {
            int sy0 = dy * 2;
            int sy1 = sy0 + 1;
            for (int dx = 0; dx < dstW; dx++)
            {
                int sx0 = dx * 2;
                int count = (GetPixel(sx0, sy0) ? 1 : 0)
                          + (GetPixel(sx0 + 1, sy0) ? 1 : 0)
                          + (GetPixel(sx0, sy1) ? 1 : 0)
                          + (GetPixel(sx0 + 1, sy1) ? 1 : 0);
                if (count >= threshold)
                {
                    dst.SetBlack(dx, dy);
                }
            }
        }
        return dst;
    }

    /// <summary>
    /// Exact word-aligned vertical shear from ScanTailor's Shear.cpp (vShearFromTo with WHITE background).
    /// Because vertical shear shifts entire columns by integer dy, word-level column masking or bit-ops
    /// makes this super fast!
    /// </summary>
    public void VerticalShearInto(BinaryImage dst, double shear, double xOrigin)
    {
        dst.Clear();
        int width = Width;
        int height = Height;
        int wpl = WordsPerLine;

        double shift = 0.5 + shear * (0.5 - xOrigin);
        int shift1 = (int)System.Math.Floor(shift);
        int x1 = 0;
        int x2 = 0;

        while (true)
        {
            x2++;
            shift += shear;
            int shift2 = (int)System.Math.Floor(shift);
            if (shift1 != shift2 || x2 == width)
            {
                if (System.Math.Abs(shift1) < height)
                {
                    int srcYStart = shift1 < 0 ? -shift1 : 0;
                    int dstYStart = shift1 > 0 ? shift1 : 0;
                    int copyHeight = height - System.Math.Abs(shift1);
                    CopyColumnSpan(this, dst, x1, x2, srcYStart, dstYStart, copyHeight, wpl);
                }

                if (x2 == width)
                {
                    break;
                }

                x1 = x2;
                shift1 = shift2;
            }
        }
    }

    private static void CopyColumnSpan(
        BinaryImage src,
        BinaryImage dst,
        int xBegin,
        int xEndExclusive,
        int srcY0,
        int dstY0,
        int rows,
        int wpl)
    {
        int firstWord = xBegin >> 5;
        int lastWord = (xEndExclusive - 1) >> 5;

        uint firstMask = 0xFFFFFFFFu >> (xBegin & 31);
        uint lastMask = 0xFFFFFFFFu << (31 - ((xEndExclusive - 1) & 31));

        uint[] sData = src.Data;
        uint[] dData = dst.Data;

        if (firstWord == lastWord)
        {
            uint mask = firstMask & lastMask;
            int sIdx = srcY0 * wpl + firstWord;
            int dIdx = dstY0 * wpl + firstWord;
            for (int r = 0; r < rows; r++, sIdx += wpl, dIdx += wpl)
            {
                dData[dIdx] |= sData[sIdx] & mask;
            }
        }
        else
        {
            for (int r = 0; r < rows; r++)
            {
                int sRow = (srcY0 + r) * wpl;
                int dRow = (dstY0 + r) * wpl;
                dData[dRow + firstWord] |= sData[sRow + firstWord] & firstMask;
                for (int w = firstWord + 1; w < lastWord; w++)
                {
                    dData[dRow + w] = sData[sRow + w];
                }
                dData[dRow + lastWord] |= sData[sRow + lastWord] & lastMask;
            }
        }
    }

    /// <summary>
    /// Computes SkewFinder's row-difference-squared projection variance score.
    /// Exact match to SkewFinder::calcScore.
    /// </summary>
    public double CalcSkewScore()
    {
        if (Width == 0 || Height == 0) return 0.0;

        int lastWordIdx = (Width - 1) >> 5;
        uint lastWordMask = 0xFFFFFFFFu << (31 - ((Width - 1) & 31));
        double score = 0.0;
        int lastLineBlack = 0;
        int lineOffset = 0;

        for (int y = 0; y < Height; y++, lineOffset += WordsPerLine)
        {
            int numBlack = 0;
            for (int i = 0; i < lastWordIdx; i++)
            {
                numBlack += BitOperations.PopCount(Data[lineOffset + i]);
            }
            numBlack += BitOperations.PopCount(Data[lineOffset + lastWordIdx] & lastWordMask);

            if (y != 0)
            {
                double diff = numBlack - lastLineBlack;
                score += diff * diff;
            }
            lastLineBlack = numBlack;
        }
        return score;
    }

    /// <summary>
    /// Morphological brick opening on BLACK pixels using integral image (O(W*H) independent of brick size).
    /// Used by deskew::Task::cleanup to remove thick horizontal scanner shadows before skew detection.
    /// </summary>
    public BinaryImage OpenBrickBlack(int brickW, int brickH)
    {
        brickW = System.Math.Clamp(brickW, 1, Width);
        brickH = System.Math.Clamp(brickH, 1, Height);
        if (brickW <= 1 && brickH <= 1) return Clone();

        // Erode: a block is 1 iff all brickW*brickH pixels are 1.
        int[] integral = BuildIntegral();
        int stride = Width + 1;
        int halfW0 = brickW / 2;
        int halfH0 = brickH / 2;

        BinaryImage eroded = new(Width, Height);
        for (int y = 0; y < Height; y++)
        {
            int y0 = y - halfH0;
            int y1 = y0 + brickH;
            if (y0 < 0 || y1 > Height) continue; // Outside padded with WHITE (0) -> eroded is 0
            for (int x = 0; x < Width; x++)
            {
                int x0 = x - halfW0;
                int x1 = x0 + brickW;
                if (x0 < 0 || x1 > Width) continue;
                int sum = integral[y1 * stride + x1] - integral[y0 * stride + x1] - integral[y1 * stride + x0] + integral[y0 * stride + x0];
                if (sum == brickW * brickH)
                {
                    eroded.SetBlack(x, y);
                }
            }
        }

        // Dilate: a pixel is 1 iff at least one eroded pixel in its brick neighborhood is 1.
        int[] erodedInt = eroded.BuildIntegral();
        int rW1 = brickW - 1 - halfW0;
        int rH1 = brickH - 1 - halfH0;
        BinaryImage opened = new(Width, Height);
        for (int y = 0; y < Height; y++)
        {
            int y0 = System.Math.Max(0, y - rH1);
            int y1 = System.Math.Min(Height, y + halfH0 + 1);
            for (int x = 0; x < Width; x++)
            {
                int x0 = System.Math.Max(0, x - rW1);
                int x1 = System.Math.Min(Width, x + halfW0 + 1);
                int sum = erodedInt[y1 * stride + x1] - erodedInt[y0 * stride + x1] - erodedInt[y1 * stride + x0] + erodedInt[y0 * stride + x0];
                if (sum > 0)
                {
                    opened.SetBlack(x, y);
                }
            }
        }

        return opened;
    }

    public BinaryImage UpscaleTo(int targetWidth, int targetHeight)
    {
        BinaryImage dst = new(targetWidth, targetHeight);
        for (int y = 0; y < targetHeight; y++)
        {
            int sy = System.Math.Min(Height - 1, y * Height / targetHeight);
            for (int x = 0; x < targetWidth; x++)
            {
                int sx = System.Math.Min(Width - 1, x * Width / targetWidth);
                if (GetPixel(sx, sy))
                {
                    dst.SetBlack(x, y);
                }
            }
        }
        return dst;
    }

    /// <summary>
    /// 8-connected morphological reconstruction (seedFill(seed, mask, CONN8)) + subtraction from mask.
    /// </summary>
    public void SubtractConnectedGarbage(BinaryImage seed)
    {
        Queue<(int X, int Y)> queue = new();
        for (int y = 0; y < Height; y++)
        {
            for (int x = 0; x < Width; x++)
            {
                if (seed.GetPixel(x, y) && GetPixel(x, y))
                {
                    SetWhite(x, y);
                    queue.Enqueue((x, y));
                }
            }
        }

        while (queue.Count > 0)
        {
            var (cx, cy) = queue.Dequeue();
            for (int dy = -1; dy <= 1; dy++)
            {
                int ny = cy + dy;
                if ((uint)ny >= (uint)Height) continue;
                for (int dx = -1; dx <= 1; dx++)
                {
                    int nx = cx + dx;
                    if ((uint)nx >= (uint)Width) continue;
                    if (GetPixel(nx, ny))
                    {
                        SetWhite(nx, ny);
                        queue.Enqueue((nx, ny));
                    }
                }
            }
        }
    }

    private int[] BuildIntegral()
    {
        int stride = Width + 1;
        int[] integral = new int[(Width + 1) * (Height + 1)];
        for (int y = 0; y < Height; y++)
        {
            int rowSum = 0;
            int prevRow = y * stride;
            int curRow = (y + 1) * stride;
            for (int x = 0; x < Width; x++)
            {
                if (GetPixel(x, y)) rowSum++;
                integral[curRow + x + 1] = integral[prevRow + x + 1] + rowSum;
            }
        }
        return integral;
    }
}
