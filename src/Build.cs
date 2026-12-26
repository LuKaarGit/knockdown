using Brutal.JoltApi;
using Brutal.Numerics;

namespace Knockdown;

/// <summary>Puts the town together out of solids: each wall, slab, beam and pane is real, stands on what is under it and can be knocked out.</summary>
public sealed class Build(World w)
{
    readonly List<Piece> _ps = []; Assembly _a = new(); readonly Random _r = new(11);
    float R(float a, float b) => a + (b - a) * (float)_r.NextDouble();
    public static uint Rgb(int r, int g, int b) => (uint)(r | g << 8 | b << 16);
    static float3 F(float x, float y, float z) => new(x, y, z);

    void Begin(string name, float value, bool job = false) { _ps.Clear(); _a = new Assembly { Name = name, Value = value, Job = job }; }

    const float MF = 1.3f, RF = 1;   // joints: spare over their own load, and the least they hold as a share of the solid material
    Assembly End(float margin = 1.45f, float raw = .5f, bool loose = false, float spare = 2.2f)
    {
        foreach (var p in _ps) { _a.Volume += p.Geo.Volume; _a.Min = float3.Min(_a.Min, p.Geo.Min); _a.Max = float3.Max(_a.Max, p.Geo.Max); if (p.Geo.Min.Y < .02f) p.Anchor = true; }
        w.JoinAll(_ps, loose);
        // Anything that touches nothing on the way to the ground would hang in the air, so it starts as its own body.
        var c = w.AddCluster([.. _ps], new Pose { Q = floatQuat.Identity }, true)!; _a.Main = c; w.Assemblies.Add(_a); c.Reshape = true; w.MarkDirty(c); w.Settle();
        if (_a.Main != null) World.Engineer(_a.Main, margin * MF, raw * RF, spare); if (_a.Main != null && _a.Job) w.Storeys(_a, true); _a.Lost = 0;
        return _a;
    }

    void Whole(Poly p, Mat m, uint c, bool anchor = false) { if (w.AddPiece(p, m, c, _a) is { } q) { q.Anchor = anchor; _ps.Add(q); } }

    public void Put(string kit, float x, float y, float z, int quarter = 0, bool fuel = false, uint? tint = null, float s = 1)
    {
        var q = floatQuat.CreateFromAxisAngle(float3.UnitY, quarter * MathF.PI / 2); var t = F(x, y, z); float3 X(float3 v) => float3.Transform(v * s, q) + t;
        foreach (var p in Kit.Get(kit)) if (w.AddPiece(Poly.FromFaces(p.Hull.F.Select(f => f.P.Select(X).ToArray())), p.M, tint != null && p.M is not (Mat.Glass or Mat.Lamp) ? tint.Value : p.Color, _a, [.. p.Tris.Select(X)], p.Tags) is { } n) { n.Fuel = fuel; _ps.Add(n); }
    }
    int _out = 1;   // which way the wall being built faces

    void Frac(Poly p, Mat m, uint c, float cell)
    {
        var d = p.Max - p.Min; int N(float x) => Math.Max(1, (int)MathF.Round(x / cell)); var (nx, ny, nz) = (N(d.X), N(d.Y), N(d.Z)); if (nx * ny * nz == 1) { Whole(p, m, c); return; }
        var s = new List<float3>();
        for (var x = 0; x < nx; x++) for (var y = 0; y < ny; y++) for (var z = 0; z < nz; z++)
                { float J(int n) => n == 1 ? .5f : R(.12f, .88f); var q = p.Min + d * F((x + J(nx)) / nx, (y + J(ny)) / ny, (z + J(nz)) / nz); if (p.Contains(q)) s.Add(q); }
        if (s.Count < 2) { Whole(p, m, c); return; }
        foreach (var q in p.Voronoi(s, F(1, 1, 1)))
        {
            // The first cracks are hidden inside the wall, so their faces are real inner faces; the outer skin keeps its finish.
            Whole(q, m, c);
        }
    }
    void Block(float x0, float y0, float z0, float x1, float y1, float z1, Mat m, uint c, float cell = 0) { var p = Poly.Box(F(x0, y0, z0), F(x1, y1, z1)); if (cell <= 0) Whole(p, m, c); else Frac(p, m, c, cell); }

    readonly record struct Hole(float U0, float U1, float V0, float V1, int Fill);   // Fill: 0 open, 1 window, 2 door

    /// <summary>A wall along x (alongX) or z, with holes given in metres along and up. Windows get a frame and a real pane.</summary>
    void Wall(bool alongX, float u0, float u1, float at, float y0, float y1, float t, Mat m, uint c, float cell, uint trim, params Hole[] holes)
    {
        void B(float a, float b, float lo, float hi, float tt, Mat mm, uint cc, float ce) { if (b - a < .01f || hi - lo < .01f) return; var o = (t - tt) / 2; if (alongX) Block(a, lo, at + o, b, hi, at + o + tt, mm, cc, ce); else Block(at + o, lo, a, at + o + tt, hi, b, mm, cc, ce); }
        var cuts = new SortedSet<float> { u0, u1 }; foreach (var h in holes) { cuts.Add(u0 + h.U0); cuts.Add(u0 + h.U1); }
        var l = cuts.ToArray();
        for (var i = 0; i + 1 < l.Length; i++)
        {
            var mid = (l[i] + l[i + 1]) / 2 - u0; var y = y0; foreach (var h in holes.Where(h => h.U0 < mid && h.U1 > mid).OrderBy(h => h.V0)) { B(l[i], l[i + 1], y, y0 + h.V0, t, m, c, cell); y = y0 + h.V1; }
            B(l[i], l[i + 1], y, y1, t, m, c, cell);
        }
        foreach (var h in holes)
        {
            float a = u0 + h.U0, b = u0 + h.U1, lo = y0 + h.V0, hi = y0 + h.V1; const float f = .07f; if (h.Fill == 0) continue; if (h.Fill > 2) { var face = _out > 0 ? at + t : at; Put(h.Fill switch { 3 => "win", 4 => "win_wide", 5 => "win_plain", _ => "door" }, alongX ? (a + b) / 2 : face, lo, alongX ? face : (a + b) / 2, alongX ? (_out > 0 ? 0 : 2) : (_out > 0 ? 1 : 3)); continue; }
            B(a, a + f, lo, hi, .12f, Mat.Wood, trim, 0); B(b - f, b, lo, hi, .12f, Mat.Wood, trim, 0); B(a + f, b - f, hi - f, hi, .12f, Mat.Wood, trim, 0);
            if (h.Fill == 1)
            {
                B(a + f, b - f, lo, lo + f, .2f, Mat.Wood, trim, 0); var q = (a + b) / 2; if (b - a > 1.1f) { B(q - .03f, q + .03f, lo + f, hi - f, .08f, Mat.Wood, trim, 0); B(a + f, q - .03f, lo + f, hi - f, .02f, Mat.Glass, 0xFFFFFF, 0); B(q + .03f, b - f, lo + f, hi - f, .02f, Mat.Glass, 0xFFFFFF, 0); }
                else B(a + f, b - f, lo + f, hi - f, .02f, Mat.Glass, 0xFFFFFF, 0);
            }
            else B(a + f, b - f, lo, hi - f, .06f, Mat.Wood, Rgb(70, 96, 88), 0);
        }
    }

    static Hole Win(float at, float wide = 1.3f, float lo = .9f, float hi = 2.3f) => new(at - wide / 2, at + wide / 2, lo, hi, 1);
    static Hole Door(float at, float wide = 1.1f) => new(at - wide / 2, at + wide / 2, 0, 2.2f, 2);
    static Hole Gap(float at, float wide = 1.1f, float hi = 2.2f) => new(at - wide / 2, at + wide / 2, 0, hi, 0);

