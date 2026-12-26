using System.Reflection;
using Newtonsoft.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.Essentials;
using Vintagestory.GameContent;

namespace WwLab;

/// <summary>
/// Watches real Hearth &amp; Hold villages in a copy of a real world. Fake players (ProsperSara bodies) stand in each village, so
/// villagers spawn, are simulated and live their own routines; nothing here steers them. Hearth &amp; Hold teleports a villager
/// to its goal after repeated failures and counts that, which makes a good measure of pathfinding.
/// </summary>
public class VillageWatch
{
    class Seen
    {
        public Entity E; public object Task; public PropertyInfo State, Teleports; public FieldInfo Target; public WaypointsTraverser T; public string Name, Was = "", Town; public int Stuck, Tele; public long Since; public Vec3d From, Last, To; public double Moved;
        public Vec3d Pin; public long PinAt; public bool PinTold;
    }
    readonly ICoreServerAPI api; readonly (string name, int x, int z)[] towns; readonly string outFile; readonly StreamWriter log; int seconds; readonly Dictionary<long, Seen> seen = new();
    long begun, started; bool done; readonly List<(IServerPlayer who, Vec3d at)> watchers = new(); Dictionary<string, double> thr0; int walks, arrived, stuck, tele, changed, pins; double walkSec, walkDist, straight; readonly List<double> gaps = new(); long lastTick; readonly int maxDumps = 12; int dumps; readonly HashSet<string> dumped = new();
    readonly HashSet<string> people = new();
    const BindingFlags F = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    long Now => api.World.ElapsedMilliseconds;

    public VillageWatch(ICoreServerAPI api, string spec, string outFile)
    {
        this.api = api; this.outFile = outFile; log = new StreamWriter(outFile + ".events") { AutoFlush = true };
        towns = spec.Split(';').Select(s => { var p = s.Split(':', ','); return (p[0], int.Parse(p[1]), int.Parse(p[2])); }).ToArray();
        seconds = int.TryParse(Environment.GetEnvironmentVariable("WWLAB_SECONDS"), out int n) ? n : 240;
        if (Environment.GetEnvironmentVariable("WWLAB_BADMOD") != null) BadMod.Install(api);
        begun = Now; api.Event.RegisterGameTickListener(_ => { try { Tick(); } catch (Exception e) { done = true; api.Logger.Error("[wwlab] {0}", e); File.WriteAllText(outFile, "ERROR " + e); api.Server.ShutDown(); } }, 50);
    }
    void Say(string s) => log.WriteLine($"{(Now - started) / 1000.0,7:0.0} {s}");

    void Tick()
    {
        if (done) return;
        if (watchers.Count < towns.Length)
        {
            var on = api.World.AllOnlinePlayers.Cast<IServerPlayer>().Where(p => p.ConnectionState == EnumClientState.Playing && p.Entity != null).ToList();
            if (on.Count < towns.Length) { if (Now - begun > 120000) throw new Exception($"only {on.Count} watchers joined"); return; }
            for (int i = 0; i < towns.Length; i++)
            {
                var p = on[i]; p.WorldData.CurrentGameMode = EnumGameMode.Spectator; p.WorldData.FreeMove = true; p.WorldData.NoClip = true; p.BroadcastPlayerData(true);
                int y = api.WorldManager.GetSurfacePosY(towns[i].x, towns[i].z) is int s0 and > 20 ? s0 : 150; // 0 while the ground there is not loaded
                watchers.Add((p, new Vec3d(towns[i].x + .5, y + 2, towns[i].z + .5)));
            }
            if (float.TryParse(Environment.GetEnvironmentVariable("WWLAB_CLOCK"), out float mul) && mul > 1) api.World.Calendar.SetTimeSpeedModifier("wwlab", 60 * (mul - 1));
            started = Now; thr0 = Town.Threads(); lastTick = System.Diagnostics.Stopwatch.GetTimestamp();
        }
        if (Now > told) { told = Now + 20000; for (int i = 0; i < watchers.Count; i++) if (watchers[i].who.Entity is { } b) Say($"watcher {i} {watchers[i].who.ConnectionState} at {P(b.Pos.XYZ)}, meant for {towns[i].name} {watchers[i].at.X:0},{watchers[i].at.Z:0}, {seen.Values.Count(v => v.Town == towns[i].name)} people"); }
        long t = System.Diagnostics.Stopwatch.GetTimestamp(); gaps.Add(System.Diagnostics.Stopwatch.GetElapsedTime(lastTick, t).TotalMilliseconds); lastTick = t;
        if (!cleared && Now - started > 3000) { cleared = true; Clear(); }
        Nearest();
        if (!cold && seen.Count > 11 && Now - started > 20000 && Environment.GetEnvironmentVariable("WWLAB_COLD") != null) { cold = true; ColdCheck.Run(api, seen.Values.Select(v => v.E).OfType<EntityAgent>().ToList(), Say); }
        Trek(); Hike();
        for (int i = 0; i < (Hiking ? 0 : watchers.Count - (Legs == null ? 0 : 1)); i++)
        {
            var (who, at) = watchers[i]; var e = who.Entity; if (e == null) continue;
            // Stand among the people: they may live deep underground.
            var here = seen.Values.Where(s => s.Town == towns[i].name && s.E.Alive).ToList();
            if (here.Count > 2) at = new Vec3d(here.Average(s => s.E.Pos.X), here.Average(s => s.E.Pos.Y) + 1, here.Average(s => s.E.Pos.Z));
            if (e.Pos.XYZ.SquareDistanceTo(at) > 144) e.TeleportToDouble(at.X, at.Y, at.Z); else { e.Pos.Motion.Set(0, 0, 0); }
        }
        foreach (var e in api.World.LoadedEntities.Values)
            if (e.GetType().Name == "HHVillager" && !seen.ContainsKey(e.EntityId) && e.Alive && e.GetBehavior<EntityBehaviorTaskAI>() is { } ai)
            {
                var task = ai.TaskManager.AllTasks.FirstOrDefault(k => k.GetType().Name == "AiTaskHHRoutine"); if (task == null) continue;
                var near = towns.OrderBy(w => (w.x - e.Pos.X) * (w.x - e.Pos.X) + (w.z - e.Pos.Z) * (w.z - e.Pos.Z)).First();
                var s = new Seen { E = e, Task = task, T = ai.PathTraverser, State = task.GetType().GetProperty("State"), Teleports = task.GetType().GetProperty("TotalTeleports"), Target = task.GetType().GetField("_target", F), Town = near.name, Name = near.name + "/" + (e.GetName() ?? e.Code.Path), Since = Now, Last = e.Pos.XYZ, Pin = e.Pos.XYZ, PinAt = Now };
                seen[e.EntityId] = s; people.Add(s.Name); Say($"spawn {s.Name} {e.Code.Path} at {P(e.Pos.XYZ)} with {s.T.GetType().Name}");
            }
        foreach (var s in seen.Values) if (s.E.Alive) { Look(s); Spy(s); }
        Roam();
        if (Now - started > seconds * 1000L) Finish();
    }

