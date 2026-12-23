// Jarvis, made of nothing but this file: a mask with shoulders, or the sphere he is put together from. Every shape is a distance function.
cbuffer Face : register(b0)
{
    float2 Size; float Time; float Sphere;      // Sphere: 0 bust, 1 sphere
    float3 Color; float Opacity;
    float Yaw, Pitch, Roll, Breath;
    float MouthOpen, MouthWide, MouthRound, Brow;
    float Lids, GazeX, GazeY, Rings;            // Lids: 0 open, 1 closed
    float Spin, Energy, Presence, Still;        // Presence: 0 gone, 1 there
};

static const float3 Neck = float3(0, -0.12, -0.05);

float smin(float a, float b, float k) { float h = max(k - abs(a - b), 0) / k; return min(a, b) - h * h * k * 0.25; }
float smax(float a, float b, float k) { return -smin(-a, -b, k); }
float ellipsoid(float3 p, float3 r) { float k0 = length(p / r), k1 = length(p / (r * r)); return k0 * (k0 - 1) / max(k1, 1e-4); }
float capsule(float3 p, float3 a, float3 b, float ra, float rb) { float3 pa = p - a, ba = b - a; float h = saturate(dot(pa, ba) / dot(ba, ba)); return length(pa - ba * h) - lerp(ra, rb, h); }
float2x2 turn(float a) { float s, c; sincos(a, s, c); return float2x2(c, -s, s, c); }
float hash(float2 p) { p = frac(p * float2(123.34, 456.21)); p += dot(p, p + 45.32); return frac(p.x * p.y); }

// Into the head's own space.
float3 toHead(float3 p)
{
    p -= Neck;
    p.xz = mul(turn(Yaw), p.xz);
    p.yz = mul(turn(-Pitch), p.yz);
    p.xy = mul(turn(Roll), p.xy);
    return p + Neck;
}

static const float3 MouthAt = float3(0, 0.035, 0.345);
float2 mouthSize() { return float2(max(0.04, 0.105 + 0.035 * MouthWide - 0.05 * MouthRound), 0.004 + 0.062 * MouthOpen + 0.012 * MouthRound * MouthOpen); }

float head(float3 q)
{
    float3 m = float3(abs(q.x), q.yz);
    float jaw = MouthOpen * 0.045;
    float d = ellipsoid(q - float3(0, 0.44, -0.04), float3(0.325, 0.335, 0.39));
    d = smin(d, ellipsoid(q - float3(0, 0.20, 0.05), float3(0.250, 0.325, 0.305)), 0.12);
    d = smin(d, ellipsoid(q - float3(0, -0.085 - jaw, 0.215), float3(0.085, 0.060, 0.085)), 0.16);         // Chin
    // The mask: a shell over the face with a flat brow, a straight ridge for a nose and no lips.
    float3 s = q - float3(0, 0.215, 0.02);
    float shell = max(ellipsoid(s, float3(0.262, 0.345, 0.352)), 0.13 - q.z - abs(q.x) * 0.10);
    d = smin(d, shell, 0.012);
    d = smin(d, capsule(m, float3(0.045, 0.418 + Brow * 0.020, 0.330), float3(0.225, 0.415 + Brow * 0.022, 0.215), 0.020, 0.012), 0.050);
    d = smax(d, -ellipsoid(m - float3(0.122, 0.338, 0.385), float3(0.090, 0.046, 0.070)), 0.040);         // Eye slits
    float ridge = max(max(abs(q.x) * 0.92 + (q.z - 0.395 - (0.38 - q.y) * 0.16) * 0.55, q.y - 0.40), 0.165 - q.y + (q.z - 0.40) * 0.35);
    d = smin(d, max(ridge, 0.30 - q.z), 0.022);
    float2 mouth = mouthSize();
    d = smax(d, -ellipsoid(q - MouthAt - float3(0, 0, 0.0), float3(mouth + 0.006, 0.075)), 0.020);
    d = smin(d, max(length(m.yz - float2(0.30, -0.04)) - 0.088, abs(m.x - 0.305) - 0.020) - 0.010, 0.012);   // The round pieces at the ears
    d = smax(d, -(max(abs(length(m.yz - float2(0.30, -0.04)) - 0.055) - 0.006, 0.318 - m.x)), 0.006);
    return d;
}

