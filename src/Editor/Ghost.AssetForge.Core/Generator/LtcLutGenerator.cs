using Ghost.Core.Utilities;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using Misaki.HighPerformance.Mathematics;

namespace Ghost.AssetForge.Core.Generator;

internal unsafe class LtcLutGenerator
{
    private const int TABLE_RESOLUTION = 64;
    private const int SAMPLE_COUNT = 32;
    private const float MIN_ROUGHNESS = 0.001f;
    private const int MAX_ITERATIONS = 100;
    private const double FIT_EXPLORE_DELTA = 0.05;
    private const double TOLERANCE = 1e-5;

    private interface ILtcBrdf
    {
        double Eval(float3 tsView, float3 tsLight, float alpha, out double pdf);
        float3 GetSamplingDirection(float3 tsView, float alpha, float u1, float u2);
    }

    private readonly struct GgxBrdf : ILtcBrdf
    {
        public double Eval(float3 tsView, float3 tsLight, float alpha, out double pdf)
        {
            if (tsView.z <= 0.0f)
            {
                pdf = 0.0;
                return 0.0;
            }

            var lambdaV = Lambda(tsView.z, alpha);
            var g2 = 0.0;
            if (tsLight.z > 0.0f)
            {
                var lambdaL = Lambda(tsLight.z, alpha);
                g2 = 1.0 / (1.0 + lambdaV + lambdaL);
            }

            var h = tsView + tsLight;
            var lenH = math.length(h);
            h = lenH > 1e-8f ? h / lenH : new float3(0.0f, 0.0f, 1.0f);

            var slopeX = (double)h.x / h.z;
            var slopeY = (double)h.y / h.z;
            var a = (double)alpha;
            var d = 1.0 / (1.0 + (slopeX * slopeX + slopeY * slopeY) / (a * a));
            d = (d * d) / (Math.PI * a * a * h.z * h.z * h.z * h.z);

            var res = d * g2 / 4.0 / tsView.z;
            pdf = Math.Abs(d * h.z / 4.0 / math.dot(tsView, h));
            return res;
        }

        public float3 GetSamplingDirection(float3 tsView, float alpha, float u1, float u2)
        {
            var phi = 2.0f * MathF.PI * u1;
            var r = alpha * MathF.Sqrt(u2 / MathF.Max(1.0f - u2, 1e-7f));
            var h = math.normalize(new float3(r * MathF.Cos(phi), r * MathF.Sin(phi), 1.0f));
            return -tsView + 2.0f * h * math.dot(h, tsView);
        }

        private static double Lambda(float cosTheta, float alpha)
        {
            if (cosTheta >= 1.0f)
            {
                return 0.0;
            }

            var a = 1.0 / alpha / Math.Tan(Math.Acos(cosTheta));
            return 0.5 * (-1.0 + Math.Sqrt(1.0 + 1.0 / (a * a)));
        }
    }

    private readonly struct DisneyDiffuseBrdf : ILtcBrdf
    {
        public double Eval(float3 tsView, float3 tsLight, float alpha, out double pdf)
        {
            if (tsView.z <= 0.0f)
            {
                pdf = 0.0;
                return 0.0;
            }

            var nDotL = Math.Max(0.0, tsLight.z);
            var nDotV = Math.Max(0.0, tsView.z);
            var lDotV = Math.Max(0.0, math.dot(tsLight, tsView));

            var perceptualRoughness = Math.Sqrt(Math.Max(0.002f, alpha));
            var fd90 = 0.5 + perceptualRoughness * (1.0 + lDotV);

            var lightScatter = FSchlick(1.0, fd90, nDotL);
            var viewScatter = FSchlick(1.0, fd90, nDotV);

            var res = (lightScatter * viewScatter / Math.PI) / 1.03571 * nDotL;
            pdf = nDotL / Math.PI;
            return res;
        }

        public float3 GetSamplingDirection(float3 tsView, float alpha, float u1, float u2)
        {
            var r = MathF.Sqrt(u1);
            var phi = 2.0f * MathF.PI * u2;
            return new float3(r * MathF.Cos(phi), r * MathF.Sin(phi), MathF.Sqrt(MathF.Max(0.0f, 1.0f - u1)));
        }

        private static double FSchlick(double f0, double f90, double cosTheta)
        {
            var x = 1.0 - cosTheta;
            var x2 = x * x;
            return f0 + (f90 - f0) * (x2 * x2 * x);
        }
    }

