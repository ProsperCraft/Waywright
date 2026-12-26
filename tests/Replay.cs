using System.Globalization;
using System.Text.Json;
using Waywright;

/// <summary>Real ground recorded by the village observer. Replays the search that failed there: dotnet run -- replay file...</summary>
class Snapshot : INavWorld
{
    readonly JsonElement d; readonly NavCell[] kinds; readonly ushort[] at; readonly int x0, y0, z0, sx, sy, sz; readonly string[] names;
    int I(string n) => d.GetProperty(n).GetInt32(); double[] V(string n) => d.GetProperty(n).EnumerateArray().Select(e => e.GetDouble()).ToArray();
    public Snapshot(string file)
    {
        d = JsonDocument.Parse(File.ReadAllText(file)).RootElement; x0 = I("x"); y0 = I("y"); z0 = I("z"); sx = I("sx"); sy = I("sy"); sz = I("sz");
        names = d.GetProperty("names").EnumerateArray().Select(e => e.GetString()).ToArray(); kinds = names.Select(Kind).ToArray(); at = new ushort[sx * sy * sz];
        int k = 0, id = -1; foreach (var e in d.GetProperty("runs").EnumerateArray()) { int v = e.GetInt32(); if (id < 0) { id = v; continue; } Array.Fill(at, (ushort)id, k, v); k += v; id = -1; }
    }
    static NavCell Kind(string n)
    {
        if (n == "") return NavCell.Air;
        var p = n.Split('|'); var f = CellFlags.None; if (p[1] != "") f |= CellFlags.Liquid; if (p[1] == "lava") f |= CellFlags.Forbidden; if (p[2] != "") f |= CellFlags.Climbable; if (p[3] != "") f |= CellFlags.NoStep;
        float speed = float.Parse(p[4], CultureInfo.InvariantCulture); var b = p[5] == "" ? null : p[5].Split(';').Select(s => { var v = s.Split(',').Select(t => float.Parse(t, CultureInfo.InvariantCulture)).ToArray(); return new Box(v[0], v[1], v[2], v[3], v[4], v[5]); }).ToArray();
        // Close enough for a replay: a door is simply passable once opened.
        if (p[0].Contains("door") || p[0].Contains("gate-") || p[0].Contains("multiblock")) return new NavCell(null, CellFlags.None, 0, b);
        return new NavCell(b, f, speed > 1.05f ? -.25f : Math.Clamp(1 - speed, 0, 1) * 1.5f);
    }
    int Index(int x, int y, int z) => x < x0 || y < y0 || z < z0 || x >= x0 + sx || y >= y0 + sy || z >= z0 + sz ? -1 : ((y - y0) * sz + z - z0) * sx + x - x0;
    public NavCell Get(int x, int y, int z) { int i = Index(x, y, z); return i < 0 ? NavCell.Closed : kinds[at[i]]; }
    public string Name(int x, int y, int z) { int i = Index(x, y, z); return i < 0 ? "?" : names[at[i]]; }
    public float Extra(int x, int y, int z) => 0;
    public NavQuery Query()
    {
        var a = V("from"); var b = V("to");
        return new NavQuery { X = a[0], Y = a[1], Z = a[2], GoalX = b[0], GoalY = b[1], GoalZ = b[2], MaxNodes = 6000, Agent = new NavAgent { HalfWidth = d.GetProperty("half").GetDouble(), Height = d.GetProperty("height").GetDouble(), Step = d.GetProperty("step").GetDouble(), Climbs = d.GetProperty("climbs").GetBoolean(), Duck = .45 } };
    }
    static HashSet<int> Flood(NavMap m, double x, double y, double z)
    {
        var from = new Planner().Find(m, new NavQuery { X = x, Y = y, Z = z, GoalX = x, GoalY = y + 500, GoalZ = z, Agent = m.Agent, MaxNodes = 0 }); var seen = new HashSet<int>(); var todo = new Queue<int>(new[] { 0 });
        while (todo.TryDequeue(out int i)) if (seen.Count < 60000) foreach (var e in m.Steps(i).ToArray()) if (seen.Add(e.To)) todo.Enqueue(e.To);
        return seen;
    }
    /// <summary>Finds where the reachable ground ends and the goal's side begins: the closest places on either side, and one-way steps between them.</summary>
    static void Gap(Snapshot s, NavMap m, NavQuery q, Route back)
    {
        var a = Flood(m, q.X, q.Y, q.Z); double gy = m.Sim.Stand(q.GoalX, q.GoalY, q.GoalZ, .6, 1.3); if (double.IsNaN(gy)) { Console.WriteLine($"    the goal is not a place to stand: {s.Name((int)q.GoalX, (int)Math.Floor(q.GoalY), (int)q.GoalZ)} on {s.Name((int)q.GoalX, (int)Math.Floor(q.GoalY) - 1, (int)q.GoalZ)}"); return; }
        var b = Flood(m, q.GoalX, gy, q.GoalZ); Console.WriteLine($"    {a.Count} places from the start, {b.Count} from the goal, {a.Count(b.Contains)} in both");
        var only = b.Where(i => !a.Contains(i)).ToList(); if (only.Count == 0) { Console.WriteLine("    everything round the goal can be reached"); return; }
        var ways = only.SelectMany(i => m.Steps(i).ToArray().Where(e => a.Contains(e.To)).Select(e => (i, e.To, k: e.Kind.ToString()))).ToList();
        foreach (var (i, to, k) in ways.OrderBy(w => m.Nodes[w.i].Y - m.Nodes[w.To].Y).Take(6)) Console.WriteLine($"    one way only, {k}: {N(m, i)} to {N(m, to)}; below {s.Under(m, i)} / {s.Under(m, to)}");
        var near = only.Select(i => (i, j: a.MinBy(j => D(m, i, j)))).OrderBy(t => D(m, t.i, t.j)).Take(4);
        foreach (var (i, j) in near) Console.WriteLine($"    nearest: {N(m, j)} and {N(m, i)}, {D(m, i, j):0.00} apart; {s.Under(m, j)} / {s.Under(m, i)}");
    }
    /// <summary>NEAR=x,z: every known place in that column and where one can go from there.</summary>
    static void Near(NavMap m)
    {
        var v = Environment.GetEnvironmentVariable("NEAR")?.Split(','); if (v == null) return; int x = int.Parse(v[0]), z = int.Parse(v[1]);
        for (int i = 1; i <= m.NodeCount; i++) if (m.Nodes[i].CX == x && m.Nodes[i].CZ == z) Console.WriteLine($"    {N(m, i)} -> {string.Join(" ", m.Steps(i).ToArray().Select(e => N(m, e.To) + (e.Duck ? "low" : "") + e.Kind))}");
    }
    static string N(NavMap m, int i) => FormattableString.Invariant($"({m.Nodes[i].X:0.0},{m.Nodes[i].Y:0.00},{m.Nodes[i].Z:0.0})");
    static double D(NavMap m, int i, int j) { var a = m.Nodes[i]; var b = m.Nodes[j]; return Math.Abs(a.X - b.X) + Math.Abs(a.Z - b.Z) + 1.5 * Math.Abs(a.Y - b.Y); }
    string Under(NavMap m, int i) { var n = m.Nodes[i]; string A(int y) { var t = Name(n.CX, y, n.CZ).Split('|'); return t[0].Replace("game:", "") + (t.Length > 5 && t[5] != "0,0,0,1,1,1" ? "[" + t[5] + "]" : ""); } int y = (int)Math.Floor(n.Y - .01); return $"{A(y)} under {A(y + 1)}, {A(y + 2)}, {A(y + 3)}"; }

