using System.Runtime.InteropServices;
using System.Text;
using Brutal.Numerics;
using Brutal.OpenGlApi;
using Brutal.StbApi;
using static Brutal.OpenGlApi.OpenGl;

namespace Knockdown;

[StructLayout(LayoutKind.Sequential)] public struct PosePair { public Pose Cur, Prev; }

public struct Camera
{
    public float3 Eye, Fwd, Right, Up; public float Roll, Fov; public const float Near = .07f, Far = 900f; public float4x4 View, Proj;
    public void Build(float aspect)
    {
        var r = float3.Normalize(float3.Cross(Fwd, float3.UnitY)); var u = float3.Cross(r, Fwd); var (s, c) = MathF.SinCos(Roll); Up = u * c + r * s; Right = float3.Cross(Fwd, Up);
        View = float4x4.CreateLookAt(Eye, Eye + Fwd, Up); Proj = float4x4.CreatePerspectiveFieldOfView(Fov, aspect, Near, Far);
    }
}

public sealed unsafe class Renderer
{
    const int ShadowSize = 2048, BloomLevels = 6, TexSize = 1024; static readonly string[] Layers = ["concrete", "brick", "plaster", "wood", "steel", "roof", "sheet", "bark", "asphalt", "grass", "pave", "rough", "rubble", "grain", "metal"]; static readonly float[] Reach = [15, 48, 135];
    static readonly float3 Sun = float3.Normalize(new float3(-.66f, .50f, .50f));
    readonly GlProgram _mesh, _meshSh, _ground, _chip, _part, _sky, _ao, _aoMul, _down, _up, _final, _image; readonly GlVertexArray _meshVao, _chipVao, _partVao, _empty; readonly GlBuffer _verts, _bodies, _pieces, _chips, _parts, _lights;
    readonly GlFramebuffer[] _shFbo = new GlFramebuffer[3]; readonly GlTexture _shTex, _alb, _nrm, _noise, _logo; readonly float _logoAspect; readonly float4[] _avg = new float4[16]; readonly float4x4[] _sh = new float4x4[3]; float3 _texel;
    GlFramebuffer _msFbo, _hdrFbo, _partFbo, _aoFbo; GlTexture _msColor, _msDepth, _hdr, _depth, _aoTex; readonly GlTexture[] _bloom = new GlTexture[BloomLevels]; readonly GlFramebuffer[] _bloomFbo = new GlFramebuffer[BloomLevels]; int2 _size; readonly Dictionary<(uint, string), int> _loc = [];

