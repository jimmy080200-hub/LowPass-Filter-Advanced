using System.Numerics;

namespace LowPassFilter;

/// <summary>濾網的大類別（介面下拉選單的第一層）。</summary>
public enum FilterFamily
{
    Frequency,  // 頻域線性濾網：有解析式的轉移函數 H(u,v)
    Spatial,    // 空間域濾網：直接在像素上運算
    Advanced    // 進階濾網：引導、全變分、小波等
}

/// <summary>所有可選的濾網（介面與完整報告使用）。</summary>
public enum FilterType
{
    Ideal, Butterworth, Gaussian, ChebyshevI, ChebyshevII, Bessel,   // 頻域
    BoxMean, Median, Bilateral,                                      // 空間域
    Guided, TotalVariation, HaarWavelet                              // 進階
}

/// <summary>
/// 一次濾波所需的全部設定。各濾網只會用到其中一部分參數（其餘忽略）。
/// </summary>
public sealed record FilterSettings(
    FilterType Type,
    double D0 = 30,
    int Order = 2,
    double RippleDb = 1.0,
    double StopbandDb = 40.0,
    int Radius = 2,
    double SigmaS = 2.0,
    double SigmaR = 25.0,
    double Eps = 0.01,
    double Lambda = 0.15,
    int Iterations = 40,
    int Levels = 2)
{
    public FilterFamily Family => FilterCatalog.Get(Type).Family;

    public bool IsFrequency => Family == FilterFamily.Frequency;

    public string Name => FilterCatalog.Get(Type).Name;

    /// <summary>頻域濾網對應的規格（非頻域濾網會丟出例外）。</summary>
    public LowPassSpec ToSpec() => Type switch
    {
        FilterType.Ideal => new LowPassSpec(FilterKind.Ideal, D0, Order, RippleDb, StopbandDb),
        FilterType.Butterworth => new LowPassSpec(FilterKind.Butterworth, D0, Order, RippleDb, StopbandDb),
        FilterType.Gaussian => new LowPassSpec(FilterKind.Gaussian, D0, Order, RippleDb, StopbandDb),
        FilterType.ChebyshevI => new LowPassSpec(FilterKind.ChebyshevI, D0, Order, RippleDb, StopbandDb),
        FilterType.ChebyshevII => new LowPassSpec(FilterKind.ChebyshevII, D0, Order, RippleDb, StopbandDb),
        FilterType.Bessel => new LowPassSpec(FilterKind.Bessel, D0, Order, RippleDb, StopbandDb),
        _ => throw new InvalidOperationException("此濾網不是頻域濾網，沒有解析式的轉移函數。")
    };

    /// <summary>
    /// 分析用的參考規格。頻域濾網即為本身；非頻域濾網沒有截止頻率，
    /// 這裡以 D0 作為「參考圈」，讓頻率分析與圖表仍能使用同一組格式。
    /// </summary>
    public LowPassSpec AnalysisSpec => IsFrequency ? ToSpec() : new LowPassSpec(FilterKind.Ideal, D0, Order);
}

/// <summary>參數的定義：標籤、範圍、預設值（介面自動產生輸入框）。</summary>
public sealed record ParamDef(string Key, string Label, double Min, double Max, double Default, int Decimals, double Step);

/// <summary>濾網的目錄資訊：名稱、大類別、用到哪些參數、白話說明。</summary>
public sealed record FilterInfo(FilterType Type, string Name, FilterFamily Family, string[] Params, string Description);

public static class FilterCatalog
{
    public static readonly ParamDef[] ParamDefs =
    {
        new("D0", "截止頻率 D0（格點）", 1, 600, 30, 0, 1),
        new("Order", "階數 n", 1, 8, 2, 0, 1),
        new("Ripple", "通帶紋波（dB）", 0.01, 3, 1.0, 2, 0.1),
        new("Stopband", "阻帶衰減（dB）", 10, 80, 40, 0, 5),
        new("Radius", "鄰域半徑 r（像素）", 1, 15, 2, 0, 1),
        new("SigmaS", "空間標準差 σs", 0.5, 20, 2.0, 1, 0.5),
        new("SigmaR", "灰階標準差 σr", 1, 100, 25, 0, 1),
        new("Eps", "正則化 ε（相對值）", 0.0001, 1, 0.01, 4, 0.001),
        new("Lambda", "平滑強度 λ", 0.01, 1, 0.15, 2, 0.01),
        new("Iter", "迭代次數", 5, 300, 40, 0, 5),
        new("Levels", "小波層數", 1, 6, 2, 0, 1),
    };

