// A city at night, out of focus. More blur gives larger, softer lights.
float3 city(float2 p, float blur)
{
    float3 c = lerp(float3(0.035, 0.055, 0.11), float3(0.10, 0.085, 0.13), smoothstep(0, 0.75, p.y));
    c = lerp(c, float3(0.025, 0.03, 0.05), smoothstep(0.72, 1.05, p.y));
    float3 tints[5] = { float3(1.0, 0.62, 0.26), float3(1.0, 0.33, 0.22), float3(0.35, 0.65, 1.0), float3(1.0, 0.80, 0.52), float3(0.30, 0.95, 0.70) };
    for (int i = 0; i < 46; i++)
    {
        float h = hash(i + 1.3), h2 = hash(i * 2.7 + 9), h3 = hash(i * 5.1 + 2);
        float x = (h + (i % 4 == 0 ? T * (0.006 + 0.01 * h2) * (h3 > 0.5 ? 1 : -1) : 0));
        float2 at = float2(frac(x) * (ASPECT + 0.2) - 0.1, 0.50 + 0.62 * (h2 - 0.45) * (0.4 + h3));
        float r = 0.012 + 0.020 * h3 + blur;
        float d = length(p - at) / r;
        float disc = smoothstep(1, 1 - saturate(0.25 + blur * 3), d) * (0.75 + 0.25 * d);
        float power = (0.55 + 0.3 * sin(T * 0.4 * h + i)) * pow(0.022 / (0.010 + r), 1.1) * 1.3;
        c += tints[i % 5] * disc * power * 1.25;
    }
    return c;
}

// Drops running down in columns. Returns the slope of the water, and how clear the glass is.
float3 running(float2 p, float size, float seed)
{
    float2 cell = float2(size, size * 7);
    float column = floor(p.x / cell.x), h = hash(column + seed);
    float y = p.y - T * (0.03 + 0.035 * h) - h * 9;
    float row = floor(y / cell.y);
    float2 id = hash22(float2(column + seed, row));
    if (id.x < 0.35) return 0;
    float2 at = float2(frac(p.x / cell.x) - 0.5, frac(y / cell.y)); // y from 0 at the top
    float beat = T * (0.35 + 0.4 * id.y) + id.x * 20;
    float drop = 0.62 + 0.22 * (sin(beat) + 0.5 * sin(beat * 2.1 + 1)); // stops and starts, like real drops
    float side = (id.y - 0.5) * 0.45 + 0.09 * sin(p.y * 32 + id.x * 9) * saturate(drop - at.y + 0.2);
    float2 d = float2((at.x - side) * cell.x, (at.y - drop) * cell.y);
    float r = size * (0.13 + 0.09 * id.x);
    float2 shape = d / r; shape.y *= shape.y < 0 ? 0.62 : 1;
    float m = length(shape);
    float3 result = 0;
    if (m < 1) result = float3(shape * smoothstep(1, 0.75, m) , smoothstep(1, 0.85, m));
    // The track left above it, with beads that stayed behind.
    float above = smoothstep(0, 0.03, drop - at.y) * smoothstep(0, 0.35, at.y);
    float track = above * smoothstep(r * 0.75, r * 0.4, abs(d.x));
    float bead = p.y / (size * 0.42), k = floor(bead);
    float2 bd = float2(d.x + (hash(k + column) - 0.5) * r * 0.5, (frac(bead) - 0.5) * size * 0.42) / (r * (0.18 + 0.28 * hash(k * 1.7 + column)) * saturate(at.y / drop + 0.15));
    float bm = length(bd);
    if (above > 0.3 && bm < 1) result = float3(bd * 0.8, 1);
    result.z = max(result.z, track * 0.8);
    return result;
}

float3 still(float2 p, float size, float seed)
{
    float2 id = floor(p / size), h = hash22(id + seed), at = frac(p / size) - 0.5;
    float life = frac(T * 0.05 * (0.5 + h.x) + h.y);
    float r = 0.30 * h.x * smoothstep(0, 0.08, life) * smoothstep(1, 0.55, life);
    float2 d = (at - (hash22(id + seed + 13) - 0.5) * 0.4) / max(r, 1e-3);
    float m = length(d);
    return m < 1 ? float3(d * smoothstep(1, 0.6, m), smoothstep(1, 0.8, m)) : 0;
}

float3 scene(float2 p)
{
    float3 a = running(p, 0.085, 3), b = running(p + 0.021, 0.055, 17), s = still(p, 0.030, 5), s2 = still(p + 0.5, 0.017, 29);
    float2 slope = a.xy + b.xy * (1 - a.z) + (s.xy + s2.xy * 0.8) * (1 - max(a.z, b.z));
    float clear = saturate(max(max(a.z, b.z), max(s.z, s2.z)));

    // The mouse wipes the mist off the glass. It slowly comes back.
    float wiped = 0;
    float rough = (noise(p * 60) - 0.5) * 0.012;
    for (int i = 0; i < TRAIL; i++)
    {
        if (trailMore[i].y <= 0) continue;
        float3 t = fromTrail(i, p);
        wiped = max(wiped, smoothstep(0.050, 0.034, length(t.xy) + rough) * smoothstep(5.5, 2.5, t.z));
    }
    clear = max(clear, wiped * 0.85);

    float3 c = city(p - slope * 0.13, lerp(0.034, 0.006, clear));
    float mist = 1 - clear;
    c = lerp(c, float3(0.20, 0.235, 0.30), mist * (0.10 + 0.07 * fbm(p * 5)));
    c += saturate(dot(slope, float2(-0.45, -0.75)) - 0.25) * 0.55 * float3(0.75, 0.85, 1);
    c *= 1 - saturate(dot(slope, float2(0.3, 0.8))) * 0.35;
    return c * 1.05;
}
