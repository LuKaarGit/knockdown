using Brutal.JoltApi;
using Brutal.Numerics;

namespace Knockdown;

public enum Tool { Hammer, Rocket, Charge, Ball, Bomb, Pistol, Rifle }
public struct Input { public float X, Z, Yaw, Pitch; public bool Jump, Run, Fire, Alt, Up, Down; }
public sealed record Job(string Name, string Goal, string Target, float Percent, double Money, float Seconds, int[] Ammo);

/// <summary>The rules: walking, driving, tools, fuel and fire, and what counts as a finished job. Runs on the simulation thread.</summary>
public sealed class Game : IDisposable
{
    public static readonly Job[] Jobs =
    [
        new("FREE WRECK", "No limits. Break the town.", "", 0, 0, 0, [-1, -1, -1, -1, -1, -1, -1]),
        new("WARM UP", "Flatten the log cabin", "Log cabin", .60f, 0, 0, [-1, 2, 0, 2, 0, -1, 120]),
        new("TIMBER", "Drop the smokestack with three charges", "Smokestack", .70f, 0, 0, [-1, 0, 3, 0, 0, -1, 60]),
        new("OFFICE PARTY", "Bring down the office block with six charges", "Office block", .50f, 0, 0, [-1, 0, 6, 0, 0, -1, 90]),
        new("RUSH HOUR", "Do $1,400,000 of damage in 60 seconds", "", 0, 1_400_000, 60, [-1, 12, 10, 8, 2, -1, 240]),
    ];
    public static readonly string[] ToolNames = ["Hammer", "Rockets", "Charges", "Wrecking ball", "Meteor", "Pistol", "Rifle"];
    const float Eye = 1.68f; static readonly float[] Cool = [.48f, .85f, .22f, .7f, 1.4f, .13f, .095f];

    public const int ToolCount = 7; public World W; public readonly Fx Fx = new(); public List<Car> Cars = []; public int JobIndex; public float Time, Left; public int[] Ammo = new int[ToolCount]; public Tool Tool = Tool.Rocket; public bool Fly, Won, Lost; public float EndTime;
    public float3 Pos, Vel; public float3 View; public float Swing = 9, Kick, Bob, StepUp; public Car? Driving; public double BestCombo, Combo; float _comboT; double _lastDamage; float _cool, _stepDist, _reach; bool _grounded, _wasFire, _wasAlt, _wasJump;
    CharacterVirtual _me; Shape _meShape; bool _has; Assembly? _target; public float TargetDone => _target?.Done ?? 0; public readonly Random Rng = new(9);

    sealed class Rocket { public float3 P, V; public float T; public int Slot; }
    public sealed class Charge { public Cluster? On; public float3 L; public floatQuat Q; public float3 At; public int Slot; public float Fuse = -1; public float3 Into; }
    readonly List<Rocket> _rockets = []; public readonly List<Charge> Charges = []; readonly List<(float T, float3 At, float R, float P)> _booms = []; readonly List<(Piece P, float T)> _fuses = []; readonly Stack<int> _rSlots = new(), _cSlots = new();
    readonly List<Piece> _burning = [];

    public Game(int job) { W = null!; Load(job); }

    public void Load(int job)
    {
        if (W != null) { if (_has) { _me.Dispose(); _meShape.Dispose(); _has = false; } foreach (var c in Cars) c.Detach(); W.Dispose(); }
        Fx.Clear(); _rockets.Clear(); Charges.Clear(); _booms.Clear(); _fuses.Clear(); _burning.Clear(); Cars = []; Driving = null; Car.ResetSlots(); W = new World(Fx); var b = new Build(W); b.Town(Cars); W.OnHurt = Hurt;
        JobIndex = job; var j = Jobs[job]; Ammo = [.. j.Ammo]; Left = j.Seconds; Time = 0; Won = Lost = false; EndTime = _reach = 0; Combo = BestCombo = _lastDamage = 0; _target = W.Assemblies.FirstOrDefault(a => a.Name == j.Target); Fly = false;
        Pos = job switch { 1 => new(-38, .1f, 27), 2 => new(24, .1f, 28.5f), 3 => new(8, .1f, 1.5f), _ => Build.Spawn }; Vel = default; Tool = Ammo[1] != 0 ? Tool.Rocket : Ammo[2] != 0 ? Tool.Charge : Tool.Hammer;
        Props();
        using var cap = CapsuleShapeSettings.Create(.55f, .32f, default); using var cs = cap.CreateShape(); using var off = RotatedTranslatedShapeSettings.Create(new float3(0, .87f, 0), floatQuat.Identity, cs); _meShape = off.CreateShape();
        using var s = CharacterVirtualSettings.Create(); s.SetShape(_meShape); s.SetMass(90); s.SetMaxStrength(260); s.SetMaxSlopeAngle(.95f); s.SetUp(float3.UnitY); s.SetSupportingVolume(Plane.Create(float3.UnitY, -.3f));
        _me = CharacterVirtual.Create(s, Pos, floatQuat.Identity, W.Physics); _has = true; for (var i = 0; i < 90; i++) W.Step(); foreach (var c in Cars) c.Pose(true); W.Damage = 0; W.Broken = 0;
    }

