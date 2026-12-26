using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Waywright;

/// <summary>WWLAB_NEAREST=1: asks which of ten random places is reached soonest, and checks the answer against ten single searches.</summary>
static class NearestCheck
{
    // Plain class fields only: the lab must also load on a server without Waywright.
    class Question { public EntityAgent who; public NavJob all; public NavJob[] one; }
    static Question asked; static int ok, bad, none; static long next; static double msAll, msOne;
    public static string Sum() => $" NEAREST: {ok} right, {bad} wrong, {none} none reachable, {msAll:0} ms against {msOne:0} ms one by one;";

    public static void Tick(ICoreServerAPI api, long now, Random rnd, List<(EntityAgent e, int town)> who, System.Func<int, bool, Vec3d> place, Action<string> say)
    {
        if (asked is { } q)
        {
            if (!q.all.Done || q.one.Any(o => !o.Done)) return;
            asked = null; var r = q.all.Route; msAll += r.Milliseconds; msOne += q.one.Sum(o => o.Route.Milliseconds);
            var able = q.one.Select((o, n) => (o.Route, n)).Where(o => o.Route.Status == RouteStatus.Complete).OrderBy(o => o.Route.Cost).ToList();
            if (able.Count == 0 && r.Goal < 0) none++;
            else if (able.Count > 0 && r.Goal >= 0 && q.one[r.Goal].Route.Cost <= able[0].Route.Cost * 1.06 + .5) ok++;
            else { bad++; say($"nearest: {q.who.EntityId} got {r.Goal} '{r.Reason}' cost {r.Cost:0.0}, single searches say " + string.Join(" ", able.Take(3).Select(o => $"{o.n}:{o.Route.Cost:0.0}"))); }
        }
        if (now < next || who.Count == 0) return;
        next = now + 1000; var v = who[rnd.Next(who.Count)]; if (!v.e.Alive || !v.e.OnGround) return;
        var goals = Enumerable.Range(0, 10).Select(_ => place(v.town, rnd.Next(100) < 60)).Where(g => g != null).ToArray(); if (goals.Length == 0) return;
        var ways = api.ModLoader.GetModSystem<WaywrightSystem>();
        asked = new Question { who = v.e, all = ways.FindNearest(v.e, goals), one = goals.Select(g => ways.FindRoute(v.e, g)).ToArray() };
    }
}

/// <summary>WWLAB_COLD=1: how long searches take over ground nobody has looked at yet, and how much of that goes into reading blocks.</summary>
static class ColdCheck
{
    class Timed : INavWorld
    {
        public GameWorld W; public long Reads, Ticks;
        public NavCell Get(int x, int y, int z) { long t = System.Diagnostics.Stopwatch.GetTimestamp(); var c = W.Get(x, y, z); Ticks += System.Diagnostics.Stopwatch.GetTimestamp() - t; Reads++; return c; }
        public bool HasExtra => W.HasExtra; public float Extra(int x, int y, int z) => W.Extra(x, y, z);
    }
    public static void Run(ICoreServerAPI api, List<EntityAgent> who, Action<string> say)
    {
        var profile = new NavProfile { Doors = DoorPolicy.Any }; var cfg = new WaywrightConfig(); var shared = new System.Collections.Concurrent.ConcurrentDictionary<int, NavCell>(); var planner = new Planner(); var rnd = new Random(3);
        for (int round = 0; round < 3; round++)
        {
            double ms = 0; long places = 0, reads = 0, ticks = 0; int n = 0;
            foreach (var e in who.Take(12))
                for (int k = 0; k < 4; k++)
                {
                    using var w = new GameWorld(api, new TroubleMap(), shared, cfg.AvoidBlocks, 0, EnumAICreatureType.Humanoid, true); w.Begin();
                    var t = new Timed { W = w }; var map = new NavMap(t, profile.AgentFor(e)); double a = k * Math.PI / 2; var p = e.Pos;
                    var r = planner.Find(map, new NavQuery { X = p.X, Y = p.Y, Z = p.Z, GoalX = p.X + 90 * Math.Cos(a), GoalY = p.Y - 30, GoalZ = p.Z + 90 * Math.Sin(a), Agent = profile.AgentFor(e), MaxNodes = 6000 });
                    ms += r.Milliseconds; places += r.Explored; reads += t.Reads; ticks += t.Ticks; n++;
                }
            double read = ticks * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            say($"cold {round}: {n} searches, {places} places in {ms:0} ms = {ms * 1000 / Math.Max(1, places):0.0} us each; {reads} blocks read in {read:0} ms = {read * 1000 / Math.Max(1, reads):0.00} us each, {(double)reads / Math.Max(1, places):0.0} per place");
        }
    }
}

/// <summary>WWLAB_BADMOD=1: another mod's cost function that throws now and then. Walks may fail; nobody may be left waiting.</summary>
static class BadMod
{
    static int calls;
    public static void Install(ICoreServerAPI api) => api.ModLoader.GetModSystem<WaywrightSystem>().AddCost(_ => Interlocked.Increment(ref calls) % 20000 == 0 ? throw (calls % 40000 == 0 ? new ArgumentException("bad mod") : new NullReferenceException("bad mod")) : 0f);
}

/// <summary>After a failed hike: is there any way at all? Looks a hundred times further than an NPC would.</summary>
static class Judge
{
    public static string Ask(ICoreServerAPI api, EntityAgent who, Vec3d from, Vec3d to)
    {
        var body = new NavProfile { MaxFall = 1.5 }.AgentFor(who); using var w = new GameWorld(api, new TroubleMap(), new(), new WaywrightConfig().AvoidBlocks, 0, EnumAICreatureType.Humanoid, true); w.Begin();
        var r = new Planner().Find(new NavMap(w, body), new NavQuery { X = from.X, Y = from.Y, Z = from.Z, GoalX = to.X, GoalY = to.Y, GoalZ = to.Z, Agent = body, MaxNodes = 600000 });
        double len = 0; for (int i = 1; i < r.Points.Count; i++) len += Math.Sqrt(Math.Pow(r.Points[i].X - r.Points[i - 1].X, 2) + Math.Pow(r.Points[i].Z - r.Points[i - 1].Z, 2));
        return $"{r.Status} '{r.Reason}' {len:0} blocks, {r.Explored} places, {r.Milliseconds:0} ms";
    }
}
