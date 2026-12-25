using System.Diagnostics;
using Brutal.Numerics;

namespace Knockdown;

/// <summary>Where the simulation thread spends its time. Each part counts only its own work, not that of parts it calls. Off unless a check turns it on.</summary>
public static class Prof
{
    public static bool On; public static readonly Dictionary<string, double> Now = [], Sum = [], Slow = []; static readonly Stack<string> _in = new(); static long _t; [ThreadStatic] static bool _mine;
    public static void Start() { On = _mine = true; Now.Clear(); Sum.Clear(); Slow.Clear(); _in.Clear(); _t = Stopwatch.GetTimestamp(); }
    static void Tally() { var t = Stopwatch.GetTimestamp(); if (_in.TryPeek(out var k)) Now[k] = Now.GetValueOrDefault(k) + Stopwatch.GetElapsedTime(_t, t).TotalMilliseconds; _t = t; }
    public readonly ref struct Span(bool on) { public void Dispose() { if (!on) return; Tally(); _in.Pop(); } }
    public static Span In(string k) { if (!On || !_mine) return new(false); Tally(); _in.Push(k); return new(true); }
    public static void End(double ms, double slow) { foreach (var (k, v) in Now) { Sum[k] = Sum.GetValueOrDefault(k) + v; if (ms > slow) Slow[k] = Slow.GetValueOrDefault(k) + v; } Now.Clear(); }
}

