using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace Waywright;

public enum NavStatus
{
    Idle,
    /// <summary>A route is being worked out; stand still.</summary>
    Waiting,
    Walking,
    Arrived,
    /// <summary>Got as near as possible, or kept being blocked. See Problem.</summary>
    Stuck,
    /// <summary>There is no way to get any closer.</summary>
    NoRoute,
}

/// <summary>
/// Takes one body from place to place: plans, follows, opens and closes doors, makes room for others, and plans
/// again when blocked. Call Tick every game or physics tick and move the body as the Steering says. Main thread only.
/// </summary>
public sealed class Navigator
{
    readonly WaywrightSystem sys; readonly EntityAgent entity; readonly HashSet<DoorRef> passing = new(); static readonly List<EntityAgent> near12 = new(), near2 = new();
    Follower follow; NavJob job; Vec3d goal, fleeFrom, planned; double fleeDist, near, dodge, bestGap; int replans, nodes; long doorCheck, nextChase; Entity inFront;

    public readonly NavProfile Profile;
    public EnumAICreatureType Creature = EnumAICreatureType.Humanoid;
    /// <summary>The body's usual speed per tick; only used to judge how long being held up is normal.</summary>
    public float Speed = 0.03f;
    public bool Active { get; private set; }
    public bool Planning => job != null;
    public Route Route => follow?.Route;
    public int NextPoint => follow?.Next ?? 0;
    /// <summary>Why the last trip ended early, in plain words.</summary>
    public string Problem { get; private set; } = "";
    public event Action RouteFound;

    internal Navigator(WaywrightSystem sys, EntityAgent entity, NavProfile profile) { this.sys = sys; this.entity = entity; Profile = profile; }

    /// <summary>Head for a place. The vector is kept: move it and the route follows. Starting a new trip close to the old goal keeps walking meanwhile.</summary>
    public void Start(Vec3d goal, double arriveWithin = 0.9, int maxNodes = 0, bool shortLeg = false) => Start(goal, arriveWithin, maxNodes, shortLeg, 0);

    /// <summary>Get at least this far away from a place.</summary>
    public void Flee(Vec3d from, double distance, int maxNodes = 0) => Start(from.Clone(), 1, maxNodes, false, distance);

    void Start(Vec3d to, double arriveWithin, int maxNodes, bool shortLeg, double flee)
    {
        bool chase = Active && follow != null && goal != null && flee <= 0 && planned.SquareDistanceTo(to) < 100;
        if (!chase) Stop();
        Active = true; near = arriveWithin; fleeDist = flee; nodes = first = maxNodes > 0 ? maxNodes : Profile.MaxNodes;
        goal = flee > 0 ? null : to; fleeFrom = flee > 0 ? to : null; replans = 0; bestGap = double.MaxValue; Problem = "";
        if (shortLeg && !chase && sys.Straight(entity, Profile, to) is { } direct) { planned = to.Clone(); Begin(direct); }
        else Request();
    }

    /// <summary>Plan again soon, for a goal that has moved. Also picks an ended trip up again.</summary>
    public void Retarget()
    {
        if (goal == null && fleeFrom == null) return;
        if (!Active) { Active = true; replans = 0; bestGap = double.MaxValue; Request(); }
        else nextChase = Math.Min(nextChase, entity.World.ElapsedMilliseconds + 200);
    }

    public void Stop()
    {
        job?.Cancel(); job = null; follow = null; Active = false; dodge = 0; inFront = null;
        foreach (var d in passing) sys.Doors.Done(entity, d); passing.Clear();
        if (ducked) { headCheck = 0; Head(false); }
    }

    void Request()
    {
        job?.Cancel();
        var p = entity.Pos; var to = goal ?? fleeFrom; planned = to.Clone(); nextChase = entity.World.ElapsedMilliseconds + 400;
        var q = new NavQuery
        {
            X = p.X, Y = p.Y, Z = p.Z, GoalX = to.X, GoalY = LocalY(to), GoalZ = to.Z,
            Agent = Profile.AgentFor(entity), Reach = Math.Max(1.6, near), MaxNodes = nodes, FleeDistance = fleeDist, Crowd = Crowd(),
        };
        job = sys.Enqueue(new NavJob(q, p.Dimension, Creature, Profile.Doors, sys.DoorKey(entity, Profile)) { Wide = nodes > Profile.MaxNodes });
    }