    private struct Mat3x3d
    {
        public double m00, m01, m02;
        public double m10, m11, m12;
        public double m20, m21, m22;
    }

    private struct LtcData
    {
        public double magnitude;
        public double x0, x1, x2;
        public double y0, y1, y2;
        public double z0, z1, z2;
        public double m11, m22, m13;
        public Mat3x3d m;
        public Mat3x3d invM;
        public double detM;
    }

    private sealed class NelderMeadSolver
    {
        private readonly int _dim;
        private readonly int _nbPoints;
        private readonly double[][] _s;
        private readonly double[] _f;
        private readonly double[] _o;
        private readonly double[] _r;
        private readonly double[] _c;
        private readonly double[] _e;

        public NelderMeadSolver(int dimensions)
        {
            _dim = dimensions;
            _nbPoints = dimensions + 1;
            _s = new double[_nbPoints][];
            for (var i = 0; i < _nbPoints; i++)
            {
                _s[i] = new double[dimensions];
            }
            _f = new double[_nbPoints];
            _o = new double[dimensions];
            _r = new double[dimensions];
            _c = new double[dimensions];
            _e = new double[dimensions];
        }

        public double FindFit(double[] pMin, double[] start, double delta, double tolerance, int maxIterations, Func<double[], double> objective)
        {
            Array.Copy(start, _s[0], _dim);
            for (var i = 1; i < _nbPoints; i++)
            {
                Array.Copy(start, _s[i], _dim);
                _s[i][i - 1] += delta;
            }

            for (var i = 0; i < _nbPoints; i++)
            {
                _f[i] = objective(_s[i]);
            }

            var lo = 0;
            for (var iter = 0; iter < maxIterations; iter++)
            {
                lo = 0;
                var hi = 0;
                var nh = 0;
                for (var i = 1; i < _nbPoints; i++)
                {
                    if (_f[i] < _f[lo])
                    {
                        lo = i;
                    }
                    if (_f[i] > _f[hi])
                    {
                        nh = hi;
                        hi = i;
                    }
                    else if (_f[i] > _f[nh])
                    {
                        nh = i;
                    }
                }

                var a = Math.Abs(_f[lo]);
                var b = Math.Abs(_f[hi]);
                if (2.0 * Math.Abs(a - b) < (a + b) * tolerance)
                {
                    break;
                }

                Array.Clear(_o);
                for (var i = 0; i < _nbPoints; i++)
                {
                    if (i != hi)
                    {
                        for (var d = 0; d < _dim; d++)
                        {
                            _o[d] += _s[i][d];
                        }
                    }
                }

                for (var d = 0; d < _dim; d++)
                {
                    _o[d] /= _dim;
                    _r[d] = _o[d] + 1.0 * (_o[d] - _s[hi][d]);
                }

                var fr = objective(_r);
                if (fr < _f[nh])
                {
                    if (fr < _f[lo])
                    {
                        for (var d = 0; d < _dim; d++)
                        {
                            _e[d] = _o[d] + 2.0 * (_o[d] - _s[hi][d]);
                        }

                        var fe = objective(_e);
                        if (fe < fr)
                        {
                            Array.Copy(_e, _s[hi], _dim);
                            _f[hi] = fe;
                            continue;
                        }
                    }

                    Array.Copy(_r, _s[hi], _dim);
                    _f[hi] = fr;
                    continue;
                }

                for (var d = 0; d < _dim; d++)
                {
                    _c[d] = _o[d] - 0.5 * (_o[d] - _s[hi][d]);
                }

                var fc = objective(_c);
                if (fc < _f[hi])
                {
                    Array.Copy(_c, _s[hi], _dim);
                    _f[hi] = fc;
                    continue;
                }

                for (var k = 0; k < _nbPoints; k++)
                {
                    if (k == lo)
                    {
                        continue;
                    }

                    for (var d = 0; d < _dim; d++)
                    {
                        _s[k][d] = _s[lo][d] + 0.5 * (_s[k][d] - _s[lo][d]);
                    }
                    _f[k] = objective(_s[k]);
                }
            }

            Array.Copy(_s[lo], pMin, _dim);
            return _f[lo];
        }
    }

