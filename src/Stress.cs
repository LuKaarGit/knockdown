using System.Numerics;
using Brutal.Numerics;

namespace Knockdown;

public sealed class StressResult { public List<Bond> Fail = []; public Piece[] P = []; public Vector3[] U = [], T = []; public float[] Strain = []; public bool Rough; public int Its; public float Worst; public double Ms; }

public sealed partial class World
{
    // What still stands is checked as a real frame: every lump can shift and turn, every glued face is a stiff spring, and
    // gravity pulls on all of it. Solving that (conjugate gradients on six unknowns per lump) gives the tension, crushing,
    // shear and bending in each joint. Joints past their limit give way, the load moves on, and the building comes down by itself.
    // A browser page has one thread, so there it works on the frame for a few milliseconds of every step instead of beside it.
    
#if ONE_THREAD
    const bool Alone = true;
#else
    const bool Alone = false;
#endif
    double _slice;
    void Stress()
    {
        _slice = 4;
        foreach (var a in Assemblies)
        {
            if (a.Slice is { } sl) { var from = System.Diagnostics.Stopwatch.GetTimestamp(); while (_slice > 0 && a.Slice != null) { if (!sl.Iterate(8)) { a.Solve = Task.FromResult(sl.Finish()); a.Slice = null; } _slice -= System.Diagnostics.Stopwatch.GetElapsedTime(from).TotalMilliseconds; from = System.Diagnostics.Stopwatch.GetTimestamp(); } }
            if (a.Solve is { IsCompleted: true } t)
            {
                a.Solve = null; if (t.IsFaulted) { Console.WriteLine(t.Exception); continue; }
                var r = t.Result; a.SolveIts = r.Its; a.Worst = r.Worst; a.SolveMs = r.Ms; for (var i = 0; i < r.P.Length; i++) { r.P[i].U = r.U[i]; r.P[i].T = r.T[i]; }
                if (r.Rough && ++a.Rough < 5) { a.StressDirty = true; goto again; }   // not settled yet: carry on from here before judging anything
                a.Rough = 0; a.Over.Clear(); for (var i = 0; i < r.P.Length; i++) { var p = r.P[i]; p.Strain = r.Strain[i]; if (p.Strain > 1 && p.Cl == a.Main) a.Over.Add(p); } a.LoadDirty = true;
                if (r.Fail.Count > 0) a.StressDirty = true;   // something was overloaded, so look again even if those joints have gone meanwhile
                if (Trace && r.Fail.Count > 0) Console.WriteLine($"    {a.Name} joints {r.Fail.Count} worst {r.Worst:F1} rough {r.Rough} its {r.Its}: " + string.Join(" ", r.Fail.Take(4).Select(b => $"{b.A.M}-{b.B.M}@{b.P.X:F1},{b.P.Y:F1},{b.P.Z:F1}")));
                foreach (var b in r.Fail) { if (!b.Broken && R() < .25f) { var w = b.P; Fx.Dust(w, b.A.M, .5f, default); if (R() < .3f) Fx.Say(Snd.Creak, w, .5f); } Break(b); }
            }
            again:
            if (a.Solve == null && a.Slice == null && a.StressDirty && a.Main is { Static: true, Dead: false } m) { a.StressDirty = false; var g = new Frame6(m); if (Alone) { g.Begin(false); a.Slice = g; } else a.Solve = Task.Run(() => g.Solve(false)); }
        }
    }

    /// <summary>Give every joint of a finished building enough strength for its own load plus a margin, as an engineer would.</summary>
    public static void Engineer(Cluster c, float margin, float raw, float spare) { var g = new Frame6(c); g.Spare = spare; g.Margin = margin; g.Raw = raw; var r = g.Solve(true); for (var i = 0; i < r.P.Length; i++) { r.P[i].U = r.U[i]; r.P[i].T = r.T[i]; } if (c.Asm != null) { c.Asm.SolveIts = r.Its; } }

