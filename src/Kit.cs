using System.Text.Json;
using Brutal.Numerics;

namespace Knockdown;

/// <summary>Detailed parts modelled in Blender (assets/kit.blend). Each has a mesh to look at and a convex solid that carries load and breaks.</summary>
public static class Kit
{
    // The browser build has no folder next to it, so there the file travels inside the program.
    static byte[] Bytes() { using var s = typeof(Kit).Assembly.GetManifestResourceStream("kit.json"); if (s == null) return File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "assets", "kit.json")); var b = new byte[s.Length]; s.ReadExactly(b); return b; }
    public sealed record Part(Mat M, uint Color, Poly Hull, float3[] Tris, uint[] Tags);
    static readonly Dictionary<string, Part[]> _all = Load();
    public static Part[] Get(string name) => _all[name];

    static Dictionary<string, Part[]> Load()
    {
        using var d = JsonDocument.Parse(Bytes()); var r = new Dictionary<string, Part[]>();
        static float3[] V(JsonElement e) { var a = e.EnumerateArray().Select(x => x.GetSingle()).ToArray(); var v = new float3[a.Length / 3]; for (var i = 0; i < v.Length; i++) v[i] = new(a[i * 3], a[i * 3 + 1], a[i * 3 + 2]); return v; }
        foreach (var a in d.RootElement.EnumerateObject())
            r[a.Name] = [.. a.Value.EnumerateArray().Select(p =>
            {
                var m = Enum.Parse<Mat>(p.GetProperty("m").GetString()!); var c = p.GetProperty("c"); var t = V(p.GetProperty("v")); var tag = (uint)m << 20 | (p.GetProperty("flag").GetInt32() != 0 ? 1u << 25 : 0);
                return new Part(m, Build.Rgb(c[0].GetInt32(), c[1].GetInt32(), c[2].GetInt32()), Poly.FromFaces(p.GetProperty("hull").EnumerateArray().Select(V)), t, [.. Enumerable.Repeat(tag, t.Length / 3)]);
            })];
        // One wheel is one lump: tyre and rim share a solid.
        var w = r["wheel"]; r["wheel"] = [w[0] with { Tris = [.. w[0].Tris, .. w.Skip(1).SelectMany(p => p.Tris).Select(v => new float3(v.X * 1.38f, v.Y * 1.08f, v.Z * 1.08f))], Tags = [.. w.SelectMany(p => p.Tags)] }];
        return r;
    }
}