    void Gable(float x0, float x1, float z0, float z1, float y, float rise, Mat wall, uint wc, Mat roof, uint rc, float t, float cell, float over = .45f, params float[] supports)
    {
        float zm = (z0 + z1) / 2, half = zm - z0, s = rise / half, th = .16f; if (supports.Length == 0) supports = [x0, x1 - t];
        foreach (var x in supports) Frac(Poly.Prism([F(x, y, z0), F(x, y, z1), F(x, y + rise, zm)], [F(x + t, y, z0), F(x + t, y, z1), F(x + t, y + rise, zm)]), wall, wc, cell);
        foreach (var k in new[] { -1, 1 })
        {
            float3[] P(float x) => [F(x, y - over * s, zm + k * (half + over)), F(x, y + rise, zm), F(x, y + rise + th, zm), F(x, y - over * s + th, zm + k * (half + over))];
            Frac(Poly.Prism(P(x0 - over), P(x1 + over)), roof, rc, cell * 1.25f);
        }
    }

    // ---- buildings ----

    public Assembly Apartments(float x0, float z0)
    {
        Begin("Brick apartments", 420_000, true); const float W = 12, D = 9, t = .28f, H = 3f, s = .22f; float x1 = x0 + W, z1 = z0 + D; var brick = Rgb(158, 82, 62); var trim = Rgb(232, 226, 212); var conc = Rgb(168, 164, 156); var pl = Rgb(214, 206, 188);
        for (var f = 0; f < 3; f++)
        {
            var y = f * H; float a = y + s, b = y + H; Block(x0 - .06f, y, z0 - .06f, x1 + .06f, a, z1 + .06f, Mat.Concrete, conc, 1.45f);
            Hole[] front = f == 0 ? [K(2.6f, 4), new(6 - .55f, 6 + .55f, 0, 2.2f, 6), K(9.4f, 4)] : [K(2, 3), K(4.65f, 3), K(7.35f, 3), K(10, 3)]; Hole[] back = [K(2.2f, 5), K(5.2f, 5), K(9.8f, 5)]; static Hole K(float at, int k) { var q = k == 4 ? .9f : .65f; return new(at - q, at + q, .85f, 2.25f, k); }
            Wall(true, x0, x1, z1 - t, a, b, t, Mat.Brick, brick, .92f, trim, front); _out = -1; Wall(true, x0, x1, z0, a, b, t, Mat.Brick, brick, .92f, trim, back);
            Wall(false, z0 + t, z1 - t, x0, a, b, t, Mat.Brick, brick, .92f, trim, K(2.2f, 5), K(6.2f, 5)); _out = 1; Wall(false, z0 + t, z1 - t, x1 - t, a, b, t, Mat.Brick, brick, .92f, trim, K(2.2f, 3), K(6.2f, 3));
            if (f > 0) { Put("balcony", x0 + 6, y - .02f, z1 + .06f); for (var i = 0; i < 12; i++) Put("band", x0 + .5f + i, y - .27f, z1); for (var i = 0; i < 9; i++) Put("band", x1, y - .27f, z0 + .5f + i, 1); Put("escape", x0 + 7.4f, y + .1f, z0 - .06f, 2); }
            Put("wall_ac", x0, a + .3f, z0 + 4.4f, 3);
            Wall(false, z0 + t, z1 - t, x0 + 6 - .1f, a, b, .2f, Mat.Brick, brick, 1.1f, trim, Gap(4.2f, 1.2f)); Wall(true, x0 + t, x0 + 5.9f, z0 + 4.4f, a, b, .14f, Mat.Plaster, pl, 1.1f, trim, Gap(3.8f)); Wall(true, x0 + 6.1f, x1 - t, z0 + 4.4f, a, b, .14f, Mat.Plaster, pl, 1.1f, trim, Gap(1.8f));
        }
        for (var i = 0; i < 12; i++) Put("cornice", x0 + .5f + i, 3 * H - .5f, z1); for (var i = 0; i < 9; i++) Put("cornice", x1, 3 * H - .5f, z0 + .5f + i, 1); var top = 3 * H; Block(x0 - .06f, top, z0 - .06f, x1 + .06f, top + s, z1 + .06f, Mat.Concrete, conc, 1.45f);
        Gable(x0, x1, z0, z1, top + s, 2.6f, Mat.Brick, brick, Mat.Roof, Rgb(120, 62, 50), t, 1.0f, .5f, x0, x0 + 5.9f, x1 - t);
        return End(2.0f, .7f, false, 2.8f);
    }

    public Assembly Office(float x0, float z0)
    {
        Begin("Office block", 900_000, true); const float W = 13.6f, D = 10, H = 3.2f, s = .26f, c = .46f; float x1 = x0 + W, z1 = z0 + D; var conc = Rgb(186, 182, 174); var dark = Rgb(64, 70, 78); var pl = Rgb(205, 208, 206); var accent = Rgb(214, 120, 48);
        float[] gx = [x0, x0 + 4.38f, x0 + 8.76f, x1 - c]; float[] gz = [z0, z0 + 4.77f, z1 - c];
        for (var f = 0; f <= 5; f++)
        {
            var y = f * H; Block(x0 - .25f, y, z0 - .25f, x1 + .25f, y + s, z1 + .25f, Mat.Concrete, conc, 1.6f); if (f == 5) break; float a = y + s, b = y + H;
            foreach (var x in gx) foreach (var z in gz) Block(x, a, z, x + c, b, z + c, Mat.Concrete, conc, 1.0f);
            // Lift core: the stiff spine in the middle.
            float k0 = x0 + 5.6f, k1 = x0 + 8f, m0 = z0 + 1.6f, m1 = z0 + 4.2f; Wall(true, k0, k1, m0, a, b, .2f, Mat.Concrete, conc, 1.1f, dark); Wall(true, k0, k1, m1, a, b, .2f, Mat.Concrete, conc, 1.1f, dark, Gap(1.2f)); Wall(false, m0 + .2f, m1, k0, a, b, .2f, Mat.Concrete, conc, 1.1f, dark); Wall(false, m0 + .2f, m1, k1 - .2f, a, b, .2f, Mat.Concrete, conc, 1.1f, dark);
            void Glaze(bool ax, float u0, float u1, float at, bool door)
            {
                var n = Math.Max(1, (int)MathF.Round((u1 - u0) / 1.95f)); var q = (u1 - u0) / n; var sill = f == 0 ? .12f : .75f;
                void G(float a0, float b0, float lo, float hi, float tt, Mat m, uint col, float ce = 0) { if (ax) Block(a0, lo, at - tt / 2, b0, hi, at + tt / 2, m, col, ce); else Block(at - tt / 2, lo, a0, at + tt / 2, hi, b0, m, col, ce); }
                G(u0, u1, a, a + sill, .14f, f == 0 ? Mat.Concrete : Mat.Plaster, f == 0 ? dark : (f % 2 == 0 ? accent : pl), 1.6f); G(u0, u1, b - .1f, b, .1f, Mat.Sheet, dark);
                for (var i = 0; i < n; i++) { if (i > 0) G(u0 + i * q - .04f, u0 + i * q + .04f, a + sill, b - .1f, .1f, Mat.Sheet, dark); G(u0 + i * q + (i > 0 ? .04f : 0), u0 + (i + 1) * q - (i < n - 1 ? .04f : 0), a + sill, b - .1f, .025f, Mat.Glass, 0xFFFFFF); }
            }
            for (var i = 0; i < 3; i++) { Glaze(true, gx[i] + c, gx[i + 1], z1 - c / 2, i == 1); Glaze(true, gx[i] + c, gx[i + 1], z0 + c / 2, false); }
            for (var i = 0; i < 2; i++) { Glaze(false, gz[i] + c, gz[i + 1], x0 + c / 2, false); Glaze(false, gz[i] + c, gz[i + 1], x1 - c / 2, false); }
            Wall(true, x0 + c, k0, z0 + 4.95f, a, b, .12f, Mat.Plaster, pl, 1.3f, dark, Gap(2.4f));
        }
        var r = 5 * H + s; Wall(true, x0 - .25f, x1 + .25f, z1, r, r + .7f, .25f, Mat.Concrete, conc, 1.3f, dark); Wall(true, x0 - .25f, x1 + .25f, z0 - .25f, r, r + .7f, .25f, Mat.Concrete, conc, 1.3f, dark); Wall(false, z0, z1, x0 - .25f, r, r + .7f, .25f, Mat.Concrete, conc, 1.3f, dark); Wall(false, z0, z1, x1, r, r + .7f, .25f, Mat.Concrete, conc, 1.3f, dark);
        Put("ac", x0 + 2, r, z0 + 2.2f); Put("ac", x0 + 2, r, z0 + 4.4f); Put("ac", x0 + 10.6f, r, z0 + 6, 1); Put("vent", x0 + 4.4f, r, z0 + 7); Put("vent", x0 + 11.8f, r, z0 + 2.4f); Put("dish", x0 + 12.4f, r, z0 + 4.4f); Put("sign_office", x0 + W / 2, r + .7f, z1 + .13f); Block(x0 + 5, 2.75f, z1 + .25f, x0 + 8.6f, 2.95f, z1 + 1.7f, Mat.Sheet, accent); foreach (var q in new[] { x0 + 5.1f, x0 + 8.3f }) Block(q, 0, z1 + 1.4f, q + .16f, 2.75f, z1 + 1.56f, Mat.Steel, dark); Block(x0 + 5.6f, r, z0 + 1.6f, x0 + 8, r + 2.2f, z0 + 4.4f, Mat.Concrete, conc, 1.2f);
        return End(4.2f, 1.6f, false, 2.6f);
    }