    public static readonly FilterInfo[] All =
    {
        new(FilterType.Ideal, "理想 (Ideal)", FilterFamily.Frequency, new[] { "D0" },
            "特點：圈內全部保留、圈外全部刪除，沒有過渡帶。\n用途：教學示範。硬截止會產生振鈴（ringing）。"),
        new(FilterType.Butterworth, "Butterworth", FilterFamily.Frequency, new[] { "D0", "Order" },
            "特點：通帶最平坦，過渡平滑；階數 n 越大越接近理想濾波器。\n用途：一般平滑、去除細碎雜訊。"),
        new(FilterType.Gaussian, "高斯 (Gaussian)", FilterFamily.Frequency, new[] { "D0" },
            "特點：沒有振鈴，過渡最平滑；空間域對應的就是高斯模糊。\n用途：柔化影像、減少鋸齒。"),
        new(FilterType.ChebyshevI, "切比雪夫 I 型", FilterFamily.Frequency, new[] { "D0", "Order", "Ripple" },
            "特點：過渡帶比 Butterworth 陡，但通帶會有起伏（紋波）。紋波大小由「通帶紋波」決定。\n注意：偶數階時直流增益為 1/√(1+ε²)（紋波 1 dB 約 0.89），整體亮度會略暗。\n用途：要快速截斷頻率，且能接受通帶小幅起伏。"),
        new(FilterType.ChebyshevII, "切比雪夫 II 型", FilterFamily.Frequency, new[] { "D0", "Order", "Stopband" },
            "特點：通帶平坦，起伏出現在阻帶（被濾掉的區域）。D0 為阻帶起點，D0 處的衰減即「阻帶衰減」。\n用途：要求通帶乾淨、同時截斷要陡。"),
        new(FilterType.Bessel, "貝塞爾 (Bessel)", FilterFamily.Frequency, new[] { "D0", "Order" },
            "特點：群延遲最平坦，波形不容易變形，過衝最小；截止比較緩和。\n用途：需要保留形狀的影像（例如線條、文字、醫學波形）。"),
        new(FilterType.BoxMean, "均值 (Box Mean)", FilterFamily.Spatial, new[] { "Radius" },
            "特點：每個像素取鄰域平均。在空間域直接卷積，計算快；頻域對應 sinc 形狀，會有旁瓣。\n用途：快速模糊、粗略平滑。"),
        new(FilterType.Median, "中值 (Median)", FilterFamily.Spatial, new[] { "Radius" },
            "特點：非線性濾波，取鄰域的中位數。沒有固定的轉移函數 H，本程式以輸入與輸出的比值量測「有效響應」。\n用途：去除胡椒鹽雜訊，同時保留邊緣。"),
        new(FilterType.Bilateral, "雙邊 (Bilateral)", FilterFamily.Spatial, new[] { "Radius", "SigmaS", "SigmaR" },
            "特點：非線性、保邊濾波。權重同時考慮「距離」與「灰階差」，平坦區模糊、強邊緣處停止模糊。\n用途：美化、保邊平滑。沒有固定的 H，頻譜為實測值。"),
        new(FilterType.Guided, "引導濾波 (Guided)", FilterFamily.Advanced, new[] { "Radius", "Eps" },
            "特點：以影像本身當引導，平滑時保留邊緣；內部以盒式濾波計算局部平均。\n用途：保邊平滑、細節增強、去霧的前處理。沒有固定的 H。"),
        new(FilterType.TotalVariation, "全變分 (TV)", FilterFamily.Advanced, new[] { "Lambda", "Iter" },
            "特點：以最佳化方式去除雜訊，邊緣保持銳利；平坦區會被推成階梯狀。使用 Chambolle 投影法迭代求解。\n用途：去噪、影像重建。沒有固定的 H。"),
        new(FilterType.HaarWavelet, "Haar 小波低通", FilterFamily.Advanced, new[] { "Levels" },
            "特點：做多層 Haar 小波分解，只保留最粗的近似係數、細節係數歸零後重建。\n用途：多尺度低通。注意：Haar 基底會產生方塊效應（blocking）。"),
    };

    public static FilterInfo Get(FilterType t)
    {
        foreach (var i in All)
            if (i.Type == t) return i;
        throw new ArgumentOutOfRangeException(nameof(t));
    }