float bust(float3 p)
{
    float d = head(toHead(p));
    float lift = Breath * 0.012;
    d = smin(d, capsule(p, float3(0, -0.02, -0.08), float3(0, -0.42, -0.10), 0.155, 0.185), 0.05);
    float3 m = float3(abs(p.x), p.yz);
    d = smin(d, capsule(m, float3(0.05, -0.50 + lift, -0.10), float3(0.53, -0.66 + lift, -0.11), 0.15, 0.135), 0.16);
    return smin(d, ellipsoid(p - float3(0, -0.90 + lift, -0.04), float3(0.58, 0.44, 0.27 + 0.01 * Breath)), 0.12);
}

float sphere(float3 p)
{
    float r = 0.36 + 0.035 * Energy;
    float3 n = normalize(p + 1e-4);
    return length(p) - r - 0.010 * sin(n.y * 9 + Time * 1.7) * sin(n.x * 7 - Time * 1.3) * (0.4 + Energy);
}

float scene(float3 p)
{
    if (Sphere >= 0.999) return sphere(p);
    if (Sphere <= 0.001) return bust(p);
    return lerp(bust(p), sphere(p), Sphere);
}

float line1(float x, float width) { float w = fwidth(x) + 1e-4; float f = abs(frac(x) - 0.5) * 2; return smoothstep(1 - width - w * 2, 1 - width + w * 2, f); }

struct V { float4 at : SV_Position; };
V vs(uint i : SV_VertexID) { V o; o.at = float4(i == 1 ? 3 : -1, i == 2 ? 3 : -1, 0, 1); return o; }

// A ring in a tilted plane around the middle. Behind the body it is hidden.
float ring(float3 o, float3 d, float radius, float tilt, float roll, float spin, float body, float dashes)
{
    o.xy = mul(turn(roll), o.xy); d.xy = mul(turn(roll), d.xy);
    o.yz = mul(turn(tilt), o.yz); d.yz = mul(turn(tilt), d.yz);
    float t = -o.y / d.y;
    if (t < 0 || t > body) return 0;
    float3 p = o + d * t;
    float r = length(p.xz), a = atan2(p.z, p.x) + spin, w = fwidth(r) + 0.002;
    float band = 1 - smoothstep(0.006, 0.006 + w * 1.5, abs(r - radius));
    float thin = 0.35 * (1 - smoothstep(0.001, 0.001 + w, abs(r - radius - 0.035)));
    float cut = smoothstep(0.02, 0.06, abs(frac(a / 6.2832 * dashes) - 0.5));
    return (band * cut * (0.45 + 0.55 * smoothstep(-0.2, 0.9, sin(a * 1.0))) + thin);
}