    public Assembly Warehouse(float x0, float z0)
    {
        Begin("Warehouse", 260_000, true); const float W = 16, D = 12, H = 5.6f; float x1 = x0 + W, z1 = z0 + D; var steel = Rgb(168, 66, 44); var sheet = Rgb(120, 146, 156); var roof = Rgb(150, 152, 150); var conc = Rgb(160, 156, 148);
        Block(x0, 0, z0, x1, .14f, z1, Mat.Concrete, conc, 2.0f);
        float[] gx = [x0, x0 + 3.95f, x0 + 7.9f, x0 + 11.85f, x1 - .2f];
        foreach (var x in gx)
        {
            foreach (var z in new[] { z0, z1 - .24f }) { Block(x, .14f, z, x + .2f, 2.9f, z + .24f, Mat.Steel, steel); Block(x, 2.9f, z, x + .2f, H, z + .24f, Mat.Steel, steel); }
            for (var i = 0; i < 4; i++) Block(x, H, z0 + i * D / 4, x + .2f, H + .3f, z0 + (i + 1) * D / 4, Mat.Steel, steel);
            Block(x, H + .3f, z0 + D / 2 - .1f, x + .2f, H + 1.6f, z0 + D / 2 + .1f, Mat.Steel, steel); foreach (var q in new[] { .25f, .75f }) Block(x, H + .3f, z0 + D * q - .1f, x + .2f, H + .3f + .65f, z0 + D * q + .1f, Mat.Steel, steel);
        }
        // Purlins and roof sheets, stepped so every sheet rests on steel.
        for (var i = 0; i + 1 < gx.Length; i++)
        {
            float a = gx[i] + .2f, b = gx[i + 1];
            foreach (var z in new[] { z0, z1 - .14f }) { Block(a, H - .2f, z, b, H, z + .14f, Mat.Steel, steel); for (var k = 0; k < 2; k++) { float u0 = a + k * (b - a) / 2, u1 = a + (k + 1) * (b - a) / 2; if (z > z0 + 1 && i is 1 or 2) { if (z > z0 + 1) Block(u0, 3.9f, z + .04f, u1, H - .2f, z + .1f, Mat.Sheet, sheet); else foreach (var (l, h) in new[] { (.14f, 2.0f), (2.0f, 3.9f), (3.9f, H - .2f) }) Block(u0, l, z + .04f, u1, h, z + .1f, Mat.Sheet, sheet); } else foreach (var (l, h) in new[] { (.14f, 2.0f), (2.0f, 3.9f), (3.9f, H - .2f) }) Block(u0, l, z + .04f, u1, h, z + .1f, Mat.Sheet, sheet); } }
        }
        foreach (var x in new[] { x0 + .05f, x1 - .11f }) for (var i = 0; i < 6; i++) { float a = z0 + .24f + i * (D - .48f) / 6, b = z0 + .24f + (i + 1) * (D - .48f) / 6; foreach (var (l, h) in new[] { (.14f, 2.0f), (2.0f, 3.9f), (3.9f, H) }) Block(x, l, a, x + .06f, h, b, Mat.Sheet, i == 2 && l > 1.9f && l < 2.1f ? Rgb(200, 170, 80) : sheet); }
        foreach (var k in new[] { -1, 1 })
            for (var i = 0; i < 8; i++) for (var j = 0; j < 3; j++)
                {
                    float zm = (z0 + z1) / 2, a = x0 - .3f + i * (W + .6f) / 8, b = x0 - .3f + (i + 1) * (W + .6f) / 8, half = D / 2 + .4f, q0 = j * half / 3, q1 = (j + 1) * half / 3; float Y(float q) => H + 1.6f - q * 1.3f / (D / 2);
                    float3[] P(float x) => [F(x, Y(q0), zm + k * q0), F(x, Y(q1), zm + k * q1), F(x, Y(q1) + .06f, zm + k * q1), F(x, Y(q0) + .06f, zm + k * q0)]; Whole(Poly.Prism(P(a), P(b)), Mat.Sheet, i == 3 && j == 1 ? Rgb(176, 176, 168) : roof);
                }
        Put("sign_ware", x0 + W / 2, H + .05f, z0 + .04f, 2);
        return End(4f, 3f, true, 6f);
    }

    public Assembly Chimney(float x, float z)
    {
        Begin("Smokestack", 180_000, true); const int n = 9, rings = 27; const float h = .82f; var brick = Rgb(150, 74, 56);
        for (var i = 0; i < rings; i++)
        {
            float y0 = i * h, y1 = y0 + h, r0 = 1.65f - .75f * i / rings, r1 = 1.65f - .75f * (i + 1) / rings, t = .36f; var col = i >= rings - 2 ? Rgb(60, 56, 54) : i is >= 20 and < 23 ? Rgb(226, 220, 208) : i is >= 17 and < 20 ? Rgb(180, 48, 40) : brick;
            for (var j = 0; j < n; j++)
            {
                float3 P(float a, float r, float y) { var (s, c) = MathF.SinCos((a + (i & 1) * .5f) * MathF.Tau / n); return F(x + c * r, y, z + s * r); }
                Whole(Poly.Prism([P(j, r0 - t, y0), P(j, r0, y0), P(j + 1, r0, y0), P(j + 1, r0 - t, y0)], [P(j, r1 - t, y1), P(j, r1, y1), P(j + 1, r1, y1), P(j + 1, r1 - t, y1)]), Mat.Brick, col);
            }
        }
        return End(3.8f, .9f, false, 3.8f);
    }