    private static void GetRoughnessAndAngle(int roughnessIndex, int thetaIndex, int resolution, out float alpha, out float cosTheta)
    {
        var perceptualRoughness = (float)roughnessIndex / (resolution - 1);
        alpha = MathF.Max(MIN_ROUGHNESS, perceptualRoughness * perceptualRoughness);

        var v = (float)thetaIndex / (resolution - 1);
        cosTheta = MathF.Max(3.7540225e-4f, 1.0f - v * v);
    }

    private static void UpdateMatrices(ref LtcData data)
    {
        data.m.m00 = data.m11 * data.x0;
        data.m.m01 = data.m22 * data.y0;
        data.m.m02 = data.m13 * data.x0 + data.z0;

        data.m.m10 = data.m11 * data.x1;
        data.m.m11 = data.m22 * data.y1;
        data.m.m12 = data.m13 * data.x1 + data.z1;

        data.m.m20 = data.m11 * data.x2;
        data.m.m21 = data.m22 * data.y2;
        data.m.m22 = data.m13 * data.x2 + data.z2;

        var a = data.m;
        var det = (a.m00 * a.m11 * a.m22 + a.m01 * a.m12 * a.m20 + a.m02 * a.m10 * a.m21)
            - (a.m20 * a.m11 * a.m02 + a.m21 * a.m12 * a.m00 + a.m22 * a.m10 * a.m01);
        data.detM = det;
        var invDet = 1.0 / det;

        data.invM.m00 = +(a.m11 * a.m22 - a.m21 * a.m12) * invDet;
        data.invM.m10 = 0.0;
        data.invM.m20 = +(a.m10 * a.m21 - a.m20 * a.m11) * invDet;

        data.invM.m01 = 0.0;
        data.invM.m11 = +(a.m00 * a.m22 - a.m20 * a.m02) * invDet;
        data.invM.m21 = 0.0;

        data.invM.m02 = +(a.m01 * a.m12 - a.m11 * a.m02) * invDet;
        data.invM.m12 = 0.0;
        data.invM.m22 = +(a.m00 * a.m11 - a.m10 * a.m01) * invDet;
    }

    private static float3 TransformMat(in Mat3x3d a, float3 b)
    {
        return new float3(
            (float)(b.x * a.m00 + b.y * a.m01 + b.z * a.m02),
            (float)(b.x * a.m10 + b.y * a.m11 + b.z * a.m12),
            (float)(b.x * a.m20 + b.y * a.m21 + b.z * a.m22));
    }

    private static double EvalLtc(in LtcData data, float3 tsLight)
    {
        var lOrig = TransformMat(in data.invM, tsLight);
        var l = math.length(lOrig);
        lOrig /= MathF.Max(l, 1e-7f);
        var d = Math.Max(0.0, lOrig.z) / Math.PI;
        var jacobian = 1.0 / (data.detM * l * l * l);
        return data.magnitude * d * jacobian;
    }

