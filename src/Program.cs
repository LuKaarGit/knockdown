using System.Globalization;
using Brutal.Numerics;
using Knockdown;

CultureInfo.CurrentCulture = CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
string? S(string k) { var i = Array.IndexOf(args, k); return i < 0 ? null : args[i + 1]; }
float F(string k, float d) => S(k) is { } s ? float.Parse(s) : d;
float[] L(string s) => [.. s.Split(',').Select(float.Parse)];
if (args.Contains("--tests")) return Tests.Run(args);
if (args.Contains("--bench")) return Bench.Run(args.Contains("town"));
if (S("--job-test") is { } jt) return JobTest.Run(jt);
if (args.Contains("--shot"))
{
    App.SelfTest = false; App.Clean = args.Contains("--clean"); var c = L(S("--cam") ?? "0,2,20,-1.57,0"); var booms = new List<float[]>(); for (var i = 0; i < args.Length; i++) if (args[i] is "--boom" or "--hit") booms.Add(L(args[i + 1]));
    new App(true, new((int)F("--w", 1600), (int)F("--h", 900))).Shot(S("--shot")!, new(c[0], c[1], c[2]), c[3], c[4], booms, F("--pre", 0), F("--post", 0), (int)F("--tool", -1), args.Contains("--hud"), (int)F("--job", 0), args.Contains("--title")); return 0;
}
if (args.Contains("--selftest")) { App.SelfTest = true; App.SnapDir = S("--snaps"); new App(true, new(1920, 1080)).Run(); return 0; }
App.Peek = args.Contains("--peek");
foreach (var need in new[] { "vcruntime140_1.dll", "msvcp140.dll" })
    if (!System.Runtime.InteropServices.NativeLibrary.TryLoad(need, out _)) { MessageBoxW(0, "Knockdown needs the free Microsoft Visual C++ runtime (x64), and this PC does not have it yet.\n\nGet it from Microsoft, then start the game again:\nhttps://aka.ms/vs/17/release/vc_redist.x64.exe", "Knockdown", 0x40); return 1; }
try { new App(false, new(1600, 900)).Run(); return 0; }
catch (Exception e)
{
    var log = Path.Combine(AppContext.BaseDirectory, "crash.txt"); try { File.WriteAllText(log, e.ToString()); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
    Console.WriteLine(e); MessageBoxW(0, $"Knockdown had to stop.\n\n{e.Message}\n\nIt needs a graphics card with OpenGL 4.3 and up to date drivers. Details are in crash.txt next to the game.", "Knockdown", 0x10); return 1;
}

[System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern int MessageBoxW(nint window, string text, string title, uint kind);
