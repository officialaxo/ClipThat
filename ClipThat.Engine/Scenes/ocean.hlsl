float caustic(float2 p)
{
    float2 i = floor(p), f = frac(p);
    float first = 9, second = 9;
    for (int y = -1; y <= 1; y++) for (int x = -1; x <= 1; x++)
    {
        float2 o = float2(x, y), h = hash22(i + o);
        float d = length(o + 0.5 + 0.42 * sin(T * 0.9 + h * 6.283) - f);
        if (d < first) { second = first; first = d; } else second = min(second, d);
    }
    return pow(saturate(1 - (second - first) * 1.6), 5);
}

// One row of plants. Returns color and coverage.
float4 kelp(float2 p, float bend, float seed, int count, float tall, float3 dark, float3 bright)
{
    float4 result = 0;
    float step = ASPECT / count;
    int middle = (int)floor(p.x / step);
    for (int n = middle - 2; n <= middle + 2; n++)
    {
        float h = hash(n + seed), h2 = hash(n * 3.7 + seed + 5);
        if (h2 < 0.22) continue;
        float height = tall * (0.45 + 0.65 * h), up = (1.02 - p.y) / height;
        if (up < 0 || up > 1.04) continue;
        float root = (n + 0.2 + 0.6 * h2) * step;
        float middleX = root + (sin(T * 0.55 + h * 40 + up * 3.2) * 0.030 + sin(T * 0.9 + h2 * 30 + up * 6) * 0.010 + bend) * pow(up, 1.3);
        float d = p.x - middleX;
        float stem = smoothstep(0.0034 * (1.15 - up), 0.0034 * (1.15 - up) - PIXEL * 1.5, abs(d));
        float leaves = height * 26, u = up * leaves + (d > 0 ? 0.5 : 0), inside = frac(u - abs(d) * 16);
        float reach = 0.036 * (0.55 + 0.45 * hash(floor(u) + h * 50)) * (1 - up * 0.65);
        float lateral = abs(d) / reach;
        float leaf = lateral < 1 ? smoothstep(0, 0.16, sin(3.1416 * pow(saturate(lateral), 0.7)) * 0.42 - abs(inside - 0.42)) : 0;
        float cover = max(stem, leaf) * smoothstep(1.04, 0.97, up);
        float3 c = lerp(dark, bright, saturate(up * 0.9 + (0.5 - abs(inside - 0.42)) * 0.35 - lateral * 0.15));
        result = lerp(result, float4(c, 1), cover);
    }
    return result;
}

float3 bubble(float3 c, float2 p, float2 at, float r)
{
    float d = length(p - at) / r;
    if (d > 1.15) return c;
    float rim = smoothstep(0.55, 0.95, d) * smoothstep(1.08, 0.96, d);
    float shine = smoothstep(0.34, 0.1, length((p - at) / r - float2(-0.38, -0.42)));
    return c + rim * float3(0.30, 0.52, 0.58) + shine * 0.6 + (d < 1 ? 0.025 : 0);
}

float3 scene(float2 p)
{
    float2 push = rings(p, 0.30, 46);
    float2 q = p + push * 0.034 + float2(sin(p.y * 11 + T * 0.8), cos(p.x * 9 + T * 0.7)) * 0.0022;

    float3 c = lerp(float3(0.05, 0.47, 0.60), float3(0.02, 0.20, 0.36), smoothstep(-0.1, 0.55, q.y));
    c = lerp(c, float3(0.008, 0.065, 0.15), smoothstep(0.4, 1.05, q.y));

    // Light falling in from above.
    float slant = q.x - 0.55 * ASPECT + q.y * 0.38;
    float beams = noise(float2(slant * 7 + 20, T * 0.16)) * noise(float2(slant * 15 + 60, T * 0.23 + 9));
    c += beams * pow(saturate(1.05 - q.y), 1.8) * float3(0.30, 0.55, 0.52) * 0.95;
    c += caustic(float2(q.x * 7, q.y * 15 + 3)) * exp(-q.y * 7) * float3(0.20, 0.34, 0.33);

    // A few small fish far away.
    for (int f = 0; f < 7; f++)
    {
        float h = hash(f + 3.3), way = f % 2 ? 1 : -1;
        float x = frac(h + T * (0.010 + 0.008 * h) * way) * (ASPECT + 0.3) - 0.15;
        float2 d = (q - float2(x, 0.22 + 0.4 * hash(f + 8.1) + 0.015 * sin(T * 0.6 + f))) * float2(way, 1) / (0.010 + 0.008 * h);
        float swim = 0.18 * sin(T * 7 + d.x * 1.8 + f) * saturate(0.6 - d.x);
        float shape = max(smoothstep(1.0, 0.8, length((d - float2(0, swim)) * float2(0.55, 1.5))), smoothstep(0.12, 0, abs(d.y - swim) - (-1.4 - d.x) * 0.9) * step(-2.4, d.x) * step(d.x, -1.4));
        c = lerp(c, float3(0.02, 0.17, 0.27), shape * 0.75);
    }

    float bend = touched(p, 40, 2.8).x * 0.055; // the plants lean away from the mouse, and swing back slowly
    float4 back = kelp(q, bend, 11, 22, 0.55, float3(0.010, 0.10, 0.17), float3(0.03, 0.24, 0.30));
    c = lerp(c, back.rgb, back.a * 0.75);

    float floorLine = 0.945 + 0.03 * noise(float2(q.x * 3, 4)) - 0.012 * sin(q.x * 2.2);
    float sand = smoothstep(floorLine, floorLine + 0.012, q.y);
    c = lerp(c, float3(0.06, 0.15, 0.19) + caustic(float2(q.x * 9, q.y * 26)) * float3(0.10, 0.18, 0.17) - (q.y - 0.95) * 0.8, sand);

    float4 front = kelp(q, bend, 47, 13, 0.80, float3(0.008, 0.085, 0.085), float3(0.09, 0.38, 0.24));
    c = lerp(c, front.rgb, front.a);

    for (int i = 0; i < 26; i++)
    {
        float h = hash(i + 0.7), h2 = hash(i * 1.9 + 4), life = frac(h + T * (0.030 + 0.05 * h2));
        float r = 0.003 + 0.011 * h2 * h2;
        c = bubble(c, q, float2(h * 1.37 % 1 * ASPECT + sin(T * 1.3 + i * 2 + life * 9) * 0.010, 1.06 - life * 1.15), r * (0.7 + 0.5 * life));
    }
    // The mouse stirs up bubbles of its own.
    for (int m = 0; m < TRAIL; m++)
    {
        float3 r = float3(trail[m].zw, trailMore[m].x);
        if (trailMore[m].y < 0.3 || r.z > 3) continue;
        float h = hash(r.x * 91 + r.y * 47);
        float2 at = r.xy + float2(sin(r.z * 4 + h * 9) * 0.008 + (h - 0.5) * 0.03, -r.z * (0.07 + 0.06 * h));
        c = lerp(c, bubble(c, p, at, 0.003 + 0.006 * h), smoothstep(3, 2, r.z));
    }
    return c * 0.92 + dot(push, float2(-0.5, -0.8)) * float3(0.10, 0.17, 0.17);
}
