// Jarvis, made of nothing but this file: a sphere of light. Shells of arcs and points turn inside each other around a core, and his voice
// runs through them. Every part is worked out from the ray through a pixel; there is no model and no picture.
cbuffer Orb : register(b0)
{
    float2 Size; float Time; float Level;       // Level: how loud he speaks, 0…1
    float3 Color; float Opacity;
    float Low, High, Presence, Still;           // Of the voice: its dark and its bright part. Presence: 0 gone, 1 there
    float SpinA, SpinB, Open, Order;            // Open: the shells draw apart, he listens. Order: everything lines up, he waits for an answer
    float LookX, LookY, Wave, Dim;              // Wave: one ring of light from the middle outwards, 0…1
    float Work, SpinC, Hover, Flash;            // Hover: the mouse is where a click is taken. Flash: he was clicked, 1…0
    float LeanX, LeanY, EyeX, EyeY;             // Dragged that way, −1…1. Eye: which way his eye is turned, a direction of length 1 without its z
};

static const float Pi = 3.14159265, Far = 3.4;
float hash(float2 p) { p = frac(p * float2(123.34, 456.21)); p += dot(p, p + 45.32); return frac(p.x * p.y); }
float2x2 turn(float a) { float s, c; sincos(a, s, c); return float2x2(c, -s, s, c); }
float lit(float distance, float width, float soft) { return 1 - smoothstep(width, width + soft, abs(distance)); }

struct V { float4 at : SV_Position; };
V vs(uint i : SV_VertexID) { V o; o.at = float4(i == 1 ? 3 : -1, i == 2 ? 3 : -1, 0, 1); return o; }

// How far the surface swings with the voice in that direction.
float swing(float3 n)
{
    float slow = sin(n.x * 4 + Time * 3.1) * sin(n.y * 5 - Time * 2.3) * sin(n.z * 4 + Time * 1.9);
    float quick = sin(n.y * 17 + Time * 9) * sin(n.x * 13 - Time * 7);
    return Level * (0.030 + 0.13 * Low * slow + 0.035 * High * quick);
}

// Arcs of different length on circles of latitude, each circle turning at its own speed.
float arcs(float3 n, float rows, float seed, float spin, float width, float soft, float share)
{
    float latitude = asin(clamp(n.y, -1, 1)), longitude = atan2(n.z, n.x);
    float row = floor(latitude / Pi * rows), r = hash(float2(row, seed));
    float middle = (row + 0.5) / rows * Pi;
    float around = frac((longitude + spin * (r * 2 - 1) * 1.6 + r * 40) / (2 * Pi)), across = cos(middle);
    float pieces = 2 + floor(r * 5), piece = floor(around * pieces), part = frac(around * pieces);
    float is = step(hash(float2(piece + row * 7.3, seed + 1.7)), share);
    float length_ = 0.35 + 0.6 * hash(float2(piece, row + seed)), edge = soft * pieces / (2 * Pi) / max(across, 0.1);
    float along = smoothstep(0, edge + 0.001, part) * (1 - smoothstep(length_, length_ + edge + 0.001, part));
    float bright = 0.45 + 0.55 * hash(float2(row + 3.1, piece + seed));
    // Now and then a double line, or one with ticks.
    float line_ = lit(latitude - middle, width, soft);
    float second = step(0.6, r) * lit(latitude - middle - width * 5, width * 0.4, soft) * 0.6;
    float ticks = step(r, 0.25) * lit(latitude - middle + width * 6, width * 3, soft) * step(0.55, frac(around * 180 * across)) * 0.55;
    return (line_ + second + ticks) * is * along * bright * smoothstep(0.08, 0.35, across);
}

float points(float3 n, float rows, float spin, float size, float soft)
{
    float latitude = asin(clamp(n.y, -1, 1)), row = floor(latitude / Pi * rows), middle = (row + 0.5) / rows * Pi;
    float count = max(1, floor(rows * 2 * cos(middle)));
    float around = frac((atan2(n.z, n.x) + spin) / (2 * Pi)) * count, cell = floor(around);
    float2 off = float2((around - cell - 0.5) / count * 2 * Pi * cos(middle), latitude - middle);
    float r = hash(float2(cell, row));
    float twinkle = 0.35 + 0.65 * pow(0.5 + 0.5 * sin(Time * (0.6 + r * 1.8) * (1 - Still) + r * 50), 3);
    return (1 - smoothstep(size, size + soft, length(off))) * step(0.38, r) * twinkle;
}

