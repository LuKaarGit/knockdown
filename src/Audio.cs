using System.Runtime.InteropServices;
using Brutal.Numerics;
using Brutal.OpenAlApi;

namespace Knockdown;

/// <summary>Every sound is made here at startup from noise and sine waves; nothing is loaded from disk.</summary>
public sealed class Audio : IDisposable
{
    const int Rate = 44100; readonly Device _device; readonly Context _context; readonly AlSource[] _voices = new AlSource[40]; readonly float[] _loud = new float[40]; readonly double[] _until = new double[40]; readonly List<AlBuffer> _buffers = []; readonly Dictionary<Snd, (AlBuffer[] B, float Gain, float Ref, float Len)> _bank = [];
    readonly AlSource _rumble, _engine, _wind; float _rg, _eg, _ep = 1; readonly Random _r = new(3); readonly Dictionary<Snd, double> _last = []; public bool Muted;

    float N() => (float)_r.NextDouble() * 2 - 1;
    static float S(float f, float t) => MathF.Sin(6.2832f * f * t);
    static float E(float t, float k) => MathF.Exp(-t * k);

    public Audio()
    {
        _device = Alc.OpenDevice(); _context = _device.CreateContext(); _context.MakeCurrent();
        void Add(Snd s, float gain, float reach, float len, int n, Func<int, Func<float, float>> make) => _bank[s] = ([.. Enumerable.Range(0, n).Select(i => Make(len, make(i)))], gain, reach, len);
        // A blast is a crack, a falling low thump, and a long dark tail of rubble-filtered noise.
        Func<float, float> Boom(float low, float tail, float crack) { float a = 0, b = 0, c = 0; return t => { var n = N(); a += (n - a) * (.02f + .5f * E(t, 9)); b += (a - b) * (.05f + .4f * E(t, 6)); c += (n - c) * .012f; var th = S(1, low * t + low * .16f * (1 - E(t, 9))); return MathF.Tanh((n * crack * E(t, 45) + b * 2.6f * E(t, tail) + c * 5 * E(t, tail * .55f) * MathF.Min(1, t * 12) + th * 1.5f * E(t, tail * .8f)) * 1.35f) * MathF.Min(1, t * 900); }; }
        Add(Snd.Boom, .95f, 14, 2.6f, 3, i => Boom(44 + i * 5, 2.7f, 1.3f)); Add(Snd.BigBoom, 1, 24, 4.2f, 2, i => Boom(31 + i * 3, 1.5f, 1.5f));
        // Masonry: a cluster of short knocks, each its own little filtered burst.
        Func<float, float> Rock(int hits, float spread, float pitch, float dec) { var h = Enumerable.Range(0, hits).Select(_ => (T: hits == 1 ? 0 : (float)_r.NextDouble() * spread, F: pitch * (.6f + (float)_r.NextDouble() * .9f), G: .4f + (float)_r.NextDouble() * .6f)).ToArray(); float a = 0, b = 0; return t => { var env = 0f; var tone = 0f; foreach (var (T, F, G) in h) if (t >= T) { var u = t - T; env += G * E(u, dec); tone += G * S(F, u) * E(u, dec * 1.3f); } var n = N(); a += (n - a) * .28f; b += (a - b) * .22f; return MathF.Tanh((b * 2.3f * env + tone * .32f) * 1.1f); }; }
        Add(Snd.Stone, .6f, 5, .45f, 4, i => Rock(3, .12f, 170 + i * 35, 22)); Add(Snd.Crash, .95f, 11, 1.7f, 4, i => Rock(26, 1.05f, 90 + i * 22, 11)); Add(Snd.Thud, .8f, 4, .3f, 3, i => Rock(1, 0, 72 + i * 14, 20));
        Func<float, float> Clang(float f, float dec) { float[] m = [1, 1.51f, 2.27f, 2.93f, 3.71f, 5.3f]; var k = m.Select(x => x * (1 + N() * .05f)).ToArray(); return t => { var s = 0f; for (var i = 0; i < k.Length; i++) s += S(f * k[i], t) * E(t, dec * (1 + i * .55f)) / (1 + i * .4f); return MathF.Tanh(s * .55f + N() * .7f * E(t, 60)); }; }
        Add(Snd.Metal, .5f, 6, .9f, 4, i => Clang(190 + i * 63, 6.5f)); Add(Snd.Creak, .5f, 12, 2f, 3, i => { var f = 70 + i * 21f; float p = 0, lp = 0; return t => { p += f * (1 + .35f * S(.9f, t) + .1f * S(4.3f, t)) / Rate; var saw = (p % 1) * 2 - 1; lp += (saw - lp) * (.05f + .04f * S(1.7f, t)); return lp * 2 * MathF.Min(1, t * 3) * E(MathF.Max(0, t - .6f), 2.6f) * (.75f + .25f * N()); }; });
        Add(Snd.Wood, .6f, 5, .4f, 4, i => { var r = Rock(4, .13f, 260 + i * 60, 30); return t => MathF.Tanh(r(t) * 1.5f + N() * .8f * E(t, 90)); });
        Func<float, float> Shards(int n, float spread) { var h = Enumerable.Range(0, n).Select(_ => (T: MathF.Pow((float)_r.NextDouble(), 1.8f) * spread, F: 2300 + (float)_r.NextDouble() * 5200, G: .12f + (float)_r.NextDouble() * .3f, D: 14 + (float)_r.NextDouble() * 40)).ToArray(); return t => { var s = N() * .55f * E(t, 34); foreach (var (T, F, G, D) in h) if (t > T) s += S(F, t - T) * G * E(t - T, D); return MathF.Tanh(s * .8f); }; }
        Add(Snd.Glass, .5f, 6, 1.1f, 4, i => Shards(34, .7f)); Add(Snd.Tinkle, .25f, 4, .5f, 4, i => Shards(7, .25f));
        Add(Snd.Swing, .35f, 4, .3f, 2, i => { float a = 0, b = 0; return t => { var w = MathF.Sin(MathF.Min(1, t / .28f) * 3.1416f); a += (N() - a) * (.05f + .25f * w); b += (a - b) * .5f; return (a - b) * 3 * w * w; }; });
        Add(Snd.Launch, .7f, 8, 1.2f, 2, i => { float a = 0, b = 0; return t => { a += (N() - a) * .35f; b += (a - b) * (.1f + .3f * E(t, 4)); return MathF.Tanh((b * 3 * E(t, 3.4f) + S(80, t) * E(t, 14)) * 1.2f) * MathF.Min(1, t * 300); }; });
        Add(Snd.Beep, .3f, 6, .16f, 1, i => t => (S(1560, t) + .3f * S(3120, t)) * .5f * MathF.Min(1, MathF.Min(t, .16f - t) * 200)); Add(Snd.Click, .4f, 3, .06f, 1, i => t => (S(1900, t) * .5f + N() * .5f) * E(t, 110));
        Add(Snd.Fire, .35f, 5, .9f, 3, i => { float a = 0; return t => { a += (N() - a) * .08f; return (a * 1.6f + (_r.NextDouble() < .0022 ? N() * 2 : 0)) * MathF.Min(1, MathF.Min(t, .9f - t) * 6); }; });
        Add(Snd.Cash, .4f, 9, .5f, 1, i => t => (S(1318, t) * E(t, 9) + (t > .07f ? S(1760, t) * E(t - .07f, 8) : 0)) * .4f);
        Add(Snd.Win, .55f, 99, 2.2f, 1, i => t => { float[] f = [392, 523.25f, 659.25f, 784, 1046.5f]; var s = 0f; for (var k = 0; k < 5; k++) { var u = t - k * .11f; if (u > 0) s += (S(f[k], u) + .4f * S(f[k] * 2, u) + .2f * S(f[k] * 3, u)) * E(u, 2.4f) * MathF.Min(1, u * 120); } return MathF.Tanh(s * .33f); });
        float r1 = 0, r2 = 0, w1 = 0, w2 = 0; AlBuffer Loop(float len, Func<float, float> f) { var raw = new float[(int)(len * Rate) + Rate / 2]; for (var i = 0; i < raw.Length; i++) raw[i] = f(i / (float)Rate); var n = raw.Length - Rate / 2; for (var i = 0; i < Rate / 2; i++) { var k = i / (Rate / 2f); raw[i] = raw[i] * k + raw[n + i] * (1 - k); } return Bake(raw.AsSpan(0, n)); }
        var rum = Loop(4, t => { r1 += (N() - r1) * .035f; r2 += (r1 - r2) * .2f; return MathF.Tanh(r2 * 9 * (.8f + .2f * S(3.1f, t))); }); var wind = Loop(6, t => { w1 += (N() - w1) * .02f; w2 += (w1 - w2) * .3f; return w2 * 3.2f * (.6f + .4f * S(.33f, t)); });
        var eng = Bake(Enumerable.Range(0, Rate).Select(i => { var t = i / (float)Rate; var p = t * 50 % 1; var s = 0f; for (var k = 1; k < 9; k++) s += MathF.Sin(6.2832f * 50 * k * t + k * k) / k; return MathF.Tanh(s * .8f * (.7f + .3f * S(25, t)) + E(p, 9) * .5f) * .6f; }).ToArray());
        for (var i = 0; i < _voices.Length; i++) { var s = Al.GenSource(); s.SourceRelative = true; s.MaxDistance = 400; _voices[i] = s; }
        _rumble = Start(rum); _wind = Start(wind); _engine = Start(eng);
    }

