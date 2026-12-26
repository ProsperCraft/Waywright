using System.Collections.Concurrent;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.API.Util;
using Vintagestory.GameContent;

namespace Waywright;

/// <summary>Turns game blocks into planner cells, as one kind of walker sees them. One instance per NavMap.</summary>
public sealed class GameWorld : INavWorld, IDisposable
{
    readonly ICoreServerAPI api; readonly ICachingBlockAccessor ba; readonly TroubleMap trouble; readonly BlockPos pos = new(0), low = new(0);
    /// <summary>Cells for blocks whose shape does not depend on where they stand, shared by all walkers.</summary>
    readonly ConcurrentDictionary<int, NavCell> shared; readonly string[] avoid;
    readonly EnumAICreatureType creature; readonly bool doors; public readonly int Dim;
    public IReadOnlyList<System.Func<BlockPos, float>> Costs = Array.Empty<System.Func<BlockPos, float>>();

    public GameWorld(ICoreServerAPI api, TroubleMap trouble, ConcurrentDictionary<int, NavCell> shared, string[] avoid, int dim, EnumAICreatureType type, bool usesDoors)
    { this.api = api; this.trouble = trouble; this.shared = shared; this.avoid = avoid; Dim = dim; creature = type; doors = usesDoors; ba = api.World.GetCachingBlockAccessor(true, true); }

    /// <summary>Forget which chunks were looked at last. Call before every search.</summary>
    public void Begin() => ba.Begin();

    public bool HasExtra => Costs.Count > 0 || trouble.Count > 0;
    public float Extra(int x, int y, int z)
    {
        float c = trouble.Penalty(x, y, z, Dim);
        if (Costs.Count > 0) { low.Set(x, y, z); low.SetDimension(Dim); foreach (var f in Costs) c += f(low); }
        return c;
    }

    public NavCell Get(int x, int y, int z)
    {
        pos.Set(x, y, z); pos.SetDimension(Dim);
        var block = ba.GetBlock(pos, BlockLayersAccess.SolidBlocks);
        if (!ba.LastChunkLoaded) return y >= ba.MapSizeY ? NavCell.Air : NavCell.Closed;
        var fluid = ba.GetBlock(pos, BlockLayersAccess.Fluid);
        if (block.Id == 0 && fluid.Id == 0) return NavCell.Air;

        if (doors && GameDoors.LooksLikeDoor(block) && GameDoors.TryPlan(api, ba, block, pos, out var open, out var shut))
            return new NavCell(Convert(open), CellFlags.None, 0, Convert(shut));
        if (doors && GameDoors.TryHatch(ba, block, pos, out var lid)) return new NavCell(null, CellFlags.None, 0, Convert(lid), true);

        var raw = block.GetCollisionBoxes(ba, pos);
        float cost = 0; var flags = CellFlags.None;
        if (block.Id != 0) cost = Cost(block);
        if (fluid.Id != 0)
        {
            if (fluid.IsLiquid())
            {
                flags |= CellFlags.Liquid;
                if (fluid.Variant?["flow"] == "d") flags |= CellFlags.Falling;
                if (fluid.LiquidCode == "lava" || fluid.GetTraversalCost(pos, creature) > 10000f) flags |= CellFlags.Forbidden;
            }
            else if (raw == null || raw.Length == 0) raw = fluid.GetCollisionBoxes(ba, pos); // lake ice sits in the fluid layer
        }
        if (cost > 10000f) flags |= CellFlags.Forbidden;
        bool plain = fluid.Id == 0 && flags == CellFlags.None && ReferenceEquals(raw, block.CollisionBoxes) && !block.IsClimbable(pos);
        if (plain && shared.TryGetValue(block.Id, out var hit) && Math.Abs(hit.Cost - cost) < 1e-4f) return hit;
        if (Avoided(block)) flags |= CellFlags.Forbidden;
        if (!block.CanStep) flags |= CellFlags.NoStep;
        if (block.IsClimbable(pos)) flags |= CellFlags.Climbable;
        var cell = new NavCell(Convert(raw), flags, cost);
        if (plain && flags is CellFlags.None or CellFlags.NoStep) shared[block.Id] = cell;
        return cell;
    }

    float Cost(Block b)
    {
        float c = b.GetTraversalCost(pos, creature);
        if (creature == EnumAICreatureType.Humanoid) c -= 1; // 1 is this type's ordinary ground
        if (c > 10000f) return c;
        if (b.WalkSpeedMultiplier > 1.05f) return Math.Min(c, 0) - 0.25f; // people keep to roads
        return Math.Max(0, c) + Math.Clamp(1f - b.WalkSpeedMultiplier, 0, 1) * 1.5f;
    }

    bool Avoided(Block b)
    {
        if (b.Id == 0 || b.Code == null) return false;
        if (b.BlockMaterial == EnumBlockMaterial.Fire) return true;
        foreach (var w in avoid) if (WildcardUtil.Match(w.Contains(':') ? w : "*:" + w, b.Code.ToString())) return true;
        return false;
    }

    static Box[] Convert(Cuboidf[] c)
    {
        if (c == null || c.Length == 0) return null;
        var o = new List<Box>(c.Length);
        foreach (var b in c) if (b != null) o.Add(new Box(b.X1, b.Y1, b.Z1, b.X2, b.Y2, b.Z2));
        return o.Count == 0 ? null : o.ToArray();
    }

    public void Dispose() => ba.Dispose();
}

/// <summary>Remembers for a while where bodies got stuck and which doors refused to open, so the next route goes another way.</summary>
public sealed class TroubleMap
{
    readonly ConcurrentDictionary<(int, int, int, int), (float cost, long until)> spots = new();
    readonly ConcurrentDictionary<(string, int, int, int, int), long> denied = new();
    public bool AnyDenied => !denied.IsEmpty;
    static long Now => Environment.TickCount64;
    public int Count => spots.Count;
    public float Penalty(int x, int y, int z, int dim) => !spots.IsEmpty && spots.TryGetValue((x, y, z, dim), out var s) && s.until > Now ? s.cost : 0;
    public void Report(int x, int y, int z, int dim, float cost = 6, int seconds = 45) =>
        spots.AddOrUpdate((x, y, z, dim), (cost, Now + seconds * 1000L), (_, o) => (Math.Min(60, (o.until > Now ? o.cost : 0) + cost), Now + seconds * 1000L));
    public void Deny(string who, DoorRef d, int dim, int seconds = 300) => denied[(who, d.X, d.Y, d.Z, dim)] = Now + seconds * 1000L;
    public bool DoorDenied(string who, int x, int y, int z, int dim) => !denied.IsEmpty && denied.TryGetValue((who, x, y, z, dim), out long t) && t > Now;
    public void Sweep()
    {
        foreach (var k in spots) if (k.Value.until <= Now) spots.TryRemove(k.Key, out _);
        foreach (var k in denied) if (k.Value <= Now) denied.TryRemove(k.Key, out _);
    }
}