    public static float StartYaw(int job) => job switch { 1 => -MathF.PI / 2, 2 => -2.45f, 3 => -MathF.PI / 2 - .35f + .9f, _ => -MathF.PI / 2 - .25f };

    // Held tools and small flying things are drawn like everything else, from fixed body slots whose pose is set by hand.
    public const int HandSlot = 1; // + tool index
    void Props()
    {
        _rSlots.Clear(); _cSlots.Clear(); void P(Poly g, Mat m, uint c, int slot) { var p = W.AddPiece(g, m, c, null, null, null, 0)!; p.Home = false; W.Gpu[p.Id].Body = (uint)slot; }
        static float3 F(float x, float y, float z) => new(x, y, z); var steel = Build.Rgb(150, 154, 160); var dark = Build.Rgb(38, 42, 46); var red = Build.Rgb(206, 60, 36); var yellow = Build.Rgb(232, 176, 40);
        // Hands: -z is forward, origin at the grip.
        P(Poly.Cylinder(F(0, -.35f, 0), F(0, .52f, 0), .017f, .02f, 10), Mat.Wood, Build.Rgb(190, 140, 84), 1); P(Poly.Prism([F(-.045f, .47f, -.15f), F(.045f, .47f, -.15f), F(.055f, .53f, -.15f), F(.045f, .60f, -.15f), F(-.045f, .60f, -.15f), F(-.055f, .53f, -.15f)], [F(-.045f, .47f, .15f), F(.045f, .47f, .15f), F(.055f, .53f, .15f), F(.045f, .60f, .15f), F(-.045f, .60f, .15f), F(-.055f, .53f, .15f)]), Mat.Steel, steel, 1);
        P(Poly.Cylinder(F(0, 0, .34f), F(0, 0, -.52f), .062f, .058f, 16), Mat.Dark, Build.Rgb(72, 86, 66), 2); P(Poly.Cylinder(F(0, 0, -.52f), F(0, 0, -.60f), .06f, .082f, 16), Mat.Dark, dark, 2); P(Poly.Cylinder(F(0, 0, .34f), F(0, 0, .44f), .064f, .088f, 16), Mat.Dark, dark, 2); P(Poly.Box(F(-.02f, -.17f, -.12f), F(.02f, -.05f, -.06f)), Mat.Dark, dark, 2); P(Poly.Box(F(-.02f, -.15f, .08f), F(.02f, -.05f, .13f)), Mat.Dark, dark, 2); P(Poly.Box(F(-.1f, .02f, -.2f), F(-.055f, .1f, -.06f)), Mat.Dark, dark, 2); P(Poly.Cylinder(F(0, 0, -.58f), F(0, 0, -.72f), .045f, .008f, 12), Mat.Paint, red, 2);
        P(Poly.Box(F(-.05f, -.09f, -.03f), F(.05f, .09f, .03f)), Mat.Paint, yellow, 3); P(Poly.Box(F(-.03f, .02f, .03f), F(.03f, .06f, .036f)), Mat.Lamp, Build.Rgb(255, 60, 40), 3); P(Poly.Cylinder(F(.03f, .09f, 0), F(.03f, .22f, 0), .006f, .004f, 6), Mat.Dark, dark, 3); P(Poly.Cylinder(F(0, -.03f, .03f), F(0, -.03f, .045f), .024f, .024f, 12), Mat.Paint, red, 3);
        P(Poly.Cylinder(F(0, 0, .25f), F(0, 0, -.45f), .10f, .10f, 18), Mat.Paint, yellow, 4); P(Poly.Cylinder(F(0, 0, -.45f), F(0, 0, -.52f), .115f, .115f, 18), Mat.Dark, dark, 4); P(Poly.Cylinder(F(0, 0, .25f), F(0, 0, .33f), .115f, .06f, 18), Mat.Dark, dark, 4); P(Poly.Box(F(-.025f, -.22f, .02f), F(.025f, -.09f, .08f)), Mat.Dark, dark, 4); P(Poly.Ball(F(0, 0, -.47f), .08f, 6, 12), Mat.Steel, dark, 4);
        P(Poly.Box(F(-.09f, -.06f, -.07f), F(.09f, .06f, .07f)), Mat.Dark, dark, 5); P(Poly.Box(F(-.07f, .06f, -.055f), F(.07f, .064f, .055f)), Mat.Lamp, Build.Rgb(255, 120, 40), 5); P(Poly.Cylinder(F(.06f, .06f, -.05f), F(.06f, .24f, -.05f), .007f, .004f, 6), Mat.Dark, dark, 5);
        var gun = Build.Rgb(46, 48, 52); var worn = Build.Rgb(120, 124, 130); void B(float x0, float y0, float z0, float x1, float y1, float z1, Mat m, uint c, int s) => P(Poly.Box(F(x0, y0, z0), F(x1, y1, z1)), m, c, s); Poly Side(float w, params (float Y, float Z)[] k) => Poly.Prism([.. k.Select(q => F(-w, q.Y, q.Z))], [.. k.Select(q => F(w, q.Y, q.Z))]);
        P(Side(.0135f, (.05f, -.155f), (.083f, -.155f), (.088f, -.145f), (.088f, .055f), (.05f, .055f)), Mat.Steel, worn, 6); P(Side(.0125f, (.022f, -.145f), (.05f, -.15f), (.05f, .045f), (.022f, .04f)), Mat.Dark, gun, 6); P(Side(.0145f, (.03f, -.03f), (.03f, .03f), (-.085f, .058f), (-.09f, .005f)), Mat.Rubber, dark, 6);
        P(Poly.Cylinder(F(0, .068f, -.15f), F(0, .068f, -.163f), .0075f, .0075f, 12), Mat.Dark, dark, 6); B(-.003f, -.012f, -.075f, .003f, -.006f, -.02f, Mat.Dark, gun, 6); B(-.003f, -.01f, -.078f, .003f, .024f, -.072f, Mat.Dark, gun, 6); B(-.002f, .088f, -.148f, .002f, .096f, -.14f, Mat.Dark, dark, 6); B(-.009f, .088f, .038f, -.003f, .096f, .046f, Mat.Dark, dark, 6); B(.003f, .088f, .038f, .009f, .096f, .046f, Mat.Dark, dark, 6);
        P(Side(.02f, (.0f, -.2f), (.07f, -.2f), (.075f, -.17f), (.075f, .12f), (.0f, .12f)), Mat.Steel, gun, 7); P(Side(.023f, (.012f, -.44f), (.06f, -.44f), (.066f, -.2f), (.006f, -.2f)), Mat.Wood, Build.Rgb(150, 98, 56), 7); P(Side(.02f, (.0f, .12f), (.066f, .12f), (.055f, .4f), (-.07f, .4f), (-.06f, .36f)), Mat.Wood, Build.Rgb(150, 98, 56), 7); B(-.021f, -.072f, .4f, .021f, .057f, .415f, Mat.Rubber, dark, 7);
        P(Poly.Cylinder(F(0, .045f, -.42f), F(0, .045f, -.7f), .0095f, .0085f, 12), Mat.Steel, gun, 7); P(Poly.Cylinder(F(0, .045f, -.69f), F(0, .045f, -.75f), .014f, .013f, 12), Mat.Dark, dark, 7); P(Side(.012f, (.005f, -.11f), (.005f, -.045f), (-.15f, -.085f), (-.14f, -.15f)), Mat.Steel, worn, 7); P(Side(.015f, (.005f, .05f), (.005f, .095f), (-.1f, .13f), (-.105f, .09f)), Mat.Rubber, dark, 7); B(-.003f, -.035f, -.03f, .003f, -.03f, .05f, Mat.Dark, gun, 7);
        B(-.003f, .055f, -.68f, .003f, .088f, -.665f, Mat.Dark, dark, 7); B(-.011f, .075f, .02f, -.004f, .092f, .035f, Mat.Dark, dark, 7); B(.004f, .075f, .02f, .011f, .092f, .035f, Mat.Dark, dark, 7); B(.02f, .045f, -.02f, .038f, .053f, -.01f, Mat.Steel, steel, 7);
        for (var i = 0; i < 16; i++) { var s = 16 + i; P(Poly.Cylinder(F(0, 0, -.28f), F(0, 0, .22f), .045f, .045f, 10), Mat.Dark, Build.Rgb(80, 92, 72), s); P(Poly.Cylinder(F(0, 0, .22f), F(0, 0, .36f), .045f, .006f, 10), Mat.Paint, red, s); _rSlots.Push(s); }
        for (var i = 0; i < 48; i++) { var s = 36 + i; P(Poly.Box(F(-.13f, -.09f, 0), F(.13f, .09f, .07f)), Mat.Paint, yellow, s); P(Poly.Box(F(-.05f, -.03f, .07f), F(.05f, .03f, .085f)), Mat.Lamp, Build.Rgb(255, 40, 30), s); P(Poly.Box(F(-.135f, -.02f, -.005f), F(-.09f, .02f, .075f)), Mat.Dark, dark, s); P(Poly.Box(F(.09f, -.02f, -.005f), F(.135f, .02f, .075f)), Mat.Dark, dark, s); _cSlots.Push(s); }
    }

