namespace ImmichMCP.Services.Cleanup;

/// <summary>
/// A ThumbHash decoded into luminance (L) and chroma (P, Q) samples on a fixed square grid, so
/// two images can be compared regardless of their aspect ratio.
/// </summary>
public sealed class ThumbHashFeatures
{
    internal ThumbHashFeatures(float[] l, float[] p, float[] q, double aspectRatio)
    {
        L = l;
        P = p;
        Q = q;
        AspectRatio = aspectRatio;
    }

    public float[] L { get; }

    public float[] P { get; }

    public float[] Q { get; }

    /// <summary>Approximate width / height of the image.</summary>
    public double AspectRatio { get; }
}

/// <summary>
/// Decoder for ThumbHash (https://evanw.github.io/thumbhash/), the tiny DCT-based image placeholder
/// Immich returns with every asset. It is used here as a free, download-less low-resolution view of
/// each photo to tell "same scene, slightly different shot" apart from "different scene".
///
/// The decoding mirrors the reference implementation by Evan Wallace (MIT).
/// </summary>
public static class ThumbHash
{
    public const int GridSize = 16;

    private sealed record Decoded(
        double LDc, double PDc, double QDc, double ADc,
        int Lx, int Ly, bool HasAlpha,
        double[] LAc, double[] PAc, double[] QAc, double[]? AAc,
        double AspectRatio);

    /// <summary>Decodes a base64 ThumbHash into grid features; false when it is missing or malformed.</summary>
    public static bool TryDecode(string? base64, out ThumbHashFeatures? features)
    {
        features = null;
        if (string.IsNullOrWhiteSpace(base64))
        {
            return false;
        }

        byte[] hash;
        try
        {
            hash = Convert.FromBase64String(base64);
        }
        catch (FormatException)
        {
            return false;
        }

        if (!TryParse(hash, out var d))
        {
            return false;
        }

        const int n = GridSize;
        var l = new float[n * n];
        var p = new float[n * n];
        var q = new float[n * n];
        for (var y = 0; y < n; y++)
        {
            for (var x = 0; x < n; x++)
            {
                var (lv, pv, qv, _) = Evaluate(d, (x + 0.5) / n, (y + 0.5) / n);
                l[y * n + x] = (float)lv;
                p[y * n + x] = (float)pv;
                q[y * n + x] = (float)qv;
            }
        }

        features = new ThumbHashFeatures(l, p, q, d.AspectRatio);
        return true;
    }

    /// <summary>Renders the hash exactly like the reference <c>thumbHashToRGBA</c> (used for verification).</summary>
    public static byte[] ToRgba(byte[] hash, out int width, out int height)
    {
        if (!TryParse(hash, out var d))
        {
            throw new ArgumentException("Invalid ThumbHash.", nameof(hash));
        }

        var ratio = d.AspectRatio;
        width = (int)Math.Round(ratio > 1 ? 32 : 32 * ratio, MidpointRounding.AwayFromZero);
        height = (int)Math.Round(ratio > 1 ? 32 / ratio : 32, MidpointRounding.AwayFromZero);
        var rgba = new byte[width * height * 4];

        for (int y = 0, i = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++, i += 4)
            {
                var (l, p, q, a) = Evaluate(d, (x + 0.5) / width, (y + 0.5) / height);
                var b = l - 2.0 / 3.0 * p;
                var r = (3 * l - b + q) / 2;
                var g = r - q;
                rgba[i] = ToByte(r);
                rgba[i + 1] = ToByte(g);
                rgba[i + 2] = ToByte(b);
                rgba[i + 3] = ToByte(a);
            }
        }