    /// <summary>Callers mix plain heights with heights that include the dimension.</summary>
    static double LocalY(Vec3d v) => v.Y >= BlockPos.DimensionBoundary ? v.Y % BlockPos.DimensionBoundary : v.Y;

    /// <summary>People standing still nearby. Those on the move will be elsewhere by the time it matters.</summary>
    List<(double, double, double)> Crowd()
    {
        List<(double, double, double)> l = null; var p = entity.Pos;
        sys.People.Around(entity, 12, 4, near12);
        foreach (var e in near12)
        {
            var o = e.Pos; bool still = e.Controls.WalkVector.LengthSq() < 1e-8 || (o.X - p.X) * (o.X - p.X) + (o.Z - p.Z) * (o.Z - p.Z) < 1.7;
            if (still && (goal == null || o.HorizontalSquareDistanceTo(goal.X, goal.Z) > 2)) (l ??= new()).Add((o.X, o.Y, o.Z));
        }
        return l;
    }

    bool Near(Vec3d g) => entity.Pos.HorizontalSquareDistanceTo(g.X, g.Z) <= Math.Pow(Math.Max(1.5, near), 2) && Math.Abs(entity.Pos.Y - LocalY(g)) < 1.3;
    bool Moved() => planned.HorizontalSquareDistanceTo(goal) > 1 || Math.Abs(planned.Y - goal.Y) > 1.5;
    NavStatus End(NavStatus s, string problem = "") { Problem = problem; if (problem != "") sys.Trace(entity, this, follow?.Route, goal); Stop(); return s; }
    /// <summary>Drop this route and work out another. False when that has been tried often enough.</summary>
    bool Again(int limit) { if (++replans > limit) return false; follow = null; Request(); return true; }

    /// <summary>Not getting closer: the way round may start in the other direction, so look much further.</summary>
    bool Wider() { int before = nodes; nodes = Math.Min(nodes * 3, first * 9); return nodes > before; }
    int first; // the budget this trip began with
    /// <summary>Remembers a goal that even a full search could not reach. Smaller searches prove nothing.</summary>
    void GiveUp(Route r) { if (r is { Limit: true } && goal != null && r.Explored > Profile.MaxNodes) sys.Hopeless.Add(goal.X, LocalY(goal), goal.Z, entity.Pos.Dimension, sys.DoorKey(entity, Profile)); }

    /// <summary>Someone is in the way of a jump, in the air or where it lands: bumping into them means falling in.</summary>
    internal bool Taken(RoutePoint from, RoutePoint to)
    {
        double gx = to.X - from.X, gz = to.Z - from.Z, gap = Math.Sqrt(gx * gx + gz * gz); gx /= gap; gz /= gap;
        sys.People.Around(entity, 7, 3, near12);
        foreach (var e in near12)
        {
            double dx = e.Pos.X - from.X, dz = e.Pos.Z - from.Z, along = dx * gx + dz * gz;
            if (along > 0.3 && along < gap + 0.9 && Math.Abs(dx * gz - dz * gx) < 0.8 && e.Pos.Y > Math.Min(from.Y, to.Y) - 1.5) return true;
        }
        return false;
    }

    /// <summary>Back on the ground after a jump: a route asked for before or during it starts on the wrong side.</summary>
    internal void Landed() { if (job != null) Request(); }

    /// <summary>
    /// Mods put NPCs on chairs, stairs and beds, now and then with the head in a beam. Nobody can walk out of that, so someone
    /// who has not moved at all is set down on the first place of the route, which is right beside.
    /// </summary>
    void Unwedge(long now)
    {
        var p = entity.Pos; var to = follow.Route.Points[0]; double dx = p.X - stuckX, dz = p.Z - stuckZ;
        if (dx * dx + dz * dz > 0.25) { stuckAt = 0; return; }
        if (now - stuckAt < 700) return;
        stuckAt = 0; p.SetPos(to.X, to.Y, to.Z); p.Motion.Set(0, 0, 0);
    }
    long stuckAt; double stuckX, stuckZ;

