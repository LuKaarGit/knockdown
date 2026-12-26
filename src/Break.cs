using Brutal.Numerics;

namespace Knockdown;

// How things give way: holes that are the shape of the hit, not of the panel it landed on, and supports that can only hold so much.
public sealed partial class World
{
    static bool Brittle(Mat m) => Stuff.Crumbles(m) || m == Mat.Wood;
    int _craters;   // how many this step; a landing building can ask for hundreds

    /// <summary>
    /// Knock a ragged hole into whatever is around a point. One set of cracks runs through every lump in reach, across the
    /// seams between them, so the hole follows the hit. Bits inside the radius come loose, the rest stays as strong as it was.
    /// </summary>
    public int Crater(Cluster c, in Blow blow, Func<Mat, float> size, float clump = .25f, bool fine = false)
    {
        var bl = blow; var at = bl.At; var far = bl.Reach * 1.05f;
        using var prof = Prof.In("crater");
        if (c.Dead || PieceCount > MaxPieces - 5000) return 0;
        var hit = new List<Piece>(); var trim = new List<Piece>(); float r = 0;
        foreach (var p in c.P)
        {
            var s = size(p.M); if (s <= 0) continue; var w = p.M == Mat.Wood ? s * 2 : s * far; if (float3.Distance(p.C, at) > w + p.Geo.Radius || p.Geo.Outside(at) > w * .95f) continue;
            if (Brittle(p.M) && p.Geo.Volume > Stuff.Of(p.M).MinVol * (fine ? 1 : 3)) { hit.Add(p); r = MathF.Max(r, s); } else if (!fine && bl.D(p.C, GrainAxis(p)) < s * 1.05f && (Brittle(p.M) || p.M is Mat.Glass or Mat.Lamp or Mat.Leaf)) trim.Add(p);
        }
        if (hit.Count == 0) return 0;
        // Small bits near the middle, larger ones towards the rim, and a ring beyond it that shapes the broken edge.
        var seeds = new List<float3>(); var small = fine ? r * .42f : Math.Clamp(r * (!c.Static ? .32f : Moving > 1200 ? .27f : .2f), .11f, .8f); var big = MathF.Max(small, r * .62f); var max = fine ? 34 : !c.Static ? 40 : Moving > 3000 ? 60 : Moving > 1200 ? 90 : 150; var wide = r * MathF.Max(1.5f, far * 1.25f);
        for (int miss = 0, n = 0; miss < 90 && seeds.Count < max && n < 5000; n++)
        {
            var p = hit[Rng.Next(hit.Count)]; var lo = float3.Max(p.Geo.Min, at - new float3(wide)); var hi = float3.Min(p.Geo.Max, at + new float3(wide)); if (lo.X > hi.X || lo.Y > hi.Y || lo.Z > hi.Z) continue;
            var q = lo + (hi - lo) * new float3(R(), R(), R()); var d = bl.D(q, GrainAxis(p)); if (d > r * 1.5f || !p.Geo.Contains(q)) continue;
            var gap = float.Lerp(small, big, Math.Clamp((d / r - .35f) / .9f, 0, 1)) * R(.75f, 1.2f); var ok = true; foreach (var s in seeds) if (float3.DistanceSquared(s, q) < gap * gap) { ok = false; break; }
            if (ok) { seeds.Add(q); miss = 0; } else miss++;
        }
        if (seeds.Count < 3) return 0;
        var rag = new float[seeds.Count]; for (var i = 0; i < rag.Length; i++) rag[i] = R(.74f, 1.16f); float Rag(int s, float3 g) => bl.D(seeds[s], g) / rag[s];
        var cells = new List<(Poly, int)>[hit.Count]; Parallel.For(0, hit.Count, i => cells[i] = hit[i].Geo.Cells(seeds, Grain(hit[i])));
        var loose = new List<Piece>(); var near = new List<Piece>();
        for (var i = 0; i < hit.Count; i++)
        {
            var p = hit[i]; var s = size(p.M); var g = GrainAxis(p); if (p.Cl != c || cells[i].Count == 0) continue;
            if (cells[i].Count == 1) { p.Seed = cells[i][0].Item2; if (Rag(p.Seed, g) < s) loose.Add(p); else near.Add(p); continue; }
            foreach (var q in Carve(p, cells[i], 1)) if (Rag(q.Seed, g) < s) loose.Add(q); else near.Add(q);
        }
        foreach (var q in near) { var d = bl.D(q.C, GrainAxis(q)) / r; if (d < 1.7f) Crack(q, MathF.Max(q.Crack, .75f * (1.7f - d))); }
        // A splinter left hanging on by a corner goes with the rest.
        for (var pass = 0; pass < 2; pass++)
        {
            _stamp++; foreach (var q in loose) q.Stamp = _stamp;
            for (var i = near.Count - 1; i >= 0; i--) { var q = near[i]; if (q.Anchor || bl.D(q.C, GrainAxis(q)) > r * 1.6f) continue; float held = 0; foreach (var b in q.Bonds) if (b.Other(q).Stamp != _stamp) held += b.Area; if (held > .32f * MathF.Pow(q.Geo.Volume, .667f)) continue; loose.Add(q); near.RemoveAt(i); }
        }
        _stamp++; foreach (var q in loose) q.Stamp = _stamp; var gone = loose.Count;
        foreach (var q in loose) for (var j = q.Bonds.Count - 1; j >= 0; j--)
            {
                if (j >= q.Bonds.Count) continue; var b = q.Bonds[j]; var o = b.Other(q);
                if (o.Stamp == _stamp && (o.Seed == q.Seed || q.Id < o.Id && R() < clump)) continue; Break(b);
            }
        foreach (var p in trim) { if (p.Cl != c) continue; if (p.M is Mat.Glass or Mat.Lamp) DamageAt(p, p.C, 500); else foreach (var b in p.Bonds.ToArray()) Break(b); }
        // Broken stone never fits back where it came from. Without a little lost off every side the bits lock together and the hole stays plugged.
        foreach (var q in loose) if (q.Cl != null && q.Tris == null && q.Geo.Volume > 2e-5f) { var m = q.C; q.Geo = q.Geo.Map(v => m + (v - m) * .93f); if (q.HasHull) { q.Hull.Dispose(); q.HasHull = false; } Upload(q); }
        // Only the finest crumbs become dust and chips. Everything larger stays in the world for good.
        var few = Stuff.Of(hit[0].M).MinVol * Crumb;
        foreach (var q in loose) if (q.Geo.Volume < few && q.Cl != null) { var w = c.ToWorld(q.C); Fx.Chips(w, q, 2, c.V); Lose(q); RemovePiece(q); }
        if (Trace) Console.WriteLine($"    crater {c.Asm?.Name} r {r:F2} at {at} hit {hit.Count} seeds {seeds.Count} loose {gone} near {near.Count}");
        if (gone > 0) { var w = c.ToWorld(at); Fx.Dust(w, hit[0].M, MathF.Min(3, .5f + r * .9f), c.V * .2f); if (c.Static && c.Asm != null) c.Asm.StressDirty = true; }
        return gone;
    }

