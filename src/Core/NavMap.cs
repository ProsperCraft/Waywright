using System.Runtime.InteropServices;

namespace Waywright;

/// <summary>One step that can be taken from a place, worked out once and reused by every search that comes by.</summary>
public struct NavEdge
{
    public int To; public float Cost; public MoveKind Kind; public bool Duck;
    /// <summary>Index into NavMap.DoorSets, or -1.</summary>
    public int Doors;
}

/// <summary>A place where this kind of body can stand.</summary>
public struct NavNode { public int CX, CZ; public double X, Y, Z; public int First, Count, Version; public bool Road; internal NavMap.Region Reg; }

/// <summary>
/// The known ground for one kind of body: block shapes and the steps between places, kept between searches. Work is only
/// done again where the world has changed. Not thread safe; every worker has its own.
/// </summary>
public sealed class NavMap
{
    internal sealed class Region { public readonly NavCell[] Cells = new NavCell[4096]; public int Version = 1; }

    public readonly INavWorld World; public readonly NavAgent Agent; public readonly BodySim Sim;
    readonly Dictionary<long, Region> regions = new(); Region last; long lastKey = long.MinValue;
    readonly Dictionary<long, int> index = new(4096);
    internal NavNode[] Nodes = new NavNode[4096]; int nodeCount = 1; // 0 is wherever the current search starts
    internal NavEdge[] Edges = new NavEdge[16384]; int edgeCount;
    internal readonly List<DoorRef[]> DoorSets = new(); readonly List<DoorRef> doorsHere = new(); readonly List<NavEdge> fresh = new();

