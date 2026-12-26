using System.Collections.Concurrent;
using System.Diagnostics;
using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.ImGuiApi.Backends;
using Brutal.Numerics;
using Brutal.OpenGlApi;

namespace Knockdown;

/// <summary>One finished physics step, handed from the simulation thread to the window.</summary>
public sealed class Frame
{
    public readonly PosePair[] Poses = new PosePair[World.MaxSlots]; public readonly PieceGpu[] Pieces = new PieceGpu[World.MaxPieces]; public readonly PartGpu[] Parts = new PartGpu[Fx.MaxParts]; public readonly ChipGpu[] Chips = new ChipGpu[Fx.MaxChips]; public readonly LightGpu[] Lights = new LightGpu[Fx.MaxLights]; public readonly float4[] Scorch = new float4[Fx.MaxScorch];
    public int Slots, PieceTop, VertTop, PartN, ChipN, LightN, Seq, Epoch, Job, Moving, Bodies, Broken, Count, Armed; public long Stamp; public double Interval = 1 / 60.0, StepMs, Damage, Combo; public float3 Pos, PosPrev, CarFwd, CarVel; public float Shake, Swing, Kick, Bob, Time, Left, Done, EndTime, Rpm, CarHp, CamDist = 6.5f, SimSpeed = 1;
    public Tool Tool; public readonly int[] Ammo = new int[Game.ToolCount]; public bool Fly, Won, Lost, Driving, CanDrive, Title, Settling; public int CarSlot = -1;
}

