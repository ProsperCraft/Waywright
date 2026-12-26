using Newtonsoft.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;
using Waywright;

namespace WaywrightRecorder;

public class RecorderConfig
{
    public bool Enabled = true;
    /// <summary>Nothing is recorded after this moment (server time). Empty: no end.</summary>
    public string StopAt = "";
    /// <summary>One file a day. Older files are deleted, and a day's file stops growing at the limit.</summary>
    public int KeepDays = 14, MegabytesPerDay = 20;
    /// <summary>Also record how the NPCs that use Waywright really walk.</summary>
    public bool Npcs = true;
    /// <summary>Also watch companions. For testing.</summary>
    public bool Companions = false;
}

/// <summary>
/// Where a person walked, there is a way. After every stretch on foot this asks Waywright for the same trip, for an NPC body
/// and for a player body. Only disagreements are written down in full: the piece of ground where they part, with its blocks.
/// NPCs are followed as well: how far they walked, how long they stood still on the way, and why a walk ended early.
/// People are a random number that changes every time they join. Nothing is changed in the world.
/// </summary>
public class RecorderSystem : ModSystem
{
    struct Step { public double X, Y, Z; public long T; public string Marks; }
    sealed class Walker { public int Id; public readonly List<Step> Trail = new(); public double Way; public Check Busy; public long LastMove; }
    sealed class Check { public string Body; public NavAgent Agent; public List<Step> Trail; public double Way; public NavJob Job; public List<(List<Step> part, double way, NavJob job)> Parts; public Check Then; public int Id; }

    ICoreServerAPI api; WaywrightSystem ways; RecorderConfig cfg; DateTime stop; StreamWriter file; readonly Dictionary<string, Walker> walkers = new(); long listener, written; int stretches, differ; readonly Random rnd = new();
    static readonly NavAgent Npc = new() { HalfWidth = .3, Height = 1.75, Step = 1.01, MaxFall = 3, Duck = .3 };
    static readonly NavAgent Person = new() { HalfWidth = .3, Height = 1.85, Step = .6, Jump = 1.2, MaxFall = 3.5, Leap = 2, Duck = .36, DucksNarrow = false };

    public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Server;
    public override double ExecuteOrder() => 1;

    public override void StartServerSide(ICoreServerAPI sapi)
    {
        api = sapi; ways = api.ModLoader.GetModSystem<WaywrightSystem>();
        cfg = api.LoadModConfig<RecorderConfig>("waywright-recorder.json"); if (cfg == null) api.StoreModConfig(cfg = new(), "waywright-recorder.json");
        stop = DateTime.MaxValue; bool readable = string.IsNullOrWhiteSpace(cfg.StopAt) || DateTime.TryParse(cfg.StopAt, out stop);
        if (!cfg.Enabled || !readable || stop <= DateTime.Now) { api.Logger.Notification("[recorder] not recording"); return; }
        Open();
        if (cfg.Npcs) npcListener = api.Event.RegisterGameTickListener(_ => { try { WatchNpcs(); } catch (Exception e) { api.Logger.Error("[recorder] stopped watching NPCs: {0}", e); StopNpcs(); } }, 500);
        listener = api.Event.RegisterGameTickListener(_ => { try { Tick(); } catch (Exception e) { api.Logger.Error("[recorder] stopped: {0}", e); Stop(); } }, 100);
        // Someone who digs or builds makes a way of their own.
        api.Event.DidBreakBlock += (p, _, _) => Forget(p); api.Event.DidPlaceBlock += (p, _, _, _) => Forget(p); api.Event.PlayerDisconnect += Leave;
        api.Logger.Notification("[recorder] recording {0}", stop == DateTime.MaxValue ? "without an end date" : "until " + stop);
    }

    DateTime day; long npcListener;
    void Open()
    {
        file?.Dispose(); file = null; day = DateTime.Today; seen.Clear();
        string dir = Path.Combine(GamePaths.DataPath, "ModData", "waywright-recorder"); Directory.CreateDirectory(dir);
        foreach (var old in Directory.GetFiles(dir, "walks-*.jsonl")) if (File.GetLastWriteTime(old) < DateTime.Now.AddDays(-Math.Max(1, cfg.KeepDays))) try { File.Delete(old); } catch (IOException) { }
        string name = Path.Combine(dir, $"walks-{day:yyyyMMdd}.jsonl"); written = File.Exists(name) ? new FileInfo(name).Length : 0;
        file = new StreamWriter(name, true) { AutoFlush = true };
    }