    static string P(Vec3d v) => v == null ? "?" : $"{v.X:0.0},{v.Y:0.00},{v.Z:0.0}";
    Vec3d Goal(Seen s) { var r = s.Target.GetValue(s.Task); return r == null ? null : (Vec3d)r.GetType().GetProperty("WalkTo").GetValue(r); }
    string What(Seen s) { var r = s.Target.GetValue(s.Task); return r == null ? "" : r.GetType().GetProperty("Activity").GetValue(r)?.ToString(); }
    string Why(Seen s) => s.T.GetType().GetProperty("LastProblem")?.GetValue(s.T) as string ?? "";

    void Look(Seen s)
    {
        var pos = s.E.Pos.XYZ; string st = (string)s.State.GetValue(s.Task); int tp = (int)s.Teleports.GetValue(s.Task); string word = st.Split(',')[0]; int fails = int.Parse(st[(st.LastIndexOf('x') + 1)..]);
        double step = Math.Sqrt(pos.HorizontalSquareDistanceTo(s.Last)); if (step < 3) s.Moved += step;
        if (tp > s.Tele) { tele++; Say($"TELEPORT {s.Name} {What(s)} from {P(s.Last)} to {P(pos)}: '{Why(s)}'"); Dump(s, s.Last, Goal(s)); s.Tele = tp; s.Was = word; s.Stuck = fails; s.Last = pos; s.Pin = pos; s.PinAt = Now; return; }
        if (word == "walking" && s.Was != "walking") { walks++; s.Since = Now; s.From = pos; s.To = Goal(s)?.Clone(); s.Moved = 0; Say($"walk {s.Name} {What(s)} {P(pos)} -> {P(s.To)}"); }
        else if (word != "walking" && s.Was == "walking")
        {
            double sec = (Now - s.Since) / 1000.0, far = s.To == null ? 0 : Math.Sqrt(s.From.HorizontalSquareDistanceTo(s.To));
            if (word == "arrived") { arrived++; walkSec += sec; walkDist += s.Moved; straight += far; Say($"arrive {s.Name} after {sec:0.0}s, {s.Moved:0.0} blocks for {far:0.0} straight"); }
            else { stuck++; Say($"{word} {s.Name} {What(s)} at {P(pos)} -> {P(s.To)} after {sec:0.0}s: '{Why(s)}'"); Dump(s, pos, s.To); }
        }
        // Meant to be walking, but going nowhere.
        if (word != "walking" || pos.SquareDistanceTo(s.Pin) > 0.25) { s.Pin = pos; s.PinAt = Now; s.PinTold = false; }
        else if (!s.PinTold && Now - s.PinAt > 5000) { pins++; s.PinTold = true; Say($"PINNED {s.Name} {What(s)} at {P(pos)} -> {P(s.To)}, traverser active {s.T.Active}, tracked {s.E.IsTracked}, swimming {s.E.Swimming}, walk {(s.E as EntityAgent)?.Controls.WalkVector}, motion {s.E.Pos.Motion}, box {s.E.CollisionBox.XSize:0.00}x{s.E.CollisionBox.YSize:0.00}, mounted {(s.E as EntityAgent)?.MountedOn != null}, playing {string.Join("/", s.E.AnimManager.ActiveAnimationsByAnimCode.Keys)}, near {string.Join(" ", api.World.GetEntitiesAround(pos, 2, 2, o => o != s.E).Select(o => o.Code.Path + "@" + P(o.Pos.XYZ)))}, '{Why(s)}' {Route(s)}"); Dump(s, pos, s.To); }
        s.Was = word; s.Last = pos;
    }
    string Route(Seen s)
    {
        try
        {
            dynamic nav = s.T.GetType().GetField("Nav")?.GetValue(s.T); if (nav == null || nav.Route == null) return "no route"; int i = nav.NextPoint; var l = new List<string>(); int k = 0;
            foreach (var p in nav.Route.Points) { if (k >= i - 1 && k <= i + 2) l.Add($"{(k == i ? ">" : "")}{p.X:0.0},{p.Y:0.00},{p.Z:0.0} {p.Kind}{(p.Doors == null ? "" : " door")}"); k++; }
            return $"{nav.Route.Status} point {i}/{k - 1}: " + string.Join(" | ", l);
        }
        catch (Exception e) { return e.Message; }
    }

