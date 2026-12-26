using System.Reflection;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace WwLab;

public class Course
{
    /// <summary>Too tight even for a crouching player body, or a place players do not get into.</summary>
    public bool NotForPlayers;
    /// <summary>Needs a jump, which NPCs with ordinary AI never make.</summary>
    public bool PlayersOnly;
    /// <summary>A jump that only player bodies make: everyone else must stay on their side.</summary>
    public bool Leap;
    public string Name; public Action<Builder> Build, Reset; public bool Reachable = true; public double Timeout = 60; public float Speed = 0.03f;
    public List<(Vec3d, Vec3d)> Trips = new(); public System.Func<Builder, string> Check; public Vec3d EndNear; public Action<Builder, Entity> Watch;
    /// <summary>The second walker follows the first by moving CurrentTarget, like the game's follow and seek tasks.</summary>
    public bool Chase;
    /// <summary>Walk these points one after another with WalkTowards, like Holdfast's road legs.</summary>
    public Vec3d[] Legs;
}

/// <summary>Local coordinates; y 0 is the walking surface, so floor blocks sit at y -1.</summary>
public class Builder
{
    public readonly int X, Y, Z; public readonly ICoreServerAPI Api; public readonly Dictionary<string, object> Mem = new();
    public Builder(ICoreServerAPI api, int x, int y, int z) { Api = api; X = x; Y = y; Z = z; }
    public Vec3d At(double x, double y, double z) => new(X + x, Y + y, Z + z);
    public BlockPos Pos(int x, int y, int z) => new(X + x, Y + y, Z + z, 0);
    public const string Rock = "rock-granite", Path = "stonepath-free", Fence = "woodenfence-oak-ew-free";
    public Block B(string code) => Api.World.GetBlock(new AssetLocation(code)) ?? throw new Exception("missing block " + code);
    public void Set(int x, int y, int z, string code) => Api.World.BlockAccessor.SetBlock(code == null ? 0 : B(code).Id, Pos(x, y, z));
    public void Fill(int x1, int y1, int z1, int x2, int y2, int z2, string code)
    { for (int x = x1; x <= x2; x++) for (int y = y1; y <= y2; y++) for (int z = z1; z <= z2; z++) Set(x, y, z, code); }
    public void Floor(int x1, int z1, int x2, int z2, string code = Rock) => Fill(x1, -1, z1, x2, -1, z2, code);
    public void Dry(int x, int y, int z) => Api.World.BlockAccessor.SetBlock(0, Pos(x, y, z), BlockLayersAccess.Fluid);
    public void Water(int x, int y, int z) => Api.World.BlockAccessor.SetBlock(B("water-still-7").Id, Pos(x, y, z), BlockLayersAccess.Fluid);
    static readonly MethodInfo setup = typeof(BEBehaviorDoor).GetMethod("SetupRotationsAndColSelBoxes", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
    /// <summary>Door in a wall that runs along z, so people pass along x (or along x when alongX is false).</summary>
    public void Door(int x, int y, int z, string code = "door-solid-oak", float yaw = GameMath.PIHALF)
    {
        var p = Pos(x, y, z); Api.World.BlockAccessor.SetBlock(B(code).Id, p);
        var d = DoorAt(x, y, z); d.RotateYRad = yaw; setup.Invoke(d, new object[] { true });
        B(code).GetBehavior<BlockBehaviorDoor>().placeMultiblockParts(Api.World, p); d.Blockentity.MarkDirty(true);
    }
    public BEBehaviorDoor DoorAt(int x, int y, int z) => Api.World.BlockAccessor.GetBlockEntity(Pos(x, y, z))?.GetBehavior<BEBehaviorDoor>();
    /// <summary>A closed trapdoor lying in the floor, hinged on the block to its west.</summary>
    public void Hatch(int x, int y, int z)
    {
        var p = Pos(x, y, z); Api.World.BlockAccessor.SetBlock(B("trapdoor-solid-oak-1").Id, p); var h = HatchAt(x, y, z);
        h.AttachedFace = BlockFacing.DOWN.Index; h.RotDeg = 0; typeof(BEBehaviorTrapDoor).GetMethod("SetupRotationsAndColSelBoxes", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(h, new object[] { true }); h.Blockentity.MarkDirty(true);
    }
    public BEBehaviorTrapDoor HatchAt(int x, int y, int z) => Api.World.BlockAccessor.GetBlockEntity(Pos(x, y, z))?.GetBehavior<BEBehaviorTrapDoor>();
    public void Shut(int x, int y, int z) { var d = DoorAt(x, y, z); if (d.Opened) d.ToggleDoorState(null, false); }
}

public static class Courses
{
    const string R = Builder.Rock, P = Builder.Path;
    static Course Big(string n, Vec3d s, Vec3d g, Action<Builder> build) => C(n, s, g, build);
    static Course C(string n, Vec3d s, Vec3d g, Action<Builder> build) { var c = new Course { Name = n, Build = build }; c.Trips.Add((s, g)); return c; }
    static Vec3d V(double x, double y, double z) => new(x, y, z);
    /// <summary>A pool one block deep with two walls to go around.</summary>
    static void Pool(Builder b)
    {
        b.Fill(0, -3, 0, 15, -1, 10, R); b.Fill(3, -1, 0, 12, -1, 10, null);
        for (int x = 3; x <= 12; x++) for (int z = 0; z <= 10; z++) b.Water(x, -1, z);
        b.Fill(6, -1, 0, 6, 1, 6, R); b.Fill(9, -1, 4, 9, 1, 10, R);
        for (int z = 0; z <= 6; z++) b.Dry(6, -1, z); for (int z = 4; z <= 10; z++) b.Dry(9, -1, z);
    }
    /// <summary>A channel one block deep in water, with four corners, through rock.</summary>
    static void Stream(Builder b)
    {
        b.Fill(0, -3, 0, 15, -1, 9, R); b.Fill(3, 0, 0, 12, 2, 9, R);
        void Wet(int x1, int z1, int x2, int z2) { for (int x = x1; x <= x2; x++) for (int z = z1; z <= z2; z++) { b.Fill(x, -1, z, x, 2, z, null); b.Water(x, -1, z); } }
        Wet(3, 1, 5, 1); Wet(5, 1, 5, 4); Wet(5, 4, 9, 4); Wet(9, 4, 9, 7); Wet(9, 7, 12, 7);
    }
    static Course With(this Course c, Action<Course> a) { a(c); return c; }

    /// <summary>Two banks with a gap between them, three deep.</summary>
    static void Moat(Builder b, int wide) { b.Fill(0, -4, 0, 15, -4, 8, R); b.Fill(0, -3, 0, 5, -1, 8, R); b.Fill(6 + wide, -3, 0, 15, -1, 8, R); }
    static void LowStairs(Builder b)
    {
        b.Fill(0, -1, 0, 17, 9, 2, R); b.Fill(1, 0, 1, 4, 1, 1, null); b.Fill(11, 6, 1, 16, 7, 1, null);
        for (int i = 0; i < 6; i++) { b.Set(5 + i, i, 1, "stonepathstairs-up-east-free"); b.Fill(5 + i, i + 1, 1, 5 + i, i + 2, 1, null); }
    }

    static Course Cellar(string n, Vec3d from, Vec3d to) => C(n, from, to, b =>
    {
        b.Fill(0, -6, 0, 15, -1, 4, R); b.Fill(0, 0, 0, 15, 4, 4, null); b.Fill(1, -4, 1, 9, -2, 3, null);
        for (int y = -4; y <= -2; y++) b.Set(8, y, 2, "ladder-wood-oak-east"); b.Hatch(8, -1, 2);
    }).With(c => { c.Reset = b => { var h = b.HatchAt(8, -1, 2); if (h.Opened) h.ToggleDoorState(null, false); }; c.Check = b => b.HatchAt(8, -1, 2).Opened ? "trapdoor left open" : null; });

    public static IEnumerable<Course> All()
    {
        yield return C("flat-rock", V(1.5, 0, 2.5), V(18.5, 0, 2.5), b => b.Floor(0, 0, 20, 5));
        yield return C("flat-path", V(1.5, -.0625, 2.5), V(18.5, -.0625, 2.5), b => b.Floor(0, 0, 20, 5, P));
        yield return C("path-to-full-same-level", V(1.5, -.0625, 1.5), V(12.5, 0, 1.5), b => { b.Floor(0, 0, 6, 2, P); b.Floor(7, 0, 14, 2); });
        // The step from a path up one full block is 1.0625, too high; a slab eight blocks along makes it possible.
        yield return C("path-ledge-with-slab-detour", V(2.5, -.0625, 1.5), V(12.5, 1, 1.5), b =>
        { b.Floor(0, 0, 6, 12, P); b.Floor(7, 0, 14, 12); b.Fill(7, 0, 0, 14, 0, 12, R); b.Set(6, 0, 11, "stonepathslab-free"); });
        yield return C("path-slope-up", V(1.5, -.0625, 1.5), V(12.5, 5 - .0625, 1.5), b =>
        { for (int x = 0; x <= 14; x++) { int h = Math.Clamp((x - 2) / 2, 0, 5); b.Fill(x, -2, 0, x, h - 2, 2, R); b.Fill(x, h - 1, 0, x, h - 1, 2, P); } });
        yield return C("path-slope-down", V(12.5, 5 - .0625, 1.5), V(1.5, -.0625, 1.5), b =>
        { for (int x = 0; x <= 14; x++) { int h = Math.Clamp((x - 2) / 2, 0, 5); b.Fill(x, -2, 0, x, h - 2, 2, R); b.Fill(x, h - 1, 0, x, h - 1, 2, P); } });
        yield return C("path-stairs-up", V(1.5, -.0625, 1.5), V(12.5, 5 - .0625, 1.5), b =>
        { b.Floor(0, 0, 3, 2, P); for (int i = 0; i < 5; i++) { b.Fill(4 + i, -1, 0, 4 + i, i - 1, 2, R); b.Fill(4 + i, i, 0, 4 + i, i, 2, "stonepathstairs-up-east-free"); } b.Fill(9, 4, 0, 14, 4, 2, P); });
        yield return C("path-stairs-down", V(12.5, 5 - .0625, 1.5), V(1.5, -.0625, 1.5), b =>
        { b.Floor(0, 0, 3, 2, P); for (int i = 0; i < 5; i++) { b.Fill(4 + i, -1, 0, 4 + i, i - 1, 2, R); b.Fill(4 + i, i, 0, 4 + i, i, 2, "stonepathstairs-up-east-free"); } b.Fill(9, 4, 0, 14, 4, 2, P); });
        yield return C("cellar-stairs-turn", V(1.5, 0, 1.5), V(7.5, 6, 6.5), b =>
        { // one block wide, walled in, with a turn: six up
            b.Floor(0, 0, 2, 2);
            b.Fill(0, 0, 0, 9, 8, 0, R); b.Fill(3, 0, 2, 5, 8, 2, R);
            for (int i = 0; i < 3; i++) { b.Set(3 + i, i, 1, "stonepathstairs-up-east-free"); b.Fill(3 + i, -1, 1, 3 + i, i - 1, 1, R); }
            b.Fill(6, 2, 1, 6, 2, 1, R); b.Fill(7, 0, 1, 7, 8, 8, R);
            for (int i = 0; i < 3; i++) { b.Set(6, 3 + i, 2 + i, "stonepathstairs-up-south-free"); b.Fill(6, 2, 2 + i, 6, 2 + i, 2 + i, R); b.Fill(5, 0, 2 + i, 5, 8, 2 + i, R); }
            b.Fill(3, 5, 5, 9, 5, 8, R); b.Fill(7, 6, 5, 7, 8, 8, null); });
        yield return C("door", V(1.5, 0, 2.5), V(9.5, 0, 2.5), b => { b.Floor(0, 0, 11, 5); b.Fill(5, 0, 0, 5, 2, 5, R); b.Fill(5, 0, 2, 5, 1, 2, null); b.Door(5, 0, 2); })
            .With(c => { c.Reset = b => b.Shut(5, 0, 2); c.Check = b => b.DoorAt(5, 0, 2).Opened ? null : null; });
        yield return C("door-closed-behind", V(1.5, 0, 2.5), V(12.5, 0, 2.5), b => { b.Floor(0, 0, 14, 5); b.Fill(5, 0, 0, 5, 2, 5, R); b.Fill(5, 0, 2, 5, 1, 2, null); b.Door(5, 0, 2); })
            .With(c => { c.Reset = b => b.Shut(5, 0, 2); c.Check = b => b.DoorAt(5, 0, 2).Opened ? "door left open" : null; });
        // Walks down a hallway with a closed side door. Opening it is a failure: that is how SARA let monsters in.
        yield return C("side-door-stays-shut", V(1.5, 0, 1.5), V(12.5, 0, 1.5), b =>
        { b.Floor(0, 0, 14, 5); b.Fill(0, 0, 0, 14, 2, 0, R); b.Fill(0, 0, 2, 14, 2, 2, R); b.Fill(7, 0, 2, 7, 1, 2, null); b.Door(7, 0, 2, yaw: 0); })
            .With(c => { c.Reset = b => { b.Shut(7, 0, 2); b.Mem["opened"] = false; }; c.Watch = (b, e) => { if (b.DoorAt(7, 0, 2).Opened) b.Mem["opened"] = true; }; c.Check = b => (bool)b.Mem["opened"] ? "opened the side door" : null; });
        yield return C("fence-gate", V(1.5, 0, 2.5), V(9.5, 0, 2.5), b => { b.Floor(0, 0, 11, 5); b.Fill(5, 0, 0, 5, 0, 5, "woodenfence-oak-ns-free"); })
            .With(c => c.Reset = b => b.Set(5, 0, 2, "woodenfencegate-oak-w-closed-left-free"));
        yield return C("fence-gap", V(1.5, 0, 0.5), V(9.5, 0, 0.5), b => { b.Floor(0, 0, 11, 12); b.Fill(5, 0, 0, 5, 0, 11, "woodenfence-oak-ns-free"); });
        yield return C("long-wall-detour", V(8.5, 0, 9.5), V(12.5, 0, 9.5), b => { b.Floor(0, 0, 24, 22); b.Fill(10, 0, 1, 10, 2, 18, R); b.Fill(3, 0, 18, 10, 2, 18, R); b.Fill(3, 0, 1, 10, 2, 1, R); });
        yield return C("walled-in-goal", V(1.5, 0, 3.5), V(10.5, 0, 3.5), b => { b.Floor(0, 0, 14, 7); b.Fill(8, 0, 1, 13, 2, 6, R); b.Fill(9, 0, 2, 12, 2, 5, null); })
            .With(c => { c.Reachable = false; c.EndNear = V(7.5, 0, 3.5); });
        yield return C("goal-inside-block", V(1.5, 0, 3.5), V(10.5, 0, 3.5), b => { b.Floor(0, 0, 14, 7); b.Set(10, 0, 3, R); b.Set(10, 0, 2, R); });
        yield return C("narrow-bridge", V(1.5, 0, 1.5), V(14.5, 0, 6.5), b => { b.Floor(0, 0, 3, 3); b.Fill(4, -1, 1, 8, -1, 1, R); b.Fill(8, -1, 1, 8, -1, 6, R); b.Fill(8, -1, 6, 13, -1, 6, R); b.Floor(13, 5, 16, 8); });
        yield return C("bridge-not-water", V(1.5, 0, 2.5), V(12.5, 0, 2.5), b =>
        { b.Fill(0, -3, 0, 14, -1, 12, R); for (int x = 5; x <= 8; x++) for (int z = 0; z <= 12; z++) if (z != 7) for (int y = -2; y <= -1; y++) { b.Set(x, y, z, null); b.Water(x, y, z); } })
            .With(c => { c.Reset = b => b.Mem["wet"] = false; c.Watch = (b, e) => { if (e.FeetInLiquid || e.Swimming) b.Mem["wet"] = true; }; c.Check = b => (bool)b.Mem["wet"] ? "swam past a dry bridge" : null; });
        yield return C("low-ceiling-detour", V(1.5, 0, 1.5), V(10.5, 0, 1.5), b => { b.Floor(0, 0, 12, 9); b.Fill(5, 1, 0, 6, 2, 7, R); });
        yield return C("pillars", V(1.5, 0, 1.5), V(16.5, 0, 8.5), b => { b.Floor(0, 0, 18, 10); for (int x = 3; x <= 15; x += 2) for (int z = x % 4 == 3 ? 0 : 1; z <= 10; z += 2) b.Fill(x, 0, z, x, 1, z, R); });
        yield return C("ladder-up", V(1.5, 0, 2.5), V(9.5, 4, 2.5), b => { b.Floor(0, 0, 5, 5); b.Fill(6, -1, 0, 11, 3, 5, R); for (int y = 0; y < 4; y++) b.Set(5, y, 2, "ladder-wood-oak-east"); });
        yield return C("ladder-down", V(9.5, 4, 2.5), V(1.5, 0, 2.5), b => { b.Floor(0, 0, 5, 5); b.Fill(6, -1, 0, 11, 3, 5, R); for (int y = 0; y < 4; y++) b.Set(5, y, 2, "ladder-wood-oak-east"); }).With(c => { c.Check = null; });
        yield return C("deep-drop-detour", V(1.5, 6, 1.5), V(9.5, 0, 1.5), b =>
        { b.Fill(0, -1, 0, 4, 5, 3, R); b.Floor(5, 0, 12, 12); for (int i = 0; i < 6; i++) b.Fill(0, -1, 4 + i, 4, 4 - i, 4 + i, R); b.Floor(0, 10, 4, 12); })
            .With(c => { c.Reset = b => b.Mem["hp"] = false; c.Watch = (b, e) => { if (e.Pos.Motion.Y < -.32) b.Mem["hp"] = true; }; c.Check = b => (bool)b.Mem["hp"] ? "jumped off a six block drop" : null; });
        yield return C("lava-detour", V(1.5, 0, 2.5), V(12.5, 0, 2.5), b =>
        { b.Fill(0, -2, 0, 14, -1, 9, R); for (int x = 6; x <= 7; x++) for (int z = 0; z <= 6; z++) { b.Set(x, -1, z, null); b.Api.World.BlockAccessor.SetBlock(b.B("lava-still-7").Id, b.Pos(x, -1, z), BlockLayersAccess.Fluid); } })
            .With(c => { c.Reset = b => b.Mem["hot"] = false; c.Watch = (b, e) => { if (e.InLava) b.Mem["hot"] = true; }; c.Check = b => (bool)b.Mem["hot"] ? "walked into lava" : null; });
        yield return C("snowy-ground", V(1.5, .3, 1.5), V(12.5, .3, 1.5), b => { b.Floor(0, 0, 14, 3); for (int x = 0; x <= 14; x++) for (int z = 0; z <= 3; z++) b.Set(x, 0, z, "snowlayer-" + (1 + (x * 7 + z * 3) % 5)); });
        // Snow on top adds an eighth of a block: from bare ground, and from a path, which is a sixteenth lower still.
        yield return C("snowy-ledge", V(1.5, 0, 1.5), V(12.5, 2.125, 1.5), b => { b.Floor(0, 0, 14, 3); b.Fill(5, 0, 0, 14, 0, 3, R); b.Fill(9, 1, 0, 14, 1, 3, R); b.Fill(9, 2, 0, 14, 2, 3, "snowlayer-3"); }).With(c => { c.PlayersOnly = true; c.Reachable = false; });
        yield return C("snowy-ledge-from-path", V(1.5, -.0625, 1.5), V(10.5, 1.125, 1.5), b => { b.Floor(0, 0, 12, 3); b.Fill(0, -1, 0, 5, -1, 3, P); b.Fill(6, 0, 0, 12, 0, 3, R); b.Fill(6, 1, 0, 12, 1, 3, "snowlayer-3"); }).With(c => { c.PlayersOnly = true; c.Reachable = false; });
        yield return C("head-on-hallway", V(1.5, 0, 1.5), V(14.5, 0, 1.5), b => { b.Floor(0, 0, 16, 3); b.Fill(0, 0, 0, 16, 2, 0, R); b.Fill(0, 0, 3, 16, 2, 3, R); })
            .With(c => c.Trips.Add((V(14.5, 0, 2.5), V(1.5, 0, 2.5))));
        yield return C("slow-villager-pace", V(1.5, -.0625, 1.5), V(9.5, 2 - .0625, 1.5), b =>
        { for (int x = 0; x <= 11; x++) { int h = Math.Clamp((x - 2) / 2, 0, 2); b.Fill(x, -2, 0, x, h - 2, 2, R); b.Fill(x, h - 1, 0, x, h - 1, 2, P); } }).With(c => c.Speed = 0.012f);
        // ---- Harder: what real towns and houses throw at an NPC. ----
        yield return C("double-doors", V(1.5, 0, 3.0), V(11.5, 0, 3.0), b => { b.Floor(0, 0, 13, 6); b.Fill(5, 0, 0, 5, 2, 6, R); b.Fill(5, 0, 2, 5, 1, 3, null); b.Door(5, 0, 2); b.Door(5, 0, 3); })
            .With(c => { c.Reset = b => { b.Shut(5, 0, 2); b.Shut(5, 0, 3); }; c.Check = b => b.DoorAt(5, 0, 2).Opened || b.DoorAt(5, 0, 3).Opened ? "door left open" : null; });
        yield return C("three-doors-in-a-row", V(1.5, 0, 2.5), V(17.5, 0, 2.5), b => { b.Floor(0, 0, 19, 4); foreach (int x in new[] { 4, 8, 12 }) { b.Fill(x, 0, 0, x, 2, 4, R); b.Fill(x, 0, 2, x, 1, 2, null); b.Door(x, 0, 2); } })
            .With(c => { c.Reset = b => { foreach (int x in new[] { 4, 8, 12 }) b.Shut(x, 0, 2); }; c.Check = b => new[] { 4, 8, 12 }.Any(x => b.DoorAt(x, 0, 2).Opened) ? "door left open" : null; });
        yield return C("door-meeting", V(1.5, 0, 2.5), V(12.5, 0, 2.5), b => { b.Floor(0, 0, 14, 5); b.Fill(6, 0, 0, 6, 2, 5, R); b.Fill(6, 0, 2, 6, 1, 2, null); b.Door(6, 0, 2); })
            .With(c => { c.Trips.Add((V(12.5, 0, 3.5), V(1.5, 0, 3.5))); c.Reset = b => b.Shut(6, 0, 2); });
        yield return C("ladder-shaft-up", V(1.5, 0, 1.5), V(6.5, 6, 1.5), b =>
        { b.Fill(0, -1, 0, 9, 8, 3, R); b.Fill(1, 0, 1, 3, 1, 1, null); b.Fill(4, 0, 1, 4, 8, 1, null); b.Fill(5, 6, 1, 8, 8, 1, null); for (int y = 0; y < 6; y++) b.Set(4, y, 1, "ladder-wood-oak-east"); });
        yield return C("ladder-shaft-down", V(6.5, 6, 1.5), V(1.5, 0, 1.5), b =>
        { b.Fill(0, -1, 0, 9, 8, 3, R); b.Fill(1, 0, 1, 3, 1, 1, null); b.Fill(4, 0, 1, 4, 8, 1, null); b.Fill(5, 6, 1, 8, 8, 1, null); for (int y = 0; y < 6; y++) b.Set(4, y, 1, "ladder-wood-oak-east"); });
        yield return C("must-swim", V(1.5, 0, 2.5), V(12.5, 0, 2.5), b => { b.Fill(0, -4, 0, 14, -1, 5, R); for (int x = 4; x <= 9; x++) for (int z = 0; z <= 5; z++) for (int y = -3; y <= -1; y++) { b.Set(x, y, z, null); b.Water(x, y, z); } });
        yield return C("wade-bends", V(1.5, 0, 1.5), V(13.5, 0, 7.5), Stream);
        yield return C("wade-bends-back", V(13.5, 0, 7.5), V(1.5, 0, 1.5), Stream);
        // Hearth & Hold seats people on steps; under an eave that puts the head inside the roof.
        yield return C("step-under-an-eave", V(5.5, 0.5, 5.5), V(1.5, 0, 5.5), b =>
        { b.Floor(0, 0, 11, 11); b.Fill(0, 0, 4, 11, 2, 4, R); b.Set(5, 0, 5, "plankstairs-oak-up-north-free"); b.Fill(0, 2, 5, 11, 2, 6, "plankslab-oak-down-free"); }).With(c => c.NotForPlayers = true);
        yield return C("wade-pool", V(1.5, 0, 2.5), V(14.5, 0, 7.5), Pool);
        yield return C("wade-pool-back", V(14.5, 0, 7.5), V(1.5, 0, 2.5), Pool);
        yield return C("furnished-room", V(1.5, 0, 1.5), V(8.5, 0, 8.5), b =>
        { b.Floor(0, 0, 10, 10); b.Fill(0, 0, 0, 10, 2, 0, R); b.Fill(0, 0, 10, 10, 2, 10, R); b.Fill(0, 0, 0, 0, 2, 10, R); b.Fill(10, 0, 0, 10, 2, 10, R); b.Fill(3, 0, 1, 3, 0, 7, "table-normal"); b.Fill(6, 0, 3, 6, 0, 9, "woodenfence-oak-ns-free"); b.Set(4, 0, 5, "table-normal"); b.Set(5, 0, 5, R); });
        yield return C("long-trip", V(1.5, 0, 1.5), V(28.5, 0, 27.5), b => { b.Floor(0, 0, 29, 29); for (int x = 3; x < 28; x += 4) b.Fill(x, 0, x % 8 == 3 ? 0 : 3, x, 2, x % 8 == 3 ? 26 : 29, R); }).With(c => { c.Timeout = 110; c.Speed = 0.06f; });
        // Needs the space of nine plots, so run it alone: run.sh waywright 1 deep-dead-end
        yield return Big("deep-dead-end", V(50.5, 0, 47.5), V(98.5, 0, 47.5), b => { b.Floor(0, 0, 100, 95); b.Fill(8, 0, 5, 92, 2, 5, R); b.Fill(8, 0, 90, 92, 2, 90, R); b.Fill(92, 0, 5, 92, 2, 90, R); }).With(c => { c.Timeout = 240; c.Speed = 0.06f; });
        yield return C("half-slab-steps", V(1.5, 0, 1.5), V(12.5, 3, 1.5), b =>
        { b.Floor(0, 0, 14, 2); for (int i = 0; i < 6; i++) { int h = i / 2; if (h > 0) b.Fill(3 + i, 0, 0, 3 + i, h - 1, 2, R); b.Fill(3 + i, h, 0, 3 + i, h, 2, i % 2 == 0 ? "stonepathslab-free" : R); } b.Fill(9, 0, 0, 14, 2, 2, R); });
        yield return C("full-block-stairs", V(1.5, 0, 1.5), V(12.5, 5, 1.5), b => { b.Floor(0, 0, 3, 2); for (int i = 0; i < 5; i++) b.Fill(4 + i, -1, 0, 4 + i, i, 2, R); b.Fill(9, -1, 0, 14, 4, 2, R); });
        yield return C("tight-spiral-up", V(0.5, 0, 0.5), V(0.5, 8, 0.5), b =>
        { // 3x3 spiral around a pillar, two turns, two and a half blocks of headroom
            b.Fill(-1, -1, -1, 3, 10, 3, R); b.Fill(0, 0, 0, 2, 10, 2, null); b.Fill(1, 0, 1, 1, 10, 1, R);
            var ring = new[] { (0, 0), (1, 0), (2, 0), (2, 1), (2, 2), (1, 2), (0, 2), (0, 1) }; for (int i = 0; i < 9; i++) { var (x, z) = ring[i % 8]; b.Set(x, i - 1, z, R); } });
        yield return C("crowded-hallway", V(1.5, 0, 1.5), V(14.5, 0, 1.5), b => { b.Floor(0, 0, 16, 4); b.Fill(0, 0, 0, 16, 2, 0, R); b.Fill(0, 0, 4, 16, 2, 4, R); })
            .With(c => { c.Trips.Add((V(14.5, 0, 2.5), V(1.5, 0, 2.5))); c.Trips.Add((V(2.5, 0, 3.5), V(13.5, 0, 3.5))); c.Trips.Add((V(13.5, 0, 1.5), V(2.5, 0, 1.5))); });
        // Sat on a bench made of stairs: the body overlaps the back of the seat and has to get off it.
        yield return C("off-a-bench", V(5.5, 0.5, 5.5), V(1.5, 0, 11.5), b =>
        { b.Floor(0, 0, 11, 13); b.Fill(0, 0, 4, 11, 2, 4, R); b.Set(5, 0, 5, "plankstairs-oak-up-north-free"); b.Set(3, 0, 6, R); b.Set(4, 0, 7, Builder.Fence); });
        yield return C("off-a-bench-sideways", V(5.5, 0.5, 5.5), V(1.5, 0, 5.5), b =>
        { b.Floor(0, 0, 11, 13); b.Fill(0, 0, 4, 11, 2, 4, R); b.Set(5, 0, 5, "plankstairs-oak-up-north-free"); });
        yield return C("low-passage", V(1.5, 0, 1.5), V(12.5, 0, 1.5), b =>
        { b.Floor(0, 0, 14, 2); b.Fill(4, 0, 0, 9, 3, 2, R); b.Fill(4, 0, 1, 9, 1, 1, null); for (int x = 4; x <= 9; x++) b.Set(x, 1, 1, "cobblestoneslab-granite-up-free"); });
        // Gaps. A two block moat keeps animals and townsfolk out; companions jump it like players do.
        yield return C("moat-two", V(1.5, 0, 4.5), V(13.5, 0, 4.5), b => Moat(b, 2)).With(c => { c.Leap = true; c.Reachable = false; });
        yield return C("moat-back", V(13.5, 0, 3.5), V(1.5, 0, 6.5), b => Moat(b, 2)).With(c => { c.Leap = true; c.Reachable = false; });
        yield return C("moat-one", V(1.5, 0, 4.5), V(13.5, 0, 4.5), b => Moat(b, 1)).With(c => { c.Leap = true; c.Reachable = false; });
        yield return C("moat-edge", V(5.5, 0, 1.5), V(8.5, 0, 7.5), b => { Moat(b, 2); b.Fill(3, 0, 0, 3, 2, 8, R); }).With(c => { c.Leap = true; c.Reachable = false; });
        yield return C("moat-three", V(1.5, 0, 4.5), V(13.5, 0, 4.5), b => Moat(b, 3)).With(c => c.Reachable = false);
        yield return Cellar("trapdoor-down", V(13.5, 0, 2.5), V(1.5, -4, 2.5));
        yield return Cellar("trapdoor-up", V(2.5, -4, 2.5), V(14.5, 0, 2.5));
        yield return Cellar("trapdoor-over", V(13.5, 0, 2.5), V(1.5, 0, 2.5));
        // Two blocks of headroom over every step: the ceiling catches the head of anyone stepping up. Hearth & Hold's holds are built like this.
        yield return C("low-stairway-up", V(1.5, 0, 1.5), V(14.5, 6, 1.5), b => LowStairs(b)).With(c => c.NotForPlayers = true);
        yield return C("low-stairway-down", V(14.5, 6, 1.5), V(1.5, 0, 1.5), b => LowStairs(b)).With(c => c.NotForPlayers = true);
        // The straight line leaves the road; townsfolk should stay on it when it hardly costs anything.
        yield return C("keeps-to-the-road", V(1.5, 0, 1.5), V(16.5, 0, 1.5), b => { b.Floor(0, 0, 18, 6, "soil-medium-normal"); b.Fill(1, -1, 1, 1, -1, 3, P); b.Fill(1, -1, 3, 16, -1, 3, P); b.Fill(16, -1, 1, 16, -1, 3, P); })
            .With(c => { c.Reset = b => b.Mem["road"] = 0; c.Watch = (b, e) => { if (e.Pos.Z - b.Z > 2.7) b.Mem["road"] = (int)b.Mem["road"] + 1; }; c.Check = b => (int)b.Mem["road"] < 10 ? "ignored the road" : null; });
        yield return C("follow-someone", V(4.5, 0, 1.5), V(20.5, 0, 9.5), b => { b.Floor(0, 0, 24, 12); b.Fill(8, 0, 0, 8, 2, 8, R); b.Fill(14, 0, 4, 14, 2, 12, R); b.Door(14, 0, 6); })
            .With(c => { c.Trips.Add((V(1.5, 0, 1.5), V(20.5, 0, 9.5))); c.Chase = true; c.Reset = b => b.Shut(14, 0, 6); });
        yield return C("road-legs", V(1.5, -.0625, 1.5), V(16.5, 1, 9.5), b => { b.Floor(0, 0, 18, 3, P); b.Floor(14, 4, 18, 11, P); b.Fill(14, 0, 7, 18, 0, 11, R); b.Fill(14, 0, 6, 18, 0, 6, "stonepathslab-free"); })
            .With(c => c.Legs = new[] { V(5.5, .5, 1.5), V(9.5, .5, 2.5), V(13.5, .5, 1.5), V(16.5, .5, 3.5), V(16.5, 1.5, 7.5) });
        // Doors that must stay shut: one with a padlock, one inside somebody's land claim.
        yield return C("locked-door", V(1.5, 0, 2.5), V(9.5, 0, 2.5), b =>
        {
            b.Floor(0, 0, 11, 5); b.Fill(5, 0, 0, 5, 2, 5, R); b.Fill(5, 0, 2, 5, 1, 2, null); b.Door(5, 0, 2);
            var m = b.Api.ModLoader.GetModSystem<ModSystemBlockReinforcement>(); const BindingFlags F = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public; var p = b.Pos(5, 0, 2);
            var all = (Dictionary<int, BlockReinforcement>)m.GetType().GetMethod("getOrCreateReinforcmentsAt", F).Invoke(m, new object[] { p });
            all[(int)m.GetType().GetMethod("toLocalIndex", F, new[] { typeof(BlockPos) }).Invoke(m, new object[] { p })] = new BlockReinforcement { Strength = 100, Locked = true, PlayerUID = "someone-else", LastPlayername = "someone", LockedByItemCode = "padlock" };
            m.GetType().GetMethod("SaveReinforcments", F).Invoke(m, new object[] { all, p });
        }).With(c => { c.Reachable = false; c.EndNear = V(4.5, 0, 2.5); c.Reset = b => b.Shut(5, 0, 2); c.Check = b => b.DoorAt(5, 0, 2).Opened ? "opened a locked door" : null; });
        yield return C("claimed-door", V(1.5, 0, 2.5), V(9.5, 0, 2.5), b =>
        {
            b.Floor(0, 0, 11, 5); b.Fill(5, 0, 0, 5, 2, 5, R); b.Fill(5, 0, 2, 5, 1, 2, null); b.Door(5, 0, 2);
            b.Api.World.Claims.Add(new LandClaim { Areas = new List<Cuboidi> { new(b.Pos(4, -1, 0), b.Pos(11, 4, 5)) }, OwnedByPlayerUid = "someone-else", LastKnownOwnerName = "someone", ProtectionLevel = 1 });
        }).With(c => { c.Reachable = false; c.EndNear = V(4.5, 0, 2.5); c.Reset = b => b.Shut(5, 0, 2); c.Check = b => b.DoorAt(5, 0, 2).Opened ? "opened a door in a claim" : null; });
    }
}
