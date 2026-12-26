using System.Collections.Concurrent;
using System.Reflection.Emit;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.API.Util;
using Vintagestory.Essentials;
using Vintagestory.GameContent;

namespace Waywright;

/// <summary>A route search waiting for, or finished by, a worker thread.</summary>
public sealed class NavJob
{
    public readonly NavQuery Query; internal readonly int Dim; internal readonly EnumAICreatureType Type; internal readonly DoorPolicy Doors; internal readonly string Key;
    internal volatile bool Cancelled; internal long Asked;
    /// <summary>Looks further than usual, after a normal search did not do. Comes last.</summary>
    internal bool Wide; volatile bool done; Route route;
    internal NavJob(NavQuery q, int dim, EnumAICreatureType type, DoorPolicy doors, string key) { Query = q; Dim = dim; Type = type; Doors = doors; Key = key; }
    public bool Done => done;
    public Route Route => done ? route : null;
    public void Cancel() => Cancelled = true;
    internal void Complete(Route r) { route = r; done = true; }
}

/// <summary>
/// Shared NPC pathfinding. Mods need no changes to benefit: matching entities get a SmartTraverser in place of the
/// game's traverser. Mods that want more can call this system directly; see the README.
/// </summary>
public class WaywrightSystem : ModSystem
{
    ICoreServerAPI api; Harmony harmony; static WaywrightSystem instance;
    /// <summary>Searches with a larger budget than this pause for others, so that nobody waits behind them.</summary>
    const int Pausing = 3000;
    /// <summary>What a search may use while another is paused for it. Most need far less; one that needs more has to wait its turn.</summary>
    const int Turn = 1200;
    BlockingCollection<NavJob> queue, deep; readonly List<Thread> threads = new(); readonly ConcurrentDictionary<int, NavCell> shared = new();
    readonly List<NavProfile> added = new(); List<System.Func<BlockPos, float>> costs = new();
    MapShelf mainMaps; readonly Planner mainPlanner = new(); bool follows;
    long searches, failures, partials; double totalMs, worstMs, longestWait; string before;
    public Neighbours People { get; private set; }

    public WaywrightConfig Config { get; private set; } = new();
    public GameDoors Doors { get; private set; }
    public TroubleMap Trouble { get; } = new();
    internal HopelessGoals Hopeless { get; } = new();

    public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Server;
    public override double ExecuteOrder() => 0.01;

    public override void StartServerSide(ICoreServerAPI sapi)
    {
        api = sapi; instance = this;
        try { Config = api.LoadModConfig<WaywrightConfig>("waywright.json") ?? new(); api.StoreModConfig(Config, "waywright.json"); }
        catch (Exception e) { api.Logger.Error("[waywright] waywright.json could not be read, using defaults: {0}", e.Message); Config = new(); }
        Crawl.Look(api); Doors = new GameDoors(api); queue = new BlockingCollection<NavJob>(); deep = new BlockingCollection<NavJob>();
        harmony = new Harmony("waywright"); People = new Neighbours(api);
        try { follows = ChangeFeed.Install(harmony); } catch (Exception e) { api.Logger.Error("[waywright] {0}", e); }
        if (!follows) api.Logger.Warning("[waywright] block changes cannot be followed in this game version; routes still work but take more effort to find.");
        mainMaps = Shelf();
        for (int i = 0; i < Math.Clamp(Config.WorkerThreads, 1, 8); i++)
        {
            var t = new Thread(Work) { IsBackground = true, Name = "waywright-" + i, Priority = ThreadPriority.BelowNormal };
            threads.Add(t); t.Start();
        }
        harmony.Patch(AccessTools.Method(typeof(EntityBehaviorTaskAI), nameof(EntityBehaviorTaskAI.Initialize)), transpiler: new HarmonyMethod(typeof(WaywrightSystem), nameof(SwapTraverser)));
        api.Event.RegisterGameTickListener(_ => Doors.Tick(), 250);
        api.Event.RegisterGameTickListener(_ => { Trouble.Sweep(); Hopeless.Sweep(); }, 10000);
        api.Event.ServerRunPhase(EnumServerRunPhase.Shutdown, () => Doors.CloseAll());
        Commands();
    }