public sealed class App
{
    readonly GlfwWindow _window; readonly Renderer _r; readonly Audio? _audio; readonly Game _game; readonly ConcurrentQueue<Action> _commands = new(); readonly ConcurrentQueue<(Snd S, float3 At, float G, float P)> _sounds = new(); readonly ConcurrentQueue<(int Seq, List<MeshEdit> E)> _edits = new();
    readonly HashSet<GlfwKey> _keys = []; readonly ImFontPtr _font, _bold; readonly double[] _best = new double[Game.Jobs.Length]; static readonly string Save = File.Exists(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Knockdown.csproj")) ? Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "best.txt") : Path.Combine(AppContext.BaseDirectory, "best.txt");
    Frame _front = new(), _ready = new(), _back = new(); volatile bool _fresh, _quit, _title = true, _pause, _loading; volatile float _slow = 1; readonly Lock _swap = new(), _inputLock = new(); Input _input; int _seq, _epoch; float3 _lastPos; Exception? _error;
    double2 _mouse; bool _haveMouse, _left, _right, _clicked, _info; float _yaw = Game.StartYaw(0), _pitch = .02f, _sens = 1, _lastLook; float _swayX, _swayY, _slowNow = 1, _shownDamage, _fps = 60; Camera _cam; float _scale = 1, _camYaw, _fov = 1.2f; int2 _size; int _savedFor = -1; (int2 Pos, int2 Size) _windowed;

    static readonly ImColor8 White = new(246, 243, 236), Dim = new(190, 184, 172), Hot = new(255, 138, 42), Red = new(255, 84, 66), Green = new(140, 224, 120), Ink = new(18, 16, 14);
    public static bool SelfTest;

    public App(bool hidden, int2 size)
    {
        if (!Glfw.Init()) throw new InvalidOperationException("Could not start GLFW");
        Glfw.WindowHint(GlfwWindowHint.ContextVersionMajor, 4); Glfw.WindowHint(GlfwWindowHint.ContextVersionMinor, 3); Glfw.WindowHint(GlfwWindowHint.OpenGlProfile, Glfw.Constants.GLFW_OPENGL_CORE_PROFILE); if (hidden) Glfw.WindowHint(GlfwWindowHint.Visible, 0);
        _window = Glfw.CreateWindow(new GlfwWindow.CreateInfo { Title = "Knockdown", Size = size }); _window.MakeContextCurrent(); Glfw.SwapInterval(hidden ? 0 : 1);
        unsafe { if (!Glad.Initialize(Glfw.PInvoke.GetProcAddress)) throw new InvalidOperationException("Could not start OpenGL 4.3"); }
        ImGui.CreateContext(); ImGui.GetIO().IniFilename = null; var fonts = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Fonts");
        ImFontPtr Load(string f) { var p = Path.Combine(fonts, f); return File.Exists(p) ? ImGui.GetIO().Fonts.AddFontFromFileTTF(p, 32) : ImGui.GetIO().Fonts.AddFontDefault(); }
        _font = Load("bahnschrift.ttf"); _bold = Load("ariblk.ttf"); unsafe { Console.WriteLine("GPU: " + System.Runtime.InteropServices.Marshal.PtrToStringAnsi((nint)OpenGl.GetString(OpenGl.GL_RENDERER))); }
        _r = new Renderer(); if (!hidden || SelfTest) try { _audio = new Audio(); } catch (Exception e) { Console.WriteLine($"No sound: {e.Message}"); }
        _game = new Game(0); _lastPos = _game.Pos; if (File.Exists(Save)) { var i = 0; foreach (var l in File.ReadLines(Save)) if (i < _best.Length && double.TryParse(l, System.Globalization.CultureInfo.InvariantCulture, out var b)) _best[i++] = b; }
        _window.OnKey += (_, key, _, action, _) => { if (action == GlfwKeyAction.Release) _keys.Remove(key); else { _keys.Add(key); if (action == GlfwKeyAction.Press) KeyDown(key); } };
        _window.OnCursorPos += (_, p) => { if (_haveMouse && Playing) Look((float)(p.X - _mouse.X), (float)(p.Y - _mouse.Y)); _mouse = p; _haveMouse = true; };
        _window.OnMouseButton += (_, b, a, _) => { var down = a == GlfwButtonAction.Press; if (b == GlfwMouseButton.Left) { _left = down; if (down) _clicked = true; } if (b == GlfwMouseButton.Right) _right = down; };
        _window.OnScroll += (_, o) => { if (Playing) Pick(((int)_front.Tool - Math.Sign(o.Y) + Game.ToolCount) % Game.ToolCount, -Math.Sign(o.Y)); };
        _window.OnFocus += (_, on) => { if ((int)on == 0) { _keys.Clear(); _left = _right = false; if (Playing && !SelfTest) SetPause(true); } };
    }

    bool Playing => !_title && !_pause;
    void Look(float dx, float dy) { _yaw += dx * .0021f * _sens; _pitch = Math.Clamp(_pitch - dy * .0021f * _sens, -1.5f, 1.5f); _swayX = Math.Clamp(_swayX - dx * .0004f, -.05f, .05f); _swayY = Math.Clamp(_swayY + dy * .0004f, -.05f, .05f); _lastLook = (float)Glfw.Time; }
    void Cursor(bool free) { _window.SetInputMode(GlfwInputMode.Cursor, (int)(free || SelfTest ? GlfwCursorMode.Normal : GlfwCursorMode.Disabled)); _haveMouse = false; }
    void SetPause(bool on) { _pause = on; Cursor(on); }
    void Start(int job) { _title = _pause = false; _loading = true; _slow = 1; _yaw = Game.StartYaw(job); _pitch = .02f; _left = _right = false; _savedFor = -1; Cursor(false); _commands.Enqueue(() => { _game.Load(job); _lastPos = _game.Pos; _epoch++; _loading = false; }); }
    void Menu() { _title = true; _pause = false; _slow = 1; Cursor(true); _loading = true; _commands.Enqueue(() => { _game.Load(0); _lastPos = _game.Pos; _epoch++; _loading = false; }); }
    void Pick(int t, int dir = 0) { for (var i = 0; i < Game.ToolCount && dir != 0 && _front.Ammo[t] == 0; i++) t = (t + dir + Game.ToolCount) % Game.ToolCount; _commands.Enqueue(() => { if (_game.Ammo[t] != 0 || t == 2 && _game.Charges.Count > 0) { if (_game.Tool != (Tool)t) _game.Kick = 1.6f; _game.Tool = (Tool)t; } }); }

    void KeyDown(GlfwKey k)
    {
        if (k == GlfwKey.M && _audio != null) _audio.Muted = !_audio.Muted; if (k == GlfwKey.F3) _info = !_info;
        if (k == GlfwKey.F11) { var m = Glfw.PrimaryMonitor; if (_window.Monitor.IsNull()) { _windowed = (_window.Position, _window.Size); var v = m.VideoMode; _window.SetFullscreen(m, new(v.Width, v.Height), v.RefreshRate); } else _window.SetWindowed(_windowed.Pos, _windowed.Size); Glfw.SwapInterval(1); }
        if (_title) { if (k == GlfwKey.Escape) _window.ShouldClose = true; if (k is >= GlfwKey.Number1 and <= GlfwKey.Number5) Start(k - GlfwKey.Number1); if (k == GlfwKey.Enter) Start(0); return; }
        if (k == GlfwKey.Escape) { SetPause(!_pause); return; } if (_loading) return; var f = _front;
        if (_pause) { if (k == GlfwKey.Enter) SetPause(false); if (k == GlfwKey.R) Start(f.Job); if (k == GlfwKey.Backspace) Menu(); return; }
        switch (k)
        {
            case >= GlfwKey.Number1 and <= GlfwKey.Number7: Pick(k - GlfwKey.Number1); break;
            case GlfwKey.E: _commands.Enqueue(_game.Use); if (!f.Driving && f.CanDrive) _pitch = -.12f; break;
            case GlfwKey.Q: _slow = _slow < 1 ? 1 : .2f; break;
            case GlfwKey.V: _commands.Enqueue(() => { _game.Fly = !_game.Fly; _game.Vel = default; }); break;
            case GlfwKey.R: Start(f.Job); break;
            case GlfwKey.Enter when f.Won: Start((f.Job + 1) % Game.Jobs.Length); break;
            case GlfwKey.Enter when f.Lost: Start(f.Job); break;
        }
    }

    // ---- simulation thread ----

    void SimLoop()
    {
        try
        {
            var next = Stopwatch.GetTimestamp(); var last = next;
            while (!_quit)
            {
                var step = (long)(Stopwatch.Frequency * World.Dt / _slow); var now = Stopwatch.GetTimestamp(); if (next - now > step) next = now + step;
                if (now < next) { if (next - now > Stopwatch.Frequency / 400) Thread.Sleep(1); else Thread.SpinWait(50); continue; }
                if (_pause) { while (_commands.TryDequeue(out var c)) c(); next = last = now; Thread.Sleep(8); if (_epoch != _shownEpoch) Publish(1 / 60.0); continue; }
                // When a step takes longer than its slot the world slows down smoothly instead of skipping.
                next = now - next > step ? now + step / 8 : next + step; var wall = Stopwatch.GetElapsedTime(last, now).TotalSeconds; last = now; OneStep(Math.Clamp(Math.Max(wall, World.Dt / _slow), World.Dt, .25));
            }
        }
        catch (Exception e) { Console.WriteLine(e); _error = e; _quit = true; }
    }
    int _shownEpoch; double _simSpeed = 1; float _attract = 3;

    void OneStep(double wall)
    {
        while (_commands.TryDequeue(out var c)) c(); Input i; lock (_inputLock) i = _input; _simSpeed += (World.Dt / wall / _slow - _simSpeed) * .1;
        if (_title)
        {
            i = default; if ((_attract -= World.Dt) < 0 && !Still) { _attract = 5.5f; var a = _game.W.Assemblies.Where(a => a.Job && a.Done < .5f).ToList(); if (a.Count > 0) { var g = a[_game.Rng.Next(a.Count)]; var s = _game.Rng.Next(4); var p = new float3(s == 0 ? g.Min.X : s == 1 ? g.Max.X : float.Lerp(g.Min.X, g.Max.X, (float)_game.Rng.NextDouble()), 1.5f, s == 2 ? g.Min.Z : s == 3 ? g.Max.Z : float.Lerp(g.Min.Z, g.Max.Z, (float)_game.Rng.NextDouble())); _game.W.Explode(p, 5.5f, 1.4f); } }
        }
        _game.Tick(i); Publish(wall);
    }
    public static bool Still, Clean;

    void Publish(double interval)
    {
        var f = _back; var g = _game; var w = g.W; _shownEpoch = f.Epoch = _epoch; f.Slots = w.SlotTop; for (var i = 0; i < f.Slots; i++) f.Poses[i] = new PosePair { Cur = w.Cur[i], Prev = w.Prev[i] }; Array.Copy(w.Gpu, f.Pieces, w.PieceTop); f.PieceTop = w.PieceTop; f.VertTop = w.VertTop;
        f.PartN = g.Fx.Write(f.Parts); f.ChipN = g.Fx.Write(f.Chips); f.LightN = g.Fx.Write(f.Lights); Array.Copy(g.Fx.Scorch, f.Scorch, f.Scorch.Length); foreach (var s in g.Fx.Sounds) if (_sounds.Count < 80) _sounds.Enqueue(s); g.Fx.Sounds.Clear(); f.Seq = ++_seq; if (w.Edits.Count > 0) { _edits.Enqueue((_seq, [.. w.Edits])); w.Edits.Clear(); }
        f.Interval = interval; f.StepMs += (w.StepMs - f.StepMs) * .2; f.Moving = w.Moving; f.Bodies = w.Dynamic; f.Broken = w.Broken; f.Count = w.PieceCount; f.Damage = w.Damage; f.Combo = g.Combo; f.PosPrev = float3.Distance(_lastPos, g.Pos) > 3 ? g.Pos : _lastPos; f.Pos = _lastPos = g.Pos; f.Shake = g.Fx.Shake; f.Swing = g.Swing; f.Kick = g.Kick; f.Bob = g.Bob; f.Time = g.Time; f.Left = g.Left; f.Done = g.TargetDone; f.EndTime = g.EndTime; f.Job = g.JobIndex; f.Won = g.Won; f.Lost = g.Lost; f.Fly = g.Fly; f.Tool = g.Tool; g.Ammo.CopyTo(f.Ammo, 0); f.Armed = g.Charges.Count; f.Title = _title; f.SimSpeed = (float)_simSpeed;
        f.Driving = g.Driving != null; f.CanDrive = g.Driving == null && g.NearCar() != null; if (g.Driving is { } c) { f.CarSlot = c.Body.Slot; f.CarFwd = c.Fwd; f.CarVel = c.Body.V; f.Rpm = c.Rpm; f.CarHp = c.Hp; Input i; lock (_inputLock) i = _input; var d = Game.Dir(i.Yaw, i.Pitch); var o = c.Body.WCom + new float3(0, 1.1f, 0) - d * 2.7f; f.CamDist = w.Ray(o, -d, 4.4f, out var at, out _, out _, out _) ? 2.6f + float3.Distance(o, at) : 7.1f; }
        f.Stamp = Stopwatch.GetTimestamp(); lock (_swap) { (_back, _ready) = (_ready, _back); _fresh = true; }
    }

    // ---- window thread ----

    public void Run()
    {
        Publish(1 / 60.0); var sim = new Thread(SimLoop, 16 << 20) { Name = "Simulation", Priority = ThreadPriority.AboveNormal }; sim.Start(); using var glfw = new GlfwBackend(_window, GlfwBackend.ClientApi.OpenGL); using var gl = new OpenGlBackend(); var start = Glfw.Time; var last = start;
        while (!_window.ShouldClose && !_quit)
        {
            Glfw.PollEvents(); var now = Glfw.Time; var dt = (float)Math.Clamp(now - last, .0005, .1); last = now; if (SelfTest) Script(now - start); if (Peek) PeekScript(now - start); _size = _window.FramebufferSize; if (_size.X < 8 || _size.Y < 8) { Thread.Sleep(20); continue; }
            Feed(dt); Sounds(now); Render(glfw, gl, (float)(now - start), dt); if (_snap != null) { Renderer.SavePng(_size, _snap); _snap = null; } _window.SwapBuffers();
        }
        _quit = true; sim.Join(); _audio?.Dispose(); _game.Dispose(); if (_error != null) throw _error;
    }

    void Feed(float dt)
    {
        var play = Playing && !_loading; float A(GlfwKey a, GlfwKey b) => _keys.Contains(a) || _keys.Contains(b) ? 1 : 0; var f = _front;
        if (f.Driving && Glfw.Time - _lastLook > 1.2 && f.CarVel.Length() > 2.5f) { var back = float3.Dot(f.CarVel, f.CarFwd) < 0; var want = MathF.Atan2(f.CarFwd.Z, f.CarFwd.X) + (back ? 0 : 0); var d = MathF.IEEERemainder(want - _yaw, MathF.Tau); _yaw += d * (1 - MathF.Exp(-dt * 2.6f)); _pitch += (-.12f - _pitch) * (1 - MathF.Exp(-dt * 1.5f)); }
        lock (_inputLock) _input = !play ? new Input { Yaw = _yaw, Pitch = _pitch } : new Input { X = A(GlfwKey.D, GlfwKey.Right) - A(GlfwKey.A, GlfwKey.Left), Z = A(GlfwKey.W, GlfwKey.Up) - A(GlfwKey.S, GlfwKey.Down), Yaw = _yaw, Pitch = _pitch, Jump = _keys.Contains(GlfwKey.Space), Run = _keys.Contains(GlfwKey.LeftShift), Up = _keys.Contains(GlfwKey.Space), Down = _keys.Contains(GlfwKey.LeftControl) || _keys.Contains(GlfwKey.C), Fire = _left, Alt = _right };
    }

    void Sounds(double now)
    {
        if (_audio == null) { _sounds.Clear(); return; } while (_sounds.TryDequeue(out var s)) { var (at, g) = (s.At, _title ? s.G * .4f : s.G); _audio.Play(s.S, at, g, s.P, _cam, now, .35f + .65f * _slowNow); }
        _audio.Loops(_front.Moving, _front.Driving, _front.Rpm, _keys.Contains(GlfwKey.W) ? 1 : 0, .4f + .6f * _slowNow, _pause || _title);
    }

    void Render(GlfwBackend? glfw, OpenGlBackend gl, float clock, float dt, bool still = false)
    {
        var fresh = false; lock (_swap) if (_fresh) { (_front, _ready) = (_ready, _front); _fresh = false; fresh = true; } while (_edits.TryPeek(out var e) && e.Seq <= _front.Seq) { _edits.TryDequeue(out e); _r.Apply(e.E); }
        var f = _front; var alpha = still ? 1 : (float)Math.Clamp(Stopwatch.GetElapsedTime(f.Stamp).TotalSeconds / Math.Max(f.Interval, 1e-3), 0, 1); _scale = _size.Y / 1000f; _slowNow += (_slow - _slowNow) * (1 - MathF.Exp(-dt * 9)); _fps += (1 / dt - _fps) * .05f;
        Aim(f, alpha, clock, dt); Hands(f, dt); var logo = !still && !SelfTest && clock < 2.6f; if (logo) { _r.Black(_size); _r.Logo(_size, Math.Clamp(MathF.Min(clock * 2.5f, (2.6f - clock) * 3), 0, 1), .42f, 0); }
        else { var dim = still ? 1 : Math.Clamp((clock - (SelfTest ? 0 : 2.6f)) * 1.5f, 0, 1); if (_loading) dim *= .25f; else if (_pause) dim *= .45f; _r.Draw(_size, _cam, f, fresh, alpha, clock, dim, Math.Clamp((1 - _slowNow) * 1.25f, 0, 1), []); }
        glfw?.NewFrame(); gl.NewFrame(); if (glfw == null) { ImGui.GetIO().DisplaySize = new float2(_size.X, _size.Y); ImGui.GetIO().DeltaTime = 1 / 60f; } ImGui.NewFrame(); ImString.SharedStorage.Reset(); if (!logo && !NoHud) Hud(f, dt); ImGui.Render(); gl.RenderDrawData(ImGui.GetDrawData()); _clicked = false; Renderer.Check("frame");
    }
    public static bool NoHud; public (float3 Eye, float Yaw, float Pitch)? Fixed;

    void Aim(Frame f, float alpha, float clock, float dt)
    {
        var fov = 1.18f; if (Fixed is { } x) { _cam = new Camera { Eye = x.Eye, Fwd = Game.Dir(x.Yaw, x.Pitch), Fov = 1.05f }; }
        else if (_title) { var a = clock * .045f + .9f; var eye = new float3(MathF.Cos(a) * 58 + 2, 17 + 5 * MathF.Sin(clock * .11f), MathF.Sin(a) * 52); _cam = new Camera { Eye = eye, Fwd = float3.Normalize(new float3(3, 6, 0) - eye), Fov = .95f }; }
        else if (f.Driving && f.CarSlot >= 0)
        {
            var p = f.Poses[f.CarSlot]; var up = float3.Lerp(f.PosPrev, f.Pos, alpha) + new float3(0, 1.8f, 0); var d = Game.Dir(_yaw, _pitch); var eye = up - d * f.CamDist; eye.Y = MathF.Max(.35f, eye.Y); fov = 1.12f + MathF.Min(.25f, f.CarVel.Length() * .007f); _cam = new Camera { Eye = eye, Fwd = d, Fov = fov };
        }
        else
        {
            var bob = f.Fly ? 0 : MathF.Sin(f.Bob * 3.0f) * .035f; var d = Game.Dir(_yaw, _pitch); var eye = float3.Lerp(f.PosPrev, f.Pos, alpha) + new float3(0, 1.68f + bob, 0); _cam = new Camera { Eye = eye, Fwd = d, Roll = MathF.Sin(f.Bob * 1.5f) * .003f }; if (_keys.Contains(GlfwKey.LeftShift) && _keys.Contains(GlfwKey.W)) fov += .07f; if (f.Tool is Tool.Pistol or Tool.Rifle && _right && Playing) fov = f.Tool == Tool.Rifle ? .72f : .95f;
        }
        if (Fixed == null && !_title) { _fov += (fov - _fov) * (1 - MathF.Exp(-dt * 7)); _cam.Fov = _fov; }
        var s = f.Shake * (_title || Fixed != null ? .2f : 1); var t = clock * 27; _cam.Fwd = float3.Normalize(_cam.Fwd + new float3(MathF.Sin(t * 1.1f) + MathF.Sin(t * 2.3f), MathF.Sin(t * 1.7f + 1) + MathF.Sin(t * 2.9f), MathF.Sin(t * 1.3f + 2)) * s * .012f); _cam.Roll += MathF.Sin(t * 1.9f) * s * .015f; _cam.Build(_size.X / (float)_size.Y);
    }

    float _aim;
    /// <summary>The tool in hand is placed here, on the window thread, so it never lags behind the mouse.</summary>
    void Hands(Frame f, float dt)
    {
        _swayX *= MathF.Exp(-dt * 9); _swayY *= MathF.Exp(-dt * 9); var show = !_title && !f.Driving && Fixed == null; for (var i = 0; i < Game.ToolCount; i++) f.Poses[Game.HandSlot + i].Cur.P = f.Poses[Game.HandSlot + i].Prev.P = new(0, -500, 0); if (!show) return; var c = _cam;
        var b = f.Fly ? 0 : f.Bob; float bx = MathF.Sin(b * 1.5f) * .012f, by = -MathF.Abs(MathF.Cos(b * 1.5f)) * .014f; var k = f.Kick; var o = f.Tool switch { Tool.Hammer => new float3(.32f, -.42f, .62f), Tool.Rocket => new(.25f, -.27f, .52f), Tool.Charge => new(.27f, -.25f, .72f), Tool.Ball => new(.25f, -.29f, .52f), Tool.Pistol => new(.17f, -.20f, .56f), Tool.Rifle => new(.17f, -.20f, .50f), _ => new(.30f, -.33f, .85f) };
        var gun = f.Tool is Tool.Pistol or Tool.Rifle; _aim += ((gun && _right && Playing ? 1 : 0) - _aim) * (1 - MathF.Exp(-dt * 16)); if (gun) { o = float3.Lerp(o, f.Tool == Tool.Pistol ? new(0, -.101f, .50f) : new(0, -.099f, .36f), _aim); bx *= 1 - _aim * .8f; by *= 1 - _aim * .8f; }
        float pitch = _swayY * 2, yaw = _swayX * 2, roll = 0; o += new float3(bx + _swayX, by + _swayY - MathF.Max(0, k - 1) * .4f, 0); if (f.Tool is Tool.Rocket or Tool.Ball) { o.Z -= MathF.Min(1, k) * .16f; pitch += MathF.Min(1, k) * .16f; } else if (gun) { var q1 = MathF.Min(1, k); o.Z -= q1 * (f.Tool == Tool.Pistol ? .05f : .035f); pitch += q1 * (f.Tool == Tool.Pistol ? .20f : .035f) * (1 - .6f * _aim); } else if (f.Tool != Tool.Hammer) { o.Z += MathF.Min(1, k) * .12f; pitch -= .35f; yaw += .2f; }
        if (f.Tool == Tool.Hammer) { var t = f.Swing + dt; var wind = t < .06f ? t / .06f : 0; var hit = t is >= .06f and < .15f ? (t - .06f) / .09f : 0; var back = t is >= .15f and < .46f ? (t - .15f) / .31f : t < .15f ? 0 : 1; var a = t < .06f ? .35f * wind : t < .15f ? .35f - 1.95f * hit * hit : -1.6f * (1 - back * back * (3 - 2 * back)); pitch += a - .12f; roll = .28f; yaw += .30f - (t < .46f ? .28f * MathF.Sin(MathF.Min(1, t / .46f) * 3.14f) : 0); o.X -= t < .46f ? .16f * MathF.Sin(MathF.Min(1, t / .46f) * 3.14f) : 0; o.Z += t is > .06f and < .3f ? .12f : 0; }
        var q = floatQuat.CreateFromRotationMatrix(new float4x4(c.Right.X, c.Right.Y, c.Right.Z, 0, c.Up.X, c.Up.Y, c.Up.Z, 0, -c.Fwd.X, -c.Fwd.Y, -c.Fwd.Z, 0, 0, 0, 0, 1)); var r = floatQuat.CreateFromAxisAngle(float3.UnitY, yaw) * floatQuat.CreateFromAxisAngle(float3.UnitX, pitch) * floatQuat.CreateFromAxisAngle(float3.UnitZ, roll);
        var pose = new Pose { P = c.Eye + c.Right * o.X + c.Up * o.Y + c.Fwd * o.Z, Q = floatQuat.Normalize(q * r) }; f.Poses[Game.HandSlot + (int)f.Tool] = new PosePair { Cur = pose, Prev = pose };
    }

    float2 Project(float3 p, out float w) { var v = float4.Transform(new float4(p.X, p.Y, p.Z, 1), _cam.View * _cam.Proj); w = v.W; return new((v.X / v.W * .5f + .5f) * _size.X, (.5f - v.Y / v.W * .5f) * _size.Y); }

    // ---- text and menus ----

    enum Align { Left, Center, Right }
    static ImColor8 Fade(ImColor8 c, float a) { var v = c.AsUint(); return v & 0xFFFFFF | (uint)((v >> 24) * Math.Clamp(a, 0, 1)) << 24; }
    float Wide(bool bold, float size, string s) => (bold ? _bold : _font).CalcTextSizeA(size * _scale, float.MaxValue, 0, s).X;
    void Text(ImDrawListPtr d, bool bold, float size, float x, float y, ImColor8 col, string s, Align align = Align.Left)
    {
        size *= _scale; var f = bold ? _bold : _font; var w = f.CalcTextSizeA(size, float.MaxValue, 0, s).X; x -= align == Align.Center ? w / 2 : align == Align.Right ? w : 0; var sh = MathF.Max(1, size * .04f); d.AddText(f, size, new float2(x + sh, y + sh), Fade(new(0, 0, 0), .6f * ((col.AsUint() >> 24) / 255f)), s); d.AddText(f, size, new float2(x, y), col, s);
    }
    bool Button(ImDrawListPtr d, float x, float y, float w, float h, string key, string name, string right, string below = "")
    {
        var u = _scale; var mx = _mouse.X * _size.X / Math.Max(1, _window.Width); var my = _mouse.Y * _size.Y / Math.Max(1, _window.Height); var over = mx >= x && mx <= x + w && my >= y && my <= y + h;
        d.AddRectFilled(new(x, y), new(x + w, y + h), over ? Hot : new(24, 21, 18, 185)); var ink = over ? Ink : White; void T(bool b, float s, float X, float Y, ImColor8 c, string t, Align a = Align.Left) { if (over) { var f = b ? _bold : _font; var ww = f.CalcTextSizeA(s * u, float.MaxValue, 0, t).X; d.AddText(f, s * u, new(a == Align.Right ? X - ww : X, Y), c, t); } else Text(d, b, s, X, Y, c, t, a); }
        T(false, 24, x + 22 * u, y + h / 2 - 13 * u, over ? Ink : Dim, key); T(true, 30, x + 60 * u, y + (below != "" ? 9 * u : h / 2 - 22 * u), ink, name); if (below != "") T(false, 22, x + 62 * u, y + 49 * u, over ? Ink : Dim, below); T(false, 24, x + w - 22 * u, y + h / 2 - 13 * u, ink, right, Align.Right); return over && _clicked;
    }
    static string Money(double v) => $"${v:N0}"; static string Clock(float t) => $"{(int)t / 60}:{(int)t % 60:00}";

    void Hud(Frame f, float dt)
    {
        var d = ImGui.GetBackgroundDrawList(); float W = _size.X, H = _size.Y, u = _scale; if (_title) { Title(d); return; } if (_loading) { Text(d, true, 54, W / 2, H * .44f, White, "Rebuilding the town", Align.Center); return; }
        if (_pause) { Pause(d, f); return; } var job = Game.Jobs[f.Job]; var x = 44 * u; _shownDamage += (float)(f.Damage - _shownDamage) * (1 - MathF.Exp(-dt * 7)); if (_shownDamage > f.Damage) _shownDamage = (float)f.Damage;

        Text(d, false, 24, x, 34 * u, Dim, "Damage"); Text(d, true, 64, x - 2 * u, 52 * u, White, Money(_shownDamage)); if (f.Combo > 4000) Text(d, true, 30, x, 130 * u, Hot, $"+{Money(f.Combo)}");
        if (f.Job > 0)
        {
            Text(d, true, 30, W / 2, 28 * u, White, job.Goal, Align.Center); var t = job.Target != "" ? f.Done / job.Percent : (float)(f.Damage / job.Money); var bw = 420 * u; var y = 78 * u; d.AddRectFilled(new(W / 2 - bw / 2, y), new(W / 2 + bw / 2, y + 12 * u), new(20, 18, 16, 170)); d.AddRectFilled(new(W / 2 - bw / 2, y), new(W / 2 - bw / 2 + bw * Math.Clamp(t, 0, 1), y + 12 * u), t >= 1 ? Green : Hot);
            Text(d, false, 24, W / 2, 98 * u, Dim, job.Target != "" ? $"{f.Done * 100:F0}% down, {job.Percent * 100:F0}% needed" : $"{Money(f.Damage)} of {Money(job.Money)}", Align.Center); if (job.Seconds > 0) Text(d, true, 54, W / 2, 128 * u, f.Left < 10 ? Red : White, Clock(MathF.Ceiling(f.Left)), Align.Center);
        }
        var r = W - 44 * u; if (_slow < 1) Text(d, true, 26, r, 34 * u, Hot, "Slow motion", Align.Right); if (f.Fly && !f.Driving) Text(d, true, 26, r, 68 * u, White, "Flying", Align.Right);
        if (_info) { var l = new[] { $"{_fps:F0} fps", $"{f.StepMs:F1} ms physics step", $"{f.Moving:N0} of {f.Bodies:N0} bodies moving", $"{f.Count:N0} pieces", $"{f.Broken:N0} joints broken", $"World speed {f.SimSpeed * 100:F0}%" }; for (var i = 0; i < l.Length; i++) Text(d, false, 22, r, (110 + i * 28) * u, White, l[i], Align.Right); }

        if (f.Driving)
        {
            Text(d, true, 72, r, H - 170 * u, White, $"{MathF.Abs(float3.Dot(f.CarVel, f.CarFwd)) * 3.6f:F0}", Align.Right); Text(d, false, 24, r, H - 84 * u, Dim, "km/h", Align.Right); var hp = Math.Clamp(f.CarHp / 100, 0, 1); d.AddRectFilled(new(r - 200 * u, H - 48 * u), new(r, H - 40 * u), new(20, 18, 16, 170)); d.AddRectFilled(new(r - 200 * u, H - 48 * u), new(r - 200 * u + 200 * u * hp, H - 40 * u), hp < .3f ? Red : Hot); Help(d, "W A S D  drive     Space  handbrake     Right click  hop     E  get out");
        }
        else
        {
            var c = new float2(W / 2, H / 2); d.AddCircleFilled(c, 5 * u, new(0, 0, 0, 110)); d.AddCircleFilled(c, 3 * u, White); if (f.CanDrive) Text(d, true, 28, W / 2, H * .58f, White, "E  drive", Align.Center); if (f.Tool == Tool.Charge && f.Armed > 0) Text(d, true, 28, W / 2, H * .62f, Hot, $"Right click  blow {f.Armed} {(f.Armed == 1 ? "charge" : "charges")}", Align.Center);
            var bw = 186 * u; var gap = 8 * u; var x0 = W / 2 - (bw * Game.ToolCount + gap * (Game.ToolCount - 1)) / 2; var y = H - 112 * u;
            for (var i = 0; i < Game.ToolCount; i++) { var bx = x0 + i * (bw + gap); var on = (int)f.Tool == i; var none = f.Ammo[i] == 0; d.AddRectFilled(new(bx, y), new(bx + bw, y + 54 * u), on ? Hot : new(20, 18, 16, none ? (byte)90 : (byte)165)); var col = on ? Ink : none ? Fade(Dim, .5f) : White; d.AddText(_font, 21 * u, new(bx + 12 * u, y + 16 * u), Fade(col, .75f), $"{i + 1}"); d.AddText(_font, 23 * u, new(bx + 30 * u, y + 15 * u), col, Game.ToolNames[i]); if (f.Ammo[i] >= 0) { var s = $"{f.Ammo[i]}"; var ww = _bold.CalcTextSizeA(22 * u, float.MaxValue, 0, s).X; d.AddText(_bold, 22 * u, new(bx + bw - 12 * u - ww, y + 11 * u), col, s); } }
            if (f.Time < 45 || f.Job == 0 && f.Time < 90) Help(d, "Shift  run     Q  slow motion     V  fly     E  drive     R  rebuild     Esc  menu");
        }

        if (f.Won || f.Lost)
        {
            if (f.Won && _savedFor != f.Epoch) { _savedFor = f.Epoch; if (!SelfTest && (_best[f.Job] <= 0 || f.Time < _best[f.Job])) { _best[f.Job] = f.Time; Store(); } } var a = Math.Clamp(f.EndTime * 3 - 1.5f, 0, 1) * Math.Clamp(9 - f.EndTime, f.Lost ? 1 : .0f, 1); var y = H * .27f; d.AddRectFilled(new(0, y - 16 * u), new(W, y + 178 * u), Fade(new(18, 16, 14, 205), a));
            Text(d, true, 86, W / 2, y - 14 * u, Fade(f.Won ? Hot : Red, a), f.Won ? "Demolished" : "Out of time", Align.Center); Text(d, false, 30, W / 2, y + 108 * u, Fade(White, a), f.Won ? $"{Clock(f.Time)}, {Money(f.Damage)} of damage.   Enter  next job     R  again" : $"{Money(f.Damage)} of {Money(job.Money)}.   Enter  try again", Align.Center);
        }
        else if (f.Job is 2 or 3 && f.Ammo[2] == 0 && f.Armed == 0 && f.Moving < 30 && f.Time > 8) Text(d, true, 30, W / 2, H * .66f, White, "Out of charges.   R  try again", Align.Center);
        if (f.Job == 0 && f.Damage > _best[0] + 1000 && !SelfTest) { _best[0] = f.Damage; _dirtyBest = true; }
    }
    bool _dirtyBest; void Store() { try { File.WriteAllLines(Save, _best.Select(b => b.ToString("F1", System.Globalization.CultureInfo.InvariantCulture))); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    void Help(ImDrawListPtr d, string s) => Text(d, false, 21, _size.X / 2f, _size.Y - 40 * _scale, new(225, 220, 208), s, Align.Center);

    void Pause(ImDrawListPtr d, Frame f)
    {
        float W = _size.X, H = _size.Y, u = _scale, w = 460 * u, x = W / 2 - w / 2, y = H * .30f, h = 62 * u; Text(d, true, 64, W / 2, H * .17f, White, "Paused", Align.Center); if (_dirtyBest) { _dirtyBest = false; Store(); }
        if (Button(d, x, y, w, h, "", "Keep going", "Enter")) SetPause(false); if (Button(d, x, y + 72 * u, w, h, "", "Rebuild the town", "R")) Start(f.Job); if (Button(d, x, y + 144 * u, w, h, "", "Choose a job", "Backspace")) Menu();
        if (Button(d, x, y + 216 * u, w, h, "", "Mouse speed", $"{_sens * 100:F0}%")) _sens = _sens >= 2 ? .4f : _sens + .2f; if (Button(d, x, y + 288 * u, w, h, "", "Sound", _audio is { Muted: false } ? "On" : "Off") && _audio != null) _audio.Muted = !_audio.Muted;
        Text(d, false, 22, W / 2, y + 376 * u, White, "W A S D move    Shift run    Space jump    Left click use tool    Right click aim, or blow charges    Wheel or 1 to 7 change tool", Align.Center); Text(d, false, 22, W / 2, y + 408 * u, White, "E drive    Q slow motion    V fly    F3 numbers    F11 full screen", Align.Center);
    }

    void Title(ImDrawListPtr d)
    {
        float W = _size.X, H = _size.Y, u = _scale, x = 84 * u; if (_dirtyBest) { _dirtyBest = false; Store(); } d.AddRectFilledMultiColor(new(0, 0), new(W * .62f, H), 0xD00C1014, 0x000C1014, 0x000C1014, 0xD00C1014);
        Text(d, true, 118, x - 7 * u, 74 * u, White, "KNOCKDOWN"); Text(d, false, 30, x, 216 * u, White, "Everything in this town comes apart.");
        for (var i = 0; i < Game.Jobs.Length; i++) { var j = Game.Jobs[i]; var best = _best[i] <= 0 ? "" : i == 0 ? Money(_best[i]) : Clock((float)_best[i]); if (Button(d, x, (300 + i * 94) * u, 700 * u, 84 * u, $"{i + 1}", j.Name, best, j.Goal)) Start(i); }
        Text(d, false, 20, x, H - 88 * u, Dim, "Built with BRUTAL, Copyright (c) 2024 Ahwoo Limited. Physics by Jolt. Surface photos from Poly Haven."); Text(d, false, 20, x, H - 58 * u, Dim, "Click a job, or press 1 to 5.    M  sound    F11  full screen    Esc  quit"); if (_loading) Text(d, false, 24, W - 44 * u, H - 62 * u, White, "Rebuilding the town", Align.Right);
    }

    // ---- checks ----

    /// <summary>Sets up a view, sets off some blasts, and saves a picture, so the look can be judged without a person playing.</summary>
    public void Shot(string path, float3 eye, float yaw, float pitch, List<float[]> booms, float pre, float post, int tool, bool hud, int job, bool title)
    {
        using var gl = new OpenGlBackend(); _size = _window.FramebufferSize; Still = true; _title = title; if (job > 0) { _game.Load(job); } if (tool < 0) Fixed = (eye, yaw, pitch); else { _game.Pos = eye; _game.Fly = true; _game.Tool = (Tool)tool; } if (title) Fixed = null; _yaw = yaw; _pitch = pitch; NoHud = !hud; _input = new Input { Yaw = yaw, Pitch = pitch };
        void Run(float s) { for (var t = 0f; t < s; t += World.Dt) { OneStep(1 / 60.0); if (_game.W.Assemblies.Any(a => a.Solve is { IsCompleted: false })) Thread.Sleep(5); } } Run(pre + .05f); foreach (var b in booms) if (b.Length > 6) { _game.Test((int)b[0], new(b[1], b[2], b[3]), new(b[4], b[5], b[6]), b.Length > 7 ? (int)b[7] : 1, b.Length > 8 ? b[8] : 0, Run); } else { _game.W.Explode(new(b[0], b[1], b[2]), b[3], b[4]); Run(b.Length > 5 ? b[5] : .05f); } Run(post);
        if (Clean) { _game.Fx.Clear(); foreach (var p in _game.W.Pieces) if (p != null) p.Burn = 0; Publish(1 / 60.0); }
        Render(null, gl, 40, 1 / 60f, true); OpenGl.Finish(); var sw = Stopwatch.StartNew(); for (var i = 0; i < 20; i++) Render(null, gl, 40, 1 / 60f, true); OpenGl.Finish(); Console.WriteLine($"SHOT {Path.GetFileName(path)} draw={sw.Elapsed.TotalMilliseconds / 20:F2} ms step={_front.StepMs:F1} ms moving={_front.Moving} pieces={_front.Count} parts={_front.PartN}");
        Renderer.Profile = true; Renderer.Times.Clear(); for (var i = 0; i < 10; i++) Render(null, gl, 40, 1 / 60f, true); Console.WriteLine("  ms by pass: " + string.Join(", ", Renderer.Times.Select(t => $"{t.Key} {t.Value / 10:F2}"))); Renderer.SavePng(_size, path); _game.Dispose();
    }

    /// <summary>A quick real-window check: opens, goes full screen and back, starts a game, frees the mouse, quits.</summary>
    public static bool Peek; int _peek; void PeekScript(double t) { if (_peek == 0 && t > 3.2) { _peek++; KeyDown(GlfwKey.F11); } else if (_peek == 1 && t > 5) { _peek++; Console.WriteLine($"full screen {_size} {_fps:F0} fps"); KeyDown(GlfwKey.F11); } else if (_peek == 2 && t > 6) { _peek++; Console.WriteLine($"window {_size} {_fps:F0} fps"); Start(1); } else if (_peek == 3 && t > 9) { _peek++; Console.WriteLine($"playing {Playing} loading {_loading} {_fps:F0} fps, sound {_audio != null}"); SetPause(true); } else if (_peek == 4 && t > 9.5) _window.ShouldClose = true; }
    string? _snap; int _snaps; public static string? SnapDir;
    double _tPrev, _tWorst, _tMark; int _tFrames, _tStage; readonly List<double> _tAll = [];
    // Plays the real, threaded game through the same handlers as a person, in a hidden window, and prints timings.
    void Script(double t)
    {
        if (_audio != null) _audio.Muted = true; var ft = t - _tPrev; _tWorst = Math.Max(_tWorst, ft); _tPrev = t; _tFrames++; _tAll.Add(ft); var f = _front; var since = t - _tMark; if (SnapDir != null && _tStage is 3 or 5 or 6 or 8 && since > 2.2 + 3 * (_snaps % 2) && _snaps < 2 * (_tStage == 3 ? 1 : _tStage == 5 ? 2 : _tStage == 6 ? 3 : 4)) _snap = Path.Combine(SnapDir!, $"s{_tStage}_{_snaps++}.png");
        void Next(string name) { _tAll.Sort(); Console.WriteLine($"{t:F1}s {name}: job {f.Job} damage {f.Damage:N0} moving {f.Moving} pieces {f.Count}, {_tFrames / Math.Max(.01, since):F0} fps, 99th pct frame {_tAll[(int)(_tAll.Count * .99)] * 1000:F1} ms, worst {_tWorst * 1000:F0} ms, step {f.StepMs:F1} ms, world speed {f.SimSpeed * 100:F0}%, pos {f.Pos.X:F1},{f.Pos.Y:F1},{f.Pos.Z:F1}{(f.Driving ? " driving" : "")}{(f.Won ? " WON" : "")}{(f.Lost ? " LOST" : "")}"); _tMark = t; _tFrames = 0; _tWorst = 0; _tAll.Clear(); _tStage++; }
        void Face(float3 p) { var d = float3.Normalize(p - (f.Pos + new float3(0, 1.68f, 0))); _yaw = MathF.Atan2(d.Z, d.X); _pitch = MathF.Asin(d.Y); }
        switch (_tStage)
        {
            case 0 when since > 3: Next("menu with blasts"); Start(0); break;
            case 1 when !_loading && since > 2: Next("load"); break;
            case 2: _keys.Add(GlfwKey.W); if (since > 2) { _keys.Clear(); Next("walk"); } break;
            case 3: Face(new(16, 3 + 4 * MathF.Sin((float)t * 2), -14 + 6 * MathF.Sin((float)t))); _left = true; if (since > 9) { _left = false; Next("rockets at the office"); } break;
            case 4 when since > 6: Next("aftermath"); KeyDown(GlfwKey.Q); KeyDown(GlfwKey.Number7); break;
            case 5: _left = true; Face(new(-14, 2, -14)); if (since > 3) { _left = false; KeyDown(GlfwKey.Q); Next("rifle in slow motion"); KeyDown(GlfwKey.Number5); } break;
            case 6: Face(new(-14, 1 + (float)since % 3, -14)); _left = (int)(since * 4) % 2 == 0; if (since > 8) { _left = false; Next("meteors"); Start(4); } break;
            case 7 when !_loading && since > 2: Next("rush hour load"); _commands.Enqueue(() => { var c = _game.Cars[0]; foreach (var k in _game.Cars) if (float3.Distance(k.Body.WCom, new(-1.6f, 0, 14)) < float3.Distance(c.Body.WCom, new(-1.6f, 0, 14))) c = k; _game.Pos = c.Body.WCom + new float3(1.9f, -.3f, 0); _game.Use(); }); _keys.Add(GlfwKey.W); break;
            case 8: if (since > 3 && since < 3.05) Console.WriteLine($"   speed after 3 s: {f.CarVel.Length() * 3.6f:F0} km/h at {f.Pos}"); if (since > 3) _keys.Add(GlfwKey.D); if (since > 9) { _keys.Clear(); Next("driving, full gas then hard right"); KeyDown(GlfwKey.E); _tStage = 9; } break;
            case 9 when since > 1: Next("got out"); KeyDown(GlfwKey.Escape); break;
            case 10 when since > 1: Next("pause"); KeyDown(GlfwKey.Enter); break;
            case 11 when since > 1: Next("resume"); KeyDown(GlfwKey.Escape); KeyDown(GlfwKey.Backspace); break;
            case 12 when since > 3: Next("menu again"); _window.ShouldClose = true; break;
        }
    }
}
