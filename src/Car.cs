using Brutal.JoltApi;
using Brutal.Numerics;

namespace Knockdown;

/// <summary>A driveable car: a breakable body on Jolt's wheeled vehicle, until it has taken too much.</summary>
public sealed class Car
{
    readonly World _w; public Cluster Body = null!; public Assembly Asm = null!; readonly List<Piece> _wheels; readonly int[] _slot = new int[4]; VehicleConstraint _vc; WheeledVehicleController _ctl; bool _on;
    public float Hp = 100, Fuse = -1; public bool Wrecked, Blown; public bool Driveable => _on && !Wrecked && !Body.Dead; static int _nextSlot; public float Rpm;
    public static void ResetSlots() => _nextSlot = 96;

    Car(World w, List<Piece> wheels) { _w = w; _wheels = wheels; }

    public static unsafe Car Make(World w, Build b, int kind, uint col, float3 at, float yaw)
    {
        var parts = b.CarParts(kind, col, out var asm, out var wheels); var c = new Car(w, wheels) { Asm = asm };
        c.Body = w.AddCluster(parts, new Pose { P = at, Q = floatQuat.CreateFromAxisAngle(float3.UnitY, yaw) }, false)!; c.Body.Core = parts[0]; c.Body.Car = c; asm.Main = c.Body;
        using var s = VehicleConstraintSettings.Create(); s.SetUp(float3.UnitY); s.SetForward(float3.UnitZ); s.SetMaxPitchRollAngle(MathF.PI);
        var ws = new WheelSettings[4]; var own = new List<WheelSettingsWV>();
        for (var i = 0; i < 4; i++)
        {
            var q = WheelSettingsWV.Create(); own.Add(q); q.SetPosition(new float3(i % 2 == 0 ? .77f : -.77f, .56f, i < 2 ? 1.35f : -1.35f)); q.SetSuspensionMinLength(.06f); q.SetSuspensionMaxLength(.30f); q.SetRadius(.35f); q.SetWidth(.24f);
            using var sp = SpringSettings.Create(SpringMode.FrequencyAndDamping, 1.9f, .6f); q.SetSuspensionSpring(sp); q.SetMaxSteerAngle(i < 2 ? .6f : 0); q.SetMaxHandBrakeTorque(i < 2 ? 0 : 5000); q.SetMaxBrakeTorque(2600); ws[i] = (WheelSettings)q;
        }
        s.SetWheels(ws); using var cs = WheeledVehicleControllerSettings.Create();
        cs.SetDifferentials([new VehicleDifferentialSettings { LeftWheel = 1, RightWheel = 0, DifferentialRatio = 3.42f, LeftRightSplit = .5f, LimitedSlipRatio = 1.4f, EngineTorqueRatio = .45f }, new VehicleDifferentialSettings { LeftWheel = 3, RightWheel = 2, DifferentialRatio = 3.42f, LeftRightSplit = .5f, LimitedSlipRatio = 1.4f, EngineTorqueRatio = .55f }]);
        using (var e = cs.GetEngine()) e.SetMaxTorque(1500); s.SetController((VehicleControllerSettings)cs);
        using var lk = new BodyRef(w, c.Body.Body); c._vc = VehicleConstraint.Create(lk.Body, s); using var t = VehicleCollisionTesterCastCylinder.Create(World.LPlayer, .1f); c._vc.SetVehicleCollisionTester((VehicleCollisionTester)t);
        w.Physics.AddConstraint((Constraint)c._vc); w.Physics.AddStepListener(c._vc); c._ctl = c._vc.GetController().AsWheeledVehicleController(); c._ctl.SetHandBrakeInput(1); c._on = true;
        foreach (var o in own) o.Dispose();
        for (var i = 0; i < 4; i++) { c._slot[i] = _nextSlot++; w.Gpu[wheels[i].Id].Body = (uint)c._slot[i]; }
        c.Pose(true); return c;
    }

    public float3 Fwd => float3.Transform(float3.UnitZ, Body.Pose.Q);
    public float Speed => float3.Dot(Body.V, Fwd);

    public void Drive(float gas, float steer, float hand)
    {
        if (!_on) return; var v = Speed; var brake = 0f; if (gas < 0 && v > 1.5f || gas > 0 && v < -1.5f) { brake = MathF.Abs(gas); gas = 0; }
        _ctl.SetDriverInput(gas, steer * Math.Clamp(1.15f - MathF.Abs(v) / 45, .35f, 1), brake, hand); if (gas != 0 || steer != 0) _w.Bodies.ActivateBody(Body.Body);
        var e = _ctl.GetEngine(); Rpm = e.GetCurrentRPM();
    }

    public void Pose(bool snap = false)
    {
        if (!_on) return;
        for (var i = 0; i < 4; i++) { var m = _vc.GetWheelWorldTransform((uint)i, float3.UnitX, float3.UnitY); _w.Show(_slot[i], new(m.W.X, m.W.Y, m.W.Z), floatQuat.Normalize(floatQuat.CreateFromRotationMatrix(m)), snap); }
    }

    /// <summary>The body is going away: let go of it before Jolt frees it.</summary>
    public void Detach() { if (!_on) return; _on = false; _w.Physics.RemoveStepListener(_vc); _w.Physics.RemoveConstraint((Constraint)_vc); _vc.Dispose(); }

    /// <summary>Too far gone to drive: the wheels come off and roll away as loose parts.</summary>
    public void Wreck(float kick)
    {
        if (Wrecked) return; Wrecked = true; var pose = new Pose[4]; for (var i = 0; i < 4; i++) pose[i] = _w.Cur[_slot[i]]; Detach();
        for (var i = 0; i < 4; i++) { _w.Hide(_slot[i]); var o = float3.Transform(new float3(i % 2 == 0 ? 1 : -1, .4f, 0), Body.Pose.Q); pose[i].P += o * .1f; _w.AddCluster([_wheels[i]], pose[i], false, Body.V + o * kick * _w.R(.5f, 1.2f), new float3(kick, 0, 0)); }
    }
}

/// <summary>Holds Jolt's lock on a body while something needs its raw handle.</summary>
readonly struct BodyRef : IDisposable
{
    readonly BodyLockWrite _l; public readonly Body Body;
    public BodyRef(World w, uint id) { _l = BodyLockWrite.Create((BodyLockInterface)w.Physics.GetBodyLockInterfaceNoLock(), id); Body = _l.GetBody(); }
    public void Dispose() => _l.Dispose();
}