    MapShelf Shelf() => new((dim, type, doors) => new GameWorld(api, Trouble, shared, Config.AvoidBlocks, dim, type, doors), follows ? ChangeFeed.Listen() : null);

    static IEnumerable<CodeInstruction> SwapTraverser(IEnumerable<CodeInstruction> code)
    {
        var ctor = AccessTools.Constructor(typeof(WaypointsTraverser), new[] { typeof(EntityAgent), typeof(EnumAICreatureType) }); int n = 0;
        foreach (var c in code)
        {
            if (c.opcode == OpCodes.Newobj && Equals(c.operand, ctor)) { c.opcode = OpCodes.Call; c.operand = AccessTools.Method(typeof(WaywrightSystem), nameof(Create)); n++; }
            yield return c;
        }
        if (n != 1) instance?.api.Logger.Error("[waywright] this game version sets up NPC movement differently; NPCs keep the game's own pathfinding.");
    }

    /// <summary>Called by the patched game code in place of "new WaypointsTraverser(...)".</summary>
    public static WaypointsTraverser Create(EntityAgent entity, EnumAICreatureType type)
    {
        try
        {
            var p = instance?.ProfileFor(entity, type);
            if (p is { Enabled: true } && entity.Properties.Habitat == EnumHabitat.Land) return new SmartTraverser(entity, type, instance, p);
        }
        catch (Exception e) { instance.api.Logger.Error("[waywright] {0} keeps the game's pathfinding: {1}", entity.Code, e); }
        return new WaypointsTraverser(entity, type);
    }

    NavProfile ProfileFor(EntityAgent e, EnumAICreatureType type)
    {
        foreach (var p in added.Concat(Config.Profiles)) if (WildcardUtil.Match(p.Match, e.Code.ToString())) return p;
        // Or the entity's own JSON says so: attributes: { waywright: { doors: "Unclaimed" } }
        var own = e.Properties.Attributes?["waywright"];
        if (own?.Exists == true) return fromJson.GetOrAdd(e.Code.ToString(), code => { var p = own.AsObject<NavProfile>() ?? new(); p.Match = code; return p; });
        return Config.AllHumanoidAi && type == EnumAICreatureType.Humanoid ? fallback : null;
    }
    // Nobody vouched for these, and a monster can have humanoid AI too: they never get to open doors.
    static readonly NavProfile fallback = new() { Match = "(any humanoid)", Doors = DoorPolicy.Never };
    readonly ConcurrentDictionary<string, NavProfile> fromJson = new();

    internal string DoorKey(EntityAgent e, NavProfile p) => e is EntityPlayer pl ? pl.PlayerUID : p.Match;

    // ---- For other mods ----

    /// <summary>Choose how your NPCs get around. Call during StartServerSide; it takes priority over the config file.</summary>
    public void Register(NavProfile profile) => added.Insert(0, profile);

    /// <summary>Make places more or less attractive. The function is called from worker threads: it must be fast and thread safe.</summary>
    public void AddCost(System.Func<BlockPos, float> cost) { costs = new(costs) { cost }; }

    /// <summary>For creatures you steer yourself. Creatures with AI tasks do not need this: they get one automatically.</summary>
    public Navigator NavigatorFor(EntityAgent entity, NavProfile profile = null) => new(this, entity, profile ?? ProfileFor(entity, EnumAICreatureType.Humanoid) ?? fallback);

    /// <summary>For companions with a player body: works the movement keys for you.</summary>
    public PlayerDriver DriverFor(EntityPlayer entity, NavProfile profile = null) => new(entity, NavigatorFor(entity, profile));

    /// <summary>Start a search on a worker thread. Poll Done, then read Route.</summary>
    public NavJob FindRoute(EntityAgent who, Vec3d goal, NavProfile profile = null, double reach = 1.6) => Enqueue(Job(who, goal, profile, reach));

