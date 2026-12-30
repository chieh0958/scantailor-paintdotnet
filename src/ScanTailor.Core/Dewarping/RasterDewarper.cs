using System;
using System.Numerics;
using System.Threading.Tasks;
using ScanTailor.Core.ImageProc;
using ScanTailor.Core.Math;

namespace ScanTailor.Core.Dewarping;

/// <summary>
/// Faithful port of ScanTailor Advanced's dewarping::RasterDewarper (INTERP_AREA_MAPPING with 32x subpixel grid).
/// Produces ultra-crisp unwarped scanned text and halftones without aliasing or blur.
/// </summary>
public static class RasterDewarper
{
    public static BgraImage Dewarp(
        BgraImage src,
        int dstWidth,
        int dstHeight,
        CylindricalSurfaceDewarper distortionModel,
        Rect2d modelDomain,
        Bgra32 bgColor,
        bool clipOutsideModelDomain = false)
    {
        if (modelDomain.IsEmpty)
        {
            throw new ArgumentException("RasterDewarper: modelDomain is empty.", nameof(modelDomain));
        }

        BgraImage dst = new(dstWidth, dstHeight);
        uint bgPacked = bgColor.ToUInt32();

        double modelDomainLeft = modelDomain.Left;
        double modelXScale = 1.0 / (modelDomain.Right - modelDomain.Left);
        float modelDomainTop = (float)modelDomain.Top;
        float modelYScale = (float)(1.0 / (modelDomain.Bottom - modelDomain.Top));

        // Precompute Generatrix parameters for all dstX in [0 .. dstWidth] sequentially using Hint acceleration
        var generatrices = new CylindricalSurfaceDewarper.Generatrix[dstWidth + 1];
        CylindricalSurfaceDewarper.State state = new();
        for (int dstX = 0; dstX <= dstWidth; dstX++)
        {
            double modelX = (dstX - modelDomainLeft) * modelXScale;
            generatrices[dstX] = distortionModel.MapGeneratrix(modelX, state);
        }

        // Parallelize across horizontal column chunks
        int numChunks = System.Math.Max(1, System.Math.Min(Environment.ProcessorCount * 2, dstWidth / 16));
        int chunkWidth = (dstWidth + numChunks - 1) / numChunks;

        Parallel.For(0, numChunks, chunkIdx =>
        {
            int xStart = chunkIdx * chunkWidth;
            int xEnd = System.Math.Min(dstWidth, xStart + chunkWidth);
            if (xStart >= xEnd) return;

            Vector2[] prevCol = new Vector2[dstHeight + 1];
            Vector2[] nextCol = new Vector2[dstHeight + 1];

            ComputeGridColumn(generatrices[xStart], dstHeight, modelDomainTop, modelYScale, prevCol);

            for (int dstX = xStart + 1; dstX <= xEnd; dstX++)
            {
                ComputeGridColumn(generatrices[dstX], dstHeight, modelDomainTop, modelYScale, nextCol);

                int outX = dstX - 1;
                double modelXCenter = (outX + 0.5 - modelDomainLeft) * modelXScale;
                if (clipOutsideModelDomain && (modelXCenter < 0.0 || modelXCenter > 1.0))
                {
                    for (int y = 0; y < dstHeight; y++)
                    {
                        dst.Data[y * dstWidth + outX] = bgPacked;
                    }
                }
                else
                {
                    AreaMapGeneratrix(
                        src.Data, src.Width, src.Height,
                        dst.Data, outX, dstWidth, dstHeight,
                        bgColor, bgPacked, prevCol, nextCol,
                        clipOutsideModelDomain, modelDomainTop, modelYScale);
                }

                (prevCol, nextCol) = (nextCol, prevCol);
            }
        });

        return dst;
    }

    private static void ComputeGridColumn(
        CylindricalSurfaceDewarper.Generatrix gtx,
        int dstHeight,
        float modelDomainTop,
        float modelYScale,
        Vector2[] outColumn)
    {
        Vector2 origin = new((float)gtx.ImgLine.P1.X, (float)gtx.ImgLine.P1.Y);
        Vector2 vec = new((float)(gtx.ImgLine.P2.X - gtx.ImgLine.P1.X), (float)(gtx.ImgLine.P2.Y - gtx.ImgLine.P1.Y));
        float h0 = (float)gtx.Pln2Img.H0;
        float h1 = (float)gtx.Pln2Img.H1;
        float h2 = (float)gtx.Pln2Img.H2;
        float h3 = (float)gtx.Pln2Img.H3;

        for (int dstY = 0; dstY <= dstHeight; dstY++)
        {
            float modelY = (dstY - modelDomainTop) * modelYScale;
            float s = (h0 * modelY + h1) / (h2 * modelY + h3);
            outColumn[dstY] = origin + vec * s;
        }
    }

