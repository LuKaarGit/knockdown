using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;
using System.Text;
using Brutal.Numerics;

namespace Knockdown;

[StructLayout(LayoutKind.Sequential)] public struct PosePair { public Pose Cur, Prev; }

/// <summary>
/// The game without a window, for the browser. The page (web/page/main.js) draws, plays sounds and reads the mouse and keys; this side
/// runs the world and hands every finished step over through one block of shared memory. The numbers in S below are the same in main.js.
/// </summary>
[SupportedOSPlatform("browser")]
public static unsafe partial class Web
{
    // Page to game: 0 pause, 1 title, 2 slow, 3 x, 4 z, 5 yaw, 6 pitch, 7 buttons, 8 commands written, 9 commands read, 16..79 command ring (kind, value).
    // Game to page: 100 newest frame (+4 when unseen), 101 mesh blocks written, 102 mesh blocks read, 103 their list, 104 sounds written, 105 their list, 106 loading, 110..112 the three frames.
    static int* S; static float* Sf => (float*)S; const int Blocks = 4096, Sounds = 256; static int* _blocks; static float* _sounds;
    struct Buf { public int* H; public PosePair* Poses; public PieceGpu* Pieces; public PartGpu* Parts; public ChipGpu* Chips; public LightGpu* Lights; public float4* Scorch; }
    static readonly Buf[] _f = new Buf[3]; static int _back = 2, _seq, _epoch, _freed; static Game _game = null!; static float3 _lastPos; static float _attract = 3; static double _simSpeed = 1, _stepMs; static readonly PartGpu[] _parts = new PartGpu[Fx.MaxParts]; static readonly ChipGpu[] _chips = new ChipGpu[Fx.MaxChips]; static readonly LightGpu[] _lights = new LightGpu[Fx.MaxLights];

    [JSImport("ready", "page")] static partial void Ready(int shared, string about);

    static T* New<T>(int n) where T : unmanaged => (T*)NativeMemory.AllocZeroed((nuint)(n * (long)sizeof(T)));

    public static void Setup()
    {
        S = New<int>(256); Sf[2] = 1; S[1] = 1; S[103] = (int)(_blocks = New<int>(Blocks * 2)); S[105] = (int)(_sounds = New<float>(Sounds * 6));
        for (var i = 0; i < 3; i++) { ref var f = ref _f[i]; f = new Buf { H = New<int>(64), Poses = New<PosePair>(World.MaxSlots), Pieces = New<PieceGpu>(World.MaxPieces), Parts = New<PartGpu>(Fx.MaxParts), Chips = New<ChipGpu>(Fx.MaxChips), Lights = New<LightGpu>(Fx.MaxLights), Scorch = New<float4>(Fx.MaxScorch) }; var h = f.H; h[0] = (int)f.Poses; h[1] = (int)f.Pieces; h[2] = (int)f.Parts; h[3] = (int)f.Chips; h[4] = (int)f.Lights; h[5] = (int)f.Scorch; S[110 + i] = (int)h; }
        S[100] = 1; _front0 = 0; _game = new Game(0); _lastPos = _game.Pos; Publish(1 / 60.0);
    }
    static int _front0;

    /// <summary>What the page needs once: the jobs, the tools, and where every sound lies in memory.</summary>
    public static string About()
    {
        var c = System.Globalization.CultureInfo.InvariantCulture; var b = new StringBuilder("{\"jobs\":["); string N(double v) => v.ToString("R", c);
        b.AppendJoin(',', Game.Jobs.Select((j, i) => $"{{\"name\":\"{j.Name}\",\"goal\":\"{j.Goal}\",\"target\":\"{j.Target}\",\"percent\":{N(j.Percent)},\"money\":{N(j.Money)},\"seconds\":{N(j.Seconds)},\"yaw\":{N(Game.StartYaw(i))}}}")); b.Append("],\"tools\":["); b.AppendJoin(',', Game.ToolNames.Select(t => $"\"{t}\""));
        var y = new Synth(); string P(float[] f) { var p = New<float>(f.Length); f.AsSpan().CopyTo(new Span<float>(p, f.Length)); return $"[{(int)p},{f.Length}]"; }
        b.Append("],\"bank\":["); b.AppendJoin(',', Enum.GetValues<Snd>().Select(s => { var k = y.Bank[s]; return $"{{\"b\":[{string.Join(',', k.B.Select(P))}],\"gain\":{N(k.Gain)},\"ref\":{N(k.Ref)},\"len\":{N(k.Len)}}}"; }));
        b.Append($"],\"rumble\":{P(y.Rumble)},\"wind\":{P(y.Wind)},\"engine\":{P(y.Engine)},\"hand\":{Game.HandSlot},\"cores\":{Environment.ProcessorCount}}}"); return b.ToString();
    }

