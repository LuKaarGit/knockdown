using System.Diagnostics;
using System.Runtime.InteropServices;
using Brutal.JoltApi;
using Brutal.Numerics;

namespace Knockdown;

[StructLayout(LayoutKind.Sequential)] public struct Vtx { public float3 P; public uint N, Id; }
[StructLayout(LayoutKind.Sequential)] public struct PieceGpu { public uint Body, Color; public float Soot, Heat; }
[StructLayout(LayoutKind.Sequential)] public struct Pose { public float3 P; public float Pad; public floatQuat Q; }

/// <summary>One solid lump. A wall is a few hundred of these; hitting it hard enough turns one into several smaller ones.</summary>
public sealed class Piece
{
    public int Id; public Poly Geo = null!; public Mat M; public uint Color; public float Mass, Soot, Heat, Burn;
    public Cluster? Cl; public Assembly? Asm; public readonly List<Bond> Bonds = new(6);
    public Shape Hull; public bool HasHull, Anchor, Home = true, Fuel; public int VStart, VCount; public float3[]? Tris; public uint[]? Tags; public bool Detail; public int Stamp, Seed; public bool Prop, Stale; public float Limit, Strain, Crack; public List<Mark>? Marks; public List<(float3 At, float Amt)>? Worn; public List<(float3 At, float R)>? Burnt; public sbyte Axis = -1; public int From; public System.Numerics.Vector3 U, T;
    public float3 C => Geo.Center;
}

/// <summary>Glue between two lumps that sit flush. Area and material decide what it takes to break it.</summary>
public sealed class Bond { public Piece A = null!, B = null!; public float Area, Health = 1, Tens, Crush; public float3 P, N; public bool Broken; public Piece Other(Piece p) => p == A ? B : A; }

/// <summary>Lumps still joined together: one Jolt body. Positions inside it never change, only the body moves.</summary>
public sealed class Cluster
{
    public int Slot; public uint Body; public bool Static, Dirty, Reshape, Dead; public List<Piece> P = []; public Shape Shape; public bool HasShape;
    public float Mass, Radius; public float3 Com; public Pose Pose; public float3 V, W; public int Age, Idle; public Piece? Core; public Car? Car; public Assembly? Asm; public bool Small, Active; public float Load; public float3 Was; public int Hold; public float3 Home; public bool Stuck, Frozen, Loose, Held; public float3 From; public int When, Blown; public float Limit; public List<Cluster>? Shelf;
    public float3 ToWorld(float3 p) => float3.Transform(p, Pose.Q) + Pose.P;
    public float3 ToLocal(float3 p) => float3.Transform(p - Pose.P, floatQuat.Conjugate(Pose.Q));
    public float3 WCom => ToWorld(Com);
    public float3 VelAt(float3 w) => Static ? float3.Zero : V + float3.Cross(W, w - WCom);
}

/// <summary>Something with a name and a price: a building, a car, a lamp post.</summary>
public sealed class Assembly
{
    public string Name = ""; public float Volume, Lost, Value; public bool Job; public float3 Min = new(1e9f), Max = new(-1e9f);
    public Cluster? Main; internal World.Frame6? Slice; public readonly List<Piece> Over = []; public int Rough; public bool[] Carries = []; public float Book; public bool LoadDirty; bool _sd; public bool StressDirty { get => _sd; set { _sd = value; if (value) LoadDirty = true; } } public Task<StressResult>? Solve; public int SolveIts; public float Worst; public double SolveMs; public float Done => Volume > 0 ? Lost / Volume : 0;
}

public readonly record struct MeshEdit(int Start, Vtx[] Data);

public sealed partial class World : IDisposable
{
    public const int MaxPieces = 120_000, MaxSlots = 50_000, Visual = 160, MaxVerts = 13_000_000; public const uint Dead = 0xFFFFF; public const float Crumb = .12f;   // smaller than this share of a normal shard (a few centimetres) is dust, not a piece
    public const ushort LStatic = 0, LMove = 1, LDebris = 2, LPlayer = 3; public const float Dt = 1f / 60f;
    readonly TempAllocatorImplWithMallocFallback _temp; readonly JobSystemThreadPool _jobs; readonly BroadPhaseLayerInterfaceTable _bpl; readonly ObjectLayerPairFilterTable _pair; readonly ObjectVsBroadPhaseLayerFilterTable _bpf;
    public readonly PhysicsSystem Physics; public readonly BodyInterface Bodies; readonly ContactEventListener _contacts; readonly ContactEvent[] _events = new ContactEvent[60000];
    public readonly Piece?[] Pieces = new Piece?[MaxPieces]; public readonly PieceGpu[] Gpu = new PieceGpu[MaxPieces]; readonly Stack<int> _freePiece = new(); public int PieceTop, PieceCount;
    public readonly Cluster?[] Slots = new Cluster?[MaxSlots]; public readonly Pose[] Cur = new Pose[MaxSlots], Prev = new Pose[MaxSlots]; readonly Stack<int> _freeSlot = new(); public int SlotTop = Visual;
    public readonly List<Cluster> Clusters = []; public readonly List<Assembly> Assemblies = []; public readonly List<MeshEdit> Edits = []; public int VertTop;
    readonly Dictionary<int, Stack<int>> _freeVerts = []; readonly List<Cluster> _dirty = []; public readonly Random Rng = new(7); int _stamp;
    public readonly Fx Fx; public double StepMs, BreakMs, PhysMs; public double Damage; public int Broken, Moving, Dynamic;
    public Action<Piece, float, float3>? OnHurt;    // piece, energy, world point: lets barrels and cars react
    static bool _init;

    public World(Fx fx)
    {
        if (!_init) { Jolt.RegisterDefaultAllocator(); Factory.Instance = Factory.Create(); Jolt.RegisterTypes(); _init = true; }
        Fx = fx;
        // In a browser, 10 or more of these threads made quiet physics steps take up to seconds (Chrome on Windows, cause unknown). 8 or fewer did not.
        _temp = TempAllocatorImplWithMallocFallback.Create(256_000_000); _jobs = JobSystemThreadPool.Create(2048, 8, Knob("THREADS", OperatingSystem.IsBrowser() ? Math.Clamp(Environment.ProcessorCount / 2, 1, 6) : Math.Clamp(Environment.ProcessorCount - 4, 2, 14)));
        _bpl = BroadPhaseLayerInterfaceTable.Create(4, 3); _bpl.MapObjectToBroadPhaseLayer(LStatic, 0); _bpl.MapObjectToBroadPhaseLayer(LMove, 1); _bpl.MapObjectToBroadPhaseLayer(LDebris, 2); _bpl.MapObjectToBroadPhaseLayer(LPlayer, 1);
        _pair = ObjectLayerPairFilterTable.Create(4);
        _pair.EnableCollision(LStatic, LMove); _pair.EnableCollision(LMove, LMove); _pair.EnableCollision(LMove, LDebris); _pair.EnableCollision(LStatic, LDebris); _pair.EnableCollision(LPlayer, LStatic); _pair.EnableCollision(LPlayer, LMove);
        _bpf = ObjectVsBroadPhaseLayerFilterTable.Create(_bpl, 3, _pair, 4);
        Physics = PhysicsSystem.Create(); Physics.Init(MaxSlots + 64, 0, 400_000, 200_000, _bpl, _bpf, _pair);
        var s = Physics.GetPhysicsSettings(); s.NumVelocitySteps = (uint)Knob("VEL", 8); s.NumPositionSteps = (uint)Knob("POS", 2); s.PointVelocitySleepThreshold = .06f; s.TimeBeforeSleep = .4f; Physics.SetPhysicsSettings(s);
        Physics.SetGravity(new(0, -9.81f, 0)); Bodies = Physics.GetBodyInterface();
        _contacts = new ContactEventListener(60000, ContactEventMask.Added); Physics.SetContactListener(_contacts.Handle);
        for (var i = 0; i < MaxSlots; i++) Cur[i].Q = Prev[i].Q = floatQuat.Identity;
        for (var i = 0; i < Visual; i++) Hide(i);
        using var g = BoxShapeSettings.Create(new float3(400, 2, 400), .02f, default); using var b = BodyCreationSettings.Create((ShapeSettings)g, new float3(0, -2, 0), floatQuat.Identity, MotionType.Static, LStatic);
        b.SetFriction(.8f); Bodies.CreateAndAddBody(b, Activation.DontActivate);
    }

