float3 scene(float2 p)
{
    const float horizon = 0.62;
    float2 lean = mouse.xy / float2(ASPECT, 1) - 0.5;
    float middle = ASPECT * 0.5 - lean.x * 0.06;
    float3 c;
    if (p.y < horizon)
    {
        c = lerp(float3(0.045, 0.015, 0.14), float3(0.36, 0.05, 0.38), smoothstep(0, horizon, p.y));
        c = lerp(c, float3(0.85, 0.22, 0.42), pow(saturate(p.y / horizon), 7) * 0.65);
        c += (stars(p, 30, 0.45) + stars(p + 4, 13, 0.35)) * smoothstep(0.5, 0.1, p.y);

        float2 s = p - float2(middle, 0.40);
        float r = 0.225, d = length(s);
        float cut = s.y / r; // stripes that get thicker toward the bottom
        float stripe = frac(cut * 5.5 - T * 0.10), gap = smoothstep(-0.12, 0.95, cut) * 0.62;
        float solid = cut < -0.12 ? 1 : smoothstep(gap - 0.04, gap + 0.04, stripe) ;
        float3 sun = lerp(float3(1.0, 0.86, 0.36), float3(1.0, 0.18, 0.55), smoothstep(-0.9, 0.85, cut));
        c = lerp(c, sun, smoothstep(r + PIXEL, r - PIXEL, d) * solid);
        c += exp(-max(d - r, 0) * 8.5) * float3(0.50, 0.10, 0.30) * 0.6;

        for (int i = 0; i < 2; i++)
        {
            float x = (p.x - middle) * (1.6 + i) + i * 5 + lean.x * 0.05 * (i + 1), away = smoothstep(0.10, 0.62, abs(p.x - middle));
            float k = floor(x * 4), f = frac(x * 4); // straight edges between random peaks
            float top = horizon - (0.020 + lerp(hash(k + i * 31), hash(k + 1 + i * 31), f) * (0.21 - 0.06 * i)) * away;
            float edge = abs(p.y - top);
            c = lerp(c, lerp(float3(0.09, 0.02, 0.20), float3(0.17, 0.03, 0.30), (p.y - top) * 5), smoothstep(top - PIXEL, top + PIXEL, p.y));
            c += (smoothstep(PIXEL * 1.8, 0, edge) * 0.75 + exp(-edge * 120) * 0.20) * lerp(float3(0.20, 0.85, 1.0), float3(1.0, 0.30, 0.85), i) * away;
        }
    }
    else
    {
        float down = p.y - horizon, z = 0.20 / (down + 0.004);
        float wave = 0, glow = 0;
        for (int i = 0; i < TRAIL; i++) // rings run across the floor
        {
            float4 r = trail[i];
            if (trailMore[i].y <= 0 || min(r.y, r.w) < horizon) continue;
            float az = 0.20 / (r.y - horizon + 0.004), bz = 0.20 / (r.w - horizon + 0.004);
            float2 a = float2((r.x - middle) * az, az), along = float2((r.z - middle) * bz, bz) - a, at = float2((p.x - middle) * z, z) - a;
            float h = saturate(dot(at, along) / max(dot(along, along), 1e-6)), age = trailMore[i].x + trailMore[i].z * (1 - h);
            float lead = length(at - along * h) - age * 1.1;
            float w = exp(-lead * lead * 26) * exp(-age * 1.5) * trailMore[i].y;
            wave += w * sin(lead * 9); glow += w;
        }
        float2 g = float2((p.x - middle) * z * 4.2, z * 2.6 + T * 0.75) + wave * 0.25;
        float2 width = float2(z * 4.2, 2.6 * z * z / 0.20) * PIXEL * 1.1;
        float2 near = abs(frac(g + 0.5) - 0.5);
        float2 line2 = smoothstep(width * 1.6, width * 0.3, near) * saturate(0.55 / max(width, 0.05));
        float2 halo = exp(-near * 9) * 0.26;
        float mesh = max(saturate(line2.x), saturate(line2.y)), far = exp(-z * 0.11);
        c = lerp(float3(0.30, 0.05, 0.34), float3(0.035, 0.010, 0.095), smoothstep(0, 0.22, down));
        c += (mesh * 0.95 + (halo.x + halo.y) * 0.8) * lerp(float3(1.0, 0.25, 0.75), float3(0.36, 0.40, 1.0), smoothstep(0, 0.38, down)) * far * (1 + glow * 2.2);
        c += exp(-down * 60) * float3(1.0, 0.45, 0.70) * 0.55;
        c += exp(-abs(p.x - middle) * 5) * exp(-down * 7) * float3(0.65, 0.18, 0.35) * 0.35;
    }
    return c * 0.92;
}