    internal sealed class Frame6
    {
        readonly Piece[] _p; readonly Bond[] _b; readonly int[] _ia, _ib; readonly bool[] _fix; readonly Vector3[] _ra, _rb, _n, _f; readonly float[] _kn, _ks, _kr, _area; readonly float[] _tens, _crush;
        public float Margin = 1.6f, Raw = .2f, Spare = 2;
        static Vector3 V(float3 v) => new(v.X, v.Y, v.Z);

        public Frame6(Cluster c)
        {
            _p = [.. c.P]; var ix = new Dictionary<Piece, int>(_p.Length); for (var i = 0; i < _p.Length; i++) ix[_p[i]] = i;
            var l = new List<Bond>(); foreach (var p in _p) foreach (var b in p.Bonds) if (b.A == p && !b.Broken && ix.ContainsKey(b.B)) l.Add(b);
            _b = [.. l]; var n = _b.Length; _ia = new int[n]; _ib = new int[n]; _ra = new Vector3[n]; _rb = new Vector3[n]; _n = new Vector3[n]; _kn = new float[n]; _ks = new float[n]; _kr = new float[n]; _area = new float[n]; _tens = new float[n]; _crush = new float[n];
            _fix = new bool[_p.Length]; _f = new Vector3[_p.Length]; for (var i = 0; i < _p.Length; i++) { _fix[i] = _p[i].Anchor; _f[i] = new(0, -9.81f * _p[i].Mass, 0); }
            for (var k = 0; k < n; k++)
            {
                var b = _b[k]; _ia[k] = ix[b.A]; _ib[k] = ix[b.B]; _ra[k] = V(b.P - b.A.C); _rb[k] = V(b.P - b.B.C); _n[k] = V(b.N); _area[k] = b.Area; _tens[k] = b.Tens; _crush[k] = b.Crush;
                var e = MathF.Min(Stuff.Of(b.A.M).Stiff, Stuff.Of(b.B.M).Stiff) * 1e9f; var len = MathF.Max(.15f, float3.Distance(b.A.C, b.B.C)); _kn[k] = e * b.Area / len; _ks[k] = _kn[k] * .45f; _kr[k] = _kn[k] * MathF.Max(b.Area, .01f) / 9;
            }
        }

        void Mul(Vector3[] u, Vector3[] t, Vector3[] ou, Vector3[] ot)
        {
            Array.Clear(ou); Array.Clear(ot);
            for (var k = 0; k < _b.Length; k++)
            {
                int a = _ia[k], b = _ib[k]; var d = u[b] + Vector3.Cross(t[b], _rb[k]) - u[a] - Vector3.Cross(t[a], _ra[k]);
                var f = d * _ks[k] + _n[k] * (Vector3.Dot(_n[k], d) * (_kn[k] - _ks[k])); var m = (t[b] - t[a]) * _kr[k];
                ou[b] += f; ot[b] += Vector3.Cross(_rb[k], f) + m; ou[a] -= f; ot[a] -= Vector3.Cross(_ra[k], f) + m;
            }
            for (var i = 0; i < _fix.Length; i++) if (_fix[i]) { ou[i] = default; ot[i] = default; }
        }