    public Renderer()
    {
        _mesh = Program(Shaders.MeshVs, Shaders.MeshFs, "mesh"); _meshSh = Program(Shaders.ShadowVs, Shaders.ShadowFs, "shadow"); _ground = Program(Shaders.GroundVs, Shaders.GroundFs, "ground"); _chip = Program(Shaders.ChipVs, Shaders.ChipFs, "chip"); _part = Program(Shaders.PartVs, Shaders.PartFs, "particle"); _sky = Program(Shaders.FullVs, Shaders.SkyFs, "sky");
        _ao = Program(Shaders.FullVs, Shaders.AoFs, "ao"); _aoMul = Program(Shaders.FullVs, Shaders.AoMulFs, "ao2"); _down = Program(Shaders.FullVs, Shaders.DownFs, "down"); _up = Program(Shaders.FullVs, Shaders.UpFs, "up"); _final = Program(Shaders.FullVs, Shaders.FinalFs, "final"); _image = Program(Shaders.ImageVs, Shaders.ImageFs, "image");
        _empty = GenVertexArray(); _meshVao = GenVertexArray(); _meshVao.Bind(); _verts = GenBuffer(); _verts.Bind(GlBindTarget.ArrayBuffer); NamedBuffer(_verts, World.MaxVerts * 20L);
        VertexAttribute(new GlAttribute(0, 3, GL_FLOAT, GlScaling.Float, 20, 0)); VertexAttribute(new GlAttribute(1, 4, GL_BYTE, GlScaling.Normalized, 20, 12)); VertexAttribute(new GlAttribute(2, 1, GL_UNSIGNED_INT, GlScaling.Integer, 20, 16)); for (uint i = 0; i < 3; i++) EnableVertexAttribArray(i);
        _chipVao = GenVertexArray(); _chipVao.Bind(); _chips = GenBuffer(); _chips.Bind(GlBindTarget.ArrayBuffer); for (uint i = 0; i < 3; i++) Attr(i, 48, (int)i * 16); _partVao = GenVertexArray(); _partVao.Bind(); _parts = GenBuffer(); _parts.Bind(GlBindTarget.ArrayBuffer); for (uint i = 0; i < 4; i++) Attr(i, 64, (int)i * 16);
        _bodies = GenBuffer(); _pieces = GenBuffer(); _lights = GenBuffer();

        _shTex = GenTex(); BindTexture(GL_TEXTURE_2D_ARRAY, _shTex.Id); TexImage3D(GL_TEXTURE_2D_ARRAY, 0, (int)GL_DEPTH_COMPONENT32F, ShadowSize, ShadowSize, 3, 0, GL_DEPTH_COMPONENT, GL_FLOAT, null); foreach (var (a, b) in new[] { (GL_TEXTURE_MIN_FILTER, GL_LINEAR), (GL_TEXTURE_MAG_FILTER, GL_LINEAR), (GL_TEXTURE_WRAP_S, GL_CLAMP_TO_EDGE), (GL_TEXTURE_WRAP_T, GL_CLAMP_TO_EDGE), (GL_TEXTURE_COMPARE_MODE, GL_COMPARE_REF_TO_TEXTURE), (GL_TEXTURE_COMPARE_FUNC, GL_LEQUAL) }) TexI(a, b, GL_TEXTURE_2D_ARRAY);
        for (var i = 0; i < 3; i++) { _shFbo[i] = Fbo(); FramebufferTextureLayer(GL_FRAMEBUFFER, GL_DEPTH_ATTACHMENT, _shTex.Id, 0, i); NamedFramebufferDrawBuffers(_shFbo[i], [GL_NONE]); }
        (_alb, _nrm) = Materials(); _noise = Noise();

        using var img = Stb.Load(Path.Combine(AppContext.BaseDirectory, "assets", "LOGO_BRUTAL_WHT.png")); _logoAspect = img.Width / (float)img.Height; var fmt = img.Channels == 4 ? GL_RGBA : img.Channels == 3 ? GL_RGB : img.Channels == 2 ? GL_RG : GL_RED; _logo = GenTex(); BindTexture(GL_TEXTURE_2D, _logo.Id); PixelStorei(GL_UNPACK_ALIGNMENT, 1);
        fixed (byte* p = img.AsSpan()) TexImage2D(GL_TEXTURE_2D, 0, (int)GL_RGBA8, img.Width, img.Height, 0, fmt, GL_UNSIGNED_BYTE, p); if (img.Channels == 2) { TexI(GL_TEXTURE_SWIZZLE_G, GL_RED); TexI(GL_TEXTURE_SWIZZLE_B, GL_RED); TexI(GL_TEXTURE_SWIZZLE_A, GL_GREEN); } GenerateMipmap(GL_TEXTURE_2D); TexI(GL_TEXTURE_MIN_FILTER, GL_LINEAR_MIPMAP_LINEAR); TexI(GL_TEXTURE_MAG_FILTER, GL_LINEAR); Check("setup");
    }

    static void NamedBuffer(GlBuffer b, long size) { b.Bind(GlBindTarget.ArrayBuffer); NamedBufferData(b, (nint)size, null, GL_DYNAMIC_DRAW); }