    public void Hide(int slot) => Prev[slot].P = Cur[slot].P = new(0, -500, 0);
    public void Show(int slot, float3 p, floatQuat q, bool snap = false) { Prev[slot] = Cur[slot]; Cur[slot].P = p; Cur[slot].Q = q; if (snap || Prev[slot].P.Y < -400) Prev[slot] = Cur[slot]; }
    public float R() => (float)Rng.NextDouble();
    public float R(float a, float b) => a + (b - a) * R();
    public float3 RDir() { float3 v; do v = new(R(-1, 1), R(-1, 1), R(-1, 1)); while (v.LengthSquared() is > 1 or < .01f); return float3.Normalize(v); }

    // ---- pieces ----

    public Piece? AddPiece(Poly g, Mat m, uint color, Assembly? asm, float3[]? tris = null, uint[]? tags = null, float least = 1e-6f)
    {
        if (g.Volume < least || _freePiece.Count == 0 && PieceTop >= MaxPieces) return null;
        var p = new Piece { Id = _freePiece.Count > 0 ? _freePiece.Pop() : PieceTop++, Geo = g, M = m, Color = color, Mass = g.Volume * Stuff.Of(m).Density, Asm = asm, Tris = tris, Tags = tags, Detail = tris != null };
        Pieces[p.Id] = p; PieceCount++; { var gd = g.Max - g.Min; if (m is Mat.Paint or Mat.Hazard or Mat.Sheet && tris == null) { if (g.F.Any(f => f.Inner)) Meshed(p); else p.Tris = Tessellate(g); } Gpu[p.Id] = new PieceGpu { Body = Dead, Color = color & 0xFFFFFF | (gd.X >= gd.Y && gd.X >= gd.Z ? 0u : gd.Y >= gd.Z ? 1u : 2u) << 24 }; } Upload(p);
        return p;
    }

    void FreePiece(Piece p)
    {
        foreach (var b in p.Bonds) if (!b.Broken) { b.Broken = true; b.Other(p).Bonds.Remove(b); if (b.Other(p).Cl is { } o) MarkDirty(o); }
        p.Bonds.Clear(); if (p.HasHull) { p.Hull.Dispose(); p.HasHull = false; }
        Lose(p); FreeVerts(p); Gpu[p.Id].Body = Dead; Pieces[p.Id] = null; _freePiece.Push(p.Id); PieceCount--; p.Cl = null;
    }

    void Lose(Piece p)
    {
        if (!p.Home) return; p.Home = false;
        if (p.Asm is { } a && a.Volume > 0) { a.Lost += p.Geo.Volume; Damage += a.Value * p.Geo.Volume / a.Volume; }
    }

    void FreeVerts(Piece p)
    {
        if (p.VCount == 0) return;
        var z = new Vtx[p.VCount]; Array.Fill(z, new Vtx { Id = Dead }); Edits.Add(new(p.VStart, z));
        if (!_freeVerts.TryGetValue(p.VCount, out var s)) _freeVerts[p.VCount] = s = new(); s.Push(p.VStart); p.VCount = 0;
    }

    static uint Pack(float3 n) => (uint)(byte)(sbyte)(n.X * 127) | (uint)(byte)(sbyte)(n.Y * 127) << 8 | (uint)(byte)(sbyte)(n.Z * 127) << 16;

    /// <summary>A part can change many times in one step. Its mesh is only made once, when the step is done.</summary>
    public void Upload(Piece p) { if (!p.Stale) { p.Stale = true; _stale.Add(p); } }
    readonly List<Piece> _stale = [];
    void Meshes() { if (_stale.Count == 0) return; using var prof = Prof.In("mesh"); _stale.RemoveAll(p => { p.Stale = false; return Pieces[p.Id] != p; }); var made = new List<Vtx>[_stale.Count];
        if (made.Length < 6) for (var i = 0; i < made.Length; i++) made[i] = Build(_stale[i]); else Parallel.For(0, made.Length, i => made[i] = Build(_stale[i]));
        for (var i = 0; i < made.Length; i++) Place(_stale[i], made[i]); _stale.Clear();
    }
    List<Vtx> Build(Piece p)
    {
        var l = new List<Vtx>(); var id = (uint)p.Id | (uint)p.M << 20;
        if (p.M == Mat.Leaf && p.Tris == null) Leaves(p, l, id); else
        if (p.Tris is { } t)
        {
            // Smooth shading across gentle angles so bodywork looks pressed, not chiselled, and stays right after a dent.
            var sum = new Dictionary<(int, int, int), List<float3>>(); (int, int, int) K(float3 v) => ((int)MathF.Round(v.X * 500), (int)MathF.Round(v.Y * 500), (int)MathF.Round(v.Z * 500));
            for (var i = 0; i < t.Length; i += 3) { var n = float3.Cross(t[i + 1] - t[i], t[i + 2] - t[i]); for (var k = 0; k < 3; k++) { var key = K(t[i + k]); if (!sum.TryGetValue(key, out var q)) sum[key] = q = []; q.Add(n); } }
            for (var i = 0; i < t.Length; i += 3)
            {
                var n = float3.NormalizeOrZero(float3.Cross(t[i + 1] - t[i], t[i + 2] - t[i]));
                var tag = p.Tags == null ? id : (uint)p.Id | p.Tags[i / 3]; for (var k = 0; k < 3; k++) { var s = float3.Zero; foreach (var q in sum[K(t[i + k])]) if (float3.Dot(float3.NormalizeOrZero(q), n) > .72f) s += q; l.Add(new Vtx { P = t[i + k], N = Pack(float3.NormalizeOrZero(s)), Id = tag }); }
            }
        }
        else if (p.M != Mat.Leaf) foreach (var f in p.Geo.F)
            {
                var n = Pack(f.N); var i0 = id | (f.Inner ? 1u << 24 : 0);
                for (var i = 2; i < f.P.Length; i++) { l.Add(new Vtx { P = f.P[0], N = n, Id = i0 }); l.Add(new Vtx { P = f.P[i - 1], N = n, Id = i0 }); l.Add(new Vtx { P = f.P[i], N = n, Id = i0 }); }
            }
        Draw(p, l); if (p.M == Mat.Glass && p.Worn != null) Lines(p, l, id);
        // Soot is laid on by distance from each blast, corner by corner, so it runs smoothly from one part to the next.
        if (p.Burnt != null) for (var i = 0; i < l.Count; i++) { var v = l[i]; float s = 0; foreach (var (at, r) in p.Burnt) { var k = 1 - float3.Distance(v.P, at) / r; if (k > 0) s += k * .95f; } v.N = v.N & 0xFFFFFF | (uint)(MathF.Min(1, s) * 127) << 24; l[i] = v; }
        return l;
    }
    void Place(Piece p, List<Vtx> l)
    {
        var c = (l.Count + 35) / 36 * 36;
        if (p.VCount != c)
        {
            FreeVerts(p);
            if (_freeVerts.TryGetValue(c, out var s) && s.Count > 0) p.VStart = s.Pop(); else { if (VertTop + c > MaxVerts) return; p.VStart = VertTop; VertTop += c; }
            p.VCount = c;
        }
        while (l.Count < c) l.Add(new Vtx { Id = Dead });
        Edits.Add(new(p.VStart, [.. l]));
    }

