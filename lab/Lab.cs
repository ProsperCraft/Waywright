using System.Text;
using Newtonsoft.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.Essentials;
using Vintagestory.GameContent;

namespace WwLab;

/// <summary>Builds obstacle courses in the air and walks an NPC through each one, driving the path traverser the way Hearth &amp; Hold's routine task does.</summary>
public class LabSystem : ModSystem
{
    ICoreServerAPI api;
    readonly List<Run> runs = new();
    int rounds; bool done;
    string outFile, mode, only, entityCode;
    long started;

    public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Server && Environment.GetEnvironmentVariable("WWLAB_OUT") != null;

    public override void StartServerSide(ICoreServerAPI sapi)
    {
        api = sapi;
        outFile = Environment.GetEnvironmentVariable("WWLAB_OUT");
        mode = Environment.GetEnvironmentVariable("WWLAB_MODE") ?? "vanilla";
        only = Environment.GetEnvironmentVariable("WWLAB_ONLY");
        entityCode = Environment.GetEnvironmentVariable("WWLAB_ENTITY") ?? "wwlab:walker";
        rounds = int.Parse(Environment.GetEnvironmentVariable("WWLAB_ROUNDS") ?? "3");
        var villages = Environment.GetEnvironmentVariable("WWLAB_VILLAGES");
        api.Event.ServerRunPhase(EnumServerRunPhase.RunGame, () => api.Event.RegisterCallback(_ => { if (villages != null) new VillageWatch(api, villages, outFile); else Prepare(); }, 2000));
    }

    void Prepare()
    {
        try
        {
            var spawn = api.World.DefaultSpawnPosition.AsBlockPos;
            int cx = spawn.X / 32 * 32 - 96, cz = spawn.Z / 32 * 32 - 96, y = 170;
            int left = 0;
            for (int x = cx / 32 - 1; x <= cx / 32 + 7; x++)
                for (int z = cz / 32 - 1; z <= cz / 32 + 7; z++)
                {
                    left++;
                    api.WorldManager.LoadChunkColumnPriority(x, z, new ChunkLoadOptions { KeepLoaded = true, OnLoaded = () => { if (--left == 0) api.Event.RegisterCallback(_ => Build(cx, y, cz), 500); } });
                }
        }
        catch (Exception e) { Fail(e); }
    }

    bool built;
    void Build(int cx, int y, int cz)
    {
        if (built) return;
        built = true;
        try
        {
            if (int.TryParse(Environment.GetEnvironmentVariable("WWLAB_TOWN"), out int people)) { new Town(api, new Builder(api, cx + 2, y, cz + 2), people, entityCode, outFile); return; }
            var courses = Courses.All().Where(c => only == null ? c.Name != "deep-dead-end" : only.Split(',').Contains(c.Name)).ToList();
            if (Environment.GetEnvironmentVariable("WWLAB_SARA") != null)
            {
                var solo = courses.Where(c => c.Trips.Count == 1 && c.Legs == null).ToList(); var spots = new List<Builder>();
                for (int i = 0; i < solo.Count; i++) { var b = new Builder(api, cx + i % 7 * 32 + 2, y, cz + i / 7 * 32 + 2); solo[i].Build(b); spots.Add(b); }
                new SaraRun(api, solo, spots, rounds, outFile); return;
            }
            // Every round gets its own copy of the course, so all rounds walk at the same time and none learns from another.
            for (int i = 0; i < courses.Count * rounds; i++)
            {
                var c = courses[i / rounds]; var b = new Builder(api, cx + i % 7 * 32 + 2, y, cz + i / 7 * 32 + 2);
                c.Build(b);
                runs.Add(new Run(api, c, b, entityCode));
            }
            api.Logger.Notification("[wwlab] built {0} courses, mode {1}", runs.Count, mode);
            started = api.World.ElapsedMilliseconds;
            api.Event.RegisterCallback(_ => { foreach (var r in runs) r.Begin(); api.Event.RegisterGameTickListener(Tick, 50); api.Event.RegisterGameTickListener(Physics, 1); }, 1500);
        }
        catch (Exception e) { Fail(e); }
    }

