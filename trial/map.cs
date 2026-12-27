#:property PublishAot=false
#:property AllowUnsafeBlocks=true
// map.cs EXE TAG [scenario] [args]: starts it, and says what its private working set is made of.
using System.Diagnostics; using System.Runtime.InteropServices; using System.Text.Json.Nodes; using System.Globalization;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
string exe = Path.GetFullPath(args[0]), tag = args[1]; bool play = args.Contains("play");
var rest = args.Skip(2).Where(a => a != "play").ToArray();
var v = Process.Start(new ProcessStartInfo(exe, rest) { UseShellExecute = false })!;
Process? m = null;
try
{
    Thread.Sleep(12000); v.Refresh();
    if (v.MainWindowHandle != 0) { W.MoveWindow(v.MainWindowHandle, 0, 0, 1500, 900, true); }
    Thread.Sleep(15000); Map.Say(v, tag + " start");
    if (play)
    {
        m = Process.Start(new ProcessStartInfo(exe, "--mcp") { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true })!;
        int n = 0;
        JsonNode Ask(string method, JsonNode p)
        {
            int id = ++n;
            m.StandardInput.WriteLine(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = p }.ToJsonString()); m.StandardInput.Flush();
            while (true) { var a = JsonNode.Parse(m.StandardOutput.ReadLine()!)!; if ((int?)a["id"] == id) return a; }
        }
        string Call(string name, JsonObject a) { var r = Ask("tools/call", new JsonObject { ["name"] = name, ["arguments"] = a }).ToJsonString(); if (r.Contains("\"isError\":true")) Console.WriteLine("! " + r[..Math.Min(300, r.Length)]); return r; }
        Ask("initialize", JsonNode.Parse("""{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"t","version":"1"}}""")!);
        m.StandardInput.WriteLine("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        string[] names = ["mill-5axis-head-heidenhain", "mill-5axis-table-fanuc", "mill-t-slot-dovetail"];
        foreach (string f in names)
        {
            string to = Path.GetFullPath($"samples/{f}.nc");
            var opened = Call("open_program", new JsonObject { ["path"] = to }); Console.WriteLine($"opened {f}: {opened[..Math.Min(1500, opened.Length)]}"); Thread.Sleep(6000);
            if (opened.Contains("\"isError\":true"))
            {
                Console.WriteLine("STACKS"); var st0 = Process.Start(new ProcessStartInfo("dotnet-stack", $"report -p {v.Id}") { UseShellExecute = false }); st0!.WaitForExit(60000); return;
            }
            foreach (int s in new[] { 20, 60, 120, 240 }) { Call("simulate", new JsonObject { ["seconds"] = s }); Thread.Sleep(300); }
            Call("simulate", new JsonObject { ["to"] = "end" }); Thread.Sleep(500);
            if (f == names[0]) { Thread.Sleep(14000); Map.Say(v, tag + " one program at rest"); }
        }
        Thread.Sleep(14000); Map.Say(v, tag + " three programs at rest");
        v.Refresh(); W.SetForegroundWindow(v.MainWindowHandle); Thread.Sleep(500);
        for (int i = 0; i < 5; i++) { W.keybd_event(0x11, 0, 0, 0); W.keybd_event(0x57, 0, 0, 0); W.keybd_event(0x57, 0, 2, 0); W.keybd_event(0x11, 0, 2, 0); Thread.Sleep(1500); }
        v.Refresh(); Console.WriteLine($"title: {v.MainWindowTitle}"); Console.WriteLine(Call("status", []) is var st ? st[..Math.Min(500, st.Length)] : "");
        Thread.Sleep(20000); Map.Say(v, tag + " all closed");
        string log = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CutSight", "log", "cutsight.log");
        if (File.Exists(log)) foreach (string l in File.ReadLines(log).TakeLast(12)) Console.WriteLine("   log " + l);
    }
}
finally { try { m?.Kill(); } catch { } try { v.Kill(); } catch { } }

