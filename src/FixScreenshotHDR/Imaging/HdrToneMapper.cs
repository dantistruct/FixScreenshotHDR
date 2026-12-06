using System.Runtime.CompilerServices;
using FixScreenshotHDR.Config;

namespace FixScreenshotHDR.Imaging;

public static class HdrToneMapper
{
    private const int MaxCachedLuts = 16;
    private const float RollOffKnee = 0.85f;
    private const float RollOffKneeStrength = 1.5f;

    private static readonly object LutLock = new();
    private static readonly Dictionary<int, byte[]> LutCache = new();
    private static readonly Queue<int> LutOrder = new();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float SrgbToLinear(float c)
    {
        if (c <= 0.0f) return 0.0f;
        if (c >= 1.0f) return 1.0f;
        return c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float LinearToSrgb(float c)
    {
        if (c <= 0.0f) return 0.0f;
        if (c >= 1.0f) return 1.0f;
        return c <= 0.0031308f ? c * 12.92f : 1.055f * MathF.Pow(c, 1.0f / 2.4f) - 0.055f;
    }

    public static byte[] GetOrCreateFp16ToSrgbLut(float whiteScale)
    {
        float clampedScale = Math.Clamp(whiteScale, 0.25f, 20.0f);
        int key = (int)MathF.Round(clampedScale * 10000.0f);

        lock (LutLock)
        {
            if (LutCache.TryGetValue(key, out byte[]? cached))
            {
                return cached;
            }

            byte[] lut = BuildFp16ToSrgbLut(clampedScale);
            if (LutCache.Count >= MaxCachedLuts && LutOrder.Count > 0)
            {
                int oldestKey = LutOrder.Dequeue();
                LutCache.Remove(oldestKey);
            }

            LutCache[key] = lut;
            LutOrder.Enqueue(key);
            return lut;
        }
    }

    private static byte[] BuildFp16ToSrgbLut(float whiteScale)
    {
        byte[] lut = new byte[65536];
        float invScale = 1.0f / whiteScale;

        for (int i = 0; i < 65536; i++)
        {
            Half hf = BitConverter.UInt16BitsToHalf((ushort)i);
            float v = (float)hf;
            if (float.IsNaN(v) || v <= 0.0f)
            {
                lut[i] = 0;
                continue;
            }

            if (float.IsPositiveInfinity(v))
            {
                lut[i] = 255;
                continue;
            }

            float norm = v * invScale;
            float srgb = LinearToSrgb(norm);
            lut[i] = (byte)(srgb * 255.0f + 0.5f);
        }

        return lut;
    }

    /// <summary>
    /// Converts a mapped D3D11 staging texture into an upright BGRA32 region inside the destination canvas.
    /// </summary>
    public static unsafe void ConvertToBgra32(
        IntPtr srcPtr,
        int srcPitch,
        int texWidth,
        int texHeight,
        uint dxgiFormat,
        int colorSpace,
        int dxgiRotation,
        float whiteScale,
        ColorMode mode,
        IntPtr dstCanvasPtr,
        int dstCanvasStride,
        int dstOffsetX,
        int dstOffsetY,
        int logicalWidth,
        int logicalHeight)
    {
        int effectiveRotation = ResolveEffectiveRotation(dxgiRotation, texWidth, texHeight, logicalWidth, logicalHeight);
        float safeWhiteScale = Math.Clamp(whiteScale, 0.25f, 20.0f);

        switch (dxgiFormat)
        {
            case 10: // DXGI_FORMAT_R16G16B16A16_FLOAT (scRGB FP16)
                ConvertFp16(
                    srcPtr, srcPitch, texWidth, texHeight, effectiveRotation,
                    safeWhiteScale, mode, dstCanvasPtr, dstCanvasStride, dstOffsetX, dstOffsetY);
                break;

            case 87: // DXGI_FORMAT_B8G8R8A8_UNORM
                ConvertUnorm8(
                    srcPtr, srcPitch, texWidth, texHeight, effectiveRotation, swapRb: false,
                    dstCanvasPtr, dstCanvasStride, dstOffsetX, dstOffsetY);
                break;

            case 28: // DXGI_FORMAT_R8G8B8A8_UNORM
                ConvertUnorm8(
                    srcPtr, srcPitch, texWidth, texHeight, effectiveRotation, swapRb: true,
                    dstCanvasPtr, dstCanvasStride, dstOffsetX, dstOffsetY);
                break;

            case 24: // DXGI_FORMAT_R10G10B10A2_UNORM
                ConvertR10G10B10A2(
                    srcPtr, srcPitch, texWidth, texHeight, effectiveRotation,
                    colorSpace, safeWhiteScale, mode, dstCanvasPtr, dstCanvasStride, dstOffsetX, dstOffsetY);
                break;

            default:
                throw new NotSupportedException($"Unsupported DXGI format {dxgiFormat}.");
        }
    }

    private static int ResolveEffectiveRotation(int dxgiRotation, int texWidth, int texHeight, int logicalWidth, int logicalHeight)
    {
        if (dxgiRotation is 2 or 4)
        {
            // Standard DWM returns unrotated texture dimensions (swapped relative to logical portrait bounds).
            if (texWidth == logicalHeight && texHeight == logicalWidth)
            {
                return dxgiRotation;
            }

            // If a driver already rotated the staging surface, treat as Identity to prevent out-of-bounds access.
            return 1;
        }

        return dxgiRotation == 3 ? 3 : 1;
    }

    private static unsafe void ConvertFp16(
        IntPtr srcPtr,
        int srcPitch,
        int texWidth,
        int texHeight,
        int rotation,
        float whiteScale,
        ColorMode mode,
        IntPtr dstCanvasPtr,
        int dstCanvasStride,
        int dstOffsetX,
        int dstOffsetY)
    {
        byte[] lut = GetOrCreateFp16ToSrgbLut(whiteScale);
        float invScale = 1.0f / whiteScale;

        Half kneeHalf = (Half)(RollOffKnee * whiteScale);
        bool useKneeFastPath = mode == ColorMode.HdrHighlightRollOff && !Half.IsInfinity(kneeHalf);
        ushort kneeHalfBits = useKneeFastPath ? BitConverter.HalfToUInt16Bits(kneeHalf) : (ushort)0;

        byte* srcBase = (byte*)srcPtr;
        byte* dstBase = (byte*)dstCanvasPtr;

        fixed (byte* lutPtr = lut)
        {
            byte* pLut = lutPtr;

            Parallel.For(0, texHeight, sy =>
            {
                ushort* sRow = (ushort*)(srcBase + (long)sy * srcPitch);

                if (rotation == 1) // Identity fast path
                {
                    byte* dRow = dstBase + (long)(dstOffsetY + sy) * dstCanvasStride + (long)dstOffsetX * 4;
                    if (mode == ColorMode.SdrExact)
                    {
                        for (int sx = 0; sx < texWidth; sx++)
                        {
                            int si = sx * 4;
                            int di = sx * 4;
                            dRow[di + 0] = pLut[sRow[si + 2]];
                            dRow[di + 1] = pLut[sRow[si + 1]];
                            dRow[di + 2] = pLut[sRow[si + 0]];
                            dRow[di + 3] = 255;
                        }
                    }
                    else
                    {
                        for (int sx = 0; sx < texWidth; sx++)
                        {
                            int si = sx * 4;
                            int di = sx * 4;
                            ushort rBits = sRow[si + 0];
                            ushort gBits = sRow[si + 1];
                            ushort bBits = sRow[si + 2];

                            if (useKneeFastPath && rBits <= kneeHalfBits && gBits <= kneeHalfBits && bBits <= kneeHalfBits)
                            {
                                dRow[di + 0] = pLut[bBits];
                                dRow[di + 1] = pLut[gBits];
                                dRow[di + 2] = pLut[rBits];
                                dRow[di + 3] = 255;
                            }
                            else
                            {
                                ToneMapHalfPixel(
                                    rBits, gBits, bBits, invScale,
                                    out dRow[di + 2], out dRow[di + 1], out dRow[di + 0]);
                                dRow[di + 3] = 255;
                            }
                        }
                    }
                }
                else
                {
                    for (int sx = 0; sx < texWidth; sx++)
                    {
                        MapRotatedCoord(sx, sy, texWidth, texHeight, rotation, out int dx, out int dy);
                        byte* dPx = dstBase + (long)(dstOffsetY + dy) * dstCanvasStride + (long)(dstOffsetX + dx) * 4;

                        int si = sx * 4;
                        ushort rBits = sRow[si + 0];
                        ushort gBits = sRow[si + 1];
                        ushort bBits = sRow[si + 2];

                        if (mode == ColorMode.SdrExact ||
                            (useKneeFastPath && rBits <= kneeHalfBits && gBits <= kneeHalfBits && bBits <= kneeHalfBits))
                        {
                            dPx[0] = pLut[bBits];
                            dPx[1] = pLut[gBits];
                            dPx[2] = pLut[rBits];
                            dPx[3] = 255;
                        }
                        else
                        {
                            ToneMapHalfPixel(rBits, gBits, bBits, invScale, out dPx[2], out dPx[1], out dPx[0]);
                            dPx[3] = 255;
                        }
                    }
                }
            });
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ToneMapHalfPixel(
        ushort rBits,
        ushort gBits,
        ushort bBits,
        float invScale,
        out byte outR,
        out byte outG,
        out byte outB)
    {
        float r = SanitizeHalf((float)BitConverter.UInt16BitsToHalf(rBits)) * invScale;
        float g = SanitizeHalf((float)BitConverter.UInt16BitsToHalf(gBits)) * invScale;
        float b = SanitizeHalf((float)BitConverter.UInt16BitsToHalf(bBits)) * invScale;

        ToneMapLinearRgb(r, g, b, out outR, out outG, out outB);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float SanitizeHalf(float v)
    {
        if (float.IsNaN(v) || v <= 0.0f) return 0.0f;
        if (float.IsPositiveInfinity(v)) return 1000.0f;
        return v;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ToneMapLinearRgb(
        float r,
        float g,
        float b,
        out byte outR,
        out byte outG,
        out byte outB)
    {
        float maxC = MathF.Max(r, MathF.Max(g, b));
        if (maxC > RollOffKnee)
        {
            float excess = maxC - RollOffKnee;
            float mappedMax = RollOffKnee + (1.0f - RollOffKnee) * (excess / (excess + RollOffKneeStrength));
            float factor = mappedMax / maxC;
            r *= factor;
            g *= factor;
            b *= factor;
        }

        outR = (byte)(LinearToSrgb(Math.Clamp(r, 0.0f, 1.0f)) * 255.0f + 0.5f);
        outG = (byte)(LinearToSrgb(Math.Clamp(g, 0.0f, 1.0f)) * 255.0f + 0.5f);
        outB = (byte)(LinearToSrgb(Math.Clamp(b, 0.0f, 1.0f)) * 255.0f + 0.5f);
    }

    private static unsafe void ConvertUnorm8(
        IntPtr srcPtr,
        int srcPitch,
        int texWidth,
        int texHeight,
        int rotation,
        bool swapRb,
        IntPtr dstCanvasPtr,
        int dstCanvasStride,
        int dstOffsetX,
        int dstOffsetY)
    {
        byte* srcBase = (byte*)srcPtr;
        byte* dstBase = (byte*)dstCanvasPtr;

        Parallel.For(0, texHeight, sy =>
        {
            byte* sRow = srcBase + (long)sy * srcPitch;

            if (rotation == 1)
            {
                byte* dRow = dstBase + (long)(dstOffsetY + sy) * dstCanvasStride + (long)dstOffsetX * 4;
                if (!swapRb)
                {
                    Buffer.MemoryCopy(sRow, dRow, (long)texWidth * 4, (long)texWidth * 4);
                    for (int sx = 0; sx < texWidth; sx++)
                    {
                        dRow[sx * 4 + 3] = 255;
                    }
                }
                else
                {
                    for (int sx = 0; sx < texWidth; sx++)
                    {
                        int i = sx * 4;
                        dRow[i + 0] = sRow[i + 2];
                        dRow[i + 1] = sRow[i + 1];
                        dRow[i + 2] = sRow[i + 0];
                        dRow[i + 3] = 255;
                    }
                }
            }
            else
            {
                for (int sx = 0; sx < texWidth; sx++)
                {
                    MapRotatedCoord(sx, sy, texWidth, texHeight, rotation, out int dx, out int dy);
                    byte* dPx = dstBase + (long)(dstOffsetY + dy) * dstCanvasStride + (long)(dstOffsetX + dx) * 4;
                    int si = sx * 4;
                    if (!swapRb)
                    {
                        dPx[0] = sRow[si + 0];
                        dPx[1] = sRow[si + 1];
                        dPx[2] = sRow[si + 2];
                    }
                    else
                    {
                        dPx[0] = sRow[si + 2];
                        dPx[1] = sRow[si + 1];
                        dPx[2] = sRow[si + 0];
                    }
                    dPx[3] = 255;
                }
            }
        });
    }

    private static unsafe void ConvertR10G10B10A2(
        IntPtr srcPtr,
        int srcPitch,
        int texWidth,
        int texHeight,
        int rotation,
        int colorSpace,
        float whiteScale,
        ColorMode mode,
        IntPtr dstCanvasPtr,
        int dstCanvasStride,
        int dstOffsetX,
        int dstOffsetY)
    {
        bool isHdr10Pq = colorSpace == 12; // DXGI_COLOR_SPACE_RGB_FULL_G2084_NONE_P2020
        float invSdrNits = 1.0f / (whiteScale * 80.0f);

        byte* srcBase = (byte*)srcPtr;
        byte* dstBase = (byte*)dstCanvasPtr;

        Parallel.For(0, texHeight, sy =>
        {
            uint* sRow = (uint*)(srcBase + (long)sy * srcPitch);
            for (int sx = 0; sx < texWidth; sx++)
            {
                uint packed = sRow[sx];
                float r10 = (packed & 0x3FFu) / 1023.0f;
                float g10 = ((packed >> 10) & 0x3FFu) / 1023.0f;
                float b10 = ((packed >> 20) & 0x3FFu) / 1023.0f;

                byte outR, outG, outB;
                if (isHdr10Pq)
                {
                    float r2020 = PqToNits(r10);
                    float g2020 = PqToNits(g10);
                    float b2020 = PqToNits(b10);

                    // BT.2020 linear -> BT.709 / sRGB linear
                    float r709 = Math.Max(0.0f, 1.6604910f * r2020 - 0.5876411f * g2020 - 0.0728499f * b2020) * invSdrNits;
                    float g709 = Math.Max(0.0f, -0.1245505f * r2020 + 1.1328999f * g2020 - 0.0083494f * b2020) * invSdrNits;
                    float b709 = Math.Max(0.0f, -0.0181508f * r2020 - 0.1005789f * g2020 + 1.1187297f * b2020) * invSdrNits;

                    if (mode == ColorMode.HdrHighlightRollOff)
                    {
                        ToneMapLinearRgb(r709, g709, b709, out outR, out outG, out outB);
                    }
                    else
                    {
                        outR = (byte)(LinearToSrgb(Math.Clamp(r709, 0.0f, 1.0f)) * 255.0f + 0.5f);
                        outG = (byte)(LinearToSrgb(Math.Clamp(g709, 0.0f, 1.0f)) * 255.0f + 0.5f);
                        outB = (byte)(LinearToSrgb(Math.Clamp(b709, 0.0f, 1.0f)) * 255.0f + 0.5f);
                    }
                }
                else
                {
                    outR = (byte)(r10 * 255.0f + 0.5f);
                    outG = (byte)(g10 * 255.0f + 0.5f);
                    outB = (byte)(b10 * 255.0f + 0.5f);
                }

                int dx = sx, dy = sy;
                if (rotation != 1)
                {
                    MapRotatedCoord(sx, sy, texWidth, texHeight, rotation, out dx, out dy);
                }

                byte* dPx = dstBase + (long)(dstOffsetY + dy) * dstCanvasStride + (long)(dstOffsetX + dx) * 4;
                dPx[0] = outB;
                dPx[1] = outG;
                dPx[2] = outR;
                dPx[3] = 255;
            }
        });
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float PqToNits(float e)
    {
        const float m1 = 2610.0f / 16384.0f;
        const float m2 = (2523.0f / 4096.0f) * 128.0f;
        const float c1 = 3424.0f / 4096.0f;
        const float c2 = (2413.0f / 4096.0f) * 32.0f;
        const float c3 = (2392.0f / 4096.0f) * 32.0f;

        float p = MathF.Pow(Math.Clamp(e, 0.0f, 1.0f), 1.0f / m2);
        float num = MathF.Max(p - c1, 0.0f);
        float den = MathF.Max(c2 - c3 * p, 1e-6f);
        return 10000.0f * MathF.Pow(num / den, 1.0f / m1);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void MapRotatedCoord(int sx, int sy, int texWidth, int texHeight, int rotation, out int dx, out int dy)
    {
        switch (rotation)
        {
            case 2: // DXGI_MODE_ROTATION_ROTATE90
                dx = texHeight - 1 - sy;
                dy = sx;
                break;
            case 3: // DXGI_MODE_ROTATION_ROTATE180
                dx = texWidth - 1 - sx;
                dy = texHeight - 1 - sy;
                break;
            case 4: // DXGI_MODE_ROTATION_ROTATE270
                dx = sy;
                dy = texWidth - 1 - sx;
                break;
            default: // DXGI_MODE_ROTATION_IDENTITY
                dx = sx;
                dy = sy;
                break;
        }
    }
}