    void Fail(Exception e) { api.Logger.Error("[wwlab] " + e); File.WriteAllText(outFile, "ERROR " + e); api.Server.ShutDown(); }

    float acc;
    /// <summary>The engine skips NPC physics when no player is near (Entity.IsTracked == 0), so run the same step at the same rate here.</summary>
    void Physics(float dt)
    {
        acc = Math.Min(acc + dt, .4f);
        for (; acc >= 1 / 30f; acc -= 1 / 30f)
            foreach (var r in runs) foreach (var w in r.Walkers)
                if (w.E.IsTracked == 0) { w.Body.OnPhysicsTick(1 / 30f); w.Body.AfterPhysicsTick(1 / 30f); }
    }

    void Tick(float dt)
    {
        if (done) return;
        try
        {
            foreach (var r in runs) r.Tick();
            if (!runs.All(r => r.Done)) return;
            var sb = new StringBuilder();
            foreach (var g in runs.GroupBy(r => r.C.Name))
            {
                var res = g.SelectMany(r => r.Results).ToList();
                sb.AppendLine(JsonConvert.SerializeObject(new { mode, course = g.Key, expect = g.First().C.Reachable ? "reach" : "refuse", ok = res.Count(x => x.ok), rounds, detail = res }));
            }
            File.WriteAllText(outFile, sb.ToString());
            runs.Clear(); done = true;
            api.Server.ShutDown();
        }
        catch (Exception e) { Fail(e); }
    }
}

public class Result { public bool ok; public string why; public double sec; public int retries; public string end; public string note; }

public class Run
{
    public readonly Course C; public readonly List<Result> Results = new(); public bool Done;
    readonly ICoreServerAPI api; readonly Builder b; readonly string code;
    readonly List<Walker> walkers = new(); public List<Walker> Walkers => walkers;
    long t0;
    public Run(ICoreServerAPI api, Course c, Builder b, string code) { this.api = api; C = c; this.b = b; this.code = code; }

    public void Begin()
    {
        Done = false; t0 = api.World.ElapsedMilliseconds;
        C.Reset?.Invoke(b);
        foreach (var (s, g) in C.Trips) walkers.Add(new Walker(api, b, s, g, code, C.Speed) { Legs = C.Legs == null ? null : new Queue<Vec3d>(C.Legs.Select(l => b.At(l.X, l.Y, l.Z))) });
        if (C.Chase) walkers[1].Leader = walkers[0];
    }

    public void Tick()
    {
        if (Done) return;
        double sec = (api.World.ElapsedMilliseconds - t0) / 1000.0;
        foreach (var w in walkers) w.Tick();
        C.Watch?.Invoke(b, walkers[0].E);
        bool all = walkers.All(w => w.Outcome != null);
        if (!all && sec < C.Timeout) return;
        var bad = walkers.FirstOrDefault(w => w.Outcome != "reached");
        var w0 = bad ?? walkers[0];
        string note = C.Check?.Invoke(b);
        var end = w0.E.Pos;
        bool ok = C.Reachable ? bad == null && note == null
            : w0.Outcome == "gaveup" && note == null && (C.EndNear == null || end.XYZ.DistanceTo(b.At(C.EndNear.X, C.EndNear.Y, C.EndNear.Z)) < 2.5);
        Results.Add(new Result { ok = ok, why = w0.Outcome ?? "timeout", sec = Math.Round(sec, 1), retries = walkers.Sum(w => w.Retries), end = $"{end.X - b.X:0.00},{end.Y - b.Y:0.00},{end.Z - b.Z:0.00}", note = note ?? (w0.Why == "" ? null : w0.Why) });
        foreach (var w in walkers) w.E.Die(EnumDespawnReason.Removed);
        walkers.Clear(); Done = true;
    }
}