    private static void ComputeAverageTerms<TBrdf>(TBrdf brdf, float3 tsView, float alpha, ref LtcData data)
        where TBrdf : struct, ILtcBrdf
    {
        data.magnitude = 0.0;
        data.z0 = 0.0;
        data.z1 = 0.0;
        data.z2 = 0.0;

        for (var j = 0; j < SAMPLE_COUNT; j++)
        {
            for (var i = 0; i < SAMPLE_COUNT; i++)
            {
                var u1 = (i + 0.5f) / SAMPLE_COUNT;
                var u2 = (j + 0.5f) / SAMPLE_COUNT;
                var tsLight = brdf.GetSamplingDirection(tsView, alpha, u1, u2);
                var eval = brdf.Eval(tsView, tsLight, alpha, out var pdf);
                if (pdf <= 0.0)
                {
                    continue;
                }

                var weight = eval / pdf;
                data.magnitude += weight;
                data.z0 += weight * tsLight.x;
                data.z1 += weight * tsLight.y;
                data.z2 += weight * tsLight.z;
            }
        }

        data.magnitude /= SAMPLE_COUNT * SAMPLE_COUNT;
        data.z1 = 0.0;
        var len = Math.Sqrt(data.z0 * data.z0 + data.z2 * data.z2);
        if (len > 0.0)
        {
            data.z0 /= len;
            data.z2 /= len;
        }
        else
        {
            data.z0 = 0.0;
            data.z2 = 1.0;
        }

        data.x0 = data.z2;
        data.x1 = 0.0;
        data.x2 = -data.z0;
        data.y0 = 0.0;
        data.y1 = 1.0;
        data.y2 = 0.0;
    }

    private static double ComputeError<TBrdf>(in LtcData data, TBrdf brdf, float3 tsView, float alpha)
        where TBrdf : struct, ILtcBrdf
    {
        var sumError = 0.0;
        for (var j = 0; j < SAMPLE_COUNT; j++)
        {
            for (var i = 0; i < SAMPLE_COUNT; i++)
            {
                var u1 = (i + 0.5f) / SAMPLE_COUNT;
                var u2 = (j + 0.5f) / SAMPLE_COUNT;

                // Importance sample LTC
                var theta = MathF.Acos(MathF.Sqrt(u1));
                var phi = 2.0f * MathF.PI * u2;
                var d = new float3(MathF.Sin(theta) * MathF.Cos(phi), MathF.Sin(theta) * MathF.Sin(phi), MathF.Cos(theta));
                var lLtc = math.normalize(TransformMat(in data.m, d));
                var evalBrdf = brdf.Eval(tsView, lLtc, alpha, out var pdfBrdf);
                var evalLtc = EvalLtc(in data, lLtc);
                var pdfLtc = evalLtc / data.magnitude;
                var err = Math.Abs(evalBrdf - evalLtc);
                err = err * err * err;
                if (err > 0.0)
                {
                    sumError += err / (pdfLtc + pdfBrdf);
                }

                // Importance sample BRDF
                var lBrdf = brdf.GetSamplingDirection(tsView, alpha, u1, u2);
                evalBrdf = brdf.Eval(tsView, lBrdf, alpha, out pdfBrdf);
                evalLtc = EvalLtc(in data, lBrdf);
                pdfLtc = evalLtc / data.magnitude;
                err = Math.Abs(evalBrdf - evalLtc);
                err = err * err * err;
                if (err > 0.0)
                {
                    sumError += err / (pdfLtc + pdfBrdf);
                }
            }
        }

        return sumError / (SAMPLE_COUNT * SAMPLE_COUNT);
    }