    static Input Read() { var k = S[7]; return new Input { X = Sf[3], Z = Sf[4], Yaw = Sf[5], Pitch = Sf[6], Jump = (k & 1) != 0, Up = (k & 1) != 0, Run = (k & 2) != 0, Fire = (k & 4) != 0, Alt = (k & 8) != 0, Down = (k & 16) != 0 }; }

    static void Commands()
    {
        while (S[9] != Volatile.Read(ref S[8]))
        {
            var i = 16 + (S[9] & 31) * 2; int kind = S[i], v = S[i + 1]; Volatile.Write(ref S[9], S[9] + 1);
            if (kind == 1) { Volatile.Write(ref S[106], 1); _game.Load(v); _lastPos = _game.Pos; _epoch++; _attract = 3; Publish(1 / 60.0); Volatile.Write(ref S[106], 0); }
            else if (kind == 2) { if (_game.Ammo[v] != 0 || v == 2 && _game.Charges.Count > 0) { if (_game.Tool != (Tool)v) _game.Kick = 1.6f; _game.Tool = (Tool)v; } }
            else if (kind == 3) _game.Use();
            else if (kind == 4) { _game.Fly = !_game.Fly; _game.Vel = default; }
        }
    }

    static void OneStep(double wall)
    {
        var slow = Math.Max(.05f, Sf[2]); _simSpeed += (World.Dt / wall / slow - _simSpeed) * .1; var i = Read();
        if (S[1] != 0)
        {
            i = default; if ((_attract -= World.Dt) < 0) { _attract = 5.5f; var a = _game.W.Assemblies.Where(a => a.Job && a.Done < .5f).ToList(); if (a.Count > 0) { var g = a[_game.Rng.Next(a.Count)]; var s = _game.Rng.Next(4); var p = new float3(s == 0 ? g.Min.X : s == 1 ? g.Max.X : float.Lerp(g.Min.X, g.Max.X, (float)_game.Rng.NextDouble()), 1.5f, s == 2 ? g.Min.Z : s == 3 ? g.Max.Z : float.Lerp(g.Min.Z, g.Max.Z, (float)_game.Rng.NextDouble())); _game.W.Explode(p, 5.5f, 1.4f); } }
        }
        _game.Tick(i); Publish(wall);
    }

    static void Publish(double interval)
    {
        ref var f = ref _f[_back]; var g = _game; var w = g.W; var h = f.H; var hf = (float*)h; var poses = f.Poses; for (var i = 0; i < w.SlotTop; i++) { poses[i].Cur = w.Cur[i]; poses[i].Prev = w.Prev[i]; } w.Gpu.AsSpan(0, w.PieceTop).CopyTo(new Span<PieceGpu>(f.Pieces, World.MaxPieces));
        int pn = g.Fx.Write(_parts), cn = g.Fx.Write(_chips), ln = g.Fx.Write(_lights); _parts.AsSpan(0, pn).CopyTo(new Span<PartGpu>(f.Parts, Fx.MaxParts)); _chips.AsSpan(0, cn).CopyTo(new Span<ChipGpu>(f.Chips, Fx.MaxChips)); _lights.AsSpan().CopyTo(new Span<LightGpu>(f.Lights, Fx.MaxLights)); g.Fx.Scorch.AsSpan().CopyTo(new Span<float4>(f.Scorch, Fx.MaxScorch));
        var sn = S[104]; foreach (var s in g.Fx.Sounds) { var p = _sounds + (sn++ & Sounds - 1) * 6; p[0] = (int)s.S; p[1] = s.At.X; p[2] = s.At.Y; p[3] = s.At.Z; p[4] = s.Gain; p[5] = s.Pitch; } g.Fx.Sounds.Clear(); Volatile.Write(ref S[104], sn);
        Mesh(w.Edits); _stepMs += (w.StepMs - _stepMs) * .2;
        h[8] = w.SlotTop; h[9] = w.PieceTop; h[10] = w.VertTop; h[11] = pn; h[12] = cn; h[13] = ln; h[14] = _seq; h[15] = _epoch; h[16] = g.JobIndex; h[17] = w.Moving; h[18] = w.Dynamic; h[19] = w.Broken; h[20] = w.PieceCount; h[21] = g.Charges.Count; h[22] = (int)g.Tool; h[23] = (g.Fly ? 1 : 0) | (g.Won ? 2 : 0) | (g.Lost ? 4 : 0) | (g.Driving != null ? 8 : 0) | (g.Driving == null && g.NearCar() != null ? 16 : 0); for (var i = 0; i < 5; i++) h[24 + i] = g.Ammo[i];
        hf[30] = (float)interval; hf[31] = (float)_stepMs; hf[32] = (float)w.Damage; hf[33] = (float)g.Combo; var prev = float3.Distance(_lastPos, g.Pos) > 3 ? g.Pos : _lastPos; _lastPos = g.Pos; Put(hf + 34, g.Pos); Put(hf + 37, prev); hf[40] = g.Fx.Shake; hf[41] = g.Swing; hf[42] = g.Kick; hf[43] = g.Bob; hf[44] = g.Time; hf[45] = g.Left; hf[46] = g.TargetDone; hf[47] = g.EndTime; hf[48] = (float)_simSpeed; h[49] = -1;
        if (g.Driving is { } c) { h[49] = c.Body.Slot; Put(hf + 50, c.Fwd); Put(hf + 53, c.Body.V); hf[56] = c.Rpm; hf[57] = c.Hp; var d = Game.Dir(Sf[5], Sf[6]); var o = c.Body.WCom + new float3(0, 1.1f, 0) - d * 2.7f; hf[58] = w.Ray(o, -d, 4.4f, out var at, out _, out _, out _) ? 2.6f + float3.Distance(o, at) : 7.1f; }
        *(double*)(h + 60) = Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency; _back = Interlocked.Exchange(ref S[100], _back | 4) & 3;
    }
    static void Put(float* p, float3 v) { p[0] = v.X; p[1] = v.Y; p[2] = v.Z; }