    public Assembly WaterTower(float x, float z)
    {
        Begin("Water tower", 150_000, true); var rust = Rgb(126, 92, 72); var paint = Rgb(196, 214, 214); const float s = 1.9f, H = 9;
        foreach (var sx in new[] { -1, 1 }) foreach (var sz in new[] { -1, 1 })
                for (var i = 0; i < 3; i++) { float y0 = i * 3, y1 = y0 + 3, k0 = s - i * .16f, k1 = s - (i + 1) * .16f; float3[] Q(float k, float y) => [F(x + sx * k - .13f, y, z + sz * k - .13f), F(x + sx * k + .13f, y, z + sz * k - .13f), F(x + sx * k + .13f, y, z + sz * k + .13f), F(x + sx * k - .13f, y, z + sz * k + .13f)]; Whole(Poly.Prism(Q(k0, y0), Q(k1, y1)), Mat.Rust, rust); }
        for (var i = 1; i < 3; i++) { var k = s - i * .16f; var y = i * 3 - .08f; foreach (var d in new[] { -1, 1 }) { Block(x - k + .1f, y, z + d * k - .06f, x + k - .1f, y + .16f, z + d * k + .06f, Mat.Rust, rust); Block(x + d * k - .06f, y, z - k + .1f, x + d * k + .06f, y + .16f, z + k - .1f, Mat.Rust, rust); } }
        Block(x - 2, H, z - 2, x, H + .2f, z + 2, Mat.Rust, rust); Block(x, H, z - 2, x + 2, H + .2f, z + 2, Mat.Rust, rust);
        for (var j = 0; j < 12; j++)
        {
            float3 P(int a, float r, float y) { var (q, c) = MathF.SinCos(a * MathF.Tau / 12); return F(x + c * r, y, z + q * r); }
            foreach (var (l, h) in new[] { (H + .2f, H + 2f), (H + 2f, H + 3.8f) }) Whole(Poly.Prism([P(j, 1.92f, l), P(j, 2.05f, l), P(j + 1, 2.05f, l), P(j + 1, 1.92f, l)], [P(j, 1.92f, h), P(j, 2.05f, h), P(j + 1, 2.05f, h), P(j + 1, 1.92f, h)]), Mat.Paint, j is 2 or 3 or 4 && l > H + 1 ? Rgb(190, 64, 52) : paint);
            Whole(Poly.Prism([P(j, 2.2f, H + 3.8f), P(j + 1, 2.2f, H + 3.8f), F(x, H + 3.8f, z)], [P(j, .12f, H + 4.9f), P(j + 1, .12f, H + 4.9f), F(x, H + 4.9f, z)]), Mat.Paint, Rgb(150, 160, 162));
        }
        Block(x - 1.2f, H + .2f, z - 1.2f, x + 1.2f, H + 1.5f, z + 1.2f, Mat.Dark, Rgb(60, 80, 92));   // the weight of the water
        return End(1.5f, .3f, true);
    }

    public Assembly Station(float x0, float z0)
    {
        Begin("Gas station", 240_000, true); var white = Rgb(228, 226, 218); var red = Rgb(196, 46, 38); var grey = Rgb(120, 124, 128); var trim = Rgb(60, 66, 72);
        foreach (var x in new[] { x0 + 1, x0 + 8.4f }) foreach (var z in new[] { z0 + 1.2f, z0 + 5 }) { Block(x, 0, z, x + .3f, 2.2f, z + .3f, Mat.Steel, white); Block(x, 2.2f, z, x + .3f, 4.4f, z + .3f, Mat.Steel, white); }
        for (var i = 0; i < 5; i++) for (var j = 0; j < 3; j++) Block(x0 + i * 1.94f, 4.4f, z0 + j * 2.17f, x0 + (i + 1) * 1.94f, 4.62f, z0 + (j + 1) * 2.17f, Mat.Sheet, white);
        for (var i = 0; i < 5; i++) { Block(x0 + i * 1.94f, 4.62f, z0, x0 + (i + 1) * 1.94f, 5.15f, z0 + .1f, Mat.Paint, red); Block(x0 + i * 1.94f, 4.62f, z0 + 6.41f, x0 + (i + 1) * 1.94f, 5.15f, z0 + 6.51f, Mat.Paint, red); }
        for (var j = 0; j < 3; j++) { Block(x0, 4.62f, z0 + .1f + j * 2.1033f, x0 + .1f, 5.15f, z0 + .1f + (j + 1) * 2.1033f, Mat.Paint, red); Block(x0 + 9.6f, 4.62f, z0 + .1f + j * 2.1033f, x0 + 9.7f, 5.15f, z0 + .1f + (j + 1) * 2.1033f, Mat.Paint, red); }
        // Shop
        float a = x0 + 1, b = x0 + 9, c = z0 + 9, d = z0 + 14; Block(a, 0, c, b, .16f, d, Mat.Concrete, grey, 1.6f); Wall(true, a, b, c, .16f, 3.1f, .2f, Mat.Plaster, white, 1.0f, trim, new Hole(.5f, 2.9f, .4f, 2.4f, 1), Door(4), new Hole(5.1f, 7.5f, .4f, 2.4f, 1)); Wall(true, a, b, d - .2f, .16f, 3.1f, .2f, Mat.Brick, white, 1.0f, trim); Wall(false, c + .2f, d - .2f, a, .16f, 3.1f, .2f, Mat.Brick, white, 1.0f, trim, Win(2.3f)); Wall(false, c + .2f, d - .2f, b - .2f, .16f, 3.1f, .2f, Mat.Brick, white, 1.0f, trim);
        Block(a - .3f, 3.1f, c - .5f, b + .3f, 3.32f, d + .2f, Mat.Concrete, grey, 1.5f); Block(a, 3.32f, c - .5f, b, 3.95f, c - .35f, Mat.Paint, red);
        Put("sign_gas", x0 + 4.85f, 5.15f, z0 + .1f, 2); Put("awning", a + 1.7f, 2.45f, c, 2); Put("awning", b - 1.7f, 2.45f, c, 2); Put("ac", b - 1.6f, 3.32f, d - 1.4f); Put("vent", a + 2, 3.32f, d - 1.5f);
        for (var i = 0; i < 3; i++) Block(a + 1 + i * 2, .16f, c + 2.4f, a + 2.6f + i * 2, 1.7f, c + 2.9f, Mat.Wood, Rgb(150, 120, 84), 0);
        return End();
    }