// One side of a shell: arcs and points where the ray meets it.
float shell(float3 o, float3 d, float radius, float side, float2 tilt, float rows, float seed, float spin, float grain, float share, float pixel, out float3 n)
{
    float b = dot(o, d), r = radius;
    n = float3(0, 0, 1);
    float t = 0;
    [unroll] for (int i = 0; i < 2; i++)
    {
        float h = b * b - dot(o, o) + r * r;
        if (h <= 0) return 0;
        t = -b + side * sqrt(h);
        n = (o + d * t) / r;
        r = radius + swing(n);
    }
    float facing = abs(dot(n, d));
    float3 q = n;
    q.yz = mul(turn(tilt.x), q.yz);
    q.xy = mul(turn(tilt.y), q.xy);
    float soft = pixel / radius * (1 + 0.6 / max(facing, 0.2));
    float light = arcs(q, rows, seed, spin, 0.0045, soft, share) + grain * points(q, rows * 2.2, spin * 0.4, 0.008, soft);
    return light * (side < 0 ? 1 : 0.38) * smoothstep(0.03, 0.30, facing);
}

struct Iris { float light, hot, cover; float3 o, d; };

// Where the ray meets a disc that stands across his gaze, h from the middle of the eyeball: how far from its middle, and at which angle.
float2 disc(float3 o, float3 d, float h) { float3 p = o + d * ((h - o.z) / min(d.z, -0.05)); return float2(length(p.xy), atan2(p.y, p.x)); }
float glow(float x, float width) { return exp(-x * x / (width * width)); }
// A ring in parts with gaps, turning.
float parted(float2 p, float radius, float width, float parts, float gap, float spin, float soft)
{
    float a = frac((p.y + spin) / (2 * Pi) * parts), cut = lerp(smoothstep(0, 0.02, a) * smoothstep(1 - gap, 1 - gap - 0.02, a), 1, Order);
    return lit(p.x - radius, width, soft) * cut;
}

// His eye: an iris and a pupil on an eyeball that turns to what he looks at. It is built of discs at different depths, so that from the side
// they shift against each other: the outer rings stand out, the pupil is a shaft with light at its opening.
Iris iris(float3 o, float3 d, float pixel)
{
    // The eyeball's own directions; g is his gaze.
    float3 g = float3(EyeX, EyeY, sqrt(max(0.05, 1 - EyeX * EyeX - EyeY * EyeY)));
    float3 ex = float3(1 - g.x * g.x / (1 + g.z), -g.x * g.y / (1 + g.z), -g.x), ey = float3(ex.y, 1 - g.y * g.y / (1 + g.z), -g.y);
    Iris r;
    r.o = float3(dot(o, ex), dot(o, ey), dot(o, g));
    r.d = float3(dot(d, ex), dot(d, ey), dot(d, g));
    float soft = pixel * 1.3, wide = 0.115 + 0.025 * Open + 0.030 * Hover + 0.030 * Level + 0.02 * Flash, rim = 0.315 + 0.012 * Open;
    float2 top = disc(r.o, r.d, 0.565), plate = disc(r.o, r.d, 0.525), pupil = disc(r.o, r.d, 0.50), shaft = disc(r.o, r.d, 0.40), deep = disc(r.o, r.d, 0.28);
    r.cover = smoothstep(rim + 0.05, rim + 0.01, plate.x);

    // Fibres from the pupil outwards, each of its own length and strength; two layers of them lie over each other.
    float fibres = 0;
    [unroll] for (int k = 0; k < 2; k++)
    {
        float2 at = k == 0 ? plate : disc(r.o, r.d, 0.495);
        float count = k == 0 ? 84 : 56, place = (at.y + (k == 0 ? SpinB * 0.12 : -SpinB * 0.08)) / (2 * Pi) * count + 0.12 * sin(at.x * 46 + k * 2), row = floor(place), own = hash(float2(fmod(row + count, count), 5 + k));
        float along = saturate((at.x - wide) / (rim - wide));
        float streak = smoothstep(0.5, 0.12, abs(frac(place) - 0.5)) * (0.25 + 0.75 * own);
        fibres += streak * step(wide, at.x) * smoothstep(1.0, 0.86, along) * smoothstep(1.05, 0.25, along - 0.5 * own) * (k == 0 ? 0.62 : 0.40);
    }
    float inIris = smoothstep(wide - 0.004, wide + 0.01, pupil.x) * smoothstep(rim + 0.012, rim - 0.02, plate.x);
    r.light = fibres * inIris * (0.9 + 0.5 * Hover) + 0.16 * inIris;
    // Rings that glow: two around the iris that stand out, one within it, a scale outside.
    r.light += 1.15 * lit(top.x - rim - 0.012, 0.0075, soft) + 0.40 * glow(top.x - rim - 0.012, 0.030);
    r.light += 0.95 * parted(top, rim + 0.045, 0.0085, 3, 0.22, SpinC * 0.9, soft);
    r.light += 0.55 * lit(top.x - rim - 0.072, 0.007, soft) * step(0.55, frac((top.y - SpinC * 0.35) / (2 * Pi) * 72));
    r.light += 0.80 * parted(plate, lerp(wide, rim, 0.62), 0.0055, 5, 0.35, -SpinC * 1.2, soft);
    // The pupil: dark, with a bright edge; in its shaft rings that lie ever deeper.
    float edge = lit(pupil.x - wide, 0.0085, soft), inside = smoothstep(wide, wide - 0.012, pupil.x);
    r.light *= 1 - inside * 0.97;
    r.hot = 0.55 * edge + 0.30 * glow(pupil.x - wide, 0.028) * (1 + Hover + Flash);
    r.light += inside * (0.60 * lit(shaft.x - wide * 0.86, 0.005, soft) + 0.35 * lit(deep.x - wide * 0.74, 0.005, soft));
    // The light at its opening shows exactly where he looks: a ball of light, round and as bright from the side too.
    float ball = length(cross(r.o - float3(0, 0, 0.50), r.d));
    r.hot += 1.7 * glow(ball, 0.034 + 0.010 * Level + 0.008 * Hover) + (0.25 + 0.30 * Level + 0.22 * Hover) * glow(ball, 0.075) + 1.5 * Flash * glow(ball, 0.16);
    return r;
}

