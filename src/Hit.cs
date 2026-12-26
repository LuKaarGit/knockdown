using Brutal.Numerics;

namespace Knockdown;

/// <summary>A bullet hole, scrape or chip on the surface of a piece. It is part of the piece's mesh, so it goes where the piece goes.</summary>
public struct Mark { public float3 P, N, D; public float R; public int Seed; }

/// <summary>
/// The shape of one hit. A straight blow makes a round bite, a glancing one a long shallow gouge that runs the way it was going,
/// and anything that goes through opens up towards the far side. The rim is lobed, so no two holes are alike.
/// </summary>
public readonly struct Blow
{
    public readonly float3 At, N, T, B; readonly float _kn, _kt, _kb, _p2, _p3, _p5, _lobe; public readonly float Reach;
    /// <param name="into">the way the hit travels</param><param name="normal">the surface it lands on, pointing out; zero for a blast</param>
    public Blow(float3 at, float3 into, float3 normal, float size, Random r, float deep = .85f, float lobe = .16f)
    {
        float P() => (float)r.NextDouble() * MathF.Tau; (_p2, _p3, _p5, _lobe) = (P(), P(), P(), lobe);
        var d = float3.NormalizeOrZero(into); var blast = normal.LengthSquared() < .1f; if (d.LengthSquared() < .1f) d = blast ? float3.UnitY : -normal;
        N = blast ? d : -float3.Normalize(normal); var c = Math.Clamp(MathF.Abs(float3.Dot(d, N)), 0, 1); var t = d - N * float3.Dot(d, N);
        T = t.LengthSquared() > .01f ? float3.Normalize(t) : float3.Normalize(float3.Cross(N, MathF.Abs(N.Y) > .9f ? float3.UnitX : float3.UnitY)); B = float3.Cross(N, T);
        if (blast) { _kn = deep; _kt = _kb = 1; At = at; } else { _kt = 1 + .95f * (1 - c); _kb = 1 - .18f * (1 - c); _kn = deep * (.35f + .65f * c); At = at + T * (size * .38f * (1 - c)); }
        Reach = MathF.Max(_kn, MathF.Max(_kt, _kb)) * (1 + lobe * 1.5f);
    }

    /// <summary>How far out a point is, in metres of an even round hole. Along the grain wood gives way much further than across it.</summary>
    public float D(float3 q, float3 grain = default)
    {
        var v = q - At; if (grain.LengthSquared() > .1f) { var g = float3.Dot(v, grain); v = v * 1.2f - grain * (g * (1.2f - .42f)); }
        float x = float3.Dot(v, N) / _kn, y = float3.Dot(v, T) / _kt, z = float3.Dot(v, B) / _kb; if (x > 0) { var w = 1 + .4f * MathF.Min(1, x * 2.5f); y /= w; z /= w; }
        var a = MathF.Atan2(z, y); var l = 1 + _lobe * (MathF.Sin(2 * a + _p2) * .6f + MathF.Sin(3 * a + _p3) * .55f + MathF.Sin(5 * a + _p5) * .35f); return MathF.Sqrt(x * x + y * y + z * z) / l;
    }
}

// How each material takes a hit: crumbling stone, splintering wood, metal that dents, tears and folds, glass that stars.
public sealed partial class World
{
    static float Ax(float3 v, int a) => a == 0 ? v.X : a == 1 ? v.Y : v.Z;
    static float3 Unit(int a) => a == 0 ? float3.UnitX : a == 1 ? float3.UnitY : float3.UnitZ;
    static int Long(Piece p) { var d = p.Geo.Max - p.Geo.Min; return d.X >= d.Y && d.X >= d.Z ? 0 : d.Y >= d.Z ? 1 : 2; }
    static float3 GrainAxis(Piece p) => p.M == Mat.Wood ? Unit(p.Axis >= 0 ? p.Axis : Long(p)) : default;

    /// <summary>The face of a piece that a hit landed on.</summary>
    static float3 Skin(Piece p, float3 at, float3 dir)
    {
        var best = 1e9f; var n = -float3.NormalizeOrZero(dir); foreach (var f in p.Geo.F) { var e = MathF.Abs(float3.Dot(f.N, at) - f.D) + (float3.Dot(f.N, dir) > .05f ? .5f : 0); if (e < best) { best = e; n = f.N; } } return n;
    }

    // ---- wear: what earlier hits have already done to a spot ----

    static float WornAt(Piece p, float3 at, float r) { if (p.Worn == null) return 0; float s = 0; foreach (var (q, a) in p.Worn) { var d = float3.Distance(q, at) / r; if (d < 1) s += a * (1 - d * d); } return s; }
    static void Wear(Piece p, float3 at, float a) { (p.Worn ??= []).Add((at, a)); if (p.Worn.Count > 40) p.Worn.RemoveAt(0); }