    public Assembly Cabin(float x0, float z0)
    {
        Begin("Log cabin", 90_000, true); const float W = 7, D = 5.4f, t = .2f; float x1 = x0 + W, z1 = z0 + D; var log = Rgb(150, 104, 62); var log2 = Rgb(134, 90, 52); var trim = Rgb(226, 214, 190);
        for (var i = 0; i < 5; i++) for (var j = 0; j < 2; j++) Block(x0 + i * W / 5, 0, z0 + j * D / 2, x0 + (i + 1) * W / 5, .2f, z0 + (j + 1) * D / 2, Mat.Wood, log2);
        const float h = .27f; for (var k = 0; k < 10; k++)
        {
            float y = .2f + k * h, y1 = y + h, mid = (y + y1) / 2 - .2f; var c = k % 2 == 0 ? log : log2;
            void Run(bool ax, float u0, float u1, float at, params (float a, float b, float lo, float hi)[] gaps)
            {
                var u = u0; void Put(float a, float b) { var n = Math.Max(1, (int)MathF.Round((b - a) / 1.9f)); for (var i = 0; i < n; i++) { float p = a + (b - a) * i / n, q = a + (b - a) * (i + 1) / n; if (q - p < .02f) continue; if (ax) Block(p, y, at, q, y1, at + t, Mat.Wood, c); else Block(at, y, p, at + t, y1, q, Mat.Wood, c); } }
                foreach (var g in gaps) if (mid > g.lo && mid < g.hi) { Put(u, u0 + g.a); u = u0 + g.b; }
                Put(u, u1);
            }
            var e = k % 2 == 0 ? 0 : t;   // alternate which wall runs through at the corners, as logs do
            Run(true, x0 + t - e, x1 - t + e, z1 - t, (.9f, 2.1f, .8f, 1.9f), (3.1f, 4.1f, -1, 1.95f), (4.9f, 6.1f, .8f, 1.9f)); Run(true, x0 + t - e, x1 - t + e, z0, (2.6f, 4, .8f, 1.9f)); Run(false, z0 + e, z1 - e, x0, (1.8f, 3.2f, .8f, 1.9f)); Run(false, z0 + e, z1 - e, x1 - t, (1.8f, 3.2f, .8f, 1.9f));
        }
        var top = .2f + 10 * h; for (var i = 0; i < 7; i++) Block(x0 + i * 1f, top, z0, x0 + i * 1f + .2f, top + .2f, z1, Mat.Wood, log2);
        Block(x0 + 6.2f, top, z0, x0 + 7, top + .2f, z1, Mat.Wood, log2);
        float zm = (z0 + z1) / 2, y0 = top + .2f, rise = 1.7f; foreach (var x in new[] { x0, x0 + 3f, x1 - .2f }) Whole(Poly.Prism([F(x, y0, z0), F(x, y0, z1), F(x, y0 + rise, zm)], [F(x + .2f, y0, z0), F(x + .2f, y0, z1), F(x + .2f, y0 + rise, zm)]), Mat.Wood, log);
        foreach (var k in new[] { -1, 1 }) for (var i = 0; i < 8; i++) for (var j = 0; j < 2; j++)
                {
                    float hf = D / 2, ov = .5f, sl = rise / hf, a = x0 - .4f + i * (W + .8f) / 8, b = x0 - .4f + (i + 1) * (W + .8f) / 8, q0 = j * (hf + ov) / 2, q1 = (j + 1) * (hf + ov) / 2; float Y(float q) => y0 + rise - q * sl;
                    float3[] P(float x) => [F(x, Y(q0), zm + k * q0), F(x, Y(q1), zm + k * q1), F(x, Y(q1) + .09f, zm + k * q1), F(x, Y(q0) + .09f, zm + k * q0)]; Whole(Poly.Prism(P(a), P(b)), Mat.Wood, Rgb(96 + i % 3 * 8, 74 + i % 3 * 5, 58));
                }
        return End(3f, .9f, true, 4.5f);
    }

    public void Tree(float x, float z, float s)
    {
        Begin("Tree", 1500); var bark = Rgb(98, 74, 54); var y = 0f; var r = .19f * s; var p = F(x, 0, z);
        for (var i = 0; i < 4; i++) { var h = (i == 0 ? 1.1f : .95f) * s; var q = p + F(R(-.07f, .07f), h, R(-.07f, .07f)); Whole(Poly.Cylinder(p, q, r, r * .82f, 7), Mat.Wood, bark); p = q; r *= .82f; y += h; }
        var c = R(0, 1); uint Leaf() { var k = R(.85f, 1.12f); return Rgb((int)((74 + 70 * c) * k), (int)((112 - 12 * c) * k), (int)(42 * k)); }
        Whole(Poly.Ball(p + F(0, .35f * s, 0), 1.0f * s, 5, 8), Mat.Leaf, Leaf());
        for (var i = 0; i < 6; i++) { var (q, k) = MathF.SinCos(i * 1.047f + R(-.3f, .3f)); var a = p + F(k * .95f * s, R(-.75f, .15f) * s, q * .95f * s); Whole(Poly.Ball(a, R(.62f, .85f) * s, 5, 8), Mat.Leaf, Leaf()); }
        End(4, 1, true);
    }

    public void Lamp(float x, float z, float dx)
    {
        Begin("Street lamp", 2500); var g = Rgb(74, 82, 84); Whole(Poly.Cylinder(F(x, 0, z), F(x, .5f, z), .13f, .10f, 8), Mat.Dark, g); Whole(Poly.Cylinder(F(x, .5f, z), F(x, 2.6f, z), .07f, .06f, 8), Mat.Steel, g); Whole(Poly.Cylinder(F(x, 2.6f, z), F(x, 4.9f, z), .06f, .05f, 8), Mat.Steel, g);
        Block(x + MathF.Min(0, dx), 4.9f, z - .04f, x + MathF.Max(0, dx), 4.98f, z + .04f, Mat.Steel, g); Block(x + dx - .32f, 4.78f, z - .11f, x + dx + .32f, 4.9f, z + .11f, Mat.Lamp, Rgb(255, 236, 190)); End(6, .3f, true);
    }

    public void Fence(float x0, float z0, float x1, float z1)
    {
        Begin("Fence", 900); var n = (int)(MathF.Max(MathF.Abs(x1 - x0), MathF.Abs(z1 - z0)) / 1.8f); var ax = MathF.Abs(x1 - x0) > MathF.Abs(z1 - z0); var c = Rgb(214, 206, 190);
        for (var i = 0; i <= n; i++) { float x = x0 + (x1 - x0) * i / n, z = z0 + (z1 - z0) * i / n; Block(x - .05f, 0, z - .05f, x + .05f, 1.05f, z + .05f, Mat.Wood, c); if (i == n) break; float a = x + (x1 - x0) / n, b = z + (z1 - z0) / n; foreach (var y in new[] { .35f, .75f }) if (ax) Block(x + .05f, y, z - .02f, a - .05f, y + .13f, z + .02f, Mat.Wood, c); else Block(x - .02f, y, z + .05f, x + .02f, y + .13f, b - .05f, Mat.Wood, c); }
        End(5, .3f);
    }

    public void Sign(float x, float z)
    {
        Begin("Billboard", 9000); var g = Rgb(90, 94, 98); foreach (var k in new[] { -1.8f, 1.8f }) { Block(x + k - .1f, 0, z - .1f, x + k + .1f, 2.6f, z + .1f, Mat.Steel, g); }
        for (var i = 0; i < 4; i++) for (var j = 0; j < 2; j++) Block(x - 3 + i * 1.5f, 2.6f + j * 1.2f, z - .06f, x - 1.5f + i * 1.5f, 3.8f + j * 1.2f, z + .06f, Mat.Paint, Rgb(240, 200, 84)); foreach (var q in new[] { 2.52f, 5f }) Block(x - 3.08f, q, z - .1f, x + 3.08f, q + .08f, z + .1f, Mat.Dark, Rgb(40, 40, 42));
        Put("sign_sale", x, 2.68f, z + .115f); End(3, .15f, true);
    }

    // ---- loose things ----

    public Cluster? Loose(string name, float value, float3 at, float yaw, Action parts, bool loose = false)
    {
        Begin(name, value); parts(); foreach (var p in _ps) { p.Anchor = false; _a.Volume += p.Geo.Volume; } if (_ps.Count > 1) w.JoinAll(_ps, loose); w.Assemblies.Add(_a);
        var c = w.AddCluster([.. _ps], new Pose { P = at, Q = floatQuat.CreateFromAxisAngle(float3.UnitY, yaw) }, false); if (c != null) { _a.Main = c; w.Bodies.DeactivateBody(c.Body); } return c;
    }

