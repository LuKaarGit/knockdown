namespace Knockdown;

/// <summary>Every sound is made here at startup from noise and sine waves; nothing is loaded from disk.</summary>
public sealed class Synth
{
    public const int Rate = 44100; readonly Random _r = new(3); public readonly Dictionary<Snd, (float[][] B, float Gain, float Ref, float Len)> Bank = []; public readonly float[] Rumble, Wind, Engine;

    float N() => (float)_r.NextDouble() * 2 - 1;
    static float S(float f, float t) => MathF.Sin(6.2832f * f * t);
    static float E(float t, float k) => MathF.Exp(-t * k);
    static float[] Make(float seconds, Func<float, float> f) { var p = new float[(int)(seconds * Rate)]; for (var i = 0; i < p.Length; i++) p[i] = f(i / (float)Rate) * MathF.Min(1, (p.Length - i) / 700f); return p; }

    public Synth()
    {
        void Add(Snd s, float gain, float reach, float len, int n, Func<int, Func<float, float>> make) => Bank[s] = ([.. Enumerable.Range(0, n).Select(i => Make(len, make(i)))], gain, reach, len);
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
        // A shot is a hard crack, a short bark under it, and an echo off the town.
        Func<float, float> Shot(float low, float bark, float echo) { float a = 0, b = 0, c = 0; return t => { var n = N(); a += (n - a) * (.12f + .6f * E(t, 40)); b += (a - b) * .3f; c += (n - c) * .05f; var e = t < .07f ? 0 : E(t - .07f, 5.5f); return MathF.Tanh((n * 1.5f * E(t, 130) + b * 3.2f * E(t, bark) + S(1, low * t + low * .05f * (1 - E(t, 30))) * 1.1f * E(t, bark * 1.2f) + c * echo * e) * 1.4f) * MathF.Min(1, t * 2500); }; }
        Add(Snd.Pistol, .55f, 9, .7f, 3, i => Shot(150 + i * 12, 26, 1.6f)); Add(Snd.Rifle, .7f, 12, 1f, 4, i => Shot(96 + i * 8, 19, 3.2f));
        Add(Snd.Ricochet, .35f, 7, .7f, 3, i => { var f = 1900f + i * 420; float p = 0; return t => { p += f * (1 - .62f * MathF.Min(1, t * 1.7f)) * (1 + .03f * S(23, t)) / Rate; return (S(1, p) * .7f + S(2, p) * .25f + N() * .5f * E(t, 60)) * E(t, 5.5f); }; });
        Add(Snd.Swing, .35f, 4, .3f, 2, i => { float a = 0, b = 0; return t => { var w = MathF.Sin(MathF.Min(1, t / .28f) * 3.1416f); a += (N() - a) * (.05f + .25f * w); b += (a - b) * .5f; return (a - b) * 3 * w * w; }; });
        Add(Snd.Launch, .7f, 8, 1.2f, 2, i => { float a = 0, b = 0; return t => { a += (N() - a) * .35f; b += (a - b) * (.1f + .3f * E(t, 4)); return MathF.Tanh((b * 3 * E(t, 3.4f) + S(80, t) * E(t, 14)) * 1.2f) * MathF.Min(1, t * 300); }; });
        Add(Snd.Beep, .3f, 6, .16f, 1, i => t => (S(1560, t) + .3f * S(3120, t)) * .5f * MathF.Min(1, MathF.Min(t, .16f - t) * 200)); Add(Snd.Click, .4f, 3, .06f, 1, i => t => (S(1900, t) * .5f + N() * .5f) * E(t, 110));
        Add(Snd.Fire, .35f, 5, .9f, 3, i => { float a = 0; return t => { a += (N() - a) * .08f; return (a * 1.6f + (_r.NextDouble() < .0022 ? N() * 2 : 0)) * MathF.Min(1, MathF.Min(t, .9f - t) * 6); }; });
        Add(Snd.Cash, .4f, 9, .5f, 1, i => t => (S(1318, t) * E(t, 9) + (t > .07f ? S(1760, t) * E(t - .07f, 8) : 0)) * .4f);
        Add(Snd.Win, .55f, 99, 2.2f, 1, i => t => { float[] f = [392, 523.25f, 659.25f, 784, 1046.5f]; var s = 0f; for (var k = 0; k < 5; k++) { var u = t - k * .11f; if (u > 0) s += (S(f[k], u) + .4f * S(f[k] * 2, u) + .2f * S(f[k] * 3, u)) * E(u, 2.4f) * MathF.Min(1, u * 120); } return MathF.Tanh(s * .33f); });
        float r1 = 0, r2 = 0, w1 = 0, w2 = 0; float[] Loop(float len, Func<float, float> f) { var raw = new float[(int)(len * Rate) + Rate / 2]; for (var i = 0; i < raw.Length; i++) raw[i] = f(i / (float)Rate); var n = raw.Length - Rate / 2; for (var i = 0; i < Rate / 2; i++) { var k = i / (Rate / 2f); raw[i] = raw[i] * k + raw[n + i] * (1 - k); } return raw[..n]; }
        Rumble = Loop(4, t => { r1 += (N() - r1) * .035f; r2 += (r1 - r2) * .2f; return MathF.Tanh(r2 * 9 * (.8f + .2f * S(3.1f, t))); }); Wind = Loop(6, t => { w1 += (N() - w1) * .02f; w2 += (w1 - w2) * .3f; return w2 * 3.2f * (.6f + .4f * S(.33f, t)); });
        Engine = Enumerable.Range(0, Rate).Select(i => { var t = i / (float)Rate; var p = t * 50 % 1; var s = 0f; for (var k = 1; k < 9; k++) s += MathF.Sin(6.2832f * 50 * k * t + k * k) / k; return MathF.Tanh(s * .8f * (.7f + .3f * S(25, t)) + E(p, 9) * .5f) * .6f; }).ToArray();
    }
}