/// <summary>The same demolition every time, timed step by step: charges under the office and the flats, then meteors into what is left.</summary>
public static class Bench
{
    public static int Run(bool town = false)
    {
        var w = new World(new Fx()); var cars = new List<Car>(); Car.ResetSlots(); new Build(w).Town(cars); for (var i = 0; i < 60; i++) { w.Step(); w.Edits.Clear(); }
        GC.Collect(); GC.WaitForPendingFinalizers(); var gc = (GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2)); var pause = GC.GetTotalPauseDuration(); var mem = GC.GetTotalAllocatedBytes(); Prof.Start(); var all = new List<double>(); var moving = 0; double load = 0, bodies = 0;
        for (var i = 0; i < (town ? 3600 : 1500); i++)
        {
            foreach (var a in w.Assemblies) if (a.Solve is { } s) try { s.Wait(200); } catch { }
            var t = Stopwatch.GetTimestamp(); w.Fx.Step(World.Dt);
            if (town) { if (i < 2700 && i % 45 == 0) { var hit = w.Assemblies.Where(a => a.Main is { Dead: false, Static: true }).OrderBy(a => a.Done).FirstOrDefault(); if (hit != null) w.Explode((hit.Min + hit.Max) * .5f * new float3(1, .3f, 1) + new float3(w.R(-.3f, .3f), 0, w.R(-.3f, .3f)) * (hit.Max - hit.Min), 8.5f, 1.7f); } }
            else if (i < 100 && i % 25 == 0) w.Explode(new(9.8f + i / 25 * 4.35f, 1.2f, -10.8f), 4.2f, 1.35f);
            if (!town && i is >= 420 and < 520 && i % 25 == 20) w.Explode(new(-24 + (i - 420) / 25 * 3.6f, 1.2f, -10.2f), 4.2f, 1.35f);
            if (!town && i >= 900 && i < 1200 && i % 60 == 0) w.Explode(new(12 + (i - 900) / 60 * 2.5f, 2, -14), 8.5f, 1.7f);
            w.Step(); var ms = Stopwatch.GetElapsedTime(t).TotalMilliseconds; all.Add(ms); Prof.End(ms, 1000.0 / 60); w.Edits.Clear(); w.Fx.Sounds.Clear(); if (w.Moving > 4000) { load += w.PhysMs; bodies += w.Moving; } moving = Math.Max(moving, w.Moving); if (i % 100 == 99 || ms > 60) Console.WriteLine($"    step {i}: {ms:F0} ms (physics {w.PhysMs:F0}), moving {w.Moving}, loose {w.Dynamic}, pieces {w.PieceCount}"); foreach (var c in cars) c.Pose();
        }
        var o = all.Order().ToList(); Console.WriteLine($"avg {all.Average():F2} ms, median {o[o.Count / 2]:F1}, 95th {o[o.Count * 95 / 100]:F1}, 99th {o[o.Count * 99 / 100]:F1}, worst {o[^1]:F1}; {all.Count(m => m > 1000.0 / 60)} steps over 16.7 ms, late by {all.Sum(m => Math.Max(0, m - 1000.0 / 60)):F0} ms; most moving {moving}, loose bodies {w.Dynamic}, resting {w.Resting}, pieces {w.PieceCount}, verts {w.VertTop}, office {w.Assemblies.First(a => a.Name == "Office block").Done:P0} flats {w.Assemblies.First(a => a.Name == "Brick apartments").Done:P0}");
        Console.WriteLine($"  under load: {load / bodies * 1000:F2} us of physics for each moving body");
        Console.WriteLine($"  garbage: {GC.CollectionCount(0) - gc.Item1}/{GC.CollectionCount(1) - gc.Item2}/{GC.CollectionCount(2) - gc.Item3} collections, paused {(GC.GetTotalPauseDuration() - pause).TotalMilliseconds:F0} ms, {(GC.GetTotalAllocatedBytes() - mem) / 1e6:F0} MB");
        foreach (var c in w.Clusters.Where(c => c is { Dead: false, Active: true } && c.V.Length() > 12).Take(12)) Console.WriteLine($"    fast {c.P[0].M} r {c.Radius:F2} {c.Mass:F2} kg age {c.Age} at {c.WCom.X:F1} {c.WCom.Y:F1} {c.WCom.Z:F1} v {c.V.X:F0} {c.V.Y:F0} {c.V.Z:F0} thin {c.P[0].Geo.Volume / (c.Radius * c.Radius):F4}");
        { var a = w.Clusters.Where(c => c is { Dead: false, Active: true }).ToList(); string Q(IEnumerable<float> x) { var s = x.Order().ToList(); return s.Count == 0 ? "-" : string.Join(" ", new[] { .1f, .5f, .8f, .9f, .97f, .99f, .999f, 1 }.Select(q => s[(int)((s.Count - 1) * q)].ToString("F3"))); } Console.WriteLine($"    awake {a.Count}, resting {a.Count(c => c.Idle > 40)}; speed 10..100%: {Q(a.Select(c => c.V.Length()))}; spin {Q(a.Select(c => c.W.Length()))}"); foreach (var g in a.Where(c => c.Idle <= 40).GroupBy(c => (c.P[0].M, c.Small)).OrderByDescending(g => g.Count()).Take(6)) Console.WriteLine($"      restless {g.Key} {g.Count()} speed {Q(g.Select(c => c.V.Length()))}"); }
        foreach (var g in w.Clusters.Where(c => !c.Dead && !c.Static && c.P.Count > 0).GroupBy(c => c.P.Count > 1 ? "joined" : c.P[0].M.ToString()).OrderByDescending(g => g.Count())) Console.WriteLine($"    {g.Key}: {g.Count()} bodies, by share of a normal shard: under .25 {g.Count(c => c.P[0].Geo.Volume < .25f * Stuff.Of(c.P[0].M).MinVol)}, under .5 {g.Count(c => c.P[0].Geo.Volume < .5f * Stuff.Of(c.P[0].M).MinVol)}, under 1 {g.Count(c => c.P[0].Geo.Volume < Stuff.Of(c.P[0].M).MinVol)}, awake {g.Count(c => c.Active)}");
        Console.WriteLine("  all steps, ms:  " + string.Join(", ", Prof.Sum.OrderByDescending(k => k.Value).Take(14).Select(k => $"{k.Key} {k.Value:F0}"))); Console.WriteLine("  slow steps, ms: " + string.Join(", ", Prof.Slow.OrderByDescending(k => k.Value).Take(14).Select(k => $"{k.Key} {k.Value:F0}"))); w.Dispose(); return 0;
    }
}