    /// <summary>Draws the ground round a place where someone failed, once per place, so the cause can be read off later.</summary>
    void Dump(Seen s, Vec3d at, Vec3d goal)
    {
        foreach (var (what, v) in new[] { ("HERE", at), ("GOAL", goal) })
        {
            if (v == null || dumps >= maxDumps * 2) continue;
            var p = v.AsBlockPos; if (what == "HERE") Snapshot(s, at, goal); if (!dumped.Add($"{p.X / 4},{p.Y / 3},{p.Z / 4}")) continue; dumps++;
            var ba = api.World.BlockAccessor; var names = new Dictionary<string, char>(); string pool = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
            var sb = new System.Text.StringBuilder($"  map {what} of {s.Name}: x {p.X - 7}..{p.X + 7} across, z {p.Z - 6}..{p.Z + 6} down, * = this place\n");
            for (int dy = 2; dy >= -2; dy--)
            {
                sb.Append($"   y {p.Y + dy}\n");
                for (int dz = -6; dz <= 6; dz++)
                {
                    sb.Append("    ");
                    for (int dx = -7; dx <= 7; dx++)
                    {
                        var q = new BlockPos(p.X + dx, p.Y + dy, p.Z + dz, 0); var bl = ba.GetBlock(q); var fl = ba.GetBlock(q, BlockLayersAccess.Fluid); char c = '.';
                        if (bl.Id != 0) { string n = bl.Code + Boxes(bl.GetCollisionBoxes(ba, q)); if (!names.TryGetValue(n, out c)) { c = names.Count < pool.Length ? pool[names.Count] : '?'; names[n] = c; } }
                        else if (fl.Id != 0) c = '~';
                        if (dx == 0 && dz == 0 && dy == 0 && c == '.') c = '*';
                        sb.Append(c);
                    }
                    sb.Append('\n');
                }
            }
            foreach (var kv in names) sb.Append($"    {kv.Value} {kv.Key}\n");
            log.WriteLine(sb.ToString());
        }
    }
    /// <summary>Saves the shape of the ground between two places, so that tests can replay the search without the game.</summary>
    int snaps; readonly HashSet<string> snapped = new();
    void Snapshot(Seen s, Vec3d at, Vec3d goal)
    {
        if (goal == null || snaps >= 40 || !snapped.Add($"{(int)at.X / 3},{(int)at.Z / 3},{(int)goal.X / 3},{(int)goal.Z / 3}")) return;
        const int side = 40, up = 24; var a = at.AsBlockPos; var g = goal.AsBlockPos;
        int x1 = Math.Min(a.X, g.X) - side, x2 = Math.Max(a.X, g.X) + side, z1 = Math.Min(a.Z, g.Z) - side, z2 = Math.Max(a.Z, g.Z) + side, y1 = Math.Min(a.Y, g.Y) - up, y2 = Math.Max(a.Y, g.Y) + up;
        if ((long)(x2 - x1) * (z2 - z1) * (y2 - y1) > 3_000_000) return;
        var ba = api.World.BlockAccessor; var names = new Dictionary<string, int>(); var box = s.E.CollisionBox; var q = new BlockPos(0); int run = 0, was = -1; var runs = new List<int>();
        for (int y = y1; y <= y2; y++) for (int z = z1; z <= z2; z++) for (int x = x1; x <= x2; x++)
        {
            q.Set(x, y, z); var bl = ba.GetBlock(q, BlockLayersAccess.Solid); var fl = ba.GetBlock(q, BlockLayersAccess.Fluid); string n = "";
            if (bl.Id != 0 || fl.Id != 0)
            {
                var ds = bl.GetCollisionBoxes(ba, q); if ((ds == null || ds.Length == 0) && fl.Id != 0 && !fl.IsLiquid()) ds = fl.GetCollisionBoxes(ba, q);
                n = $"{bl.Code}|{(fl.IsLiquid() ? fl.LiquidCode : "")}|{(bl.IsClimbable(q) ? "climb" : "")}|{(bl.CanStep ? "" : "nostep")}|{bl.WalkSpeedMultiplier}|" + (ds == null ? "" : string.Join(";", ds.Where(c => c != null).Select(c => FormattableString.Invariant($"{c.X1},{c.Y1},{c.Z1},{c.X2},{c.Y2},{c.Z2}"))));
            }
            if (!names.TryGetValue(n, out int id)) names[n] = id = names.Count;
            if (id == was) run++; else { if (run > 0) { runs.Add(was); runs.Add(run); } was = id; run = 1; }
        }
        runs.Add(was); runs.Add(run); snaps++;
        var step = (s.E.GetBehavior<EntityBehaviorControlledPhysics>())?.StepHeight ?? 0.6f;
        File.WriteAllText($"{outFile}.snap{snaps}.json", JsonConvert.SerializeObject(new { who = s.Name, why = Why(s), x = x1, y = y1, z = z1, sx = x2 - x1 + 1, sy = y2 - y1 + 1, sz = z2 - z1 + 1, from = new[] { at.X, at.Y, at.Z }, to = new[] { goal.X, goal.Y, goal.Z }, half = Math.Max(box.XSize, box.ZSize) / 2, height = box.YSize, step, climbs = s.E.Properties.CanClimb, names = names.Keys, runs }));
    }

