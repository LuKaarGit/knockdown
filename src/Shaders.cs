namespace Knockdown;

static class Shaders
{
    const string Head = """
        #version 430 core
        const vec3 SUN = normalize(vec3(-0.66, 0.50, 0.50));
        const vec3 SUNCOL = vec3(1.0, 0.80, 0.56) * 5.2;
        uniform mat4 uVP; uniform vec3 uEye; uniform vec3 uRight; uniform vec3 uUp; uniform vec3 uFwd; uniform float uAlpha; uniform float uTime;
        layout(binding = 3) uniform sampler2D uNoise;

        """;

    const string Sky = """
        vec3 skyBase(vec3 d) {
            float h = max(d.y, 0.0); vec3 c = mix(vec3(0.80, 0.70, 0.60), vec3(0.30, 0.47, 0.76), 1.0 - exp(-h * 5.0)); c = mix(c, vec3(0.13, 0.27, 0.58), smoothstep(0.25, 1.0, h));
            float s = max(dot(d, SUN), 0.0); c += vec3(1.0, 0.62, 0.30) * (pow(s, 6.0) * 0.28 + pow(s, 60.0) * 0.5);
            return d.y < 0.0 ? mix(c, vec3(0.26, 0.24, 0.20), smoothstep(0.0, -0.12, d.y)) : c;
        }
        vec3 fog(vec3 c, vec3 p) { vec3 v = p - uEye; float l = length(v); float f = 1.0 - exp(-l * 0.0034 * exp(-max(p.y, 0.0) * 0.012)); return mix(c, skyBase(normalize(vec3(v.x, max(v.y, 0.02 * l), v.z))), f * 0.85); }

        """;

    const string Shadow = """
        layout(binding = 0) uniform sampler2DArrayShadow uShadow; uniform mat4 uSh[3]; uniform vec3 uShTexel;
        float shadowAt(vec3 p, vec3 n) {
            for (int i = 0; i < 3; i++) {
                vec3 q = p + n * uShTexel[i] * 1.8; vec4 s = uSh[i] * vec4(q, 1); vec3 c = s.xyz * 0.5 + 0.5;
                if (any(lessThan(c.xy, vec2(0.01))) || any(greaterThan(c.xy, vec2(0.99))) || c.z > 1.0) continue;
                float px = 1.0 / 2048.0, t = 0.0, a = 6.2832 * fract(52.9829189 * fract(dot(gl_FragCoord.xy, vec2(0.06711056, 0.00583715)))); mat2 r = mat2(cos(a), sin(a), -sin(a), cos(a));
                const vec2 k[8] = vec2[8](vec2(-0.33, 0.10), vec2(0.42, 0.28), vec2(0.05, -0.55), vec2(-0.62, -0.45), vec2(-0.45, 0.72), vec2(0.78, -0.35), vec2(0.35, 0.85), vec2(-0.95, 0.12));
                for (int j = 0; j < 8; j++) t += texture(uShadow, vec4(c.xy + r * k[j] * px * (i == 0 ? 2.2 : 1.5), i, c.z - 0.0006));
                return t / 8.0;
            }
            return 1.0;
        }

        """;

    const string Lit = Sky + Shadow + """
        struct L { vec4 p; vec4 c; }; layout(std140, binding = 4) uniform Lights { L uL[12]; }; uniform int uLn;
        struct S { vec3 a; float r; float m; vec3 n; vec3 e; float coat; float thin; };
        float ggx(float nh, float r) { float a = r * r, d = nh * nh * (a * a - 1.0) + 1.0; return a * a / (3.14159 * d * d); }
        vec3 light(S s, vec3 p, vec3 gn) {
            vec3 v = normalize(uEye - p); vec3 n = s.n; float nv = max(dot(n, v), 0.03); vec3 f0 = mix(vec3(0.04), s.a, s.m), dif = s.a * (1.0 - s.m);
            float sh = shadowAt(p, gn), nl = dot(n, SUN); float w = s.thin > 0.0 ? clamp(nl * 0.6 + 0.4, 0.0, 1.0) : max(nl, 0.0) * smoothstep(-0.05, 0.1, dot(gn, SUN));
            vec3 h = normalize(v + SUN); float nh = max(dot(n, h), 0.0); vec3 F = f0 + (1.0 - f0) * pow(1.0 - max(dot(h, v), 0.0), 5.0);
            vec3 c = SUNCOL * sh * w * (dif * 0.55 + F * ggx(nh, max(s.r, 0.12)) * 0.25 / max(nv + 0.3, 0.3));
            vec3 up = vec3(0.42, 0.56, 0.84) * 1.05, dn = vec3(0.42, 0.34, 0.25) * 0.62; c += dif * mix(dn, up, n.y * 0.5 + 0.5) + dif * vec3(0.10, 0.075, 0.05) * max(dot(n, vec3(0.66, 0.0, -0.5)), 0.0);
            vec3 rd = reflect(-v, n); vec3 env = skyBase(rd); float occ = smoothstep(-0.35, 0.25, rd.y); vec3 fr = f0 + (max(vec3(1.0 - s.r), f0) - f0) * pow(1.0 - nv, 5.0);
            c += env * fr * occ * mix(1.0, 0.35, s.r); if (s.coat > 0.0) { float cf = 0.04 + 0.96 * pow(1.0 - nv, 5.0); c = c * (1.0 - cf * s.coat) + env * cf * s.coat * occ + SUNCOL * sh * s.coat * ggx(nh, 0.13) * cf * 0.25; }
            for (int i = 0; i < uLn; i++) { vec3 d = uL[i].p.xyz - p; float l2 = dot(d, d), l = sqrt(l2), at = clamp(1.0 - l / uL[i].p.w, 0.0, 1.0); c += dif * uL[i].c.rgb * at * at / (1.0 + l2 * 0.35) * (max(dot(n, d / l), 0.0) * 0.85 + 0.15); }
            return c + s.e;
        }

        """;