    // ---- fuel, fire, cars ----

    void Hurt(Piece p, float e, float3 at)
    {
        if (p.Fuel && p.Cl?.Car == null && e > 900) { var t = p.Geo.Volume > 1.5f ? .12f : .05f; if (!_fuses.Any(f => f.P == p)) _fuses.Add((p, t + (float)Rng.NextDouble() * .22f)); }
        if (p.Cl?.Car is { } c) { c.Hp -= MathF.Sqrt(e) * .055f * (p.Fuel ? 4 : 1); }
    }

    void Hazards(float dt)
    {
        for (var i = _fuses.Count - 1; i >= 0; i--)
        {
            var (p, t) = _fuses[i]; t -= dt; if (t > 0 && p.Cl != null) { _fuses[i] = (p, t); if (Rng.Next(3) == 0) Fx.Flame(p.Cl.ToWorld(p.C), .25f); continue; }
            _fuses.RemoveAt(i); if (p.Cl is not { } c) continue; var at = c.ToWorld(p.C); var v = p.Geo.Volume; p.Fuel = false;
            var bits = W.Shatter(p, p.C, 7, .02f); foreach (var q in bits) q.Fuel = false; if (bits.Count == 0) W.RemovePiece(p); W.Settle(); W.Explode(at, v > 1.5f ? 9.5f : v > .3f ? 6.2f : 4.6f, v > 1.5f ? 1.9f : 1.15f);
            for (var k = 0; k < 3; k++) Fire(at);
        }
        for (var i = _booms.Count - 1; i >= 0; i--) { var b = _booms[i]; b.T -= dt; if (b.T <= 0) { _booms.RemoveAt(i); W.Explode(b.At, b.R, b.P); } else _booms[i] = b; }
        foreach (var c in Cars)
        {
            c.Pose(); if (c.Body.Dead || c.Blown) continue; var hood = c.Body.ToWorld(new float3(0, .95f, 1.5f)); if (c.Hp < 45 && Rng.Next(c.Hp < 15 ? 3 : 7) == 0) Fx.Smoke(hood, .35f, c.Hp < 15 ? .06f : .4f, .35f);
            if (c.Hp <= 12) { if (c.Fuse < 0) c.Fuse = 3 + (float)Rng.NextDouble() * 3; Fx.Flame(hood, .4f); if (Rng.Next(12) == 0) Fx.Glow(hood, new(5, 2.2f, .7f), 6, .3f); }
            if (c.Hp < -60) c.Fuse = MathF.Min(c.Fuse, .15f); if (c.Fuse < 0) continue; c.Fuse -= dt; if (c.Fuse > 0) continue;
            c.Blown = true; if (Driving == c) Exit(); var at = c.Body.ToWorld(new float3(0, .5f, -1.2f)); c.Wreck(5); foreach (var p in c.Body.P.ToArray()) { p.Fuel = false; if (Rng.Next(3) == 0) foreach (var b in p.Bonds.ToArray()) W.Break(b); }
            W.Explode(at, 5.6f, 1.25f); if (!c.Body.Dead) W.Bodies.AddLinearVelocity(c.Body.Body, new float3(0, 5.5f, 0)); Fire(at); Fire(at);
        }
        Burn(dt);
    }