    /// <summary>Foliage: hundreds of small folded leaves scattered over a dark core.</summary>
    void Leaves(Piece p, List<Vtx> l, uint id)
    {
        var r = new Random(p.Id * 31 + 7); float R(float a, float b) => a + (b - a) * (float)r.NextDouble(); float3 D() => float3.Normalize(new float3(R(-1, 1), R(-1, 1), R(-1, 1)) + new float3(.001f, 0, 0)); var c = p.C;
        foreach (var f in p.Geo.F) for (var i = 2; i < f.P.Length; i++)
            {
                float3 a = f.P[0], b = f.P[i - 1], d = f.P[i]; foreach (var q in new[] { a, b, d }) l.Add(new Vtx { P = c + (q - c) * .72f, N = Pack(f.N), Id = id | 1u << 24 }); var n = float3.Cross(b - a, d - a).Length() * .5f * 30; var k = (int)n + (r.NextDouble() < n % 1 ? 1 : 0);
                while (k-- > 0)
                {
                    float u = R(0, 1), v = R(0, 1); if (u + v > 1) (u, v) = (1 - u, 1 - v); var at = a + (b - a) * u + (d - a) * v; at = c + (at - c) * R(.72f, 1.12f); var nn = float3.Normalize(f.N + D() * .75f); var x = float3.Normalize(float3.Cross(nn, D())); var y = float3.Cross(nn, x); var s = R(.10f, .19f); var tip = at + x * s; var tail = at - x * s; var h = nn * s * .16f; var N = Pack(float3.Normalize(nn + f.N * .8f));
                    foreach (var q in new[] { tail, at + y * s * .48f - h, tip, tip, at - y * s * .48f - h, tail }) l.Add(new Vtx { P = q, N = N, Id = id });
                }
            }
    }

    public static float3[] Tessellate(Poly g)
    {
        var o = new List<float3>();
        void T(float3 a, float3 b, float3 c, int d)
        {
            float ab = float3.Distance(a, b), bc = float3.Distance(b, c), ca = float3.Distance(c, a), m = MathF.Max(ab, MathF.Max(bc, ca));
            if (d == 0 || m < .34f) { o.Add(a); o.Add(b); o.Add(c); return; }
            if (m == ab) { var x = (a + b) * .5f; T(a, x, c, d - 1); T(x, b, c, d - 1); } else if (m == bc) { var x = (b + c) * .5f; T(a, b, x, d - 1); T(a, x, c, d - 1); } else { var x = (c + a) * .5f; T(a, b, x, d - 1); T(x, b, c, d - 1); }
        }
        foreach (var f in g.F) for (var i = 2; i < f.P.Length; i++) T(f.P[0], f.P[i - 1], f.P[i], 5);
        return [.. o];
    }

    /// <summary>Push metal in around a point. The panel keeps the dent for good.</summary>
    public void Dent(Cluster c, float3 at, float3 dir, float depth, float radius)
    {
        depth = MathF.Min(depth, .32f); if (depth < .012f) return;
        foreach (var p in c.P)
        {
            if (p.Tris == null && !(Stuff.Metal(p.M) && p.M != Mat.Ball) || float3.Distance(p.C, at) > radius + p.Geo.Radius || p.Geo.Outside(at) > radius) continue;
            var hit = false; if (Stuff.Metal(p.M)) { Meshed(p); Refine(p, at, radius, MathF.Max(.04f, radius * .34f)); } var t = p.Tris!; if (p.Marks != null) for (var i = 0; i < p.Marks.Count; i++) { var k = p.Marks[i]; var d = float3.Distance(k.P, at) / radius; if (d < 1) { k.P += dir * (depth * (1 - d) * (1 - d) * 1.0f); p.Marks[i] = k; } }
            for (var i = 0; i < t.Length; i++)
            {
                var d = float3.Distance(t[i], at) / radius; if (d >= 1) continue;
                var h = ((int)(t[i].X * 97) * 7349 ^ (int)(t[i].Y * 97) * 9151 ^ (int)(t[i].Z * 97) * 3571) & 255; var q = (1 - d) * (1 - d);
                t[i] += dir * (depth * q * (.65f + h / 360f)); hit = true;
            }
            if (hit) Upload(p);
        }
    }

    public Bond? Join(Piece a, Piece b, float area, float3 at, float3 n, float strength = 1)
    {
        if (area < 1e-5f) return null;
        ref readonly var sa = ref Stuff.Of(a.M); ref readonly var sb = ref Stuff.Of(b.M);
        var k = new Bond { A = a, B = b, Area = area, P = at, N = n, Health = strength, Tens = MathF.Min(sa.Tension, sb.Tension), Crush = MathF.Min(sa.Crush, sb.Crush) };
        a.Bonds.Add(k); b.Bonds.Add(k); return k;
    }

    /// <summary>Glue everything that touches. loose also joins parts that merely overlap, for cars and trees.</summary>
    public void JoinAll(List<Piece> ps, bool loose = false, float strength = 1)
    {
        const float cell = 1.5f; var grid = new Dictionary<(int, int, int), List<Piece>>();
        (int, int, int) Lo(Piece p) => ((int)MathF.Floor((p.Geo.Min.X - .03f) / cell), (int)MathF.Floor((p.Geo.Min.Y - .03f) / cell), (int)MathF.Floor((p.Geo.Min.Z - .03f) / cell));
        (int, int, int) Hi(Piece p) => ((int)MathF.Floor((p.Geo.Max.X + .03f) / cell), (int)MathF.Floor((p.Geo.Max.Y + .03f) / cell), (int)MathF.Floor((p.Geo.Max.Z + .03f) / cell));
        foreach (var p in ps) { var (a, b) = (Lo(p), Hi(p)); for (var x = a.Item1; x <= b.Item1; x++) for (var y = a.Item2; y <= b.Item2; y++) for (var z = a.Item3; z <= b.Item3; z++) { if (!grid.TryGetValue((x, y, z), out var l)) grid[(x, y, z)] = l = []; l.Add(p); } }
        var found = new System.Collections.Concurrent.ConcurrentBag<(Piece, Piece, float, float3, float3)>();
        Parallel.ForEach(ps, p =>
        {
            var seen = new HashSet<int>(); var (a, b) = (Lo(p), Hi(p));
            for (var x = a.Item1; x <= b.Item1; x++) for (var y = a.Item2; y <= b.Item2; y++) for (var z = a.Item3; z <= b.Item3; z++)
                        foreach (var q in grid[(x, y, z)])
                            if (q.Id > p.Id && seen.Add(q.Id)) { var ar = Touch(p, q, loose || p.Detail || q.Detail, out var at, out var n); if (ar > 4e-5f) found.Add((p, q, ar, at, n)); }
        });
        foreach (var (p, q, ar, at, n) in found.OrderBy(t => t.Item1.Id).ThenBy(t => t.Item2.Id)) Join(p, q, ar, at, n, strength);
    }

    static float Touch(Piece p, Piece q, bool loose, out float3 at, out float3 n)
    {
        at = n = float3.Zero; float3 a = float3.Max(p.Geo.Min, q.Geo.Min), b = float3.Min(p.Geo.Max, q.Geo.Max), d = b - a;
        if (d.X < -.02f || d.Y < -.02f || d.Z < -.02f) return 0;
        var ar = Poly.Contact(p.Geo, q.Geo, out at, out n); if (ar > 4e-5f || !loose) return ar;
        d = float3.Max(d, new float3(.03f)); at = (a + b) * .5f; n = float3.NormalizeOrZero(q.C - p.C);
        return MathF.Max(d.X * d.Y, MathF.Max(d.Y * d.Z, d.X * d.Z));
    }

    // ---- bodies ----