    const string Bodies = """
        struct Pose { vec4 p; vec4 q; vec4 pp; vec4 pq; }; layout(std430, binding = 0) readonly buffer B0 { Pose bodies[]; };
        struct Piece { uint body; uint color; float soot; float heat; }; layout(std430, binding = 1) readonly buffer B1 { Piece pieces[]; };
        layout(location = 0) in vec3 aP; layout(location = 1) in vec4 aN; layout(location = 2) in uint aId;
        vec3 rot(vec4 q, vec3 v) { return v + 2.0 * cross(q.xyz, cross(q.xyz, v) + q.w * v); }
        bool place(out vec3 p, out vec3 n, out Piece k) {
            uint id = aId & 0xFFFFFu; if (id == 0xFFFFFu) return false; k = pieces[id]; if (k.body == 0xFFFFFu) return false; Pose b = bodies[k.body];
            vec4 q = dot(b.q, b.pq) < 0.0 ? -b.pq : b.pq; q = normalize(mix(q, b.q, uAlpha)); vec3 o = mix(b.pp.xyz, b.p.xyz, uAlpha); if (o.y < -400.0) return false; p = rot(q, aP) + o; n = rot(q, normalize(aN.xyz)); return true;
        }

        """;

    public const string MeshVs = Head + Bodies + """
        out vec3 vP; out vec3 vN; out vec3 vR; out vec3 vRn; flat out uint vId; flat out uint vCol; flat out vec2 vSoot; out float vBurn;
        void main() {
            Piece k; vec3 p, n; if (!place(p, n, k)) { gl_Position = vec4(2, 2, 2, 1); return; }
            vP = p; vN = n; vR = aP; vRn = aN.xyz; vId = aId; vCol = k.color; vSoot = vec2(k.soot, k.heat); vBurn = max(aN.w, 0.0); gl_Position = uVP * vec4(p, 1); if (k.body < 8u) gl_Position.z = (gl_Position.z + gl_Position.w) * 0.02 - gl_Position.w;
        }
        """;
    public const string ShadowVs = Head + Bodies + "uniform mat4 uLight; out vec3 vR; flat out uint vId; void main() { Piece k; vec3 p, n; vR = aP; vId = aId; if (!place(p, n, k) || k.body < 8u || (aId >> 20 & 15u) == 5u) { gl_Position = vec4(2, 2, 2, 1); return; } gl_Position = uLight * vec4(p, 1); }";
    const string Leaf = "float leaf(vec3 r) { return texture(uNoise, r.xy * 0.55 + r.z * 0.31).r * 0.5 + texture(uNoise, r.zy * 0.9 + r.x * 0.23).g * 0.5; }\n";
    public const string ShadowFs = Head + Leaf + "in vec3 vR; flat in uint vId; void main() { }";