    void Nearest() { if (Environment.GetEnvironmentVariable("WWLAB_NEAREST") != null && Now - started > 8000) NearestCheck.Tick(api, Now, rnd, rovers.Select(r => (r.E, r.Town)).ToList(), Place, Say); }

    // ---- WWLAB_TREK=x,y,z;x,y,z;...: the last companion starts at the first place and walks to the others, over ground that is not loaded yet ----
    static readonly Vec3d[] Legs = Environment.GetEnvironmentVariable("WWLAB_TREK")?.Split(';').Select(t => t.Split(',').Select(v => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray()).Select(v => new Vec3d(v[0], v[1], v[2])).ToArray();
    object body; bool fresh; int leg; long legAt, sayAt; int tries, falls; double legWay; Vec3d wasAt; string trekSum = "";
    // ---- WWLAB_SPY=x,z: writes down everything about anyone who walks within a block of that place ----
    static readonly double[] SpyAt = Environment.GetEnvironmentVariable("WWLAB_SPY")?.Split(',').Select(v => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
    int spied;
    void Spy(Seen s)
    {
        if (SpyAt == null || spied > 400 || !s.T.Active || Math.Abs(s.E.Pos.X - SpyAt[0]) > 1.2 || Math.Abs(s.E.Pos.Z - SpyAt[1]) > 1.2) return;
        if (s.E is not EntityAgent e) return; var p = e.Pos; if (spied == 0) Around(p.XYZ);
        if (spied++ % 40 == 0)
        {
            var box = e.CollisionBox.ToDouble().Translate(p.X, p.Y, p.Z); box.GrowBy(.05, .05, .05); var ba = api.World.BlockAccessor;
            for (int x = (int)p.X - 2; x <= (int)p.X + 1; x++) for (int y = (int)p.Y - 2; y <= (int)p.Y + 2; y++) for (int z = (int)p.Z - 2; z <= (int)p.Z + 1; z++)
            {
                var q = new BlockPos(x, y, z, 0); var bl = ba.GetBlock(q); foreach (var b in bl.GetCollisionBoxes(ba, q) ?? Array.Empty<Cuboidf>()) if (b.ToDouble().Translate(x, y, z).Intersects(box)) Say($"    touches {bl.Code} at {x},{y},{z}: {b.X1:0.##},{b.Y1:0.##},{b.Z1:0.##}-{b.X2:0.##},{b.Y2:0.##},{b.Z2:0.##}");
            }
        }
        var w = e.Controls.WalkVector; var nav = s.T.GetType().GetField("Nav")?.GetValue(s.T); 
        Say(FormattableString.Invariant($"spy {s.Name} {p.X:0.000},{p.Y:0.000},{p.Z:0.000} motion {p.Motion.X:0.0000},{p.Motion.Y:0.0000},{p.Motion.Z:0.0000} walk {w.X:0.0000},{w.Z:0.0000} ground {e.OnGround} hit {e.CollidedHorizontally} mounted {e.MountedOn != null} step {e.GetBehavior("controlledphysics")?.GetType().GetField("StepHeight")?.GetValue(e.GetBehavior("controlledphysics"))} point {Get(nav, "NextPoint")}"));
    }
    // ---- WWLAB_HIKE=1: every companion walks from one random place on the surface to the next, 40 to 110 blocks at a time ----
    static readonly bool Hiking = Environment.GetEnvironmentVariable("WWLAB_HIKE") != null;
    class Hiker { public IServerPlayer Who; public object Body; public Vec3d To, From; public long Since, Next; public int Tries, Ok, Bad, N; public bool Placed; public double Straight, Walked, Sec; public Vec3d Last; public readonly Queue<string> Trail = new(); }
    readonly List<Hiker> hikers = new();
    Vec3d Surface(double x, double z)
    {
        int bx = (int)x, bz = (int)z; if (api.WorldManager.GetSurfacePosY(bx, bz) is not int y || y < 20) return null;
        var ba = api.World.BlockAccessor; var q = new BlockPos(0); bool Full(int h) { q.Set(bx, h, bz); return ba.GetBlock(q).GetCollisionBoxes(ba, q) is { Length: > 0 }; } bool Wet(int h) { q.Set(bx, h, bz); return ba.GetBlock(q, BlockLayersAccess.Fluid).Id != 0; }
        for (int h = y + 2; h > y - 25; h--) { if (Wet(h)) return null; if (!Full(h)) continue; q.Set(bx, h, bz); if (ba.GetBlock(q).BlockMaterial is EnumBlockMaterial.Leaves or EnumBlockMaterial.Wood or EnumBlockMaterial.Plant) continue; return !Full(h + 1) && !Full(h + 2) ? new Vec3d(bx + .5, h + 1, bz + .5) : null; }
        return null;
    }
    void Hike()
    {
        if (!Hiking) return;
        if (hikers.Count == 0)
        {
            var all = ((System.Collections.IEnumerable)Get(api.ModLoader.Systems.First(m => m.GetType().Name == "SaraSystem"), "Instances")).Cast<object>().Select(o => Get(o, "Sara")).ToList();
            for (int i = 0; i < watchers.Count; i++)
            {
                var (who, at) = watchers[i]; var w = who.WorldData; w.CurrentGameMode = EnumGameMode.Creative; w.FreeMove = false; w.NoClip = false; who.BroadcastPlayerData(true);
                api.Permissions.GrantPrivilege(who.PlayerUID, "useblockseverywhere", true); who.Entity.TeleportToDouble(at.X, at.Y, at.Z);
                hikers.Add(new Hiker { Who = who, Body = Get(all.First(c => ReferenceEquals(Get(c, "Entity"), who.Entity)), "Body"), Next = Now + 20000 });
            }
        }
        foreach (var h in hikers)
        {
            var e = h.Who.Entity; if (e == null || Now < h.Next) continue; var here = e.Pos.XYZ;
            if (!h.Placed)
            {
                // The ground was not loaded at the start; now it is.
                var on = Enumerable.Range(0, 40).Select(_ => Surface(here.X + rnd.Next(-15, 16), here.Z + rnd.Next(-15, 16))).FirstOrDefault(v => v != null); if (on != null) { e.TeleportToDouble(on.X, on.Y, on.Z); h.Placed = true; } h.Next = Now + 3000; continue;
            }
            if (h.To == null)
            {
                double a = rnd.NextDouble() * Math.PI * 2, far = 40 + rnd.Next(70); var to = Surface(here.X + Math.Cos(a) * far, here.Z + Math.Sin(a) * far); if (to == null) continue;
                h.To = to; h.From = here; h.Since = Now; h.Tries = 0; h.Last = here; h.N++; h.Trail.Clear(); h.Next = Now + 100; h.Body.GetType().GetMethod("GoTo").Invoke(h.Body, new object[] { to, false }); continue;
            }
            h.Walked += here.DistanceTo(h.Last); h.Last = here;
            h.Trail.Enqueue(FormattableString.Invariant($"{here.X:0.00},{here.Y:0.00},{here.Z:0.00}{(e.OnGround ? "G" : "")}{(e.FeetInLiquid ? "W" : "")}{(e.Swimming ? "S" : "")}{(e.CollidedHorizontally ? "C" : "")}{(e.Controls.Jump ? "j" : "")}{(e.Controls.Forward ? "f" : "")}{(e.Controls.Sprint ? "s" : "")}{(e.Controls.Sneak ? "d" : "")}")); if (h.Trail.Count > 50) h.Trail.Dequeue();
            bool idle = Get(h.Body, "Mode").ToString() == "Idle"; if (!idle && Now - h.Since < 120000) continue;
            double sec = (Now - h.Since) / 1000.0;
            if (here.DistanceTo(h.To) < 2.5) { h.Ok++; h.Straight += h.From.DistanceTo(h.To); h.Sec += sec; }
            else
            {
                h.Bad++; var why = Get(h.Body, "navigationFailure") ?? Newtonsoft.Json.Linq.JObject.FromObject(h.Body.GetType().GetMethod("Debug").Invoke(h.Body, null))["navigationFailure"];
                Say($"hike MISSED {P(h.From)} -> {P(h.To)}, stopped at {P(here)} after {sec:0}s: {(idle ? why : "took over two minutes")}"); if (h.Bad < 9) { Say("  trail " + string.Join(" | ", h.Trail)); Around(here); }
                if (h.Bad < 25) Say($"hike JUDGED {P(h.To)}: from the start {Judge.Ask(api, e, h.From, h.To)}; from where it stopped {Judge.Ask(api, e, here, h.To)}");
            }
            if (!e.Alive) { Say("hike DIED at " + P(here)); }
            h.To = null; h.Next = Now + 500;
        }
    }
    string Hikes() => hikers.Count == 0 ? "" : $" HIKES: {hikers.Sum(h => h.Ok)} of {hikers.Sum(h => h.Ok + h.Bad)}, {hikers.Sum(h => h.Straight) / Math.Max(1, hikers.Sum(h => h.Sec)):0.00} blocks/s towards the goal;";
    readonly Queue<string> trail = new();
    void Around(Vec3d v)
    {
        var ba = api.World.BlockAccessor; var o = v.AsBlockPos;
        for (int y = o.Y + 2; y >= o.Y - 2; y--)
            for (int z = o.Z - 4; z <= o.Z + 4; z++)
                Say($"  y {y} z {z}: " + string.Join(" ", Enumerable.Range(o.X - 4, 9).Select(x => { var q = new BlockPos(x, y, z, 0); var b = ba.GetBlock(q, BlockLayersAccess.SolidBlocks); var f = ba.GetBlock(q, BlockLayersAccess.Fluid); return (b.Id == 0 ? "." : b.Code.Path) + (f.Id == 0 ? "" : "~" + f.Code.Path); })));
    }
    static object Get(object o, string n) => o == null ? null : o.GetType().GetProperty(n)?.GetValue(o) ?? o.GetType().GetField(n)?.GetValue(o);
    void Trek()
    {
        if (Legs == null || leg >= Legs.Length) return;
        var e = watchers[^1].who.Entity;
        if (body == null)
        {
            var one = ((System.Collections.IEnumerable)Get(api.ModLoader.Systems.First(m => m.GetType().Name == "SaraSystem"), "Instances")).Cast<object>().Select(o => Get(o, "Sara")).First(c => ReferenceEquals(Get(c, "Entity"), e));
            body = Get(one, "Body"); var w = e.Player.WorldData; w.CurrentGameMode = EnumGameMode.Creative; w.FreeMove = false; w.NoClip = false; ((IServerPlayer)e.Player).BroadcastPlayerData(true);
            if (Environment.GetEnvironmentVariable("WWLAB_KEYS") != null) api.Permissions.GrantPrivilege(e.PlayerUID, "useblockseverywhere", true);
            Say("trek may use blocks everywhere: " + e.Player.HasPrivilege("useblockseverywhere"));
            e.TeleportToDouble(Legs[0].X, Legs[0].Y, Legs[0].Z); legAt = Now + 15000; wasAt = Legs[0].Clone(); return;
        }
        if (Now < legAt) return;
        var here = e.Pos.XYZ; double step = here.DistanceTo(wasAt); if (step > 12) { Say($"trek JUMPED {step:0} blocks to {P(here)}"); step = 0; } if (step > .3) { legWay += step; wasAt = here; }
        if (Now > sayAt) { sayAt = Now + 5000; Say($"trek at {P(here)}, {Get(body, "Mode")}, {(leg > 0 ? Legs[leg].DistanceTo(here) : 0):0} to go, walked {legWay:0}"); }
        trail.Enqueue(FormattableString.Invariant($"{here.X:0.00},{here.Y:0.00},{here.Z:0.00}{(e.OnGround ? "G" : "")}{(e.FeetInLiquid ? "W" : "")}{(e.Swimming ? "S" : "")}{(e.CollidedHorizontally ? "C" : "")}{(e.Controls.Jump ? "j" : "")}{(e.Controls.Forward ? "f" : "")}{(e.Controls.Sprint ? "s" : "")}")); if (trail.Count > 70) trail.Dequeue();
        bool idle = Get(body, "Mode").ToString() == "Idle"; if (!idle && Now - legAt < 400000) return;
        void Go() => body.GetType().GetMethod("GoTo").Invoke(body, new object[] { Legs[leg], false });
        if (leg == 0) { leg = 1; tries = 0; legWay = 0; legAt = Now; Go(); return; }
        if (fresh) { fresh = false; legAt = Now; Go(); return; }
        bool there = here.DistanceTo(Legs[leg]) < 3;
        if (!there && tries == 0) { Say("trek last seconds: " + string.Join(" | ", trail)); Around(here); }
        if (!there && tries < 6 && Now - legAt < 400000) { tries++; Say($"trek stopped at {P(here)} on the way to {P(Legs[leg])}: {Get(body, "navigationFailure") ?? Newtonsoft.Json.Linq.JObject.FromObject(body.GetType().GetMethod("Debug").Invoke(body, null))["navigationFailure"]}"); Go(); return; }
        string r = $" TREK {leg}: {(there ? "arrived" : "GAVE UP at " + P(here))}, {Legs[leg - 1].DistanceTo(Legs[leg]):0} blocks apart, walked {legWay:0} in {(Now - legAt) / 1000}s, {tries} restarts;"; trekSum += r; Say(r);
        if (!there) { e.TeleportToDouble(Legs[leg].X, Legs[leg].Y, Legs[leg].Z); wasAt = Legs[leg].Clone(); }
        leg++; tries = 0; legWay = 0; legAt = Now + (there ? 0 : 15000); fresh = !there; if (leg >= Legs.Length) { seconds = Math.Min(seconds, (int)((Now - started) / 1000) + 2); return; }
        if (there) Go();
    }

    bool cleared, cold; long told;
    /// <summary>WWLAB_CLEAR=x1,y1,z1,x2,y2,z2: takes an old ruin (planks, crates, wreckage) out of that box first, to see what difference it makes.</summary>
    void Clear()
    {
        var v = Environment.GetEnvironmentVariable("WWLAB_CLEAR")?.Split(',').Select(int.Parse).ToArray(); if (v == null) return;
        var ba = api.World.BlockAccessor; var gone = new Dictionary<string, int>(); var none = new List<string>();
        for (int x = v[0]; x <= v[3]; x++) for (int y = v[1]; y <= v[4]; y++) for (int z = v[2]; z <= v[5]; z++)
        {
            var q = new BlockPos(x, y, z, 0); string c = ba.GetBlock(q).Code.Path;
            if (new[] { "clutter", "crate", "metalpartpile", "statictranslocator-broken", "planks-aged", "plankslab-aged", "plankstairs-aged" }.Any(c.StartsWith)) { gone[c] = gone.GetValueOrDefault(c) + 1; ba.SetBlock(0, q); }
        }
        Say("cleared " + string.Join(", ", gone.Select(g => g.Value + " " + g.Key)));
    }

    // ---- WWLAB_ROAM=n: walkers sent to random places all over the real ground, indoors, outdoors and below ----
    class Rover { public EntityAgent E; public WaypointsTraverser T; public bool Busy; public long Next, From; public Vec3d Goal, Began; public Seen As; public int Town; }
    readonly List<Rover> rovers = new(); readonly Random rnd = new(int.TryParse(Environment.GetEnvironmentVariable("WWLAB_SEED"), out int seed) ? seed : 11); readonly Dictionary<string, int> ends = new(); int roamed, reached; double roamWay, roamSec; bool roaming;
    /// <summary>WWLAB_SHAFTS=x,y,z;x,y,z: the first village's walkers keep asking for these places, which nobody can reach.</summary>
    static readonly Vec3d[] Shafts = Environment.GetEnvironmentVariable("WWLAB_SHAFTS")?.Split(';').Select(t => t.Split(',').Select(v => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray()).Select(v => new Vec3d(v[0], v[1], v[2])).ToArray();
    void Roam()
    {
        if (!int.TryParse(Environment.GetEnvironmentVariable("WWLAB_ROAM"), out int n) || Now - started < 8000) return;
        if (!roaming)
        {
            roaming = true; var type = api.World.GetEntityType(new AssetLocation(Environment.GetEnvironmentVariable("WWLAB_ROAMER") ?? "wwlab:walker"));
            for (int i = 0; i < n; i++)
            {
                var at = Place(i % towns.Length, true); if (at == null) continue;
                var e = (EntityAgent)api.World.ClassRegistry.CreateEntity(type); e.Pos.SetPos(at); api.World.SpawnEntity(e);
                var ai = e.GetBehavior<EntityBehaviorTaskAI>(); ai.TaskManager.OnShouldExecuteTask += _ => false;
                rovers.Add(new Rover { E = e, T = ai.PathTraverser, Next = Now + rnd.Next(3000), Town = i % towns.Length, As = new Seen { E = e, T = ai.PathTraverser, Name = "rover" + i } });
            }
        }
        foreach (var r in rovers)
        {
            if (!r.E.Alive || r.Busy && Now - r.From < 120000 || Now < r.Next) continue;
            if (r.Busy) { End(r, "took over two minutes"); continue; }
            r.Goal = r.Town == 0 && Shafts != null ? Shafts[rnd.Next(Shafts.Length)].Clone() : Place(r.Town, rnd.Next(100) < 60); if (r.Goal == null) continue;
            r.Busy = true; r.From = Now; r.Began = r.E.Pos.XYZ;
            r.T.NavigateTo_Async(r.Goal, .03f, .9f, () => End(r, "arrived"), () => End(r, null), () => End(r, null), 4000, 1, EnumAICreatureType.Humanoid);
        }
    }
    void End(Rover r, string how)
    {
        if (!r.Busy) return;
        r.Busy = false; r.Next = Now + 300; roamed++; var at = r.E.Pos.XYZ; double gap = at.DistanceTo(r.Goal);
        if (how == "arrived" && gap < 2.2) { reached++; roamWay += Math.Sqrt(r.Began.HorizontalSquareDistanceTo(r.Goal)); roamSec += (Now - r.From) / 1000.0; ends["arrived"] = ends.GetValueOrDefault("arrived") + 1; return; }
        string why = how == "arrived" ? "stopped short" : how ?? Why(r.As), kind = System.Text.RegularExpressions.Regex.Replace(why, " near .*", ""); ends[kind] = ends.GetValueOrDefault(kind) + 1;
        bool odd = !kind.StartsWith("no way") && !kind.StartsWith("search limit") && !kind.StartsWith("reached the edge");
        Say($"rover {r.As.Name} {P(r.Began)} at {P(at)} -> {P(r.Goal)} after {(Now - r.From) / 1000.0:0.0}s: '{why}'"); if (odd) Dump(r.As, at, r.Goal);
    }
    /// <summary>A random place to stand near a village: on the surface, or anywhere there is a floor and headroom.</summary>
    Vec3d Place(int town, bool surface)
    {
        var ba = api.World.BlockAccessor; var c = watchers[town].at; var q = new BlockPos(0);
        bool Free(int x, int y, int z) { q.Set(x, y, z); var b = ba.GetBlock(q).GetCollisionBoxes(ba, q); return (b == null || b.Length == 0) && ba.GetBlock(q, BlockLayersAccess.Fluid).Id == 0; }
        bool Solid(int x, int y, int z) { q.Set(x, y, z); var b = ba.GetBlock(q).GetCollisionBoxes(ba, q); return b is { Length: 1 } && b[0].X1 <= 0 && b[0].X2 >= 1 && b[0].Z1 <= 0 && b[0].Z2 >= 1 && b[0].Y2 == 1; }
        for (int k = 0; k < 400; k++)
        {
            int x = (int)c.X + rnd.Next(-32, 33), z = (int)c.Z + rnd.Next(-32, 33), y = surface ? ba.GetRainMapHeightAt(x, z) + 1 : (int)c.Y + rnd.Next(-14, 12);
            if (Solid(x, y - 1, z) && Free(x, y, z) && Free(x, y + 1, z) && !ba.GetBlock(new BlockPos(x, y - 1, z, 0)).Code.Path.Contains("leaves")) return new Vec3d(x + .5, y, z + .5);
        }
        return null;
    }

    static string Boxes(Cuboidf[] b) => b == null || b.Length == 0 ? " passable" : b.Length == 1 && b[0].X1 <= 0 && b[0].Z1 <= 0 && b[0].X2 >= 1 && b[0].Z2 >= 1 && b[0].Y1 <= 0 ? $" h{b[0].Y2:0.###}" : " " + string.Join(";", b.Take(4).Select(c => $"{c.X1:0.##},{c.Y1:0.##},{c.Z1:0.##}-{c.X2:0.##},{c.Y2:0.##},{c.Z2:0.##}"));

    void Finish()
    {
        done = true; double el = (Now - started) / 1000.0; gaps.Sort();
        string byThread = string.Join(", ", Town.Threads().Select(k => (k.Key, v: (k.Value - thr0.GetValueOrDefault(k.Key)) / el * 100)).Where(k => k.v > 0.3).OrderByDescending(k => k.v).Take(12).Select(k => $"{k.Key} {k.v:0.0}%"));
        var per = towns.Select(w => $"{w.name}: {seen.Values.Where(s => s.Town == w.name).Select(s => s.Name).Distinct().Count()} people, {seen.Values.Where(s => s.Town == w.name).Sum(s => s.Tele)} teleports");
        string sum = $"{people.Count} villagers, {walks} walks: {arrived} arrived, {stuck} stuck, {tele} teleports, {pins} pinned 5s+. {walkDist:0} blocks walked for {straight:0} straight in {walkSec:0}s. tick gap median {gaps[gaps.Count / 2]:0.0} p99 {gaps[(int)(gaps.Count * .99)]:0.0} ms. {string.Join("; ", per)}. threads: {byThread}";
        if (Environment.GetEnvironmentVariable("WWLAB_NEAREST") != null) sum += NearestCheck.Sum();
        sum += trekSum + Hikes();
        if (roamed > 0) sum += $" ROVERS: {rovers.Count}, {reached} of {roamed} trips, {roamWay / Math.Max(1, roamSec):0.00} blocks/s; " + string.Join(", ", ends.OrderByDescending(e => e.Value).Select(e => e.Value + " " + e.Key));
        Say(sum);
        File.WriteAllText(outFile, JsonConvert.SerializeObject(new { mode = "", course = "villages", expect = "", ok = arrived, rounds = walks, detail = new[] { new Result { why = sum } } }) + "\n");
        log.Dispose(); api.Server.ShutDown();
    }
}