    void Fire(float3 at) { Piece? best = null; var d = 9f; foreach (var c in W.Clusters) { if (c.Dead) continue; if (!c.Static && float3.Distance(c.WCom, at) > 4 + c.Radius) continue; var l = c.ToLocal(at); foreach (var p in c.P) if (Stuff.Burns(p.M) && p.Burn <= 0) { var e = float3.DistanceSquared(p.C, l); if (e < d) { d = e; best = p; } } } if (best != null) best.Burn = 8; }

    int _scan;
    void Burn(float dt)
    {
        if (++_scan % 20 == 0) { _burning.Clear(); foreach (var p in W.Pieces) if (p is { Burn: > 0, Cl: not null } && _burning.Count < 220) _burning.Add(p); }
        for (var i = 0; i < _burning.Count; i++)
        {
            var p = _burning[i]; if (p.Cl == null || p.Burn <= 0) continue; p.Burn -= dt; p.Soot = MathF.Min(1, p.Soot + dt * .16f); p.Heat = MathF.Max(p.Heat, .5f); if (Rng.Next(Math.Max(5, _burning.Count / 7)) == 0) { var at = p.Cl.ToWorld(p.C + new float3(0, p.Geo.Max.Y - p.C.Y, 0) * .6f); Fx.Flame(at, .28f + MathF.Min(.35f, p.Geo.Radius * .3f)); if (Rng.Next(16) == 0) Fx.Glow(at, new(4.5f, 1.9f, .6f), 6, .35f); if (Rng.Next(60) == 0) Fx.Say(Snd.Fire, at, .4f); }
            if (Rng.Next(150) == 0 && p.Bonds.Count > 0) { var o = p.Bonds[Rng.Next(p.Bonds.Count)].Other(p); if (Stuff.Burns(o.M) && o.Burn <= 0 && o.Soot < .8f) o.Burn = 6 + (float)Rng.NextDouble() * 6; }
            if (p.Burn <= 0) { p.Burn = 0; foreach (var b in p.Bonds.ToArray()) { b.Tens *= .1f; b.Health *= .2f; if (Rng.Next(3) > 0) W.Break(b); } }
        }
    }