    private static void AreaMapGeneratrix(
        uint[] srcData,
        int sw,
        int sh,
        uint[] dstData,
        int dstX,
        int dstStride,
        int dstHeight,
        Bgra32 bgColor,
        uint bgPacked,
        Vector2[] prevGridCol,
        Vector2[] nextGridCol,
        bool clipOutsideModelDomain,
        float modelDomainTop,
        float modelYScale)
    {
        Span<Vector2> quad32 = stackalloc Vector2[4];
        int dstOffset = dstX;

        for (int dstY = 0; dstY < dstHeight; dstY++, dstOffset += dstStride)
        {
            if (clipOutsideModelDomain)
            {
                float modelYCenter = (dstY + 0.5f - modelDomainTop) * modelYScale;
                if (modelYCenter < 0f || modelYCenter > 1f)
                {
                    dstData[dstOffset] = bgPacked;
                    continue;
                }
            }

            Vector2 l0 = prevGridCol[dstY];
            Vector2 l1 = prevGridCol[dstY + 1];
            Vector2 r0 = nextGridCol[dstY];
            Vector2 r1 = nextGridCol[dstY + 1];

            quad32[0] = 16.0f * (l0 + r0);
            quad32[1] = 16.0f * (r0 + r1);
            quad32[2] = 16.0f * (r1 + l1);
            quad32[3] = 16.0f * (l0 + l1);

            float fLeft = quad32[0].X;
            float fTop = quad32[0].Y;
            float fRight = fLeft;
            float fBottom = fTop;

            for (int i = 1; i < 4; i++)
            {
                Vector2 pt = quad32[i];
                if (pt.X < fLeft) fLeft = pt.X;
                else if (pt.X > fRight) fRight = pt.X;
                if (pt.Y < fTop) fTop = pt.Y;
                else if (pt.Y > fBottom) fBottom = pt.Y;
            }

            if (!float.IsFinite(fLeft) || !float.IsFinite(fTop) || !float.IsFinite(fRight) || !float.IsFinite(fBottom) ||
                fTop < -32.0f * 10000.0f || fLeft < -32.0f * 10000.0f ||
                fBottom > 32.0f * (sh + 10000.0f) || fRight > 32.0f * (sw + 10000.0f))
            {
                dstData[dstOffset] = bgPacked;
                continue;
            }

            int src32Left = (int)MathF.Floor(fLeft);
            int src32Right = (int)MathF.Ceiling(fRight);
            int src32Top = (int)MathF.Floor(fTop);
            int src32Bottom = (int)MathF.Ceiling(fBottom);
            if (src32Right <= src32Left) src32Right = src32Left + 1;
            if (src32Bottom <= src32Top) src32Bottom = src32Top + 1;

            int srcLeft = src32Left >> 5;
            int srcRight = (src32Right - 1) >> 5;
            int srcTop = src32Top >> 5;
            int srcBottom = (src32Bottom - 1) >> 5;

            if (srcBottom < 0 || srcRight < 0 || srcLeft >= sw || srcTop >= sh)
            {
                dstData[dstOffset] = bgPacked;
                continue;
            }

            long backgroundArea = 0;

            if (srcTop < 0)
            {
                long topFrac = 32 - (src32Top & 31);
                long horFrac = src32Right - src32Left;
                backgroundArea += topFrac * horFrac;
                long fullVer = -1 - srcTop;
                backgroundArea += horFrac * (fullVer << 5);
                srcTop = 0;
                src32Top = 0;
            }
            if (srcBottom >= sh)
            {
                long bottomFrac = src32Bottom - (srcBottom << 5);
                long horFrac = src32Right - src32Left;
                backgroundArea += bottomFrac * horFrac;
                long fullVer = srcBottom - sh;
                backgroundArea += horFrac * (fullVer << 5);
                srcBottom = sh - 1;
                src32Bottom = sh << 5;
            }
            if (srcLeft < 0)
            {
                long leftFrac = 32 - (src32Left & 31);
                long vertFrac = src32Bottom - src32Top;
                backgroundArea += leftFrac * vertFrac;
                long fullHor = -1 - srcLeft;
                backgroundArea += vertFrac * (fullHor << 5);
                srcLeft = 0;
                src32Left = 0;
            }
            if (srcRight >= sw)
            {
                long rightFrac = src32Right - (srcRight << 5);
                long vertFrac = src32Bottom - src32Top;
                backgroundArea += rightFrac * vertFrac;
                long fullHor = srcRight - sw;
                backgroundArea += vertFrac * (fullHor << 5);
                srcRight = sw - 1;
                src32Right = sw << 5;
            }

            long srcArea = (long)(src32Bottom - src32Top) * (src32Right - src32Left);
            if (srcArea <= 0)
            {
                dstData[dstOffset] = bgPacked;
                continue;
            }

            ArgbAreaMixer mixer = default;
            if (backgroundArea > 0)
            {
                mixer.Add(bgPacked, backgroundArea);
            }

            long leftFraction = 32 - (src32Left & 31);
            long topFraction = 32 - (src32Top & 31);
            long rightFraction = src32Right - (srcRight << 5);
            long bottomFraction = src32Bottom - (srcBottom << 5);

            int srcLine = srcTop * sw;

            if (srcTop == srcBottom)
            {
                if (srcLeft == srcRight)
                {
                    uint c = srcData[srcLine + srcLeft];
                    if (backgroundArea == 0)
                    {
                        dstData[dstOffset] = c;
                        continue;
                    }
                    mixer.Add(c, srcArea);
                }
                else
                {
                    long vertFrac = src32Bottom - src32Top;
                    long leftArea = vertFrac * leftFraction;
                    long midArea = vertFrac << 5;
                    long rightArea = vertFrac * rightFraction;

                    mixer.Add(srcData[srcLine + srcLeft], leftArea);
                    for (int sx = srcLeft + 1; sx < srcRight; sx++)
                    {
                        mixer.Add(srcData[srcLine + sx], midArea);
                    }
                    mixer.Add(srcData[srcLine + srcRight], rightArea);
                }
            }
            else if (srcLeft == srcRight)
            {
                long horFrac = src32Right - src32Left;
                long topArea = horFrac * topFraction;
                long midArea = horFrac << 5;
                long bottomArea = horFrac * bottomFraction;

                int idx = srcLine + srcLeft;
                mixer.Add(srcData[idx], topArea);
                idx += sw;
                for (int sy = srcTop + 1; sy < srcBottom; sy++, idx += sw)
                {
                    mixer.Add(srcData[idx], midArea);
                }
                mixer.Add(srcData[idx], bottomArea);
            }
            else
            {
                long topArea = topFraction << 5;
                long bottomArea = bottomFraction << 5;
                long leftArea = leftFraction << 5;
                long rightArea = rightFraction << 5;
                long tlArea = topFraction * leftFraction;
                long trArea = topFraction * rightFraction;
                long blArea = bottomFraction * leftFraction;
                long brArea = bottomFraction * rightFraction;

                mixer.Add(srcData[srcLine + srcLeft], tlArea);
                for (int sx = srcLeft + 1; sx < srcRight; sx++)
                {
                    mixer.Add(srcData[srcLine + sx], topArea);
                }
                mixer.Add(srcData[srcLine + srcRight], trArea);

                srcLine += sw;
                for (int sy = srcTop + 1; sy < srcBottom; sy++, srcLine += sw)
                {
                    mixer.Add(srcData[srcLine + srcLeft], leftArea);
                    for (int sx = srcLeft + 1; sx < srcRight; sx++)
                    {
                        mixer.Add(srcData[srcLine + sx], 32 * 32);
                    }
                    mixer.Add(srcData[srcLine + srcRight], rightArea);
                }

                mixer.Add(srcData[srcLine + srcLeft], blArea);
                for (int sx = srcLeft + 1; sx < srcRight; sx++)
                {
                    mixer.Add(srcData[srcLine + sx], bottomArea);
                }
                mixer.Add(srcData[srcLine + srcRight], brArea);
            }

            dstData[dstOffset] = mixer.Mix(srcArea + backgroundArea);
        }
    }