    public NavStatus Tick(out Steering s)
    {
        s = default;
        if (!Active) return NavStatus.Idle;
        if (job is { Done: true }) { var r = job.Route; job = null; var got = Accept(r); if (got != NavStatus.Walking) return got; }
        if (follow == null) return NavStatus.Waiting;

        long now = entity.World.ElapsedMilliseconds; var p = entity.Pos;
        if (job == null && goal != null && now >= nextChase && Moved()) Request();
        if (stuckAt != 0) Unwedge(now);
        s = follow.Update(p.X, p.Y, p.Z, now);
        if (s.State != FollowState.Moving)
        {
            if (job != null) return NavStatus.Waiting; // a newer route is on its way
            if (goal != null && Moved()) { Request(); return NavStatus.Waiting; }
        }
        switch (s.State)
        {
            case FollowState.Arrived: return End(NavStatus.Arrived);
            case FollowState.EndOfPartial:
                // Standing right by a goal that cannot be entered is as good as it gets.
                if (goal != null && Near(goal)) return End(NavStatus.Arrived);
                if (follow.Route.More && goal != null)
                {
                    // A long trip in stages: fine for as long as every stage brings it closer.
                    double gap = Math.Sqrt(p.HorizontalSquareDistanceTo(goal.X, goal.Z));
                    if (gap < bestGap - 2) { bestGap = gap; replans = 0; }
                    else if (follow.Route.Limit) Wider();
                    if (Again(2)) return NavStatus.Waiting;
                }
                GiveUp(follow?.Route);
                return End(NavStatus.Stuck, follow?.Route.Reason ?? "no way to the goal");
            case FollowState.Blocked:
                var at = follow.Route.Points[Math.Min(follow.Next, follow.Route.Points.Count - 1)];
                // Someone in the way is not the ground's fault.
                if (inFront == null) sys.Trouble.Report(BodySim.Floor(at.X), BodySim.Floor(at.Y + .1), BodySim.Floor(at.Z), p.Dimension);
                return Again(3) ? NavStatus.Waiting : End(NavStatus.Stuck, $"kept being blocked near {at.X:0.0},{at.Y:0.0},{at.Z:0.0}");
        }
        if (s.Duck || ducked || (entity is EntityPlayer && DuckSoon)) Head(s.Duck || (entity is EntityPlayer && DuckSoon));
        if (now >= doorCheck)
        {
            doorCheck = now + 100;
            if (!HandleDoors(p.X, p.Z)) return Again(6) ? NavStatus.Waiting : End(NavStatus.Stuck, "a door would not open");
            LookAhead(s);
        }
        if (dodge != 0 && s.Kind == MoveKind.Walk)
        {
            double x = s.DirX - s.DirZ * dodge, z = s.DirZ + s.DirX * dodge, l = Math.Sqrt(x * x + z * z);
            if (l > 1e-6) { s.DirX = x / l; s.DirZ = z / l; }
        }
        return NavStatus.Walking;
    }

    bool ducked; long headCheck;
    /// <summary>The leg after this one needs the head down. Players take a moment to get there.</summary>
    internal bool DuckSoon => follow != null && follow.Next + 1 < follow.Route.Points.Count && follow.Route.Points[follow.Next + 1].Duck;
    /// <summary>Lowers the head by shrinking the collision box, and raises it again as soon as there is room.</summary>
    void Head(bool down)
    {
        bool player = entity is EntityPlayer; if (player && !Crawl.Available) return; // crouching is a key, see PlayerDriver
        var full = entity.OriginCollisionBox; if (full == null) return;
        if (down && player) { if (!ducked) { ducked = true; Crawl.Set(entity, true); } return; }
        if (down) { if (!ducked) { var a = Profile.AgentFor(entity); ducked = true; Shape((float)a.DuckHalf, full.Y2 - (float)a.Duck); } return; }
        long now = entity.World.ElapsedMilliseconds; if (now < headCheck) return;
        headCheck = now + 60;
        if (sys.HasHeadroom(entity, Profile) && player) { Crawl.Set(entity, false); ducked = false; }
        else if (sys.HasHeadroom(entity, Profile)) { entity.CollisionBox.Set(full.X1, full.Y1, full.Z1, full.X2, full.Y2, full.Z2); ducked = false; } else if (!Active) sys.Later(() => { if (ducked && !Active) Head(false); });
    }

    void Shape(float half, float top) => entity.CollisionBox.Set(-half, entity.OriginCollisionBox.Y1, -half, half, top, half);