    // ---- metal ----

    /// <summary>Metal in something standing or fallen. Cars have their own rules, because all of their parts overlap.</summary>
    static bool Tough(Cluster c, Piece p) => c.Car == null && !p.Fuel && p.M is Mat.Steel or Mat.Sheet or Mat.Paint or Mat.Rust or Mat.Hazard && c.Car == null && !p.Fuel;
    static bool Plate(Piece p)
    {
        if (p.M is Mat.Sheet or Mat.Paint) return true; var d = p.Geo.Max - p.Geo.Min; float a = MathF.Min(d.X, MathF.Min(d.Y, d.Z)), c = MathF.Max(d.X, MathF.Max(d.Y, d.Z)), b = d.X + d.Y + d.Z - a - c; return a < b * .35f;
    }
    static float3 Flat(Piece p) { float best = 0; var n = float3.UnitY; foreach (var f in p.Geo.F) { float a = 0; for (var i = 2; i < f.P.Length; i++) a += float3.Cross(f.P[i - 1] - f.P[0], f.P[i] - f.P[0]).Length(); if (a > best) { best = a; n = f.N; } } return n; }

    /// <summary>Metal dents first. Only where it has been beaten past its limit does it tear, and beams fold before they snap.</summary>
    float Beat(Cluster c, Piece p, float3 at, float energy, float3 dir, float foot)
    {
        var tough = Stuff.Of(p.M).Tough; var plate = Plate(p); var amt = energy / (tough * (plate ? 1.9f : 1.1f)); var sum = amt + WornAt(p, at, .4f + foot);
        if (plate)
        {
            var r = .27f * MathF.Cbrt(energy / tough) * MathF.Min(1.5f, MathF.Sqrt(sum)); if (sum >= 1 && r >= foot * 1.5f && _rips < 6) { _rips++; Rip(c, p, at, dir, MathF.Max(r, foot * 2)); return MathF.Min(energy, tough * r * r * 10); }
            Dent(c, at, dir, .06f + .13f * MathF.Sqrt(MathF.Min(2, amt)), .34f + foot + .12f * MathF.Min(2, amt)); Wear(p, at, MathF.Min(amt, .8f)); foreach (var b in p.Bonds) if (float3.Distance(b.P, at) < .5f) b.Health *= 1 - .3f * MathF.Min(1, amt); return energy * .8f;
        }
        if (amt < .04f) return energy * .5f;
        if (sum >= 1.15f) { Snap(p, at, dir); return MathF.Min(energy, tough * 2); }
        Wear(p, at, amt); if (Moving > 1500 && p.Geo.Volume < .01f) return energy * .85f; if (!Bend(p, at, dir, .05f + .22f * amt)) Dent(c, at, dir, .03f + .05f * amt, .28f); return energy * .85f;
    }
    int _rips;