/// <summary>Same call pattern as AiTaskHHRoutine: async navigate, on stuck wait 2 s and retry, give up (teleport) after the fourth failure.</summary>
public class Walker
{
    public readonly EntityAgent E; public readonly EntityBehaviorControlledPhysics Body; public string Outcome, Why = ""; public int Retries;
    readonly ICoreServerAPI api; readonly Vec3d goal; readonly float speed; readonly WaypointsTraverser trav; readonly Builder b;
    long retryAt = -1, lastTrace; bool pathing;
    public Queue<Vec3d> Legs; public Walker Leader; Vec3d seen; bool lost;
    public Walker(ICoreServerAPI api, Builder b, Vec3d s, Vec3d g, string code, float speed)
    {
        this.api = api; this.b = b; this.speed = speed; goal = b.At(g.X, g.Y, g.Z);
        var type = api.World.GetEntityType(new AssetLocation(code)) ?? throw new Exception("no entity " + code);
        E = (EntityAgent)api.World.ClassRegistry.CreateEntity(type);
        E.Pos.SetPos(b.At(s.X, s.Y, s.Z)); E.Pos.Yaw = 0;
        E.AlwaysActive = true;
        api.World.SpawnEntity(E);
        E.State = EnumEntityState.Active;
        Body = E.GetBehavior<EntityBehaviorControlledPhysics>();
        var ai = E.GetBehavior<EntityBehaviorTaskAI>();
        ai.TaskManager.OnShouldExecuteTask += _ => false;
        trav = ai.PathTraverser;
        retryAt = api.World.ElapsedMilliseconds + 600;
    }
    public void Tick()
    {
        if (Outcome != null) return;
        E.State = EnumEntityState.Active;
        if (Environment.GetEnvironmentVariable("WWLAB_TRACE") != null && api.World.ElapsedMilliseconds - lastTrace > 250)
        {
            lastTrace = api.World.ElapsedMilliseconds; var c = E.Controls; var t = trav.CurrentTarget;
            api.Logger.Notification("[trace] {0:0.00},{1:0.00},{2:0.00} motion {3:0.0000},{4:0.0000},{5:0.0000} walk {6:0.0000},{7:0.0000},{8:0.0000} active={9} ground={10} colH={11} climb={12} step={13} state={14} yaw={15:0.00}", E.Pos.X - b.X, E.Pos.Y - b.Y, E.Pos.Z - b.Z, E.Pos.Motion.X, E.Pos.Motion.Y, E.Pos.Motion.Z, c.WalkVector.X, c.WalkVector.Y, c.WalkVector.Z, trav.Active, E.OnGround, E.CollidedHorizontally, c.IsClimbing, c.IsStepping, E.State, E.Pos.Yaw);
        }
        if (Leader != null) { Follow(); return; }
        if (E.Pos.Y < b.Y - 9) { Outcome = "fell"; trav.Stop(); return; }
        if (pathing || retryAt < 0 || api.World.ElapsedMilliseconds < retryAt) return;
        retryAt = -1; pathing = true;
        if (Legs is { Count: > 0 }) { NextLeg(); return; }
        if (!trav.NavigateTo_Async(goal, speed, 0.9f, Goal, Stuck, Stuck, 4000, 1, EnumAICreatureType.Humanoid) && retryAt < 0 && Outcome == null) Stuck();
    }
    void NextLeg() { if (Legs.Count > 0) trav.WalkTowards(Legs.Dequeue(), speed, .6f, NextLeg, Stuck); else trav.NavigateTo(goal, speed, .9f, Goal, Stuck); }

