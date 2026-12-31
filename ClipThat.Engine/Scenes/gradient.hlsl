float3 scene(float2 p)
{
    float t = T * 0.16;
    p += rings(p, 0.35, 16) * 0.02;
    float near = touched(p, 5, 3).z;
#ifdef SUNSET
    // Slow layers of haze, warm at the bottom.
    float y = p.y + 0.10 * sin(p.x * 2.1 + t * 2) + 0.06 * sin(p.x * 4.3 - t * 2.7) + (fbm(p * 1.4 + float2(t, 0)) - 0.5) * 0.34 - near * 0.10;
    float3 c = lerp(float3(0.10, 0.05, 0.24), float3(0.46, 0.10, 0.36), smoothstep(-0.05, 0.42, y));
    c = lerp(c, float3(0.88, 0.27, 0.27), smoothstep(0.35, 0.75, y));
    c = lerp(c, float3(1.00, 0.63, 0.30), smoothstep(0.70, 1.12, y));
    return c * 0.86;
#endif
#ifdef LAGOON
    // Folded silk.
    float2 q = turn(p, 0.5 + 0.1 * sin(t));
    float fold = q.x * 2.2 + 0.7 * sin(q.y * 2.6 + t * 3) + 1.1 * fbm(q * 1.3 + t) + near * 0.5;
    float wave = 0.5 + 0.5 * sin(fold * 3.0 + t * 2), shine = pow(wave, 7);
    float3 c = lerp(float3(0.01, 0.12, 0.21), float3(0.02, 0.45, 0.50), wave);
    c = lerp(c, float3(0.09, 0.27, 0.62), 0.5 + 0.5 * sin(fold * 1.1 - t));
    return (c + shine * float3(0.25, 0.55, 0.45) * 0.55) * 0.88;
#endif
#ifdef BERRY
    // Soft lights drifting through each other.
    float3 c = float3(0.10, 0.05, 0.27);
    float2 q = p + (fbm(p * 1.6 + t * 0.8) - 0.5) * 0.35;
    float3 tints[5] = { float3(0.93, 0.20, 0.58), float3(0.36, 0.25, 0.98), float3(0.99, 0.46, 0.42), float3(0.20, 0.52, 0.98), float3(0.70, 0.22, 0.90) };
    for (int i = 0; i < 5; i++)
    {
        float2 at = float2((0.5 + 0.46 * sin(t * (0.9 + i * 0.23) + i * 2.1)) * ASPECT, 0.5 + 0.48 * cos(t * (0.7 + i * 0.19) + i * 1.3));
        float2 d = q - at;
        c = lerp(c, tints[i], exp(-dot(d, d) * (4.2 + i * 0.6)) * 0.85);
    }
    return lerp(c, float3(1, 0.75, 0.95), near * 0.16) * 0.84;
#endif
}
