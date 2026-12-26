using Brutal.Numerics;

namespace Knockdown;

public struct Face { public float3[] P; public float3 N; public float D; public bool Inner; }

/// <summary>A convex solid stored as flat polygons. Everything that can break is made of these, and breaking one cuts it into more.</summary>
public sealed class Poly
{
    public Face[] F;
    public float Volume; public float3 Center; public float Radius; public float3 Min, Max;

    public Poly(IEnumerable<Face> faces) { F = [.. faces]; Measure(); }

    void Measure()
    {
        var o = float3.Zero; var n = 0; Min = new(1e9f); Max = new(-1e9f);
        foreach (var f in F) foreach (var p in f.P) { o += p; n++; Min = float3.Min(Min, p); Max = float3.Max(Max, p); }
        if (n == 0) return;
        o /= n; float v = 0; var c = float3.Zero;
        foreach (var f in F)
            for (var i = 2; i < f.P.Length; i++)
            {
                float3 a = f.P[0] - o, b = f.P[i - 1] - o, d = f.P[i] - o; var t = float3.Dot(a, float3.Cross(b, d)) / 6;
                v += t; c += (a + b + d) * (t / 4);
            }
        Volume = MathF.Abs(v); Center = Volume > 1e-9f ? o + c / v : o;
        foreach (var f in F) foreach (var p in f.P) Radius = MathF.Max(Radius, float3.Distance(p, Center));
    }

    static Face Make(float3[] p, bool inner)
    {
        // Newell's method copes with the odd sliver edge that a simple cross product would not.
        var n = float3.Zero;
        for (var i = 0; i < p.Length; i++) { var a = p[i]; var b = p[(i + 1) % p.Length]; n += new float3((a.Y - b.Y) * (a.Z + b.Z), (a.Z - b.Z) * (a.X + b.X), (a.X - b.X) * (a.Y + b.Y)); }
        n = float3.NormalizeOrZero(n);
        var c = float3.Zero; foreach (var q in p) c += q;
        return new Face { P = p, N = n, D = float3.Dot(n, c / p.Length), Inner = inner };
    }

    public static Poly FromFaces(IEnumerable<float3[]> f) => new(f.Select(p => Make(p, false)));

    public static Poly Box(float3 min, float3 max)
    {
        float3 C(int i) => new((i & 1) != 0 ? max.X : min.X, (i & 2) != 0 ? max.Y : min.Y, (i & 4) != 0 ? max.Z : min.Z);
        int[][] q = [[1, 3, 7, 5], [0, 4, 6, 2], [2, 6, 7, 3], [0, 1, 5, 4], [4, 5, 7, 6], [0, 2, 3, 1]];
        return new(q.Select(f => Make([.. f.Select(C)], false)));
    }

    /// <summary>A flat outline pushed along an axis: car panels, roof slopes, pipes. The outline must be convex.</summary>
    public static Poly Prism(float3[] a, float3[] b)
    {
        var n = a.Length; var l = new List<Face> { Make(a, false), Make([.. b.Reverse()], false) };
        for (var i = 0; i < n; i++) { var j = (i + 1) % n; l.Add(Make([a[j], a[i], b[i], b[j]], false)); }
        var p = new Poly(l);
        // Wound inside out: turn every face over.
        if (float3.Dot(p.F[0].N, p.F[0].P[0] - p.Center) < 0) p = new(l.Select(f => Make([.. f.P.Reverse()], false)));
        return p;
    }

    public static Poly Cylinder(float3 a, float3 b, float ra, float rb, int sides)
    {
        var d = float3.Normalize(b - a); var x = float3.Normalize(float3.Cross(d, MathF.Abs(d.Y) > .9f ? float3.UnitX : float3.UnitY)); var y = float3.Cross(d, x);
        float3[] R(float3 c, float r) => [.. Enumerable.Range(0, sides).Select(i => { var (s, k) = MathF.SinCos((i + .5f) * MathF.Tau / sides); return c + (x * k + y * s) * r; })];
        return Prism(R(a, ra), R(b, rb));
    }

    public static Poly Ball(float3 c, float r, int rings = 6, int sides = 10)
    {
        var l = new List<Face>();
        float3 P(int i, int j) { var (s, k) = MathF.SinCos(MathF.PI * i / rings); var (a, b) = MathF.SinCos(MathF.Tau * (j % sides) / sides); return c + new float3(s * b, k, s * a) * r; }
        for (var i = 0; i < rings; i++) for (var j = 0; j < sides; j++)
                l.Add(Make(i == 0 ? [P(0, 0), P(1, j + 1), P(1, j)] : i == rings - 1 ? [P(i, j), P(i, j + 1), P(rings, 0)] : [P(i, j), P(i, j + 1), P(i + 1, j + 1), P(i + 1, j)], false));
        return new(l);
    }

    [ThreadStatic] static List<float3>? _cut; [ThreadStatic] static List<float3>? _tmp;