    /// <summary>Start a search between two places for a body of the given shape, without anyone being there. Poll Done, then read Route.</summary>
    public NavJob FindRoute(Vec3d from, Vec3d goal, NavAgent body, int dimension = 0, DoorPolicy doors = DoorPolicy.Any, double reach = 1.6, int maxNodes = 6000)
        => Enqueue(new NavJob(new NavQuery { X = from.X, Y = from.Y, Z = from.Z, GoalX = goal.X, GoalY = goal.Y, GoalZ = goal.Z, Agent = body, Reach = reach, MaxNodes = maxNodes }, dimension, EnumAICreatureType.Humanoid, doors, ""));

    /// <summary>Search right now on the calling (main) thread. Keep it for short trips.</summary>
    public Route FindRouteNow(EntityAgent who, Vec3d goal, NavProfile profile = null, double reach = 1.6)
    { var j = Job(who, goal, profile, reach); Run(j, mainMaps, mainPlanner); return j.Route; }

    /// <summary>Which of these places is reached soonest? One search for all of them, on a worker thread. Poll Done; Route.Goal is the index, or -1 when none can be reached.</summary>
    public NavJob FindNearest(EntityAgent who, IEnumerable<Vec3d> goals, NavProfile profile = null, double reach = 1.6)
    { var j = Job(who, who.Pos.XYZ, profile, reach); j.Query.Goals = goals.Select(g => (g.X, g.Y % BlockPos.DimensionBoundary, g.Z)).ToArray(); return Enqueue(j); }

    internal static bool Tracing => trace;
    static readonly bool trace = Environment.GetEnvironmentVariable("WAYWRIGHT_TRACE") != null;
    /// <summary>With WAYWRIGHT_TRACE set, logs why a walk failed.</summary>
    internal void Trace(EntityAgent e, Navigator t, Route r, Vec3d goal)
    {
        if (!trace || r == null) return;
        api.Logger.Notification("[waywright] {0} {1} at {2:0.00},{3:0.00},{4:0.00} to {5}: {6} '{7}' '{8}', {9} places, {10}", e.Code, e.EntityId, e.Pos.X, e.Pos.Y, e.Pos.Z, goal, r.Status, r.Reason, t.Problem, r.Explored,
            string.Join(" ", r.Points.Select(p => $"({p.X:0.0},{p.Y:0.0},{p.Z:0.0}{(p.Doors == null ? "" : " door " + string.Join("/", p.Doors.Select(d => $"{d.X},{d.Y},{d.Z}")))})")));
    }

    NavMap MainMap(EntityAgent e, NavProfile profile) => mainMaps.For(e.Pos.Dimension, EnumAICreatureType.Humanoid, profile.Doors != DoorPolicy.Never, profile.AgentFor(e), costs);

    internal bool HasHeadroom(EntityAgent e, NavProfile profile) => !MainMap(e, profile).Sim.Blocked(e.Pos.X, e.Pos.Y + 0.02, e.Pos.Z);
    internal void Later(Action a) => api.Event.RegisterCallback(_ => a(), 250);

    /// <summary>Whether there is safe, level ground a step away in that direction.</summary>
    internal bool CanSidestep(EntityAgent e, NavProfile profile, double dx, double dz)
    {
        var p = e.Pos; double l = Math.Sqrt(dx * dx + dz * dz) / 0.7, x = p.X + dx / l, z = p.Z + dz / l; var sim = MainMap(e, profile).Sim;
        return sim.Walk(p.X, p.Y, p.Z, x, z, out var m) && !m.Door && Math.Abs(m.Feet - p.Y) < 0.6 && m.Kind == MoveKind.Walk && !sim.Ledge(x, m.Feet, z);
    }

