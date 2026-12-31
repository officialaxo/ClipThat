float ridge(float x, float seed) { return fbm(float2(x * 2.2 + seed, seed)) + 0.35 * abs(noise(float2(x * 7 + seed, 2)) - 0.5); }

float3 heaven(float2 p)
{
    float3 c = lerp(float3(0.010, 0.022, 0.065), float3(0.03, 0.13, 0.19), smoothstep(0, 0.75, p.y));
    c += stars(p, 30, 0.45) * smoothstep(0.7, 0.2, p.y) + stars(p + 4, 13, 0.3) * smoothstep(0.65, 0.2, p.y);
    float3 low = float3(0.16, 1.0, 0.56), high = float3(0.52, 0.20, 0.90);
    // The curtain lifts where the mouse is and was.
    float2 m = p - mouse.xy;
    float lift = mouse.y < 0.75 ? exp(-m.x * m.x * 26) : 0;
    for (int n = 0; n < TRAIL; n++)
    {
        if (trailMore[n].y <= 0 || trailMore[n].x > 3 || trail[n].w > 0.75) continue;
        float d = max(max(min(trail[n].x, trail[n].z) - p.x, p.x - max(trail[n].x, trail[n].z)), 0);
        lift = max(lift, exp(-d * d * 26) * smoothstep(3, 0, trailMore[n].x));
    }
    for (int i = 0; i < 4; i++)
    {
        float x = p.x + (fbm(float2(p.x * 1.1 + i * 7, T * 0.05 + i)) - 0.5) * 0.6;
        float base = 0.34 + 0.075 * i + 0.17 * (noise(float2(x * 1.5 + i * 9, T * 0.06 + i * 3)) - 0.5) + 0.05 * sin(x * 3 + T * 0.12 + i * 2);
        base -= lift * 0.07;
        float up = base - p.y;
        float streak = 0.35 + 0.65 * noise(float2(x * 26 + i * 40, T * 0.28)) * (0.6 + 0.8 * noise(float2(x * 70, T * 0.5 + i)));
        float curtain = smoothstep(-0.022, 0.012, up) * exp(-max(up, 0) * (7.5 - i)) * streak;
        float swell = 0.35 + 0.9 * noise(float2(x * 1.7 - T * 0.09, i * 5));
        c += curtain * swell * lerp(low, high, smoothstep(0.02, 0.26, up)) * 0.60;
    }
    return c;
}

float3 land(float2 p)
{
    float3 c = heaven(p);
    float far = 0.735 - 0.27 * ridge(p.x, 3.7), near = 0.765 - 0.17 * ridge(p.x * 1.4, 9.1);
    float snow = smoothstep(0.10, 0.02, p.y - far + 0.05 * noise(p * 26));
    c = lerp(c, lerp(float3(0.03, 0.075, 0.12), float3(0.17, 0.33, 0.38), snow * (0.45 + 0.55 * noise(float2(p.x * 24, p.y * 9)))), smoothstep(far - PIXEL, far + PIXEL, p.y));
    float trees = near - 0.026 * pow(abs(frac(p.x * 46 + noise(p.x * 9)) - 0.5) * 2, 1.2) * (0.4 + hash(floor(p.x * 46 + noise(p.x * 9))));
    return lerp(c, float3(0.008, 0.026, 0.040), smoothstep(trees - PIXEL, trees + PIXEL, p.y));
}

float3 scene(float2 p)
{
    const float shore = 0.765;
    float deep = p.y - shore;
    float2 look = p;
    if (deep >= 0)
    {
        float2 push = rings(p, 0.28, 40);
        float2 q = float2(p.x + (noise(float2(p.x * 9, p.y * 120 - T * 0.7)) - 0.5) * (0.010 + deep * 0.09), shore - deep * 1.9) + push * 0.03;
        look = float2(q.x, min(q.y, shore));
    }
    float3 c = land(look);
    if (deep >= 0)
    {
        c = c * (0.62 - deep * 0.9) + float3(0.004, 0.016, 0.028);
        c += exp(-deep * 160) * float3(0.05, 0.14, 0.15);
    }
    for (int i = 0; i < 3; i++) // snow, nearer and larger each time
    {
        float size = 15 - i * 4.5;
        float2 q = p * size + float2(sin(T * 0.4 + i + p.y * 3) * 0.35 - (mouse.x - ASPECT / 2) * (i + 1) * 0.12, -T * (0.35 + 0.16 * i));
        float2 h = hash22(floor(q) + i * 17);
        float d = length(frac(q) - 0.5 - (h - 0.5) * 0.6) / size;
        c += smoothstep(0.0030 + 0.0012 * i, 0.0006, d) * step(h.x, 0.55) * 0.42;
    }
    return c;
}