    /// <summary>Swap a lump for the cells it was cut into. Glue to the neighbours passes to whichever cells touch them.</summary>
    List<Piece> Carve(Piece p, List<(Poly g, int s)> cells, float keep)
    {
        using var prof = Prof.In("carve");
        var res = new List<Piece>(cells.Count); var c = p.Cl!; var g = p.Geo; var near = p.Bonds.Where(b => !b.Broken).ToArray(); var home = p.Home; var axis = p.M == Mat.Wood && p.Axis < 0 ? (sbyte)Long(p) : p.Axis; var from = p.From != 0 ? p.From : ++_serial;
        foreach (var (cell, seed) in cells)
        {
            if (cell.Volume < Stuff.Of(p.M).MinVol * .12f) continue;
            float3[]? tris = null; uint[]? tags = null; if (p.Tris != null && cell.Volume > g.Volume * .02f) CutMesh(p, cell, out tris, out tags);
            if (AddPiece(cell, p.M, p.Color, p.Asm, tris, tags) is not { } q) continue;
            q.Soot = p.Soot; q.Heat = p.Heat; q.Burn = p.Burn; q.Home = home; q.Cl = c; q.Fuel = p.Fuel; q.Anchor = p.Anchor && cell.Min.Y <= g.Min.Y + .02f; q.Seed = seed; q.Prop = p.Prop; q.Limit = p.Limit; q.T = p.T; q.Axis = axis; q.From = from; q.Burnt = p.Burnt == null ? null : [.. p.Burnt]; q.Worn = p.Worn?.Where(w => cell.Contains(w.At, .15f)).ToList(); if (q.Worn is { Count: 0 }) q.Worn = null;
            if (p.Marks != null) foreach (var k in p.Marks) if (cell.Contains(k.P, .012f)) (q.Marks ??= []).Add(k); if (q.Marks != null || q.Burnt != null || q.Worn != null && q.M == Mat.Glass) Upload(q);
            var arm = q.C - p.C; q.U = p.U + System.Numerics.Vector3.Cross(p.T, new(arm.X, arm.Y, arm.Z)); Gpu[q.Id].Soot = q.Soot; Gpu[q.Id].Body = (uint)c.Slot; Crack(q, p.Crack); c.P.Add(q); res.Add(q);
        }
        static bool Apart(Poly a, Poly b, float e) => a.Min.X > b.Max.X + e || b.Min.X > a.Max.X + e || a.Min.Y > b.Max.Y + e || b.Min.Y > a.Max.Y + e || a.Min.Z > b.Max.Z + e || b.Min.Z > a.Max.Z + e;
        for (var i = 0; i < res.Count; i++) for (var j = i + 1; j < res.Count; j++) { if (Apart(res[i].Geo, res[j].Geo, .003f)) continue; var a = Poly.Contact(res[i].Geo, res[j].Geo, out var x, out var nn, .002f); if (a > 2e-5f) Join(res[i], res[j], a, x, nn, keep); }
        foreach (var b in near)
        {
            var o = b.Other(p); var got = false;
            foreach (var q in res) { if (Apart(q.Geo, o.Geo, .01f)) continue; var a = Poly.Contact(q.Geo, o.Geo, out var x, out var nn); if (a > 2e-5f) { var k = Join(q, o, a, x, nn, b.Health * (keep >= 1 ? 1 : .8f))!; k.Tens = b.Tens; k.Crush = b.Crush; got = true; } }
            // Fittings that only overlap the wall hang on to a bit they still reach. Out of reach means no glue, or they would float.
            if (!got) foreach (var q in res.OrderBy(r => float3.DistanceSquared(r.C, b.P))) { var a = Touch(q, o, true, out var x, out var nn); if (a <= 0) continue; Join(q, o, MathF.Min(a, b.Area * .5f), x, nn, b.Health * .8f); break; }
        }
        c.P.Remove(p); if (c.Core == p) c.Core = res.FirstOrDefault(); p.Home = false; FreePiece(p); c.Reshape = true; MarkDirty(c); if (c.Static && c.Asm != null) c.Asm.StressDirty = true;
        return res;
    }