    /// <summary>Tear a plate open: a jagged star, its middle knocked out and its points folded back the way the hit went.</summary>
    public void Rip(Cluster c, Piece first, float3 at, float3 dir, float r)
    {
        using var prof = Prof.In("rip"); if (PieceCount > MaxPieces - 5000) return; var n = Flat(first); if (float3.Dot(n, dir) < 0) n = -n; if (float3.Dot(n, dir) > .1f) dir = float3.Normalize(dir + n * .6f); else dir = n;
        var x = float3.Normalize(float3.Cross(n, MathF.Abs(n.Y) > .9f ? float3.UnitX : float3.UnitY)); var y = float3.Cross(n, x); at -= n * (float3.Dot(n, at) - float3.Dot(n, first.C));
        // A glancing hit tears further along its own way than across it.
        var along = dir - n * float3.Dot(n, dir); var lean = Math.Clamp(along.Length() * .9f, 0, .7f); if (lean > .1f) { x = float3.Normalize(along); y = float3.Cross(n, x); at += x * (r * lean * .3f); }
        var seeds = new List<float3>(); var ring = new List<int>(); void Ring(int k, float q, int id) { var a0 = R(0, 6.28f); for (var i = 0; i < k; i++) { var (s, co) = MathF.SinCos(a0 + (i + R(-.28f, .28f)) * MathF.Tau / k); var rr = r * q * R(.72f, 1.28f); seeds.Add(at + x * (co * rr * (1 + lean)) + y * (s * rr * (1 - lean * .4f)) + n * R(-.004f, .004f)); ring.Add(id); } }
        Ring(3, .24f, 0); Ring(r > .7f ? 9 : 6, .72f, 1); Ring(r > .7f ? 11 : 8, 1.35f, 2); Ring(8, 2.4f, 3);
        var hit = c.P.Where(p => Tough(c, p) && Plate(p) && float3.Distance(p.C, at) < p.Geo.Radius + r * 2.1f && p.Geo.Outside(at) < r * 2.05f && MathF.Abs(float3.Dot(Flat(p), n)) > .5f).ToList(); if (!hit.Contains(first) && first.Cl == c) hit.Add(first);
        var all = new List<Piece>(); foreach (var p in hit) { var cells = p.Geo.Cells(seeds, new(1)); if (cells.Count < 2) { if (cells.Count == 1) p.Seed = cells[0].Item2; all.Add(p); continue; } all.AddRange(Carve(p, cells, 1)); }
        int Of(Piece q) => ring[q.Seed]; _stamp++; foreach (var q in all) q.Stamp = _stamp; var fold = new List<Piece>();
        foreach (var q in all)
        {
            if (q.Cl == null) continue; var k = Of(q); if (k == 0 || k == 1 && R() < .22f) { foreach (var b in q.Bonds.ToArray()) { var o = b.Other(q); if (o.Stamp == _stamp && o.Seed == q.Seed || o.Stamp == _stamp && Of(o) == 0 && k == 0 && R() < .5f) continue; Break(b); } }
            else if (k == 1) { foreach (var b in q.Bonds.ToArray()) if (b.Other(q) is { } o && o.Stamp == _stamp && Of(o) == 1 && o.Seed != q.Seed) Break(b); if (q.Bonds.Count > 0) fold.Add(q); } else if (k >= 2) fold.Add(q);
            Wear(q, at, .5f);
        }
        // The points curl away from the hole and the sheet around it stays bulged.
        foreach (var q in fold)
        {
            Meshed(q); Refine(q, at, r * 2.2f, MathF.Max(.07f, r * .22f)); var t = q.Tris!; var own = Of(q) == 1 ? R(.75f, 1.35f) : 1; var deep = MathF.Min(.55f, r * .75f) * own;
            for (var i = 0; i < t.Length; i++) { var v = t[i] - at; var flat = v - n * float3.Dot(v, n); var d = flat.Length() / (r * 2.1f); if (d >= 1) continue; var h = (1 - d) * (1 - d); t[i] += dir * (deep * h) + float3.NormalizeOrZero(flat) * (deep * h * h * .9f); }
            Upload(q);
        }
        var w = c.ToWorld(at); Fx.Sparks(w, Math.Clamp((int)(r * 14), 4, 18)); if (c.Static && c.Asm != null) c.Asm.StressDirty = true;
    }

    /// <summary>
    /// Fold a beam or post where it was hit. It is cut into short lengths that shift by a smooth curve; each stays a true solid and
    /// flush with the next, so what is seen bent is bent for the physics too.
    /// </summary>
    public bool Bend(Piece p, float3 at, float3 dir, float d)
    {
        if (p.Cl is not { } c) return false; var a = Long(p); float lo = Ax(p.Geo.Min, a), hi = Ax(p.Geo.Max, a), L = hi - lo; var e = p.Geo.Max - p.Geo.Min; var thick = MathF.Max(Ax(e, (a + 1) % 3), Ax(e, (a + 2) % 3)); if (L < .8f || L < thick * 3) return false;
        dir -= Unit(a) * Ax(dir, a); if (dir.LengthSquared() < .04f) return false; dir = float3.Normalize(dir); d = MathF.Min(d, L * .2f);
        var s0 = Math.Clamp(Ax(at, a), lo + L * .12f, hi - L * .12f); var cuts = new List<float>(); foreach (var k in new[] { -.42f, -.2f, -.065f, .065f, .2f, .42f }) { var s = s0 + k * L * R(.85f, 1.15f); if (s > lo + L * .05f && s < hi - L * .05f) cuts.Add(s); }
        var cells = new List<(Poly, int)>(); Poly? rest = p.Geo; for (var i = 0; i < cuts.Count && rest != null; i++) { if (rest.Clip(Unit(a), cuts[i]) is { } g) cells.Add((g, i)); rest = rest.Clip(-Unit(a), -cuts[i]); } if (rest != null) cells.Add((rest, cuts.Count)); if (cells.Count < 3) return false;
        bool l0 = false, l1 = false; foreach (var b in p.Bonds) { var s = Ax(b.P, a); if (s < lo + L * .15f) l0 = true; if (s > hi - L * .15f) l1 = true; } if (!l0 && !l1) l0 = l1 = true;
        float W(float s) { var t = s < s0 ? (s0 - s) / (s0 - lo) : (s - s0) / (hi - s0); return (s < s0 ? l0 : l1) ? (1 - t) * (1 - t) * (1 + 2 * t) : 1 + .7f * t; }
        var at_ = new List<float> { lo }; at_.AddRange(cuts); at_.Add(hi); var w = at_.Select(W).ToArray();
        var res = Carve(p, cells, 1);
        foreach (var q in res)
        {
            float3 M(float3 v) { var s = Ax(v, a); var i = q.Seed; var t = Math.Clamp((s - at_[i]) / MathF.Max(1e-4f, at_[i + 1] - at_[i]), 0, 1); return v + dir * (d * (w[i] + (w[i + 1] - w[i]) * t)); }
            q.Geo = q.Geo.Map(M); if (q.Tris != null) for (var i = 0; i < q.Tris.Length; i++) q.Tris[i] = M(q.Tris[i]); if (q.HasHull) { q.Hull.Dispose(); q.HasHull = false; } q.Limit *= .8f; q.Axis = (sbyte)a; Upload(q);
        }
        foreach (var q in res) foreach (var b in q.Bonds.ToArray()) if (b.Other(q) is { } o && !res.Contains(o)) { if (Touch(q, o, true, out _, out _) <= 0) Break(b); }
        c.Reshape = true; MarkDirty(c); if (c.Static && c.Asm != null) c.Asm.StressDirty = true; return true;
    }

