using System.Diagnostics;
using Brutal.Numerics;

namespace Knockdown;

/// <summary>Checks the breakage engine without a window.</summary>
static class Tests
{
    static int _bad; static void Check(bool ok, string s) { Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {s}"); if (!ok) _bad++; }

    public static int Run(string[] args)
    {
        var box = Poly.Box(new(0), new(1, 2, .3f)); Check(MathF.Abs(box.Volume - .6f) < 1e-4f, $"box volume {box.Volume}");
        var r = new Random(1); var seeds = Enumerable.Range(0, 20).Select(_ => new float3((float)r.NextDouble(), (float)r.NextDouble() * 2, (float)r.NextDouble() * .3f)).ToList();
        var cells = box.Voronoi(seeds, new(1)); Check(cells.Count == 20 && MathF.Abs(cells.Sum(c => c.Volume) - .6f) < 1e-3f, $"{cells.Count} shards keep the volume: {cells.Sum(c => c.Volume)}");
        Check(MathF.Abs(Poly.Contact(Poly.Box(new(0), new(1)), Poly.Box(new(1, .5f, 0), new(2, 1.5f, 1)), out _, out var n) - .5f) < 1e-3f && n.X > .9f, "flush contact area");

        World Fresh(out List<Car> cars) { Car.ResetSlots(); var sw = Stopwatch.StartNew(); var w = new World(new Fx()); cars = []; new Build(w).Town(cars); Console.WriteLine($"     town: {w.PieceCount} pieces, {w.Clusters.Count} bodies, {w.VertTop} verts, {sw.ElapsedMilliseconds} ms"); return w; }
        double worst = 0; void Go(World w, List<Car> cs, int steps, bool show = false) { worst = 0; double sum = 0; for (var i = 0; i < steps; i++) { foreach (var a in w.Assemblies) if (a.Solve is { } so) try { so.Wait(16); } catch { } w.Step(); w.Fx.Step(World.Dt); w.Edits.Clear(); w.Fx.Sounds.Clear(); foreach (var c in cs) c.Pose(); worst = Math.Max(worst, w.StepMs); sum += w.StepMs; if (show && i % 60 == 59) Console.WriteLine($"     {(i + 1) / 60}s moving {w.Moving} of {w.Dynamic}, step {w.StepMs:F1} ms (phys {w.PhysMs:F1}), broken {w.Broken}"); } Console.WriteLine($"     avg {sum / steps:F2} ms, worst {worst:F1} ms, moving {w.Moving}/{w.Dynamic}, pieces {w.PieceCount}"); }

        var w = Fresh(out var cars); Go(w, cars, 300, true);
        foreach (var a in w.Assemblies.Where(a => a.Job)) Check(a.Done < .02f, $"{a.Name} stands: lost {a.Done:P1}, solver {a.SolveIts} its, {a.Main?.P.Count} pieces");
        Check(cars.All(c => !c.Body.Dead && c.Body.Pose.P.Y is > -.15f and < .25f), $"cars rest on wheels, y {string.Join(" ", cars.Select(c => c.Body.Pose.P.Y.ToString("F2")))}, mass {string.Join(" ", cars.Take(3).Select(c => c.Body.Mass.ToString("F0")))}, parts {cars[0].Body.P.Count}, speed {cars.Max(c => c.Body.V.Length()):F2}");
        w.Assemblies.Where(a => a.Main is { Static: false } && a.Lost > 0).Take(5).ToList().ForEach(a => Console.WriteLine($"     broke at rest: {a.Name} {a.Done:P0}"));
        void Mats(Assembly a) => Console.WriteLine("     standing: " + string.Join(", ", (a.Main?.P ?? []).GroupBy(p => p.M).Select(g => $"{g.Key} {g.Count()}")) + $" | home {w.Pieces.Count(p => p?.Asm == a && p.Home)} away {w.Pieces.Count(p => p?.Asm == a && !p.Home)} worst {a.Worst:F1} its {a.SolveIts} ms {a.SolveMs:F0}");
        void Bring(string name, params (float x, float y, float z, float r, float p)[] bombs)
        {
            var a = w.Assemblies.First(a => a.Name == name); foreach (var b in bombs) w.Explode(new(b.x, b.y, b.z), b.r, b.p); Console.WriteLine($"     {name} right after: {a.Done:P0}"); Mats(a); Go(w, cars, 480, true); Mats(a); Check(a.Done > .5f, $"{name} comes down: {a.Done:P0}, stress {a.Worst:F2}");
        }
        Bring("Smokestack", (32.6f, 1, 17, 3.4f, 1)); Bring("Office block", (9.9f, 1.2f, -10.8f, 4, 1), (14.1f, 1.2f, -10.8f, 4, 1), (18.5f, 1.2f, -10.8f, 4, 1), (22.8f, 1.2f, -10.8f, 4, 1)); Bring("Brick apartments", (-25, 1, -10, 4.5f, 1), (-19, 1, -10, 4.5f, 1), (-13, 1, -10, 4.5f, 1));
        Bring("Water tower", (-33.1f, 1, -12.1f, 3.5f, 1), (-36.9f, 1, -12.1f, 3.5f, 1));
        Go(w, cars, 300); w.Dispose(); Console.WriteLine(_bad == 0 ? "all good" : $"{_bad} failed"); return _bad;
    }
}