    public const string MeshFs = Head + Lit + Leaf + """
        in vec3 vP; in vec3 vN; in vec3 vR; in vec3 vRn; flat in uint vId; flat in uint vCol; flat in vec2 vSoot; in float vBurn; out vec4 o;
        layout(binding = 1) uniform sampler2DArray uAlb; layout(binding = 2) uniform sampler2DArray uNrm; uniform vec4 uAvg[16]; uniform float uGlass;
        void tex(float layer, float size, float turn, vec3 rn, vec3 tint, float bump, inout S s, float keep) {
            vec3 a = abs(rn); vec2 uv; vec3 T, B; if (a.y > a.x && a.y > a.z) { uv = vR.xz; T = vec3(1, 0, 0); B = vec3(0, 0, 1); } else if (a.x > a.z) { uv = vec2(vR.z, vR.y); T = vec3(0, 0, 1); B = vec3(0, 1, 0); } else { uv = vR.xy; T = vec3(1, 0, 0); B = vec3(0, 1, 0); }
            if (turn > 0.5) { uv = uv.yx; vec3 t = T; T = B; B = t; } uv /= size; vec4 c = texture(uAlb, vec3(uv, layer)); vec3 nm = texture(uNrm, vec3(uv, layer)).xyz * 2.0 - 1.0;
            vec3 av = uAvg[int(layer)].rgb; s.a = mix(c.rgb, c.rgb * tint / av, keep); s.r = clamp(c.a, 0.08, 1.0);
            // The tangent frame lives in the body's own space; rotate the bump by comparing with the turned normal.
            vec3 dp1 = dFdx(vP), dp2 = dFdy(vP); vec2 d1 = dFdx(uv), d2 = dFdy(uv); vec3 p2 = cross(dp2, vN), p1 = cross(vN, dp1); vec3 tt = p2 * d1.x + p1 * d2.x, bb = p2 * d1.y + p1 * d2.y; float im = inversesqrt(max(max(dot(tt, tt), dot(bb, bb)), 1e-12));
            s.n = normalize(tt * im * nm.x * bump + bb * im * nm.y * bump + normalize(vN) * max(nm.z, 0.3));
        }
        void main() {
            uint m = vId >> 20 & 15u; bool inner = (vId >> 24 & 1u) == 1u, plain = (vId >> 25 & 1u) == 1u, pit = (vId >> 26 & 1u) == 1u, bare = (vId >> 27 & 1u) == 1u; vec3 tint = pow(vec3(vCol & 255u, vCol >> 8 & 255u, vCol >> 16 & 255u) / 255.0, vec3(2.2)); float axis = float(vCol >> 24 & 3u); if (plain) tint = vec3(0.56, 0.57, 0.58);
            vec3 gn = normalize(vN), rn = normalize(vRn); S s; s.a = tint; s.r = 0.7; s.m = 0.0; s.n = gn; s.e = vec3(0); s.coat = 0.0; s.thin = 0.0; vec3 an = abs(rn);
            float nz = texture(uNoise, vR.xy * 0.13 + vR.z * 0.17).r, n2 = texture(uNoise, vR.zy * 0.9 + vR.x * 0.7).g; float vary = 0.90 + 0.2 * fract(float(vId & 0xFFFFFu) * 0.618);
            if (m == 5u && inner && uGlass > 0.5) { o = vec4(fog(skyBase(vec3(0.3, 0.6, 0.2)) * vec3(0.70, 0.85, 0.82), vP), 0.42); return; }
            if (m == 5u) { if (uGlass < 0.5) discard; vec3 v = normalize(uEye - vP); if (dot(gn, v) < 0.0) gn = -gn; float f = 0.05 + 0.95 * pow(1.0 - max(dot(gn, v), 0.0), 4.0); vec3 r = reflect(-v, gn); vec3 c = skyBase(r) * (f * 0.9 + 0.10); float sp = pow(max(dot(r, SUN), 0.0), 700.0); c += SUNCOL * sp * 5.0 * shadowAt(vP, gn); c = fog(c + vec3(0.05, 0.075, 0.075) * 0.45, vP); o = vec4(c, clamp(f + 0.30, 0.0, 1.0)); return; }
            if (uGlass > 0.5) discard;
            if (m == 0u) { if (inner) tex(11.0, 1.4, 0.0, rn, vec3(0.42, 0.40, 0.37), 1.0, s, 0.7); else tex(0.0, 2.7, 0.0, rn, tint * (0.8 + 0.35 * nz), 0.8, s, 1.0); }
            else if (m == 1u) { if (inner) { tex(12.0, 1.1, 0.0, rn, tint * vec3(1.05, 0.9, 0.85), 1.0, s, 0.9); } else tex(1.0, 1.4, 0.0, rn, tint * (0.78 + 0.45 * nz), 1.0, s, 0.55); }
            else if (m == 2u) { if (inner) tex(11.0, 1.0, 0.0, rn, vec3(0.70, 0.67, 0.61), 0.8, s, 1.0); else tex(2.0, 3.0, 0.0, rn, tint, 0.7, s, 1.0); }
            else if (m == 3u) { bool horiz = an.y > an.x && an.y > an.z; float turn = horiz ? (axis == 2.0 ? 0.0 : 1.0) : (axis == 1.0 ? 0.0 : 1.0); if (inner) { tex(13.0, 0.5, turn, rn, vec3(0.60, 0.40, 0.21), 1.0, s, 1.0); s.a *= 0.8 + n2 * 0.5; } else { tex(13.0, 0.9, turn, rn, tint * vary, 0.55, s, 1.0); s.r = min(s.r, 0.75); } }
            else if (m == 4u) { tex(14.0, 2.5, 0.0, rn, tint, 0.4, s, 1.0); s.a = tint * mix(1.0, clamp(dot(s.a, vec3(0.333)) / max(dot(tint, vec3(0.333)), 0.01), 0.5, 1.5), 0.3); s.m = 0.55; s.r = 0.42 + 0.2 * n2; if (plain) { s.a = tint; s.m = 0.5; s.r = 0.3; } }
            else if (m == 6u || m == 15u) { s.a = tint * (0.94 + 0.12 * nz); s.r = 0.42; s.coat = 1.0; if (inner) { s.a = vec3(0.35); s.m = 0.8; s.coat = 0.0; } float dirt = smoothstep(0.40, 0.75, n2 * 0.6 + nz * 0.4) * (0.05 + 0.20 * smoothstep(0.75, 0.25, vR.y)) * step(vR.y, 2.2); s.a = mix(s.a, vec3(0.20, 0.17, 0.13), dirt); s.coat *= 1.0 - dirt * 2.0; if (m == 15u) { s.coat *= 0.55; float ch = smoothstep(0.66, 0.72, n2); s.a = mix(s.a, vec3(0.16, 0.08, 0.05), ch); } }
            else if (m == 7u) { s.a = tint * (0.9 + 0.2 * n2); s.r = 0.85; }
            else if (m == 8u) { if (inner) tex(11.0, 0.8, 0.0, rn, vec3(0.42, 0.22, 0.15), 1.0, s, 1.0); else tex(5.0, 2.5, 0.0, rn, tint, 1.0, s, 0.45); }
            else if (m == 9u) { float lf = texture(uNoise, vR.xz * 1.7 + vR.y * 1.3).g; s.a = tint * (inner ? 0.35 : mix(0.75, 1.6, lf)); s.r = 0.8; s.thin = 1.0; }
            else if (m == 10u) { float turn = 0.0; tex(6.0, 1.5, turn, rn, tint, 1.0, s, 0.9); s.m = 0.35; s.r = 0.5; }
            else if (m == 11u) { s.a = tint * (0.85 + 0.3 * n2); s.r = 0.55; s.m = 0.25; }
            else if (m == 12u) { s.a = tint; s.e = tint * (tint.g + tint.b < 0.35 ? 0.3 : 0.7); s.r = 0.25; }
            else if (m == 13u) { tex(4.0, 1.0, 0.0, rn, tint, 0.6, s, 0.75); s.m = 0.3; s.r = 0.62; }
            else if (m == 14u) { tex(14.0, 1.2, 0.0, rn, tint, 0.8, s, 0.8); s.m = 0.9; s.r = 0.34 + 0.25 * n2; }
            if (inner && m != 3u) s.a *= 0.85 + 0.3 * n2;
            // Rain streaks and splash dirt near the ground keep big walls from looking new.
            if (!inner && m <= 2u) { float st = texture(uNoise, vec2((vR.x + vR.z) * 0.35, vR.y * 0.02)).r; s.a *= 1.0 - 0.30 * smoothstep(0.55, 0.85, st) * (1.0 - an.y); s.a *= mix(0.72, 1.0, smoothstep(0.0, 1.1, vR.y + nz * 0.5)); }
            float ck = float(vCol >> 26 & 63u) / 63.0; if (ck > 0.02 && !inner && m != 9u) { vec3 q = vR * (m == 3u ? (axis == 0.0 ? vec3(0.5, 6.0, 6.0) : axis == 1.0 ? vec3(6.0, 0.5, 6.0) : vec3(6.0, 6.0, 0.5)) : vec3(2.3)) + (vec3(n2, nz, n2) - 0.5) * 0.7; vec3 ip = floor(q), fp = fract(q); float d1 = 9.0, d2 = 9.0; for (int i = 0; i < 27; i++) { vec3 g = vec3(i % 3, i / 3 % 3, i / 9) - 1.0; vec3 h = fract(sin(vec3(dot(ip + g, vec3(127.1, 311.7, 74.7)), dot(ip + g, vec3(269.5, 183.3, 246.1)), dot(ip + g, vec3(113.5, 271.9, 124.6)))) * 43758.5453); float l = length(g + h - fp); if (l < d1) { d2 = d1; d1 = l; } else if (l < d2) d2 = l; } float w = 0.012 + 0.045 * ck; float line = (1.0 - smoothstep(w * 0.35, w, d2 - d1)) * smoothstep(0.62 - ck * 0.45, 0.76 - ck * 0.45, nz * 0.6 + n2 * 0.4); s.a *= 1.0 - 0.72 * line; s.r = mix(s.r, 0.95, line); }
            if (bare) { s.a = vec3(0.60, 0.60, 0.58) * (0.7 + 0.5 * n2); s.m = 0.85; s.r = 0.38; s.coat = 0.0; } if (pit) { s.a = vec3(0.012, 0.011, 0.010); s.m = 0.0; s.r = 1.0; s.coat = 0.0; }
            float sn = texture(uNoise, (an.y > an.x && an.y > an.z ? vR.xz : an.x > an.z ? vR.zy : vR.xy) * 0.31).g; float so = clamp((vSoot.x + vBurn) * (0.45 + sn * 1.1), 0.0, 1.0); s.a = mix(s.a, vec3(0.018, 0.016, 0.015), so * 0.93); s.r = mix(s.r, 0.95, so); s.coat *= 1.0 - so; s.m *= 1.0 - so;
            float heat = vSoot.y * smoothstep(0.45, 0.85, n2 * 0.7 + nz * 0.45 + vSoot.y * 0.18 - 0.1); s.e += vec3(4.2, 0.95, 0.12) * heat * heat * 1.6;
            o = vec4(fog(light(s, vP, gn), vP), 1);
        }
        """;