    /// <summary>Key for positions that are not one of the spots: ladders.</summary>
    const int OwnSpot = 14;
    static readonly (int x, int z)[] dirs = { (1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (1, -1), (-1, 1), (-1, -1) };
    /// <summary>Where in a block to stand: the middle, or off to a side when furniture is in the way.</summary>
    internal static readonly (double x, double z)[] Spots = { (.5, .5), (.3, .5), (.7, .5), (.5, .3), (.5, .7), (.31, .31), (.69, .31), (.31, .69), (.69, .69) };

    public int NodeCount => nodeCount - 1; public int RegionCount => regions.Count;
    /// <summary>How often steps were worked out, against how often they were simply looked up.</summary>
    public long Worked, Reused;

    public NavMap(INavWorld world, NavAgent agent) { World = world; Agent = agent; Sim = new BodySim(this, agent); }

    // ---- Blocks ----

    static long RegionKey(int x, int y, int z) => ((long)(x >> 4) << 40) ^ ((long)((z >> 4) & 0xFFFFFFF) << 12) ^ (uint)((y >> 4) & 0xFFF);
    Region At(int x, int y, int z)
    {
        long k = RegionKey(x, y, z);
        if (k == lastKey) return last;
        ref var r = ref CollectionsMarshal.GetValueRefOrAddDefault(regions, k, out _);
        lastKey = k; return last = r ??= new Region();
    }

    public NavCell Cell(int x, int y, int z)
    {
        var r = At(x, y, z); ref var c = ref r.Cells[((y & 15) << 8) | ((z & 15) << 4) | (x & 15)];
        if (c != null) return c;
        var got = World.Get(x, y, z);
        // Ground that is not loaded yet is asked for again next time.
        if (ReferenceEquals(got, NavCell.Closed)) { Sim.SawUnknown = true; return got; }
        return c = got;
    }

    /// <summary>Tell the map that a block may have changed. Cheap when nothing that matters did.</summary>
    public void Changed(int x, int y, int z)
    {
        if (!Refresh(x, y, z, out bool odd) || !odd) return;
        // Doors and the like fill several blocks but only report one.
        for (int dx = -1; dx <= 1; dx++) for (int dz = -1; dz <= 1; dz++) for (int dy = -1; dy <= 3; dy++) if ((dx | dy | dz) != 0) Refresh(x + dx, y + dy, z + dz, out _);
    }

    bool Refresh(int x, int y, int z, out bool odd)
    {
        odd = false;
        if (!regions.TryGetValue(RegionKey(x, y, z), out var r)) return false;
        ref var c = ref r.Cells[((y & 15) << 8) | ((z & 15) << 4) | (x & 15)];
        if (c == null) return false;
        var now = World.Get(x, y, z);
        if (NavCell.Same(c, now)) return false;
        odd = !(c.Ground || c.Boxes.Length == 0) || !(now.Ground || now.Boxes.Length == 0);
        c = ReferenceEquals(now, NavCell.Closed) ? null : now;
        int side = Math.Max(2, Agent.Leap + 3);
        // Steps look at most two blocks to the side (further across a gap), a fall's depth down and a body's height up.
        int down = (int)Math.Ceiling(Agent.Height + Agent.MaxRise) + 1, up = (int)Math.Ceiling(Agent.MaxFall) + 2;
        for (int rx = (x - side) >> 4; rx <= (x + side) >> 4; rx++)
            for (int rz = (z - side) >> 4; rz <= (z + side) >> 4; rz++)
                for (int ry = (y - down) >> 4; ry <= (y + up) >> 4; ry++)
                    if (regions.TryGetValue(RegionKey(rx << 4, ry << 4, rz << 4), out var o)) o.Version++;
        return true;
    }

    /// <summary>Forget everything.</summary>
    public void Clear() { regions.Clear(); last = null; lastKey = long.MinValue; ClearSteps(); }
    void ClearSteps() { index.Clear(); nodeCount = 1; edgeCount = 0; DoorSets.Clear(); }
    /// <summary>Call between searches: keeps memory within bounds.</summary>
    public void Trim()
    {
        if (nodeCount > 150_000 || edgeCount > 1_500_000 || DoorSets.Count > 50_000) { ClearSteps(); if (Edges.Length > 500_000) Edges = new NavEdge[16384]; }
        if (regions.Count > 1500) Clear(); // about 50 MB
    }

    // ---- Places and steps ----

    /// <summary>Puts the start of a search in slot 0. It can be anywhere, so its steps are never kept.</summary>
    /// <summary>A paused search is still using this map: places may be added but not dropped.</summary>
    internal bool Lent;

    internal void SetStart(double x, double y, double z)
        => Nodes[0] = new NavNode { CX = BodySim.Floor(x), CZ = BodySim.Floor(z), X = x, Y = y, Z = z };

    int Place(double x, double y, double z, int spot)
    {
        int cx = BodySim.Floor(x), cz = BodySim.Floor(z);
        long key = ((long)(cx & 0x3FFFFF) << 40) | ((long)(cz & 0x3FFFFF) << 18) | ((long)(((int)Math.Round(y * 16) + 1024) & 0x3FFF) << 4) | (uint)spot;
        ref int slot = ref CollectionsMarshal.GetValueRefOrAddDefault(index, key, out bool exists);
        if (exists) return slot;
        slot = nodeCount++;
        if (slot >= Nodes.Length) Array.Resize(ref Nodes, Nodes.Length * 2);
        Nodes[slot] = new NavNode { CX = cx, CZ = cz, X = x, Y = y, Z = z, Reg = At(cx, BodySim.Floor(y), cz) };
        return slot;
    }

    /// <summary>The steps from a place. Valid until the next call.</summary>
    internal ReadOnlySpan<NavEdge> Steps(int i)
    {
        ref var n = ref Nodes[i];
        if (i != 0 && n.Version == n.Reg.Version) { Reused++; return Edges.AsSpan(n.First, n.Count); }
        Worked++;
        bool unknown = Sim.SawUnknown, road = Sim.SawRoad; Sim.SawUnknown = Sim.SawRoad = false; fresh.Clear();
        var at = n; // Place() may move the array
        Expand(i, at);
        n = ref Nodes[i]; n.Road = Sim.SawRoad;
        if (edgeCount + fresh.Count > Edges.Length) Array.Resize(ref Edges, Edges.Length * 2);
        CollectionsMarshal.AsSpan(fresh).CopyTo(Edges.AsSpan(edgeCount));
        n.First = edgeCount; n.Count = fresh.Count; edgeCount += fresh.Count;
        n.Version = i == 0 || Sim.SawUnknown ? 0 : n.Reg.Version;
        Sim.SawUnknown |= unknown; Sim.SawRoad |= road;
        return Edges.AsSpan(n.First, n.Count);
    }

    void Step(double x, double y, double z, int spot, double cost, MoveKind kind, bool duck = false)
    {
        int set = -1; if (doorsHere.Count > 0) { set = DoorSets.Count; DoorSets.Add(doorsHere.ToArray()); }
        fresh.Add(new NavEdge { To = Place(x, y, z, spot), Cost = (float)cost, Kind = kind, Doors = set, Duck = duck });
    }

    void Expand(int i, in NavNode n)
    {
        int cx = n.CX, cz = n.CZ; doorsHere.Clear();
        // From wherever it happens to stand, it may first have to line up within its own block.
        if (i == 0)
            for (int s = 0; s < Spots.Length; s++)
            {
                doorsHere.Clear();
                if (Sim.Walk(n.X, n.Y, n.Z, cx + Spots[s].x, cz + Spots[s].z, out var m, doorsHere)) { Step(cx + Spots[s].x, m.Feet, cz + Spots[s].z, s, m.Cost + 0.05, m.Kind); if (s == 0) break; }
            }
        int edges = 0;
        if (!Sim.InLiquid(n.X, n.Y, n.Z)) for (int d = 0; d < 4; d++) if (Sim.Edge(cx + .5 + dirs[d].x, n.Y, cz + .5 + dirs[d].z)) edges |= 1 << d;
        bool middle = Math.Abs(n.X - cx - .5) < 1e-6 && Math.Abs(n.Z - cz - .5) < 1e-6;
        foreach (var (dx, dz) in dirs)
        {
            // Never cut across the corner of a drop or a bank: the slightest nudge there means a fall.
            if (edges != 0 && dx != 0 && dz != 0 && ((edges & (dx > 0 ? 1 : 2)) != 0 || (edges & (dz > 0 ? 4 : 8)) != 0)) continue;
            int nx = cx + dx, nz = cz + dz; doorsHere.Clear();
            if (middle && Sim.Stroll(cx, n.Y, cz, dx, dz, out var easy)) { Step(nx + .5, n.Y, nz + .5, 0, Math.Max(0.2, easy.Cost + Ledges(nx + .5, n.Y, nz + .5)), MoveKind.Walk); continue; }
            for (int s = 0; s < Spots.Length; s++)
            {
                double tx = nx + Spots[s].x, tz = nz + Spots[s].z; doorsHere.Clear();
                bool ok = Sim.Walk(n.X, n.Y, n.Z, tx, tz, out var m, doorsHere);
                if (!ok && Sim.HeadOnly) { doorsHere.Clear(); ok = Sim.Walk(n.X, n.Y, n.Z, tx, tz, out m, doorsHere, 0, true); }
                if (ok) { Step(tx, m.Feet, tz, s, Math.Max(0.2, m.Cost + Ledges(tx, m.Feet, tz)), m.Kind, m.Duck); break; }
                // Only try beside the middle when something smaller than a full block is in the way.
                if (s == 0 && (dx != 0 && dz != 0 || !Cluttered(nx, n.Y, nz))) break;
            }
        }
        doorsHere.Clear();
        if (Agent.Climbs) Ladder(n, cx, cz);
        if (Agent.Leap > 0 && middle && i != 0 && !Sim.InLiquid(n.X, n.Y, n.Z)) for (int d = 0; d < 4; d++) Leap(n, dirs[d].x, dirs[d].z);
    }

    /// <summary>Across a gap with a run-up, onto ground at about the same height with more of it behind.</summary>
    void Leap(in NavNode n, int dx, int dz)
    {
        double level = n.Y; bool Floor(double x, double z) => !double.IsNaN(Sim.Support(x, z, level + Agent.MaxRise, level - 1.05, 0.2, out _));
        if (Floor(n.X + dx, n.Z + dz)) return;
        for (int gap = 1; gap <= Agent.Leap; gap++)
        {
            double x = n.X + dx * (gap + 1), z = n.Z + dz * (gap + 1);
            if (!Floor(x, z)) continue;
            double y = Sim.Stand(x, n.Y, z, 0.1, 1.05); bool door = false;
            if (double.IsNaN(y) || Sim.InLiquid(x, y, z) || Sim.Ledge(x + dx, y, z + dz)) return;
            // Room for the whole arc, and nothing deadly underneath.
            for (double t = 0; t <= gap + 1.01; t += 0.5)
            {
                double px = n.X + dx * t, pz = n.Z + dz * t, low = Math.Max(n.Y, y);
                if (Sim.Blocked(px, low, pz, Agent.Height + 1.25, Agent.HalfWidth, null, ref door) || door) return;
                for (int down = 0; down <= 12; down++) { var c = Cell(BodySim.Floor(px), BodySim.Floor(n.Y - 0.05) - down, BodySim.Floor(pz)); if (c.Has(CellFlags.Forbidden)) return; if (c.Ground || c.Has(CellFlags.Liquid)) break; }
            }
            // The run-up.
            if (!Sim.Walk(n.X, n.Y, n.Z, n.X - dx, n.Z - dz, out var back) || back.Door || back.Kind != MoveKind.Walk || Math.Abs(back.Feet - n.Y) > 0.1) return;
            doorsHere.Clear(); Step(x, y, z, 0, 6 + 2 * gap, MoveKind.Leap); return;
        }
    }

    /// <summary>People keep away from drops.</summary>
    double Ledges(double x, double y, double z) { double c = 0; for (int d = 0; d < 4; d++) if (Sim.Ledge(x + dirs[d].x * 0.9, y, z + dirs[d].z * 0.9)) c += 0.5; return c; }

    bool Cluttered(int x, double feet, int z)
    {
        int y = BodySim.Floor(feet + 0.01);
        for (int dy = 0; dy <= 2; dy++) { var c = Cell(x, y + dy, z); if ((c.Boxes.Length > 0 && !c.Full) || c.Shut != null) return true; }
        return false;
    }

    void Ladder(in NavNode n, int cx, int cz)
    {
        int at = BodySim.Floor(n.Y + 0.01), under = BodySim.Floor(n.Y - 0.02);
        if (Cell(cx, at, cz).Has(CellFlags.Climbable)) Rung(n, cx, at, cz, at + 1);
        if (Cell(cx, under, cz).Has(CellFlags.Climbable)) Rung(n, cx, under, cz, under);
        // Down through a trapdoor onto the ladder below it.
        else if (Cell(cx, under, cz).Hatch && Cell(cx, under - 1, cz).Has(CellFlags.Climbable)) Rung(n, cx, under - 1, cz, under);
    }

    void Rung(in NavNode n, int cx, int ladder, int cz, double to)
    {
        Clear(cx, ladder, cz, out double x, out double z); doorsHere.Clear(); bool door = false;
        if (!Sim.Blocked(x, to, z, Agent.Height, Agent.HalfWidth, doorsHere, ref door)) Step(x, to, z, OwnSpot, 2.5 * Math.Abs(to - n.Y) + (door ? 2 : 0), MoveKind.Climb);
        doorsHere.Clear();
    }

    /// <summary>Middle of a ladder block, moved off the rungs: a body touching them cannot climb.</summary>
    void Clear(int cx, int y, int cz, out double x, out double z)
    {
        x = cx + .5; z = cz + .5;
        foreach (var b in Cell(cx, y, cz).Boxes)
        {
            if (b.X2 - b.X1 < .5f) x = cx + (b.X1 > .5f ? .4 : .6);
            if (b.Z2 - b.Z1 < .5f) z = cz + (b.Z1 > .5f ? .4 : .6);
        }
    }
}