    public static ParamDef Param(string key)
    {
        foreach (var p in ParamDefs)
            if (p.Key == key) return p;
        throw new ArgumentOutOfRangeException(nameof(key));
    }

    public static IEnumerable<FilterInfo> InFamily(FilterFamily f) => All.Where(i => i.Family == f);
}

/// <summary>
/// 統一的濾波入口。頻域濾網走解析式 H；其他濾網直接在空間域運算，
/// 並以輸入與輸出的頻譜比值量測「有效響應」，讓頻率分析與 3D 圖表仍可使用。
/// </summary>
public static class FilterEngine
{
    public static FilterResult Apply(GrayImage input, FilterSettings s)
    {
        if (s.IsFrequency)
            return FrequencyDomainFilter.Apply(input, s.ToSpec());

        GrayImage output = s.Type switch
        {
            FilterType.BoxMean => SpatialFilters.BoxMean(input, s.Radius),
            FilterType.Median => SpatialFilters.Median(input, s.Radius),
            FilterType.Bilateral => SpatialFilters.Bilateral(input, s.Radius, s.SigmaS, s.SigmaR),
            FilterType.Guided => SpatialFilters.Guided(input, s.Radius, s.Eps),
            FilterType.TotalVariation => SpatialFilters.TotalVariation(input, s.Lambda, s.Iterations),
            FilterType.HaarWavelet => SpatialFilters.HaarLowPass(input, s.Levels),
            _ => throw new NotSupportedException($"不支援的濾網: {s.Type}")
        };
        return MeasuredResult(input, output);
    }

    public static ColorFilterResult ApplyColor(ColorImage input, FilterSettings s)
    {
        var r = Apply(input.R, s);
        var g = Apply(input.G, s);
        var b = Apply(input.B, s);
        return new ColorFilterResult(new ColorImage(r.Output, g.Output, b.Output), r, g, b);
    }

    /// <summary>
    /// 量測有效轉移函數 H(u,v) = |G| / |F|（G 為輸出的頻譜，F 為輸入的頻譜）。
    /// 僅用於非線性或空間域濾網；能量很小的格點視為 0，避免除以接近零的數值。
    /// </summary>
    public static FilterResult MeasuredResult(GrayImage input, GrayImage output)
    {
        int w = input.Width, h = input.Height;
        int pw = FrequencyDomainFilter.NextPowerOfTwo(2 * w - 1);
        int ph = FrequencyDomainFilter.NextPowerOfTwo(2 * h - 1);

        var f = PadFft(input, pw, ph);
        var g = PadFft(output, pw, ph);

        double maxP = 0;
        foreach (var c in f) maxP = Math.Max(maxP, c.Real * c.Real + c.Imaginary * c.Imaginary);

        var transfer = new double[pw * ph];
        for (int i = 0; i < transfer.Length; i++)
        {
            double pf = f[i].Real * f[i].Real + f[i].Imaginary * f[i].Imaginary;
            if (pf <= 1e-10 * maxP) { transfer[i] = 0; continue; }
            double ratio = Complex.Abs(g[i]) / Math.Sqrt(pf);
            transfer[i] = Math.Clamp(ratio, 0.0, 2.0);
        }
        return new FilterResult(output, f, transfer, pw, ph);
    }

    private static Complex[] PadFft(GrayImage img, int pw, int ph)
    {
        var buf = new Complex[pw * ph];
        for (int y = 0; y < img.Height; y++)
            for (int x = 0; x < img.Width; x++)
                buf[y * pw + x] = img.Pixels[y * img.Width + x];
        Fft2D.Transform(buf, pw, ph, inverse: false);
        return buf;
    }

    /// <summary>
    /// 徑向平均的轉移函數：每個整數半徑 bin 內 H 的平均值。用於非頻域濾網的曲線圖。
    /// 回傳的頻率單位為 cycles/pixel。
    /// </summary>
    public static (double[] Freq, double[] H) RadialTransfer(FilterResult r)
    {
        int pw = r.PaddedWidth, ph = r.PaddedHeight;
        int nb = (int)Math.Ceiling(pw * 0.5 * Math.Sqrt(2)) + 2;
        var sum = new double[nb];
        var cnt = new int[nb];
        for (int v = 0; v < ph; v++)
        {
            double fv = FrequencyDomainFilter.SignedFrequency(v, ph);
            for (int u = 0; u < pw; u++)
            {
                double fu = FrequencyDomainFilter.SignedFrequency(u, pw);
                double d = Math.Sqrt(fu * fu + fv * fv);
                int bin = Math.Min(nb - 1, (int)Math.Round(d));
                sum[bin] += r.Transfer[v * pw + u];
                cnt[bin]++;
            }
        }
        var freq = new double[nb];
        var h = new double[nb];
        for (int b = 0; b < nb; b++)
        {
            freq[b] = b / (double)pw;
            h[b] = cnt[b] > 0 ? sum[b] / cnt[b] : 0;
        }
        return (freq, h);
    }
}