    /// <summary>A blast next to metal: the nearest plates burst open, those further off are pushed in, beams fold or part.</summary>
    bool BlastMetal(Cluster c, float3 l, float r, float power)
    {
        var near = c.P.Where(p => Tough(c, p)).Select(p => (p, d: p.Geo.Outside(l) / r)).Where(t => t.d < .85f).OrderBy(t => t.d).ToList(); if (near.Count == 0) return false; int rips = 0, bends = 0;
        foreach (var (p, d) in near)
        {
            if (p.Cl != c) continue; var i = (1 - d) * (1 - d) * power; var at = Near(p, l); var out_ = at - l; if (out_.LengthSquared() < .01f) out_ = RDir(); out_ = float3.Normalize(out_);
            if (Plate(p))
            {
                var n = Flat(p); if (float3.Dot(n, p.C - l) < 0) n = -n; var push = float3.Normalize(n + out_ * .5f);
                if (d < .32f && rips < 3) { rips++; Rip(c, p, at, push, r * .27f * MathF.Cbrt(power) * R(.85f, 1.15f) * (1 - d)); }
                else { Dent(c, at, push, MathF.Min(.32f, i * .34f), r * .3f); Wear(p, at, i); }
                if (p.Cl == c) foreach (var b in p.Bonds.ToArray()) { b.Health -= i * .55f * R(.5f, 1.4f); if (b.Health <= 0) Fray(b); }
            }
            else if (d < .2f && i > .5f) Snap(p, at, out_);
            else if (i > .08f && bends < 8) { bends++; if (!Bend(p, at, out_, i * .75f)) Dent(c, at, out_, i * .12f, .4f); if (p.Cl == c) Wear(p, at, i * .8f); }
        }
        return true;
    }
    static float3 Near(Piece p, float3 q) { for (var k = 0; k < 6; k++) foreach (var f in p.Geo.F) { var e = float3.Dot(f.N, q) - f.D; if (e > 0) q -= f.N * e; } return q; }

    /// <summary>A bar that has been bent too often parts, with torn ends.</summary>
    void Snap(Piece p, float3 at, float3 dir)
    {
        var bits = Shatter(p, at, 5, 1); if (bits.Count == 0) { foreach (var b in p.Bonds.ToArray()) Break(b); return; }
        var mid = bits.MinBy(q => float3.DistanceSquared(q.C, at))!; foreach (var b in mid.Bonds.ToArray()) Break(b);
        if (p.M is Mat.Steel or Mat.Rust or Mat.Hazard) foreach (var q in bits) if (q != mid) { Meshed(q); Refine(q, at, .4f, .08f); for (var i = 0; i < q.Tris!.Length; i++) { var k = 1 - float3.Distance(q.Tris[i], at) / .4f; if (k > 0) q.Tris[i] += dir * (.07f * k * k); } Upload(q); }
    }

    // ---- meshes that can be pushed about ----

    /// <summary>Give a plain solid its own triangles, so it can be dented.</summary>
    static void Meshed(Piece p)
    {
        if (p.Tris != null) return; var t = new List<float3>(); var g = new List<uint>();
        foreach (var f in p.Geo.F) for (var i = 2; i < f.P.Length; i++) { t.Add(f.P[0]); t.Add(f.P[i - 1]); t.Add(f.P[i]); g.Add((uint)p.M << 20 | (f.Inner ? 1u << 24 : 0)); }
        p.Tris = [.. t]; p.Tags = [.. g];
    }