        return rgba;
    }

    /// <summary>
    /// Visual similarity in [0, 1] of two decoded hashes. Combines structure (correlation of the
    /// luminance pattern, robust to small exposure changes), overall brightness and colour. Shots of the
    /// same scene seconds apart typically score above 0.85; unrelated scenes usually fall well below 0.7.
    /// </summary>
    public static double Similarity(ThumbHashFeatures a, ThumbHashFeatures b)
    {
        var count = a.L.Length;
        double meanA = 0, meanB = 0;
        for (var i = 0; i < count; i++)
        {
            meanA += a.L[i];
            meanB += b.L[i];
        }

        meanA /= count;
        meanB /= count;

        double cov = 0, varA = 0, varB = 0, lumaDiff = 0, chromaDiff = 0;
        for (var i = 0; i < count; i++)
        {
            var da = a.L[i] - meanA;
            var db = b.L[i] - meanB;
            cov += da * db;
            varA += da * da;
            varB += db * db;
            lumaDiff += Math.Abs(a.L[i] - b.L[i]);
            chromaDiff += (Math.Abs(a.P[i] - b.P[i]) + Math.Abs(a.Q[i] - b.Q[i])) / 2;
        }

        lumaDiff /= count;
        chromaDiff /= count;

        var stdA = Math.Sqrt(varA / count);
        var stdB = Math.Sqrt(varB / count);
        const double flat = 0.02;
        double correlation;
        if (stdA < flat && stdB < flat)
        {
            correlation = 1; // both featureless (fog, wall, night sky): rely on tone and colour
        }
        else if (stdA < flat || stdB < flat)
        {
            correlation = 0;
        }
        else
        {
            correlation = cov / Math.Sqrt(varA * varB);
        }

        var distance = 0.5 * (1 - correlation) + 1.0 * lumaDiff + 0.75 * chromaDiff;
        return Math.Clamp(1 - distance, 0, 1);
    }

    /// <summary>Similarity of two base64 hashes, or null when either cannot be decoded.</summary>
    public static double? Similarity(string? a, string? b) =>
        TryDecode(a, out var fa) && TryDecode(b, out var fb) ? Similarity(fa!, fb!) : null;

    private static byte ToByte(double v) => (byte)Math.Max(0, 255 * Math.Min(1, v));

    private static bool TryParse(byte[] hash, out Decoded decoded)
    {
        decoded = null!;
        if (hash.Length < 5)
        {
            return false;
        }

        var header24 = hash[0] | (hash[1] << 8) | (hash[2] << 16);
        var header16 = hash[3] | (hash[4] << 8);
        var lDc = (header24 & 63) / 63.0;
        var pDc = ((header24 >> 6) & 63) / 31.5 - 1;
        var qDc = ((header24 >> 12) & 63) / 31.5 - 1;
        var lScale = ((header24 >> 18) & 31) / 31.0;
        var hasAlpha = (header24 >> 23) != 0;
        var pScale = ((header16 >> 3) & 63) / 63.0;
        var qScale = ((header16 >> 9) & 63) / 63.0;
        var isLandscape = (header16 >> 15) != 0;
        var lx = Math.Max(3, isLandscape ? hasAlpha ? 5 : 7 : header16 & 7);
        var ly = Math.Max(3, isLandscape ? header16 & 7 : hasAlpha ? 5 : 7);

        if (hasAlpha && hash.Length < 6)
        {
            return false;
        }

        var aDc = hasAlpha ? (hash[5] & 15) / 15.0 : 1;
        var aScale = hasAlpha ? (hash[5] >> 4) / 15.0 : 0;

        var acStart = hasAlpha ? 6 : 5;
        var acIndex = 0;
        var ok = true;

        double[] DecodeChannel(int nx, int ny, double scale)
        {
            var ac = new List<double>();
            for (var cy = 0; cy < ny; cy++)
            {
                for (var cx = cy > 0 ? 0 : 1; cx * ny < nx * (ny - cy); cx++)
                {
                    var byteIndex = acStart + (acIndex >> 1);
                    if (byteIndex >= hash.Length)
                    {
                        ok = false;
                        ac.Add(0);
                    }
                    else
                    {
                        ac.Add((((hash[byteIndex] >> ((acIndex & 1) << 2)) & 15) / 7.5 - 1) * scale);
                    }

                    acIndex++;
                }
            }

            return ac.ToArray();
        }

        var lAc = DecodeChannel(lx, ly, lScale);
        var pAc = DecodeChannel(3, 3, pScale * 1.25);
        var qAc = DecodeChannel(3, 3, qScale * 1.25);
        var aAc = hasAlpha ? DecodeChannel(5, 5, aScale) : null;
        if (!ok)
        {
            return false;
        }

        // Approximate aspect ratio, as in the reference thumbHashToApproximateAspectRatio.
        var rawLx = isLandscape ? hasAlpha ? 5 : 7 : hash[3] & 7;
        var rawLy = isLandscape ? hash[3] & 7 : hasAlpha ? 5 : 7;
        var aspect = rawLy == 0 ? 1 : (double)rawLx / rawLy;

        decoded = new Decoded(lDc, pDc, qDc, aDc, lx, ly, hasAlpha, lAc, pAc, qAc, aAc, aspect);
        return true;
    }

    /// <summary>Evaluates the DCT at normalised coordinates u, v in [0, 1].</summary>
    private static (double L, double P, double Q, double A) Evaluate(Decoded d, double u, double v)
    {
        var nx = Math.Max(d.Lx, d.HasAlpha ? 5 : 3);
        var ny = Math.Max(d.Ly, d.HasAlpha ? 5 : 3);
        Span<double> fx = stackalloc double[nx];
        Span<double> fy = stackalloc double[ny];
        for (var cx = 0; cx < nx; cx++) fx[cx] = Math.Cos(Math.PI * u * cx);
        for (var cy = 0; cy < ny; cy++) fy[cy] = Math.Cos(Math.PI * v * cy);

        double l = d.LDc, p = d.PDc, q = d.QDc, a = d.ADc;

        for (int cy = 0, j = 0; cy < d.Ly; cy++)
        {
            var fy2 = fy[cy] * 2;
            for (var cx = cy > 0 ? 0 : 1; cx * d.Ly < d.Lx * (d.Ly - cy); cx++, j++)
            {
                l += d.LAc[j] * fx[cx] * fy2;
            }
        }

        for (int cy = 0, j = 0; cy < 3; cy++)
        {
            var fy2 = fy[cy] * 2;
            for (var cx = cy > 0 ? 0 : 1; cx < 3 - cy; cx++, j++)
            {
                var f = fx[cx] * fy2;
                p += d.PAc[j] * f;
                q += d.QAc[j] * f;
            }
        }

        if (d.AAc is not null)
        {
            for (int cy = 0, j = 0; cy < 5; cy++)
            {
                var fy2 = fy[cy] * 2;
                for (var cx = cy > 0 ? 0 : 1; cx < 5 - cy; cx++, j++)
                {
                    a += d.AAc[j] * fx[cx] * fy2;
                }
            }
        }

        return (l, p, q, a);
    }
}