    bool Hull(Piece p)
    {
        if (p.HasHull) return true;
        Span<float3> pts = stackalloc float3[256]; var n = 0; var s = 1 - .008f / MathF.Max(.08f, p.Geo.Radius);
        foreach (var f in p.Geo.F) foreach (var v in f.P)
            {
                var q = p.C + (v - p.C) * s; var dup = false; for (var i = 0; i < n && !dup; i++) dup = float3.DistanceSquared(pts[i], q) < 4e-6f;
                if (!dup && n < 256) pts[n++] = q;
            }
        if (n < 4) return false;
        try
        {
            using var h = ConvexHullShapeSettings.Create(pts[..n], .008f, default); h.SetDensity(Stuff.Of(p.M).Density); h.SetUserData((ulong)p.Id);
            p.Hull = h.CreateShape(); p.HasHull = true; return true;
        }
        catch (JoltException) { return false; }
    }

    static floatQuat Id => floatQuat.Identity;

    bool BuildShape(Cluster c)
    {
        using var prof = Prof.In("shapes");
        if (c.HasShape) { c.Shape.Dispose(); c.HasShape = false; }
        for (var i = c.P.Count - 1; i >= 0; i--) if (!Hull(c.P[i])) { var p = c.P[i]; c.P.RemoveAt(i); FreePiece(p); }
        if (c.P.Count == 0) return false;
        if (c.P.Count == 1) { c.Shape = c.P[0].Hull; c.Shape.AddRef(); }
        else { using var s = StaticCompoundShapeSettings.Create(); foreach (var p in c.P) s.AddShape(float3.Zero, Id, p.Hull, 0); c.Shape = s.CreateShape(); }
        c.HasShape = true; c.Mass = 0; c.Com = float3.Zero; foreach (var p in c.P) { c.Mass += p.Mass; c.Com += p.C * p.Mass; }
        c.Com /= c.Mass; c.Radius = 0; foreach (var p in c.P) c.Radius = MathF.Max(c.Radius, float3.Distance(p.C, c.Com) + p.Geo.Radius);
        return true;
    }

    readonly List<uint> _batch = []; bool _batching;
    void Flush() { if (_batch.Count == 0) return; using var prof = Prof.In("add bodies"); using var b = Bodies.PrepareAddBodies(CollectionsMarshal.AsSpan(_batch)); b.Commit(Activation.Activate); _batch.Clear(); }

    public Cluster? AddCluster(List<Piece> ps, Pose pose, bool fixedBody, float3 v = default, float3 w = default, bool fast = false)
    {
        if (_freeSlot.Count == 0 && SlotTop >= MaxSlots) { foreach (var p in ps) FreePiece(p); return null; }
        var c = new Cluster { P = ps, Pose = pose, Static = fixedBody, V = v, W = w, Asm = ps[0].Asm };
        if (!BuildShape(c)) return null;
        c.Small = !fixedBody && (c.Mass < 14 || c.Radius < .13f);
        ref readonly var st = ref Stuff.Of(c.P[0].M);
        using var b = BodyCreationSettings.Create(c.Shape, pose.P, pose.Q, fixedBody ? MotionType.Static : MotionType.Dynamic, fixedBody ? LStatic : c.Small ? LDebris : LMove);
        b.SetFriction(st.Friction); b.SetRestitution(c.P[0].M is Mat.Steel or Mat.Ball or Mat.Rubber ? .25f : .08f); b.SetAngularDamping(.12f); b.SetLinearDamping(c.P[0].M == Mat.Leaf ? .8f : .02f);
        if (c.Small) { b.SetNumVelocityStepsOverride(3); b.SetNumPositionStepsOverride(1); }
        b.SetMaxLinearVelocity(120); b.SetMaxAngularVelocity(30);
        if (!fixedBody) { b.SetLinearVelocity(v); b.SetAngularVelocity(w); if (fast) b.SetMotionQuality(MotionQuality.LinearCast); }
        using var prof = Prof.In("add body");
        c.Slot = _freeSlot.Count > 0 ? _freeSlot.Pop() : SlotTop++; b.SetUserData((ulong)c.Slot);
        if (_batching && !fixedBody) { c.Body = Bodies.CreateBody(b).GetID(); _batch.Add(c.Body); } else c.Body = Bodies.CreateAndAddBody(b, fixedBody ? Activation.DontActivate : Activation.Activate);
        Slots[c.Slot] = c; Clusters.Add(c); Cur[c.Slot] = Prev[c.Slot] = pose; if (!fixedBody) Dynamic++;
        foreach (var p in ps) { p.Cl = c; Gpu[p.Id].Body = (uint)c.Slot; }
        return c;
    }

    void DropBody(Cluster c)
    {
        using var prof = Prof.In("remove body");
        if (c.Dead) return; if (c.Frozen) Unshelve(c); c.Dead = true; c.Car?.Detach(); Bodies.RemoveBody(c.Body); Bodies.DestroyBody(c.Body);
        if (c.HasShape) { c.Shape.Dispose(); c.HasShape = false; }
        Slots[c.Slot] = null; _freeSlot.Push(c.Slot); if (!c.Static) Dynamic--;
    }

    public void Remove(Cluster c) { if (c.Dead) return; if (!c.Small) Unrest(c.WCom - new float3(c.Radius), c.WCom + new float3(c.Radius)); var ps = c.P; c.P = []; DropBody(c); foreach (var p in ps) FreePiece(p); }
    public void RemovePiece(Piece p) { var c = p.Cl; if (c != null) { c.P.Remove(p); c.Reshape = true; MarkDirty(c); var x = c.ToWorld(p.C); var e = new float3(p.Geo.Radius); Unrest(x - e, x + e); } FreePiece(p); }

    public void MarkDirty(Cluster c) { if (!c.Dirty && !c.Dead) { c.Dirty = true; _dirty.Add(c); } }
    public void Break(Bond b)
    {
        if (b.Broken) return; b.Broken = true; b.A.Bonds.Remove(b); b.B.Bonds.Remove(b); Broken++;
        if (b.A.Cl is { } c) { MarkDirty(c); if (c.Static && c.Asm != null) c.Asm.StressDirty = true; }
    }

    /// <summary>Cut one lump into smaller ones, crowded around where it was hit. Neighbours stay glued to whichever part they touch.</summary>
    public List<Piece> Shatter(Piece p, float3 at, int n, float keep = .5f)
    {
        var res = new List<Piece>(); var c = p.Cl; if (c == null || p.M == Mat.Ball || PieceCount > MaxPieces - 2500) return res;
        var seeds = new List<float3>(n); var g = p.Geo; var spread = MathF.Max(.05f, g.Radius * .8f);
        for (var t = 0; t < n * 12 && seeds.Count < n; t++)
        {
            var q = t % 3 == 0 ? float3.Lerp(g.Min, g.Max, 0) + (g.Max - g.Min) * new float3(R(), R(), R()) : at + RDir() * (spread * R() * R());
            if (g.Contains(q, .001f)) seeds.Add(q);
        }
        if (seeds.Count < 2) return res;
        var cells = g.Cells(seeds, Grain(p)); return cells.Count < 2 ? res : Carve(p, cells, keep);
    }

