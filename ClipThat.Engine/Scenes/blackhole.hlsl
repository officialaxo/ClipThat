float3 sky(float3 d)
{
    float2 p = float2(atan2(d.x, d.z) * 1.1, d.y * 1.4);
    float haze = fbm(p * 2.2 + 4);
    return stars(p, 30, 0.5) + stars(p + 3, 13, 0.4) * 1.2 + float3(0.10, 0.055, 0.05) * smoothstep(0.35, 0.9, haze) + float3(0.008, 0.007, 0.012);
}

float3 scene(float2 p)
{
    float2 lean = mouse.xy / float2(ASPECT, 1) - 0.5;
    float2 q = p - float2(0.60 * ASPECT, 0.47);
    q = turn(q, 0.22);
    float tilt = -0.17 - lean.y * 0.20, spin = lean.x * 0.5;
    float3 from = float3(0, 0, -13), ray = normalize(float3(q.x, -q.y, 1.15));
    from.yz = turn(from.yz, -tilt); ray.yz = turn(ray.yz, -tilt);
    from.xz = turn(from.xz, spin); ray.xz = turn(ray.xz, spin);

    float3 at = from, way = ray, c = 0;
    float3 around = cross(at, way);
    float pull = dot(around, around), left = 1, nearest = 99;
    bool fell = false;
    [loop] for (int i = 0; i < 90; i++)
    {
        float r = length(at);
        nearest = min(nearest, r);
        if (r < 1) { fell = true; break; }
        if (r > 15 && dot(at, way) > 0) break;
        float go = clamp((r - 0.9) * 0.16, 0.035, 1.1);
        float3 before = at;
        way += -1.5 * pull * at / (r * r * r * r * r) * go; // light bends the way it does around a real one
        at += way * go;
        if (before.y * at.y < 0)
        {
            float3 hit = lerp(before, at, before.y / (before.y - at.y));
            float far = length(hit.xz);
            if (far > 2.4 && far < 7.6)
            {
                float speed = 2.6 / pow(far, 1.5), angle = atan2(hit.z, hit.x);
                // Two copies fade into each other, so the swirl never winds up into fine lines.
                float phase = frac(T * 0.05), other = frac(T * 0.05 + 0.5), mixed = abs(phase * 2 - 1);
                float2 a = turn(hit.xz, -speed * phase * 20), b = turn(hit.xz, -speed * other * 20);
                float swirl = lerp(fbm(float2(far * 3.2, atan2(a.y, a.x) * 1.0 + far)) , fbm(float2(far * 3.2 + 7, atan2(b.y, b.x) * 1.0 + far)), mixed);
                float body = smoothstep(2.4, 3.0, far) * smoothstep(7.6, 4.2, far) * (0.25 + 1.15 * swirl);
                float beam = 1 + 0.62 * dot(normalize(float3(-hit.z, 0, hit.x)), normalize(way)) * -1; // the side coming toward us is brighter
                float heat = saturate((7.4 - far) / 5);
                float3 fire = lerp(float3(0.75, 0.16, 0.04), float3(1.0, 0.66, 0.34), heat) + pow(heat, 5) * float3(0.2, 0.35, 0.5);
                c += left * fire * body * beam * beam * 1.35;
                left *= 1 - saturate(body * 0.85);
            }
        }
    }
    if (!fell) c += left * sky(normalize(way));
    float3 wake = length(rings(p, 0.35, 16)) * float3(0.10, 0.05, 0.02);
    c += wake + exp(-abs(nearest - 1.5) * 9) * (fell ? 0 : 1) * float3(0.35, 0.22, 0.12) * left;
    return 1 - exp(-c * 1.25);
}