    /// <summary>The logic of AiTaskStayCloseToEntity, without its teleport.</summary>
    void Follow()
    {
        if (api.World.ElapsedMilliseconds < retryAt) return;
        var o = Leader.E.Pos;
        if (seen == null) { seen = o.XYZ; lost = false; if (Math.Sqrt(E.Pos.SquareDistanceTo(o.XYZ)) > 3 || Leader.Outcome == null) trav.NavigateTo_Async(o.XYZ, speed, .8f, () => { }, () => lost = true, () => lost = true, 1000, 1); }
        else if (trav.Ready)
        {
            if (seen.DistanceTo(o.XYZ) > 3) { seen = o.XYZ; trav.Retarget(); }
            trav.CurrentTarget.X = o.X; trav.CurrentTarget.Y = o.Y; trav.CurrentTarget.Z = o.Z;
            if (E.Pos.SquareDistanceTo(o.X, o.Y, o.Z) < 9) { trav.Stop(); seen = null; retryAt = api.World.ElapsedMilliseconds + 300; }
            else if (lost || !trav.Active) { if (lost) Retries++; seen = null; retryAt = api.World.ElapsedMilliseconds + 500; }
        }
        if (Leader.Outcome == null) doneAt = api.World.ElapsedMilliseconds + 6000;
        else if (E.Pos.SquareDistanceTo(o.X, o.Y, o.Z) < 9.5) Outcome = "reached";
        else if (api.World.ElapsedMilliseconds > doneAt) Outcome = "lost them";
    }
    long doneAt;
    void Goal()
    {
        pathing = false;
        double h = Math.Sqrt(E.Pos.XYZ.HorizontalSquareDistanceTo(goal)), v = Math.Abs(E.Pos.Y - goal.Y);
        Outcome = h < 1.6 && v < 1.3 ? "reached" : "falsegoal";
    }
    void Stuck()
    {
        pathing = false;
        Why = trav.GetType().GetProperty("LastProblem")?.GetValue(trav) as string ?? "";
        if (++Retries >= 4) { Outcome = "gaveup"; trav.Stop(); }
        else retryAt = api.World.ElapsedMilliseconds + 2000;
    }
}