    /// <summary>Split long edges near a point. Whether an edge is split depends on that edge alone, so neighbours always match.</summary>
    static void Refine(Piece p, float3 at, float r, float edge)
    {
        for (var pass = 0; pass < 4 && p.Tris!.Length < 3600; pass++)
        {
            var t = p.Tris; var o = new List<float3>(t.Length * 2); var g = p.Tags == null ? null : new List<uint>(t.Length); var any = false;
            bool Cut(float3 a, float3 b) { if (float3.DistanceSquared(a, b) < edge * edge) return false; var d = b - a; var k = Math.Clamp(float3.Dot(at - a, d) / d.LengthSquared(), 0, 1); return float3.DistanceSquared(a + d * k, at) < r * r; }
            for (var i = 0; i < t.Length; i += 3)
            {
                float3 a = t[i], b = t[i + 1], c = t[i + 2]; bool ab = Cut(a, b), bc = Cut(b, c), ca = Cut(c, a); void T(float3 x, float3 y, float3 z) { o.Add(x); o.Add(y); o.Add(z); g?.Add(p.Tags![i / 3]); }
                if (!ab && !bc && !ca) { T(a, b, c); continue; } any = true; float3 x = (a + b) * .5f, y = (b + c) * .5f, z = (c + a) * .5f;
                if (ab && bc && ca) { T(a, x, z); T(x, b, y); T(z, y, c); T(x, y, z); }
                else if (ab && bc) { T(x, b, y); T(a, x, y); T(a, y, c); } else if (bc && ca) { T(y, c, z); T(b, y, z); T(b, z, a); } else if (ca && ab) { T(z, a, x); T(c, z, x); T(c, x, b); }
                else if (ab) { T(a, x, c); T(x, b, c); } else if (bc) { T(b, y, a); T(y, c, a); } else { T(c, z, b); T(z, a, b); }
            }
            if (!any) return; p.Tris = [.. o]; if (g != null) p.Tags = [.. g];
        }
    }

    // ---- glass ----

    /// <summary>A small hard hit stars a pane: a hole, spokes, and rings of shards that mostly stay in the frame.</summary>
    void Star(Cluster c, Piece p, float3 at, float r, float drop)
    {
        var w = c.ToWorld(at); Fx.Glass(w, new(.12f), c.VelAt(w)); Fx.Say(Snd.Tinkle, w, .8f);
        if (p.Geo.Volume < .0025f || p.Bonds.Count == 0) { foreach (var b in p.Bonds.ToArray()) Break(b); return; }
        var n = Flat(p); var x = float3.Normalize(float3.Cross(n, MathF.Abs(n.Y) > .9f ? float3.UnitX : float3.UnitY)); var y = float3.Cross(n, x); at -= n * (float3.Dot(n, at) - float3.Dot(n, p.C)); var seeds = new List<float3>(); var id = new List<int>(); var spokes = Rng.Next(6, 9); var a0 = R(0, 6.28f);
        void Ring(int k, float q, int i0) { var o = R(0, .5f); for (var i = 0; i < k; i++) { var (s, co) = MathF.SinCos(a0 + (i + o + R(-.2f, .2f)) * MathF.Tau / k); var rr = q * R(.8f, 1.2f); var v = at + x * (co * rr) + y * (s * rr); if (p.Geo.Contains(v, .001f)) { seeds.Add(v); id.Add(i0); } } }
        seeds.Add(at); id.Add(0); Ring(spokes, r * 2.4f, 1); Ring(spokes, r * 6.5f, 2); Ring(spokes, r * 15, 3); Ring(5, r * 30, 4); if (seeds.Count < 3) { foreach (var b in p.Bonds.ToArray()) Break(b); return; }
        foreach (var q in Carve(p, p.Geo.Cells(seeds, new(1)), .7f)) { var k = id[q.Seed]; if (k == 0 || R() < (k == 1 ? drop * 2 : drop * .5f)) foreach (var b in q.Bonds.ToArray()) Break(b); else Wear(q, at, 1); }
    }

    // ---- seams ----