    (GlTexture, GlTexture) Materials()
    {
        var n = Layers.Length; var a = new byte[n][]; var b = new byte[n][]; var dir = Path.Combine(AppContext.BaseDirectory, "assets", "tex");
        Parallel.For(0, n, i =>
        {
            using var d = Stb.Load(Path.Combine(dir, Layers[i] + "_d.jpg")); using var m = Stb.Load(Path.Combine(dir, Layers[i] + "_n.jpg")); using var r = Stb.Load(Path.Combine(dir, Layers[i] + "_r.jpg")); var x = new byte[TexSize * TexSize * 4]; var y = new byte[x.Length]; double cr = 0, cg = 0, cb = 0; var ds = d.AsSpan(); var ms = m.AsSpan(); var rs = r.AsSpan(); int dc = d.Channels, mc = m.Channels, rc = r.Channels;
            // Rows run bottom to top so that up on a wall is up in the photo.
            for (var v = 0; v < TexSize; v++) for (var u = 0; u < TexSize; u++) { var s = (TexSize - 1 - v) * TexSize + u; var o = (v * TexSize + u) * 4; byte R = ds[s * dc], G = ds[s * dc + Math.Min(1, dc - 1)], B = ds[s * dc + Math.Min(2, dc - 1)]; x[o] = R; x[o + 1] = G; x[o + 2] = B; x[o + 3] = rs[s * rc]; y[o] = ms[s * mc]; y[o + 1] = ms[s * mc + 1]; y[o + 2] = ms[s * mc + 2]; y[o + 3] = 255; cr += Math.Pow(R / 255.0, 2.2); cg += Math.Pow(G / 255.0, 2.2); cb += Math.Pow(B / 255.0, 2.2); }
            var q = TexSize * TexSize; _avg[i] = new((float)(cr / q), (float)(cg / q), (float)(cb / q), 1); a[i] = x; b[i] = y;
        });
        GlTexture Up(byte[][] l, uint f)
        {
            var t = GenTex(); BindTexture(GL_TEXTURE_2D_ARRAY, t.Id); TexImage3D(GL_TEXTURE_2D_ARRAY, 0, (int)f, TexSize, TexSize, n, 0, GL_RGBA, GL_UNSIGNED_BYTE, null); for (var i = 0; i < n; i++) fixed (byte* p = l[i]) TexSubImage3D(GL_TEXTURE_2D_ARRAY, 0, 0, 0, i, TexSize, TexSize, 1, GL_RGBA, GL_UNSIGNED_BYTE, p);
            GenerateMipmap(GL_TEXTURE_2D_ARRAY); TexI(GL_TEXTURE_MIN_FILTER, GL_LINEAR_MIPMAP_LINEAR, GL_TEXTURE_2D_ARRAY); TexI(GL_TEXTURE_MAG_FILTER, GL_LINEAR, GL_TEXTURE_2D_ARRAY); TexI(0x84FE, 8, GL_TEXTURE_2D_ARRAY); return t;
        }
        return (Up(a, GL_SRGB8_ALPHA8), Up(b, GL_RGBA8));
    }

    /// <summary>Two channels of soft, tiling noise that every shader leans on for dirt, clouds and smoke.</summary>
    static GlTexture Noise()
    {
        const int N = 512; var px = new byte[N * N * 4]; var g = new float[2][,]; var r = new Random(4); for (var k = 0; k < 2; k++) { g[k] = new float[256, 256]; for (var i = 0; i < 256; i++) for (var j = 0; j < 256; j++) g[k][i, j] = (float)r.NextDouble(); }
        Parallel.For(0, N, y =>
        {
            for (var x = 0; x < N; x++) for (var k = 0; k < 2; k++)
                {
                    float s = 0, a = .5f, t = 0; for (var o = 0; o < 6; o++) { var c = (k == 0 ? 6 : 12) << o; if (c > 256) break; float u = x / (float)N * c, v = y / (float)N * c; int i = (int)u, j = (int)v; float f = u - i, h = v - j; f = f * f * (3 - 2 * f); h = h * h * (3 - 2 * h); float G(int p, int q) => g[k][(p % c + o * 37) & 255, (q % c + o * 91) & 255]; s += a * float.Lerp(float.Lerp(G(i, j), G(i + 1, j), f), float.Lerp(G(i, j + 1), G(i + 1, j + 1), f), h); t += a; a *= .55f; }
                    px[(y * N + x) * 4 + k] = (byte)(Math.Clamp((s / t - .5f) * 1.5f + .5f, 0, 1) * 255);
                }
        });
        var tex = GenTex(); BindTexture(GL_TEXTURE_2D, tex.Id); fixed (byte* p = px) TexImage2D(GL_TEXTURE_2D, 0, (int)GL_RGBA8, N, N, 0, GL_RGBA, GL_UNSIGNED_BYTE, p); GenerateMipmap(GL_TEXTURE_2D); TexI(GL_TEXTURE_MIN_FILTER, GL_LINEAR_MIPMAP_LINEAR); TexI(GL_TEXTURE_MAG_FILTER, GL_LINEAR); return tex;
    }