    // Trim the detailed surface to a shard and close it with the raw break faces, so mouldings and dents survive on the bits.
    static void CutMesh(Piece p, Poly cell, out float3[] tris, out uint[] tags)
    {
        var o = new List<float3>(); var g = new List<uint>(); var fresh = cell.F.Where(f => f.Inner && !p.Geo.F.Any(q => q.Inner && float3.Dot(q.N, f.N) > .9999f && MathF.Abs(q.D - f.D) < 1e-4f)).ToArray(); var a = new List<float3>(); var b = new List<float3>(); var t = p.Tris!;
        for (var i = 0; i < t.Length; i += 3)
        {
            a.Clear(); a.Add(t[i]); a.Add(t[i + 1]); a.Add(t[i + 2]);
            foreach (var f in fresh) { b.Clear(); if (a.Count < 3) break; var q = a[^1]; var sq = float3.Dot(f.N, q) - f.D; foreach (var r in a) { var sr = float3.Dot(f.N, r) - f.D; if (sq > 0 != sr > 0) b.Add(q + (r - q) * (sq / (sq - sr))); if (sr <= 0) b.Add(r); q = r; sq = sr; } (a, b) = (b, a); }
            for (var k = 2; k < a.Count; k++) { o.Add(a[0]); o.Add(a[k - 1]); o.Add(a[k]); g.Add(p.Tags?[i / 3] ?? (uint)p.M << 20); }
        }
        foreach (var f in fresh) for (var k = 2; k < f.P.Length; k++) { o.Add(f.P[0]); o.Add(f.P[k - 1]); o.Add(f.P[k]); g.Add((uint)p.M << 20 | 1u << 24); }
        tris = [.. o]; tags = [.. g];
    }

    public static float3 Grain(Piece p)
    {
        if (p.M != Mat.Wood) return new(1); if (p.Axis >= 0) return new float3(1) - Unit(p.Axis) * .78f;
        var d = p.Geo.Max - p.Geo.Min; return d.X >= d.Y && d.X >= d.Z ? new(.22f, 1, 1) : d.Y >= d.Z ? new(1, .22f, 1) : new(1, 1, .22f);
    }

    // ---- damage ----

    readonly PriorityQueue<Piece, float> _open = new();

    /// <summary>Spend energy breaking glue outward from a point in the body's own space. Returns how much was used.</summary>
    public float DamageAt(Piece p, float3 at, float energy, float reach = 1, float3 dir = default, float foot = 0)
    {
        var c = p.Cl; if (c == null || energy < 5) return 0; var left = energy; ref readonly var st = ref Stuff.Of(p.M);
        OnHurt?.Invoke(p, energy, c.ToWorld(at)); if (p.Cl == null) return energy;
        if (p.M is Mat.Glass or Mat.Lamp)
        {
            if (p.Bonds.Count == 0 && p.Geo.Volume < .006f) return 0;   // a loose shard stays a shard, so one window makes dozens of pieces and not hundreds
            if (energy < 12) return 0; var w = c.ToWorld(p.C); Fx.Glass(w, p.Geo.Max - p.Geo.Min, c.VelAt(w)); Fx.Say(Snd.Glass, w, .7f);
            var bits = Shatter(p, at, p.Geo.Volume > .004f ? 14 : 5); foreach (var q in bits) foreach (var b in q.Bonds.ToArray()) if (R() < .93f) Break(b);
            if (bits.Count == 0) foreach (var b in p.Bonds.ToArray()) Break(b);
            return MathF.Min(energy, 60);
        }
        if (dir.LengthSquared() < .1f) dir = float3.NormalizeOrZero(p.C - at); if (Tough(c, p)) return Beat(c, p, at, energy, dir, foot);
        if (Brittle(p.M) && (c.Static || c.P.Count > 8))
        {
            // A solid hit on something large knocks a hole the size of the hit; how big depends on what the wall is made of.
            float Size(Mat m) => MathF.Min(1.9f, (m == Mat.Concrete ? .17f : .22f) * MathF.Cbrt(energy / Stuff.Of(m).Tough) * reach * (1 + .35f * p.Crack)); var s = Size(p.M); if (c.Static) s = MathF.Max(s, MathF.Min(foot * 1.15f, s * 1.3f)); var grow = s / MathF.Max(1e-3f, Size(p.M));
            if (s > .15f && _craters < (Moving > 3000 ? 3 : Moving > 1200 ? 6 : 10)) { _craters++; if (Crater(c, new Blow(at, dir, Skin(p, at, dir), s, Rng, p.M == Mat.Concrete ? .75f : .95f), m => Brittle(m) || m is Mat.Glass or Mat.Lamp ? Size(m) * grow : 0) > 0) return MathF.Min(energy, st.Tough * s * s * 7); }
            // Too weak to knock anything out: it cracks, and the next hit finds it weaker.
            if (s <= .15f) { Crack(p, p.Crack + energy / (st.Tough * 5)); foreach (var b in p.Bonds) if (float3.Distance(b.P, at) < .4f) b.Health *= .93f; return energy * .5f; }
        }
        var cost = st.Tough * MathF.Pow(p.Geo.Volume, .667f) * 2.2f;
        if (energy > cost && p.Geo.Volume > st.MinVol * 7)
        {
            var bits = Shatter(p, at, Math.Clamp(3 + (int)(energy / cost), 4, 11), .55f); left -= cost;
            if (bits.Count > 0) p = bits.MinBy(q => float3.DistanceSquared(q.C, at))!;
        }
        var r = (.3f + .17f * MathF.Cbrt(energy / 1000)) * reach; _open.Clear(); _stamp++; p.Stamp = _stamp; _open.Enqueue(p, 0);
        while (left > 0 && _open.TryDequeue(out var q, out _))
            for (var i = q.Bonds.Count - 1; i >= 0; i--)
            {
                if (i >= q.Bonds.Count) continue; var b = q.Bonds[i]; var o = b.Other(q); var f = float3.Distance(b.P, at) / r; if (f > 1 && q != p) continue;
                var k = b.Area * MathF.Min(Stuff.Of(q.M).Tough, Stuff.Of(o.M).Tough) * b.Health * R(.6f, 1.4f);
                if (left >= k && (q == p || R() > f * f)) { left -= k; Break(b); } else { var s = MathF.Min(1, left / k) * .45f; b.Health *= 1 - s; b.Tens *= 1 - s; b.Crush *= 1 - s; left -= k * s; }
                if (o.Stamp != _stamp) { o.Stamp = _stamp; _open.Enqueue(o, f); }
            }
        return energy - MathF.Max(0, left);
    }

    /// <summary>A big section landing hard also cracks right through, not only where it touched.</summary>
    void CrackThrough(Cluster c, float3 at, float energy)
    {
        if (c.P.Count < 14) return; var per = energy / c.Mass; if (per < 7) return;
        var n = Math.Clamp((int)(per / 14) + c.P.Count / 90, 1, 5);
        for (var i = 0; i < n; i++)
        {
            var q = float3.Lerp(at, c.P[Rng.Next(c.P.Count)].C, R(.15f, 1)); var d = RDir(); d = float3.Normalize(d + float3.NormalizeOrZero(c.P[Rng.Next(c.P.Count)].C - q) * .8f); var k = float3.Dot(d, q);
            foreach (var p in c.P) for (var j = p.Bonds.Count - 1; j >= 0; j--)
                {
                    if (j >= p.Bonds.Count) continue; var b = p.Bonds[j]; if (float3.Dot(b.A.C, d) < k == float3.Dot(b.B.C, d) < k) continue;
                    var hard = MathF.Min(Stuff.Of(b.A.M).Tough, Stuff.Of(b.B.M).Tough); if (hard > 9000 && R() < .75f) continue;
                    if (R() < .92f) Break(b);
                }
        }
    }

    readonly struct Hit(Piece a, Piece b, float3 p, float3 n, float v) { public readonly Piece A = a, B = b; public readonly float3 P = p, N = n; public readonly float V = v; }
    readonly Dictionary<(int, int), List<Hit>> _hits = [];

    static Piece? Leaf(Cluster c, uint sub, float3 at)
    {
        if (c.P.Count == 1) return c.P[0];
        var id = (int)c.Shape.GetSubShapeUserData(sub); foreach (var p in c.P) if (p.Id == id) return p;
        var l = c.ToLocal(at); return c.P.MinBy(p => float3.DistanceSquared(p.C, l));
    }