float4 ps(V v) : SV_Target
{
    float2 uv = (v.at.xy - 0.5 * Size) / (0.5 * Size.y);
    uv.y = -uv.y;
    float pixel = 2 / Size.y;
    float3 o = float3(0, -0.05 * (1 - Sphere), 3.6), d = normalize(float3(uv * 1.02, -3.6));

    // He appears line by line.
    float appear = smoothstep(-0.12, 0.12, Presence * 2.5 - 1.25 - uv.y);
    float edge = Presence < 0.999 ? exp(-abs(Presence * 2.5 - 1.25 - uv.y) * 22) : 0;

    float t = 2.6, nearest = 9;
    bool hit = false;
    [loop] for (int i = 0; i < 64; i++)
    {
        float s = scene(o + d * t);
        nearest = min(nearest, s);
        if (s < 0.0012) { hit = true; break; }
        t += s * 0.82;
        if (t > 4.8) break;
    }

    float3 light = 0; float alpha = 0;
    float bodyT = hit ? t : 9;
    if (hit)
    {
        float3 p = o + d * t;
        const float2 e = float2(1, -1) * 0.0018;
        float3 n = normalize(e.xyy * scene(p + e.xyy) + e.yyx * scene(p + e.yyx) + e.yxy * scene(p + e.yxy) + e.xxx * scene(p + e.xxx));
        float facing = saturate(dot(n, -d));
        float rim = pow(1 - facing, 2.4);
        float key = saturate(dot(n, normalize(float3(-0.45, 0.65, 0.62))));
        float fill = saturate(dot(n, normalize(float3(0.8, -0.1, 0.35))));
        float spec = pow(saturate(dot(reflect(d, n), normalize(float3(-0.35, 0.6, 0.72)))), 24);
        float3 q = toHead(p);
        bool isHead = q.y > -0.20 && Sphere < 0.5;

        // Contour lines follow the form, closer where it turns away.
        float3 on = Sphere > 0.5 ? p : isHead ? q : p;
        float lines = line1(on.y * 21, 0.10) * (0.30 + 0.5 * rim);
        float seams = Sphere > 0.5 ? line1(atan2(on.x, on.z) * 2.546 + Spin * 0.3, 0.03) * 0.4 : 0;
        float sweep = exp(-abs(frac(on.y * 0.32 - Time * 0.11) - 0.5) * 34) * 0.35 * (1 - Still);

        // Dark glass and graphite; the colour is only in what glows.
        float plates = 0;
        if (isHead)
        {
            float2 a = float2(abs(q.x), q.y);
            float cheek = abs(a.x - 0.105 - (0.27 - a.y) * 0.42 + 0.02), browLine = abs(a.y - 0.475 - a.x * 0.35), chin = abs(a.y + 0.045 - a.x * 0.55);
            float front = smoothstep(0.14, 0.22, q.z);
            plates = front * ((1 - smoothstep(0.0015, 0.0055, cheek)) * step(a.y, 0.255) * step(-0.04, a.y)
                + (1 - smoothstep(0.0015, 0.0055, browLine)) + 0.8 * (1 - smoothstep(0.0015, 0.005, chin)) * step(0.055, a.x))
                + smoothstep(0.42, 0.44, q.y) * (1 - smoothstep(0.0012, 0.005, a.x)) * 0.9;
        }
        float3 glass = float3(0.055, 0.052, 0.060) + float3(0.21, 0.215, 0.24) * key * key + float3(0.07, 0.05, 0.05) * fill;
        light = glass + Color * (0.10 * key + 1.25 * rim + lines * (0.22 + 0.35 * key) + plates * 0.85 + seams + sweep) + lerp(Color, 1, 0.75) * spec * 0.55;
        alpha = 0.84 + 0.16 * rim;
        if (Sphere < 0.98)
        {
            float there = 1 - Sphere;
            // Eyes: a slit of light with a brighter middle that looks somewhere.
            float2 eye = float2(abs(q.x) - 0.125, q.y - 0.338);
            eye.y -= eye.x * 0.03 - eye.x * eye.x * 1.6;
            float open = max(0.0015, 0.0260 * (1 - Lids) * (1 + 0.22 * Brow));
            float shape = length(eye / float2(0.056, open)) - 1;
            float face = smoothstep(0.12, 0.22, q.z) * there;
            float white = 1 - smoothstep(-0.25, 0.22, shape);
            float2 pupil = float2(q.x - sign(q.x) * 0.125 - GazeX * 0.024, q.y - 0.335 - GazeY * 0.010);
            float iris = 1 - smoothstep(0.010, 0.019, length(pupil));
            light += face * (white * (lerp(Color, 1, 0.35) * 0.75 + iris * float3(1, 0.97, 0.9) * 1.5 * (1 - Lids)) + Color * 0.35 * exp(-max(shape, 0) * 1.8));
            // The mouth: dark lips' edge, light from within.
            float2 mouth = mouthSize();
            float2 mp = q.xy - MouthAt.xy;
            mp.y -= mp.x * mp.x * (1.3 * MouthWide + 0.2);
            float inside = length(mp / (mouth + 0.003)) - 1;
            float front = smoothstep(0.2, 0.28, q.z) * there;
            float glow = 1 - smoothstep(-0.35, 0.18, inside);
            light = lerp(light, light * 0.45, front * (1 - smoothstep(0, 0.9, inside)));
            light += front * glow * lerp(Color, 1, 0.45) * (0.55 + 1.1 * MouthOpen);
            // Below the shoulders he dissolves.
            float gone = smoothstep(-0.62, -0.96, p.y) * there;
            float grain = hash(floor(v.at.xy / 2) + floor(Time * 9 * (1 - Still)));
            alpha *= 1 - smoothstep(0.0, 0.55, gone - grain * 0.45);
        }
        else light += Color * (0.35 + 1.3 * Energy) * pow(facing, 3) * 0.6;
        // Soft at the very edge.
        light *= 0.93 + 0.07 * sin(v.at.y * 2.1);
    }
    else
    {
        float soft = (1 - saturate(nearest / (pixel * 1.6))) * lerp(smoothstep(-0.90, -0.66, uv.y), 1, Sphere);
        alpha = soft * 0.8;
        light = Color * 1.1;
    }
    float3 result = light * alpha;

    // Around him: a breath of light, sparks that rise, and the rings.
    if (!hit)
    {
        float below = smoothstep(-0.95, -0.55, uv.y + Sphere);
        float halo = exp(-max(nearest, 0) * 9) * (0.10 + 0.16 * Energy) * below;
        result += Color * halo * (1 - alpha);
        alpha = saturate(alpha + halo * 0.55);
    }
    float sparks = 0;
    [unroll] for (int k = 0; k < 2; k++)
    {
        float2 g = uv * (9 + k * 5) + float2(k * 3.7, -Time * (0.35 + 0.2 * k) * (1 - Still));
        float2 cell = floor(g), at = frac(g) - 0.5;
        float r = hash(cell + k * 17);
        at += (float2(hash(cell + 3.1), hash(cell + 7.7)) - 0.5) * 0.7;
        sparks += step(0.80, r) * (1 - smoothstep(0.02, 0.07, length(at))) * (0.5 + 0.5 * sin(Time * 2 * (1 - Still) + r * 60));
    }
    sparks *= exp(-max(nearest, 0) * 5) * smoothstep(0.0, 0.10, nearest) * (hit ? 0 : 1) * (0.55 + Energy) * smoothstep(1.0, 0.8, abs(uv.y));
    result += Color * sparks; alpha = saturate(alpha + sparks * 0.8);

    if (Rings > 0.004)
    {
        float3 middle = o - float3(0, lerp(0.30, 0, Sphere), 0);
        float reach = lerp(0.60, 0.52, Sphere);
        float rr = ring(middle, d, reach, 0.34, 0.16, Spin, bodyT, 3) + 0.7 * ring(middle, d, reach + 0.10, 0.46, -0.22, -Spin * 0.7, bodyT, 5);
        rr *= Rings;
        result += lerp(Color, 1, 0.2) * rr; alpha = saturate(alpha + rr * 0.9);
    }
    result = result * appear + Color * edge * alpha * 0.9;
    alpha = saturate(alpha * appear + edge * alpha * 0.5);
    result = result / (1 + max(0, max(result.r, max(result.g, result.b)) - 0.85) * 0.5);
    return float4(min(result, 1), alpha) * Opacity;
}
