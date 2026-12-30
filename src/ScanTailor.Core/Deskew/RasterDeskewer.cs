using System;
using System.Threading.Tasks;
using ScanTailor.Core.ImageProc;

namespace ScanTailor.Core.Deskew;

public static class RasterDeskewer
{
    private const double Deg2Rad = System.Math.PI / 180.0;

    /// <summary>
    /// High-quality Catmull-Rom bicubic rotation around the image center.
    /// Positive angleDeg rotates the image CLOCKWISE (matching ScanTailor's postRotation).
    /// </summary>
    public static BgraImage Rotate(BgraImage src, double angleDeg, Bgra32 bgColor, bool highQualityBicubic = true)
    {
        int w = src.Width;
        int h = src.Height;

        if (System.Math.Abs(angleDeg) < 1e-6)
        {
            uint[] copy = new uint[src.Data.Length];
            Array.Copy(src.Data, copy, src.Data.Length);
            return new BgraImage(w, h, copy);
        }

        BgraImage dst = new(w, h);
        uint bgPacked = bgColor.ToUInt32();

        // Forward transform rotates clockwise by +angleDeg around (cx, cy).
        // Therefore inverse mapping (dst -> src) rotates counter-clockwise by -angleDeg:
        // sx = cx + cos(a)*(dx - cx) + sin(a)*(dy - cy)
        // sy = cy - sin(a)*(dx - cx) + cos(a)*(dy - cy)
        double rad = angleDeg * Deg2Rad;
        double cos = System.Math.Cos(rad);
        double sin = System.Math.Sin(rad);
        double cx = 0.5 * (w - 1);
        double cy = 0.5 * (h - 1);

        uint[] srcData = src.Data;
        uint[] dstData = dst.Data;

        Parallel.For(0, h, dy =>
        {
            double relY = dy - cy;
            double baseX = cx + sin * relY - cos * cx;
            double baseY = cy + cos * relY + sin * cx;
            int dstRow = dy * w;

            for (int dx = 0; dx < w; dx++)
            {
                double sx = baseX + cos * dx;
                double sy = baseY - sin * dx;

                if (sx < -0.5 || sx > w - 0.5 || sy < -0.5 || sy > h - 0.5)
                {
                    dstData[dstRow + dx] = bgPacked;
                    continue;
                }

                dstData[dstRow + dx] = highQualityBicubic
                    ? SampleBicubic(srcData, w, h, sx, sy, bgColor)
                    : SampleBilinear(srcData, w, h, sx, sy, bgColor);
            }
        });

        return dst;
    }

    private static uint SampleBilinear(uint[] src, int w, int h, double sx, double sy, Bgra32 bg)
    {
        int x0 = (int)System.Math.Floor(sx);
        int y0 = (int)System.Math.Floor(sy);
        double fx = sx - x0;
        double fy = sy - y0;

        Bgra32 c00 = GetClamped(src, w, h, x0, y0, bg);
        Bgra32 c10 = GetClamped(src, w, h, x0 + 1, y0, bg);
        Bgra32 c01 = GetClamped(src, w, h, x0, y0 + 1, bg);
        Bgra32 c11 = GetClamped(src, w, h, x0 + 1, y0 + 1, bg);

        double w00 = (1.0 - fx) * (1.0 - fy);
        double w10 = fx * (1.0 - fy);
        double w01 = (1.0 - fx) * fy;
        double w11 = fx * fy;

        byte b = ClampByte(c00.B * w00 + c10.B * w10 + c01.B * w01 + c11.B * w11);
        byte g = ClampByte(c00.G * w00 + c10.G * w10 + c01.G * w01 + c11.G * w11);
        byte r = ClampByte(c00.R * w00 + c10.R * w10 + c01.R * w01 + c11.R * w11);
        byte a = ClampByte(c00.A * w00 + c10.A * w10 + c01.A * w01 + c11.A * w11);
        return new Bgra32(b, g, r, a).ToUInt32();
    }

    private static uint SampleBicubic(uint[] src, int w, int h, double sx, double sy, Bgra32 bg)
    {
        int ix = (int)System.Math.Floor(sx);
        int iy = (int)System.Math.Floor(sy);
        double fx = sx - ix;
        double fy = sy - iy;

        Span<double> wx = stackalloc double[4];
        Span<double> wy = stackalloc double[4];
        CatmullRomWeights(fx, wx);
        CatmullRomWeights(fy, wy);

        double sumB = 0, sumG = 0, sumR = 0, sumA = 0;
        for (int j = 0; j < 4; j++)
        {
            double wj = wy[j];
            int py = iy - 1 + j;
            for (int i = 0; i < 4; i++)
            {
                double weight = wj * wx[i];
                Bgra32 c = GetClamped(src, w, h, ix - 1 + i, py, bg);
                sumB += c.B * weight;
                sumG += c.G * weight;
                sumR += c.R * weight;
                sumA += c.A * weight;
            }
        }

        return new Bgra32(ClampByte(sumB), ClampByte(sumG), ClampByte(sumR), ClampByte(sumA)).ToUInt32();
    }

    private static void CatmullRomWeights(double t, Span<double> w)
    {
        double t2 = t * t;
        double t3 = t2 * t;
        w[0] = -0.5 * t + t2 - 0.5 * t3;
        w[1] = 1.0 - 2.5 * t2 + 1.5 * t3;
        w[2] = 0.5 * t + 2.0 * t2 - 1.5 * t3;
        w[3] = -0.5 * t2 + 0.5 * t3;
    }

    private static Bgra32 GetClamped(uint[] src, int w, int h, int x, int y, Bgra32 bg)
    {
        if (x < 0 || x >= w || y < 0 || y >= h)
        {
            return bg;
        }
        return Bgra32.FromUInt32(src[y * w + x]);
    }

    private static byte ClampByte(double v)
    {
        int iv = (int)System.Math.Round(v);
        return (byte)System.Math.Clamp(iv, 0, 255);
    }
}