    void Impacts()
    {
        var n = _contacts.Drain(_events, out _); _contacts.Clear(); _hits.Clear();
        for (var i = 0; i < n; i++)
        {
            ref var e = ref _events[i]; var a = Slots[e.UserData1]; var b = Slots[e.UserData2];
            // Slot 0 is never a cluster, so the ground reads as null.
            var va = a?.VelAt(e.Point) ?? float3.Zero; var vb = b?.VelAt(e.Point) ?? float3.Zero; var v = float3.Dot(va - vb, e.Normal); if (v < 2.2f) continue;
            if ((a == null || a.Static || a.Mass < 1.5f) && (b == null || b.Static || b.Mass < 1.5f)) continue;
            var pa = a == null ? null : Leaf(a, e.SubShape1, e.Point); var pb = b == null ? null : Leaf(b, e.SubShape2, e.Point);
            var k = ((int)e.UserData1, (int)e.UserData2); if (!_hits.TryGetValue(k, out var l)) _hits[k] = l = []; if (l.Count < 24) l.Add(new(pa!, pb!, e.Point, e.Normal, v));
        }
        foreach (var ((sa, sb), l) in _hits)
        {
            var a = sa == 0 ? null : Slots[sa]; var b = sb == 0 ? null : Slots[sb]; if (sa != 0 && a == null || sb != 0 && b == null) continue;
            var v = l.Max(h => h.V); var im = (a == null || a.Static ? 0 : 1 / a.Mass) + (b == null || b.Static ? 0 : 1 / b.Mass); var energy = .5f / im * v * v * .55f; var at = l[0].P;
            Sound(a, b, at, v, energy);
            if (a is { Frozen: true } && b != null && b.Mass * v > a.Mass * .4f) Thaw(a); if (b is { Frozen: true } && a != null && a.Mass * v > b.Mass * .4f) Thaw(b);
            float used = 0; var preA = a?.V ?? default; var preB = b?.V ?? default; var way = float3.NormalizeOrZero((a?.VelAt(at) ?? default) - (b?.VelAt(at) ?? default)); static float Foot(Cluster? k) => k == null || k.Static ? 0 : k.P.Count == 1 ? MathF.Min(k.Radius, 1.3f) : MathF.Min(k.Radius * .4f, .7f);
            foreach (var h in l)
            {
                var e = energy / l.Count * .5f; if (e < 20) continue;
                // Whatever is softer takes more of it: a steel ball leaves the wall worse off than itself.
                float ta = h.A == null ? 1e9f : Stuff.Of(h.A.M).Tough, tb = h.B == null ? 9000 : Stuff.Of(h.B.M).Tough; if (h.A == null) ta = 9000; var wa = Math.Clamp(2 * tb / (ta + tb), .15f, 1.85f);
                if (h.A?.Cl == a && a != null) { used += Smash(a, h.A!, h.P, float3.Dot(-way, -h.N) > .1f ? -way : -h.N, e * wa, Foot(b)); if (h.V > 4) Puff(h.A!, h.P, e); }
                if (h.B?.Cl == b && b != null) { used += Smash(b, h.B!, h.P, float3.Dot(way, h.N) > .1f ? way : h.N, e * (2 - wa), Foot(a)); if (h.V > 4) Puff(h.B!, h.P, e); }
            }
            if (a != null && !a.Static && energy > 2000) CrackThrough(a, a.ToLocal(at), energy);
            if (b != null && !b.Static && energy > 2000) CrackThrough(b, b.ToLocal(at), energy);
            // Jolt has already stopped the mover as if the wall held. If the wall gave way, hand back what breaking it did not cost.
            var rest = MathF.Sqrt(Math.Clamp(1 - used / energy, 0, 1)) * .92f;
            if (b is { Static: true } && a is { Static: false } && b.Dirty && Gave(l, false)) Carry(a, preA, rest);
            if (a is { Static: true } && b is { Static: false } && a.Dirty && Gave(l, true)) Carry(b, preB, rest);
        }
    }

    static bool Gave(List<Hit> l, bool first) { foreach (var h in l) { var p = first ? h.A : h.B; if (p != null && (p.Cl == null || p.Bonds.Count <= 1)) return true; } return false; }
    void Carry(Cluster c, float3 pre, float k) { if (c.Mass < 60) return; Thaw(c, 120); Bodies.GetLinearAndAngularVelocity(c.Body, out var v, out _); var u = pre * k; if (u.LengthSquared() > v.LengthSquared()) Bodies.SetLinearVelocity(c.Body, u); }

    float Smash(Cluster c, Piece p, float3 at, float3 dir, float e, float foot)
    {
        var l = c.ToLocal(at); var d = float3.Transform(dir, floatQuat.Conjugate(c.Pose.Q)); if (Stuff.Metal(p.M) && e > 400 && !Tough(c, p)) Dent(c, l, d, MathF.Sqrt(e) / 420f, .35f + MathF.Cbrt(e) / 70f);
        return DamageAt(p, l, e, 1, d, foot);
    }

    void Puff(Piece p, float3 at, float e) { if (Stuff.Crumbles(p.M) && e > 150) Fx.Dust(at, p.M, MathF.Min(3.2f, .35f + MathF.Cbrt(e) / 30), p.Cl?.VelAt(at) * .2f ?? default); else if (Stuff.Metal(p.M) && e > 1500) Fx.Sparks(at, Math.Clamp((int)(e / 2500), 2, 14)); }

    int _said; void Sound(Cluster? a, Cluster? b, float3 at, float v, float e)
    {
        if (_said > 5 || e < 60) return; _said++; var m = a != null && !a.Static ? a.P[0].M : b?.P[0].M ?? Mat.Concrete; var g = Math.Clamp(MathF.Log10(e / 40) * .22f, .05f, 1);
        Fx.Say(Stuff.Metal(m) ? Snd.Metal : m == Mat.Wood ? Snd.Wood : m == Mat.Glass ? Snd.Tinkle : e > 60000 ? Snd.Crash : Snd.Stone, at, g, 1.25f - Math.Clamp(MathF.Log10(e) * .1f, 0, .65f));
    }