        // Every wall and column lump has a limit: the weight it was built to hold, times the spare strength, over its own footprint.
        // A cut-down stump keeps the limit per square metre, so a thinner one holds less. Neighbours in a wall share a little.
        float[] Strains(float[] load, bool design)
        {
            var n = _p.Length; var own = new float[n]; var side = new float[n]; var cnt = new int[n]; for (var i = 0; i < n; i++) own[i] = load[i] * (_p[i].Geo.Max.Y - _p[i].Geo.Min.Y) / _p[i].Geo.Volume;
            if (design) foreach (var p in _p) { var h = p.Geo.Max.Y - p.Geo.Min.Y; p.Prop = !p.Detail && (p.M is Mat.Concrete or Mat.Brick && h > .45f || p.M is Mat.Steel or Mat.Rust && h > 1 || p.M == Mat.Wood && h > .24f); }
            for (var pass = 0; pass < 4; pass++)
            {
                Array.Clear(side); Array.Clear(cnt);
                for (var k = 0; k < _b.Length; k++) { int a = _ia[k], b = _ib[k]; if (MathF.Abs(_n[k].Y) > .6f || !_p[a].Prop || !_p[b].Prop) continue; side[a] += own[b]; cnt[a]++; side[b] += own[a]; cnt[b]++; }
                for (var i = 0; i < n; i++) if (cnt[i] > 0) own[i] = .5f * own[i] + .5f * side[i] / cnt[i];
            }
            var res = new float[n];
            // Builders use one size of wall all the way up, so upper floors have more to spare and the ground floor is where it goes.
            var usual = new Dictionary<Mat, float>(); if (design) foreach (var g in Enumerable.Range(0, n).Where(i => _p[i].Prop).GroupBy(i => _p[i].M)) { var l = g.Select(i => own[i]).Order().ToList(); usual[g.Key] = l[(int)(l.Count * .93f)] * Spare * .8f; }
            for (var i = 0; i < n; i++)
            {
                var p = _p[i]; if (!p.Prop) continue; var s = own[i];
                if (design) p.Limit = MathF.Max(MathF.Max(s * Spare, usual[p.M]), p.M switch { Mat.Concrete => 300e3f, Mat.Brick => 90e3f, Mat.Wood => 60e3f, _ => 2e6f }); else if (p.Limit > 0) res[i] = s / (p.Limit * (1 - .35f * p.Crack));
            }
            return res;
        }

        bool _design; double _rz, _f2; int _its; System.Diagnostics.Stopwatch _sw = new(); Vector3[] _u = [], _t = [], _ru = [], _rt = [], _pu = [], _pt = [], _qu = [], _qt = []; float[] _iu = [], _it = [];
        public StressResult Solve(bool design) { Begin(design); while (Iterate(int.MaxValue)) { } return Finish(); }

        public void Begin(bool design)
        {
            _sw.Start(); var n = _p.Length; var u = _u = new Vector3[n]; var t = _t = new Vector3[n]; var ru = _ru = new Vector3[n]; var rt = _rt = new Vector3[n]; var pu = _pu = new Vector3[n]; var pt = _pt = new Vector3[n]; var qu = _qu = new Vector3[n]; var qt = _qt = new Vector3[n];
            var iu = _iu = new float[n]; var it = _it = new float[n]; _design = design;
            for (var i = 0; i < n; i++) if (!_fix[i]) { u[i] = _p[i].U; t[i] = _p[i].T; }
            for (var k = 0; k < _b.Length; k++) { int a = _ia[k], b = _ib[k]; var s = (_kn[k] + 2 * _ks[k]) / 3; iu[a] += s; iu[b] += s; it[a] += _kr[k] + s * _ra[k].LengthSquared() * .667f; it[b] += _kr[k] + s * _rb[k].LengthSquared() * .667f; }
            for (var i = 0; i < n; i++) { iu[i] = _fix[i] || iu[i] <= 0 ? 0 : 1 / iu[i]; it[i] = _fix[i] || it[i] <= 0 ? 0 : 1 / it[i]; }
            Mul(u, t, qu, qt); double rz = 0, f2 = 0;
            for (var i = 0; i < n; i++) { if (_fix[i]) continue; ru[i] = _f[i] - qu[i]; rt[i] = -qt[i]; pu[i] = ru[i] * iu[i]; pt[i] = rt[i] * it[i]; rz += Vector3.Dot(ru[i], pu[i]) + Vector3.Dot(rt[i], pt[i]); f2 += _f[i].LengthSquared() * iu[i]; }
            _rz = rz; _f2 = f2;
        }