    NavStatus Accept(Route r)
    {
        // Claims and locks can only be checked here on the main thread, so a route may turn out to use a door it may not.
        bool refused = false; int dim = entity.Pos.Dimension;
        foreach (var pt in r.Points)
            if (pt.Doors != null)
                foreach (var d in pt.Doors)
                    if (sys.Doors.IsOpen(d, dim) == false && !sys.Doors.MayUse(entity, d, dim, Profile.Doors)) { sys.Trouble.Deny(sys.DoorKey(entity, Profile), d, dim); refused = true; }
        if (refused && Again(12)) return NavStatus.Waiting;
        if (r.Status == RouteStatus.None || r.Points.Count == 0)
        {
            if (goal != null && Near(goal)) return End(NavStatus.Arrived);
            // Never give up before the largest search has had its turn, however many legs it took to get here.
            if (r.Limit && goal != null && (Wider() || Again(2))) { follow = null; if (job == null) Request(); return NavStatus.Waiting; }
            GiveUp(r); return End(NavStatus.NoRoute, r.Reason);
        }
        Begin(r); RouteFound?.Invoke();
        return Active ? NavStatus.Walking : NavStatus.Idle;
    }

    void Begin(Route r)
    {
        foreach (var d in passing) sys.Doors.Done(entity, d); passing.Clear();
        if (!r.Wedged || entity is EntityPlayer) stuckAt = 0;
        else if (stuckAt == 0) { stuckAt = entity.World.ElapsedMilliseconds; stuckX = entity.Pos.X; stuckZ = entity.Pos.Z; }
        // Stop short of the goal by the distance the caller allows, less whatever the route's end already falls short.
        var end = r.Points[^1]; double off = goal == null ? 0 : Math.Sqrt((end.X - goal.X) * (end.X - goal.X) + (end.Z - goal.Z) * (end.Z - goal.Z));
        follow = new Follower(r, Math.Max(0.15, near - off)) { Patience = (int)Math.Clamp(45 / Math.Max(Speed, .005f), 1500, 4500) };
    }

    /// <summary>Opens doors on the next few steps of the route and lets go of the ones behind. False when one will not open.</summary>
    bool HandleDoors(double x, double z)
    {
        var pts = follow.Route.Points; int dim = entity.Pos.Dimension;
        for (int i = follow.Next; i < Math.Min(pts.Count, follow.Next + 3); i++)
            if (pts[i].Doors != null)
                foreach (var d in pts[i].Doors)
                {
                    double dx = d.X + .5 - x, dz = d.Z + .5 - z;
                    if (dx * dx + dz * dz > 3.2) continue;
                    if (sys.Doors.Open(entity, d, dim, Profile.Doors)) { passing.Add(d); continue; }
                    sys.Trouble.Deny(sys.DoorKey(entity, Profile), d, dim, 60);
                    return false;
                }
        if (passing.Count > 0) passing.RemoveWhere(d =>
        {
            double dx = d.X + .5 - x, dz = d.Z + .5 - z;
            if (dx * dx + dz * dz <= 4 && Math.Abs(d.Y - LocalY(entity.Pos.XYZ)) < 3) return false;
            sys.Doors.Done(entity, d); return true;
        });
        return true;
    }

    /// <summary>Makes room for people ahead: around whichever side they are not on, to the right when meeting head on.</summary>
    void LookAhead(in Steering s)
    {
        inFront = null; dodge = 0; double best = 1.7, side = 0;
        if (s.DirX * s.DirX + s.DirZ * s.DirZ < 0.5) return;
        var p = entity.Pos; sys.People.Around(entity, 1.8, 1.2, near2);
        foreach (var o in near2)
        {
            double ox = o.Pos.X - p.X, oz = o.Pos.Z - p.Z, ahead = ox * s.DirX + oz * s.DirZ, lat = oz * s.DirX - ox * s.DirZ; // lat > 0: on the right
            if (ahead <= 0.05 || ahead > best || Math.Abs(lat) > 0.75) continue;
            best = ahead; side = lat; inFront = o;
        }
        if (inFront == null || s.Kind != MoveKind.Walk) return;
        double want = side > 0.25 ? -0.8 : 0.8;
        if (sys.CanSidestep(entity, Profile, s.DirX - s.DirZ * want, s.DirZ + s.DirX * want)) dodge = want;
        else if (sys.CanSidestep(entity, Profile, s.DirX + s.DirZ * want, s.DirZ - s.DirX * want)) dodge = -want;
    }
}
