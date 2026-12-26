using System.Diagnostics;

namespace Waywright;

/// <summary>A* over places the body can really stand. Falls back to the closest reachable place when the goal cannot be reached.</summary>
public sealed class Planner
{
    struct Mark { public double G; public float H; public int Parent, Doors, Run; public MoveKind Kind; public bool Closed, Duck; }

    Mark[] marks = new Mark[4096]; int run, touched;
    // A plain binary heap; entries made out of date by a better one are skipped when they come up.
    (float f, int node)[] heap = new (float, int)[1024]; int heapCount;
    NavMap map; BodySim sim; NavQuery q; double goalFeet, gx, gy, gz; bool goalStandable, extras, wedged; double weight; double[] feet = new double[8]; int hit;

    /// <summary>For one-off searches and tests. Keep a NavMap when searching the same place again.</summary>
    public Route Find(INavWorld world, NavQuery query) => Find(new NavMap(world, query.Agent), query);

    public Route Find(NavMap map, NavQuery query)
    {
        long t0 = Stopwatch.GetTimestamp();
        if (!map.Lent) map.Trim();
        this.map = map; sim = map.Sim; q = query; sim.SawRoad = sim.SawUnknown = false; touched = 0;
        extras = map.World.HasExtra; weight = 1.05;
        var r = Search();
        // There is a road about: look again, patiently enough to notice when following it is worth the extra steps.
        if (sim.SawRoad && r.Status == RouteStatus.Complete && q.FleeDistance <= 0 && r.Cost > 6)
        {
            weight = 0.74; var again = Search();
            if (again.Status == RouteStatus.Complete && again.Cost < r.Cost - 0.1) r = again;
        }
        if (r.Goal >= 0) Aim(r.Goal);
        if (r.Status != RouteStatus.None) Finish(r);
        r.Explored = touched; r.Milliseconds = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        return r;
    }

    void Push(int node, double f)
    {
        if (heapCount == heap.Length) Array.Resize(ref heap, heap.Length * 2);
        int i = heapCount++; var e = ((float)f, node);
        while (i > 0) { int p = (i - 1) >> 1; if (heap[p].f <= e.Item1) break; heap[i] = heap[p]; i = p; }
        heap[i] = e;
    }
    int Pop()
    {
        int top = heap[0].node; var e = heap[--heapCount]; int i = 0;
        while (true)
        {
            int c = 2 * i + 1; if (c >= heapCount) break;
            if (c + 1 < heapCount && heap[c + 1].f < heap[c].f) c++;
            if (heap[c].f >= e.f) break;
            heap[i] = heap[c]; i = c;
        }
        heap[i] = e; return top;
    }