    public const string GroundVs = Head + "out vec3 vP; void main() { vec2 q = vec2(gl_VertexID & 1, gl_VertexID >> 1) * 2.0 - 1.0; vP = vec3(q.x * 600.0, 0.0, q.y * 600.0); gl_Position = uVP * vec4(vP, 1); }";
    public const string GroundFs = Head + Lit + """
        in vec3 vP; out vec4 o; layout(binding = 1) uniform sampler2DArray uAlb; layout(binding = 2) uniform sampler2DArray uNrm; uniform vec4 uScorch[48];
        void lay(float layer, float size, vec3 mul, float w, inout S s, inout vec3 nn, float bump) { if (w <= 0.001) return; vec2 uv = vP.xz / size; vec4 c = texture(uAlb, vec3(uv, layer)); vec3 n = texture(uNrm, vec3(uv, layer)).xyz * 2.0 - 1.0; s.a = mix(s.a, c.rgb * mul, w); s.r = mix(s.r, c.a, w); nn = mix(nn, normalize(vec3(n.x * bump, n.z, n.y * bump)), w); }
        float box(vec2 p, vec2 a, vec2 b) { vec2 d = max(a - p, p - b); return max(d.x, d.y); }
        void main() {
            vec2 p = vP.xz; S s; s.a = vec3(0.1); s.r = 0.9; s.m = 0.0; s.e = vec3(0); s.coat = 0.0; s.thin = 0.0; vec3 nn = vec3(0, 1, 0); float n1 = texture(uNoise, p * 0.011).r, n2 = texture(uNoise, p * 0.07).g, n3 = texture(uNoise, p * 0.6).r; float aa = fwidth(p.x) + fwidth(p.y);
            lay(9.0, 2.0, mix(vec3(0.62, 0.72, 0.42), vec3(1.05, 1.0, 0.62), smoothstep(0.35, 0.7, n1)) * (0.75 + 0.5 * n2), 1.0, s, nn, 1.0); lay(9.0, 7.3, vec3(0.75, 0.85, 0.5), 0.35, s, nn, 0.6);
            float d = min(abs(p.y) - 4.5, abs(p.x) - 3.8); float walk = min(abs(p.y) - 7.0, abs(p.x) - 6.3);
            float lots = min(min(box(p, vec2(-24.5, 6.9), vec2(-6.2, 24.5)), box(p, vec2(25.4, -14.5), vec2(41, -6.9))), box(p, vec2(9.0, 6.9), vec2(37.0, 27.0)));
            float pad = min(box(p, vec2(6.2, -23.5), vec2(26.5, -6.9)), box(p, vec2(-27.5, -9.8), vec2(-6.2, -6.9))); float e = (n3 - 0.5) * 0.35;
            lay(10.0, 1.8, vec3(0.95), smoothstep(0.08, -0.02, min(walk, pad) + e * 0.3), s, nn, 1.0); lay(8.0, 3.0, vec3(0.92, 0.9, 0.88) * (0.75 + 0.4 * n2), smoothstep(0.06, -0.04, lots + e), s, nn, 0.8);
            float road = smoothstep(0.02 + aa * 0.5, -0.02, d); lay(8.0, 3.0, vec3(0.62, 0.62, 0.64) * (0.7 + 0.45 * n2), road, s, nn, 0.7);
            float curb = smoothstep(0.17, 0.13, abs(d - 0.12)); if (min(abs(p.x), abs(p.y)) > 3.0) s.a = mix(s.a, vec3(0.40, 0.38, 0.35), curb * 0.85);
            float wear = smoothstep(0.30, 0.55, n3 * 0.6 + n2 * 0.4); vec3 wp = vec3(0.62, 0.60, 0.54); float ln = 0.0;
            if (abs(p.x) > 6.5) ln = max(ln, smoothstep(0.08, 0.05, abs(p.y)) * step(fract(p.x / 4.0), 0.5)); if (abs(p.y) > 7.3) ln = max(ln, smoothstep(0.08, 0.05, abs(p.x)) * step(fract(p.y / 4.0), 0.5));
            if (abs(p.y) < 4.1 && abs(p.x) > 4.3 && abs(p.x) < 6.1) ln = max(ln, step(0.5, fract(p.y / 1.1))); if (abs(p.x) < 3.5 && abs(p.y) > 5.0 && abs(p.y) < 6.8) ln = max(ln, step(0.5, fract(p.x / 1.1)));
            if (p.x > 26.0 && p.x < 40.6 && p.y > -14.2 && p.y < -8.4) ln = max(ln, smoothstep(0.07, 0.04, abs(fract((p.x - 26.7) / 3.2 + 0.5) - 0.5) * 3.2));
            s.a = mix(s.a, wp, ln * wear * 0.85);
            float oil = smoothstep(0.60, 0.72, texture(uNoise, p * 0.045 + 0.3).r) * max(road, smoothstep(0.0, -0.3, lots)); s.a *= 1.0 - oil * 0.55; s.r = mix(s.r, 0.38, oil * 0.8);
            for (int i = 0; i < 48; i++) { float r = uScorch[i].z; if (r <= 0.0) continue; vec2 q = p - uScorch[i].xy; float l = length(q) / r, a = atan(q.y, q.x); float k = smoothstep(1.0, 0.15, l + (texture(uNoise, vec2(a * 0.7 + uScorch[i].w, l * 0.12)).r - 0.5) * 0.9); s.a = mix(s.a, vec3(0.022, 0.019, 0.017), k * 0.92); s.r = mix(s.r, 0.95, k); }
            s.n = normalize(nn); o = vec4(fog(light(s, vP, vec3(0, 1, 0)), vP), 1);
        }
        """;

