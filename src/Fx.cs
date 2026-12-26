using System.Runtime.InteropServices;
using Brutal.Numerics;

namespace Knockdown;

public enum Snd { Boom, BigBoom, Stone, Crash, Metal, Wood, Glass, Tinkle, Creak, Swing, Launch, Beep, Click, Thud, Fire, Cash, Win, Pistol, Rifle, Ricochet }

[StructLayout(LayoutKind.Sequential)] public struct PartGpu { public float3 P; public float Size; public float3 Col; public float A; public float Kind, Rot, Age, Seed; public float3 V; public float Pad; }
[StructLayout(LayoutKind.Sequential)] public struct ChipGpu { public float3 P; public float Size; public floatQuat Q; public float3 Col; public float Pad; }
[StructLayout(LayoutKind.Sequential)] public struct LightGpu { public float3 P; public float R; public float3 Col; public float Pad; }

/// <summary>Everything seen or heard that does not need to be solid: dust, smoke, flame, sparks, crumbs, flashes, sounds.</summary>
public sealed class Fx
{
    struct Part { public float3 P, V, Col; public float Size, Grow, Life, Max, Rot, RotV, Lift, Drag, A, Seed; public byte Kind; }
    struct Chip { public float3 P, V, W, Col; public floatQuat Q; public float Size, Life; public bool Rest; }
    struct Light { public float3 P, Col; public float R, Life, Max; }
    public const int MaxParts = 9000, MaxChips = 5000, MaxLights = 12, MaxScorch = 48;
    readonly Part[] _p = new Part[MaxParts]; int _n; readonly Chip[] _c = new Chip[MaxChips]; int _cn, _cNext; readonly List<Light> _l = [];
    public readonly List<(Snd S, float3 At, float Gain, float Pitch)> Sounds = []; public readonly float4[] Scorch = new float4[MaxScorch]; int _s; public float Shake; public float3 Ear; readonly Random _r = new(5);
    float R() => (float)_r.NextDouble(); float R(float a, float b) => a + (b - a) * R();
    float3 D() { float3 v; do v = new(R(-1, 1), R(-1, 1), R(-1, 1)); while (v.LengthSquared() is > 1 or < .01f); return float3.Normalize(v); }

    public static float3 Tone(Mat m) => m switch { Mat.Brick => new(.50f, .33f, .25f), Mat.Plaster => new(.72f, .69f, .62f), Mat.Roof => new(.42f, .27f, .22f), Mat.Wood => new(.45f, .34f, .22f), _ => new(.55f, .53f, .50f) };

    void Add(in Part p) { if (_n < MaxParts) _p[_n++] = p; else _p[_r.Next(MaxParts)] = p; }
    public void Say(Snd s, float3 at, float gain = 1, float pitch = 1) { if (Sounds.Count < 40) Sounds.Add((s, at, gain, pitch * R(.92f, 1.08f))); }

    public void Dust(float3 at, Mat m, float size, float3 v)
    {
        var fill = _n / (float)MaxParts; if (fill > .6f && R() < fill) return; var n = size > 1.2f ? 3 : size > .6f ? 2 : 1; var c = Tone(m);
        for (var i = 0; i < n; i++) Add(new Part { Kind = 0, P = at + D() * (size * .35f), V = v + D() * R(.2f, 1.1f) * (.5f + size * .5f) + new float3(0, .3f, 0), Size = size * R(.5f, .9f), Grow = size * R(.5f, .9f), Max = R(1.6f, 4.2f) + size, Rot = R(0, 6.28f), RotV = R(-.3f, .3f), Lift = -.12f, Drag = 1.3f, A = R(.28f, .5f), Col = c * R(.85f, 1.1f), Seed = R() });
    }