    Route Search()
    {
        if (!Start(out double sx, out double sy, out double sz)) return new Route { Reason = "no place to stand at the start" };
        bool flee = q.FleeDistance > 0;
        gx = q.GoalX; gy = q.GoalY; gz = q.GoalZ; hit = -1; int many = flee || q.Goals == null ? 0 : q.Goals.Length;
        if (q.Goals != null && many == 0 && !flee) return new Route { Reason = "no goals given" };
        if (feet.Length < many) { feet = new double[many * 2]; rims = new bool[many * 2]; }
        for (int i = 0; i < many; i++) rims[i] = Rim(q.Goals[i].X, feet[i] = sim.Stand(q.Goals[i].X, q.Goals[i].Y, q.Goals[i].Z, 0.6, 1.3), q.Goals[i].Z);
        goalFeet = flee || many > 0 ? double.NaN : sim.Stand(gx, gy, gz, 0.6, 1.3);
        goalStandable = !double.IsNaN(goalFeet); goalRim = Rim(gx, goalFeet, gz);

        run++; heapCount = 0; map.SetStart(sx, sy, sz);
        Relax(0, 0, -1, MoveKind.Walk, -1);
        int best = 0, found = -1, expanded = 0, steps = 0; bool shut = false;
        while (heapCount > 0)
        {
            if (q.Between != null && (++steps & 63) == 0) Pause(sx, sy, sz);
            int i = Pop(); ref var n = ref marks[i];
            if (n.Closed) continue;
            n.Closed = true;
            if (Better(n, marks[best])) best = i;
            if (There(map.Nodes[i])) { found = i; break; }
            if (++expanded > q.MaxNodes) break;
            double g = n.G;
            foreach (ref readonly var e in map.Steps(i))
            {
                if (e.Doors >= 0 && q.DoorDenied != null && Denied(e.Doors)) { shut = true; continue; }
                double cost = e.Cost;
                if (extras || q.Crowd != null) cost += Extra(map.Nodes[e.To]);
                Relax(e.To, g + cost, i, e.Kind, e.Doors, e.Duck);
            }
            if (map.Nodes[i].Road) sim.SawRoad = true;
        }
        touched += expanded;
        if (found < 0 && marks[0].H - marks[best].H < 0.75) best = 0; // no real improvement on staying put
        int end = found >= 0 ? found : best;
        var route = new Route { Status = found >= 0 ? RouteStatus.Complete : best == 0 ? RouteStatus.None : RouteStatus.Partial, Cost = marks[end].G, Goal = found >= 0 ? hit : -1 };
        if (found < 0)
        {
            route.Limit = expanded > q.MaxNodes; route.More = route.Limit || sim.SawUnknown;
            route.Shut = shut;
            route.Reason = shut ? "a door it may not open is in the way, or there is no way to the goal" : expanded > q.MaxNodes ? "search limit reached" : sim.SawUnknown ? "reached the edge of the loaded world" : "no way to the goal";
        }
        if (found < 0 && flee && best != 0) route.Status = RouteStatus.Complete;
        for (int i = end; i >= 0; i = marks[i].Parent)
        {
            ref var n = ref map.Nodes[i]; route.Points.Add(new RoutePoint { X = n.X, Y = n.Y, Z = n.Z, Kind = marks[i].Kind, Duck = marks[i].Duck }); route.Doorway |= marks[i].Doors >= 0;
        }
        route.Points.Reverse(); route.ToGoal = found >= 0 && !flee; route.Wedged = wedged;
        return route;
    }

    /// <summary>Lets others search this map. Only the start place and two notes are shared between searches; both are put back.</summary>
    void Pause(double x, double y, double z)
    {
        bool road = sim.SawRoad, unknown = sim.SawUnknown; map.Lent = true;
        try { if (q.Between()) map.SetStart(x, y, z); }
        finally { map.Lent = false; sim.SawRoad = road; sim.SawUnknown = unknown; }
    }

    bool Denied(int set) { foreach (var d in map.DoorSets[set]) if (q.DoorDenied(d)) return true; return false; }

    void Relax(int i, double g, int parent, MoveKind kind, int doors, bool duck = false)
    {
        if (i >= marks.Length) Array.Resize(ref marks, Math.Max(i + 1, marks.Length * 2));
        ref var m = ref marks[i];
        if (m.Run == run) { if (m.Closed || m.G <= g + 1e-6) return; }
        else { ref var n = ref map.Nodes[i]; m.Run = run; m.Closed = false; m.H = (float)Estimate(n.X, n.Y, n.Z); }
        m.G = g; m.Parent = parent; m.Kind = kind; m.Doors = doors; m.Duck = duck;
        Push(i, g + m.H * weight);
    }

    /// <summary>For a goal that cannot be reached: closer is better, but not at the price of a long walk for a few centimetres.</summary>
    static bool Better(in Mark a, in Mark b) => a.H + a.G * 0.1 < b.H + b.G * 0.1 - 1e-6;

    bool Start(out double x, out double y, out double z)
    {
        wedged = false; x = q.X; z = q.Z; y = sim.Stand(x, q.Y, z, 0.3, 0.6);
        if (!double.IsNaN(y)) return true;
        if (sim.OnLadder(x, q.Y, z) && !sim.Blocked(x, q.Y, z)) { y = q.Y; return true; } // part way up or down
        if (sim.A.Duck > 0 && !double.IsNaN(y = sim.Stand(x, q.Y, z, 0.3, 0.6, true))) return true; // head down in a low passage
        y = sim.Stand(x, q.Y, z, 0.3, 4); // in the air: where it will land
        if (!double.IsNaN(y)) return true;
        // Wedged into something, or balanced on an edge: use the nearest place that works.
        int ox = BodySim.Floor(q.X), oz = BodySim.Floor(q.Z); double bestD = double.MaxValue, bx = 0, by = 0, bz = 0;
        for (int dx = -1; dx <= 1; dx++)
            for (int dz = -1; dz <= 1; dz++)
                foreach (var (px, pz) in NavMap.Spots)
                {
                    double tx = ox + dx + px, tz = oz + dz + pz, d = (tx - q.X) * (tx - q.X) + (tz - q.Z) * (tz - q.Z);
                    if (d >= bestD || d > 1.5) continue;
                    double ty = sim.Stand(tx, q.Y, tz, q.Agent.Step, 2);
                    if (!double.IsNaN(ty)) { bestD = d; bx = tx; by = ty; bz = tz; }
                }
        if (bestD == double.MaxValue) return false;
        x = bx; y = by; z = bz; wedged = true; return true;
    }