    /// <summary>The part of this solid where dot(n, x) is at most d. The new cut face is marked Inner. Null if nothing is left.</summary>
    public Poly? Clip(float3 n, float d)
    {
        const float eps = 1e-4f; float lo = 1e9f, hi = -1e9f;
        foreach (var f in F) foreach (var p in f.P) { var s = float3.Dot(n, p) - d; lo = MathF.Min(lo, s); hi = MathF.Max(hi, s); }
        if (hi <= eps) return this;
        if (lo >= -eps) return null;
        var cut = _cut ??= []; cut.Clear(); var tmp = _tmp ??= []; var res = new List<Face>(F.Length + 1);
        foreach (var f in F)
        {
            tmp.Clear(); var a = f.P[^1]; var sa = float3.Dot(n, a) - d;
            foreach (var b in f.P)
            {
                var sb = float3.Dot(n, b) - d;
                if (sa > eps && sb < -eps || sa < -eps && sb > eps) { var x = a + (b - a) * (sa / (sa - sb)); tmp.Add(x); cut.Add(x); }
                if (sb <= eps) { tmp.Add(b); if (sb >= -eps) cut.Add(b); }
                a = b; sa = sb;
            }
            for (var i = tmp.Count - 1; i >= 0 && tmp.Count > 2; i--) if (float3.DistanceSquared(tmp[i], tmp[(i + 1) % tmp.Count]) < 1e-9f) tmp.RemoveAt(i);
            if (tmp.Count > 2) { var g = f; g.P = [.. tmp]; res.Add(g); }
        }
        if (cut.Count > 2)
        {
            var c = float3.Zero; foreach (var p in cut) c += p; c /= cut.Count;
            var x = float3.Normalize(float3.Cross(n, MathF.Abs(n.Y) > .9f ? float3.UnitX : float3.UnitY)); var y = float3.Cross(n, x);
            var ang = cut.Select(p => (p, a: MathF.Atan2(float3.Dot(p - c, y), float3.Dot(p - c, x)))).OrderBy(t => t.a).Select(t => t.p).ToList();
            for (var i = ang.Count - 1; i >= 0 && ang.Count > 2; i--) if (float3.DistanceSquared(ang[i], ang[(i + 1) % ang.Count]) < 1e-7f) ang.RemoveAt(i);
            if (ang.Count > 2) res.Add(new Face { P = [.. ang], N = n, D = d, Inner = true });
        }
        if (res.Count < 4) return null;
        var r = new Poly(res);
        return r.Volume > 1e-6f ? r : null;
    }

    /// <summary>
    /// Break into the cells nearest each seed (a Voronoi diagram), the usual model for how brittle things crack.
    /// stretch makes cells long along an axis: under 1 on the grain axis gives wood its splinters.
    /// </summary>
    public List<Poly> Voronoi(IReadOnlyList<float3> seeds, float3 stretch) => [.. Cells(seeds, stretch).Select(c => c.Item1)];
    public List<(Poly, int)> Cells(IReadOnlyList<float3> seeds, float3 stretch)
    {
        var res = new List<(Poly, int)>(seeds.Count); var s2 = stretch * stretch; var order = new (float d, int j)[seeds.Count];
        for (var i = 0; i < seeds.Count; i++)
        {
            Poly? c = this; var a = seeds[i];
            for (var j = 0; j < seeds.Count; j++) { var e = (seeds[j] - a) * stretch; order[j] = (float3.Dot(e, e), j); }
            Array.Sort(order);
            foreach (var (dist, j) in order)
            {
                if (j == i || dist < 1e-10f) continue;
                var far = 0f; foreach (var f in c.F) foreach (var p in f.P) { var e = (p - a) * stretch; far = MathF.Max(far, float3.Dot(e, e)); }
                if (dist > 4 * far) break;
                var b = seeds[j]; var n = s2 * (b - a); var len = n.Length(); n /= len;
                c = c.Clip(n, (float3.Dot(s2 * b, b) - float3.Dot(s2 * a, a)) * .5f / len);
                if (c == null) break;
            }
            if (c != null) res.Add((c, i));
        }
        return res;
    }

    public bool Contains(float3 p, float slack = 0) { foreach (var f in F) if (float3.Dot(f.N, p) > f.D + slack) return false; return true; }

    /// <summary>How far a point is outside the solid, measured to the nearest face plane. Cheap and good enough for blast falloff.</summary>
    public float Outside(float3 p) { var m = -1e9f; foreach (var f in F) m = MathF.Max(m, float3.Dot(f.N, p) - f.D); return MathF.Max(0, m); }

    /// <summary>The same solid with every corner moved. The move has to keep each face flat.</summary>
    public Poly Map(Func<float3, float3> m) => new(F.Select(f => Make([.. f.P.Select(m)], f.Inner)));

    public Poly Transformed(floatQuat q, float3 t) => new(F.Select(f => { var g = f; g.P = [.. f.P.Select(p => float3.Transform(p, q) + t)]; g.N = float3.Transform(f.N, q); g.D = float3.Dot(g.N, g.P[0]); return g; }));