    public void Chips(float3 at, Piece p, int n, float3 v)
    {
        var c = new float3((p.Color & 255) / 255f, (p.Color >> 8 & 255) / 255f, (p.Color >> 16 & 255) / 255f); c *= c; if (Stuff.Crumbles(p.M)) c = Tone(p.M) * Tone(p.M);
        for (var i = 0; i < n; i++) AddChip(at + D() * R(0, .3f), v + D() * R(.5f, 4) + new float3(0, R(0, 3), 0), c * R(.7f, 1.1f), R(.018f, .06f));
    }
    void AddChip(float3 p, float3 v, float3 c, float s) { var i = _cn < MaxChips ? _cn++ : _cNext++ % MaxChips; _c[i] = new Chip { P = p, V = v, W = D() * R(4, 22), Col = c, Q = floatQuat.CreateFromAxisAngle(D(), R(0, 6)), Size = s, Life = R(14, 30) }; }

    public void Glass(float3 at, float3 dim, float3 v)
    {
        for (var i = 0; i < 9; i++) AddChip(at + dim * new float3(R(-.5f, .5f), R(-.5f, .5f), R(-.5f, .5f)), v + D() * R(.3f, 2.5f), new float3(.55f, .75f, .78f), R(.01f, .03f));
    }

    public void Sparks(float3 at, int n)
    {
        for (var i = 0; i < n; i++) Add(new Part { Kind = 2, P = at, V = D() * R(2, 9) + new float3(0, 2.5f, 0), Size = R(.015f, .03f), Max = R(.25f, .9f), Lift = -9.8f, Drag = .4f, A = 1, Col = new(9, 4.2f, 1.2f), Seed = R() });
    }

    /// <summary>What a bullet kicks up: a thin jet of dust straight back off the surface.</summary>
    public void Puffs(float3 at, Mat m, float3 n, float k) { for (var i = 0; i < 4; i++) Add(new Part { Kind = 0, P = at + n * .05f, V = n * R(1, 4.5f) * k + D() * .5f * k, Size = .05f * k, Grow = R(.35f, .8f) * k, Max = R(.5f, 1.3f), Rot = R(0, 6.28f), RotV = R(-1, 1), Lift = -.3f, Drag = 3.2f, A = R(.35f, .6f), Col = Tone(m) * R(.9f, 1.15f), Seed = R() }); }
    public void Tracer(float3 at, float3 d, float len) { var life = Math.Clamp(len / 260, .02f, .09f); Add(new Part { Kind = 2, P = at, V = d * 260, Size = .012f, Max = life, A = 1, Col = new(9, 6, 2.6f), Seed = R() }); }
    public void Muzzle(float3 at, float3 d, float k) { for (var i = 0; i < 3; i++) Add(new Part { Kind = 1, P = at + d * (.05f + .06f * i) * k, V = d * 2, Size = R(.05f, .09f) * k, Max = .045f, A = 1, Col = new(1), Rot = R(0, 6), Seed = R() }); Glow(at, new float3(9, 5.5f, 2.4f) * k, 7, .06f); if (R() < .6f) Smoke(at + d * .1f, .07f * k, .55f, .22f); }

    public void Flame(float3 at, float s)
    {
        Add(new Part { Kind = 1, P = at + D() * s * .4f, V = new float3(R(-.3f, .3f), R(.8f, 2.2f), R(-.3f, .3f)), Size = s * R(.5f, .9f), Grow = -s * .25f, Max = R(.35f, .8f), Rot = R(0, 6.28f), RotV = R(-1.5f, 1.5f), Lift = 2.5f, Drag = .8f, A = .9f, Col = new(1), Seed = R() });
        if (R() < .28f) Smoke(at + new float3(0, s, 0), s * 1.1f, .10f, .4f);
        if (R() < .05f) Sparks(at, 1);
    }

    public void Smoke(float3 at, float s, float shade, float a) => Add(new Part { Kind = 0, P = at + D() * s * .3f, V = new float3(R(-.2f, .6f), R(1.1f, 2.4f), R(-.3f, .3f)), Size = s * R(.5f, .9f), Grow = s * R(.5f, 1), Max = R(2.5f, 5.5f), Rot = R(0, 6.28f), RotV = R(-.4f, .4f), Lift = .35f, Drag = .5f, A = a, Col = new float3(shade) * R(.7f, 1.2f), Seed = R() });