    public const string ChipVs = Head + """
        layout(location = 0) in vec4 iP; layout(location = 1) in vec4 iQ; layout(location = 2) in vec4 iC; out vec3 vP; out vec3 vN; flat out vec3 vC;
        const vec3 c[6] = vec3[6](vec3(0, 1.1, 0), vec3(1, 0.1, 0), vec3(0, -0.1, 0.8), vec3(-0.9, 0, 0.1), vec3(0.1, 0.1, -1), vec3(0, -0.8, 0)); const int ix[24] = int[24](0,2,1, 0,3,2, 0,4,3, 0,1,4, 5,1,2, 5,2,3, 5,3,4, 5,4,1);
        void main() { int t = gl_VertexID / 3 * 3; vec3 a = c[ix[t]], b = c[ix[t + 1]], d = c[ix[t + 2]], v = c[ix[gl_VertexID]], n = normalize(cross(b - a, d - a)); v *= iP.w; vP = v + 2.0 * cross(iQ.xyz, cross(iQ.xyz, v) + iQ.w * v) + iP.xyz; vN = n + 2.0 * cross(iQ.xyz, cross(iQ.xyz, n) + iQ.w * n); vC = iC.rgb; gl_Position = uVP * vec4(vP, 1); }
        """;
    public const string ChipFs = Head + Lit + "in vec3 vP; in vec3 vN; flat in vec3 vC; out vec4 o; void main() { S s; s.a = vC; s.r = 0.8; s.m = 0.0; s.n = normalize(vN); s.e = vec3(0); s.coat = 0.0; s.thin = 0.0; o = vec4(fog(light(s, vP, s.n), vP), 1); }";