    static void Attr(uint loc, int stride, int offset) { VertexAttribute(new GlAttribute(loc, 4, GL_FLOAT, GlScaling.Float, stride, offset)); EnableVertexAttribArray(loc); VertexAttribDivisor(loc, 1); }
    static GlProgram Program(string vs, string fs, string name)
    {
        try { using var v = CreateShader(GlShaderType.Vertex).SetSource(Encoding.UTF8.GetBytes(vs)).Compile(); using var f = CreateShader(GlShaderType.Fragment).SetSource(Encoding.UTF8.GetBytes(fs)).Compile(); return CreateProgram().Attach(v, f).Link(); }
        catch (Exception e) { throw new InvalidOperationException($"Shader {name}: {e.Message}", e); }
    }
    int Loc(GlProgram p, string name) { if (!_loc.TryGetValue((p.Id, name), out var l)) _loc[(p.Id, name)] = l = p.GetUniformLocation(Encoding.UTF8.GetBytes(name + "\0")); return l; }
    static GlTexture GenTex() { var t = new GlTexture[1]; GenTextures(t); return t[0]; }
    static void TexI(uint name, uint value, uint target = GL_TEXTURE_2D) => TexParameterInt(target, name, new int[] { (int)value });
    static GlTexture Tex(int w, int h, uint inner, uint format, uint filter) { var t = GenTex(); BindTexture(GL_TEXTURE_2D, t.Id); TexImage2D(GL_TEXTURE_2D, 0, (int)inner, w, h, 0, format, GL_FLOAT, null); TexI(GL_TEXTURE_MIN_FILTER, filter); TexI(GL_TEXTURE_MAG_FILTER, filter); TexI(GL_TEXTURE_WRAP_S, GL_CLAMP_TO_EDGE); TexI(GL_TEXTURE_WRAP_T, GL_CLAMP_TO_EDGE); return t; }
    static GlTexture TexMs(int w, int h, uint fmt) { var t = GenTex(); BindTexture(GL_TEXTURE_2D_MULTISAMPLE, t.Id); TexImage2DMultisample(GL_TEXTURE_2D_MULTISAMPLE, 4, fmt, w, h, true); return t; }
    static GlFramebuffer Fbo() { var f = new GlFramebuffer[1]; GenFramebuffers(f); BindFramebuffer(GL_FRAMEBUFFER, f[0]); return f[0]; }
    static void Attach(uint at, GlTexture t, uint target = GL_TEXTURE_2D) => FramebufferTexture2D(GL_FRAMEBUFFER, at, target, t.Id, 0);

    void Resize(int2 s)
    {
        if (s == _size) return; if (_size.X > 0) { DeleteTextures([_msColor, _msDepth, _hdr, _depth, _aoTex, .. _bloom]); DeleteFramebuffers([_msFbo, _hdrFbo, _partFbo, _aoFbo, .. _bloomFbo]); }
        _size = s; _msColor = TexMs(s.X, s.Y, GL_RGBA16F); _msDepth = TexMs(s.X, s.Y, GL_DEPTH_COMPONENT32F); _msFbo = Fbo(); Attach(GL_COLOR_ATTACHMENT0, _msColor, GL_TEXTURE_2D_MULTISAMPLE); Attach(GL_DEPTH_ATTACHMENT, _msDepth, GL_TEXTURE_2D_MULTISAMPLE);
        _hdr = Tex(s.X, s.Y, GL_RGBA16F, GL_RGBA, GL_LINEAR); _depth = Tex(s.X, s.Y, GL_DEPTH_COMPONENT32F, GL_DEPTH_COMPONENT, GL_NEAREST); _hdrFbo = Fbo(); Attach(GL_COLOR_ATTACHMENT0, _hdr); Attach(GL_DEPTH_ATTACHMENT, _depth); _partFbo = Fbo(); Attach(GL_COLOR_ATTACHMENT0, _hdr); _aoTex = Tex(s.X, s.Y, GL_R8, GL_RED, GL_LINEAR); _aoFbo = Fbo(); Attach(GL_COLOR_ATTACHMENT0, _aoTex);
        for (var i = 0; i < BloomLevels; i++) { _bloom[i] = Tex(Math.Max(1, s.X >> (i + 1)), Math.Max(1, s.Y >> (i + 1)), GL_RGBA16F, GL_RGBA, GL_LINEAR); _bloomFbo[i] = Fbo(); Attach(GL_COLOR_ATTACHMENT0, _bloom[i]); }
        Check("resize");
    }