    public void Trail(float3 at, float3 v) { for (var i = 0; i < 2; i++) Add(new Part { Kind = 0, P = at + D() * .06f, V = v * -.03f + D() * .4f, Size = .13f, Grow = R(.5f, .9f), Max = R(.7f, 1.6f), Rot = R(0, 6), Lift = .2f, Drag = 2, A = .4f, Col = new(.7f), Seed = R() }); Add(new Part { Kind = 1, P = at, V = v * .2f, Size = .22f, Grow = -.4f, Max = .12f, A = 1, Col = new(1), Seed = R(), Rot = R(0, 6) }); }

    public void Glow(float3 at, float3 col, float r, float life) { if (_l.Count >= 40) _l.RemoveAt(0); _l.Add(new Light { P = at, Col = col, R = r, Life = life, Max = life }); }

    public void Blast(float3 at, float r, float power)
    {
        var k = r / 5f; Say(r > 7 ? Snd.BigBoom : Snd.Boom, at, 1, Math.Clamp(1.25f - k * .18f, .6f, 1.2f)); Glow(at + new float3(0, .6f, 0), new float3(55, 26, 9) * k, 9 * k + 9, .55f + k * .15f);
        Shake = MathF.Min(1.6f, Shake + 1.5f * k * Math.Clamp(1 - float3.Distance(at, Ear) / (28 * k + 14), 0, 1));
        if (at.Y < r * .6f) { Scorch[_s++ % MaxScorch] = new(at.X, at.Z, r * R(.55f, .8f), R(0, 9)); for (var i = 0; i < 34 * k; i++) { var a = R(0, 6.283f); var d = new float3(MathF.Cos(a), R(.02f, .15f), MathF.Sin(a)); Add(new Part { Kind = 0, P = at + d * r * .15f, V = d * R(6, 15) * MathF.Sqrt(k), Size = R(.5f, 1) * k, Grow = R(.8f, 1.9f) * k, Max = R(1.5f, 4), Rot = R(0, 6), RotV = R(-.5f, .5f), Lift = .05f, Drag = 2.4f, A = R(.25f, .5f), Col = new float3(.46f, .41f, .35f) * R(.8f, 1.1f), Seed = R() }); } }
        Add(new Part { Kind = 4, P = at, Size = r * .75f, Max = .10f, A = 1, Col = new float3(10, 7, 4), Seed = R() });
        Add(new Part { Kind = 5, P = at, Size = r * .3f, Grow = r * 9, Max = .22f, A = .5f, Col = new(1), Seed = R() });
        for (var i = 0; i < 46 * k; i++) { var d = D(); d.Y = d.Y * .8f + .15f; Add(new Part { Kind = 1, P = at + d * r * R(.02f, .22f), V = d * R(1.5f, 9) * MathF.Sqrt(k), Size = R(.5f, 1.25f) * k, Grow = R(.7f, 1.9f) * k, Max = R(.35f, 1.05f), Rot = R(0, 6), RotV = R(-1, 1), Lift = 2, Drag = 3.4f, A = 1, Col = new(1), Seed = R() }); }
        for (var i = 0; i < 40 * k; i++) { var d = D(); d.Y = MathF.Abs(d.Y); Add(new Part { Kind = 0, P = at + d * r * R(.05f, .3f), V = d * R(1, 7) * MathF.Sqrt(k), Size = R(.6f, 1.3f) * k, Grow = R(.7f, 1.5f) * k, Max = R(2.5f, 7), Rot = R(0, 6), RotV = R(-.4f, .4f), Lift = R(.2f, .9f), Drag = 1.9f, A = R(.4f, .75f), Col = new float3(R(.06f, .22f)), Seed = R() }); }
        for (var i = 0; i < 40 * k; i++) Add(new Part { Kind = 2, P = at, V = D() * R(6, 24) + new float3(0, 5, 0), Size = R(.02f, .05f), Max = R(.5f, 1.8f), Lift = -9.8f, Drag = .5f, A = 1, Col = new(10, 4.4f, 1.1f), Seed = R() });
        for (var i = 0; i < 26 * k; i++) AddChip(at + D() * .4f, D() * R(4, 16) + new float3(0, 6, 0), new float3(R(.05f, .2f)), R(.02f, .07f));
    }

