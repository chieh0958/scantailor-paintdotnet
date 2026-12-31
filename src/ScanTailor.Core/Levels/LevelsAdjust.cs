using System;
using System.Threading.Tasks;
using ScanTailor.Core.ImageProc;

namespace ScanTailor.Core.Levels;

/// <summary>
/// Per-channel levels parameters matching Paint.NET's Levels adjustment:
/// normalized = clamp((v - InLow) / (InHigh - InLow), 0, 1)
/// output     = clamp(round(OutLow + (OutHigh - OutLow) * pow(normalized, Gamma)), 0, 255)
/// Note: In Paint.NET's convention, Gamma &lt; 1.0 brightens midtones (moves output gray slider up),
/// and Gamma &gt; 1.0 darkens midtones (moves output gray slider down).
/// </summary>
public readonly record struct ChannelLevels(
    int InLow,
    int InHigh,
    double Gamma,
    int OutLow,
    int OutHigh)
{
    public const double MinGamma = 0.10;
    public const double MaxGamma = 10.00;

    public static ChannelLevels Identity => new(0, 255, 1.00, 0, 255);

    public bool IsIdentity =>
        InLow == 0 &&
        InHigh == 255 &&
        System.Math.Abs(Gamma - 1.0) < 1e-4 &&
        OutLow == 0 &&
        OutHigh == 255;

    public ChannelLevels Sanitize()
    {
        int inLo = System.Math.Clamp(InLow, 0, 254);
        int inHi = System.Math.Clamp(InHigh, inLo + 1, 255);
        double gamma = double.IsFinite(Gamma)
            ? System.Math.Round(System.Math.Clamp(Gamma, MinGamma, MaxGamma), 2)
            : 1.00;
        int outLo = System.Math.Clamp(OutLow, 0, 255);
        int outHi = System.Math.Clamp(OutHigh, 0, 255);
        return new ChannelLevels(inLo, inHi, gamma, outLo, outHi);
    }

    public byte MapByte(int value)
    {
        ChannelLevels s = Sanitize();
        double u;
        if (value <= s.InLow)
        {
            u = 0.0;
        }
        else if (value >= s.InHigh)
        {
            u = 1.0;
        }
        else
        {
            u = (value - s.InLow) / (double)(s.InHigh - s.InLow);
        }

        double curved = System.Math.Abs(s.Gamma - 1.0) < 1e-4
            ? u
            : System.Math.Pow(u, s.Gamma);

        double mapped = s.OutLow + (s.OutHigh - s.OutLow) * curved;
        return (byte)System.Math.Clamp((int)System.Math.Round(mapped), 0, 255);
    }

    public byte[] BuildLut()
    {
        byte[] lut = new byte[256];
        ChannelLevels s = Sanitize();
        if (s.IsIdentity)
        {
            for (int i = 0; i < 256; i++)
            {
                lut[i] = (byte)i;
            }
            return lut;
        }

        double invSpan = 1.0 / (s.InHigh - s.InLow);
        double outSpan = s.OutHigh - s.OutLow;
        bool unitGamma = System.Math.Abs(s.Gamma - 1.0) < 1e-4;

        for (int i = 0; i < 256; i++)
        {
            double u;
            if (i <= s.InLow)
            {
                u = 0.0;
            }
            else if (i >= s.InHigh)
            {
                u = 1.0;
            }
            else
            {
                u = (i - s.InLow) * invSpan;
            }

            double curved = unitGamma ? u : System.Math.Pow(u, s.Gamma);
            int outVal = (int)System.Math.Round(s.OutLow + outSpan * curved);
            lut[i] = (byte)System.Math.Clamp(outVal, 0, 255);
        }

        return lut;
    }

    /// <summary>
    /// Fractional position [0..1] (0 = bottom/0, 1 = top/255) of the output mid-gray handle on the 0..255 vertical bar.
    /// In Paint.NET, the mid-gray handle sits between OutLow and OutHigh at fraction pow(0.5, Gamma).
    /// </summary>
    public double GetOutputMidtoneNormalizedPosition()
    {
        ChannelLevels s = Sanitize();
        double frac = System.Math.Pow(0.5, s.Gamma);
        double pos255 = s.OutLow + (s.OutHigh - s.OutLow) * frac;
        return System.Math.Clamp(pos255 / 255.0, 0.0, 1.0);
    }

    /// <summary>
    /// Converts a user drag fraction between OutLow and OutHigh (u in (0..1), where 0 = OutLow, 1 = OutHigh) into Paint.NET Gamma.
    /// </summary>
    public static double GammaFromMidtoneFraction(double fractionBetweenOutLowAndHigh)
    {
        double clamped = System.Math.Clamp(fractionBetweenOutLowAndHigh, 0.001, 0.999);
        double gamma = System.Math.Log(clamped) / System.Math.Log(0.5);
        return System.Math.Round(System.Math.Clamp(gamma, MinGamma, MaxGamma), 2);
    }
}

