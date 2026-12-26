using System.Diagnostics;
using Waywright;

// Tests for the planner core. It must build and pass without any game files.
if (args.Length > 1 && args[0] == "replay") return Snapshot.Run(args[1..]) > 0 ? 2 : 0;
int pass = 0, fail = 0;
void Check(string name, bool ok, string detail = "") { if (ok) pass++; else { fail++; Console.WriteLine($"FAIL {name} {detail}"); } }
Route Go(World w, double x, double y, double z, double gx, double gy, double gz, Action<NavQuery> with = null)
{ var q = new NavQuery { X = x, Y = y, Z = z, GoalX = gx, GoalY = gy, GoalZ = gz }; with?.Invoke(q); return new Planner().Find(w, q); }
string Show(Route r) => $"{r.Status} '{r.Reason}' " + string.Join(" ", r.Points.Select(p => $"({p.X:0.0},{p.Y:0.00},{p.Z:0.0} {p.Kind})"));

{ // heights
    var w = new World(); w.Fill(0, -1, 0, 5, -1, 2, World.Path); w.Fill(6, 0, 0, 12, 0, 2, World.Full);
    var r = Go(w, 1.5, -.0625, 1.5, 9.5, 1, 1.5); Check("a rise of 1.0625 is too high to walk", r.Status != RouteStatus.Complete, Show(r));
    r = Go(w, 1.5, -.0625, 1.5, 9.5, 1, 1.5, q => q.Agent.Jump = 1.1); Check("but can be jumped", r.Status == RouteStatus.Complete && r.Points.Any(p => p.Kind == MoveKind.Jump), Show(r));
    w.Fill(6, 0, 0, 12, 0, 2, World.Path); r = Go(w, 1.5, -.0625, 1.5, 9.5, .9375, 1.5); Check("path up to path is a rise of 1", r.Status == RouteStatus.Complete, Show(r));
    w.Fill(0, 2, 0, 12, 2, 2, World.Full); r = Go(w, 1.5, -.0625, 1.5, 9.5, .9375, 1.5); Check("no room for the head on the step", r.Status != RouteStatus.Complete, Show(r));
}
{ // doors
    var w = new World(); w.Fill(0, -1, 0, 12, -1, 4, World.Full); w.Fill(6, 0, 0, 6, 2, 4, World.Full);
    w.Set(6, 0, 2, World.Door); w.Set(6, 1, 2, World.Door); w.Set(3, 0, 3, World.Door);
    var r = Go(w, 1.5, 0, 2.5, 10.5, 0, 2.5); var doors = r.Points.Where(p => p.Doors != null).SelectMany(p => p.Doors).Distinct().ToList();
    Check("goes through the door", r.Status == RouteStatus.Complete, Show(r));
    Check("names only the door it uses", doors.Count > 0 && doors.All(d => d.X == 6 && d.Z == 2), string.Join(" ", doors.Select(d => $"{d.X},{d.Y},{d.Z}")));
}
{ // starting off-centre right beside a doorway
    var w = new World(); w.Fill(0, -1, 0, 8, -1, 6, World.Full); w.Fill(3, 0, 0, 3, 2, 6, World.Full); w.Set(3, 0, 3, NavCell.Air); w.Set(3, 1, 3, NavCell.Air);
    foreach (var z in new[] { 3.3, 3.5, 3.7, 3.8, 3.99 }) { var r = Go(w, 4.5, 0, z, 1.5, 0, 3.5); Check($"leaves through the doorway from z {z}", r.Status == RouteStatus.Complete, Show(r)); }
}
{ // unreachable goal
    var w = new World(); w.Fill(0, -1, 0, 14, -1, 7, World.Full); w.Fill(8, 0, 1, 13, 2, 6, World.Full); w.Fill(9, 0, 2, 12, 2, 5, NavCell.Air);
    var r = Go(w, 1.5, 0, 3.5, 10.5, 0, 3.5); Check("walks to the nearest place", r.Status == RouteStatus.Partial && Math.Abs(r.Points[^1].X - 7.5) < .6 && Math.Abs(r.Points[^1].Z - 3.5) < 1.1, Show(r));
    r = Go(w, 7.45, 0, 3.5, 10.5, 0, 3.5); Check("and then stays there", r.Status == RouteStatus.None, Show(r));
}
{ // danger
    var w = new World(); w.Fill(0, -1, 0, 12, -1, 9, World.Full); w.Fill(5, -1, 0, 6, -1, 6, World.Lava);
    var r = Go(w, 1.5, 0, 2.5, 10.5, 0, 2.5); Check("goes round lava", r.Status == RouteStatus.Complete && r.Points.Any(p => p.Z > 7), Show(r));
    w = new World(); w.Fill(0, -1, 0, 3, -1, 6, World.Full); w.Fill(4, -1, 3, 8, -1, 3, World.Full); w.Fill(9, -1, 0, 12, -1, 6, World.Full);
    r = Go(w, 1.5, 0, .5, 10.5, 0, .5); Check("crosses a bridge down the middle", r.Status == RouteStatus.Complete && r.Points.Where(p => p.X > 4 && p.X < 9).All(p => p.Z == 3.5), Show(r));
    r = Go(w, 1.5, 0, .5, -40, 0, .5, q => { q.GoalX = 1.5; q.FleeDistance = 6; }); Check("flees far enough", r.Status == RouteStatus.Complete && Math.Sqrt(Math.Pow(r.Points[^1].X - 1.5, 2) + Math.Pow(r.Points[^1].Z - .5, 2)) > 6, Show(r));
}
{ // ladder and water
    var w = new World(); w.Fill(0, -1, 0, 4, -1, 2, World.Full); w.Fill(5, -1, 0, 9, 3, 2, World.Full); for (int y = 0; y < 4; y++) w.Set(4, y, 1, World.Ladder);
    var r = Go(w, 1.5, 0, 1.5, 7.5, 4, 1.5); Check("climbs a ladder", r.Status == RouteStatus.Complete && r.Points.Any(p => p.Kind == MoveKind.Climb), Show(r));
    r = Go(w, 4.4, 2.6, 1.5, 7.5, 4, 1.5); Check("carries on from half way up a ladder", r.Status == RouteStatus.Complete && Math.Abs(r.Points[0].Y - 2.6) < .01, Show(r));
    r = Go(w, 4.4, 2.6, 1.5, 1.5, 0, 1.5); Check("carries on from half way down", r.Status == RouteStatus.Complete && Math.Abs(r.Points[0].Y - 2.6) < .01, Show(r));
    r = Go(w, 1.5, 0, 1.5, 7.5, 4, 1.5, q => q.Agent.Climbs = false); Check("unless it cannot climb", r.Status != RouteStatus.Complete, Show(r));
    w = new World(); w.Fill(0, -4, 0, 12, -1, 2, World.Full); w.Fill(4, -3, 0, 8, -1, 2, World.Water);
    r = Go(w, 1.5, 0, 1.5, 10.5, 0, 1.5); Check("swims when it has to", r.Status == RouteStatus.Complete && r.Points.Any(p => p.Kind == MoveKind.Swim), Show(r));
    r = Go(w, 1.5, 0, 1.5, 10.5, 0, 1.5, q => q.Agent.Swims = false); Check("unless it cannot swim", r.Status != RouteStatus.Complete, Show(r));
}
{ // someone standing on the rim of a ledge, going by the numbers in the block beside it
    var w = new World(); w.Fill(0, -6, 0, 40, -6, 40, World.Full); w.Fill(0, -5, 0, 20, -1, 40, World.Full);
    foreach (var gx in new[] { 20.9, 21.04, 21.2, 21.28 })
    {
        var r = Go(w, 5.5, 0, 20.5, gx, 0, 20.4); Check($"reaches someone on the rim at {gx}", r.Status == RouteStatus.Complete && Math.Abs(r.Points[^1].X - gx) < .01 && r.Points[^1].Y == 0 && r.Explored < 200, $"{r.Explored} places " + Show(r));
        r = Go(w, 5.5, 0, 20.5, 0, 0, 0, q => q.Goals = new[] { (gx, 0.0, 20.4), (39.5, 0.0, 3.5) }); Check($"also as one of several at {gx}", r.Status == RouteStatus.Complete && r.Goal == 0 && r.Explored < 200, $"{r.Explored} places " + Show(r));
    }
    var far = Go(w, 25.5, -5, 20.5, 21.04, 0, 20.4); Check("but not from down below", far.Status != RouteStatus.Complete, Show(far));
}
{ // waterfalls
    var w = new World(); w.Fill(0, -1, 0, 6, -1, 4, World.Full); w.Fill(7, -1, 0, 14, 7, 4, World.Full); w.Fill(6, 0, 2, 6, 8, 2, World.Fall);
    var r = Go(w, 1.5, 0, 2.5, 12.5, 8, 2.5); Check("does not swim up a waterfall", r.Status != RouteStatus.Complete, Show(r));
    r = Go(w, 1.5, 0, 2.5, 12.5, 8, 2.5, q => { q.Agent.Jump = 1.1; q.Agent.Step = .6; }); Check("nor does a player body", r.Status != RouteStatus.Complete, Show(r));
    w = new World(); w.Fill(0, -1, 0, 12, -1, 2, World.Full); w.Fill(6, 0, 0, 6, 9, 2, World.Fall);
    r = Go(w, 1.5, 0, 1.5, 10.5, 0, 1.5); Check("walks through one", r.Status == RouteStatus.Complete && r.Points.All(p => p.Kind == MoveKind.Walk && p.Y == 0), Show(r));
    w = new World(); w.Fill(0, -1, 0, 6, 1, 2, World.Full); w.Fill(7, -4, 0, 12, -4, 2, World.Full); w.Fill(7, -3, 0, 12, -1, 2, World.Water); w.Fill(7, 0, 1, 7, 1, 1, World.Fall);
    r = Go(w, 1.5, 2, 1.5, 11.5, 0, 1.5); Check("drops through one into the pool", r.Status == RouteStatus.Complete && r.Points.Any(p => p.Kind == MoveKind.Swim), Show(r));
}
{ // a stairway with a ceiling two blocks above every step: too low for the head on the way up
    var w = new World(); w.Fill(0, -1, 0, 20, 14, 2, World.Full); w.Fill(1, 0, 1, 4, 1, 1, NavCell.Air);
    for (int i = 0; i < 6; i++) { w.Set(5 + i, i, 1, World.StairEast); w.Set(5 + i, i + 1, 1, NavCell.Air); w.Set(5 + i, i + 2, 1, NavCell.Air); } w.Fill(11, 6, 1, 18, 7, 1, NavCell.Air);
    var r = Go(w, 1.5, 0, 1.5, 17.5, 6, 1.5); Check("a stiff neck cannot climb a low stairway", r.Status != RouteStatus.Complete, Show(r));
    r = Go(w, 1.5, 0, 1.5, 17.5, 6, 1.5, q => q.Agent.Duck = .45); Check("one that ducks can", r.Status == RouteStatus.Complete && r.Points.Any(p => p.Duck), Show(r));
    r = Go(w, 17.5, 6, 1.5, 1.5, 0, 1.5, q => q.Agent.Duck = .45); Check("and comes down again", r.Status == RouteStatus.Complete, Show(r));
    w = new World(); w.Fill(0, -1, 0, 12, -1, 2, World.Full); w.Fill(5, 1, 0, 6, 3, 2, World.Full);
    r = Go(w, 1.5, 0, 1.5, 10.5, 0, 1.5, q => q.Agent.Duck = .45); Check("but does not crawl through a hole one block high", r.Status != RouteStatus.Complete, Show(r));
}
{ // a passage one and a half blocks high
    var w = new World(); w.Fill(0, -1, 0, 14, -1, 2, World.Full); w.Fill(4, 0, 0, 9, 3, 2, World.Full); w.Fill(4, 0, 1, 9, 1, 1, NavCell.Air); w.Fill(4, 1, 1, 9, 1, 1, new NavCell(new[] { new Box(0, .5f, 0, 1, 1, 1) }, CellFlags.None, 0));
    var r = Go(w, 1.5, 0, 1.5, 12.5, 0, 1.5, q => q.Agent.Duck = .45); Check("ducks along a low passage", r.Status == RouteStatus.Complete && r.Points.Count(p => p.Duck) > 3, Show(r));
    r = Go(w, 6.5, 0, 1.5, 12.5, 0, 1.5, q => q.Agent.Duck = .45); Check("carries on from inside it", r.Status == RouteStatus.Complete, Show(r));
    r = Go(w, 1.5, 0, 1.5, 12.5, 0, 1.5); Check("others leave it alone", r.Status != RouteStatus.Complete, Show(r));
}
{ // a cellar under a trapdoor
    var w = new World(); w.Fill(0, -6, 0, 12, -1, 4, World.Full); w.Fill(1, -4, 1, 6, -2, 3, NavCell.Air); // cellar floor at -4
    for (int y = -4; y <= -2; y++) w.Set(5, y, 2, World.Ladder); w.Set(5, -1, 2, World.HatchCell);
    bool Through(Route r) => r.Points.Any(p => p.Doors != null && p.Doors.Contains(new DoorRef(5, -1, 2)));
    var r = Go(w, 9.5, 0, 2.5, 2.5, -4, 2.5); Check("down through a trapdoor", r.Status == RouteStatus.Complete && Through(r), Show(r));
    r = Go(w, 2.5, -4, 2.5, 9.5, 0, 2.5); Check("up through a trapdoor", r.Status == RouteStatus.Complete && Through(r), Show(r));
    w.Fill(5, 0, 0, 5, 2, 1, World.Full); w.Fill(5, 0, 3, 5, 2, 4, World.Full);
    r = Go(w, 9.5, 0, 2.5, 2.5, 0, 2.5); Check("walks over a closed trapdoor and leaves it closed", r.Status == RouteStatus.Complete && !Through(r), Show(r));
}
{ // a moat two blocks wide and three deep
    World Moat(int wide) { var m = new World(); m.Fill(0, -4, 0, 18, -4, 4, World.Full); m.Fill(0, -3, 0, 5, -1, 4, World.Full); m.Fill(6 + wide, -3, 0, 18, -1, 4, World.Full); return m; }
    Route Over(World m, int leap) => Go(m, 1.5, 0, 2.5, 13.5, 0, 2.5, q => { q.Agent.Leap = leap; q.Agent.MaxFall = 1.5; });
    var r = Over(Moat(2), 0); Check("a moat keeps ordinary NPCs out", r.Status != RouteStatus.Complete, Show(r));
    r = Over(Moat(1), 0); Check("so does a gap one block wide", r.Status != RouteStatus.Complete, Show(r));
    r = Over(Moat(2), 2); Check("companions jump it", r.Status == RouteStatus.Complete && r.Points.Count(p => p.Kind == MoveKind.Leap) == 1, Show(r));
    r = Over(Moat(3), 2); Check("but not when it is three wide", r.Status != RouteStatus.Complete, Show(r));
    var w = Moat(2); w.Fill(6, -1, 0, 7, -1, 0, World.Full); r = Over(w, 2); Check("and prefer a bridge close by", r.Status == RouteStatus.Complete && r.Points.All(p => p.Kind != MoveKind.Leap), Show(r));
    w = Moat(2); w.Fill(6, 2, 0, 7, 2, 4, World.Full); r = Over(w, 2); Check("no jump without headroom", r.Status != RouteStatus.Complete, Show(r));
    w = Moat(2); w.Fill(6, -4, 0, 7, -4, 4, World.Lava); r = Over(w, 2); Check("no jump over lava", r.Status != RouteStatus.Complete, Show(r));
}
{ // several goals: the nearest as the crow flies is walled in, the next is behind a long wall, the third is a short walk
    var w = new World(); w.Fill(0, -1, 0, 30, -1, 30, World.Full); w.Fill(8, 0, 13, 12, 2, 17, World.Full); w.Fill(9, 0, 14, 11, 2, 16, NavCell.Air); w.Fill(0, 0, 10, 24, 2, 10, World.Full);
    var goals = new[] { (10.5, 0.0, 15.5), (15.5, 0.0, 7.5), (15.5, 0.0, 28.5) };
    var r = Go(w, 15.5, 0, 15.5, 0, 0, 0, q => q.Goals = goals); Check("picks the goal with the shortest way", r.Status == RouteStatus.Complete && r.Goal == 2 && Math.Abs(r.Points[^1].Z - 28.5) < .01, $"goal {r.Goal} " + Show(r));
    double alone = Go(w, 15.5, 0, 15.5, 15.5, 0, 28.5).Cost; Check("at the same cost as asking for it alone", Math.Abs(alone - r.Cost) < 1e-6, $"{alone} {r.Cost}");
    r = Go(w, 15.5, 0, 15.5, 0, 0, 0, q => q.Goals = new[] { goals[0] }); Check("says so when none can be reached", r.Status != RouteStatus.Complete && r.Goal == -1, Show(r));
    r = Go(w, 15.5, 0, 15.5, 0, 0, 0, q => q.Goals = new (double, double, double)[0]); Check("and when there are none", r.Status == RouteStatus.None, Show(r));
}
{ // a dead end 100 blocks deep between here and the goal, worked through in stages like Navigator does
    var w = new World(); w.Fill(0, -1, 0, 170, -1, 170, World.Full); w.Fill(20, 0, 30, 130, 2, 30, World.Full); w.Fill(20, 0, 140, 130, 2, 140, World.Full); w.Fill(130, 0, 30, 130, 2, 140, World.Full);
    (bool ok, int searches, double ms, double worst) Trip(bool more)
    {
        var map = new NavMap(w, new NavAgent()); var pl = new Planner(); double x = 60.5, z = 85.5, bestGap = double.MaxValue, ms = 0, worst = 0; int nodes = 6000, tries = 0, n = 0;
        while (n < 30)
        {
            var r = pl.Find(map, new NavQuery { X = x, Z = z, GoalX = 160.5, GoalZ = 85.5, MaxNodes = nodes }); n++; ms += r.Milliseconds; worst = Math.Max(worst, r.Milliseconds);
            if (r.Status == RouteStatus.Complete) return (true, n, ms, worst);
            if (r.Status == RouteStatus.Partial) { x = r.Points[^1].X; z = r.Points[^1].Z; }
            double gap = Math.Abs(160.5 - x) + Math.Abs(85.5 - z); if (gap < bestGap - 2) { bestGap = gap; tries = 0; } else if (more) nodes = Math.Min(nodes * 3, 36000);
            if (++tries > (more ? 2 : 3)) break;
        }
        return (false, n, ms, worst);
    }
    var old = Trip(false); var now = Trip(true); Console.WriteLine($"deep dead end: before {old}, now {now}");
    Check("finds the way out of a deep dead end", now.ok);
}
{ // follower
    var w = new World(); w.Fill(0, -1, 0, 20, -1, 20, World.Full); w.Fill(8, 0, 0, 8, 2, 15, World.Full);
    var f = new Follower(Go(w, 1.5, 0, 1.5, 15.5, 0, 1.5), .5); double x = 1.5, z = 1.5; long t = 0; Steering s = default;
    for (; t < 60000; t += 33) { s = f.Update(x, 0, z, t); if (s.State != FollowState.Moving) break; x += s.DirX * .06 * s.Pace; z += s.DirZ * .06 * s.Pace; }
    Check("follower arrives", s.State == FollowState.Arrived && Math.Abs(x - 15.5) < .6, $"{s.State} {x:0.0},{z:0.0} at {t}");
    f = new Follower(Go(w, 1.5, 0, 1.5, 15.5, 0, 1.5), .5); for (t = 0; t < 5000; t += 33) if ((s = f.Update(1.5, 0, 1.5, t)).State != FollowState.Moving) break;
    Check("follower notices it is stuck", s.State == FollowState.Blocked && t < 1700, $"{s.State} at {t}");
}
{ // starting out half inside a block
    var w = new World(); w.Fill(0, -1, 0, 10, -1, 10, World.Full); w.Set(5, 0, 5, World.Full);
    var r = new Planner().Find(w, new NavQuery { X = 5.5, Y = 0, Z = 5.9, GoalX = 1.5, GoalY = 0, GoalZ = 8.5 }); Check("says when the body was wedged", r.Wedged && r.Status == RouteStatus.Complete, Show(r));
    r = new Planner().Find(w, new NavQuery { X = 5.5, Y = 0, Z = 7.5, GoalX = 1.5, GoalY = 0, GoalZ = 8.5 }); Check("and only then", !r.Wedged, Show(r));
}
{ // a long search pauses and lets others use the same map
    var rnd = new Random(11); int off = 0, inner = 0, offInner = 0, pauses = 0; NavCell[] stuff = { World.Full, World.Path, World.Door, World.Ladder, World.Water };
    var w = new World(); w.Fill(0, -3, 0, 60, -1, 60, World.Full);
    for (int k = 0; k < 1500; k++) w.Set(rnd.Next(61), rnd.Next(-2, 3), rnd.Next(61), stuff[rnd.Next(stuff.Length)]);
    var map = new NavMap(w, new NavAgent()); Planner big = new(), small = new();
    NavQuery Ask() => new() { X = rnd.Next(61) + .5, Y = 0, Z = rnd.Next(61) + .5, GoalX = rnd.Next(61) + .5, GoalY = 0, GoalZ = rnd.Next(61) + .5 };
    bool Same(Route a, Route b) => a.Status == b.Status && Math.Abs(a.Cost - b.Cost) < 1e-3 && a.Points.Count == b.Points.Count && a.Points.Zip(b.Points).All(p => p.First.X == p.Second.X && p.First.Y == p.Second.Y && p.First.Z == p.Second.Z);
    for (int i = 0; i < 900; i++)
    {
        var q = Ask(); var alone = new Planner().Find(w, q);
        q.Between = () => { pauses++; for (int k = rnd.Next(3); k > 0; k--) { var o = Ask(); inner++; if (!Same(small.Find(map, o), new Planner().Find(w, o))) offInner++; } return true; };
        if (!Same(big.Find(map, q), alone)) off++;
    }
    Check("a paused search finds the same way", off == 0 && pauses > 300, $"{off} of 900 differ, {pauses} pauses"); Check("and so do those in between", offInner == 0 && inner > 300, $"{offInner} of {inner} differ");
}
{ // the world changes under a kept map
    var w = new World(); w.Fill(0, -1, 0, 40, -1, 10, World.Full); var map = new NavMap(w, new NavAgent()); var pl = new Planner();
    Route R() => pl.Find(map, new NavQuery { X = 1.5, Y = 0, Z = 5.5, GoalX = 38.5, GoalY = 0, GoalZ = 5.5 });
    void Put(int x, int y, int z, NavCell c) { w.Set(x, y, z, c); map.Changed(x, y, z); }
    double open = R().Cost; long before = map.Worked; R(); Check("nothing is worked out twice", map.Worked - before <= 2, $"{map.Worked - before}");
    for (int z = 0; z <= 9; z++) for (int y = 0; y < 3; y++) Put(16, y, z, World.Full);
    var r = R(); Check("notices a new wall", r.Status == RouteStatus.Complete && r.Cost > open + 1 && r.Points.Any(p => p.Z > 10), Show(r));
    for (int y = 0; y < 3; y++) Put(16, y, 10, World.Full);
    r = R(); Check("notices it is closed off", r.Status != RouteStatus.Complete, Show(r));
    Put(16, 0, 5, NavCell.Air); Put(16, 1, 5, NavCell.Air); r = R(); Check("notices a new gap", r.Status == RouteStatus.Complete && Math.Abs(r.Cost - open) < 1, Show(r));
    Put(16, 0, 5, World.Door); Put(16, 1, 5, World.Door); r = R(); Check("notices a door put in", r.Points.Any(p => p.Doors != null), Show(r));
    r = pl.Find(map, new NavQuery { X = 1.5, Y = 0, Z = 5.5, GoalX = 38.5, GoalY = 0, GoalZ = 5.5, DoorDenied = d => d.X == 16 }); Check("and stays out of a door it may not use", r.Status != RouteStatus.Complete, Show(r)); Check("and says it was a door", r.Shut && r.Reason.Contains("door"), r.Reason);
    // Random digging and building: the kept map must always agree with a fresh one.
    var rnd = new Random(5); int off = 0; NavCell[] stuff = { NavCell.Air, World.Full, World.Path, World.Door, World.Ladder, World.Water };
    w = new World(); w.Fill(0, -3, 0, 40, -1, 40, World.Full); map = new NavMap(w, new NavAgent());
    for (int i = 0; i < 400; i++)
    {
        for (int k = 0; k < 12; k++) Put(rnd.Next(41), rnd.Next(-2, 3), rnd.Next(41), stuff[rnd.Next(10) < 4 ? 0 : rnd.Next(stuff.Length)]);
        var qq = new NavQuery { X = rnd.Next(41) + .5, Y = 0, Z = rnd.Next(41) + .5, GoalX = rnd.Next(41) + .5, GoalY = 0, GoalZ = rnd.Next(41) + .5 };
        var a = pl.Find(map, qq); var b = new Planner().Find(w, qq); if (a.Status != b.Status || Math.Abs(a.Cost - b.Cost) > 1e-3) { off++; if (off == 1) Console.WriteLine($"first difference at {i}: {Show(a)} {a.Cost} / {Show(b)} {b.Cost}"); }
    }
    Check("a kept map always agrees with a fresh look", off == 0, $"{off} of 400 differ");
}
{ // speed: a 76 block town of closed houses, like the load test
    var w = new World(); w.Fill(0, -1, 0, 76, -1, 76, World.Full); var rnd = new Random(3);
    for (int i = 0; i <= 76; i += 12) for (int j = 0; j <= 76; j++) { w.Set(i, -1, j, World.Road); w.Set(j, -1, i, World.Road); }
    for (int hx = 3; hx < 72; hx += 12) for (int hz = 3; hz < 72; hz += 12)
    { w.Fill(hx, 0, hz, hx + 6, 2, hz + 6, World.Full); w.Fill(hx + 1, 0, hz + 1, hx + 5, 2, hz + 5, NavCell.Air); w.Set(hx, 0, hz + 3, World.Door); w.Set(hx, 1, hz + 3, World.Door); }
    (double, double) Spot() { int hx = 3 + 12 * rnd.Next(6), hz = 3 + 12 * rnd.Next(6); return rnd.Next(2) == 0 ? (hx + 1.5 + rnd.Next(5), hz + 1.5 + rnd.Next(5)) : (hx - 2.5, hz + rnd.Next(8) + .5); }
    var ms = new List<double>(); long explored = 0; int bad = 0;
    for (int i = 0; i < 120; i++) { var (a, c) = Spot(); var (g, h) = Spot(); var r = Go(w, a, 0, c, g, 0, h); if (i < 20) continue; ms.Add(r.Milliseconds); explored += r.Explored; if (r.Status != RouteStatus.Complete) bad++; }
    var shared = new NavMap(w, new NavAgent()); var planner = new Planner(); var warm = new List<double>(); double longest = 0; int differ = 0; rnd = new Random(3);
    for (int i = 0; i < 1000; i++)
    {
        var (a, c) = Spot(); var (g, h) = Spot(); var qq = new NavQuery { X = a, Y = 0, Z = c, GoalX = g, GoalY = 0, GoalZ = h };
        var r = planner.Find(shared, qq); if (i >= 100) warm.Add(r.Milliseconds); longest = Math.Max(longest, r.Milliseconds);
        if (i % 25 == 0 && Math.Abs(planner.Find(w, qq).Cost - r.Cost) > 1e-3) differ++;
    }
    warm.Sort(); Console.WriteLine($"town, shared map: average {warm.Average():0.000} ms, p95 {warm[(int)(warm.Count * .95)]:0.000}, worst {longest:0.0}, {shared.NodeCount} places known, steps worked out {shared.Worked}, looked up {shared.Reused}");
    Check("a shared map gives the same routes", differ == 0, $"{differ} differ");
    ms.Sort(); Console.WriteLine($"town: average {ms.Average():0.0} ms, p95 {ms[95]:0.0}, worst {ms[^1]:0.0}, {explored / 100} places, {bad} without a route");
    Check("finds every way in town", bad == 0);
}
Console.WriteLine($"{pass} passed, {fail} failed");
return fail == 0 ? 0 : 1;