    public void Step(float dt)
    {
        Shake *= MathF.Exp(-dt * 4.2f);
        for (var i = 0; i < _n;)
        {
            ref var p = ref _p[i]; p.Life += dt; if (p.Life >= p.Max) { _p[i] = _p[--_n]; continue; }
            p.V.Y += p.Lift * dt; p.V *= MathF.Exp(-p.Drag * dt); if (p.Kind == 0) p.V.X += .25f * dt; p.P += p.V * dt; p.Size = MathF.Max(.01f, p.Size + p.Grow * dt); if (p.Kind == 0) p.Grow *= MathF.Exp(-dt * .7f); p.Rot += p.RotV * dt;
            if (p.Kind == 0 && p.P.Y < p.Size * .25f) { p.P.Y = p.Size * .25f; p.V.Y = MathF.Max(0, p.V.Y); }
            if (p.Kind == 2 && p.P.Y < .02f) { p.P.Y = .02f; p.V = new(p.V.X * .5f, MathF.Abs(p.V.Y) * .35f, p.V.Z * .5f); }
            i++;
        }
        for (var i = 0; i < _cn;)
        {
            ref var c = ref _c[i]; c.Life -= dt; if (c.Life <= 0) { _c[i] = _c[--_cn]; continue; }
            if (!c.Rest)
            {
                c.V.Y -= 9.8f * dt; c.P += c.V * dt; var w = c.W.Length(); if (w > .01f) c.Q = floatQuat.Normalize(floatQuat.CreateFromAxisAngle(c.W / w, w * dt) * c.Q);
                if (c.P.Y < c.Size * .6f) { c.P.Y = c.Size * .6f; if (MathF.Abs(c.V.Y) < .7f) c.Rest = true; c.V = new(c.V.X * .5f, -c.V.Y * .3f, c.V.Z * .5f); c.W *= .5f; }
            }
            i++;
        }
        for (var i = _l.Count - 1; i >= 0; i--) { var l = _l[i]; l.Life -= dt; if (l.Life <= 0) _l.RemoveAt(i); else _l[i] = l; }
    }

    public void Clear() { _n = _cn = _s = 0; _l.Clear(); Array.Clear(Scorch); Shake = 0; Sounds.Clear(); }

    public int Write(PartGpu[] o) { for (var i = 0; i < _n; i++) { ref var p = ref _p[i]; o[i] = new PartGpu { P = p.P, Size = p.Size, Col = p.Col, A = p.A, Kind = p.Kind, Rot = p.Rot, Age = p.Life / p.Max, Seed = p.Seed, V = p.V }; } return _n; }
    public int Write(ChipGpu[] o) { for (var i = 0; i < _cn; i++) { ref var c = ref _c[i]; o[i] = new ChipGpu { P = c.P, Size = c.Size * MathF.Min(1, c.Life), Q = c.Q, Col = c.Col }; } return _cn; }
    public int Write(LightGpu[] o)
    {
        var n = 0; foreach (var l in _l.OrderByDescending(l => l.Col.X * l.Life / l.Max / (4 + float3.DistanceSquared(l.P, Ear) * .02f)).Take(MaxLights)) { var f = l.Life / l.Max; o[n++] = new LightGpu { P = l.P, R = l.R, Col = l.Col * (f * f) }; }
        return n;
    }
}