/// <summary>
/// Full RGB 3-channel Levels configuration.
/// </summary>
public sealed record LevelsSettings(
    ChannelLevels Red,
    ChannelLevels Green,
    ChannelLevels Blue)
{
    public static LevelsSettings Identity { get; } = new(
        ChannelLevels.Identity,
        ChannelLevels.Identity,
        ChannelLevels.Identity);

    public bool IsIdentity => Red.IsIdentity && Green.IsIdentity && Blue.IsIdentity;

    public static LevelsSettings Uniform(int inLow, int inHigh, double gamma, int outLow = 0, int outHigh = 255)
    {
        ChannelLevels ch = new ChannelLevels(inLow, inHigh, gamma, outLow, outHigh).Sanitize();
        return new LevelsSettings(ch, ch, ch);
    }

    public LevelsSettings Sanitize() => new(Red.Sanitize(), Green.Sanitize(), Blue.Sanitize());

    public bool ValueEquals(LevelsSettings? other)
    {
        if (other is null) return false;
        LevelsSettings a = Sanitize();
        LevelsSettings b = other.Sanitize();
        return a.Red.InLow == b.Red.InLow &&
               a.Red.InHigh == b.Red.InHigh &&
               System.Math.Abs(a.Red.Gamma - b.Red.Gamma) < 1e-3 &&
               a.Red.OutLow == b.Red.OutLow &&
               a.Red.OutHigh == b.Red.OutHigh &&
               a.Green.InLow == b.Green.InLow &&
               a.Green.InHigh == b.Green.InHigh &&
               System.Math.Abs(a.Green.Gamma - b.Green.Gamma) < 1e-3 &&
               a.Green.OutLow == b.Green.OutLow &&
               a.Green.OutHigh == b.Green.OutHigh &&
               a.Blue.InLow == b.Blue.InLow &&
               a.Blue.InHigh == b.Blue.InHigh &&
               System.Math.Abs(a.Blue.Gamma - b.Blue.Gamma) < 1e-3 &&
               a.Blue.OutLow == b.Blue.OutLow &&
               a.Blue.OutHigh == b.Blue.OutHigh;
    }

    public string ToSignature()
    {
        LevelsSettings s = Sanitize();
        return $"{s.Red.InLow},{s.Red.InHigh},{s.Red.Gamma:F2},{s.Red.OutLow},{s.Red.OutHigh}|" +
               $"{s.Green.InLow},{s.Green.InHigh},{s.Green.Gamma:F2},{s.Green.OutLow},{s.Green.OutHigh}|" +
               $"{s.Blue.InLow},{s.Blue.InHigh},{s.Blue.Gamma:F2},{s.Blue.OutLow},{s.Blue.OutHigh}";
    }
}

/// <summary>
/// 256-bin RGB histogram + output LUT projection and Auto-Levels calculation.
/// </summary>
public sealed class HistogramRgb
{
    public long[] Red { get; } = new long[256];
    public long[] Green { get; } = new long[256];
    public long[] Blue { get; } = new long[256];
    public long TotalPixels { get; private set; }

    public static HistogramRgb FromImage(BgraImage image)
    {
        HistogramRgb hist = new();
        uint[] data = image.Data;
        int len = data.Length;
        long[] r = hist.Red;
        long[] g = hist.Green;
        long[] b = hist.Blue;
        long count = 0;

        for (int i = 0; i < len; i++)
        {
            uint p = data[i];
            uint alpha = p >> 24;
            if (alpha == 0)
            {
                continue;
            }
            b[p & 0xFF]++;
            g[(p >> 8) & 0xFF]++;
            r[(p >> 16) & 0xFF]++;
            count++;
        }

        // Fallback if image is completely transparent
        if (count == 0 && len > 0)
        {
            b[0] = len;
            g[0] = len;
            r[0] = len;
            count = len;
        }

        hist.TotalPixels = count;
        return hist;
    }

    /// <summary>
    /// Computes the output histogram in O(256) directly from the input histogram and LevelsSettings LUTs.
    /// </summary>
    public HistogramRgb ProjectOutput(LevelsSettings settings)
    {
        HistogramRgb outHist = new()
        {
            TotalPixels = TotalPixels
        };

        byte[] lutR = settings.Red.BuildLut();
        byte[] lutG = settings.Green.BuildLut();
        byte[] lutB = settings.Blue.BuildLut();

        for (int i = 0; i < 256; i++)
        {
            outHist.Red[lutR[i]] += Red[i];
            outHist.Green[lutG[i]] += Green[i];
            outHist.Blue[lutB[i]] += Blue[i];
        }

        return outHist;
    }

