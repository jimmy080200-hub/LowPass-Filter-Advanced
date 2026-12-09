using System.Numerics;

namespace LowPassFilter;

/// <summary>
/// 自我測試：驗證 FFT 正確性 (往返、Parseval 定理)、轉移函數公式與濾波流程。
/// 執行方式： dotnet run -- --selftest
/// </summary>
public static class SelfTest
{
    public static bool Run()
    {
        bool all = true;
        var rnd = new Random(1);

        // ---- 1. FFT 往返：IFFT(FFT(x)) == x ----
        int w = 64, h = 32;
        var orig = new Complex[w * h];
        var data = new Complex[w * h];
        for (int i = 0; i < orig.Length; i++)
        {
            orig[i] = rnd.NextDouble();
            data[i] = orig[i];
        }
        Fft2D.Transform(data, w, h, inverse: false);
        Fft2D.Transform(data, w, h, inverse: true);
        double roundTripErr = 0;
        for (int i = 0; i < orig.Length; i++)
            roundTripErr = Math.Max(roundTripErr, Complex.Abs(data[i] - orig[i]));
        all &= Check($"FFT 往返誤差 < 1e-9  (實測 {roundTripErr:E2})", roundTripErr < 1e-9);

        // ---- 2. Parseval：Σ|x|² · N == Σ|X|² ----
        var spec2 = new Complex[w * h];
        for (int i = 0; i < orig.Length; i++) spec2[i] = orig[i];
        Fft2D.Transform(spec2, w, h, inverse: false);
        double timeEnergy = 0, freqEnergy = 0;
        foreach (var c in orig) timeEnergy += c.Real * c.Real;
        foreach (var c in spec2) freqEnergy += c.Real * c.Real + c.Imaginary * c.Imaginary;
        double parsevalRel = Math.Abs(freqEnergy - orig.Length * timeEnergy) / freqEnergy;
        all &= Check($"Parseval 定理相對誤差 < 1e-9 (實測 {parsevalRel:E2})", parsevalRel < 1e-9);

        // ---- 3. 轉移函數：DC 增益為 1 (低通濾波器必須保留直流成分) ----
        // 切比雪夫 I 型在偶數階時 H(0) = 1/√(1+ε²)（通帶紋波），因此不納入此項檢查，另行驗證
        foreach (FilterKind kind in new[] { FilterKind.Ideal, FilterKind.Butterworth, FilterKind.Gaussian,
                                            FilterKind.ChebyshevII, FilterKind.Bessel })
        {
            var spec = new LowPassSpec(kind, 10, 2);
            double dc = FrequencyDomainFilter.BuildTransfer(w, h, spec)[0];
            all &= Check($"{kind}: H(0,0) = 1 (實測 {dc})", Math.Abs(dc - 1.0) < 1e-12);
        }

        // ---- 4. 公式驗證 ----
        double d0 = 20;
        // Butterworth 在 D0 處 H = 0.5；-3 dB 點 (H = 1/√2) 位於 D0·(√2-1)^(1/2n)
        var bwSpec = new LowPassSpec(FilterKind.Butterworth, d0, 3);
        double bw = bwSpec.Response(d0);
        all &= Check($"Butterworth: H(D0) = 0.5 (實測 {bw:F6})", Math.Abs(bw - 0.5) < 1e-12);
        double bw3dB = d0 * Math.Pow(Math.Sqrt(2) - 1, 1.0 / (2 * 3));
        all &= Check($"Butterworth: H(D0·(√2-1)^(1/2n)) = 1/√2 (實測 {bwSpec.Response(bw3dB):F6})",
            Math.Abs(bwSpec.Response(bw3dB) - 1 / Math.Sqrt(2)) < 1e-12);

        double gs = new LowPassSpec(FilterKind.Gaussian, d0).Response(d0);
        all &= Check($"Gaussian: H(D0) = e^(-1/2) (實測 {gs:F6})", Math.Abs(gs - Math.Exp(-0.5)) < 1e-12);

        var ideal = new LowPassSpec(FilterKind.Ideal, d0);
        all &= Check("Ideal: H(D0) = 1 且 H(D0+ε) = 0",
            ideal.Response(d0) == 1.0 && ideal.Response(d0 + 1e-3) == 0.0);

        // ---- 5. 濾波流程：截止頻率極大時 (H ≡ 1) 輸出應等於輸入 ----
        var img = new GrayImage(20, 13);   // 補零後為 64 x 32，驗證非 2 的冪次尺寸也能正確裁切
        for (int i = 0; i < img.Pixels.Length; i++) img.Pixels[i] = rnd.NextDouble() * 255;
        var passAll = FrequencyDomainFilter.Apply(img, new LowPassSpec(FilterKind.Ideal, 1e6));
        double maxDiff = 0;
        for (int i = 0; i < img.Pixels.Length; i++)
            maxDiff = Math.Max(maxDiff, Math.Abs(passAll.Output.Pixels[i] - img.Pixels[i]));
        all &= Check($"H ≡ 1 時輸出 = 輸入 (最大誤差 {maxDiff:E2})", maxDiff < 1e-6);

        // ---- 5b. 彩色：三通道獨立濾波，H ≡ 1 時每個通道都應等於輸入 ----
        var colorIn = ColorFilter.FromGrayWithGains(img, 1.0, 0.8, 0.6);
        var colorOut = ColorFilter.Apply(colorIn, new LowPassSpec(FilterKind.Ideal, 1e6));
        double colorDiff = 0;
        for (int i = 0; i < img.Pixels.Length; i++)
        {
            colorDiff = Math.Max(colorDiff, Math.Abs(colorOut.Output.R.Pixels[i] - colorIn.R.Pixels[i]));
            colorDiff = Math.Max(colorDiff, Math.Abs(colorOut.Output.G.Pixels[i] - colorIn.G.Pixels[i]));
            colorDiff = Math.Max(colorDiff, Math.Abs(colorOut.Output.B.Pixels[i] - colorIn.B.Pixels[i]));
        }
        all &= Check($"彩色 H ≡ 1 時三通道輸出 = 輸入 (最大誤差 {colorDiff:E2})", colorDiff < 1e-6);

        // ---- 5c. 新增的頻域濾網：解析式檢查 ----
        var cheb1 = new LowPassSpec(FilterKind.ChebyshevI, 20, 3, RippleDb: 1.0);
        double eps1 = Math.Sqrt(Math.Pow(10, 0.1) - 1);
        all &= Check($"Chebyshev I (n=3): H(0) = 1 (奇數階) (實測 {cheb1.Response(0):F9})",
            Math.Abs(cheb1.Response(0) - 1.0) < 1e-12);
        all &= Check($"Chebyshev I: H(D0) = 1/√(1+ε²) 通帶邊緣 (實測 {cheb1.Response(20):F9})",
            Math.Abs(cheb1.Response(20) - 1 / Math.Sqrt(1 + eps1 * eps1)) < 1e-9);

        // 切比雪夫 −3 dB 解析公式（文件引用）：I 型 D = D0·cosh(acosh(1/ε)/n)；II 型 D = D0 / cosh(acosh(1/ε_s)/n)
        double c1m3 = 20 * Math.Cosh(Math.Acosh(1 / eps1) / 3);
        all &= Check($"Chebyshev I: 解析 −3 dB 點 D = D0·cosh(acosh(1/ε)/n) 處 H = 1/√2 (實測 {cheb1.Response(c1m3):F9})",
            Math.Abs(cheb1.Response(c1m3) - 1 / Math.Sqrt(2)) < 1e-9);

        var cheb2 = new LowPassSpec(FilterKind.ChebyshevII, 20, 3, StopbandDb: 40);
        all &= Check($"Chebyshev II: H(D0) = 10^(-40/20) = 0.01 (實測 {cheb2.Response(20):F9})",
            Math.Abs(cheb2.Response(20) - 0.01) < 1e-9);
        all &= Check($"Chebyshev II: H(0) = 1 (實測 {cheb2.Response(0):F9})", Math.Abs(cheb2.Response(0) - 1) < 1e-12);

        double epsS40 = 1 / Math.Sqrt(Math.Pow(10, 4) - 1);
        double c2m3 = 20 / Math.Cosh(Math.Acosh(1 / epsS40) / 3);
        all &= Check($"Chebyshev II: 解析 −3 dB 點 D = D0 / cosh(acosh(1/ε_s)/n) 處 H = 1/√2 (實測 {cheb2.Response(c2m3):F9})",
            Math.Abs(cheb2.Response(c2m3) - 1 / Math.Sqrt(2)) < 1e-9);

        var bes = new LowPassSpec(FilterKind.Bessel, 20, 2);
        all &= Check($"Bessel: H(0) = 1 (實測 {bes.Response(0):F9})", Math.Abs(bes.Response(0) - 1) < 1e-12);
        all &= Check($"Bessel: H(D0) = 1/√2 (-3 dB 點在 D0) (實測 {bes.Response(20):F9})",
            Math.Abs(bes.Response(20) - 1 / Math.Sqrt(2)) < 1e-9);
        // Bessel n=2 的解析式：θ_2(s) = s² + 3s + 3，H(D) = 3 / √(u⁴ + 3u² + 9)，u = t·D/D0，t⁴ + 3t² − 9 = 0
        double t2 = Math.Sqrt((Math.Sqrt(45) - 3) / 2);
        double uTest = t2 * 35 / 20;
        double closedBes = 3 / Math.Sqrt(Math.Pow(uTest, 4) + 3 * uTest * uTest + 9);
        all &= Check($"Bessel n=2 與解析式 3/√(u⁴+3u²+9) 一致 (誤差 {Math.Abs(bes.Response(35) - closedBes):E1})",
            Math.Abs(bes.Response(35) - closedBes) < 1e-9);
        all &= Check($"Bessel n=2: H(0) 與 H(D0) 的解析式（t² = (√45−3)/2）",
            Math.Abs(3 / Math.Sqrt(Math.Pow(t2, 4) + 3 * t2 * t2 + 9) - 1 / Math.Sqrt(2)) < 1e-12);
        all &= Check($"Bessel: H 單調遞減 (H(10) > H(20) > H(40))",
            bes.Response(10) > bes.Response(20) && bes.Response(20) > bes.Response(40));

        // ---- 5d. 空間域與進階濾網：常數影像經過平滑後應不變 ----
        var flat = new GrayImage(24, 18);
        for (int i = 0; i < flat.Pixels.Length; i++) flat.Pixels[i] = 100.0;
        foreach (FilterType ft in new[] { FilterType.BoxMean, FilterType.Median, FilterType.Bilateral,
                                          FilterType.Guided, FilterType.TotalVariation, FilterType.HaarWavelet })
        {
            var settings = new FilterSettings(ft, Radius: 2, Levels: 2, Iterations: 20);
            var outp = FilterEngine.Apply(flat, settings).Output;
            double err = 0;
            foreach (var px in outp.Pixels) err = Math.Max(err, Math.Abs(px - 100.0));
            all &= Check($"{settings.Name}: 常數影像輸出不變 (最大誤差 {err:E2})", err < 1e-6);
        }

        // 中值濾波應能去除單一亮點（胡椒鹽）
        var spike = new GrayImage(15, 15);
        for (int i = 0; i < spike.Pixels.Length; i++) spike.Pixels[i] = 50.0;
        spike.Pixels[7 * 15 + 7] = 255.0;
        var med = SpatialFilters.Median(spike, 1);
        all &= Check($"中值濾波去除單一亮點 (實測 {med.Pixels[7 * 15 + 7]})", med.Pixels[7 * 15 + 7] == 50.0);

        // 全變分應降低影像的總變差（TV）
        var noisy = new GrayImage(32, 32);
        for (int i = 0; i < noisy.Pixels.Length; i++) noisy.Pixels[i] = 128 + (rnd.NextDouble() - 0.5) * 60;
        double tvIn = TotalVariationOf(noisy), tvOut = TotalVariationOf(SpatialFilters.TotalVariation(noisy, 0.15, 60));
        all &= Check($"全變分去噪降低總變差 (輸入 {tvIn:F1} → 輸出 {tvOut:F1})", tvOut < tvIn);

        // 各濾網都應能處理非 2 的冪次尺寸、且輸出有限值
        var odd = new GrayImage(21, 13);
        for (int i = 0; i < odd.Pixels.Length; i++) odd.Pixels[i] = rnd.NextDouble() * 255;
        bool finite = true;
        foreach (FilterType ft in Enum.GetValues<FilterType>())
        {
            var res = FilterEngine.Apply(odd, new FilterSettings(ft, Iterations: 10));
            finite &= res.Output.Width == 21 && res.Output.Height == 13 && res.Output.Pixels.All(double.IsFinite);
        }
        all &= Check("所有 12 種濾網皆可處理 21×13 影像並輸出有限值", finite);

        // ---- 5e. 所有濾網都能走完整的分析流程（報告文字 + 徑向實測 H） ----
        var scene = SyntheticImage.Create(64, 48);
        bool analysisOk = true;
        foreach (FilterType ft in Enum.GetValues<FilterType>())
        {
            var st = new FilterSettings(ft, D0: 10, Order: 2, Iterations: 20);
            var res = FilterEngine.Apply(scene, st);
            string txt = FrequencyAnalysis.Report(scene, res, st.AnalysisSpec, st.Name, st.IsFrequency);
            var (fq, hm) = FilterEngine.RadialTransfer(res);
            bool ok = txt.Length > 0 && fq.Length == hm.Length && hm.All(double.IsFinite) && hm[0] > 0.5;
            if (!ok) Console.WriteLine($"    分析流程失敗：{st.Name}");
            analysisOk &= ok;
        }
        all &= Check("所有 12 種濾網皆可產生分析報告與徑向實測 H(DC) > 0.5", analysisOk);

        // ---- 6. 參數檢查 ----
        bool thrown = false;
        try { new LowPassSpec(FilterKind.Ideal, 0).Validate(); }
        catch (ArgumentOutOfRangeException) { thrown = true; }
        all &= Check("D0 = 0 會被拒絕", thrown);

        Console.WriteLine(all ? "\n全部測試通過。" : "\n有測試失敗，請檢查。");
        return all;
    }

    private static double TotalVariationOf(GrayImage img)
    {
        int w = img.Width, h = img.Height;
        double tv = 0;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                double v = img.Pixels[y * w + x];
                if (x + 1 < w) tv += Math.Abs(img.Pixels[y * w + x + 1] - v);
                if (y + 1 < h) tv += Math.Abs(img.Pixels[(y + 1) * w + x] - v);
            }
        return tv;
    }

    private static bool Check(string name, bool ok)
    {
        Console.WriteLine($"[{(ok ? "PASS" : "FAIL")}] {name}");
        return ok;
    }
}