    static void Bind(uint unit, GlTexture t, uint target = GL_TEXTURE_2D) { ActiveTexture(GL_TEXTURE0 + unit); BindTexture(target, t.Id); ActiveTexture(GL_TEXTURE0); }
    void Full() { _empty.Bind(); OpenGl.Draw(GlTopology.Triangles, 3, 1, 0, 0); }
    static void Fill<T>(GlBuffer b, GlBindTarget t, ReadOnlySpan<T> d) where T : unmanaged { b.Bind(t); BufferData(t, d, GlBufferUsage.StreamDraw); }

    void Common(GlProgram p, in Camera c, float alpha, float time, int lights)
    {
        p.Use(); p.Uniform(Loc(p, "uVP"), c.View * c.Proj); p.Uniform(Loc(p, "uEye"), c.Eye); p.Uniform(Loc(p, "uRight"), c.Right); p.Uniform(Loc(p, "uUp"), c.Up); p.Uniform(Loc(p, "uFwd"), c.Fwd); p.Uniform(Loc(p, "uAlpha"), alpha); p.Uniform(Loc(p, "uTime"), time); p.Uniform(Loc(p, "uLn"), lights); p.Uniform(Loc(p, "uShTexel"), _texel);
        for (var i = 0; i < 3; i++) p.Uniform(Loc(p, $"uSh[{i}]"), _sh[i]);
    }

    /// <summary>Geometry changes since the last picture: new shards, dents, and gaps where something is gone.</summary>
    public void Apply(List<MeshEdit> edits) { foreach (var e in edits) fixed (Vtx* p = e.Data) NamedBufferSubData(_verts, (nint)(e.Start * 20L), e.Data.Length * 20, p); }