    AlSource Start(AlBuffer b) { var s = Al.GenSource(); s.Buffer = b; s.SourceRelative = true; s.Looping = true; s.Gain = 0; s.Play(); return s; }
    AlBuffer Make(float seconds, Func<float, float> f) { var p = new float[(int)(seconds * Rate)]; for (var i = 0; i < p.Length; i++) p[i] = f(i / (float)Rate) * MathF.Min(1, (p.Length - i) / 700f); return Bake(p); }
    AlBuffer Bake(ReadOnlySpan<float> p) { var pcm = new short[p.Length]; for (var i = 0; i < pcm.Length; i++) pcm[i] = (short)(Math.Clamp(p[i], -1, 1) * 32000); var b = Al.GenBuffer(); b.SetData(AlFormat.Mono16, MemoryMarshal.AsBytes<short>(pcm), Rate); _buffers.Add(b); return b; }

    /// <summary>Positions are given to OpenAL in the camera's own frame, so left stays left as the player turns.</summary>
    public void Play(Snd s, float3 at, float gain, float pitch, in Camera c, double now, float slow)
    {
        if (Muted || !_bank.TryGetValue(s, out var k)) return; var gap = s is Snd.Boom or Snd.BigBoom ? .035 : .045; if (_last.TryGetValue(s, out var l) && now - l < gap) return; var d = at - c.Eye; var dist = d.Length(); var heard = gain * k.Gain * k.Ref / MathF.Max(k.Ref, dist); if (heard < .012f) return;
        // When every voice is busy the quietest one gives way.
        var v = 0; var min = float.MaxValue; for (var i = 0; i < _voices.Length; i++) { var q = now > _until[i] ? -1 : _loud[i] * (float)Math.Min(1, (_until[i] - now) * 2); if (q < min) { min = q; v = i; } } if (min > heard) return; _last[s] = now;
        pitch *= slow; var x = _voices[v]; x.Stop(); x.Buffer = k.B[_r.Next(k.B.Length)]; x.ReferenceDistance = k.Ref; x.Position = dist < .5f ? new(0, 0, -.5f) : new(float3.Dot(d, c.Right), float3.Dot(d, c.Up), -float3.Dot(d, c.Fwd)); x.Gain = Math.Clamp(gain * k.Gain, 0, 1); x.Pitch = Math.Clamp(pitch, .2f, 2.5f); x.Play(); _loud[v] = heard; _until[v] = now + k.Len / pitch;
    }

    public void Loops(int moving, bool driving, float rpm, float gas, float slow, bool quiet)
    {
        var want = Muted || quiet ? 0 : MathF.Min(MathF.Sqrt(MathF.Max(0, moving - 40) / 1800f), 1) * .5f; _rg += (want - _rg) * (want > _rg ? .1f : .03f); var r = _rumble; r.Gain = _rg; r.Pitch = slow; var w = _wind; w.Gain = Muted ? 0 : .10f;
        _eg += ((Muted || quiet || !driving ? 0 : .16f + gas * .16f) - _eg) * .15f; _ep += (Math.Clamp(rpm / 2300f, .45f, 2.6f) - _ep) * .2f; var e = _engine; e.Gain = _eg; e.Pitch = _ep * slow;
    }

    public void Dispose() { foreach (var s in _voices) s.Stop(); _rumble.Stop(); _wind.Stop(); _engine.Stop(); Al.DeleteSources([.. _voices, _rumble, _wind, _engine]); Al.DeleteBuffers([.. _buffers]); Context.MakeCurrent(null); _context.Dispose(); _device.Dispose(); }
}