    sealed class Npc_ { public SmartTraverser Way; public EntityAgent Body; public List<Step> Trail; public double Walked, Still, Waiting, Run; public long Began, Last; }
    readonly Dictionary<long, Npc_> npcs = new(); readonly HashSet<string> seen = new(); long looked;
    void StopNpcs() { if (npcListener != 0) api.Event.UnregisterGameTickListener(npcListener); npcListener = 0; npcs.Clear(); }

    void WatchNpcs()
    {
        if (file == null) return;
        long now = api.World.ElapsedMilliseconds;
        if (looked == 0 || now - looked > 5000)
        {
            looked = now;
            foreach (var e in api.World.LoadedEntities.Values) if (e is EntityAgent a && e is not EntityPlayer && !npcs.ContainsKey(e.EntityId) && e.GetBehavior<EntityBehaviorTaskAI>()?.PathTraverser is SmartTraverser t) npcs[e.EntityId] = new Npc_ { Way = t, Body = a };
            foreach (var id in npcs.Keys.Where(id => !api.World.LoadedEntities.ContainsKey(id)).ToList()) npcs.Remove(id);
        }
        foreach (var n in npcs.Values)
        {
            if (!n.Way.Active || !n.Body.Alive) { if (n.Trail != null) EndWalk(n, now); continue; }
            var at = n.Body.Pos; var s = new Step { X = at.X, Y = at.Y, Z = at.Z, T = now, Marks = (n.Body.OnGround ? "g" : "") + (n.Body.FeetInLiquid ? "w" : "") + (n.Body.Controls.IsClimbing ? "c" : "") };
            if (n.Trail == null) { n.Trail = new() { s }; n.Walked = n.Still = n.Waiting = n.Run = 0; n.Began = n.Last = now; continue; }
            double d = V(n.Trail[^1]).DistanceTo(V(s)), secs = (now - n.Last) / 1000.0; n.Last = now;
            if (d > 8) { n.Trail = null; continue; } // moved by something else
            if (d >= .15) { n.Walked += d; n.Trail.Add(s); n.Run = 0; }
            else if (n.Way.Nav.Planning && n.Way.Nav.Route == null) n.Waiting += secs;
            else { n.Still += secs; n.Run = Math.Max(n.Run, 0) + secs; }
            if (now - n.Began > 60000) EndWalk(n, now);
        }
    }

    void EndWalk(Npc_ n, long now)
    {
        var t = n.Trail; n.Trail = null; string problem = n.Way.Active ? "" : n.Way.LastProblem ?? ""; if (n.Walked < 2 && n.Still < 2 && problem == "") return;
        double straight = V(t[0]).DistanceTo(V(t[^1]));
        Write(new { npc = n.Body.Code.Path, walked = Math.Round(n.Walked, 1), straight = Math.Round(straight, 1), seconds = Math.Round((now - n.Began) / 1000.0, 1), still = Math.Round(n.Still, 1), waiting = Math.Round(n.Waiting, 1), problem });
        // The ground where one stood for long or gave up, once a day for every place.
        if (n.Run < 3 && n.Still < 5 && problem == "") return;
        var end = t[^1]; if (!seen.Add($"{(int)end.X / 3},{(int)end.Y / 3},{(int)end.Z / 3}")) return;
        var part = t.Skip(Math.Max(0, t.Count - 10)).ToList(); var goal = n.Way.CurrentTarget;
        Write(new { npcplace = n.Body.Code.Path, problem, still = Math.Round(n.Still, 1), goal = goal == null ? "" : FormattableString.Invariant($"{goal.X:0.0},{goal.Y:0.0},{goal.Z:0.0}"), trail = part.Select(P), blocks = Blocks(part) });
    }

    void Forget(IServerPlayer p) { if (p != null && walkers.TryGetValue(p.PlayerUID, out var w)) { w.Trail.Clear(); w.Way = 0; } }
    void Leave(IServerPlayer p) { if (p?.PlayerUID != null) walkers.Remove(p.PlayerUID); }
    void Stop()
    {
        if (listener != 0) api.Event.UnregisterGameTickListener(listener); listener = 0; walkers.Clear(); StopNpcs();
        if (file != null) { Write(new { end = true, stretches, differ }); file.Dispose(); file = null; }
    }
    void Write(object o) { if (file == null || written > cfg.MegabytesPerDay * 1_000_000L) return; string s = JsonConvert.SerializeObject(o); written += s.Length; file.WriteLine(s); }
    public override void Dispose() => Stop();