    public void Draw(int2 size, in Camera cam, Frame f, bool fresh, float alpha, float time, float dim, float slow, List<int> order)
    {
        Resize(size); Mark("before"); Fill<PosePair>(_bodies, GlBindTarget.ShaderStorageBuffer, f.Poses.AsSpan(0, f.Slots)); if (fresh) { Fill<PieceGpu>(_pieces, GlBindTarget.ShaderStorageBuffer, f.Pieces.AsSpan(0, Math.Max(1, f.PieceTop))); Fill<ChipGpu>(_chips, GlBindTarget.ArrayBuffer, f.Chips.AsSpan(0, f.ChipN)); }
        Fill<LightGpu>(_lights, GlBindTarget.UniformBuffer, f.Lights); BindBufferBase(GL_SHADER_STORAGE_BUFFER, 0, _bodies); BindBufferBase(GL_SHADER_STORAGE_BUFFER, 1, _pieces); BindBufferBase(GL_UNIFORM_BUFFER, 4, _lights);
        for (var i = 0; i < 3; i++)
        {
            var r = Reach[i]; var t = 2 * r / ShadowSize; _texel = i == 0 ? new(t, 0, 0) : i == 1 ? new(_texel.X, t, 0) : new(_texel.X, _texel.Y, t); var mid = cam.Eye + new float3(cam.Fwd.X, 0, cam.Fwd.Z) * (r * .62f); mid.Y = 0; if (i == 2) mid = new(0, 0, 0);
            // Snap to whole texels so shadow edges do not crawl as the camera moves.
            var x = float3.Normalize(float3.Cross(float3.UnitY, Sun)); var y = float3.Cross(Sun, x); mid = x * (MathF.Floor(float3.Dot(mid, x) / t) * t) + y * (MathF.Floor(float3.Dot(mid, y) / t) * t) + Sun * float3.Dot(mid, Sun); _sh[i] = float4x4.CreateLookAt(mid + Sun * 160, mid, float3.UnitY) * float4x4.CreateOrthographic(2 * r, 2 * r, 10, 320);
        }
        Mark("upload"); Enable(GlCapability.DepthTest); Disable(GlCapability.Blend); Disable(GlCapability.CullFace); Disable(GlCapability.ScissorTest); DepthMask(true); Bind(3, _noise); Common(_meshSh, cam, alpha, time, 0); _meshVao.Bind(); Viewport(0, 0, ShadowSize, ShadowSize);
        for (var i = 0; i < 3; i++) { BindFramebuffer(GL_FRAMEBUFFER, _shFbo[i]); Clear(GlClearBit.Depth); _meshSh.Uniform(Loc(_meshSh, "uLight"), _sh[i]); OpenGl.Draw(GlTopology.Triangles, f.VertTop, 1, 0, 0); }
        Mark("shadow"); BindFramebuffer(GL_FRAMEBUFFER, _msFbo); Viewport(0, 0, size.X, size.Y); Clear(GlClearBit.Depth); Disable(GlCapability.DepthTest); Common(_sky, cam, alpha, time, 0); _sky.Uniform(Loc(_sky, "uAspect"), size.X / (float)size.Y); _sky.Uniform(Loc(_sky, "uTan"), MathF.Tan(cam.Fov / 2)); Full(); Enable(GlCapability.DepthTest);
        Bind(0, _shTex, GL_TEXTURE_2D_ARRAY); Bind(1, _alb, GL_TEXTURE_2D_ARRAY); Bind(2, _nrm, GL_TEXTURE_2D_ARRAY); Common(_mesh, cam, alpha, time, f.LightN); _mesh.Uniform(Loc(_mesh, "uGlass"), 0f); for (var i = 0; i < 16; i++) _mesh.Uniform(Loc(_mesh, $"uAvg[{i}]"), _avg[i]); _meshVao.Bind(); OpenGl.Draw(GlTopology.Triangles, f.VertTop, 1, 0, 0);
        if (f.ChipN > 0) { Common(_chip, cam, alpha, time, f.LightN); _chipVao.Bind(); OpenGl.Draw(GlTopology.Triangles, 24, f.ChipN, 0, 0); }
        Common(_ground, cam, alpha, time, f.LightN); for (var i = 0; i < 48; i++) _ground.Uniform(Loc(_ground, $"uScorch[{i}]"), f.Scorch[i]); _empty.Bind(); OpenGl.Draw(GlTopology.TriangleStrip, 4, 1, 0, 0);
        Enable(GlCapability.Blend); BlendFunc(GL_ONE, GL_ONE_MINUS_SRC_ALPHA); DepthMask(false); _mesh.Use(); _mesh.Uniform(Loc(_mesh, "uGlass"), 1f); _meshVao.Bind(); OpenGl.Draw(GlTopology.Triangles, f.VertTop, 1, 0, 0); DepthMask(true); Disable(GlCapability.Blend);
        Mark("scene"); BindFramebuffer(GL_READ_FRAMEBUFFER, _msFbo); BindFramebuffer(GL_DRAW_FRAMEBUFFER, _hdrFbo); BlitFramebuffer(0, 0, size.X, size.Y, 0, 0, size.X, size.Y, GL_COLOR_BUFFER_BIT | GL_DEPTH_BUFFER_BIT, GL_NEAREST); Disable(GlCapability.DepthTest);
        BindFramebuffer(GL_FRAMEBUFFER, _aoFbo); _ao.Use(); Bind(0, _depth); var k = .5f / MathF.Tan(cam.Fov / 2); _ao.Uniform(Loc(_ao, "uNF"), new float2(Camera.Near, Camera.Far)); _ao.Uniform(Loc(_ao, "uScale"), new float2(k * size.Y / size.X, k)); Full();
        BindFramebuffer(GL_FRAMEBUFFER, _partFbo); Enable(GlCapability.Blend); BlendFunc(GL_DST_COLOR, GL_ZERO); _aoMul.Use(); Bind(0, _aoTex); Full(); Mark("ao");
        if (f.PartN > 0)
        {
            // Smoke has to be painted from far to near.
            var n = f.PartN; if (_key.Length < n) { _key = new float[Fx.MaxParts]; _ix = new int[Fx.MaxParts]; _sorted = new PartGpu[Fx.MaxParts]; } for (var i = 0; i < n; i++) { _key[i] = -float3.Dot(f.Parts[i].P - cam.Eye, cam.Fwd); _ix[i] = i; } Array.Sort(_key, _ix, 0, n); for (var i = 0; i < n; i++) _sorted[i] = f.Parts[_ix[i]];
            Fill<PartGpu>(_parts, GlBindTarget.ArrayBuffer, _sorted.AsSpan(0, n)); BlendFunc(GL_ONE, GL_ONE_MINUS_SRC_ALPHA); Common(_part, cam, alpha, time, f.LightN); _part.Uniform(Loc(_part, "uNF"), new float2(Camera.Near, Camera.Far)); _part.Uniform(Loc(_part, "uDtA"), (1 - alpha) * World.Dt); Bind(0, _shTex, GL_TEXTURE_2D_ARRAY); Bind(1, _depth); _partVao.Bind(); OpenGl.Draw(GlTopology.TriangleStrip, 4, n, 0, 0);
        }
        Mark("particles"); Disable(GlCapability.Blend); _down.Use(); for (var i = 0; i < BloomLevels; i++) { BindFramebuffer(GL_FRAMEBUFFER, _bloomFbo[i]); Viewport(0, 0, Math.Max(1, size.X >> (i + 1)), Math.Max(1, size.Y >> (i + 1))); Bind(0, i == 0 ? _hdr : _bloom[i - 1]); _down.Uniform(Loc(_down, "uFirst"), i == 0 ? 1f : 0f); Full(); }
        _up.Use(); Enable(GlCapability.Blend); BlendFunc(GL_ONE, GL_ONE); for (var i = BloomLevels - 1; i > 0; i--) { BindFramebuffer(GL_FRAMEBUFFER, _bloomFbo[i - 1]); Viewport(0, 0, Math.Max(1, size.X >> i), Math.Max(1, size.Y >> i)); Bind(0, _bloom[i]); Full(); } Disable(GlCapability.Blend);
        BindFramebuffer(GL_FRAMEBUFFER, default); Viewport(0, 0, size.X, size.Y); _final.Use(); Bind(0, _hdr); Bind(2, _bloom[0]); _final.Uniform(Loc(_final, "uDim"), dim); _final.Uniform(Loc(_final, "uSlow"), slow); _final.Uniform(Loc(_final, "uTime"), time % 10); Full(); Mark("post"); new GlVertexArray(0).Bind();
    }
    float[] _key = []; int[] _ix = []; PartGpu[] _sorted = [];

