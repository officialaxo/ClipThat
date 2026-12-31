// What is behind the glass. Its edges are sharp, so the glass visibly bends them. More blur hides them.
float3 back(float2 p, float blur)
{
    float t = T * 0.10;
    float2 q = turn(p - float2(ASPECT, 1) * 0.5, -0.45) + 0.5;
    float field = q.y * 2.6 + 0.55 * sin(q.x * 2.3 + t * 2.0) + 0.22 * sin(q.x * 5.1 - t * 2.9) + 0.35 * noise(q * 1.7 + t);
    float3 tints[5] = { float3(0.10, 0.13, 0.42), float3(0.28, 0.24, 0.86), float3(0.72, 0.28, 0.80), float3(0.97, 0.46, 0.46), float3(0.16, 0.56, 0.86) };
    float k = floor(field), f = frac(field), soft = 0.012 + blur;
    float3 here = tints[(int)(k + 50) % 5], next = tints[(int)(k + 51) % 5];
    float3 c = lerp(here * (0.62 + 0.50 * f), next * 0.62, smoothstep(1 - soft * 2, 1, f)); // folded bands, each shaded toward its edge
    for (int i = 0; i < 3; i++)
    {
        float2 at = float2(ASPECT * (0.5 + 0.40 * sin(t * (1.3 + i * 0.4) + i * 2.4)), 0.5 + 0.36 * cos(t * (1.1 + i * 0.3) + i * 1.7));
        at += (mouse.xy - at) * 0.06 * (i + 1);
        float r = 0.085 + 0.035 * i;
        float2 d = (p - at) / r;
        float m = length(d);
        float3 ball = lerp(tints[(i + 3) % 5] * 1.15, tints[(i + 1) % 5] * 0.55, saturate(0.5 + 0.55 * dot(d, float2(0.5, 0.75))));
        ball += pow(saturate(1 - length(d - float2(-0.35, -0.40))), 3) * 0.55;
        c *= 1 - 0.30 * smoothstep(1.7, 0.9, length(d - float2(0.10, 0.22)));
        c = lerp(c, ball, smoothstep(1 + PIXEL / r + blur * 1.2, 1 - blur * 1.2, m));
    }
    return c;
}

float box(float2 p, float2 size, float r) { float2 q = abs(p) - size + r; return length(max(q, 0)) + min(max(q.x, q.y), 0) - r; }

float3 scene(float2 p)
{
    float2 at = p * view.y;
    float unit = view.w, shade = 1, inside = 0;
    int found = -1;
    for (int i = 0; i < (int)mouse.w; i++)
    {
        float4 a = panels[i];
        float2 middle = (a.xy + a.zw) * 0.5, half_ = (a.zw - a.xy) * 0.5;
        if (at.y < panelMore[i].y || at.y > panelMore[i].z) continue;
        float d = box(at - middle, half_, min(panelMore[i].x, min(half_.x, half_.y)));
        if (d < 0) { found = i; inside = -d; }
        else shade *= 1 - 0.28 * exp(-max(box(at - middle - float2(0, 5 * unit), half_, panelMore[i].x), 0) / (9 * unit));
    }
    if (found < 0) return back(p + rings(p, 0.3, 30) * 0.02, 0) * shade * 0.80;

    float4 a = panels[found];
    float2 middle = (a.xy + a.zw) * 0.5, half_ = (a.zw - a.xy) * 0.5, off = at - middle;
    float r = min(panelMore[found].x, min(half_.x, half_.y));
    float e = 0.75;
    float2 normal = float2(box(off + float2(e, 0), half_, r) - box(off - float2(e, 0), half_, r), box(off + float2(0, e), half_, r) - box(off - float2(0, e), half_, r));
    normal /= max(length(normal), 1e-3);

    // The rounded rim acts as a lens: it bends strongly at the edge and is flat in the middle.
    float rim = min(15 * unit, min(half_.x, half_.y)), x = saturate(1 - inside / rim), bend = x * x * x;
    float2 push = -normal * bend * 34 * unit / view.y;
    float blur = 0.17 * (1 - x) + 0.012;
    float3 c = float3(back(p + push * 0.90, blur).r, back(p + push, blur).g, back(p + push * 1.12, blur).b);
    c = lerp(c, float3(0.055, 0.065, 0.13), 0.50 - 0.28 * x); // dark enough to read on

    float2 light = normalize(mouse.xy * view.y - middle - float2(0, half_.y * 1.5) + 0.01);
    float facing = dot(normal, light), thin = saturate(1 - inside / (1.6 * unit));
    c += thin * (0.16 + 0.60 * pow(abs(facing), 3)) + x * x * 0.10 * saturate(facing);
    float2 m = p - mouse.xy;
    return c + exp(-dot(m, m) * 16) * 0.045;
}