    public const string FullVs = "#version 430 core\nout vec2 uv; void main() { uv = vec2((gl_VertexID << 1) & 2, gl_VertexID & 2); gl_Position = vec4(uv * 2.0 - 1.0, 0, 1); }";

    public const string SkyFs = Head + Sky + """
        in vec2 uv; uniform float uAspect; uniform float uTan; out vec4 o;
        void main() {
            vec3 d = normalize(uFwd + ((uv.x * 2 - 1) * uAspect * uRight + (uv.y * 2 - 1) * uUp) * uTan); vec3 c = skyBase(d); float sd = max(dot(d, SUN), 0.0);
            if (d.y > 0.0) {
                vec2 q = d.xz / (d.y + 0.12) * 0.055 + uTime * 0.0006; float f = texture(uNoise, q).r * 0.55 + texture(uNoise, q * 2.7 + 0.3).r * 0.28 + texture(uNoise, q * 7.1).g * 0.17; float k = smoothstep(0.50, 0.72, f) * smoothstep(0.02, 0.22, d.y); float in2 = smoothstep(0.55, 0.85, f);
                c = mix(c, mix(vec3(1.35, 1.16, 0.98), vec3(0.62, 0.62, 0.70), in2) * (0.85 + 0.8 * pow(sd, 5.0)), k * 0.85);
            }
            c += SUNCOL * (smoothstep(0.99955, 0.9998, sd) * 6.0);
            float az = atan(d.z, d.x); for (int i = 0; i < 3; i++) { float fi = float(i); float h = (texture(uNoise, vec2(az * (0.10 + 0.07 * fi) + fi * 0.37, 0.5 + fi * 0.13)).r - 0.32) * (0.24 - 0.055 * fi); float hh = h + (i == 2 ? (texture(uNoise, vec2(az * 3.0, 0.2)).g - 0.5) * 0.012 : 0.0); float w = fwidth(d.y) * 1.5; c = mix(c, mix(skyBase(normalize(vec3(d.x, 0.03, d.z))), vec3(0.17, 0.20, 0.16), 0.22 + 0.22 * fi), smoothstep(w, -w, d.y - hh)); }
            o = vec4(c, 1);
        }
        """;