    int _serial;
    public void Crack(Piece p, float v) { p.Crack = Math.Clamp(v, 0, 1); ref var g = ref Gpu[p.Id].Color; g = g & 0x03FFFFFF | (uint)(p.Crack * 63) << 26; }

    // ---- supports ----

    /// <summary>
    /// The books for every storey: the weight above a level against what the supports crossing it can still hold. The load leans
    /// towards the side it hangs over, so losing one side overloads what is left there. This is quick, so a building whose
    /// supports are mostly gone starts to go at once instead of waiting for the slower joint-by-joint sums.
    /// </summary>
    public float Storeys(Assembly a, bool design = false)
    {
        const float step = .4f; if (a.Main is not { Static: true, Dead: false } c) return 0; var top = c.P.Max(p => p.Geo.Max.Y); var n = (int)(top / step) + 1; var worst = 0f; List<Bond>? cut = null;
        if (design) a.Carries = new bool[n]; if (a.Carries.Length == 0) return 0; n = Math.Min(n, a.Carries.Length);
        // Weight and leaning moment above each level, summed from the roof down.
        Span<float> w = stackalloc float[n + 1], mx = stackalloc float[n + 1], mz = stackalloc float[n + 1]; w.Clear(); mx.Clear(); mz.Clear();
        foreach (var p in c.P) { var k = Math.Clamp((int)MathF.Floor((p.C.Y - .2f) / step), -1, n - 1); if (k < 0) continue; w[k] += p.Mass; mx[k] += p.Mass * p.C.X; mz[k] += p.Mass * p.C.Z; }
        for (var k = n - 2; k >= 0; k--) { w[k] += w[k + 1]; mx[k] += mx[k + 1]; mz[k] += mz[k + 1]; }
        var props = new List<Piece>[n]; foreach (var p in c.P) if (p.Prop && p.Limit > 0) for (var k = Math.Max(0, (int)MathF.Ceiling((p.Geo.Min.Y - .2f) / step)); k < n && k * step + .2f < p.Geo.Max.Y; k++) (props[k] ??= []).Add(p);
        for (var k = 0; k < n; k++)
        {
            if (w[k] < 200 || !design && !a.Carries[k]) continue; var y = k * step + .2f; var W = w[k] * 9.81f; float C = 0, cx = 0, cz = 0; var l = props[k];
            static float Hold(Piece p) => p.Limit * (1 - .35f * p.Crack) * p.Geo.Volume / (p.Geo.Max.Y - p.Geo.Min.Y);
            if (l != null) foreach (var p in l) { var h = Hold(p); C += h; cx += h * p.C.X; cz += h * p.C.Z; }
            if (design) { a.Carries[k] = C > W * 1.15f; continue; }
            if (C < W * .02f) { worst = 99; foreach (var p in c.P) if (p.C.Y > y) foreach (var b in p.Bonds) if (b.Other(p).C.Y <= y) (cut ??= []).Add(b); continue; }
            cx /= C; cz /= C; float xx = C * .3f, zz = C * .3f, xz = 0; foreach (var p in l!) { var h = Hold(p); float dx = p.C.X - cx, dz = p.C.Z - cz; xx += h * dx * dx; zz += h * dz * dz; xz += h * dx * dz; }
            float ex = mx[k] * 9.81f - W * cx, ez = mz[k] * 9.81f - W * cz, det = MathF.Max(1e-3f, xx * zz - xz * xz), u = (ex * zz - ez * xz) / det, v = (ez * xx - ex * xz) / det;
            foreach (var p in l) { var s = W / C + u * (p.C.X - cx) + v * (p.C.Z - cz); worst = MathF.Max(worst, s); if (s <= 1) continue; if (!(p.Strain > 1 && a.Over.Contains(p))) a.Over.Add(p); p.Strain = MathF.Max(p.Strain, s); }
        }
        if (cut != null) foreach (var b in cut) Fray(b); a.Book = worst; return worst;
    }