    // ---- the player ----

    public static float3 Dir(float yaw, float pitch) => new(MathF.Cos(yaw) * MathF.Cos(pitch), MathF.Sin(pitch), MathF.Sin(yaw) * MathF.Cos(pitch));
    public float3 EyePos => Pos + new float3(0, Eye, 0);

    public Car? NearCar() { Car? b = null; var d = 3.4f; foreach (var c in Cars) if (c.Driveable) { var e = float3.Distance(c.Body.WCom, Pos + new float3(0, .8f, 0)); if (e < d) { d = e; b = c; } } return b; }
    public void Use()
    {
        if (Driving != null) { Exit(); return; }
        if (NearCar() is { } c) { Driving = c; Fx.Say(Snd.Click, Pos); W.Bodies.ActivateBody(c.Body.Body); }
    }
    void Exit() { if (Driving is not { } c) return; Driving = null; c.Drive(0, 0, 1); var s = float3.Transform(float3.UnitX, c.Body.Pose.Q); Pos = c.Body.WCom + s * 1.75f; Pos.Y = MathF.Max(.05f, Pos.Y - .3f); Vel = c.Body.V * .5f; _me.SetPosition(Pos); }

    void Walk(in Input i, float dt)
    {
        var f = Dir(i.Yaw, 0); var r = new float3(-f.Z, 0, f.X); var want = f * i.Z + r * i.X; var l = want.Length(); if (l > 1) want /= l;
        if (Fly) { want = Dir(i.Yaw, i.Pitch) * i.Z + r * i.X + float3.UnitY * ((i.Up ? 1 : 0) - (i.Down ? 1 : 0)); Vel = float3.Lerp(Vel, want * (i.Run ? 28 : 11), 1 - MathF.Exp(-dt * 9)); Pos += Vel * dt; Pos.Y = MathF.Max(-Eye + .3f, Pos.Y); _me.SetPosition(Pos); return; }
        want *= i.Run ? 7.4f : 4.3f; _me.UpdateGroundVelocity(); var g = _me.GetGroundState(); _grounded = g == CharacterBase.GroundState.OnGround; var gv = _grounded ? _me.GetGroundVelocity() : default; var v = Vel;
        if (_grounded) { v = float3.Lerp(new(v.X, 0, v.Z), want, 1 - MathF.Exp(-dt * 13)); v.Y = MathF.Max(-1, MathF.Min(gv.Y, 3)); if (i.Jump && !_wasJump) { v.Y = 5.6f; Fx.Say(Snd.Swing, Pos, .2f, .8f); } }
        else { v.X += (want.X - v.X) * dt * 2.2f; v.Z += (want.Z - v.Z) * dt * 2.2f; v.Y -= 14.5f * dt; }
        _wasJump = i.Jump; _me.SetLinearVelocity(v); var set = new CharacterVirtual.ExtendedUpdateSettings { StickToFloorStepDown = v.Y > 1 ? default : new(0, -.45f, 0), WalkStairsStepUp = new(0, .5f, 0), WalkStairsMinStepForward = .02f, WalkStairsStepForwardTest = .16f, WalkStairsCosAngleForwardContact = .26f };
        _me.ExtendedUpdate(dt, new float3(0, -9.81f, 0), set, W.BroadFilter, W.LayerFilter, default, default, W.Temp);
        var old = Pos; Pos = _me.GetPosition(); var after = _me.GetLinearVelocity(); if (_grounded && Vel.Y < -9) { Fx.Shake += MathF.Min(.4f, -Vel.Y * .02f); Fx.Say(Snd.Thud, Pos, .4f); }
        Vel = after; var move = float3.Distance(new(old.X, 0, old.Z), new(Pos.X, 0, Pos.Z)); if (_grounded) { _stepDist += move; Bob += move; if (_stepDist > (i.Run ? 2.3f : 1.7f)) { _stepDist = 0; Fx.Say(Snd.Thud, Pos, .06f, 1.5f); } }
        if (Pos.Y < -5) { Pos.Y = 1; _me.SetPosition(Pos); }
    }