        /// <summary>Do up to this many rounds. False once there is nothing left to do.</summary>
        public bool Iterate(int rounds)
        {
            var n = _p.Length; Vector3[] u = _u, t = _t, ru = _ru, rt = _rt, pu = _pu, pt = _pt, qu = _qu, qt = _qt; float[] iu = _iu, it = _it; double rz = _rz, f2 = _f2; var design = _design; var its = _its; var max = design ? 6000 : 2500; var more = true;
            while ((more = its < max && rz > f2 * (design ? 1e-6 : 3e-6)) && rounds-- > 0)
            {
                Mul(pu, pt, qu, qt); double pq = 0; for (var i = 0; i < n; i++) pq += Vector3.Dot(pu[i], qu[i]) + Vector3.Dot(pt[i], qt[i]);
                if (pq <= 0) { more = false; break; } var al = (float)(rz / pq); double z = 0;
                for (var i = 0; i < n; i++) { u[i] += pu[i] * al; t[i] += pt[i] * al; ru[i] -= qu[i] * al; rt[i] -= qt[i] * al; z += ru[i].LengthSquared() * iu[i] + rt[i].LengthSquared() * it[i]; }
                var be = (float)(z / rz); rz = z; for (var i = 0; i < n; i++) { pu[i] = ru[i] * iu[i] + pu[i] * be; pt[i] = rt[i] * it[i] + pt[i] * be; }
                its++;
            }
            _rz = rz; _its = its; return more;
        }

        public StressResult Finish()
        {
            var n = _p.Length; Vector3[] u = _u, t = _t; double rz = _rz, f2 = _f2; var design = _design; var its = _its;
            if (its == 0 && !double.IsFinite(rz)) { Array.Clear(u); Array.Clear(t); }
            var res = new StressResult { P = _p, U = u, T = t, Its = its }; res.Rough = !design && rz > f2 * 5e-5; var over = new List<(float r, Bond b)>(); var load = new float[n];
            for (var k = 0; k < _b.Length; k++)
            {
                int a = _ia[k], b = _ib[k]; var d = u[b] + Vector3.Cross(t[b], _rb[k]) - u[a] - Vector3.Cross(t[a], _ra[k]); var nd = Vector3.Dot(_n[k], d); var ar = _area[k];
                var fy = (d * _ks[k] + _n[k] * (nd * (_kn[k] - _ks[k]))).Y; if (fy > 0) load[b] += fy; else load[a] -= fy;
                var pull = nd * _kn[k] / ar; var shear = (d - _n[k] * nd).Length() * _ks[k] / ar; var bend = ((t[b] - t[a]) * _kr[k]).Length() / (ar * MathF.Sqrt(ar) / 6);
                // Squeezed joints hold by friction and cannot open; crushing is the business of the supports, not of the glue.
                var ten = MathF.Max(0, pull + .5f * bend) + MathF.Max(0, shear + .7f * MathF.Min(0, pull)); var cr = MathF.Max(0, -pull) + .3f * bend;
                if (design) { var q = _b[k]; q.Tens = MathF.Max(q.Tens * Raw, ten * Margin); q.Crush = MathF.Max(q.Crush * Raw, cr * Margin); }
                else { var r = MathF.Max(ten / MathF.Max(_tens[k], 2000), _p[a].Prop || _p[b].Prop ? 0 : cr / MathF.Max(_crush[k], 2000)); if (!float.IsFinite(r)) continue; res.Worst = MathF.Max(res.Worst, r); if (r > 1) over.Add((r, _b[k])); }
            }
            res.Strain = Strains(load, design);
            // Only the worst go each round; the rest get a chance once the load has moved.
            if (over.Count > 0) { var cut = MathF.Max(1, over.Max(o => o.r) * .45f); res.Fail = [.. over.Where(o => o.r >= cut).Select(o => o.b)]; }
            res.Ms = _sw.Elapsed.TotalMilliseconds; return res;
        }
    }
}