    /// <summary>Walls and columns that carry more than they can crack first, then crush. How far over they are sets how long they last.</summary>
    void Supports()
    {
        foreach (var a in Assemblies)
        {
            if (a.LoadDirty && a.Job) { a.LoadDirty = false; Storeys(a); }
            if (a.Over.Count == 0) continue; var any = false;
            for (var i = a.Over.Count - 1; i >= 0; i--)
            {
                var p = a.Over[i]; if (p.Cl is not { Static: true } || p.Strain <= 1) { a.Over.RemoveAt(i); continue; }
                var was = p.Crack; Crack(p, was + Dt * Math.Clamp(.35f + (p.Strain - 1) * 1.6f, .35f, 5)); var w = p.C;
                if ((int)(was * 5) != (int)(p.Crack * 5) && R() < .5f) { Fx.Dust(w, p.M, .35f, default); if (Stuff.Crumbles(p.M)) Fx.Chips(w, p, 2, default); if (R() < .3f) Fx.Say(Snd.Creak, w, .5f); }
                if (p.Crack < 1) continue;
                if (Trace) Console.WriteLine($"    crush {a.Name} {p.M} at {p.C.X:F1},{p.C.Y:F1},{p.C.Z:F1} strain {p.Strain:F1} book {a.Book:F1} limit {p.Limit:F0}");
                a.Over.RemoveAt(i); Crushed++; any = true; Fx.Dust(w, p.M, .9f, default); if (R() < .4f) Fx.Say(p.M == Mat.Wood ? Snd.Wood : Stuff.Metal(p.M) ? Snd.Metal : Snd.Stone, w, .8f, .8f);
                var bits = Tears(p) && p.Geo.Volume > Stuff.Of(p.M).MinVol * 6 ? Shatter(p, p.C, Moving > 2500 ? 4 : 7, .1f) : []; if (bits.Count == 0) bits = [p];
                foreach (var q in bits) foreach (var b in q.Bonds.ToArray()) Break(b);
            }
            if (any) a.StressDirty = true;
        }
    }
    /// <summary>
    /// A section that has come down lands on its lowest walls with many times its own weight. Those that cannot take it are
    /// crushed, the floors above drop again, and so the building folds up instead of coming to rest in one piece.
    /// </summary>
    void Slams()
    {
        Span<float> wide = stackalloc float[80], high = stackalloc float[80];
        for (var i = _awake.Count - 1; i >= 0; i--)
        {
            var c = _awake[i]; if (c.Static || c.Dead || c.Car != null || c.P.Count < 30 || !c.Active) continue; var up = float3.Transform(float3.UnitY, c.Pose.Q); var flat = up.Y < .6f; if (flat) up = float3.UnitY; var ax = float3.Transform(up, floatQuat.Conjugate(c.Pose.Q));
            c.Load += (float3.Dot(c.V - c.Was + new float3(0, 9.81f * Dt, 0), up) / (9.81f * Dt) - c.Load) * .3f; c.Was = c.V; if (c.Hold > 0) c.Hold--; if (c.Hold > 0 || c.Age < 6 || c.Load < (c.Age % 40 == 0 ? .8f : 1.5f)) continue;
            const float step = .5f; var lo = c.P.Min(p => p.Geo.Min.Y); var n = Math.Min(80, (int)((c.P.Max(p => p.Geo.Max.Y) - lo) / step) + 1); var w = wide[..n]; var h = high[..n]; w.Clear(); h.Clear();
            foreach (var p in c.P)
            {
                w[Math.Clamp((int)((p.C.Y - lo) / step), 0, n - 1)] += p.Mass; if (!p.Prop || p.Limit <= 0) continue; var hold = p.Limit * p.Geo.Volume / (p.Geo.Max.Y - p.Geo.Min.Y) * (1 - .35f * p.Crack);
                for (var k = Math.Max(0, (int)MathF.Ceiling((p.Geo.Min.Y - lo) / step)); k < n && lo + k * step < p.Geo.Max.Y; k++) h[k] += hold;
            }
            for (var k = n - 2; k >= 0; k--) w[k] += w[k + 1];
            // The lowest storey that is over its limit goes, all of it; what is above gets its turn when it lands.
            float at = -1, over = 0;
            // Fallen on its side, there are no walls under it, only floors on edge: whatever hits first breaks up.
            if (flat) { if (c.Load > 1.7f) { lo = c.P.Min(p => float3.Dot(p.C, ax) - p.Geo.Radius * .6f); at = lo + .3f; over = c.Load / 1.7f; } } else for (var k = 0; k < n && at < 0; k++) if (h[k] > 0 && w[k] > 1500 && w[k] * 9.81f * c.Load > h[k]) { at = lo + k * step; over = w[k] * 9.81f * c.Load / h[k]; }
            if (at < 0) continue; c.Hold = 10; if (Trace) Console.WriteLine($"    slam {c.Asm?.Name} {c.P.Count} parts load {c.Load:F1} g, level {at:F1}, over {over:F1}, v {c.V.Y:F1}"); var many = Moving > 2600;
            foreach (var p in c.P.ToArray())
            {
                if (p.Cl != c) continue; if (flat ? float3.Dot(p.C, ax) > at + 2.4f : p.Geo.Max.Y < at - .3f || p.Geo.Min.Y > at + 2.1f) { if (flat && R() < .06f) foreach (var b in p.Bonds.ToArray()) Break(b); continue; }
                if (!p.Prop) { foreach (var b in p.Bonds.ToArray()) if (R() < (p.M == Mat.Concrete ? .45f : .3f)) Break(b); continue; }
                if (R() > .55f + (over - 1) * .5f) continue; Crushed++; var x = c.ToWorld(p.C); if (R() < .3f) Fx.Dust(x, p.M, 1.4f, c.V * .3f); if (R() < .08f) Fx.Say(Snd.Crash, x, .8f, .9f);
                var bits = Tears(p) && p.Geo.Volume > Stuff.Of(p.M).MinVol * 8 ? Shatter(p, p.C, many ? 3 : 5, .1f) : []; if (bits.Count == 0) bits = [p];
                foreach (var q in bits) { foreach (var b in q.Bonds.ToArray()) Break(b); }
            }
        }
    }