    /// <summary>Blasts shove the player around but never kill: it is a toy box, not a shooter.</summary>
    void Shove(float3 at, float r, float p) { var d = EyePos - at; var l = d.Length(); if (l > r * 1.8f) return; Vel += float3.Normalize(d + new float3(0, .8f, 0)) * (13 * p * (1 - l / (r * 1.8f))); }

    public void Tick(in Input i, float dt = World.Dt)
    {
        Time += dt; _cool -= dt; Swing += dt; Kick *= MathF.Exp(-dt * 9); var dir = Dir(i.Yaw, i.Pitch); W.Fx.Ear = Driving != null ? Driving.Body.WCom : EyePos;
        if (Driving is { } c)
        {
            if (!c.Driveable) Exit();
            else { c.Drive(i.Z, i.X, i.Jump ? 1 : 0); Pos = c.Body.WCom - new float3(0, .7f, 0); Vel = c.Body.V; _me.SetPosition(Pos); if (i.Alt && !_wasAlt) { W.Bodies.AddImpulse(c.Body.Body, new float3(0, c.Body.Mass * 4, 0)); var up = float3.Transform(float3.UnitY, c.Body.Pose.Q); if (up.Y < .5f) W.Bodies.AddAngularImpulse(c.Body.Body, c.Fwd * c.Body.Mass * 2.2f); } }
        }
        else { Walk(i, dt); Tools(i, dir); }
        _wasAlt = i.Alt; _wasFire = i.Fire;
        Fly_(dt); Hazards(dt); W.Step(); W.Settle(); Fx.Step(dt); Cool_();
        foreach (var h in Charges) if (h.Slot > 0) { if (h.On is { Dead: false } o) { h.At = o.ToWorld(h.L); W.Show(h.Slot, h.At, floatQuat.Normalize(o.Pose.Q * h.Q)); } }
        Score(dt);
    }

    void Cool_() { foreach (var p in W.Pieces) if (p != null) { ref var g = ref W.Gpu[p.Id]; g.Soot = p.Soot; g.Heat = p.Heat; if (p.Heat > 0) p.Heat = MathF.Max(0, p.Heat - World.Dt * .3f); } }

    void Score(float dt)
    {
        var j = Jobs[JobIndex]; if (W.Damage - _lastDamage > 1) { Combo += W.Damage - _lastDamage; _lastDamage = W.Damage; _comboT = 1.6f; } else if ((_comboT -= dt) < 0) { Combo = 0; }
        BestCombo = Math.Max(BestCombo, Combo); if (JobIndex == 0) return; if (Won || Lost) { EndTime += dt; return; }
        if (j.Seconds > 0 && _reach <= 0) Left = MathF.Max(0, Left - dt);
        if (j.Target != "" && TargetDone >= j.Percent || j.Money > 0 && W.Damage >= j.Money) { if ((_reach += dt) > 2.5f) { Won = true; Fx.Say(Snd.Win, EyePos); } } else if (j.Seconds > 0 && Left <= 0) Lost = true;
    }