    /// <summary>New and changed shapes go over in one block: how many there are, then for each its place and length, then the points. The page says when it is done with a block.</summary>
    static void Mesh(List<MeshEdit> edits)
    {
        for (var done = Volatile.Read(ref S[102]); _freed != done; _freed++) NativeMemory.Free((void*)_blocks[(_freed & Blocks - 1) * 2]);
        if (edits.Count == 0) return; long n = 0; foreach (var e in edits) n += e.Data.Length; var size = 4 + edits.Count * 8 + n * sizeof(Vtx); var b = (int*)NativeMemory.Alloc((nuint)size); *b = edits.Count; var at = (Vtx*)(b + 1 + edits.Count * 2); var k = 1;
        foreach (var e in edits) { b[k++] = e.Start; b[k++] = e.Data.Length; e.Data.AsSpan().CopyTo(new Span<Vtx>(at, e.Data.Length)); at += e.Data.Length; } edits.Clear();
        var i = S[101]; _blocks[(i & Blocks - 1) * 2] = (int)b; _blocks[(i & Blocks - 1) * 2 + 1] = ++_seq; Volatile.Write(ref S[101], i + 1);
    }
    static bool Full => S[101] - Volatile.Read(ref S[102]) > Blocks - 64;

    static long _next, _last;
    /// <summary>One turn of the clock: do a step if one is due. Says whether there was anything to do.</summary>
    static bool Turn()
    {
        Commands(); var slow = Math.Max(.05f, Sf[2]); var step = (long)(Stopwatch.Frequency * World.Dt / slow); var now = Stopwatch.GetTimestamp(); if (S[0] != 0 || Full) { _next = _last = now; return false; }
        if (_next - now > step) _next = now + step; if (now < _next) return false;
        // When a step takes longer than its slot the world slows down smoothly instead of skipping.
        _next = now - _next > step ? now + step / 8 : _next + step; var wall = Stopwatch.GetElapsedTime(_last, now).TotalSeconds; _last = now; OneStep(Math.Clamp(Math.Max(wall, World.Dt / slow), World.Dt, .25)); return true;
    }

#if ONE_THREAD
    /// <summary>Without spare cores the page calls this before each picture.</summary>
    [JSExport] public static void Pump() { if (Turn() && Stopwatch.GetElapsedTime(_last).TotalMilliseconds < 5) Turn(); }
    public static void Loop() { }
#else
    public static void Loop() { while (true) { if (!Turn()) { var left = Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), _next).TotalMilliseconds; if (S[0] != 0 || left > 2) Thread.Sleep(1); else Thread.SpinWait(50); } } }
#endif

    public static void Tell(string about) => Ready((int)S, about);
}

[SupportedOSPlatform("browser")]
static class Start
{
    public static async Task<int> Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "bench") { await Task.Run(() => Bench.Run()); return 0; }
#if ONE_THREAD
        Web.Setup(); Web.Tell(Web.About()); await Task.Delay(-1); return 0;
#else
        string? about = null; Exception? bad = null; var end = new TaskCompletionSource(); var up = new TaskCompletionSource();
        new Thread(() => { try { Web.Setup(); about = Web.About(); up.SetResult(); Web.Loop(); } catch (Exception e) { bad = e; up.TrySetResult(); end.TrySetResult(); } }, 16 << 20) { Name = "Simulation" }.Start();
        await up.Task; if (bad == null) { Web.Tell(about!); await end.Task; } throw new InvalidOperationException($"The simulation stopped: {bad}");
#endif
    }
}