class World : INavWorld
{
    public static readonly NavCell Full = new(new[] { new Box(0, 0, 0, 1, 1, 1) }, CellFlags.None, 0), Path = new(new[] { new Box(0, 0, 0, 1, .9375f, 1) }, CellFlags.None, 0),
        Road = new(new[] { new Box(0, 0, 0, 1, .9375f, 1) }, CellFlags.None, -.25f), HatchCell = new(null, CellFlags.None, 0, new[] { new Box(0, 0.8125f, 0, 1, 1, 1) }, true), StairEast = new(new[] { new Box(0, 0, 0, 1, .5f, 1), new Box(.5f, .5f, 0, 1, 1, 1) }, CellFlags.None, 0), Lava = new(null, CellFlags.Liquid | CellFlags.Forbidden, 0), Water = new(null, CellFlags.Liquid, 0), Fall = new(null, CellFlags.Liquid | CellFlags.Falling, 0),
        Ladder = new(new[] { new Box(.95f, 0, 0, 1, 1, 1) }, CellFlags.Climbable, 0), Door = new(new[] { new Box(0, 0, 0, 1, 1, .125f) }, CellFlags.None, 0, new[] { new Box(0, 0, 0, .125f, 1, 1) });
    readonly Dictionary<(int, int, int), NavCell> cells = new();
    public void Set(int x, int y, int z, NavCell c) => cells[(x, y, z)] = c;
    public void Fill(int x1, int y1, int z1, int x2, int y2, int z2, NavCell c) { for (int x = x1; x <= x2; x++) for (int y = y1; y <= y2; y++) for (int z = z1; z <= z2; z++) Set(x, y, z, c); }
    public NavCell Get(int x, int y, int z) => cells.TryGetValue((x, y, z), out var c) ? c : NavCell.Air;
    public float Extra(int x, int y, int z) => 0;
}