    public void Barrel(float x, float y, float z) => Loose("Fuel barrel", 400, F(x, y, z), R(0, 6), () => { Put("barrel", 0, 0, 0, 0, true); });
    public void Tank(float x, float z) { Loose("Propane tank", 9000, F(x, 0, z), 0, () => { Whole(Poly.Cylinder(F(-1.5f, 1, 0), F(1.5f, 1, 0), .62f, .62f, 16), Mat.Hazard, Rgb(226, 226, 220)); _ps[^1].Fuel = true; foreach (var k in new[] { -1f, 1f }) Block(k - .1f, 0, -.4f, k + .1f, .46f, .4f, Mat.Dark, Rgb(80, 84, 88)); }, true); }
    public void Pump(float x, float z) => Loose("Fuel pump", 6000, F(x, 0, z), 0, () => { Put("pump", 0, 0, 0); _ps[^2].Fuel = true; });
    public void Crate(float x, float y, float z, float s, float yaw = 0) => Loose("Crate", 120, F(x, y, z), yaw, () =>
    {
        var c = Rgb(176, 132, 80); var d = Rgb(150, 108, 62); const float t = .05f;
        Block(0, 0, 0, s, t, s, Mat.Wood, d); Block(0, s - t, 0, s, s, s, Mat.Wood, d);
        for (var i = 0; i < 2; i++) { float a = t + i * (s - 2 * t) / 2, b = t + (i + 1) * (s - 2 * t) / 2; Block(0, a, 0, s, b, t, Mat.Wood, c); Block(0, a, s - t, s, b, s, Mat.Wood, c); Block(0, a, t, t, b, s - t, Mat.Wood, c); Block(s - t, a, t, s, b, s - t, Mat.Wood, c); }
    });
    public void Sofa(float x, float y, float z, float yaw, uint c) => Loose("Sofa", 700, F(x, y, z), yaw, () => { Block(-.95f, .1f, -.4f, .95f, .42f, .4f, Mat.Rubber, c); Block(-.95f, .42f, -.4f, .95f, .85f, -.18f, Mat.Rubber, c); foreach (var k in new[] { -.95f, .77f }) Block(k, .42f, -.18f, k + .18f, .62f, .4f, Mat.Rubber, c); });
    public void Table(float x, float y, float z, float yaw) => Loose("Table", 300, F(x, y, z), yaw, () => { var c = Rgb(140, 98, 60); Block(-.7f, .7f, -.4f, .7f, .76f, .4f, Mat.Wood, c); foreach (var i in new[] { -.66f, .58f }) foreach (var j in new[] { -.36f, .28f }) Block(i, 0, j, i + .08f, .7f, j + .08f, Mat.Wood, c); });
    public void Desk(float x, float y, float z, float yaw) => Loose("Desk", 900, F(x, y, z), yaw, () => { var c = Rgb(196, 190, 178); Block(-.8f, .7f, -.38f, .8f, .75f, .38f, Mat.Wood, c); Block(-.8f, 0, -.38f, -.74f, .7f, .38f, Mat.Wood, c); Block(.74f, 0, -.38f, .8f, .7f, .38f, Mat.Wood, c); Block(-.3f, .75f, -.2f, .3f, 1.15f, -.15f, Mat.Dark, Rgb(30, 32, 36)); });

    // ---- the town ----

    public static readonly float3 Spawn = new(-1.6f, .1f, 21);

    public void Town(List<Car> cars)
    {
        Apartments(-25, -19); Office(9.5f, -20.5f); Warehouse(12, 11.5f); Chimney(34, 17); WaterTower(-35, -14); Station(-22, 8.5f); Cabin(-42, 13);
        Pump(-19.5f, 11.8f); Pump(-17.1f, 11.8f); Pump(-14.7f, 11.8f); Tank(-9.6f, 20.5f); Tank(-9.6f, 22.4f); Sign(-9, 7.2f);
        foreach (var (x, z) in new[] { (-23.4f, 18.2f), (-22.8f, 18.7f), (-23.5f, 19f), (14.4f, 13.4f), (15.1f, 13.2f), (14.7f, 14f), (15.4f, 13.9f), (25.9f, 21.6f), (26.5f, 21.9f), (26.1f, 22.3f), (30.8f, 12.6f), (31.4f, 12.9f), (30.9f, 13.3f), (24.8f, -8.2f), (25.4f, -8.5f), (-31.6f, -16.4f), (-32.2f, -16.9f) }) Barrel(x, x is > 12 and < 28 && z > 11 ? .15f : 0, z);
        Barrel(14.9f, 1.06f, 13.6f);
        for (var i = 0; i < 4; i++) for (var j = 0; j < 3 - i / 2; j++) Crate(18.4f + i * 1.15f, .15f + j * 1.02f, 13 + (i & 1) * .3f, 1, R(-.06f, .06f));
        for (var i = 0; i < 3; i++) for (var j = 0; j < 2; j++) Crate(21 + i * 1.2f, .15f + j * 1.02f, 20.6f, 1, R(-.05f, .05f)); Crate(-36, 0, 19.4f, .8f, .4f); Crate(-35.1f, 0, 19.1f, .9f, .1f);
        for (var f = 0; f < 3; f++) { var y = f * 3 + .23f; Sofa(-22.6f, y, -17.8f, 0, World3(f)); Table(-22.6f, y, -15.7f, .1f); Sofa(-15.4f, y, -17.8f, 0, World3(f + 1)); Table(-15, y, -12.2f, 1.5f); Table(-21.8f, y, -12, .05f); }
        for (var f = 0; f < 5; f++) { var y = f * 3.2f + .27f; foreach (var (x, z) in new[] { (11.8f, -17.8f), (11.9f, -12.4f), (15.4f, -12.6f), (19.8f, -12.6f), (20, -17.6f) }) Desk(x + R(-.2f, .2f), y, z + R(-.2f, .2f), R(-.1f, .1f)); }
        Table(-38.6f, .21f, 15.4f, .2f); Sofa(-40.2f, .21f, 14, 0, Rgb(120, 60, 50));
        foreach (var (x, z, s) in new[] { (-29.5f, -9f, 1.15f), (-9.2f, -20f, 1.1f), (-8.6f, -10f, .95f), (-28.6f, -22.5f, 1.3f), (-42.5f, -8.6f, 1.2f), (-46f, 9f, 1.25f), (-30.5f, 22.5f, 1.1f), (-46.5f, 20f, 1.3f), (-30f, 11f, .95f), (8.6f, 26f, 1.1f), (29.5f, -22.5f, 1.2f), (43f, -9.5f, 1.05f), (43.5f, 9.8f, 1.2f), (42f, 25f, 1.3f), (-40f, -24f, 1.35f), (39.5f, -23f, 1.15f) }) Tree(x, z, s);
        foreach (var x in new[] { -36f, -14f, 14, 36 }) { Lamp(x, -6.1f, 1.1f); Lamp(x + 6, 6.1f, -1.1f); }
        Fence(-44, 10.4f, -29, 10.4f); Fence(-28.8f, 10.4f, -28.8f, 21.2f);
        void Car(float x, float z, float yaw, int kind, uint c) => cars.Add(Knockdown.Car.Make(w, this, kind, c, F(x, .02f, z), yaw));
        var q = MathF.PI / 2; Car(1.9f, 14, MathF.PI, 0, Rgb(206, 52, 36)); Car(-9.5f, 2.3f, q, 1, Rgb(224, 224, 218)); Car(11, -2.2f, -q, 0, Rgb(40, 92, 152)); Car(21, 2.4f, q, 2, Rgb(222, 164, 44)); Car(-24, -2.3f, -q, 0, Rgb(54, 122, 92));
        Car(28.5f, -11, 0, 0, Rgb(196, 198, 200)); Car(31.7f, -11.2f, 0, 1, Rgb(150, 42, 40)); Car(34.9f, -11, 0, 0, Rgb(34, 36, 42)); Car(38.1f, -11.1f, MathF.PI, 2, Rgb(90, 110, 130)); Car(-17, 13.8f, q, 0, Rgb(236, 128, 44)); Car(-37.5f, 21.4f, q, 2, Rgb(122, 70, 48));
        w.Physics.OptimizeBroadPhase(); w.Damage = 0; w.Broken = 0;
    }
    static uint World3(int i) => (i % 4) switch { 0 => Rgb(70, 96, 120), 1 => Rgb(150, 72, 56), 2 => Rgb(96, 110, 78), _ => Rgb(178, 150, 96) };