    /// <summary>A blast: breaks glue, shatters what is close, throws what comes loose, and passes through gaps the last blast made.</summary>
    public void Explode(float3 at, float r, float power, Cluster? spare = null, float3 dir = default)
    {
        using var prof = Prof.In("blast");
        Fx.Blast(at, r, power); var near = new List<Cluster>();
        foreach (var c in Clusters.ToArray())
        {
            if (c.Dead || c == spare || !c.Static && float3.Distance(c.WCom, at) > r + c.Radius) continue;
            if (c.Static && c.Asm != null && (float3.Clamp(at, c.Asm.Min, c.Asm.Max) - at).LengthSquared() > r * r) continue;
            var l = c.ToLocal(at); var any = false;
            var solid = c.Static || c.P.Count > 8; if (solid) { var k = r * MathF.Cbrt(power); any = Crater(c, new Blow(l + float3.Transform(dir, floatQuat.Conjugate(c.Pose.Q)) * (r * .06f), dir.LengthSquared() > .1f ? float3.Transform(dir, floatQuat.Conjugate(c.Pose.Q)) : RDir(), default, r, Rng, dir.LengthSquared() > .1f ? 1.25f : 1, .2f), m => m switch { Mat.Brick => .37f * k, Mat.Concrete => .29f * k, Mat.Plaster => .44f * k, Mat.Roof => .42f * k, Mat.Wood => .38f * k, Mat.Glass or Mat.Lamp => .5f * k, _ => 0 }, Moving > 1200 ? .45f : .3f) > 0; if (c.Dead) continue; if (BlastMetal(c, l, r, power)) any = true; }
            foreach (var p in c.P.ToArray())
            {
                if (p.Cl != c || float3.Distance(p.C, l) > r + p.Geo.Radius) continue; var d = p.Geo.Outside(l) / r; if (d >= 1) continue;
                any = true; var i = (1 - d) * (1 - d) * power; ref readonly var st = ref Stuff.Of(p.M);
                if (d < .75f) { var b = p.Burnt ??= []; if (b.Count > 7) b.RemoveAt(0); b.Add((l, r * .75f)); Upload(p); p.Heat = MathF.Max(p.Heat, (1 - d / .75f) * 1.4f); if (Stuff.Burns(p.M) && d < .5f && R() < .22f) p.Burn = MathF.Max(p.Burn, R(5, 11)); }
                OnHurt?.Invoke(p, i * 26000, c.ToWorld(p.C)); if (p.Cl != c) continue;
                if (p.M is Mat.Glass or Mat.Lamp) { if (i > .02f) DamageAt(p, p.C + (l - p.C) * .3f, 500); continue; }
                if (solid && Tough(c, p)) continue; if (solid && Brittle(p.M)) { if (d < .5f) Crack(p, MathF.Max(p.Crack, (.5f - d) * 1.3f)); continue; }
                foreach (var b in p.Bonds.ToArray())
                {
                    var hit = i * 24000 * R(.5f, 1.5f) / Stuff.Of(b.Other(p).M).Tough; var own = i * 24000 * R(.5f, 1.5f) / st.Tough; hit = MathF.Min(hit, own) * .5f / MathF.Max(.25f, MathF.Sqrt(b.Area));
                    b.Health -= hit * .5f; b.Tens *= MathF.Max(.05f, 1 - hit * .5f); if (b.Health <= 0) Break(b);
                }
                if (i * 24000 > st.Tough * 1.6f && p.Geo.Volume > st.MinVol * 6) Shatter(p, p.C + (l - p.C) * .5f, Math.Clamp((int)(3 + i * 5), 3, 9), R(0, .3f));
                if (st.Tough > 15000 && i > .05f && Stuff.Metal(p.M)) Dent(c, p.C + (l - p.C) * .6f, float3.NormalizeOrZero(p.C - l), i * .16f, .7f);
            }
            if (any && c.Static && c.Asm != null) c.Asm.StressDirty = true;
        }
        Settle();
        foreach (var c in Clusters)
        {
            if (c.Dead || c.Static || c == spare || float3.Distance(c.WCom, at) > r * 1.25f + c.Radius) continue; var l = c.ToLocal(at - dir * (r * .22f)); var j = float3.Zero; var where = float3.Zero; float sum = 0;
            foreach (var p in c.P) { var d = p.C - l; var q = p.Geo.Outside(l) / (r * 1.25f); if (q >= 1) continue; var k = (1 - q) * (1 - q) * MathF.Pow(p.Geo.Volume, .667f) * power * 9000; j += float3.NormalizeOrZero(d + new float3(0, .25f, 0)) * k; where += p.C * k; sum += k; }
            if (sum < 1e-3f) continue; var dv = j / c.Mass; var s = dv.Length(); if (s < .05f) continue; var go = float3.Transform(j / (s * c.Mass), c.Pose.Q); var room = MathF.Max(0, 17 - MathF.Max(0, float3.Dot(c.V, go))); if (s > room) j *= room / s;
            Thaw(c, 20); c.Blown = _tick + 1; Bodies.AddImpulse(c.Body, float3.Transform(j, c.Pose.Q), c.ToWorld(where / sum + RDir() * MathF.Min(.15f, c.Radius * .25f))); Bodies.ActivateBody(c.Body); c.Idle = 0; c.Stuck = false; c.Home = new(1e6f);
        }
    }

    // ---- splitting ----

    /// <summary>Turn broken glue into separate bodies: whatever no longer connects to the ground starts to fall.</summary>
    public void Settle()
    {
        using var prof = Prof.In("split");
        for (var pass = 0; pass < 3 && _dirty.Count > 0; pass++)
        {
            var list = _dirty.ToArray(); _dirty.Clear();
            _batching = true; foreach (var c in list) { c.Dirty = false; if (!c.Dead) Split(c); } _batching = false; Flush();
        }
        Meshes();
    }

    readonly List<Piece> _raw = [];
    readonly Stack<Piece> _walk = new();
    void Split(Cluster c)
    {
        if (c.P.Count == 0) { DropBody(c); return; } Thaw(c);
        _stamp++; var parts = new List<List<Piece>>();
        foreach (var s in c.P)
        {
            if (s.Stamp == _stamp) continue; var part = new List<Piece>(); s.Stamp = _stamp; _walk.Push(s);
            while (_walk.TryPop(out var p)) { part.Add(p); foreach (var b in p.Bonds) { var o = b.Other(p); if (o.Stamp != _stamp && o.Cl == c) { o.Stamp = _stamp; _walk.Push(o); } } }
            parts.Add(part);
        }
        if (parts.Count == 1 && !c.Reshape && !(c.Static && !parts[0].Any(p => p.Anchor))) return;
        c.Reshape = false; List<Piece>? stay = null;
        if (c.Static) { stay = [.. parts.Where(q => q.Any(p => p.Anchor)).SelectMany(q => q)]; parts.RemoveAll(q => q.Any(p => p.Anchor)); }
        else { stay = c.Core != null ? parts.Find(q => q.Contains(c.Core)) : null; stay ??= parts.MaxBy(q => q.Sum(p => p.Mass))!; parts.Remove(stay); }
        var (pose, com, v, w, still) = (c.Pose, c.WCom, c.V, c.W, c.Static);
        if (!still) Bodies.GetLinearAndAngularVelocity(c.Body, out v, out w);
        using (Prof.In("hulls")) { _raw.Clear(); foreach (var q in parts) foreach (var p in q) if (!p.HasHull) _raw.Add(p); foreach (var p in stay) if (!p.HasHull) _raw.Add(p); if (_raw.Count > 6) Parallel.ForEach(_raw, p => Hull(p)); }
        if (stay.Count == 0) { c.P = []; DropBody(c); if (c.Asm?.Main == c) c.Asm.Main = null; }
        else { c.P = stay; if (BuildShape(c)) { using (Prof.In("set shape")) Bodies.SetShape(c.Body, c.Shape, !still, still ? Activation.DontActivate : Activation.Activate); if (!still) c.Small = false; } else { DropBody(c); if (c.Asm?.Main == c) c.Asm.Main = null; } }
        if (parts.Count > 0) { float3 lo = new(1e9f), hi = new(-1e9f); foreach (var q in parts) foreach (var p in q) { var x = c.ToWorld(p.C); var e = new float3(p.Geo.Radius); lo = float3.Min(lo, x - e); hi = float3.Max(hi, x + e); } Unrest(lo, hi); }
        foreach (var part in parts)
        {
            float m = 0, vol = 0; var pc = float3.Zero; foreach (var p in part) { m += p.Mass; vol += p.Geo.Volume; pc += p.C * p.Mass; Lose(p); }
            pc = float3.Transform(pc / m, pose.Q) + pose.P; var mat = part[0].M;
            if (part.Count == 1 && vol < Stuff.Of(mat).MinVol * Crumb && mat != Mat.Glass) { if (Stuff.Crumbles(mat)) { Fx.Dust(pc, mat, .35f, v * .3f); Fx.Chips(pc, part[0], 3, v); } else Fx.Chips(pc, part[0], 2, v); foreach (var p in part) FreePiece(p); continue; }
            if (still && Stuff.Crumbles(mat) && R() < .5f) { Fx.Dust(pc, mat, MathF.Min(2.4f, .5f + MathF.Cbrt(vol)), default); if (R() < .3f) Fx.Chips(pc, part[0], 3, default); }
            AddCluster(part, pose, false, v + float3.Cross(w, pc - com), w);
        }
    }