    public const string AoFs = """
        #version 430 core
        in vec2 uv; layout(binding = 0) uniform sampler2D uDepth; uniform vec2 uNF; uniform vec2 uScale; out float o;
        float lin(vec2 t) { float z = textureLod(uDepth, t, 0).r * 2.0 - 1.0; return 2.0 * uNF.x * uNF.y / (uNF.y + uNF.x - z * (uNF.y - uNF.x)); }
        vec3 pos(vec2 t) { float z = lin(t); return vec3((t * 2.0 - 1.0) * z * 0.5 / uScale, z); }
        void main() {
            vec3 p = pos(uv); if (p.z > 160.0) { o = 1.0; return; } vec2 px = 1.0 / vec2(textureSize(uDepth, 0));
            vec3 r = pos(uv + vec2(px.x, 0)) - p, l = p - pos(uv - vec2(px.x, 0)), u = pos(uv + vec2(0, px.y)) - p, d = p - pos(uv - vec2(0, px.y)); vec3 n = normalize(cross(abs(r.z) < abs(l.z) ? r : l, abs(u.z) < abs(d.z) ? u : d)); if (n.z > 0.0) n = -n;
            float a0 = 6.2832 * fract(52.9829189 * fract(dot(floor(gl_FragCoord.xy), vec2(0.06711056, 0.00583715)))), occ = 0.0; const int N = 18;
            for (int i = 0; i < N; i++) { float f = (float(i) + 0.5) / float(N), a = a0 + float(i) * 2.39996, R = f * f * 1.7 + 0.03; vec3 q = pos(uv + vec2(cos(a), sin(a)) * min(R * uScale / p.z, vec2(0.16))) - p; float l2 = dot(q, q); occ += max(dot(n, q) - 0.012 * p.z * 0.25 - 0.01, 0.0) / (l2 + 0.03) * sqrt(l2 + 0.001) * smoothstep(3.4, 0.6, l2); }
            o = clamp(1.0 - occ / float(N) * 1.75, 0.0, 1.0);
        }
        """;
    public const string AoMulFs = "#version 430 core\nin vec2 uv; layout(binding = 0) uniform sampler2D uAo; out vec4 o; void main() { vec2 p = 1.0 / vec2(textureSize(uAo, 0)); float a = 0.0; for (int y = -1; y < 3; y++) for (int x = -1; x < 3; x++) a += texture(uAo, uv + p * (vec2(x, y) - 0.5)).r; a /= 16.0; o = vec4(mix(vec3(a), vec3(1), 0.12) * mix(vec3(1.0, 0.97, 0.94), vec3(1), a), 1); }";

    public const string PartVs = Head + """
        layout(binding = 0) uniform sampler2DArrayShadow uShadow; uniform mat4 uSh[3];
        layout(location = 0) in vec4 iP; layout(location = 1) in vec4 iC; layout(location = 2) in vec4 iK; layout(location = 3) in vec4 iV; out vec2 vQ; out float vZ; flat out vec4 vC; flat out vec4 vK; flat out float vSh; flat out float vSz; out vec3 vP; uniform float uDtA;
                void main() {
            vQ = vec2(gl_VertexID & 1, gl_VertexID >> 1) * 2.0 - 1.0; vec3 c = iP.xyz - iV.xyz * uDtA; vC = iC; vK = iK; vSz = iP.w; vec3 x, y;
            if (iK.x > 1.5 && iK.x < 2.5) { vec3 d = iV.xyz; float l = length(d); d /= max(l, 0.001); y = d * (iP.w + l * 0.018); x = normalize(cross(d, uEye - c)) * iP.w * 0.6; } else { float s = sin(iK.y), k = cos(iK.y); x = (uRight * k + uUp * s) * iP.w; y = (uUp * k - uRight * s) * iP.w; }
            vP = c + x * vQ.x + y * vQ.y; gl_Position = uVP * vec4(vP, 1); vZ = gl_Position.w; vSh = iK.x < 0.5 ? 0.0 : 1.0; if (iK.x < 0.5) { for (int i = 0; i < 3; i++) { vec4 s = uSh[i] * vec4(c + SUN * iP.w * 0.6, 1); vec3 q = s.xyz * 0.5 + 0.5; if (all(greaterThan(q.xy, vec2(0.01))) && all(lessThan(q.xy, vec2(0.99)))) { vSh = textureGrad(uShadow, vec4(q.xy, i, q.z - 0.001), vec2(0), vec2(0)); break; } if (i == 2) vSh = 1.0; } }
        }
        """;
    public const string PartFs = Head + Sky + """
        in vec2 vQ; in float vZ; in vec3 vP; flat in vec4 vC; flat in vec4 vK; flat in float vSh; flat in float vSz; out vec4 o; layout(binding = 1) uniform sampler2D uDepth; uniform vec2 uNF;
        struct L { vec4 p; vec4 c; }; layout(std140, binding = 4) uniform Lights { L uL[12]; }; uniform int uLn;
        void main() {
            float z = texelFetch(uDepth, ivec2(gl_FragCoord.xy), 0).r * 2.0 - 1.0; z = 2.0 * uNF.x * uNF.y / (uNF.y + uNF.x - z * (uNF.y - uNF.x)); float soft = clamp((z - vZ) / clamp(vSz * 0.5, 0.02, 0.8), 0.0, 1.0) * clamp((vZ - 0.15) / clamp(vSz, 0.1, 1.2), 0.0, 1.0); if (soft <= 0.0) discard;
            float r = length(vQ); if (r > 1.0) discard; float kind = vK.x, age = vK.z, seed = vK.w; vec2 q = vQ * 0.22 + seed * vec2(7.3, 3.1);
            float n = texture(uNoise, q).r * 0.6 + texture(uNoise, q * 2.3 + 0.2 + age * 0.05).g * 0.4;
            if (kind < 0.5) {
                float a = smoothstep(1.0, 0.25, r + (0.5 - n) * 1.1) * smoothstep(0.0, 0.06, age) * pow(1.0 - age, 1.3) * smoothstep(0.15 + age * 0.25, 0.7 + age * 0.1, n + 0.25); a *= vC.a * soft; if (a < 0.003) discard;
                vec3 nn = normalize(uRight * vQ.x + uUp * vQ.y - uFwd * sqrt(max(1.0 - r * r, 0.0)) + (n - 0.5) * 1.2); vec3 al = pow(vC.rgb, vec3(1.7)); vec3 c = al * (SUNCOL * vSh * (0.20 + 0.32 * max(dot(nn, SUN), 0.0) + 0.25 * pow(max(dot(uFwd, SUN), 0.0), 4.0)) + mix(vec3(0.34, 0.28, 0.22), vec3(0.44, 0.56, 0.80), nn.y * 0.5 + 0.5));
                for (int i = 0; i < uLn; i++) { vec3 d = uL[i].p.xyz - vP; float l2 = dot(d, d); float at = clamp(1.0 - sqrt(l2) / uL[i].p.w, 0.0, 1.0); c += (al + 0.03) * uL[i].c.rgb * at * at / (1.0 + l2 * 0.35) * 0.6; }
                o = vec4(fog(c, vP) * a, a);
            } else if (kind < 1.5) {
                float f = smoothstep(1.0, 0.1, r + (0.5 - n) * 1.3); float t = f * (1.0 - age * 0.95); float a = smoothstep(0.08, 0.35, t) * soft; vec3 c = mix(vec3(0.35, 0.035, 0.004), vec3(3.4, 0.85, 0.12), smoothstep(0.1, 0.45, t)); c = mix(c, vec3(8.0, 4.6, 1.7), smoothstep(0.45, 0.95, t)); o = vec4(c * a, a * 0.75);
            } else if (kind < 2.5) { float a = (1.0 - vQ.x * vQ.x) * (1.0 - vQ.y * vQ.y) * (1.0 - age); o = vec4(vC.rgb * a * soft, 0); }
            else if (kind < 4.5) { float a = pow(1.0 - r, 2.0) * (1.0 - age); o = vec4(vC.rgb * a, 0); }
            else { float a = smoothstep(0.72, 0.9, r) * smoothstep(1.0, 0.92, r) * (1.0 - age) * vC.a; o = vec4(vec3(1.1, 1.0, 0.9) * a * 0.35 * soft, a * 0.06); }
        }
        """;