    void Tick()
    {
        if (DateTime.Now >= stop) { api.Logger.Notification("[recorder] done: {0} stretches, {1} differ", stretches, differ); Stop(); return; }
        if (DateTime.Today != day) Open();
        foreach (var pl in api.World.AllOnlinePlayers)
        {
            if (pl is not IServerPlayer { ConnectionState: EnumClientState.Playing, Entity: { } e } p || (!cfg.Companions && p.PlayerUID.Contains("companionUid", StringComparison.OrdinalIgnoreCase))) continue;
            if (!walkers.TryGetValue(p.PlayerUID, out var w)) walkers[p.PlayerUID] = w = new Walker { Id = rnd.Next(1, int.MaxValue) };
            if (w.Busy != null) Follow(w);
            Look(w, p, e);
        }
    }

    void Look(Walker w, IServerPlayer p, EntityPlayer e)
    {
        var mode = p.WorldData.CurrentGameMode; bool flying = p.WorldData.FreeMove || p.WorldData.NoClip || e.Controls.IsFlying || e.Controls.Gliding;
        if (!e.Alive || e.MountedOn != null || flying || mode == EnumGameMode.Spectator || (mode == EnumGameMode.Creative && !cfg.Companions)) { w.Trail.Clear(); w.Way = 0; return; }
        var at = e.Pos; long now = api.World.ElapsedMilliseconds;
        if (w.Trail.Count > 0)
        {
            var l = w.Trail[^1]; double d = Math.Sqrt((at.X - l.X) * (at.X - l.X) + (at.Y - l.Y) * (at.Y - l.Y) + (at.Z - l.Z) * (at.Z - l.Z));
            if (d > 6 || now - l.T > 20000) { w.Trail.Clear(); w.Way = 0; } // moved by something else, or a long rest
            else if (d < .25) return;
            else w.Way += d;
        }
        string m = (e.OnGround ? "g" : "") + (e.FeetInLiquid ? "w" : "") + (e.Swimming ? "s" : "") + (e.Controls.IsClimbing ? "c" : "") + (e.Controls.Jump ? "j" : "") + (e.Controls.Sneak ? "d" : "") + (e.Controls.Sprint ? "r" : "");
        w.Trail.Add(new Step { X = at.X, Y = at.Y, Z = at.Z, T = now, Marks = m });
        if (w.Trail.Count == 1 && !Firm(w.Trail[0])) { w.Trail.Clear(); return; }
        if (w.Way < 30 || !Firm(w.Trail[^1])) { if (w.Way > 90) { w.Trail.Clear(); w.Way = 0; } return; }
        if (w.Busy == null)
        {
            var trail = w.Trail.ToList(); stretches++;
            w.Busy = new Check { Id = w.Id, Body = "npc", Agent = Npc, Trail = trail, Way = w.Way, Job = Ask(trail, Npc), Then = new Check { Id = w.Id, Body = "player", Agent = Person, Trail = trail, Way = w.Way } };
        }
        var last = w.Trail[^1]; w.Trail.Clear(); w.Trail.Add(last); w.Way = 0;
    }