    // ---- the step ----

    static int Knob(string k, int d) => int.TryParse(Environment.GetEnvironmentVariable(k), out var v) ? v : d;
    public void Step()
    {
        var t0 = Stopwatch.GetTimestamp(); _said = 0;
        using (Prof.In("physics")) Physics.Update(Dt, 1, (TempAllocator)_temp, (JobSystem)_jobs);
        var t1 = Stopwatch.GetTimestamp(); _craters = _rips = 0; _frays = Moving > 1200 ? 1 : 8; using (Prof.In("impacts")) Impacts(); Settle(); using (Prof.In("read")) Read(); using (Prof.In("supports")) { Stress(); Supports(); } using (Prof.In("slams")) Slams(); Settle(); using (Prof.In("cull")) Cull(); using (Prof.In("wake")) Wake();
        PhysMs = Stopwatch.GetElapsedTime(t0, t1).TotalMilliseconds; BreakMs = Stopwatch.GetElapsedTime(t1).TotalMilliseconds; StepMs = PhysMs + BreakMs;
    }

    uint[] _ids = new uint[MaxSlots]; readonly BodyState[] _states = new BodyState[MaxSlots]; readonly List<Cluster> _stopped = []; readonly bool[] _was = new bool[MaxSlots]; List<Cluster> _awake = [], _before = []; int _tick, _busy;

    /// <summary>Only what moves is read back, so rubble that has come to rest costs nothing however much of it there is.</summary>
    void Read()
    {
        _tick++; if (Clusters.Count > 0 && _tick % 8 == 0) Clusters.RemoveAll(c => c.Dead);
        foreach (var c in _stopped) if (!c.Dead) Prev[c.Slot] = Cur[c.Slot]; _stopped.Clear();
        Physics.GetActiveBodies(BodyType.RigidBody, _ids, out var got); var n = (int)Math.Min(got, (uint)_ids.Length);
        if (n > 0) ((BodyLockInterface)Physics.GetBodyLockInterfaceNoLock()).GetBodyStates(_ids.AsSpan(0, n), _states.AsSpan(0, n));
        (_awake, _before) = (_before, _awake); _awake.Clear(); foreach (var c in _before) if (!c.Dead) _was[c.Slot] = true; _busy = Moving; Moving = 0;
        for (var i = 0; i < n; i++)
        {
            ref var s = ref _states[i]; if (Slots[s.UserData] is not { Dead: false } c || c.Body != _ids[i]) continue; var was = c.V.Length();
            Take(c, s); if (c.Mass < 60 && c.Age > 2 && c.Blown != _tick && c.V.Length() is var now && now > was + 12 && c.P[0].M != Mat.Ball) { c.V *= 4 / now; Bodies.SetLinearAndAngularVelocity(c.Body, c.V, c.W * .3f); }   // a splinter squeezed out from between tons of rubble
            c.Age++; c.Active = true; _awake.Add(c); Moving++; Calm(c); Stir(c, !_was[c.Slot]); _was[c.Slot] = false;
        }
        if (_tick % 4 == 0) Rest(); Audit();
        // Whatever fell asleep in this step still moved a little before it did.
        foreach (var c in _before)
        {
            if (c.Dead || !_was[c.Slot]) continue; _was[c.Slot] = false; c.Active = false; _ids[0] = c.Body; ((BodyLockInterface)Physics.GetBodyLockInterfaceNoLock()).GetBodyStates(_ids.AsSpan(0, 1), _states.AsSpan(0, 1)); Take(c, _states[0]); c.V = c.W = float3.Zero; _stopped.Add(c); Freeze(c);
        }
    }
    void Take(Cluster c, in BodyState s) { Prev[c.Slot] = Cur[c.Slot]; c.Pose.P = s.Position; c.Pose.Q = s.Rotation; Cur[c.Slot] = c.Pose; c.V = s.LinearVelocity; c.W = s.AngularVelocity; }

    // One twitching brick keeps a whole heap awake, because Jolt sleeps touching bodies together. Rubble that has hardly
    // moved for a second is slowed until the heap agrees to rest.
    void Calm(Cluster c)
    {
        if (c.Car != null) return;
        // Some pieces are wedged and shake on the spot for ever. Whoever got nowhere in the last second counts as resting too;
        // if it is really falling, even this slowed down, it gets far enough within the next second to be let go again.
        if (c.Age % 60 == c.Slot % 60) { c.Stuck = float3.DistanceSquared(c.WCom, c.Home) < .05f * .05f && c.Age > 90; c.Home = c.WCom; }
        if (c.Stuck && c.V.LengthSquared() > 1.5f * 1.5f) c.Stuck = false;
        if (c.Stuck) { Bodies.SetLinearAndAngularVelocity(c.Body, c.V * .3f, c.W * .3f); return; }
        if (c.V.LengthSquared() < .05f && c.W.LengthSquared() < .2f) { if ((c.Idle = Math.Min(c.Idle + 1, 100)) > (_busy > 5000 ? 6 : 40)) Bodies.SetLinearAndAngularVelocity(c.Body, c.V * .6f, c.W * .6f); } else c.Idle = Math.Max(0, c.Idle - 4);
    }

    void Cull()
    {
        // Nothing broken is ever cleared away. Only what has left the map altogether goes.
        List<Cluster>? go = null;
        foreach (var c in _awake) if (!c.Dead && c.Car == null && c.P.Count > 0 && (c.WCom.Y < -8 || c.WCom.LengthSquared() > 350 * 350)) (go ??= []).Add(c);
        if (go != null) foreach (var c in go) Remove(c);
    }

    public bool Ray(float3 o, float3 d, float len, out float3 at, out float3 n, out Piece? piece, out Cluster? cl, ushort layer = LPlayer)
    {
        at = o + d * len; n = -d; piece = null; cl = null; var ray = new RRayCast { Origin = o, Direction = d * len }; var hit = new RayCastResult { Fraction = 1.001f, BodyID = 0xffffffff };
        var q = Physics.GetNarrowPhaseQuery(); if (!q.CastRay(ray, ref hit, Physics.GetDefaultBroadPhaseLayerFilter(layer), Physics.GetDefaultLayerFilter(layer))) return false;
        at = o + d * (len * hit.Fraction); var slot = (int)Bodies.GetUserData(hit.BodyID); cl = slot == 0 ? null : Slots[slot];
        if (cl != null)
        {
            piece = Leaf(cl, hit.SubShapeID2, at); var l = cl.ToLocal(at); var best = 1e9f; var ln = float3.UnitY;
            if (piece != null) foreach (var f in piece.Geo.F) { var e = MathF.Abs(float3.Dot(f.N, l) - f.D); if (e < best && float3.Dot(float3.Transform(f.N, cl.Pose.Q), d) < .1f) { best = e; ln = f.N; } }
            n = float3.Transform(ln, cl.Pose.Q);
        }
        else n = float3.UnitY;
        return true;
    }

    public BroadPhaseLayerFilter BroadFilter => Physics.GetDefaultBroadPhaseLayerFilter(LPlayer);
    public ObjectLayerFilter LayerFilter => Physics.GetDefaultLayerFilter(LPlayer);
    public TempAllocator Temp => (TempAllocator)_temp;

    public void Dispose()
    {
        foreach (var a in Assemblies) try { a.Solve?.Wait(); } catch (AggregateException) { }
        foreach (var c in Clusters.ToArray()) if (!c.Dead) { c.Car?.Detach(); DropBody(c); }
        foreach (var p in Pieces) if (p is { HasHull: true }) p.Hull.Dispose();
        Physics.SetContactListener(default); _contacts.Dispose(); Physics.Dispose(); _bpf.Dispose(); _pair.Dispose(); _bpl.Dispose(); _jobs.Dispose(); _temp.Dispose();
    }
}
