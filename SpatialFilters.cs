namespace LowPassFilter;

/// <summary>
/// 空間域與進階的平滑／低通濾波（直接作用在像素上，不經過轉移函數）。
/// 邊界一律採「複製邊緣」（replicate），避免黑邊。像素值範圍約 0–255。
/// </summary>
public static class SpatialFilters
{
    private static int Clamp(int v, int n) => v < 0 ? 0 : (v >= n ? n - 1 : v);

    /// <summary>一維盒式平均（可分離），對 w×h 的陣列沿水平與垂直方向各做一次。</summary>
    internal static double[] BoxArray(double[] src, int w, int h, int r)
    {
        var tmp = new double[w * h];
        var dst = new double[w * h];
        double inv = 1.0 / (2 * r + 1);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                double s = 0;
                for (int k = -r; k <= r; k++) s += src[y * w + Clamp(x + k, w)];
                tmp[y * w + x] = s * inv;
            }
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                double s = 0;
                for (int k = -r; k <= r; k++) s += tmp[Clamp(y + k, h) * w + x];
                dst[y * w + x] = s * inv;
            }
        return dst;
    }

    /// <summary>均值（盒式）濾波：每個像素取 (2r+1)×(2r+1) 鄰域的平均。</summary>
    public static GrayImage BoxMean(GrayImage src, int r)
    {
        r = Math.Max(0, r);
        var result = new GrayImage(src.Width, src.Height);
        var box = BoxArray(src.Pixels, src.Width, src.Height, r);
        Array.Copy(box, result.Pixels, box.Length);
        return result;
    }

    /// <summary>中值濾波：取鄰域的中位數，對胡椒鹽雜訊特別有效。</summary>
    public static GrayImage Median(GrayImage src, int r)
    {
        r = Math.Max(0, r);
        int w = src.Width, h = src.Height;
        var result = new GrayImage(w, h);
        var window = new double[(2 * r + 1) * (2 * r + 1)];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int n = 0;
                for (int dy = -r; dy <= r; dy++)
                    for (int dx = -r; dx <= r; dx++)
                        window[n++] = src.Pixels[Clamp(y + dy, h) * w + Clamp(x + dx, w)];
                Array.Sort(window, 0, n);
                result.Pixels[y * w + x] = window[n / 2];
            }
        return result;
    }

    /// <summary>
    /// 雙邊濾波（Tomasi & Manduchi, 1998）：權重 = 空間高斯(σs) × 灰階高斯(σr)。
    /// 灰階差大的鄰居權重會變小，因此邊緣不會被模糊掉。
    /// </summary>
    public static GrayImage Bilateral(GrayImage src, int r, double sigmaS, double sigmaR)
    {
        r = Math.Max(0, r);
        int w = src.Width, h = src.Height;
        var result = new GrayImage(w, h);
        int size = 2 * r + 1;
        var spatial = new double[size * size];
        for (int dy = -r; dy <= r; dy++)
            for (int dx = -r; dx <= r; dx++)
                spatial[(dy + r) * size + (dx + r)] = Math.Exp(-(dx * dx + dy * dy) / (2 * sigmaS * sigmaS));

        double invR2 = 1.0 / (2 * sigmaR * sigmaR);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                double center = src.Pixels[y * w + x];
                double acc = 0, wsum = 0;
                for (int dy = -r; dy <= r; dy++)
                    for (int dx = -r; dx <= r; dx++)
                    {
                        double p = src.Pixels[Clamp(y + dy, h) * w + Clamp(x + dx, w)];
                        double diff = p - center;
                        double wt = spatial[(dy + r) * size + (dx + r)] * Math.Exp(-diff * diff * invR2);
                        acc += wt * p;
                        wsum += wt;
                    }
                result.Pixels[y * w + x] = acc / wsum;
            }
        return result;
    }

    /// <summary>
    /// 引導濾波（He, Sun, Tang 2010），以影像本身作為引導圖。
    /// eps 為相對值，實際使用 eps × 255²。eps 越大越平滑。
    /// </summary>
    public static GrayImage Guided(GrayImage src, int r, double epsRelative)
    {
        r = Math.Max(0, r);
        int w = src.Width, h = src.Height, n = w * h;
        double eps = epsRelative * 255.0 * 255.0;
        var I = src.Pixels;

        var I2 = new double[n];
        for (int i = 0; i < n; i++) I2[i] = I[i] * I[i];

        var meanI = BoxArray(I, w, h, r);
        var meanII = BoxArray(I2, w, h, r);

        var a = new double[n];
        var b = new double[n];
        for (int i = 0; i < n; i++)
        {
            double varI = meanII[i] - meanI[i] * meanI[i];
            a[i] = varI / (varI + eps);          // 引導圖與輸入相同：cov = var
            b[i] = meanI[i] - a[i] * meanI[i];
        }

        var meanA = BoxArray(a, w, h, r);
        var meanB = BoxArray(b, w, h, r);

        var result = new GrayImage(w, h);
        for (int i = 0; i < n; i++)
            result.Pixels[i] = meanA[i] * I[i] + meanB[i];
        return result;
    }

    /// <summary>
    /// 全變分去噪（ROF 模型，以 Chambolle 投影法求解）。
    /// lambda 為平滑強度（以 0~1 的灰階尺度計），iterations 為迭代次數。
    /// </summary>
    public static GrayImage TotalVariation(GrayImage src, double lambda, int iterations)
    {
        int w = src.Width, h = src.Height, n = w * h;
        const double tau = 0.125;           // Chambolle 建議 τ ≤ 1/8（二維情況）
        double theta = Math.Max(1e-4, lambda);

        var f = new double[n];
        for (int i = 0; i < n; i++) f[i] = src.Pixels[i] / 255.0;

        var px = new double[n];
        var py = new double[n];
        var div = new double[n];
        var gx = new double[n];
        var gy = new double[n];
        var g = new double[n];

        for (int it = 0; it < iterations; it++)
        {
            Divergence(px, py, div, w, h);
            for (int i = 0; i < n; i++) g[i] = div[i] - f[i] / theta;
            Gradient(g, gx, gy, w, h);
            for (int i = 0; i < n; i++)
            {
                double norm = Math.Sqrt(gx[i] * gx[i] + gy[i] * gy[i]);
                px[i] = (px[i] + tau * gx[i]) / (1.0 + tau * norm);
                py[i] = (py[i] + tau * gy[i]) / (1.0 + tau * norm);
            }
        }

        Divergence(px, py, div, w, h);
        var result = new GrayImage(w, h);
        for (int i = 0; i < n; i++)
            result.Pixels[i] = Math.Clamp((f[i] - theta * div[i]) * 255.0, 0.0, 255.0);
        return result;
    }

    /// <summary>前向差分的梯度（邊界處為 0，與 Divergence 互為負伴隨）。</summary>
    private static void Gradient(double[] g, double[] gx, double[] gy, int w, int h)
    {
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                gx[i] = x < w - 1 ? g[i + 1] - g[i] : 0;
                gy[i] = y < h - 1 ? g[i + w] - g[i] : 0;
            }
    }

    /// <summary>後向差分的散度。</summary>
    private static void Divergence(double[] px, double[] py, double[] div, int w, int h)
    {
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                double dx = x > 0 ? px[i] - px[i - 1] : px[i];
                double dy = y > 0 ? py[i] - py[i - w] : py[i];
                div[i] = dx + dy;
            }
    }

    /// <summary>
    /// Haar 小波低通：做 levels 層 Haar 分解，只保留最粗的近似係數、細節係數歸零後重建。
    /// Haar 的重建在此等同於「每 2^levels × 2^levels 區塊取平均，再把平均值填回區塊」，
    /// 因此會有方塊效應。影像尺寸不是 2^levels 的倍數時，邊緣以複製補齊後再裁回。
    /// </summary>
    public static GrayImage HaarLowPass(GrayImage src, int levels)
    {
        levels = Math.Clamp(levels, 1, 10);
        int block = 1 << levels;
        int w = src.Width, h = src.Height;
        int pw = (w + block - 1) / block * block;
        int ph = (h + block - 1) / block * block;

        var padded = new double[pw * ph];
        for (int y = 0; y < ph; y++)
            for (int x = 0; x < pw; x++)
                padded[y * pw + x] = src.Pixels[Clamp(y, h) * w + Clamp(x, w)];

        var result = new GrayImage(w, h);
        for (int by = 0; by < ph; by += block)
            for (int bx = 0; bx < pw; bx += block)
            {
                double s = 0;
                for (int y = 0; y < block; y++)
                    for (int x = 0; x < block; x++)
                        s += padded[(by + y) * pw + bx + x];
                double avg = s / (block * block);
                for (int y = 0; y < block; y++)
                    for (int x = 0; x < block; x++)
                    {
                        int oy = by + y, ox = bx + x;
                        if (oy < h && ox < w) result.Pixels[oy * w + ox] = avg;
                    }
            }
        return result;
    }
}