    void Aim(int i) { (gx, gy, gz) = q.Goals[i]; goalFeet = feet[i]; goalStandable = !double.IsNaN(goalFeet); }

    bool There(in NavNode n)
    {
        if (q.FleeDistance > 0) { double dx = n.X - gx, dz = n.Z - gz; return dx * dx + dz * dz > q.FleeDistance * q.FleeDistance; }
        if (q.Goals == null) return At(n, gx, gy, gz, goalFeet, goalRim);
        for (int i = 0; i < q.Goals.Length; i++) if (At(n, q.Goals[i].X, q.Goals[i].Y, q.Goals[i].Z, feet[i], rims[i])) { hit = i; return true; }
        return false;
    }

    /// <summary>
    /// Someone standing on the very rim of a block is, going by the numbers, in the block beside it, which may be far lower or
    /// solid. No ordinary place there has the right height, so such a goal counts as reached where one straight step leads to it.
    /// </summary>
    bool Rim(double x, double feet, double z)
    {
        if (double.IsNaN(feet)) return false;
        foreach (var (px, pz) in NavMap.Spots) if (Math.Abs(sim.Stand(BodySim.Floor(x) + px, feet, BodySim.Floor(z) + pz, 0.6, 0.6) - feet) < 0.6) return false;
        return true;
    }
    bool goalRim; bool[] rims = new bool[8]; // as long as feet

    bool At(in NavNode n, double x, double y, double z, double stand, bool rim)
    {
        double dx = n.X - x, dz = n.Z - z, h2 = dx * dx + dz * dz;
        if (rim) return h2 < 1.7 && Math.Abs(n.Y - stand) < 1.3 && sim.Walk(n.X, n.Y, n.Z, x, z, out var m) && Math.Abs(m.Feet - stand) < 0.1;
        if (!double.IsNaN(stand)) return Math.Abs(n.Y - stand) < 0.6 && (h2 < 0.0625 || (n.CX == BodySim.Floor(x) && n.CZ == BodySim.Floor(z)));
        return h2 <= q.Reach * q.Reach && Math.Abs(n.Y - y) <= 1.3;
    }

    double Estimate(double x, double y, double z)
    {
        if (q.FleeDistance > 0) { double dx = x - gx, dz = z - gz; return Math.Max(0, q.FleeDistance - Math.Sqrt(dx * dx + dz * dz)); }
        if (q.Goals == null) return Far(x, y, z, gx, goalStandable ? goalFeet : gy, gz);
        double least = double.MaxValue;
        for (int i = 0; i < q.Goals.Length; i++) { var g = q.Goals[i]; least = Math.Min(least, Far(x, y, z, g.X, double.IsNaN(feet[i]) ? g.Y : feet[i], g.Z)); }
        return least;
    }

    static double Far(double x, double y, double z, double gx, double gy, double gz)
    {
        double dx = Math.Abs(x - gx), dz = Math.Abs(z - gz);
        return Math.Max(dx, dz) + 0.4142 * Math.Min(dx, dz) + 0.6 * Math.Abs(y - gy);
    }

    /// <summary>Costs that come and go: trouble spots, other mods' wishes, people in the way.</summary>
    double Extra(in NavNode n)
    {
        double c = extras ? map.World.Extra(n.CX, BodySim.Floor(n.Y + 0.1), n.CZ) : 0;
        if (q.Crowd != null)
            foreach (var p in q.Crowd)
            {
                double dx = p.x - n.X, dz = p.z - n.Z;
                if (Math.Abs(p.y - n.Y) < 1.5 && dx * dx + dz * dz < 0.8) c += 3;
            }
        return c;
    }