/// <summary>
/// 類比原型的解析式：切比雪夫 I/II 型與貝塞爾。
/// 都以 D（頻率距離，格點單位）與截止參數 D0 來表示，形式與 Butterworth 相同，方便統一使用。
/// </summary>
internal static class AnalogPrototypes
{
    /// <summary>切比雪夫多項式 T_n(x)，對 |x| > 1 使用雙曲函數延伸。</summary>
    public static double ChebyshevT(int n, double x)
    {
        if (Math.Abs(x) <= 1.0)
            return Math.Cos(n * Math.Acos(x));
        double v = Math.Cosh(n * Math.Acosh(Math.Abs(x)));
        return (x < 0 && n % 2 == 1) ? -v : v;
    }

    /// <summary>切比雪夫 I 型：通帶在 0 ~ D0 內有紋波，D0 為通帶邊緣。</summary>
    public static double ChebyshevI(double d, double d0, int n, double rippleDb)
    {
        double eps = Math.Sqrt(Math.Pow(10.0, rippleDb / 10.0) - 1.0);
        double t = ChebyshevT(n, d / d0);
        return 1.0 / Math.Sqrt(1.0 + eps * eps * t * t);
    }

    /// <summary>切比雪夫 II 型：阻帶在 D0 之外有紋波，D0 為阻帶起點（H(D0) = 10^(-As/20)）。</summary>
    public static double ChebyshevII(double d, double d0, int n, double stopbandDb)
    {
        if (d <= 0) return 1.0;
        double epsS = 1.0 / Math.Sqrt(Math.Pow(10.0, stopbandDb / 10.0) - 1.0);
        double t = ChebyshevT(n, d0 / d);
        if (Math.Abs(t) < 1e-12) return 0.0;
        return 1.0 / Math.Sqrt(1.0 + 1.0 / (epsS * epsS * t * t));
    }

    private static readonly Dictionary<int, double> BesselScales = new();

    /// <summary>
    /// 逆貝塞爾（reverse Bessel）多項式 θ_n(s)：θ_0 = 1，θ_1 = s + 1，θ_k = (2k−1)·θ_{k−1} + s²·θ_{k−2}。
    /// 例：θ_2 = s² + 3s + 3，θ_3 = s³ + 6s² + 15s + 15。
    /// </summary>
    private static Complex BesselPoly(int n, Complex s)
    {
        Complex y0 = 1, y1 = s + 1;
        if (n == 0) return y0;
        for (int k = 2; k <= n; k++)
        {
            Complex y2 = (2 * k - 1) * y1 + s * s * y0;
            y0 = y1;
            y1 = y2;
        }
        return y1;
    }

    /// <summary>
    /// 找出 t 使 |θ_n(jt)| / θ_n(0) = √2（即 H = 1/√2 的點），讓貝塞爾濾網在 D0 處恰為 -3 dB。
    /// 使用二分法求解，結果依階數快取。
    /// </summary>
    private static double BesselScale(int n)
    {
        lock (BesselScales)
        {
            if (BesselScales.TryGetValue(n, out double cached)) return cached;
            double theta0 = BesselPoly(n, 0).Real;
            double lo = 0, hi = 100;
            for (int it = 0; it < 200; it++)
            {
                double mid = 0.5 * (lo + hi);
                if (Complex.Abs(BesselPoly(n, new Complex(0, mid))) / theta0 < Math.Sqrt(2.0)) lo = mid;
                else hi = mid;
            }
            BesselScales[n] = 0.5 * (lo + hi);
            return BesselScales[n];
        }
    }

    /// <summary>H(D) = θ_n(0) / |θ_n(j·t·D/D0)|，其中 t 由 BesselScale 決定。</summary>
    public static double Bessel(double d, double d0, int n)
    {
        double t = BesselScale(n);
        double theta0 = BesselPoly(n, 0).Real;
        return theta0 / Complex.Abs(BesselPoly(n, new Complex(0, t * d / d0)));
    }
}