    private struct ArgbAreaMixer
    {
        private long _sumB, _sumG, _sumR, _sumA, _sumAlphaWeight;

        public void Add(uint packed, long weight)
        {
            if (weight <= 0) return;
            long b = packed & 0xFF;
            long g = (packed >> 8) & 0xFF;
            long r = (packed >> 16) & 0xFF;
            long a = (packed >> 24) & 0xFF;

            // Premultiplied alpha weighting matching ScanTailor's ArgbColorMixer
            long aw = a * weight;
            _sumB += b * aw;
            _sumG += g * aw;
            _sumR += r * aw;
            _sumA += aw;
            _sumAlphaWeight += aw;
        }

        public readonly uint Mix(long totalWeight)
        {
            if (totalWeight <= 0 || _sumAlphaWeight <= 0)
            {
                return 0;
            }

            uint a = (uint)System.Math.Clamp((_sumA + totalWeight / 2) / totalWeight, 0, 255);
            uint b = (uint)System.Math.Clamp((_sumB + _sumAlphaWeight / 2) / _sumAlphaWeight, 0, 255);
            uint g = (uint)System.Math.Clamp((_sumG + _sumAlphaWeight / 2) / _sumAlphaWeight, 0, 255);
            uint r = (uint)System.Math.Clamp((_sumR + _sumAlphaWeight / 2) / _sumAlphaWeight, 0, 255);
            return b | (g << 8) | (r << 16) | (a << 24);
        }
    }
}
