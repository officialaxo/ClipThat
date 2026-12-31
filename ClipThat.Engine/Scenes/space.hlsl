float3 scene(float2 p)
{
    float2 lean = (mouse.xy - float2(ASPECT, 1) * 0.5) * 0.05;
    float2 drift = float2(T * 0.0035, T * 0.0012);
    float2 n = p * 1.5 + drift * 1.5 + lean * 0.5;
    float warp = fbm(n + 3.1), cloud = fbm(n * 1.25 + warp * 1.7), dust = fbm(n * 2.7 - warp + 8);
    float3 c = float3(0.012, 0.014, 0.04);
    c += smoothstep(0.38, 0.85, cloud) * lerp(float3(0.17, 0.10, 0.46), float3(0.55, 0.13, 0.42), smoothstep(0.3, 0.62, warp)) * 0.95;
    c += smoothstep(0.50, 0.90, dust) * smoothstep(0.35, 0.7, cloud) * float3(0.10, 0.42, 0.62) * 0.9;
    c *= 0.55 + 0.6 * smoothstep(0.75, 0.3, dust);

    float wake = length(rings(p, 0.4, 14)); // stars light up as rings pass
    float3 s = stars(p + drift + lean * 0.4, 34, 0.55) * 0.75 + stars(p + drift * 2 + lean + 5, 17, 0.5) + stars(p + drift * 4 + lean * 2 + 9, 7, 0.45) * 1.3;
    c += s * (1 + wake * 6) + wake * 0.05 * float3(0.4, 0.5, 1);

    // A planet at the lower right, lit from the upper left.
    float2 at = float2(ASPECT - 0.17, 0.93) - lean * 1.6;
    float r = 0.36, d = length(p - at);
    float3 light = normalize(float3(-0.75, -0.55, 0.28));
    if (d < r + PIXEL)
    {
        float2 f = (p - at) / r;
        float3 normal = float3(f, sqrt(saturate(1 - dot(f, f))));
        float2 ground = turn(normal.xy / (0.55 + normal.z), 0.35);
        float bands = fbm(float2(ground.x * 1.4 + T * 0.012, ground.y * 7 + fbm(ground * 3 + T * 0.01) * 1.6));
        float3 body = lerp(float3(0.20, 0.17, 0.46), float3(0.80, 0.52, 0.62), smoothstep(0.25, 0.7, bands));
        float lit = saturate(dot(normal, light));
        body = body * (lit * 1.05 + 0.02) + pow(1 - normal.z, 3) * lit * float3(0.45, 0.55, 1);
        c = lerp(c, body, smoothstep(r + PIXEL, r - PIXEL, d));
    }
    else c += exp(-(d - r) * 26) * saturate(dot(normalize(p - at), normalize(light.xy)) + 0.15) * float3(0.24, 0.30, 0.75);

    // A shooting star now and then.
    float turnTime = T / 5.5, id = floor(turnTime), go = frac(turnTime) * 5.5;
    if (go < 1.1)
    {
        float2 from = float2((0.15 + 0.7 * hash(id)) * ASPECT, 0.05 + 0.3 * hash(id + 9)), way = normalize(float2(hash(id + 4) > 0.5 ? 1 : -1, 0.45));
        float2 q = p - from - way * go * 0.75;
        float along = dot(q, -way), across = abs(dot(q, float2(-way.y, way.x)));
        c += step(0, along) * exp(-along * 13) * smoothstep(PIXEL * 1.8, 0, across) * sin(go / 1.1 * 3.14) * 1.2;
    }
    return c;
}
