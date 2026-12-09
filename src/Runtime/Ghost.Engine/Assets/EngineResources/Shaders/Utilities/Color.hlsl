#ifndef GHOST_COLOR_HLSL
#define GHOST_COLOR_HLSL

float LinearToSRGB(float color)
{
    return (color <= 0.0031308) ? (color * 12.9232102) : 1.055 * pow(color, 1.0 / 2.4) - 0.055;
}

float2 LinearToSRGB(float2 color)
{
    return float2(LinearToSRGB(color.x), LinearToSRGB(color.y));
}

float3 LinearToSRGB(float3 color)
{
    return float3(LinearToSRGB(color.r), LinearToSRGB(color.g), LinearToSRGB(color.b));
}

float4 LinearToSRGB(float4 color)
{
    return float4(LinearToSRGB(color.rgb), color.a);
}

float3 FastLinearToSRGB(float3 color)
{
    return saturate(1.055 * pow(color, 0.416666667) - 0.055);
}

float4 FastLinearToSRGB(float4 color)
{
    float3 srgb = saturate(1.055 * pow(color.rgb, 0.416666667) - 0.055);
    return float4(srgb, color.a);
}

// 6th-order polynomial approximation of the AgX 1D contrast sigmoid curve
float3 AgxDefaultContrastApprox(float3 x)
{
    float3 x2 = x * x;
    float3 x4 = x2 * x2;
    return 15.5 * (x4 * x2) - 40.14 * (x4 * x) + 31.96 * x4 - 6.868 * (x2 * x) + 0.4298 * x2 + 0.1191 * x - 0.00232;
}

// Applies AgX tonemapping to a linear sRGB HDR color.
// Returns display-referred sRGB color in [0, 1].
float3 AgxToneMapping(float3 color, bool punchy = false)
{
    // Row-major matrix definitions for HLSL mul(M, v)
    // Inset matrix: compresses primaries inwards into AgX working space
    static const float3x3 AGX_INSET_MATRIX = float3x3(
        0.842479065, 0.078433599, 0.079223727,
        0.042328242, 0.878468014, 0.079161666,
        0.042375655, 0.078433604, 0.879142973
    );
    
    // Outset matrix: maps from AgX space back to Rec.709 display space
    static const float3x3 AGX_OUTSET_MATRIX = float3x3(
         1.19687900, -0.09802088, -0.09902974,
        -0.05289685,  1.15190313, -0.09896161,
        -0.05297163, -0.09804045,  1.15107367
    );
    
    // Input matrix transform + clamp against non-positive values
    float3 val = max(mul(AGX_INSET_MATRIX, color), 1e-6);
    
    // Log2 encoding (-12.47393 EV to +6.49511 EV mapped to [0, 1])
    const float minEV = -12.47393;
    const float maxEV =  6.49511;
    val = saturate((log2(val) - minEV) / (maxEV - minEV));
    
    val = AgxDefaultContrastApprox(val);
    
    // ASC-CDL: uniform power 1.35 + 1.4 saturation
    if (punchy)
    {
        val = pow(saturate(val), 1.35);
        const float3 lumaWeights = float3(0.2126, 0.7152, 0.0722);
        float luma = dot(val, lumaWeights);
        val = luma + 1.4 * (val - luma);
    }
    
    // Inverse matrix transform (outset) back to display space
    val = mul(AGX_OUTSET_MATRIX, val);
    return saturate(val);
}

static const float AGX_LOG_MIN_EV = -12.47393f;
static const float AGX_LOG_MAX_EV =  6.49511f;

float3 LinearToAgxLog(float3 color)
{
    return saturate((log2(max(color, 1e-6f)) - AGX_LOG_MIN_EV) / (AGX_LOG_MAX_EV - AGX_LOG_MIN_EV));
}

float3 AgxLogToLinear(float3 logColor)
{
    return exp2(logColor * (AGX_LOG_MAX_EV - AGX_LOG_MIN_EV) + AGX_LOG_MIN_EV);
}

float ColorLuminance(float3 color)
{
    return dot(color, float3(0.2126f, 0.7152f, 0.0722f));
}

float3 RgbToHsv(float3 c)
{
    float4 K = float4(0.0f, -1.0f / 3.0f, 2.0f / 3.0f, -1.0f);
    float4 p = lerp(float4(c.bg, K.wz), float4(c.gb, K.xy), step(c.b, c.g));
    float4 q = lerp(float4(p.xyw, c.r), float4(c.r, p.yzx), step(p.x, c.r));
    float d = q.x - min(q.w, q.y);
    float e = 1e-10f;
    return float3(abs(q.z + (q.w - q.y) / (6.0f * d + e)), d / (q.x + e), q.x);
}

float3 HsvToRgb(float3 c)
{
    float4 K = float4(1.0f, 2.0f / 3.0f, 1.0f / 3.0f, 3.0f);
    float3 p = abs(frac(c.xxx + K.xyz) * 6.0f - K.www);
    return c.z * lerp(K.xxx, saturate(p - K.xxx), c.y);
}

// White balance LMS coefficients adapted from Unity ColorUtils
float3 ComputeWhiteBalanceCoeffs(float temperature, float tint)
{
    float t1 = temperature / 65.0f;
    float t2 = tint / 65.0f;

    float x = 0.31271f - t1 * (t1 < 0.0f ? 0.1f : 0.05f);
    float y = 2.87f * x - 3.0f * x * x - 0.27509507f + t2 * 0.05f;

    float X = x / max(y, 1e-5f);
    float Z = (1.0f - x - y) / max(y, 1e-5f);

    float3 w1 = float3(0.949237f, 1.03542f, 1.08728f); // D65 in LMS
    float3 w2 = float3(
         0.7328f * X + 0.4296f - 0.1624f * Z,
        -0.7036f * X + 1.6975f + 0.0061f * Z,
         0.0030f * X + 0.0136f + 0.9834f * Z
    );

    return w1 / max(w2, 1e-5f);
}

float3 ApplyWhiteBalance(float3 color, float3 lmsCoeffs)
{
    static const float3x3 LIN_2_LMS_MAT = float3x3(
        3.90405e-1f, 5.49941e-1f, 8.92632e-3f,
        7.08416e-2f, 9.63172e-1f, 1.35775e-3f,
        2.31082e-2f, 1.28021e-1f, 9.36245e-1f
    );
    static const float3x3 LMS_2_LIN_MAT = float3x3(
         2.85847e+0f, -1.62879e+0f, -2.48910e-2f,
        -2.10182e-1f,  1.15820e+0f,  3.24281e-4f,
        -4.18120e-2f, -1.18169e-1f,  1.06867e+0f
    );

    float3 lms = mul(LIN_2_LMS_MAT, color);
    lms *= lmsCoeffs;
    return max(mul(LMS_2_LIN_MAT, lms), 0.0f);
}

float3 SoftLight(float3 baseCol, float3 blendCol)
{
    float3 r1 = 2.0f * baseCol * blendCol + baseCol * baseCol * (1.0f - 2.0f * blendCol);
    float3 r2 = sqrt(max(baseCol, 0.0f)) * (2.0f * blendCol - 1.0f) + 2.0f * baseCol * (1.0f - blendCol);
    return lerp(r1, r2, step(0.5f, blendCol));
}

#endif // GHOST_COLOR_HLSL
