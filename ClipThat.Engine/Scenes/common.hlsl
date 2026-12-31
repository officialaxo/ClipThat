// Shared by every scene. Positions are in window heights: x from 0 to aspect, y from 0 at the top to 1.
#define TRAIL 64
#define PANELS 32
cbuffer Frame : register(b0)
{
    float4 view;            // width, height, seconds, pixels per unit of the layout
    float4 mouse;           // x, y, 0, number of panels
    float4 trail[TRAIL];     // where the mouse went: each a short line, from x, y to x, y
    float4 trailMore[TRAIL]; // age of its end in seconds, strength, how much older its start is
    float4 panels[PANELS];   // left, top, right, bottom in pixels
    float4 panelMore[PANELS]; // corner radius, top and bottom of the visible part
};
#define T view.z
#define ASPECT (view.x / view.y)
#define PIXEL (1.0 / view.y)

float4 vs(uint id : SV_VertexID) : SV_Position { return float4(id == 1 ? 3 : -1, id == 2 ? -3 : 1, 0, 1); }

float hash(float n) { return frac(sin(n * 127.1) * 43758.5453); }
float hash2(float2 p) { p = frac(p * float2(123.34, 456.21)); p += dot(p, p + 45.32); return frac(p.x * p.y); }
float2 hash22(float2 p) { float n = hash2(p); return float2(n, hash2(p + n + 7.7)); }

float noise(float2 p)
{
    float2 i = floor(p), f = frac(p);
    f = f * f * (3 - 2 * f);
    return lerp(lerp(hash2(i), hash2(i + float2(1, 0)), f.x), lerp(hash2(i + float2(0, 1)), hash2(i + 1), f.x), f.y);
}

float fbm(float2 p)
{
    float sum = 0, size = 0.5;
    for (int i = 0; i < 4; i++) { sum += noise(p) * size; p = mul(p, float2x2(1.6, 1.2, -1.2, 1.6)); size *= 0.5; }
    return sum;
}

float2 turn(float2 p, float a) { float s = sin(a), c = cos(a); return float2(p.x * c - p.y * s, p.x * s + p.y * c); }

// From the nearest point of one line of the trail to p, and the age there.
float3 fromTrail(int i, float2 p)
{
    float2 a = trail[i].xy, along = trail[i].zw - a;
    float h = saturate(dot(p - a, along) / max(dot(along, along), 1e-8));
    return float3(p - a - along * h, trailMore[i].x + trailMore[i].z * (1 - h));
}

// Where the mouse is or was lately: which way that pushes, and how strongly from 0 to 1. Fades over the given seconds.
float3 touched(float2 p, float tight, float seconds)
{
    float2 off = p - mouse.xy;
    float most = exp(-dot(off, off) * tight), total = most;
    float2 way = off / (length(off) + 0.012) * most;
    for (int i = 0; i < TRAIL; i++)
    {
        if (trailMore[i].y <= 0 || trailMore[i].x > seconds) continue;
        float3 t = fromTrail(i, p);
        float w = exp(-dot(t.xy, t.xy) * tight) * smoothstep(seconds, 0, t.z);
        way += t.xy / (length(t.xy) + 0.012) * w;
        total += w;
        most = max(most, w);
    }
    return float3(way / (total + 1e-4) * most, most);
}

// How far rings from the mouse push the picture at p.
float2 rings(float2 p, float speed, float detail)
{
    float2 push = 0;
    for (int i = 0; i < TRAIL; i++)
    {
        if (trailMore[i].y <= 0) continue;
        float3 t = fromTrail(i, p);
        float far = length(t.xy) + 1e-4, lead = far - t.z * speed;
        push += t.xy / far * sin(lead * detail) * exp(-lead * lead * detail * 4) * exp(-t.z * 1.4) * trailMore[i].y;
    }
    return push;
}

float3 stars(float2 p, float size, float amount)
{
    float2 cell = floor(p * size), at = frac(p * size) - 0.5;
    float2 h = hash22(cell);
    if (h.x > amount) return 0;
    float2 place = (hash22(cell + 31.7) - 0.5) * 0.7;
    float d = length(at - place) / size;
    float r = PIXEL * (0.7 + h.y * 0.9);
    float glow = saturate(1.4 - d / r) + 0.12 * exp(-d / (r * 2.5));
    float blink = 0.65 + 0.35 * sin(T * (0.6 + h.y * 2.4) + h.x * 90);
    return glow * blink * (0.35 + 0.65 * h.y) * lerp(float3(1, 0.82, 0.68), float3(0.72, 0.84, 1), frac(h.y * 7.3));
}

float3 scene(float2 p);

float4 ps(float4 at : SV_Position) : SV_Target
{
    float3 c = saturate(scene(at.xy / view.y));
    return float4(c + (hash2(at.xy + frac(T)) - 0.5) / 160, 1); // a little grain hides steps in soft gradients
}