static class W
{
    [DllImport("user32.dll")] public static extern bool MoveWindow(nint w, int x, int y, int cx, int cy, bool r);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(nint w);
    [DllImport("user32.dll")] public static extern void keybd_event(byte k, byte s, uint f, nint e);
}
static unsafe class Map
{
    [StructLayout(LayoutKind.Sequential)] struct Mbi { public ulong Base, AllocBase; public uint AllocProtect, Part; public ulong Size; public uint State, Protect, Type, Pad; }
    [StructLayout(LayoutKind.Sequential)] struct Ws { public ulong Address, Flags; }
    [DllImport("kernel32.dll")] static extern nuint VirtualQueryEx(nint p, ulong a, out Mbi m, nuint n);
    [DllImport("kernel32.dll")] static extern bool K32QueryWorkingSetEx(nint p, Ws* w, uint n);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern uint K32GetMappedFileNameW(nint p, ulong a, char* s, uint n);
    [DllImport("kernel32.dll")] static extern nint CreateToolhelp32Snapshot(uint f, uint p);
    [StructLayout(LayoutKind.Sequential)] struct HeapList { public nuint Size; public uint Pid; public nuint Id; public uint Flags; }
    [DllImport("kernel32.dll")] static extern bool Heap32ListFirst(nint s, ref HeapList h);
    [DllImport("kernel32.dll")] static extern bool Heap32ListNext(nint s, ref HeapList h);
    public static void Say(Process v, string what)
    {
        v.Refresh(); nint h = v.Handle;
        var heaps = new HashSet<ulong>(); nint snap = CreateToolhelp32Snapshot(1, (uint)v.Id); var hl = new HeapList { Size = (nuint)sizeof(HeapList) };
        if (Heap32ListFirst(snap, ref hl)) do heaps.Add(hl.Id); while (Heap32ListNext(snap, ref hl));
        var all = new List<Mbi>(); ulong at = 0;
        while (VirtualQueryEx(h, at, out var m, (nuint)sizeof(Mbi)) != 0) { all.Add(m); ulong next = m.Base + m.Size; if (next <= at) break; at = next; }
        var kinds = new Dictionary<string, (long Private, long Shared, long Commit)>(); var singles = new List<(long, string)>();
        foreach (var g in all.Where(m => m.State != 0x10000).GroupBy(m => m.AllocBase))
        {
            ulong reserved = 0; foreach (var m in g) reserved += m.Size;
            var commit = g.Where(m => m.State == 0x1000).ToList(); if (commit.Count == 0) continue;
            string kind; uint type = commit[0].Type; string name = "";
            if (type != 0x20000) { char* s = stackalloc char[600]; uint n = K32GetMappedFileNameW(h, g.Key, s, 600); name = Path.GetFileName(new string(s, 0, (int)n)); }
            if (type == 0x1000000) kind = "image";
            else if (type == 0x40000) kind = name == "" ? "mapped, no file (code of .NET)" : "mapped file";
            else if (reserved > 1UL << 35) kind = ".NET objects";
            else if (commit.Any(m => (m.Protect & 0x100) != 0) && reserved <= 16UL << 20) kind = "stack";
            else if (heaps.Contains(g.Key)) kind = "heap";
            else if (commit.Any(m => (m.Protect & 0xF0) != 0)) kind = "private, code";
            else kind = reserved >= 16UL << 20 ? "private, 16 MB or more" : reserved >= 1UL << 20 ? "private, 1 to 16 MB" : "private, small";
            long priv = 0, shared = 0, com = 0;
            foreach (var m in commit)
            {
                com += (long)m.Size; int pages = (int)(m.Size >> 12); var w = new Ws[pages]; for (int i = 0; i < pages; i++) w[i].Address = m.Base + ((ulong)i << 12);
                fixed (Ws* p = w) K32QueryWorkingSetEx(h, p, (uint)(pages * sizeof(Ws)));
                foreach (var one in w) if ((one.Flags & 1) != 0) { if ((one.Flags >> 15 & 1) != 0) shared += 4096; else priv += 4096; }
            }
            var k = kinds.GetValueOrDefault(kind); kinds[kind] = (k.Private + priv, k.Shared + shared, k.Commit + com); singles.Add((priv, $"{kind} {name} reserved {reserved >> 20} MB"));
        }
        double M(long b) => b / 1048576.0;
        Console.WriteLine($"== {what}: private working set {M(kinds.Values.Sum(k => k.Private)):0} MB, whole {M(v.WorkingSet64):0}, commit {M(v.PrivateMemorySize64):0}, threads {v.Threads.Count}");
        foreach (var (k, x) in kinds.OrderByDescending(k => k.Value.Private)) Console.WriteLine($"   {M(x.Private),7:0.0} private {M(x.Shared),7:0.0} shared {M(x.Commit),7:0.0} commit  {k}");
        foreach (var (b, n) in singles.OrderByDescending(s => s.Item1).Take(18)) Console.WriteLine($"      {M(b),6:0.0} {n}");
    }
}