    /// <summary>Car bodywork, facing +z, wheels excluded. Kinds: 0 sedan, 1 van, 2 pickup.</summary>
    /// <summary>The skin over a wheel: a round opening with a rolled lip and a dark liner behind it.</summary>
    static void Arch(Piece p, float s, float zc, float t0, float t1)
    {
        var t = new List<float3>(); var g = new List<uint>(); void Tri(float3 a, float3 b, float3 c, float3 o, Mat m) { if (float3.Dot(float3.Cross(b - a, c - a), o) < 0) (b, c) = (c, b); t.Add(a); t.Add(b); t.Add(c); g.Add((uint)m << 20); } void Quad(float3 a, float3 b, float3 c, float3 d, float3 o, Mat m) { Tri(a, b, c, o, m); Tri(a, c, d, o, m); }
        const int n = 18; var side = F(s, 0, 0); float3 Low(int i, float x) { var (q, c) = MathF.SinCos(MathF.PI * i / n); return F(s * x, .35f + .43f * q, zc + .43f * c); } float3 Top(int i, float x) { var l = Low(i, x); return F(s * x, float.Lerp(t0, t1, (l.Z - zc + .43f) / .86f), l.Z); }
        for (var i = 0; i < n; i++)
        {
            for (var r = 0; r < 4; r++) Quad(float3.Lerp(Low(i, .9f), Top(i, .9f), r / 4f), float3.Lerp(Low(i + 1, .9f), Top(i + 1, .9f), r / 4f), float3.Lerp(Low(i + 1, .9f), Top(i + 1, .9f), (r + 1) / 4f), float3.Lerp(Low(i, .9f), Top(i, .9f), (r + 1) / 4f), side, Mat.Paint);
            var inn = F(0, .35f, zc) - Low(i, 0); Quad(Low(i, .9f), Low(i + 1, .9f), Low(i + 1, .85f), Low(i, .85f), inn, Mat.Paint); Quad(Low(i, .85f), Low(i + 1, .85f), Low(i + 1, .5f), Low(i, .5f), inn, Mat.Dark); Quad(Low(i, .5f), Low(i + 1, .5f), Top(i + 1, .5f), Top(i, .5f), side, Mat.Dark); Quad(Top(i, .9f), Top(i + 1, .9f), Top(i + 1, .6f), Top(i, .6f), F(0, 1, 0), Mat.Paint);
        }
        p.Tris = [.. t]; p.Tags = [.. g];
    }

    /// <summary>Presses flat panels into car-like curves: bowed flanks, rounded corners, a nose that narrows, a roof with a sweep.</summary>
    void Press(Piece p, float belt, float roof, float mid, float half)
    {
        if (p.M == Mat.Rubber) return; p.Tris ??= World.Tessellate(p.Geo); static float S(float v, float a, float b) { v = Math.Clamp((v - a) / (b - a), 0, 1); return v * v * (3 - 2 * v); }
        for (var i = 0; i < p.Tris.Length; i++)
        {
            var v = p.Tris[i]; var az = MathF.Abs(v.Z); var y = (MathF.Min(v.Y, belt) - .64f) / .34f; var side = v.X / .9f;
            v.X *= (1.02f - .055f * y * y) * (1 - .10f * S(az, 1.15f, 2.2f)); if (v.Y > .25f) v.Z -= MathF.Sign(v.Z) * .20f * MathF.Pow(MathF.Min(1, MathF.Abs(side)), 3) * S(az, 1.7f, 2.05f); v.Z += MathF.Sign(v.Z) * .05f * (1 - y * y * .6f) * S(az, 1.95f, 2.1f);
            if (v.Y > belt + .02f) { var u = (v.Z - mid) / half; v.Y += .07f * (1 - u * u) * (v.Y - belt) / (roof - belt); } p.Tris[i] = v;
        }
        w.Upload(p);
    }

