using System.Runtime.InteropServices;
using Brutal.Numerics;
using Brutal.OpenAlApi;

namespace Knockdown;

/// <summary>Plays the sounds that Synth makes.</summary>
public sealed class Audio : IDisposable
{
    const int Rate = 44100; readonly Device _device; readonly Context _context; readonly AlSource[] _voices = new AlSource[40]; readonly float[] _loud = new float[40]; readonly double[] _until = new double[40]; readonly List<AlBuffer> _buffers = []; readonly Dictionary<Snd, (AlBuffer[] B, float Gain, float Ref, float Len)> _bank = [];
    readonly AlSource _rumble, _engine, _wind; float _rg, _eg, _ep = 1; readonly Random _r = new(3); readonly Dictionary<Snd, double> _last = []; public bool Muted;

    public Audio()
    {
        _device = Alc.OpenDevice(); _context = _device.CreateContext(); _context.MakeCurrent();
        var y = new Synth(); foreach (var (k, v) in y.Bank) _bank[k] = ([.. v.B.Select(b => Bake(b))], v.Gain, v.Ref, v.Len);
        for (var i = 0; i < _voices.Length; i++) { var s = Al.GenSource(); s.SourceRelative = true; s.MaxDistance = 400; _voices[i] = s; }
        _rumble = Start(Bake(y.Rumble)); _wind = Start(Bake(y.Wind)); _engine = Start(Bake(y.Engine));
    }

    AlSource Start(AlBuffer b) { var s = Al.GenSource(); s.Buffer = b; s.SourceRelative = true; s.Looping = true; s.Gain = 0; s.Play(); return s; }
    AlBuffer Bake(ReadOnlySpan<float> p) { var pcm = new short[p.Length]; for (var i = 0; i < pcm.Length; i++) pcm[i] = (short)(Math.Clamp(p[i], -1, 1) * 32000); var b = Al.GenBuffer(); b.SetData(AlFormat.Mono16, MemoryMarshal.AsBytes<short>(pcm), Rate); _buffers.Add(b); return b; }

    /// <summary>Positions are given to OpenAL in the camera's own frame, so left stays left as the player turns.</summary>
    public void Play(Snd s, float3 at, float gain, float pitch, in Camera c, double now, float slow)
    {
        if (Muted || !_bank.TryGetValue(s, out var k)) return; var gap = s is Snd.Boom or Snd.BigBoom or Snd.Pistol or Snd.Rifle ? .035 : .045; if (_last.TryGetValue(s, out var l) && now - l < gap) return; var d = at - c.Eye; var dist = d.Length(); var heard = gain * k.Gain * k.Ref / MathF.Max(k.Ref, dist); if (heard < .012f) return;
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