// A flat ring around the middle with a scale on it.
float ring(float3 o, float3 d, float radius, float2 tilt, float spin, float parts, float gap, float pixel)
{
    o.xy = mul(turn(tilt.y), o.xy); d.xy = mul(turn(tilt.y), d.xy);
    o.yz = mul(turn(tilt.x), o.yz); d.yz = mul(turn(tilt.x), d.yz);
    if (abs(d.y) < 0.02) return 0;
    float t = -o.y / d.y;
    float3 p = o + d * t;
    float r = length(p.xz), around = frac((atan2(p.z, p.x) + spin) / (2 * Pi)), soft = pixel / max(abs(d.y), 0.2);
    float cut = smoothstep(gap, gap + 0.02, abs(frac(around * parts) - 0.5) * 2);
    float main_ = lit(r - radius, 0.0065, soft) * lerp(cut, 1, Order);
    float scale = lit(r - radius - 0.030, 0.011, soft) * step(0.62, frac(around * 120)) * 0.45;
    float runner = lit(r - radius, 0.013, soft) * smoothstep(0.90, 0.995, frac(around * 2)) * (1 - Order);
    return (main_ * 0.8 + scale + runner) * (t < Far ? 1 : 0.42);
}

float4 sample_(float2 at)
{
    float2 uv = (at - 0.5 * Size) / (0.5 * min(Size.x, Size.y));
    uv.y = -uv.y;
    float pixel = 2 / min(Size.x, Size.y) * 0.8;
    // He unfolds from a point.
    float grown = 1 - pow(1 - Presence, 3);
    uv /= max(0.02, grown);
    float3 o = float3(0, 0, Far), d = normalize(float3(uv * 1.04, -Far));
    float3 eo = o, ed = d;                      // For the eye, before the shells around it turn.
    // He turns towards it.
    float3 look = normalize(float3(LookX * 0.9, LookY * 0.9, 0.75));
    o.xz = mul(turn(-LookX * 0.5), o.xz); d.xz = mul(turn(-LookX * 0.5), d.xz);
    o.yz = mul(turn(LookY * 0.4), o.yz); d.yz = mul(turn(LookY * 0.4), d.yz);

    // Dragged, he leans into the way.
    o.xz = mul(turn(-LeanX * 0.9), o.xz); d.xz = mul(turn(-LeanX * 0.9), d.xz);
    o.yz = mul(turn(LeanY * 0.9), o.yz); d.yz = mul(turn(LeanY * 0.9), d.yz);

    float away = length(cross(o, d));           // How near the ray comes to the middle.
    float beat = 0.012 * sin(Time * 1.5) * (1 - Still);
    float outer = 0.70 + 0.045 * Open + beat;
    Iris eye = iris(eo, ed, pixel);
    float tidy = 1 - Order;
    float3 n;
    float light = 0, hot = 0;
    // Outer shell, the one that faces us last. What lies behind the iris is covered by it, what lies before it leaves it clear.
    [loop] for (int side = 1; side >= -1; side -= 2)
    {
        float open = 1 - eye.cover * (side > 0 ? 0.92 : 0.80);
        float a = shell(o, d, outer, side, float2(0.35, 0.22) * tidy, 17, 3, SpinA, 0.85, 0.62, pixel, n);
        // Where he looks it is brighter.
        light += open * a * (0.62 + 0.9 * Level + Work * 1.4 * pow(saturate(dot(n, look)), 10));
        // The eyeball: its net is fixed to the iris and turns with it.
        light += (1 - eye.cover) * (side > 0 ? 0.55 : 0.95) * shell(eye.o, eye.d, 0.61, side, float2(Pi / 2, 0), 9, 9, 0.6, 0.35, 0.80, pixel, n);
    }
    float spread = max(0.05 * Open, 0.07 * Hover);
    light += ring(o, d, 0.60 + spread, float2(0.30 + 0.25 * sin(SpinC * 0.31) * tidy, 0.42 * tidy), SpinC, 3, 0.18, pixel) * (0.55 + 0.45 * Work);
    light += ring(o, d, 0.80 + spread * 0.6, float2(lerp(0.36, 1.25 + 0.15 * sin(SpinC * 0.23), tidy), -0.30 * tidy), -SpinC * 0.7, 5, 0.25, pixel) * (0.45 + 0.45 * Work);
    light += ring(o, d, 0.86 + spread * 0.4, float2(Pi / 2 - 0.001, 0), SpinC * 0.35, 4, 0.55, pixel) * (0.30 + 0.5 * Order + 0.25 * Open);

    light += eye.light * (1 + 0.8 * Level);
    hot += eye.hot;

    // The voice runs outwards; when he is done, a single ring does.
    float voice = Level * (0.5 + 0.5 * sin(away * 34 - Time * 16)) * exp(-pow((away - 0.40) * 3.6, 2)) * 0.32;
    float wave = Wave > 0 && Wave < 1 ? lit(away - Wave * 0.95, 0.010, 0.05) * (1 - Wave) * 1.3 : 0;
    // Listening: rings run inwards.
    float hears = Open * smoothstep(0.86, 0.99, frac(away * 2.6 + Time * 0.55 * (1 - Still))) * smoothstep(0.25, 0.5, away) * smoothstep(0.90, 0.70, away) * 0.22;
    float edge = exp(-pow((away - outer) * 16, 2)) * 0.20;
    float halo = exp(-max(away - 0.15, 0) * 3.6) * (0.20 + 0.32 * Level) * smoothstep(1.0, 0.72, away);

    float strength = (1 - 0.55 * Dim * (1 - Hover)) * (1 + 0.25 * Hover);
    light = (light + voice + wave + hears + edge) * strength;
    hot *= strength;
    // Dark glass behind the light, so that he is seen on a white page too.
    float glass = 0.20 * eye.cover + 0.66 * smoothstep(outer + 0.05, outer - 0.10, away) + 0.30 * smoothstep(0.98, outer, away);
    float3 result = Color * (light * 0.95 + halo * strength) + lerp(Color, float3(1, 0.96, 0.88), 0.62) * hot + lerp(Color, 1, 0.55) * pow(saturate(light - 0.55), 2) * 0.8;
    result += float3(0.050, 0.030, 0.022) * glass;
    float alpha = saturate(max(glass, max(result.r, max(result.g, result.b))));
    // Nothing touches the window's edge.
    float inside = smoothstep(1.0, 0.93, length(uv) * max(0.02, grown));
    return float4(min(result, alpha), alpha) * inside * saturate(Presence * 2.5);
}

float4 ps(V v) : SV_Target
{
    float4 sum = 0;
    [loop] for (int i = 0; i < 4; i++) sum += sample_(v.at.xy + float2(i % 2 ? 0.125 : -0.375, i < 2 ? 0.375 : -0.125) + (i == 0 || i == 3 ? float2(0.25, 0) : 0));
    return sum * 0.25 * Opacity;
}