    /// <summary>
    /// Computes a clean display scale max count so extreme background paper spikes (e.g. 90% white pixels at bin 255)
    /// do not flatten text/midtone peaks to zero width.
    /// </summary>
    public double GetDisplayScaleMax()
    {
        if (TotalPixels <= 0)
        {
            return 1.0;
        }

        long[] all = new long[768];
        Array.Copy(Red, 0, all, 0, 256);
        Array.Copy(Green, 0, all, 256, 256);
        Array.Copy(Blue, 0, all, 512, 256);
        Array.Sort(all);

        // 98th percentile bin height * 1.8, floored at TotalPixels / 40
        long p98 = all[(int)(all.Length * 0.98)];
        long maxBin = all[^1];
        double robust = System.Math.Max(p98 * 1.8, TotalPixels / 40.0);
        return System.Math.Max(1.0, System.Math.Min(maxBin, robust));
    }
}

public static class LevelsAdjust
{
    public static BgraImage Apply(BgraImage source, LevelsSettings settings)
    {
        uint[] copy = new uint[source.Data.Length];
        Array.Copy(source.Data, copy, source.Data.Length);
        BgraImage dst = new(source.Width, source.Height, copy);
        ApplyInPlace(dst, settings);
        return dst;
    }

    public static void ApplyInPlace(BgraImage image, LevelsSettings settings)
    {
        LevelsSettings clean = settings.Sanitize();
        if (clean.IsIdentity)
        {
            return;
        }

        byte[] lutR = clean.Red.BuildLut();
        byte[] lutG = clean.Green.BuildLut();
        byte[] lutB = clean.Blue.BuildLut();

        int w = image.Width;
        int h = image.Height;
        uint[] data = image.Data;

        Parallel.For(0, h, y =>
        {
            int rowStart = y * w;
            int rowEnd = rowStart + w;
            for (int idx = rowStart; idx < rowEnd; idx++)
            {
                uint p = data[idx];
                uint a = p & 0xFF000000u;
                uint b = lutB[p & 0xFFu];
                uint g = lutG[(p >> 8) & 0xFFu];
                uint r = lutR[(p >> 16) & 0xFFu];
                data[idx] = a | (r << 16) | (g << 8) | b;
            }
        });
    }

    /// <summary>
    /// Computes automatic levels for the selected RGB channels from the input histogram.
    /// Document-aware: if the image is predominantly bright paper (&gt;52% pixels &gt;= 185), keeps midtone Gamma = 1.00
    /// so paper whitens cleanly without graying out; for continuous-tone photos, gently balances midtone median toward 0.5.
    /// </summary>
    public static LevelsSettings ComputeAutoLevels(
        HistogramRgb hist,
        LevelsSettings current,
        bool adjustRed = true,
        bool adjustGreen = true,
        bool adjustBlue = true)
    {
        LevelsSettings baseSet = current.Sanitize();
        if (hist.TotalPixels <= 0)
        {
            return baseSet;
        }

        ChannelLevels autoR = adjustRed ? ComputeAutoChannel(hist.Red, hist.TotalPixels) : baseSet.Red;
        ChannelLevels autoG = adjustGreen ? ComputeAutoChannel(hist.Green, hist.TotalPixels) : baseSet.Green;
        ChannelLevels autoB = adjustBlue ? ComputeAutoChannel(hist.Blue, hist.TotalPixels) : baseSet.Blue;
        return new LevelsSettings(autoR, autoG, autoB);
    }

    private static ChannelLevels ComputeAutoChannel(long[] bins, long total)
    {
        long lowCut = (long)System.Math.Max(1, System.Math.Round(total * 0.002));   // 0.2%
        long highCut = (long)System.Math.Max(1, System.Math.Round(total * 0.995));  // 99.5%
        long midCut = total / 2;

        int inLow = 0;
        long acc = 0;
        for (int i = 0; i < 255; i++)
        {
            acc += bins[i];
            if (acc >= lowCut)
            {
                inLow = i;
                break;
            }
        }

        int inHigh = 255;
        acc = 0;
        for (int i = 0; i < 256; i++)
        {
            acc += bins[i];
            if (acc >= highCut)
            {
                inHigh = i;
                break;
            }
        }

        if (inHigh <= inLow + 4)
        {
            inLow = System.Math.Clamp(inLow, 0, 250);
            inHigh = System.Math.Min(255, inLow + 5);
        }

        int median = 128;
        acc = 0;
        for (int i = 0; i < 256; i++)
        {
            acc += bins[i];
            if (acc >= midCut)
            {
                median = i;
                break;
            }
        }

        long brightCount = 0;
        for (int i = 185; i < 256; i++)
        {
            brightCount += bins[i];
        }

        bool isDocumentLike = brightCount > total * 0.52;
        double gamma = 1.00;
        if (!isDocumentLike && median > inLow + 4 && median < inHigh - 4)
        {
            double midNorm = System.Math.Clamp((median - inLow) / (double)(inHigh - inLow), 0.25, 0.75);
            gamma = System.Math.Round(
                System.Math.Clamp(System.Math.Log(0.5) / System.Math.Log(midNorm), 0.65, 1.55),
                2);
        }

        return new ChannelLevels(inLow, inHigh, gamma, 0, 255).Sanitize();
    }
}