    /// <summary>The BRUTAL logo, which its licence asks games to show before play.</summary>
    public void Logo(int2 size, float fade, float widthFraction, float centerY)
    {
        BindFramebuffer(GL_FRAMEBUFFER, default); Viewport(0, 0, size.X, size.Y); Disable(GlCapability.DepthTest); Enable(GlCapability.Blend); BlendFunc(GL_SRC_ALPHA, GL_ONE_MINUS_SRC_ALPHA); var w = widthFraction * 2; var h = w * size.X / size.Y / _logoAspect;
        _image.Use(); Bind(0, _logo); _image.Uniform(Loc(_image, "uRect"), new float4(-w / 2, centerY - h / 2, w, h)); _image.Uniform(Loc(_image, "uFade"), fade); _empty.Bind(); OpenGl.Draw(GlTopology.TriangleStrip, 4, 1, 0, 0); Disable(GlCapability.Blend); new GlVertexArray(0).Bind();
    }
    public void Black(int2 size) { BindFramebuffer(GL_FRAMEBUFFER, default); Viewport(0, 0, size.X, size.Y); ClearColor(new float4(0, 0, 0, 1)); Clear(GlClearBit.Color | GlClearBit.Depth); }

    public static bool Profile; static readonly System.Diagnostics.Stopwatch Sw = new(); public static readonly Dictionary<string, double> Times = [];
    static void Mark(string n) { if (!Profile) return; Finish(); Times[n] = Times.GetValueOrDefault(n) + Sw.Elapsed.TotalMilliseconds; Sw.Restart(); }
    static int _said; public static void Check(string where) { var e = (uint)GetError(); if (e != 0 && _said++ < 10) Console.WriteLine($"OpenGL error 0x{e:X} at {where}"); }
    public static void SavePng(int2 size, string path)
    {
        var px = new byte[size.X * size.Y * 3]; var flip = new byte[px.Length]; var row = size.X * 3; PixelStorei(GL_PACK_ALIGNMENT, 1); fixed (byte* p = px) ReadPixels(0, 0, size.X, size.Y, GL_RGB, GL_UNSIGNED_BYTE, p); for (var y = 0; y < size.Y; y++) Array.Copy(px, y * row, flip, (size.Y - 1 - y) * row, row); Stb.WritePng(path, size.X, size.Y, 3, flip);
    }
}