    static bool Firm(Step s) => s.Marks.Contains('g') && !s.Marks.Contains('w') && !s.Marks.Contains('c');
    NavJob Ask(List<Step> t, NavAgent body, double reach = 1.6) => ways.FindRoute(V(t[0]), V(t[^1]), body, 0, DoorPolicy.Any, reach);
    static Vec3d V(Step s) => new(s.X, s.Y, s.Z);
    static double Long(Route r) { double d = 0; for (int i = 1; i < r.Points.Count; i++) { var a = r.Points[i - 1]; var b = r.Points[i]; d += Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y) + (a.Z - b.Z) * (a.Z - b.Z)); } return d; }
    static string Differs(Route r, double way, double slack, double times) => r.Status != RouteStatus.Complete ? r.Status.ToString().ToLowerInvariant() : Long(r) > way * times + slack ? "longer" : null;

    void Follow(Walker w)
    {
        var c = w.Busy;
        if (c.Parts == null)
        {
            if (!c.Job.Done) return;
            var r = c.Job.Route; string how = Differs(r, c.Way, 8, 1.5);
            Write(new { who = c.Id, body = c.Body, how = how ?? "same", walked = Math.Round(c.Way, 1), route = Math.Round(Long(r), 1), seconds = (c.Trail[^1].T - c.Trail[0].T) / 1000.0, marks = new string(c.Trail.SelectMany(s => s.Marks).Distinct().OrderBy(x => x).ToArray()), ms = Math.Round(r.Milliseconds, 1) });
            if (how == null) { Next(w, c); return; }
            // Find the piece where they part. Pieces begin and end on firm ground.
            differ++; c.Parts = new(); var part = new List<Step>(); double way = 0;
            foreach (var s in c.Trail)
            {
                if (part.Count > 0) way += V(part[^1]).DistanceTo(V(s));
                part.Add(s); if (way < 5 || !Firm(s)) continue;
                c.Parts.Add((part, way, Ask(part, c.Agent, 1))); part = new List<Step> { s }; way = 0;
            }
            if (c.Parts.Count == 0) Next(w, c);
            return;
        }
        if (c.Parts.Any(x => !x.job.Done)) return;
        bool any = false;
        foreach (var (part, way, job) in c.Parts)
        {
            string how = Differs(job.Route, way, 5, 2); if (how == null) continue;
            any = true; Write(new { place = true, who = c.Id, body = c.Body, how, reason = job.Route.Reason, walked = Math.Round(way, 1), route = Math.Round(Long(job.Route), 1), trail = part.Select(P), points = job.Route.Points.Select(q => $"{q.X:0.0},{q.Y:0.00},{q.Z:0.0} {q.Kind}"), blocks = Blocks(part) });
        }
        if (!any) Write(new { place = true, who = c.Id, body = c.Body, how = "only the whole", walked = Math.Round(c.Way, 1), trail = c.Trail.Where((_, i) => i % 3 == 0 || i == c.Trail.Count - 1).Select(P), points = c.Job.Route.Points.Select(q => $"{q.X:0.0},{q.Y:0.00},{q.Z:0.0} {q.Kind}") });
        Next(w, c);
    }
    void Next(Walker w, Check c) { w.Busy = c.Then; if (w.Busy != null) w.Busy.Job = Ask(w.Busy.Trail, w.Busy.Agent); }
    static string P(Step s) => FormattableString.Invariant($"{s.X:0.00},{s.Y:0.00},{s.Z:0.00} {s.Marks}");

    /// <summary>The ground around a piece, so that it can be built again in the lab: "x,y,z code~fluid", without air.</summary>
    List<string> Blocks(List<Step> t)
    {
        int x1 = (int)t.Min(s => s.X) - 3, x2 = (int)t.Max(s => s.X) + 3, y1 = (int)t.Min(s => s.Y) - 3, y2 = (int)t.Max(s => s.Y) + 3, z1 = (int)t.Min(s => s.Z) - 3, z2 = (int)t.Max(s => s.Z) + 3;
        var o = new List<string>(); var q = new BlockPos(0); var ba = api.World.BlockAccessor; if ((long)(x2 - x1) * (y2 - y1) * (z2 - z1) > 6000) return o;
        for (int y = y1; y <= y2; y++) for (int z = z1; z <= z2; z++) for (int x = x1; x <= x2; x++)
        {
            q.Set(x, y, z); var b = ba.GetBlock(q, BlockLayersAccess.SolidBlocks); var f = ba.GetBlock(q, BlockLayersAccess.Fluid); if (b.Id == 0 && f.Id == 0) continue;
            string shape = b.Id != 0 && b.EntityClass != null ? " " + string.Join(";", (b.GetCollisionBoxes(ba, q) ?? Array.Empty<Cuboidf>()).Where(c => c != null).Take(12).Select(c => FormattableString.Invariant($"{c.X1:0.##},{c.Y1:0.##},{c.Z1:0.##}-{c.X2:0.##},{c.Y2:0.##},{c.Z2:0.##}"))) : "";
            o.Add($"{x},{y},{z} {(b.Id == 0 ? "" : b.Code.ToString())}{(f.Id == 0 ? "" : "~" + f.Code)}{shape}");
        }
        return o;
    }
}