    void Finish(Route r)
    {
        // Finish on the exact goal when the body fits there.
        var pts = r.Points;
        if (r.ToGoal && goalStandable && r.Status == RouteStatus.Complete)
        {
            var l = pts[^1];
            if (sim.Walk(l.X, l.Y, l.Z, gx, gz, out var m) && Math.Abs(m.Feet - goalFeet) < 0.1 && (l.X != gx || l.Z != gz))
                { pts.Add(new RoutePoint { X = gx, Y = m.Feet, Z = gz, Kind = m.Kind }); r.Doorway |= m.Door; }
        }
        r.Points = Straighten(pts);
        if (!r.Doorway) return;
        var doors = new List<DoorRef>();
        for (int i = 1; i < r.Points.Count; i++)
        {
            var a = r.Points[i - 1]; var b = r.Points[i];
            doors.Clear(); bool door = false;
            if (b.Kind == MoveKind.Climb && Math.Abs(a.Y - b.Y) > 0.3) sim.Blocked(b.X, b.Y, b.Z, sim.A.Height, sim.A.HalfWidth, doors, ref door);
            else sim.Walk(a.X, a.Y, a.Z, b.X, b.Z, out _, doors, 0, b.Duck);
            if (doors.Count > 0) b.Doors = new(doors);
        }
    }

    /// <summary>Joins level stretches into straight lines, as long as the shortcut is as safe and as cheap as the original.</summary>
    List<RoutePoint> Straighten(List<RoutePoint> p)
    {
        if (p.Count < 3) return p;
        if (sums.Length < p.Count) sums = new double[p.Count * 2];
        // Running cost of the original legs, NaN where a leg is not an ordinary level walk.
        for (int j = 1; j < p.Count; j++)
            sums[j] = p[j].Kind == MoveKind.Walk && !p[j].Duck && Math.Abs(p[j].Y - p[j - 1].Y) <= 0.07 && sim.Walk(p[j - 1].X, p[j - 1].Y, p[j - 1].Z, p[j].X, p[j].Z, out var leg) ? leg.Cost : double.NaN;
        var o = new List<RoutePoint> { p[0] };
        for (int i = 0; i < p.Count - 1;)
        {
            int far = i + 1, straight = i + 1; double dx = p[i + 1].X - p[i].X, dz = p[i + 1].Z - p[i].Z; bool same = true;
            while (far < p.Count && far <= i + 24 && !double.IsNaN(sums[far]) && Math.Abs(p[far].Y - p[i].Y) <= 0.07)
            {
                if (same && far > i + 1 && (same = Math.Abs(p[far].X - p[far - 1].X - dx) < 1e-6 && Math.Abs(p[far].Z - p[far - 1].Z - dz) < 1e-6)) straight = far;
                far++;
            }
            far = Math.Max(far - 1, i + 1);
            // Points in a row are a straight line already. Beyond that, close in on the furthest one that can be seen.
            int lo = straight, hi = far;
            if (hi > lo && Cut(p, i, hi)) lo = hi; else hi--;
            while (lo < hi) { int mid = (lo + hi + 1) / 2; if (Cut(p, i, mid)) lo = mid; else hi = mid - 1; }
            o.Add(p[lo]); i = lo;
        }
        return o;
    }
    double[] sums = new double[256];

    bool Cut(List<RoutePoint> p, int i, int j)
    {
        double along = 0; for (int k = i + 1; k <= j; k++) along += sums[k];
        return sim.Walk(p[i].X, p[i].Y, p[i].Z, p[j].X, p[j].Z, out var cut, null, 0.1) && Math.Abs(cut.Feet - p[j].Y) < 0.01 && cut.Kind == MoveKind.Walk && cut.Cost <= along + 0.05 && Level(p[i], p[j]);
    }

    bool Level(RoutePoint a, RoutePoint b)
    {
        double dx = b.X - a.X, dz = b.Z - a.Z; int n = (int)Math.Ceiling(Math.Sqrt(dx * dx + dz * dz));
        for (int i = 1; i < n; i++)
        {
            double x = a.X + dx * i / n, z = a.Z + dz * i / n;
            if (extras && map.World.Extra(BodySim.Floor(x), BodySim.Floor(a.Y + .1), BodySim.Floor(z)) > 0) return false;
            for (int ex = -1; ex <= 1; ex++) for (int ez = -1; ez <= 1; ez++) if ((ex != 0 || ez != 0) && sim.Edge(x + ex * .6, a.Y, z + ez * .6)) return false;
        }
        return true;
    }
}