/// <summary>Load test: many NPCs crossing a small town of houses with doors, always on their way somewhere. Reports trips, failures and server cost.</summary>
public class Town
{
    class Person { public EntityAgent E; public EntityBehaviorControlledPhysics Body; public WaypointsTraverser T; public bool Busy; public long Next, From; public Vec3d Goal, Began; }
    readonly ICoreServerAPI api; readonly Builder b; readonly List<Person> people = new(); readonly List<(int x, int z)> doors = new(); readonly string outFile;
    readonly Random rnd = new(7); readonly int seconds = int.TryParse(Environment.GetEnvironmentVariable("WWLAB_SECONDS"), out int sec) ? sec : 40; int trips, fails; readonly Dictionary<string, int> reasons = new(); long start, lastTick; TimeSpan cpu0; Dictionary<string,double> thr0; double ideal, secs; int timed; double acc; readonly List<double> gaps = new(); bool done;
    public Town(ICoreServerAPI api, Builder b, int n, string code, string outFile)
    {
        this.api = api; this.b = b; this.outFile = outFile;
        b.Floor(0, 0, 76, 76, "soil-medium-normal");
        for (int i = 0; i <= 76; i += 12) for (int j = 0; j <= 76; j++) { b.Set(i, -1, j, Builder.Path); b.Set(j, -1, i, Builder.Path); }
        for (int hx = 3; hx < 72; hx += 12) for (int hz = 3; hz < 72; hz += 12)
        {
            b.Fill(hx, 0, hz, hx + 6, 2, hz + 6, Builder.Rock); b.Fill(hx + 1, 0, hz + 1, hx + 5, 2, hz + 5, null); b.Fill(hx, 0, hz + 3, hx, 1, hz + 3, null);
            b.Door(hx, 0, hz + 3); doors.Add((hx, hz + 3));
        }
        api.Event.RegisterCallback(_ =>
        {
            var type = api.World.GetEntityType(new AssetLocation(code));
            for (int i = 0; i < n; i++)
            {
                var e = (EntityAgent)api.World.ClassRegistry.CreateEntity(type); e.Pos.SetPos(Spot(i % 2 == 0)); e.AlwaysActive = true; api.World.SpawnEntity(e);
                var ai = e.GetBehavior<EntityBehaviorTaskAI>(); ai.TaskManager.OnShouldExecuteTask += _ => false;
                people.Add(new Person { E = e, Body = e.GetBehavior<EntityBehaviorControlledPhysics>(), T = ai.PathTraverser, Next = api.World.ElapsedMilliseconds + rnd.Next(3000) });
            }
            thr0 = Threads(); start = api.World.ElapsedMilliseconds; cpu0 = System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime; lastTick = System.Diagnostics.Stopwatch.GetTimestamp();
            api.Event.RegisterGameTickListener(Tick, 1);
        }, 1500);
    }
    /// <summary>CPU seconds used so far, by thread name.</summary>
    public static Dictionary<string, double> Threads()
    {
        var r = new Dictionary<string, double>();
        foreach (var d in Directory.GetDirectories("/proc/self/task"))
            try { var t = File.ReadAllText(d + "/stat"); int e = t.LastIndexOf(')'); var f = t[(e + 2)..].Split(' '); string n = t[(t.IndexOf('(') + 1)..e]; if (n.StartsWith(".NET TP")) n = "pool"; r[n] = r.GetValueOrDefault(n) + (double.Parse(f[11]) + double.Parse(f[12])) / 100; } catch (IOException) { }
        return r;
    }
    /// <summary>Half the goals are inside houses behind a closed door, half are out on the streets.</summary>
    Vec3d Spot(bool inside) { int hx = 3 + 12 * rnd.Next(6), hz = 3 + 12 * rnd.Next(6); return inside ? b.At(hx + 1.5 + rnd.Next(5), 0, hz + 1.5 + rnd.Next(5)) : b.At(hx - 2.5, 0, hz + rnd.Next(8) + .5); }
    void Tick(float dt)
    {
        if (done) return;
        long now = api.World.ElapsedMilliseconds, t = System.Diagnostics.Stopwatch.GetTimestamp();
        gaps.Add(System.Diagnostics.Stopwatch.GetElapsedTime(lastTick, t).TotalMilliseconds); lastTick = t;
        acc = Math.Min(acc + dt, .4); int steps = 0; while (acc >= 1 / 30.0) { acc -= 1 / 30.0; steps++; }
        foreach (var p in people)
        {
            p.E.State = EnumEntityState.Active;
            if (p.E.IsTracked == 0) for (int i = 0; i < steps; i++) { p.Body.OnPhysicsTick(1 / 30f); p.Body.AfterPhysicsTick(1 / 30f); }
            if (p.Busy || now < p.Next) continue;
            p.Busy = true; p.Goal = Spot(rnd.Next(2) == 0); p.From = now; p.Began = p.E.Pos.XYZ;
            if (!p.T.NavigateTo_Async(p.Goal, .03f, .9f, () => End(p, true), () => End(p, false), () => End(p, false), 4000, 1, EnumAICreatureType.Humanoid) && p.Busy) End(p, false);
        }
        if (now - start < seconds * 1000) return;
        done = true; gaps.Sort();
        double cpu = (System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime - cpu0).TotalSeconds / ((now - start) / 1000.0) * 100;
        int open = doors.Count(d => b.DoorAt(d.x, 0, d.z).Opened); double el = (now - start) / 1000.0;
        string byThread = string.Join(", ", Threads().Select(k => (k.Key, v: (k.Value - thr0.GetValueOrDefault(k.Key)) / el * 100)).Where(k => k.v > 0.4).OrderByDescending(k => k.v).Take(9).Select(k => $"{k.Key} {k.v:0.0}%"));
        File.WriteAllText(outFile, JsonConvert.SerializeObject(new { mode = "", course = $"town-{people.Count}-npcs", expect = "", ok = trips, rounds = trips + fails, detail = new[] { new Result { why = $"cpu {cpu:0}% of a core, tick gap median {gaps[gaps.Count / 2]:0.0} p99 {gaps[(int)(gaps.Count * .99)]:0.0} max {gaps[^1]:0.0} ms, {open} doors open at the end; {ideal / Math.Max(1, secs):0.00} blocks/s towards the goal; threads: {byThread}; failures: {string.Join(", ", reasons.Select(r => r.Value + " " + r.Key))}" } } }) + "\n");
        api.Server.ShutDown();
    }
    void End(Person p, bool ok) { if (!p.Busy) return; p.Busy = false; if (ok && p.E.Pos.XYZ.HorizontalSquareDistanceTo(p.Goal) < 4) { trips++; double far = Math.Abs(p.Began.X - p.Goal.X) + Math.Abs(p.Began.Z - p.Goal.Z); if (far > 6) { ideal += far; secs += (api.World.ElapsedMilliseconds - p.From) / 1000.0; } } else { fails++; var why = ok ? "stopped short" : System.Text.RegularExpressions.Regex.Replace(p.T.GetType().GetProperty("LastProblem")?.GetValue(p.T) as string ?? "", "near .*", ""); reasons[why] = reasons.GetValueOrDefault(why) + 1; } p.Next = api.World.ElapsedMilliseconds + (ok ? 200 : 2000); }
}