    /// <summary>A ready-made route when the target can simply be walked to: no search, no waiting. Otherwise null.</summary>
    internal Route Straight(EntityAgent e, NavProfile profile, Vec3d to)
    {
        var p = e.Pos; double h2 = p.HorizontalSquareDistanceTo(to.X, to.Z);
        if (h2 > 144 || !e.OnGround) return null;
        var sim = MainMap(e, profile).Sim; double feet = sim.Stand(p.X, p.Y, p.Z, 0.3, 0.6);
        if (double.IsNaN(feet) || !sim.Walk(p.X, feet, p.Z, to.X, to.Z, out var m) || m.Door || m.Kind != MoveKind.Walk || Math.Abs(m.Feet - to.Y % BlockPos.DimensionBoundary) > 1.1) return null;
        // Heights along the way matter to the follower, so anything but level ground is left to the planner.
        if (Math.Abs(m.Feet - feet) > 0.3) return null;
        return new Route { Status = RouteStatus.Complete, Cost = m.Cost, Points = { new RoutePoint { X = p.X, Y = feet, Z = p.Z }, new RoutePoint { X = to.X, Y = m.Feet, Z = to.Z } } };
    }

    NavJob Job(EntityAgent who, Vec3d goal, NavProfile profile, double reach)
    {
        profile ??= ProfileFor(who, EnumAICreatureType.Humanoid) ?? fallback; var p = who.Pos;
        return new NavJob(new NavQuery { X = p.X, Y = p.Y, Z = p.Z, GoalX = goal.X, GoalY = goal.Y, GoalZ = goal.Z, Agent = profile.AgentFor(who), Reach = reach, MaxNodes = profile.MaxNodes },
            p.Dimension, EnumAICreatureType.Humanoid, profile.Doors, DoorKey(who, profile));
    }

    internal NavJob Enqueue(NavJob j) { var to = j.Wide ? deep : queue; j.Asked = System.Diagnostics.Stopwatch.GetTimestamp(); if (!to.IsAddingCompleted) to.Add(j); return j; }

    void Work()
    {
        var maps = Shelf(); Planner planner = new(), quick = new(); var both = new[] { queue, deep };
        bool Between()
        {
            bool any = false;
            for (int n = 0; n < 8 && queue.TryTake(out var j); n++) if (!j.Cancelled) { any = true; Run(j, maps, quick, true); }
            return any;
        }
        try
        {
            while (true)
            {
                BlockingCollection<NavJob>.TakeFromAny(both, out var j); // the first with anything in it
                if (j == null || j.Cancelled) continue;
                if (maps.Kept && j.Query.MaxNodes > Pausing) j.Query.Between = Between;
                Run(j, maps, planner);
            }
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or ObjectDisposedException) { } // closed: the server is stopping
        finally { maps.Dispose(); }
    }

    void Run(NavJob j, MapShelf maps, Planner planner, bool between = false)
    {
        Route r; double waited = System.Diagnostics.Stopwatch.GetElapsedTime(j.Asked).TotalMilliseconds;
        Route Try()
        {
            var map = maps.For(j.Dim, j.Type, j.Doors != DoorPolicy.Never, j.Query.Agent, costs, between);
            j.Query.DoorDenied = Trouble.AnyDenied ? d => Trouble.DoorDenied(j.Key, d.X, d.Y, d.Z, j.Dim) : null;
            var q = j.Query; int full = q.MaxNodes; bool doubtful = q.FleeDistance <= 0 && q.Goals == null && Hopeless.Has(q.GoalX, q.GoalY, q.GoalZ, j.Dim, j.Key);
            if (doubtful) q.MaxNodes = Math.Min(full, HopelessGoals.Budget); else if (between) q.MaxNodes = Math.Min(full, Turn);
            try
            {
                var route = planner.Find(map, q);
                if (doubtful) { if (route.Status == RouteStatus.Complete) Hopeless.Remove(q.GoalX, q.GoalY, q.GoalZ, j.Dim, j.Key); else { route.Limit = false; Interlocked.Increment(ref Hopeless.Spared); } }
                return route;
            }
            finally { q.MaxNodes = full; }
        }
        try
        {
            // The world can change under a background search, which now and then trips a lookup: start over with a clean map.
            try { r = Try(); }
            catch (Exception e) when (e is InvalidOperationException or NullReferenceException or IndexOutOfRangeException or KeyNotFoundException)
            {
                if (between) { deep.Add(j); return; } // not while another search is using the maps
                maps.Clear(); r = Try();
            }
        }
        catch (Exception e) { api.Logger.Error("[waywright] search failed: {0}", e); r = new Route { Reason = "error: " + e.Message }; }
        if (between && r.Limit && j.Query.MaxNodes > Turn) { deep.Add(j); return; }
        lock (shared) { searches++; if (!j.Wide) longestWait = Math.Max(longestWait, waited);
            if (trace && (waited > 60 || r.Milliseconds > 150)) api.Logger.Notification("[waywright] slow: {0} waited {1:0} ms, took {2:0.0} ms for {3} of {4} places, {5}{6}; before it: {7}", j.Key, waited, r.Milliseconds, r.Explored, j.Query.MaxNodes, r.Status, between ? ", in between" : "", before);
            before = $"{j.Key} {r.Milliseconds:0} ms {r.Explored} places"; totalMs += r.Milliseconds; worstMs = Math.Max(worstMs, r.Milliseconds); if (r.Status == RouteStatus.None) failures++; if (r.Status == RouteStatus.Partial) partials++; }
        j.Complete(r);
    }