    public static int Run(string[] files)
    {
        int bad = 0;
        foreach (var f in files)
        {
            var s = new Snapshot(f); var q = s.Query(); var map = new NavMap(s, q.Agent); var r = new Planner().Find(map, q); if (r.Status != RouteStatus.Complete) bad++;
            var e = r.Points.Count > 0 ? r.Points[^1] : null;
            Console.WriteLine($"{Path.GetFileName(f)} {s.d.GetProperty("who").GetString()} [{s.d.GetProperty("why").GetString()}] {q.X:0.0},{q.Y:0.00},{q.Z:0.0} -> {q.GoalX:0.0},{q.GoalY:0.00},{q.GoalZ:0.0}: {r.Status} '{r.Reason}' explored {r.Explored} of {map.NodeCount} places, {r.Milliseconds:0.0} ms" + (e == null ? "" : $", ends {e.X:0.0},{e.Y:0.00},{e.Z:0.0}"));
            // Can the goal be left at all? A closed-in goal is the map's fault, not the planner's.
            var back = new NavQuery { X = q.GoalX, Y = q.GoalY, Z = q.GoalZ, GoalX = q.X, GoalY = q.Y, GoalZ = q.Z, Agent = q.Agent, MaxNodes = 20000 }; var rb = new Planner().Find(map, back); var be = rb.Points.Count > 0 ? rb.Points[^1] : null;
            Near(map); if (r.Status != RouteStatus.Complete) Gap(s, map, q, rb);
            if (r.Status != RouteStatus.Complete) Console.WriteLine($"    other way round: {rb.Status} '{rb.Reason}' explored {rb.Explored}" + (be == null ? "" : $", ends {be.X:0.0},{be.Y:0.00},{be.Z:0.0}"));
        }
        return bad;
    }
}
