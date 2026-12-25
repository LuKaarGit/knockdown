using Brutal.JoltApi;
using Brutal.Numerics;

namespace Knockdown;

/// <summary>
/// Rubble that has come to rest. Jolt sleeps touching bodies only all together, so in one big heap a single shaking splinter keeps
/// ten thousand still bricks awake. Here a piece that lies still is fixed where it lies, and costs nothing from then on. It is let go
/// again as soon as it matters: something hits it, a blast reaches it, something heavy is about to run into it, or what lay next to
/// it has moved away. That last rule passes from piece to piece, so a heap whose foot is dug out still slides.
/// </summary>
public sealed partial class World
{
    public int Resting; public int Tick => _tick; readonly Dictionary<(int, int, int), List<Cluster>> _grid = []; readonly List<Cluster> _large = [], _found = [];
    static int Cell(float x) => (int)MathF.Floor(x);
    List<Cluster> Shelf(Cluster c, bool make)
    {
        if (c.Radius > .9f) return _large; var p = c.WCom; var k = (Cell(p.X), Cell(p.Y), Cell(p.Z)); if (!_grid.TryGetValue(k, out var l) && make) _grid[k] = l = []; return l!;
    }

    void Freeze(Cluster c)
    {
        if (c.Frozen || c.Dead || c.Static || c.Car != null) return;
        Bodies.SetMotionType(c.Body, MotionType.Static, Activation.DontActivate); c.Frozen = true; c.V = c.W = float3.Zero; c.Active = false; var l = Shelf(c, true); c.Shelf = l; l.Add(c); Resting++;
    }
    void Unshelve(Cluster c) { c.Frozen = false; c.Shelf!.Remove(c); c.Shelf = null; Resting--; }
    public void Thaw(Cluster c, float limit = .4f)
    {
        c.Idle = 0; c.Stuck = false; c.Home = new(1e6f); if (!c.Frozen) return; Unshelve(c); Bodies.SetMotionType(c.Body, MotionType.Dynamic, Activation.Activate);
        // Jolt still remembers how hard the heap pressed on this piece when it was last awake, and would fling a light one away with that.
        Bodies.SetMaxLinearVelocity(c.Body, limit); c.When = _tick; c.Held = true; c.Limit = limit;
    }

    int _look;
    // And to be certain, a few resting pieces are looked at in every step: any that touches nothing is let go.
    void Audit() { for (var i = 0; i < 6 && Clusters.Count > 0; i++) { _look = (_look + 1) % Clusters.Count; var c = Clusters[_look]; if (c.Frozen && !c.Dead && c.P.Count < 9 && !Touches(c)) Thaw(c); } }

    /// <summary>Fix whatever has come to rest. Something in free fall is never still for longer than a step, so nothing gets stuck in the air.</summary>
    void Rest()
    {
        // The more is moving, the sooner a piece that has all but stopped is taken as stopped.
        var wait = Moving > 9000 ? 8 : Moving > 5000 ? 18 : 45; var slow = Moving > 5000 ? .012f : .0025f;
        foreach (var c in _awake)
            if (!c.Dead && c.Car == null && c.Age > 20 && (c.Idle > (c.P.Count > 8 ? 95 : wait) && c.V.LengthSquared() < slow || c.Stuck && c.V.Y > -.12f)) Freeze(c);
    }

    // What has started to move takes the ground away from its neighbours, and what is heavy and fast must not find a wall of stone where there is only loose rubble.
    void Stir(Cluster c, bool fresh)
    {
        if (c.Held) { var n = _tick - c.When; c.Held = n < 12; Bodies.SetMaxLinearVelocity(c.Body, c.Held ? c.Limit + .3f * n : 120); }
        if (!c.Loose && c.Idle >= 6) { c.Loose = true; c.From = c.WCom; }   // something may come to rest on it, so it has to say when it leaves
        if (fresh && c.Age > 2) { c.Loose = true; c.From = c.WCom; }
        if (c.Loose && float3.DistanceSquared(c.WCom, c.From) > .03f * .03f) { c.Loose = false; var e = new float3(c.Radius * .8f + .05f); _wake.Add((c.From - e, c.From + e)); }
        if (c.Mass < 40 && c.Car == null || c.V.LengthSquared() < (c.Car != null ? .25f : 6)) return;
        var a = c.WCom; var b = a + c.V * (Dt * 3); var r = new float3(c.Radius * .8f); _wake.Add((float3.Min(a, b) - r, float3.Max(a, b) + r));
    }

    // Jolt does not wake what lies on a body that was taken away, so rubble would sleep on in mid-air.
    readonly List<(float3 lo, float3 hi)> _wake = [];
    void Unrest(float3 lo, float3 hi) => _wake.Add((lo - new float3(.25f), hi + new float3(.25f)));
    void Wake()
    {
        if (_wake.Count == 0) return; _found.Clear();
        static bool Near(Cluster c, float3 lo, float3 hi) { var p = c.WCom; return (float3.Clamp(p, lo, hi) - p).LengthSquared() < c.Radius * c.Radius; }
        foreach (var (lo, hi) in _wake)
        {
            foreach (var c in _large) if (Near(c, lo, hi)) _found.Add(c);
            int x0 = Cell(lo.X - .9f), x1 = Cell(hi.X + .9f), y0 = Cell(lo.Y - .9f), y1 = Cell(hi.Y + .9f), z0 = Cell(lo.Z - .9f), z1 = Cell(hi.Z + .9f);
            for (var x = x0; x <= x1; x++) for (var y = y0; y <= y1; y++) for (var z = z0; z <= z1; z++) if (_grid.TryGetValue((x, y, z), out var l)) foreach (var c in l) if (Near(c, lo, hi)) _found.Add(c);
        }
        foreach (var c in _found) if (c.Frozen && !c.Dead) Thaw(c);
        foreach (var c in Clusters)
        {
            if (c.Dead || c.Static || c.Active || c.Frozen) continue;
            foreach (var (lo, hi) in _wake) if (Near(c, lo, hi)) { Thaw(c); Bodies.ActivateBody(c.Body); break; }
        }
        _wake.Clear();
    }
}