    public List<Piece> CarParts(int kind, uint col, out Assembly asm, out List<Piece> wheels)
    {
        Begin(kind switch { 0 => "Sedan", 1 => "Van", _ => "Pickup" }, 24_000); var dark = Rgb(34, 36, 40); var glass = 0xFFFFFFu; var seat = Rgb(58, 54, 52);
        float roofY = kind == 1 ? 1.86f : kind == 2 ? 1.62f : 1.43f, rear = kind == 1 ? -1.98f : kind == 2 ? -.42f : -.98f, belt = kind == 0 ? .88f : .98f, front = kind == 1 ? .62f : .28f, cowl = kind == 1 ? 1.25f : .95f;
        Poly Side(float xa, float xb, params (float z, float y)[] o) => Poly.Prism([.. o.Select(p => F(xa, p.y, p.z))], [.. o.Select(p => F(xb, p.y, p.z))]);
        // A panel with a crown: a curved cross-section swept from one end of the car to the other.
        Poly Crown(float z0, float y0, float w0, float z1, float y1, float w1, float th, float arch)
        {
            float3[] S(float z, float y, float hw) { float[] u = [-1, -.8f, -.42f, 0, .42f, .8f, 1]; return [.. u.Select(k => F(k * hw, y + arch * (1 - k * k * (.6f + .4f * k * k)), z)), F(hw * .96f, y - th, z), F(-hw * .96f, y - th, z)]; }
            return Poly.Prism(S(z0, y0, w0), S(z1, y1, w1));
        }
        Block(-.6f, .22f, -2, .6f, .4f, 2, Mat.Dark, dark); var core = _ps[^1]; Block(-.45f, .4f, 1.0f, .45f, .74f, 1.9f, Mat.Dark, Rgb(70, 72, 76)); Block(-.4f, .4f, -1.9f, .4f, .56f, -1.35f, Mat.Dark, Rgb(110, 60, 40)); _ps[^1].Fuel = true;
        foreach (var s in new[] { -1f, 1f })
        {
            float a = s * .62f, b = s * .9f, d = s * .82f;
            foreach (var z in new[] { 1.35f, -1.35f })
            {
                var top = z > 0 ? (kind == 1 ? .92f : .84f) : belt - .02f; Whole(Side(a, b, (z - .43f, .70f), (z + .43f, .70f), (z + .43f, z > 0 ? top - .05f : top), (z - .43f, z > 0 ? top + .02f : top)), Mat.Paint, col); Arch(_ps[^1], s, z, z > 0 ? top + .02f : top, z > 0 ? top - .05f : top);
            }
            Whole(Side(a, s * .885f, (1.78f, .3f), (2.02f, .3f), (2.02f, .72f), (1.78f, .78f)), Mat.Paint, col); Whole(Side(a, s * .885f, (-2.06f, .3f), (-1.78f, .3f), (-1.78f, belt - .02f), (-2.06f, belt - .05f)), Mat.Paint, col);
            Whole(Side(d, b, (-.02f, .3f), (.92f, .3f), (.92f, belt - .02f), (-.02f, belt)), Mat.Paint, col); Whole(Side(d, b, (-.92f, .3f), (-.04f, .3f), (-.04f, belt), (-.92f, belt)), Mat.Paint, col); Block(MathF.Min(s * .6f, s * .92f), .22f, -.92f, MathF.Max(s * .6f, s * .92f), .3f, .92f, Mat.Dark, dark);
            // Pillars lean in towards the roof.
            float3 Lo(float z) => F(s * .87f, belt, z); float3 Hi(float z) => F(s * .68f, roofY - .03f, z);
            Poly Bar(float zl, float zh, float th) { var u = F(-s * .07f, 0, 0); return Poly.Prism([Lo(zl - th), Lo(zl + th), Lo(zl + th) + u, Lo(zl - th) + u], [Hi(zh - th), Hi(zh + th), Hi(zh + th) + u, Hi(zh - th) + u]); }
            Poly Pane(float l0, float l1, float h0, float h1) { var u = F(-s * .02f, 0, 0); return Poly.Prism([Lo(l0), Lo(l1), Hi(h1), Hi(h0)], [Lo(l0) + u, Lo(l1) + u, Hi(h1) + u, Hi(h0) + u]); }
            var back = kind == 1 ? -1.98f : kind == 2 ? -.5f : -1.62f; Whole(Bar(cowl - .06f, front, .045f), Mat.Paint, col); Whole(Bar(back + .06f, rear + .05f, .06f), Mat.Paint, col);
            if (kind == 2) Whole(Pane(back + .12f, cowl - .11f, rear + .11f, front - .045f), Mat.Glass, glass);
            else { Whole(Bar(-.03f, -.1f, .04f), Mat.Paint, dark); Whole(Pane(.01f, cowl - .11f, -.06f, front - .045f), Mat.Glass, glass); if (kind == 0) Whole(Pane(back + .12f, -.07f, rear + .11f, -.14f), Mat.Glass, glass); else Whole(Pane(back + .12f, -.07f, rear + .11f, -.14f), Mat.Paint, col); }
            Block(MathF.Min(s * .52f, s * .86f), .54f, 2.02f, MathF.Max(s * .52f, s * .86f), .70f, 2.12f, Mat.Lamp, Rgb(255, 248, 226)); Block(MathF.Min(s * .52f, s * .86f), .62f, -2.13f, MathF.Max(s * .52f, s * .86f), .80f, -2.06f, Mat.Lamp, Rgb(220, 24, 16));
            Block(s > 0 ? .9f : -1.04f, belt - .02f, .72f, s > 0 ? 1.04f : -.9f, belt + .12f, .82f, Mat.Dark, dark);
            Block(s > 0 ? .1f : -.6f, .42f, .0f, s > 0 ? .6f : -.1f, .62f, .5f, Mat.Rubber, seat); Block(s > 0 ? .1f : -.6f, .62f, -.12f, s > 0 ? .6f : -.1f, 1.12f, .04f, Mat.Rubber, seat);
        }
        Whole(Crown(cowl, belt - .01f, .87f, 2.04f, .73f, .82f, .05f, .035f), Mat.Paint, col); Whole(Crown(rear, roofY, .69f, front, roofY, .69f, .05f, .05f), Mat.Paint, col);
        Block(-.52f, .54f, 2.02f, .52f, .70f, 2.09f, Mat.Dark, Rgb(20, 21, 23));
        Poly Bumper(float z, float k) { float3[] S(float y) => [F(-.9f, y, z), F(-.82f, y, z + k * .13f), F(-.4f, y, z + k * .2f), F(.4f, y, z + k * .2f), F(.82f, y, z + k * .13f), F(.9f, y, z)]; return Poly.Prism(S(.26f), S(.53f)); }
        Whole(Bumper(2.03f, 1), kind == 2 ? Mat.Dark : Mat.Paint, kind == 2 ? Rgb(150, 152, 154) : col); Whole(Bumper(-2.07f, -1), kind == 2 ? Mat.Dark : Mat.Paint, kind == 2 ? Rgb(150, 152, 154) : col);
        Poly Screen(float zl, float zh, float wl, float wh, float th) => Poly.Prism([F(-wl, belt, zl), F(wl, belt, zl), F(wh, roofY - .03f, zh), F(-wh, roofY - .03f, zh)], [F(-wl, belt, zl + th), F(wl, belt, zl + th), F(wh, roofY - .03f, zh + th), F(-wh, roofY - .03f, zh + th)]);
        Whole(Screen(cowl, front + .02f, .80f, .62f, .02f), Mat.Glass, glass); Block(-.6f, .66f, .62f, .6f, .84f, .9f, Mat.Dark, dark);
        if (kind == 0) { Whole(Screen(-1.6f, rear - .02f, .80f, .62f, -.02f), Mat.Glass, glass); Whole(Crown(-2.08f, belt - .04f, .84f, -1.6f, belt - .005f, .87f, .05f, .03f), Mat.Paint, col); Block(-.6f, .42f, -.95f, .6f, .62f, -.45f, Mat.Rubber, seat); Block(-.6f, .62f, -1.1f, .6f, 1.05f, -.95f, Mat.Rubber, seat); Block(-.52f, .54f, -2.12f, .52f, .82f, -2.06f, Mat.Paint, col); }
        if (kind == 1) { Block(-.80f, .5f, -2.1f, .80f, belt, -2.02f, Mat.Paint, col); Whole(Screen(-2.02f, -2.0f, .78f, .64f, -.02f), Mat.Glass, glass); Block(-.55f, .42f, -1.7f, .1f, .95f, -1.1f, Mat.Wood, Rgb(170, 128, 80)); }
        if (kind == 2) { Whole(Screen(-.52f, rear - .02f, .80f, .62f, -.02f), Mat.Glass, glass); Block(-.62f, .56f, -2.04f, .62f, .62f, -.6f, Mat.Dark, dark); Block(-.82f, .54f, -2.12f, .82f, belt - .02f, -2.06f, Mat.Paint, col); Block(-.85f, .4f, -.62f, .85f, belt, -.55f, Mat.Paint, col); Block(-.5f, .62f, -1.5f, 0, 1.05f, -1, Mat.Wood, Rgb(170, 128, 80)); }
        foreach (var s in new[] { -1f, 1f }) foreach (var z in kind == 2 ? new[] { .16f } : [.14f, -.74f]) Block(s > 0 ? .895f : -.935f, belt - .17f, z, s > 0 ? .935f : -.895f, belt - .13f, z + .17f, Mat.Dark, dark);
        foreach (var p in _ps) Press(p, belt, roofY, (front + rear) / 2, (front - rear) / 2 + .15f);
        foreach (var p in _ps) { p.Anchor = false; _a.Volume += p.Geo.Volume; } asm = _a; var body = new List<Piece>(_ps); body.Remove(core); body.Insert(0, core); w.JoinAll(body, true); w.Assemblies.Add(_a);
        _ps.Clear(); for (var i = 0; i < 4; i++) { Put("wheel", 0, 0, 0); } wheels = [.. _ps]; foreach (var p in wheels) p.Home = false; _ps.Clear();
        return body;
    }
}