    static bool Tears(Piece p) => Brittle(p.M) || Stuff.Metal(p.M) && p.M != Mat.Ball && !p.Fuel && Plate(p);
    int _frays;
    /// <summary>
    /// Let a joint between two lumps of stone or wood part along a ragged line. Both sides are cut up near the seam and each bit
    /// goes with one side or the other, so the edges interlock and nothing shows where the seam was.
    /// </summary>
    void Fray(Bond b)
    {
        if (b.Broken) return; Piece p = b.A, q = b.B; float Room(Piece s) => s.Geo.Volume / Stuff.Of(s.M).MinVol;
        if (_frays <= 0 || Moving > 1800 || b.Area < .05f || !Tears(p) || !Tears(q) || p.Cl == null || p.Cl != q.Cl || Room(p) < 8 || Room(q) < 8) { Break(b); return; }
        using var prof = Prof.In("fray"); _frays--; var n = b.N; var e = MathF.Sqrt(b.Area); var x = float3.Normalize(float3.Cross(n, MathF.Abs(n.Y) > .9f ? float3.UnitX : float3.UnitY)); var y = float3.Cross(n, x); var seeds = new List<float3> { p.C, q.C }; var side = new List<bool> { true, false }; var want = Math.Clamp((int)(b.Area / .05f), 4, 11);
        for (var t = 0; t < want * 8 && seeds.Count < want + 2; t++) { var s = b.P + x * (R(-.9f, .9f) * e) + y * (R(-.9f, .9f) * e) + n * R(-.09f, .09f); if (!p.Geo.Contains(s) && !q.Geo.Contains(s) || seeds.Any(o => float3.DistanceSquared(o, s) < .012f)) continue; seeds.Add(s); side.Add(R() < .5f); }
        if (seeds.Count < 5) { Break(b); return; }
        var a = p.Geo.Cells(seeds, Grain(p)); var d = q.Geo.Cells(seeds, Grain(q)); if (a.Count < 2 || d.Count < 2) { Break(b); return; }
        var bits = Carve(p, a, 1); if (q.Cl == null) return; bits.AddRange(Carve(q, d, 1)); _stamp++; foreach (var s in bits) s.Stamp = _stamp;
        foreach (var s in bits) foreach (var k in s.Bonds.ToArray()) { var o = k.Other(s); if (o.Stamp != _stamp) continue; if (side[o.Seed] != side[s.Seed]) Break(k); else if (o.Seed == s.Seed) { k.Health = 1; k.Tens = Stuff.Of(s.M).Tension; k.Crush = Stuff.Of(s.M).Crush; } }
    }

    // ---- bullets ----

    // What a metre of each material takes out of a bullet, in J.
    static float Stops(Mat m) => m switch { Mat.Glass or Mat.Lamp => 6000, Mat.Leaf => 150, Mat.Wood => 7000, Mat.Plaster => 6500, Mat.Rubber => 3500, Mat.Sheet => 9000, Mat.Paint => 9000, Mat.Roof => 16000, Mat.Brick => 26000, Mat.Concrete => 45000, _ => 90000 };