    public int Crushed; public static bool Trace = Environment.GetEnvironmentVariable("TRACE") != null;

    // Whether anything at all is within a few centimetres of one of its corners.
    bool Touches(Cluster c)
    {
        foreach (var p in c.P) foreach (var f in p.Geo.F) foreach (var x in f.P) { var d = float3.NormalizeOrZero(x - p.C); if (Ray(c.ToWorld(x + d * .004f), float3.Transform(d, c.Pose.Q), .05f, out _, out _, out _, out var o, LMove) && o != c) return true; if (Ray(c.ToWorld(x + d * .004f), new(0, -1, 0), .06f, out _, out _, out _, out o, LMove) && o != c) return true; }
        return false;
    }

    /// <summary>For the checks: parts that stand without touching anything on the way to the ground, and sleeping bodies with nothing under them.</summary>
    public (int still, float mass, int bodies) Floating()
    {
        var n = 0; float m = 0;
        foreach (var c in Clusters)
        {
            if (!c.Static || c.Dead) continue; _stamp++; foreach (var s in c.P) if (s.Anchor && s.Geo.Min.Y < .1f) { s.Stamp = _stamp; _walk.Push(s); }
            while (_walk.TryPop(out var p)) foreach (var b in p.Bonds) { var o = b.Other(p); if (o.Stamp == _stamp || o.Cl != c || Touch(p, o, true, out _, out _) <= 0) continue; o.Stamp = _stamp; _walk.Push(o); }
            foreach (var p in c.P) if (p.Stamp != _stamp) { n++; m += p.Mass; }
        }
        var before = Clusters.Where(c => !c.Static && !c.Dead && !c.Active).Select(c => (c, y: c.WCom.Y, free: !Touches(c))).ToList(); foreach (var (c, _, _) in before) { Thaw(c); Bodies.ActivateBody(c.Body); }
        for (var i = 0; i < 60; i++) Step(); var air = before.Where(t => t.free && !t.c.Dead && t.c.WCom.Y < t.y - .2f).ToList(); foreach (var (c, y, _) in air) Console.WriteLine($"    was asleep: {c.P[0].Asm?.Name} {c.P[0].M} x{c.P.Count} {c.Mass:F0} kg, {y:F1} to {c.WCom.Y:F1} m, small {c.Small}, age {c.Age}"); return (n, m, air.Count);
    }
}
