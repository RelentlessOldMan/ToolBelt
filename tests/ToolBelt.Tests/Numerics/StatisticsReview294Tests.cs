using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using ToolBelt.Numerics;
using ToolBelt.Quality;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Numerics
{
    // Regressions from review round 294 (statistics, confirmation pass): each test failed before its fix.
    public sealed class StatisticsReview294Tests
    {
        private const double MinNormal = 2.2250738585072014e-308;

        private static void Near(double expected, double actual, string what)
            => Check.True(Math.Abs(actual - expected) <= 1e-12 * Math.Abs(expected) + 1e-320, $"{what}: expected {expected:R}, got {actual:R}");

        // x, d1, d2, lower, upper from mpmath at 450 digits. y = d2/(d1·x + d2) is below the normal range while d1·x + d2
        // stays finite: the first rows are the review's, the rest random (d1 1e-3 to 1e6, d2 1e-300 to 2 and then 1e-4 to
        // 2, where a subnormal y's lost digits show in both tails; y 1e-330 to MinNormal).
        private static readonly double[][] Rows =
        {
            new[] { 1.7976931348623157e+308, 0.3, 1e-17, 3.7708323217484844126e-15, 9.9999999999999622917e-1 },
            new[] { 1e+300, 0.3, 1e-30, 3.8254644278172530838e-28, 1.0 },
            new[] { 1e+100, 0.3, 1e-300, 4.6313692103651688706e-298, 1.0 },
            new[] { 1e+20, 1.0, 1e-300, 3.6910676205960726399e-298, 1.0 },
            new[] { 2.6648194961756872e+172, 0.038424549822131664, 2.8325266790382847e-155, 1.1353391840292880021e-152, 1.0 },
            new[] { 4.589261587446215e+143, 4282.197672686825, 5.584078113506843e-170, 2.0120245896977646785e-167, 1.0 },
            new[] { 8.287318117837342e+129, 56916.52655221212, 1.784464460602312e-181, 6.3835016873965100163e-179, 1.0 },
            new[] { 1.1284137493930783e+187, 0.6002135665213639, 5.698289942404952e-122, 2.0294259396064162675e-119, 1.0 },
            new[] { 2.0942384082579915e+125, 0.5613485707129016, 4.264439962695807e-194, 1.5701946866924569744e-191, 1.0 },
            new[] { 1.7358987119646925e+100, 56599.10612492937, 1.8041783473996844e-217, 6.5852224949437642549e-215, 1.0 },
            new[] { 6.56619798675093e+70, 11.4875625738203, 8.644292035498697e-254, 3.2241830806762997242e-251, 1.0 },
            new[] { 2.1038333172070444e+83, 87.85709439120289, 6.708614278001428e-239, 2.4835294264065896245e-236, 1.0 },
            new[] { 9.032185697560737e+130, 0.016382026329970354, 1.5255174900426352e-194, 6.6037828080205596016e-192, 1.0 },
            new[] { 6.112634192960446e+98, 1096.0049256264635, 3.2531167867278847e-223, 1.203453800412952047e-220, 1.0 },
            new[] { 3.000315992794762e+262, 0.08953638576322229, 1.7191762831481254e-57, 6.4893263188529040575e-55, 1.0 },
            new[] { 2.313131815388727e+216, 69184.4112789102, 8.059417875506484e-109, 3.0110302008015908428e-106, 1.0 },
            new[] { 2.325577749821206e+157, 9069.426295082343, 1.9037764244924562e-161, 6.972945064896182914e-159, 1.0 },
            new[] { 7.811745829818908e+256, 0.024731744503495398, 4.65914605637463e-67, 1.913510546705319433e-64, 1.0 },
            new[] { 8.196075758639137e+269, 0.33513136177281333, 5.795067149308882e-39, 2.0693349158947587106e-36, 1.0 },
            new[] { 3.300299351987701e+156, 57318.12762486637, 3.308232295417465e-155, 1.1847069519759540861e-152, 1.0 },
            new[] { 3.258833631914375e+189, 4542.808232812104, 4.701646554624051e-136, 1.7586268294480007448e-133, 1.0 },
            new[] { 8.290876887668057e+214, 9.928171157072375, 1.320058711947838e-92, 4.6640878158387216945e-90, 1.0 },
            new[] { 1.2526128770431263e+99, 0.021910925000306992, 5.096840237908385e-216, 2.0676630409343421001e-213, 1.0 },
            new[] { 1.0837806398188146e+159, 280500.870506417, 6.989550923722848e-165, 2.6011248363691164273e-162, 1.0 },
            new[] { 2.4001610562551116e+216, 145877.5729808266, 1.7806126787082187e-103, 6.5432099440829338179e-101, 1.0 },
            new[] { 4.28587102543588e+60, 0.16684191765835535, 1.0054784438796507e-256, 3.7159165089722847712e-254, 1.0 },
            new[] { 7.250924504041379e+216, 11.706083554965192, 1.1773921274848404e-95, 4.2275769848736923143e-93, 1.0 },
            new[] { 8.205191597119758e+219, 0.06344390675048275, 4.1307068933627347e-95, 1.5539994934737994042e-92, 1.0 },
            new[] { 1.2979274506027284e+79, 5281.00942837665, 1.880561483001399e-242, 6.9475005893649282131e-240, 1.0 },
            new[] { 6.612225929518532e+40, 103.04094051242329, 5.1256201879546605e-275, 1.8598175508485647215e-272, 1.0 },
            new[] { 9.30428195741157e+143, 1935.8718511176712, 1.6130536028272827e-178, 5.9763523773337108564e-176, 1.0 },
            new[] { 1.1281393754523718e+278, 16.63626520342265, 8.755668523897233e-41, 3.2074323411379321337e-38, 1.0 },
            new[] { 340552518117818.2, 0.024267559933292274, 4.139951733762573e-298, 1.649537715079698404e-295, 1.0 },
            new[] { 1.6890468370770431e+192, 3235.890552066321, 1.4475443331378704e-121, 5.2182501816942346612e-119, 1.0 },
            new[] { 2.239864107000459e+255, 0.01246768645367716, 1.4612462939115778e-57, 6.3918824434964585676e-55, 1.0 },
            new[] { 1.598872742916602e+301, 3481.6399166323868, 4.247424485112076e-06, 1.4982870105542211241e-3, 9.9850171298944577888e-1 },
            new[] { 2.885799113868891e+152, 5.0630806303482485, 3.258615438927813e-173, 1.219609996617948444e-170, 1.0 },
            new[] { 5.51853406847212e+165, 1306.6203054268847, 6.4568671482563765e-140, 2.2671614028964147243e-137, 1.0 },
            new[] { 4.639603607854375e+276, 7.358256953546945, 2.2494523684665839e-35, 8.0652523382020115294e-33, 1.0 },
            new[] { 1.6546086822842838e+65, 170.47862405120432, 7.689493773257543e-261, 2.8805930150955498358e-258, 1.0 },
            new[] { 1.2927273739732333e+143, 2962.583856300851, 9.32316213388747e-166, 3.308041196123095815e-163, 1.0 },
            new[] { 5.189482289983754e+258, 588579.7325376758, 1.9690965792003773e-64, 7.3104422853928572243e-62, 1.0 },
            new[] { 3.749975344813587e+234, 2125.131222687419, 4.842117939645356e-77, 1.7333929118266779274e-74, 1.0 },
            new[] { 3.0089904846603244e+144, 2456.955141338599, 2.5305901843329424e-172, 9.2101637023419044718e-170, 1.0 },
            new[] { 1.7360225354321748e+304, 1909.439462171623, 0.5300800265859608, 1.0, 1.8011938737273316186e-81 },
            new[] { 1.57064326844331e+301, 61633.50729905971, 0.014874354781141958, 9.9442858829494312412e-1, 5.5714117050568758776e-3 },
            new[] { 3.371189801360821e+306, 0.1136769389314392, 0.00013810225757251312, 4.9158786987552952653e-2, 9.5084121301244704735e-1 },
            new[] { 2.5396469119879726e+307, 0.07824837919216983, 0.02743860623160463, 9.9995572077701798429e-1, 4.4279222982015711646e-5 },
            new[] { 6.923788363108696e+305, 22.744804062902567, 0.001289695934437281, 3.6777585292218500301e-1, 6.3222414707781499699e-1 },
            new[] { 1.1351190990148696e+306, 80.08747501933759, 1.1379310707736658, 1.0, 5.9561898788071003182e-175 },
            new[] { 6.458841461633592e+302, 1208.8785628947435, 0.0005159817649783187, 1.6628709354854680452e-1, 8.3371290645145319548e-1 },
            new[] { 1.867086281952849e+304, 3645.2700184233227, 0.7458018703606379, 1.0, 2.6808779382897084239e-114 },
            new[] { 3.707637333742372e+306, 8.418272352122292, 0.000375890033558314, 1.2558295540077715583e-1, 8.7441704459922284417e-1 },
            new[] { 4.371185247524656e+303, 17.2134236110531, 0.00022264384588326875, 7.5763572432693352062e-2, 9.2423642756730664794e-1 },
            new[] { 2.499880565049355e+302, 169.41592956110517, 0.0008547847010679147, 2.5967321833069556959e-1, 7.4032678166930443041e-1 },
            new[] { 1.3951729724305318e+302, 246485.89985068567, 0.5043431229097396, 1.0, 5.0088035809018866145e-77 },
            new[] { 4.879241047456977e+305, 36.45599775075931, 0.04564434756958427, 9.9999990197642369216e-1, 9.8023576307839398529e-8 },
            new[] { 2.171404211758563e+307, 0.001700527430074864, 0.0004047534247688764, 3.0023895191997616819e-1, 6.9976104808002383181e-1 },
            new[] { 6.251481644778863e+302, 72188.3226227566, 0.13916878532560142, 1.0, 7.3341863614358374229e-22 },
            new[] { 2.3275336069581696e+306, 4.490090069898222, 0.0001317828131721119, 4.6002514353057965793e-2, 9.5399748564694203421e-1 },
            new[] { 8.476430642522899e+305, 67.06722233173866, 0.0009462297915588569, 2.8582749471626193529e-1, 7.1417250528373806471e-1 },
            new[] { 4.8647222831756316e+302, 17650.87988026777, 0.00033855923401926165, 1.1250635634622723614e-1, 8.8749364365377276386e-1 },
            new[] { 5.14200789637504e+306, 0.8732562167998138, 0.01863025608163287, 9.9868041418798121803e-1, 1.3195858120187819698e-3 },
            new[] { 2.9313399420533657e+300, 836793.686058291, 0.0005818439603988261, 1.841099076026288769e-1, 8.158900923973711231e-1 },
            new[] { 7.750701874956506e+302, 102720.88042767665, 0.16038301235717994, 1.0, 4.3737940342563697152e-25 },
            new[] { 6.793523934701962e+301, 142932.00352402913, 0.0009579747970941191, 2.8557583324150086276e-1, 7.1442416675849913724e-1 },
            new[] { 1.9070762005252528e+306, 1.6538283053736216, 0.02599606344556735, 9.9990144331121482153e-1, 9.8556688785178474782e-5 },
            new[] { 1.8898351727908184e+306, 0.014334416579658827, 0.0001802701423289667, 7.3606991113823900199e-2, 9.263930088861760998e-1 },
        };

        // f, df1, df2, upper (mpmath): integer degrees of freedom as GaugeRR passes them.
        private static readonly double[][] IntegerRows =
        {
            new[] { 1e+308, 1.0, 1.0, 6.3661977236758133958e-155 },
            new[] { 1.7e+308, 1.0, 3.0, 9.9494108265507723309e-463 },
            new[] { 5e+307, 2.0, 1.0, 9.9999999999999999451e-155 },
            new[] { 5e+306, 30.0, 1.0, 3.5386418380398721151e-154 },
            new[] { 1.79e+308, 1.0, 2.0, 5.5865921787709498337e-309 },
            new[] { 9e+307, 2.0, 2.0, 1.1111111111111110496e-308 },
        };

        // BetaI saw 1 − y = 1 and returned lower 1, upper 0: FCdf(1e300, 0.3, 1e-30) was 1, not 3.8e-28, and a subnormal y
        // kept a few digits (FCdf(1e20, 1, 1e-300) was 1.5e-8 off).
        public void FTails_YBelowTheNormalRange_MatchMpmath()
        {
            foreach (double[] c in Rows)
            {
                Check.True(c[1] * c[0] + c[2] < double.PositiveInfinity && c[2] / (c[1] * c[0] + c[2]) < MinNormal, "row in range");
                string at = $"({c[0]:R}, {c[1]:R}, {c[2]:R})";
                Near(c[3], Distributions.FCdf(c[0], c[1], c[2]), "FCdf" + at);
                Near(c[4], Distributions.FSurvival(c[0], c[1], c[2]), "FSurvival" + at);
                Near(c[4], Anova.FUpperTailProbability(c[0], c[1], c[2]), "Anova" + at);
            }
        }

        // Integer degrees of freedom keep y = df2/(df1·f + df2) above 5.6e-309, at most 2 bits short of normal, so GaugeRR's
        // copy took the guard to stay in step with Distributions rather than to fix a visible error: this pins the two.
        public void GaugeRR_FTest_IntegerDf_YBelowTheNormalRange_MatchesMpmath()
        {
            MethodInfo fTest = typeof(GaugeRR).GetMethod("FTest", BindingFlags.NonPublic | BindingFlags.Static)!;
            foreach (double[] c in IntegerRows)
            {
                var r = ((double F, double P))fTest.Invoke(null, new object[] { c[0], 1.0, (int)c[1], (int)c[2] })!;
                string at = $"({c[0]:R}, {c[1]:R}, {c[2]:R})";
                Near(c[3], r.P, "GaugeRR" + at);
                Near(c[3], Distributions.FSurvival(c[0], c[1], c[2]), "FSurvival" + at);
            }
        }

        // The quantile solver stopped on the false step to 1: FQuantile(1e-20, 0.3, 1e-30) was 1.349e294, where the CDF
        // stays below 3.9e-28 up to double.MaxValue, and at d2 = 1e-300 p = 1e-20 and 1e-100 gave the same value.
        public void FQuantile_PastTheCdfAtMaxValue_IsInfinity_AndRoundTripsBelowIt()
        {
            Check.True(double.IsPositiveInfinity(Distributions.FQuantile(1e-20, 0.3, 1e-30)), "FQuantile(1e-20, 0.3, 1e-30)");
            Check.True(double.IsPositiveInfinity(Distributions.FQuantile(1e-20, 0.3, 1e-300)), "FQuantile(1e-20, 0.3, 1e-300)");
            Check.True(double.IsPositiveInfinity(Distributions.FQuantile(1e-100, 0.3, 1e-300)), "FQuantile(1e-100, 0.3, 1e-300)");
            int solved = 0;
            foreach (double[] c in Rows)
            {
                double p = c[3];
                if (!(p >= MinNormal && p < 0.5)) continue;
                double x = Distributions.FQuantile(p, c[1], c[2]), top = Distributions.FCdf(double.MaxValue, c[1], c[2]);
                double back = Distributions.FCdf(x, c[1], c[2]);
                // At the row x = double.MaxValue, p is the CDF there and the root may round past it.
                if (double.IsPositiveInfinity(x)) Check.True(p >= top * (1 - 1e-12), $"F({c[1]:R}, {c[2]:R}) at {p:R}: ∞ below the top {top:R}");
                else Check.True(Math.Abs(back - p) <= 1e-9 * p, $"F({c[1]:R}, {c[2]:R}) at {p:R}: x {x:R}, CDF {back:R}");
                double beyond = top * 2;
                if (beyond < 0.5)
                    Check.True(double.IsPositiveInfinity(Distributions.FQuantile(beyond, c[1], c[2])), $"F({c[1]:R}, {c[2]:R}) at {beyond:R}");
                solved++;
            }
            Check.True(solved >= 20, $"solved {solved}");
        }

        // ---------------- .NET Framework array limits ----------------

        private static bool OnFramework => RuntimeInformation.FrameworkDescription.StartsWith(".NET Framework", StringComparison.Ordinal);

        // A list that claims a length without holding it: the limits are checked before anything is read.
        private sealed class Virtual : IReadOnlyList<double>
        {
            public Virtual(int count) { Count = count; }
            public int Count { get; }
            public double this[int index] => 1;
            public IEnumerator<double> GetEnumerator() { for (int i = 0; i < Count; i++) yield return 1; }
            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        }

        // .NET Framework caps an array of doubles at 0x7FEFFFFF; a count between it and Array.MaxLength passed the checks
        // and threw OutOfMemoryException (as round 111 fixed in the collections).
        public void FrameworkArrayLimit_IsAnArgumentError()
        {
            if (!OnFramework) return;   // .NET allows 0x7FFFFFC7; these sizes would allocate there
            const int past = 0x7FF00000, half = past / 2;   // above .NET Framework's 0x7FEFFFFF, below Array.MaxLength
            var one = new double[] { 1, 2 };
            Func<IReadOnlyList<double>, double> mean = s => s[0];
            Check.Equal("resamples", Check.Throws<ArgumentOutOfRangeException>(() => Bootstrap.PercentileInterval(one, mean, new Random(1), past)).ParamName);
            Check.Equal("sample", Check.Throws<ArgumentException>(() => Bootstrap.PercentileInterval(new Virtual(past), mean, new Random(1))).ParamName);
            // A count past the cap still serves an exact test, whose null distribution is small; Monte Carlo needs the array.
            Check.True(PermutationTest.TwoSample(one, one, new Random(1), past).IsExact, "exact two-sample");
            Check.True(PermutationTest.Paired(one, one, new Random(1), past).IsExact, "exact paired");
            var many = new double[17];     // C(34, 17) = 2.3e9 rearrangements
            var pairs = new double[31];    // 2^31 sign patterns
            for (int i = 0; i < many.Length; i++) many[i] = i;
            for (int i = 0; i < pairs.Length; i++) pairs[i] = i + 1;
            Check.Equal("permutations", Check.Throws<ArgumentOutOfRangeException>(() => PermutationTest.TwoSample(many, many, new Random(1), past)).ParamName);
            Check.Equal("permutations", Check.Throws<ArgumentOutOfRangeException>(() => PermutationTest.Paired(pairs, new double[31], new Random(1), past)).ParamName);
            Check.Equal("b", Check.Throws<ArgumentException>(() => PermutationTest.TwoSample(new Virtual(half), new Virtual(half), new Random(1))).ParamName);
            Check.Equal("first", Check.Throws<ArgumentException>(() => PermutationTest.Paired(new Virtual(past), new Virtual(past), new Random(1))).ParamName);
            Check.Equal("b", Check.Throws<ArgumentException>(() => HypothesisTests.MannWhitneyU(new Virtual(half), new Virtual(half))).ParamName);
        }
    }
}