    public void Shoot(float3 from, float3 d, bool rifle)
    {
        var e = rifle ? 3400f : 520f; var bore = rifle ? .017f : .013f; var o = from; var glance = false; float3 last = default;
        for (var hop = 0; hop < 6 && e > 120; hop++)
        {
            if (!Ray(o, d, 320, out var at, out var n, out var p, out var c)) return;
            if (c == null || p == null) { Fx.Puffs(at, Mat.Concrete, new(0, 1, 0), rifle ? 1.2f : .7f); Fx.Say(Snd.Stone, at, .35f, 1.5f); return; }
            var inside = hop > 0 && float3.DistanceSquared(at, last) < .0002f; var l = c.ToLocal(at); var iq = floatQuat.Conjugate(c.Pose.Q); var dl = float3.Transform(d, iq); var nl = inside ? -dl : Skin(p, l, dl); n = float3.Transform(nl, c.Pose.Q); var m = p.M; var cos = -float3.Dot(d, n);
            // Where it would come out again.
            var deep = 9f; foreach (var f in p.Geo.F) { var k = float3.Dot(f.N, dl); if (k > 1e-4f) deep = MathF.Min(deep, (f.D - float3.Dot(f.N, l)) / k); } deep = MathF.Max(.005f, deep); var left = e - deep * Stops(m); if (!rifle && m == Mat.Wood && deep > .07f) left = 0;
            OnHurt?.Invoke(p, p.Fuel ? MathF.Max(e, 950) : e * .5f, at); if (p.Cl == null) return;
            if (!inside) Fx.Say(Stuff.Metal(m) ? Snd.Metal : m == Mat.Wood ? Snd.Wood : m == Mat.Glass ? Snd.Tinkle : Snd.Stone, at, rifle ? .55f : .4f, 1.45f);
            var exit = l + dl * deep; var thin = left > 120;
            if (Stuff.Crumbles(m))
            {
                var amt = (rifle ? 1f : .27f) * m switch { Mat.Concrete => .55f, Mat.Brick => .95f, _ => 1.3f }; var sum = amt + WornAt(p, l, .22f); Fx.Puffs(at, m, n, rifle ? 1.3f : .7f); Fx.Chips(at, p, rifle ? 7 : 3, n * 2.5f);
                if (sum >= 1 && Bite(c, p, l, dl, nl, (rifle ? .15f : .105f) * (m == Mat.Concrete ? .9f : 1.15f))) { }
                else { Wear(p, l, amt); if (!inside) Mar(c, p, l, dl, nl, bore * R(2.4f, 3.6f)); Crack(p, MathF.Max(p.Crack, MathF.Min(.45f, p.Crack + amt * .1f))); }
            }
            else if (m == Mat.Wood)
            {
                var amt = rifle ? .42f : .16f; var sum = amt + WornAt(p, l, .25f); Fx.Chips(at, p, rifle ? 9 : 4, n * 3);
                if (sum >= 1 && p.Geo.Volume > Stuff.Of(m).MinVol * 4 && Bite(c, p, l, dl, nl, rifle ? .15f : .12f)) { }
                else { Wear(p, l, amt); if (!inside) Mar(c, p, l, dl, nl, bore * R(1.5f, 2)); Crack(p, MathF.Min(.8f, p.Crack + amt * .3f)); if (thin && p.Cl != null) { Mar(c, p, exit, dl, dl, bore * R(2.2f, 3.2f)); Fx.Chips(c.ToWorld(exit), p, 6, d * 4); } }
            }
            else if (m == Mat.Glass) { Star(c, p, l, rifle ? .034f : .022f, rifle ? .2f : .1f); }
            else if (m == Mat.Lamp) DamageAt(p, l, 500);
            else if (Stuff.Metal(m) && m != Mat.Ball)
            {
                Fx.Sparks(at + n * .03f, rifle ? 8 : 4); if (!inside) { Dent(c, l, dl, rifle ? .034f : .02f, rifle ? .13f : .10f); Mar(c, p, l, dl, nl, bore * (Plate(p) || c.Car != null ? 1.5f : 1.9f)); }
                if (Tough(c, p) && Plate(p)) { var amt = rifle ? .17f : .07f; if (amt + WornAt(p, l, .22f) >= 1) Rip(c, p, l, dl, rifle ? .24f : .18f); else Wear(p, l, amt); }
                if (cos < .3f && !glance) { glance = true; Fx.Say(Snd.Ricochet, at, .6f); d = float3.Normalize(d - n * (2 * float3.Dot(d, n)) + RDir() * .12f); o = at + n * .03f; Fx.Tracer(o, d, 40); e *= .45f; last = default; continue; }
            }
            else if (m == Mat.Rubber) { if (!inside) Mar(c, p, l, dl, nl, bore * 1.2f); } else Fx.Chips(at, p, 3, n * 2);
            if (!c.Static && !c.Dead) { Thaw(c, 20); c.Blown = _tick + 1; Bodies.AddImpulse(c.Body, d * MathF.Min(rifle ? 26 : 9, c.Mass * 5), at); Bodies.ActivateBody(c.Body); }
            e = left; if (e <= 120) break; last = c.ToWorld(l + dl * (deep + .004f)); o = last;
        }
    }

    /// <summary>A bite out of stone or wood that is smaller than a brick: real geometry, but the bits are only crumbs.</summary>
    bool Bite(Cluster c, Piece p, float3 at, float3 dir, float3 n, float r) { p.Worn?.RemoveAll(w => float3.Distance(w.At, at) < r * 1.6f); return Crater(c, new Blow(at, dir, n, r, Rng, 1.1f, .2f), m => Brittle(m) ? r : 0, .1f, true) > 0; }

    void Mar(Cluster c, Piece p, float3 at, float3 dir, float3 n, float r)
    {
        // The solid under a pressed panel is simpler than what is seen, so find the skin that is really drawn.
        if (p.Tris is { } t) { var best = .3f; var o = at - dir * .3f; var got = at; var gn = n; for (var i = 0; i < t.Length; i += 3) { float3 e1 = t[i + 1] - t[i], e2 = t[i + 2] - t[i], h = float3.Cross(dir, e2); var a = float3.Dot(e1, h); if (MathF.Abs(a) < 1e-9f) continue; var s = o - t[i]; var u = float3.Dot(s, h) / a; if (u is < 0 or > 1) continue; var q = float3.Cross(s, e1); var v = float3.Dot(dir, q) / a; if (v < 0 || u + v > 1) continue; var k = float3.Dot(e2, q) / a; if (MathF.Abs(k - .3f) < best) { best = MathF.Abs(k - .3f); got = o + dir * k; gn = float3.NormalizeOrZero(float3.Cross(e1, e2)); } } if (best < .3f) { at = got; if (gn.LengthSquared() > .5f) n = float3.Dot(gn, n) < 0 ? -gn : gn; } }
        var l = p.Marks ??= []; if (l.Count > 30) l.RemoveAt(0); l.Add(new Mark { P = at, N = n, D = dir, R = r, Seed = Rng.Next() }); Upload(p);
    }