    public const string DownFs = """
        #version 430 core
        in vec2 uv; layout(binding = 0) uniform sampler2D uTex; uniform float uFirst; out vec4 o;
        void main() { vec2 p = 1.0 / vec2(textureSize(uTex, 0)); vec3 c = vec3(0); for (int i = 0; i < 4; i++) c += texture(uTex, uv + p * (vec2(i & 1, i >> 1) * 2.0 - 1.0)).rgb * 0.25; if (uFirst > 0.5) { c = max(c, vec3(0)); float l = max(c.r, max(c.g, c.b)); c *= smoothstep(1.2, 3.2, l); c = min(c, vec3(9)); } o = vec4(c, 1); }
        """;
    public const string UpFs = "#version 430 core\nin vec2 uv; layout(binding = 0) uniform sampler2D uTex; out vec4 o; void main() { vec2 p = 1.0 / vec2(textureSize(uTex, 0)); vec3 c = texture(uTex, uv).rgb * 0.2; for (int i = 0; i < 8; i++) { float a = 0.7854 * float(i); c += texture(uTex, uv + vec2(cos(a), sin(a)) * p * 1.5).rgb * 0.1; } o = vec4(c, 1); }";
    public const string FinalFs = """
        #version 430 core
        in vec2 uv; layout(binding = 0) uniform sampler2D uHdr; layout(binding = 2) uniform sampler2D uBloom; uniform float uDim; uniform float uSlow; uniform float uTime; out vec4 o;
        void main() {
            vec2 q = uv - 0.5; float ca = dot(q, q) * (0.0016 + uSlow * 0.006); vec3 c = vec3(texture(uHdr, uv + q * ca).r, texture(uHdr, uv).g, texture(uHdr, uv - q * ca).b); c = c * 0.86 + texture(uBloom, uv).rgb * 0.085;
            c *= 1.0 - dot(q, q) * (0.55 + uSlow * 0.5); c *= uDim * 0.80; c = (c * (2.51 * c + 0.03)) / (c * (2.43 * c + 0.59) + 0.14); c = clamp(c, 0.0, 1.0); float l = dot(c, vec3(0.3, 0.59, 0.11)); c = mix(vec3(l), c, 1.10 - uSlow * 0.25); c = mix(c * vec3(0.95, 1.0, 1.06), c * vec3(1.03, 1.0, 0.95), smoothstep(0.1, 0.7, l));
            c = pow(max(c, 0.0), vec3(1.0 / 2.2)); c += (fract(sin(dot(gl_FragCoord.xy + uTime, vec2(12.9898, 78.233))) * 43758.5453) - 0.5) * 0.016; o = vec4(c, 1);
        }
        """;
    public const string ImageVs = "#version 430 core\nuniform vec4 uRect; out vec2 uv; void main() { uv = vec2(gl_VertexID & 1, gl_VertexID >> 1); gl_Position = vec4(uRect.xy + uv * uRect.zw, 0, 1); uv.y = 1.0 - uv.y; }";
    public const string ImageFs = "#version 430 core\nin vec2 uv; layout(binding = 0) uniform sampler2D uTex; uniform float uFade; out vec4 o; void main() { o = texture(uTex, uv); o.a *= uFade; }";
}