    private static void FitSlice<TBrdf>(TBrdf brdf, int resolution, Half* dstSlice)
        where TBrdf : struct, ILtcBrdf
    {
        var table = new LtcData[resolution * resolution];
        var initialFitter = new NelderMeadSolver(3);
        var startFit = new double[3];
        var resultFit = new double[3];

        for (var rIdx = resolution - 1; rIdx >= 0; rIdx--)
        {
            GetRoughnessAndAngle(rIdx, 0, resolution, out var alpha, out var cosTheta);
            var tsView = new float3(MathF.Sqrt(MathF.Max(0.0f, 1.0f - cosTheta * cosTheta)), 0.0f, cosTheta);
            var data = default(LtcData);
            ComputeAverageTerms(brdf, tsView, alpha, ref data);
            data.x0 = 1.0; data.x1 = 0.0; data.x2 = 0.0;
            data.y0 = 0.0; data.y1 = 1.0; data.y2 = 0.0;
            data.z0 = 0.0; data.z1 = 0.0; data.z2 = 1.0;

            if (rIdx == resolution - 1)
            {
                data.m11 = 1.0;
                data.m22 = 1.0;
            }
            else
            {
                data.m11 = table[rIdx + 1].m11;
                data.m22 = table[rIdx + 1].m22;
            }
            data.m13 = 0.0;
            UpdateMatrices(ref data);

            if (data.magnitude > 1e-6)
            {
                startFit[0] = data.m11;
                startFit[1] = data.m22;
                startFit[2] = data.m13;
                initialFitter.FindFit(resultFit, startFit, FIT_EXPLORE_DELTA, TOLERANCE, MAX_ITERATIONS, p =>
                {
                    data.m11 = Math.Max(p[0], 1e-7);
                    data.m22 = data.m11;
                    data.m13 = 0.0;
                    UpdateMatrices(ref data);
                    return ComputeError(in data, brdf, tsView, alpha);
                });

                data.m11 = Math.Max(resultFit[0], 1e-7);
                data.m22 = data.m11;
                data.m13 = 0.0;
                UpdateMatrices(ref data);
            }

            table[rIdx] = data;
        }

        Parallel.For(0, resolution, rIdx =>
        {
            var fitter = new NelderMeadSolver(3);
            var localStart = new double[3];
            var localRes = new double[3];

            for (var tIdx = 1; tIdx < resolution; tIdx++)
            {
                GetRoughnessAndAngle(rIdx, tIdx, resolution, out var alpha, out var cosTheta);
                var tsView = new float3(MathF.Sqrt(MathF.Max(0.0f, 1.0f - cosTheta * cosTheta)), 0.0f, cosTheta);
                var data = default(LtcData);
                ComputeAverageTerms(brdf, tsView, alpha, ref data);

                var prev = table[(tIdx - 1) * resolution + rIdx];
                data.m11 = prev.m11;
                data.m22 = prev.m22;
                data.m13 = prev.m13;
                UpdateMatrices(ref data);

                if (data.magnitude > 1e-6)
                {
                    localStart[0] = data.m11;
                    localStart[1] = data.m22;
                    localStart[2] = data.m13;
                    fitter.FindFit(localRes, localStart, FIT_EXPLORE_DELTA, TOLERANCE, MAX_ITERATIONS, p =>
                    {
                        data.m11 = Math.Max(p[0], 1e-7);
                        data.m22 = Math.Max(p[1], 1e-7);
                        data.m13 = p[2];
                        UpdateMatrices(ref data);
                        return ComputeError(in data, brdf, tsView, alpha);
                    });

                    data.m11 = Math.Max(localRes[0], 1e-7);
                    data.m22 = Math.Max(localRes[1], 1e-7);
                    data.m13 = localRes[2];
                    UpdateMatrices(ref data);
                }

                table[tIdx * resolution + rIdx] = data;
            }
        });

        for (var i = 0; i < resolution * resolution; i++)
        {
            var inv = table[i].invM;
            var factor = 1.0 / inv.m22;
            dstSlice[i * 4 + 0] = (Half)(float)(factor * inv.m00);
            dstSlice[i * 4 + 1] = (Half)(float)(factor * inv.m02);
            dstSlice[i * 4 + 2] = (Half)(float)(factor * inv.m11);
            dstSlice[i * 4 + 3] = (Half)(float)(factor * inv.m20);
        }
    }

    public static Task GenerateAsync(int size, string output, CancellationToken cancellationToken)
    {
        if (size < 16 || (size & (size - 1)) != 0)
        {
            throw new ArgumentException("LTC LUT size must be a power of two and at least 16.", nameof(size));
        }

        const int sliceCount = 2;
        var texelsPerSlice = size * size;
        using var data = new UnsafeArray<Half>(texelsPerSlice * 4 * sliceCount, AllocationHandle.TLSF);
        var pData = (Half*)data.GetUnsafePtr();

        // Slice 0: GGX specular, Slice 1: Disney diffuse
        FitSlice(default(GgxBrdf), size, pData);
        FitSlice(default(DisneyDiffuseBrdf), size, pData + texelsPerSlice * 4);

        DDSUtility.WriteDdsR16G16B16A16F(output, size, size, sliceCount, data);
        return Task.CompletedTask;
    }
}