    void Commands()
    {
        api.ChatCommands.Create("waywright").WithDescription("NPC pathfinding status").RequiresPrivilege(Privilege.controlserver)
            .BeginSubCommand("status").WithDescription("Search counts and timing").HandleWith(_ => TextCommandResult.Success(
                $"{api.World.LoadedEntities.Values.Count(e => e.GetBehavior<EntityBehaviorTaskAI>()?.PathTraverser is SmartTraverser)} NPCs using Waywright. {searches} searches, average {(searches == 0 ? 0 : totalMs / searches):0.0} ms, worst {worstMs:0} ms, longest wait {longestWait:0} ms, {partials} partial, {failures} without a route. {Trouble.Count} trouble spots, {Doors.OpenCount} doors held open."))
            .EndSubCommand()
            .BeginSubCommand("show").RequiresPlayer().WithDescription("Highlight the route of the nearest NPC").HandleWith(a =>
            {
                var pl = a.Caller.Player; var e = api.World.GetNearestEntity(pl.Entity.Pos.XYZ, 24, 12, x => x.GetBehavior<EntityBehaviorTaskAI>()?.PathTraverser is SmartTraverser);
                if (e == null) return TextCommandResult.Success("No NPC using Waywright within 24 blocks.");
                var t = (SmartTraverser)e.GetBehavior<EntityBehaviorTaskAI>().PathTraverser; var r = t.Nav.Route;
                api.World.HighlightBlocks(pl, 7714, r?.Points.Select(p => new BlockPos(BodySim.Floor(p.X), BodySim.Floor(p.Y + .1), BodySim.Floor(p.Z), e.Pos.Dimension)).ToList() ?? new());
                return TextCommandResult.Success(r == null ? $"{e.GetName()} is not walking. {t.LastProblem}" : $"{e.GetName()}: {r.Status}, point {t.Nav.NextPoint} of {r.Points.Count - 1}, {r.Explored} places checked in {r.Milliseconds:0.0} ms. {r.Reason}");
            }).EndSubCommand();
    }

    public override void Dispose()
    {
        if (searches > 0) api.Logger.Notification("[waywright] {0} searches, average {1:0.00} ms, worst {2:0.0} ms, {3} partial, {4} without a route, {5} cut short, longest wait {6:0} ms", searches, totalMs / searches, worstMs, partials, failures, Interlocked.Read(ref Hopeless.Spared), longestWait);
        harmony?.UnpatchAll("waywright"); queue?.CompleteAdding(); deep?.CompleteAdding();
        foreach (var t in threads) t.Join(2000);
        mainMaps?.Dispose(); ChangeFeed.Reset(); if (instance == this) instance = null;
    }
}