    bool Spend(int t) { if (Ammo[t] == 0) { Fx.Say(Snd.Click, EyePos, .5f); _cool = .3f; return false; } if (Ammo[t] > 0) Ammo[t]--; return true; }
    static floatQuat Look(float3 d) { var z = float3.Normalize(d); var x = float3.Normalize(float3.Cross(MathF.Abs(z.Y) > .98f ? float3.UnitX : float3.UnitY, z)); var y = float3.Cross(z, x); return floatQuat.Normalize(floatQuat.CreateFromRotationMatrix(new float4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1))); }

    float _hit = -1; float3 _hitDir;
    void Tools(in Input i, float3 dir)
    {
        if (_hit > 0 && (_hit -= World.Dt) <= 0) Strike(_hitDir);
        if (Tool == Tool.Charge && i.Alt && !_wasAlt && Charges.Count > 0) { var n = 0; foreach (var h in Charges.Where(h => h.Fuse < 0)) h.Fuse = .15f + n++ * .09f; Fx.Say(Snd.Beep, EyePos, .8f); }
        _spread = MathF.Max(0, _spread - World.Dt * 1.8f); if (!i.Fire || _cool > 0) return; var t = (int)Tool; var eye = EyePos; var side = float3.Normalize(float3.Cross(dir, float3.UnitY)); var hand = eye + dir * .7f + side * .24f - new float3(0, .16f, 0);
        switch (Tool)
        {
            case Tool.Hammer: _cool = Cool[0]; Swing = 0; _hit = .13f; _hitDir = dir; Fx.Say(Snd.Swing, eye, .5f); break;
            case Tool.Pistol: if (_wasFire || !Spend(t)) return; _cool = Cool[5]; Shoot(eye, dir, side, false, i.Alt); break;
            case Tool.Rifle: if (!Spend(t)) return; _cool = Cool[6]; Shoot(eye, dir, side, true, i.Alt); break;
            case Tool.Rocket: if (_rSlots.Count == 0 || !Spend(t)) return; _cool = Cool[1]; Kick = 1; var aim = Aim(eye, dir, hand); var k = new Rocket { P = hand, V = aim * 48, Slot = _rSlots.Pop() }; _rockets.Add(k); W.Show(k.Slot, k.P, Look(aim), true); Fx.Say(Snd.Launch, eye, .9f); for (var q = 0; q < 6; q++) Fx.Smoke(eye - dir * .6f, .4f, .6f, .25f); break;
            case Tool.Charge: if (_wasFire || _cSlots.Count == 0) return; if (!W.Ray(eye, dir, 4.5f, out var at, out var nrm, out _, out var cl)) return; if (!Spend(t)) return; _cool = Cool[2]; Kick = .5f; var g = new Charge { On = cl, At = at, Slot = _cSlots.Pop() }; var wq = Look(nrm); g.Q = cl == null ? wq : floatQuat.Normalize(floatQuat.Conjugate(cl.Pose.Q) * wq); g.L = cl?.ToLocal(at) ?? at; g.Into = cl == null ? default : float3.Transform(-nrm, floatQuat.Conjugate(cl.Pose.Q)); Charges.Add(g); W.Show(g.Slot, at, wq, true); Fx.Say(Snd.Click, at, .8f); break;
            case Tool.Ball: if (!Spend(t)) return; _cool = Cool[3]; Kick = 1.3f; Throw(.38f, eye + dir * 1.1f, dir * 40 + Vel * .5f); Fx.Say(Snd.Boom, eye, .35f, 1.7f); Fx.Shake += .15f; for (var q = 0; q < 8; q++) Fx.Smoke(eye + dir * 1.2f, .4f, .5f, .3f); break;
            case Tool.Bomb: if (_wasFire || !W.Ray(eye, dir, 300, out var to, out _, out _, out _)) return; if (!Spend(t)) return; _cool = Cool[4]; Kick = .5f; var from = to + new float3(-26, 62, 18); _meteors.Add((Throw(1.25f, from, float3.Normalize(to - from) * 62)!, 0)); Fx.Say(Snd.Beep, eye, .7f, .6f); break;
        }
    }
    /// <summary>For pictures and checks: use a tool from one point towards another, a number of times.</summary>
    public void Test(int tool, float3 from, float3 to, int times, float scatter, Action<float> run)
    {
        for (var k = 0; k < times; k++) { var d = float3.Normalize(to + W.RDir() * scatter * (k > 0 ? W.R() : 0) - from); if (tool == 0) Strike(from, d); else if (tool == 1) { W.Ray(from, d, 200, out var at, out _, out _, out _); W.Explode(at + d * .15f, 4.4f, 1.05f, null, d); } else if (tool == 3) Throw(.38f, from, d * 40); else W.Shoot(from, d, tool == 6); W.Settle(); run(tool == 3 ? 1f : .02f); }
    }
    float _spread;
    /// <summary>One round. Holding the trigger walks the shots apart; aiming with the right button keeps them close.</summary>
    void Shoot(float3 eye, float3 dir, float3 side, bool rifle, bool aim)
    {
        var up = float3.Cross(side, dir); var a = (float)Rng.NextDouble() * MathF.Tau; var k = MathF.Sqrt((float)Rng.NextDouble()) * ((rifle ? .002f : .004f) + _spread * .02f) * (aim ? .35f : 1); var d = float3.Normalize(dir + (side * MathF.Cos(a) + up * MathF.Sin(a)) * k); _spread = MathF.Min(1, _spread + (rifle ? .22f : .3f));
        var muzzle = eye + dir * (rifle ? 1.15f : .8f) + side * (aim ? 0 : .17f) - up * (aim ? .05f : .12f); Fx.Muzzle(muzzle, dir, rifle ? 1.25f : .9f); Fx.Say(rifle ? Snd.Rifle : Snd.Pistol, eye); Kick = rifle ? .75f : 1; Fx.Shake += rifle ? .035f : .03f; W.Ray(eye, d, 320, out var at, out _, out _, out _); var far = float3.Distance(at, muzzle); if (far > 3) Fx.Tracer(muzzle, float3.Normalize(at - muzzle), far); W.Shoot(eye, d, rifle); W.Settle();
    }
    float3 Aim(float3 eye, float3 dir, float3 hand) { W.Ray(eye, dir, 200, out var at, out _, out _, out _); return float3.Distance(at, eye) < 1.6f ? dir : float3.Normalize(at - hand); }

    readonly List<(Cluster C, float T)> _meteors = [];
    Cluster? Throw(float r, float3 p, float3 v) => W.AddPiece(Poly.Ball(float3.Zero, r, 8, 14), Mat.Ball, Build.Rgb(58, 60, 66), null) is { } q ? W.AddCluster([q], new Pose { P = p, Q = floatQuat.Identity }, false, v, new float3(1, 0, 2), true) : null;

    void Strike(float3 dir) => Strike(EyePos, dir);
    void Strike(float3 eye, float3 dir)
    {
        if (!W.Ray(eye, dir, 3.0f, out var at, out var n, out var p, out var c)) return; Kick = .8f; Fx.Shake += .1f;
        if (c == null || p == null) { Fx.Dust(at, Mat.Concrete, .3f, n); Fx.Say(Snd.Stone, at, .5f); return; }
        var m = p.M; var l = c.ToLocal(at); Fx.Say(m == Mat.Wood ? Snd.Wood : Stuff.Metal(m) ? Snd.Metal : Snd.Stone, at, .8f); if (Stuff.Crumbles(m)) { Fx.Dust(at, m, .7f, n * .8f); Fx.Chips(at, p, 8, n * 2); } else if (Stuff.Metal(m)) Fx.Sparks(at, 10); else Fx.Chips(at, p, 8, n * 2);
        var way = float3.Transform(dir, floatQuat.Conjugate(c.Pose.Q)); if (Stuff.Metal(m) && c.Car != null) W.Dent(c, l, way, .13f, .42f);
        // A square blow lands with everything; a glancing one skids off with most of it unspent.
        var square = MathF.Abs(float3.Dot(dir, n)); W.DamageAt(p, l, 9500 * (.35f + .65f * square), 1.15f, way, .1f); W.Settle(); foreach (var o in W.Clusters) if (!o.Static && !o.Dead && float3.Distance(o.WCom, at) < .55f + o.Radius) { W.Thaw(o, 12); o.Blown = W.Tick + 1; W.Bodies.AddImpulse(o.Body, dir * MathF.Min(420, o.Mass * 6), at); }
    }

    void Fly_(float dt)
    {
        for (var i = _rockets.Count - 1; i >= 0; i--)
        {
            var r = _rockets[i]; r.T += dt; r.V.Y -= 1.5f * dt; var l = r.V.Length(); var d = r.V / l; var hit = W.Ray(r.P, d, l * dt, out var at, out var n, out _, out _); Fx.Trail(r.P, r.V);
            if (hit || r.T > 5) { _rockets.RemoveAt(i); W.Hide(r.Slot); _rSlots.Push(r.Slot); W.Explode(at + d * .15f, 4.4f, 1.05f, null, d); Shove(at, 4.4f, 1); continue; }
            r.P += r.V * dt; W.Show(r.Slot, r.P, Look(d));
        }
        for (var i = Charges.Count - 1; i >= 0; i--)
        {
            var h = Charges[i]; if (h.On is { Dead: true }) { h.On = null; h.Into = default; h.Fuse = h.Fuse < 0 ? -1 : h.Fuse; if (W.Ray(h.At + new float3(0, .2f, 0), -float3.UnitY, 40, out var g, out _, out _, out var on)) { h.At = g; h.On = on; h.L = on?.ToLocal(g) ?? g; W.Show(h.Slot, g, floatQuat.CreateFromAxisAngle(float3.UnitX, -1.57f)); } }
            if (h.Fuse < 0) continue; h.Fuse -= dt; if (h.Fuse > 0) continue; Charges.RemoveAt(i); W.Hide(h.Slot); _cSlots.Push(h.Slot); W.Explode(h.At, 4.2f, 1.35f, null, h.On is { Dead: false } ? float3.Transform(h.Into, h.On.Pose.Q) : default); Shove(h.At, 4.2f, 1);
        }
        for (var i = _meteors.Count - 1; i >= 0; i--)
        {
            var (c, t) = _meteors[i]; if (c == null || c.Dead || t > 6) { _meteors.RemoveAt(i); continue; } _meteors[i] = (c, t + dt); var at = c.WCom; for (var k = 0; k < 3; k++) Fx.Flame(at - c.V * (.01f * k), 1.6f); Fx.Smoke(at, 1.8f, .08f, .5f);
            if (t > .3f && c.V.Length() < 46) { _meteors.RemoveAt(i); W.Explode(at - new float3(0, .8f, 0), 8.5f, 1.7f, c); Shove(at, 8.5f, 1.2f); }
        }
    }

    public void Dispose() { if (_has) { _me.Dispose(); _meShape.Dispose(); } W.Dispose(); }
}