    /// <summary>Draws a mark into the piece's mesh: a ragged ring of what is under the surface, sloping into a dark hole.</summary>
    static void Draw(Piece p, List<Vtx> l)
    {
        if (p.Marks == null) return; var id = (uint)p.Id | (uint)p.M << 20;
        foreach (var k in p.Marks)
        {
            var r = new Random(k.Seed); float Q(float a, float b) => a + (b - a) * (float)r.NextDouble(); var n = k.N; var x = float3.NormalizeOrZero(k.D - n * float3.Dot(k.D, n)); var lean = MathF.Sqrt(MathF.Max(0, 1 - MathF.Pow(float3.Dot(k.D, n), 2))); if (x.LengthSquared() < .5f) x = float3.Normalize(float3.Cross(n, MathF.Abs(n.Y) > .9f ? float3.UnitX : float3.UnitY));
            float sx = 1 + 1.3f * lean, sy = 1; var hole = .42f; uint rim = id | 1u << 24;
            if (p.M == Mat.Wood) { var g = GrainAxis(p); g -= n * float3.Dot(g, n); if (g.LengthSquared() > .2f) { x = float3.Normalize(g); sx = Q(2.4f, 3.6f); sy = .8f; hole = .5f; } } else if (Stuff.Metal(p.M)) { rim = id | 1u << 27; hole = .62f; } else if (p.M == Mat.Rubber) { rim = id | 1u << 26; hole = .9f; }
            var y = float3.Cross(n, x); const int s = 11; var o = new float3[s]; var i0 = new float3[s]; var on = new uint[s]; var inn = new uint[s];
            for (var i = 0; i < s; i++) { var (si, co) = MathF.SinCos(i * MathF.Tau / s); var w = k.R * Q(.72f, 1.3f); var v = x * (co * sx) + y * (si * sy); o[i] = k.P + v * w + n * .0012f; i0[i] = k.P + (x * co + y * si) * (k.R * hole * Q(.85f, 1.1f)) + n * .0016f; on[i] = Pack(float3.Normalize(n - v * .25f)); inn[i] = Pack(float3.Normalize(n - v * .9f)); }
            for (var i = 0; i < s; i++) { var j = (i + 1) % s; void V(float3 q, uint m, uint t) => l.Add(new Vtx { P = q, N = m, Id = t }); V(o[i], on[i], rim); V(o[j], on[j], rim); V(i0[j], inn[j], rim); V(o[i], on[i], rim); V(i0[j], inn[j], rim); V(i0[i], inn[i], rim); var u = id | 1u << 26; V(i0[i], Pack(n), u); V(i0[j], Pack(n), u); V(k.P + n * .0016f, Pack(n), u); }
        }
    }

    /// <summary>Cracks in glass show as thin bright lines where the shards meet.</summary>
    static void Lines(Piece p, List<Vtx> l, uint id)
    {
        foreach (var f in p.Geo.F)
        {
            if (f.Inner) continue; var c = float3.Zero; foreach (var v in f.P) c += v; c /= f.P.Length; float a = 0; for (var i = 2; i < f.P.Length; i++) a += float3.Cross(f.P[i - 1] - f.P[0], f.P[i] - f.P[0]).Length(); if (a < .0004f) continue;
            for (var i = 0; i < f.P.Length; i++)
            {
                float3 u = f.P[i], v = f.P[(i + 1) % f.P.Length], m = (u + v) * .5f; var cut = false; foreach (var g in p.Geo.F) if (g.Inner && MathF.Abs(float3.Dot(g.N, m) - g.D) < 1e-3f) { cut = true; break; } if (!cut) continue;
                var into = float3.Cross(f.N, float3.NormalizeOrZero(v - u)) * .0022f; if (float3.Dot(into, c - m) < 0) into = -into; var o = f.N * .0006f; var N = Pack(f.N); var t = id | 1u << 24; foreach (var q in new[] { u, v, v + into, u, v + into, u + into }) l.Add(new Vtx { P = q + o, N = N, Id = t });
            }
        }
    }
}