    /// <summary>Area where two solids sit flush against each other, with its centre and the direction from a to b.</summary>
    public static float Contact(Poly a, Poly b, out float3 at, out float3 n, float gap = .006f)
    {
        at = n = float3.Zero; float best = 0;
        foreach (var fa in a.F) foreach (var fb in b.F)
            {
                if (float3.Dot(fa.N, fb.N) > -.998f || MathF.Abs(fa.D + fb.D) > gap && MathF.Abs(float3.Dot(fa.N, fb.P[0]) - fa.D) > gap) continue;
                var poly = new List<float3>(fb.P); var next = new List<float3>();
                for (var i = 0; i < fa.P.Length && poly.Count > 2; i++)
                {
                    var p = fa.P[i]; var e = fa.P[(i + 1) % fa.P.Length] - p; var m = float3.Cross(e, fa.N); var l = m.Length(); if (l < 1e-6f) continue; m /= l;
                    next.Clear(); var q = poly[^1]; var sq = float3.Dot(m, q - p);
                    foreach (var r in poly) { var sr = float3.Dot(m, r - p); if (sq > 0 != sr > 0) next.Add(q + (r - q) * (sq / (sq - sr))); if (sr <= 0) next.Add(r); q = r; sq = sr; }
                    (poly, next) = (next, poly);
                }
                if (poly.Count < 3) continue;
                float area = 0; var c = float3.Zero;
                for (var i = 2; i < poly.Count; i++) { var t = float3.Cross(poly[i - 1] - poly[0], poly[i] - poly[0]).Length() * .5f; area += t; c += (poly[0] + poly[i - 1] + poly[i]) * (t / 3); }
                if (area > best) { best = area; at = c / area; n = fa.N; }
            }
        return best;
    }
}

public enum Mat : byte { Concrete, Brick, Plaster, Wood, Steel, Glass, Paint, Rubber, Roof, Leaf, Sheet, Dark, Lamp, Rust, Ball, Hazard }

/// <summary>How a material behaves. Strengths are in Pa, toughness is the energy in J that opening one square metre of crack takes.</summary>
public readonly record struct Stuff(float Density, float Tension, float Crush, float Tough, float Stiff, float Shard, float MinVol, float Friction)
{
    public static readonly Stuff[] All = new Stuff[16];
    static Stuff()
    {
        void S(Mat m, Stuff s) => All[(int)m] = s;
        S(Mat.Concrete, new(2300, 420e3f, 9e6f, 5200, 1f, .30f, .0035f, .7f));
        S(Mat.Brick, new(1800, 200e3f, 5e6f, 2600, .6f, .22f, .0022f, .75f));
        S(Mat.Plaster, new(900, 120e3f, 2e6f, 1100, .03f, .24f, .002f, .7f));
        S(Mat.Wood, new(550, 900e3f, 5e6f, 3600, .35f, .22f, .0008f, .55f));
        S(Mat.Steel, new(5200, 9e6f, 40e6f, 34000, 5f, .5f, .01f, .45f));
        S(Mat.Glass, new(2500, 300e3f, 5e6f, 150, .01f, .12f, .00002f, .35f));
        S(Mat.Paint, new(700, 3e6f, 20e6f, 26000, 2f, .4f, .004f, .4f));
        S(Mat.Rubber, new(500, 3e6f, 9e6f, 30000, .2f, .5f, .01f, .9f));
        S(Mat.Roof, new(1300, 160e3f, 3e6f, 1500, .5f, .22f, .0015f, .65f));
        S(Mat.Leaf, new(25, 400e3f, 4e5f, 500, .05f, .6f, .05f, .8f));
        S(Mat.Sheet, new(1600, 2e6f, 9e6f, 9000, .1f, .6f, .002f, .4f));
        S(Mat.Dark, new(700, 4e6f, 20e6f, 40000, 2f, .4f, .01f, .5f));
        S(Mat.Lamp, new(1500, 500e3f, 5e6f, 400, .5f, .1f, .0002f, .4f));
        S(Mat.Rust, new(3500, 5e6f, 20e6f, 15000, 3f, .4f, .01f, .5f));
        S(Mat.Ball, new(7000, 1e9f, 1e9f, 1e9f, 5f, 1f, 1e9f, .5f));
        S(Mat.Hazard, new(1200, 3e6f, 20e6f, 20000, 2f, .35f, .003f, .45f));
    }
    public static ref readonly Stuff Of(Mat m) => ref All[(int)m];
    public static bool Crumbles(Mat m) => m is Mat.Concrete or Mat.Brick or Mat.Plaster or Mat.Roof;
    public static bool Metal(Mat m) => m is Mat.Steel or Mat.Paint or Mat.Sheet or Mat.Dark or Mat.Rust or Mat.Ball or Mat.Hazard;
    public static bool Burns(Mat m) => m is Mat.Wood or Mat.Leaf;
}