/// <summary>Sends a ProsperSara companion (a real player body with player physics) through the courses, one after the other.</summary>
public class SaraRun
{
    readonly ICoreServerAPI api; readonly List<Course> courses; readonly List<Builder> spots; readonly int rounds; readonly string outFile;
    readonly Dictionary<string, List<Result>> results = new(); int at = -1; long t0; int phase; object client, body, pal; bool done; readonly long begun;
    public SaraRun(ICoreServerAPI api, List<Course> courses, List<Builder> spots, int rounds, string outFile)
    { this.api = api; this.courses = courses; this.spots = spots; this.rounds = rounds; this.outFile = outFile; begun = Now; if (!api.ModLoader.IsModEnabled("crawlanddive")) foreach (var c in courses.Where(c => c.NotForPlayers)) c.Reachable = false; foreach (var c in courses.Where(c => c.Leap || c.PlayersOnly)) c.Reachable = true; api.Event.RegisterGameTickListener(_ => Tick(), 20); }
    long Now => api.World.ElapsedMilliseconds;
    static object Get(object o, string n) => o == null ? null : (object)o.GetType().GetProperty(n)?.GetValue(o) ?? o.GetType().GetField(n)?.GetValue(o);
    EntityAgent E => (EntityAgent)Get(client, "Entity"); EntityAgent F => (EntityAgent)Get(pal, "Entity"); object PalBody => Get(pal, "Body");
    void Tick()
    {
        if (done || (client != null && (E == null || (pal != null && F == null)))) return; // shutting down
        try
        {
            if (client == null)
            {
                var all = ((System.Collections.IEnumerable)Get(api.ModLoader.Systems.First(m => m.GetType().Name == "SaraSystem"), "Instances")).Cast<object>().ToList();
                var c = all.Count == 0 ? null : Get(all[0], "Sara"); if (all.Count > 1) pal = Get(all[1], "Sara");
                if (new[] { c, all.Count > 1 ? pal : c }.All(x => Get(x, "State")?.ToString() == "Playing" && Get(x, "Entity") != null)) { client = c; body = Get(c, "Body"); t0 = Now + 1500; phase = 2; }
                else if (Now - begun > 60000) throw new Exception("companion never joined: " + Get(c, "State"));
                return;
            }
            if (Now < t0) return;
            if (phase == 2) { Next(); return; }
            var course = courses[at / rounds]; var b = spots[at / rounds]; var (s, g) = course.Trips[0];
            if (phase == 0)
            {
                var goal = b.At(g.X, g.Y, g.Z); body.GetType().GetMethod("GoTo").Invoke(body, new object[] { goal, false }); phase = 1; t0 = Now; started = Now;
                if (pal != null) PalBody.GetType().GetMethod("Follow").Invoke(PalBody, new object[] { ((EntityPlayer)E).PlayerUID, 2.5 });
                return;
            }
            course.Watch?.Invoke(b, E);
            if (Environment.GetEnvironmentVariable("WWLAB_TRACE") != null && Now - lastTrace > 200)
            { lastTrace = Now; var c = E.Controls; var p = E.Pos; api.Logger.Notification("[trace] {0} {1:0.00},{2:0.00},{3:0.00} motion {4:0.000},{5:0.000},{6:0.000} fwd={7} jump={8} sneak={9} climb={10} ground={11} colH={12} body={13}", course.Name, p.X - b.X, p.Y - b.Y, p.Z - b.Z, p.Motion.X, p.Motion.Y, p.Motion.Z, c.Forward, c.Jump, c.Sneak, c.IsClimbing, E.OnGround, E.CollidedHorizontally, JsonConvert.SerializeObject(body.GetType().GetMethod("Debug").Invoke(body, null))); }
            bool idle = Get(body, "Mode").ToString() == "Idle"; double sec = (Now - started) / 1000.0;
            if (!idle && sec < Math.Min(course.Timeout, 60) && E.Pos.Y > b.Y - 9 && E.Alive) return;
            // The one following gets eight more seconds to catch up.
            bool With() => Math.Sqrt(F.Pos.XYZ.HorizontalSquareDistanceTo(E.Pos.XYZ)) < 3.2 && Math.Abs(F.Pos.Y - E.Pos.Y) < 1.6;
            if (idleAt == 0) idleAt = Now;
            if (pal != null && !With() && Now - idleAt < 8000) return;
            if (pal != null && !settled) { settled = true; t0 = Now + 1500; return; } // time for doors to close behind them
            var end = b.At(g.X, g.Y, g.Z); double h = Math.Sqrt(E.Pos.XYZ.HorizontalSquareDistanceTo(end)), v = Math.Abs(E.Pos.Y - end.Y);
            bool there = h < 1.7 && v < 1.3; string note = course.Check?.Invoke(b); if (E.Attributes.GetInt("crawlanddive:dimMask") != 0) note = "still crawling";
            var dbg = Newtonsoft.Json.Linq.JObject.FromObject(body.GetType().GetMethod("Debug").Invoke(body, null)); string fail = (string)dbg["navigationFailure"];
            bool ok = idle && note == null && (course.Reachable ? there : !there && (course.EndNear == null || E.Pos.XYZ.DistanceTo(b.At(course.EndNear.X, course.EndNear.Y, course.EndNear.Z)) < 2.5));
            if (pal != null && !With()) { ok = false; note = $"follower left behind at {F.Pos.X - b.X:0.00},{F.Pos.Y - b.Y:0.00},{F.Pos.Z - b.Z:0.00}: " + JsonConvert.SerializeObject(PalBody.GetType().GetMethod("Debug").Invoke(PalBody, null)); }
            idleAt = 0; settled = false;
            if (!results.TryGetValue(course.Name, out var l)) results[course.Name] = l = new();
            l.Add(new Result { ok = ok, why = !idle ? "timeout" : there ? "reached" : "stopped", sec = Math.Round(sec, 1), end = $"{E.Pos.X - b.X:0.00},{E.Pos.Y - b.Y:0.00},{E.Pos.Z - b.Z:0.00}", note = note ?? fail });
            Next();
        }
        catch (Exception e) { done = true; api.Logger.Error("[wwlab] {0} at {1} phase {2} entity {3}: {4}", at, at < 0 ? "" : courses[Math.Min(at / rounds, courses.Count - 1)].Name, phase, E != null, e); File.WriteAllText(outFile, "ERROR " + e); api.Server.ShutDown(); }
    }
    long started, lastTrace, idleAt; bool settled;
    void Next()
    {
        body.GetType().GetMethod("Stop").Invoke(body, null);
        if (++at >= courses.Count * rounds)
        {
            done = true; File.WriteAllText(outFile, string.Concat(courses.Select(c => JsonConvert.SerializeObject(new { mode = "sara", course = c.Name, expect = c.Reachable ? "reach" : "refuse", ok = results[c.Name].Count(x => x.ok), rounds, detail = results[c.Name] }) + "\n")));
            api.Server.ShutDown(); return;
        }
        var b = spots[at / rounds]; var s = courses[at / rounds].Trips[0].Item1; courses[at / rounds].Reset?.Invoke(b);
        body.GetType().GetMethod("TeleportTo").Invoke(body, new object[] { b.At(s.X, s.Y + .02, s.Z) }); E.Pos.Motion.Set(0, 0, 0);
        if (pal != null) { PalBody.GetType().GetMethod("Stop").Invoke(PalBody, null); PalBody.GetType().GetMethod("TeleportTo").Invoke(PalBody, new object[] { b.At(s.X, s.Y + .02, s.Z) }); F.Pos.Motion.Set(0, 0, 0); }
        phase = 0; t0 = Now + 700;
    }
}
