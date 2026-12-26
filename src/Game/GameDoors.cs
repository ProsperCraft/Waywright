using System.Reflection;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace Waywright;

public enum DoorPolicy
{
    /// <summary>Closed doors are walls.</summary>
    Never,
    /// <summary>Opens doors except in land claims whose owner has not allowed everyone to use things.</summary>
    Unclaimed,
    /// <summary>Opens any door that is not locked. For NPCs that live in player towns.</summary>
    Any,
}

/// <summary>Opens the doors a route goes through and closes them again afterwards. Main thread only, except the planning methods.</summary>
public sealed class GameDoors
{
    static readonly FieldInfo boxesOpened = AccessTools.Field(typeof(BEBehaviorDoor), "boxesOpened"), boxesClosed = AccessTools.Field(typeof(BEBehaviorDoor), "boxesClosed");
    sealed class Held { public long Until; public int Dim; public readonly HashSet<long> Users = new(); }

    readonly ICoreServerAPI api; readonly Dictionary<DoorRef, Held> held = new(); readonly ModSystemBlockReinforcement locks;
    public int OpenCount => held.Count;
    public GameDoors(ICoreServerAPI api) { this.api = api; locks = api.ModLoader.GetModSystem<ModSystemBlockReinforcement>(); }

    public static bool LooksLikeDoor(Block b) => b is BlockMultiblock || b is BlockBaseDoor || b.HasBehavior<BlockBehaviorDoor>() || b.HasBehavior<BlockBehaviorTrapDoor>() || IsGate(b);
    static bool IsGate(Block b) => b.Code != null && b.Variant.ContainsKey("state") && b.Code.Path.Contains("gate");

    static BEBehaviorDoor At(IBlockAccessor ba, Block block, BlockPos p) =>
        ba.GetBlockEntity(block is BlockMultiblock m ? p.AddCopy(m.OffsetInv) : p)?.GetBehavior<BEBehaviorDoor>();

    static BEBehaviorTrapDoor HatchAt(IBlockAccessor ba, Block block, BlockPos p) => block.HasBehavior<BlockBehaviorTrapDoor>() ? ba.GetBlockEntity(p)?.GetBehavior<BEBehaviorTrapDoor>() : null;
    /// <summary>A closed trapdoor lying flat that opens by hand. Open ones are simply whatever boxes they have.</summary>
    public static bool TryHatch(IBlockAccessor ba, Block block, BlockPos pos, out Cuboidf[] shut)
    {
        shut = null; var h = HatchAt(ba, block, pos);
        if (h == null || h.Opened || !block.GetBehavior<BlockBehaviorTrapDoor>().handopenable) return false;
        shut = h.ColSelBoxes; return shut is { Length: 1 } && shut[0].YSize < 0.4f && shut[0].XSize > 0.9f && shut[0].ZSize > 0.9f;
    }

    /// <summary>For a door that works by hand, the collision boxes this position has while it is open and while it is closed.</summary>
    public static bool TryPlan(ICoreAPI api, IBlockAccessor ba, Block block, BlockPos pos, out Cuboidf[] open, out Cuboidf[] shut)
    {
        open = shut = null;
        var door = block is BlockBaseDoor ? null : At(ba, block, pos);
        if (door != null)
        {
            // A crude door can break when used, and that code path needs a player.
            if (door.StoryLockedCode != null || !door.doorBh.handopenable || door.Block.Attributes["breakOnTriggerChance"].AsFloat() > 0) return false;
            open = (Cuboidf[])boxesOpened.GetValue(door); shut = (Cuboidf[])boxesClosed.GetValue(door);
            if (open == null || shut == null) return false;
            if (block is BlockMultiblock mb && door.doorBh.width > 1)
            {
                // A wide door sweeps over four columns, and which of them it fills depends on whether it is open.
                bool Is(Vec3i a) => mb.OffsetInv.X == a.X && mb.OffsetInv.Z == a.Z;
                if (Is(door.getAdjacentOffset(-1, -1))) return false;
                if (Is(door.getAdjacentOffset(-1))) open = null;
                if (Is(door.getAdjacentOffset(0, -1))) shut = null;
            }
            return true;
        }
        var other = OtherState(api, block, "closed", "opened");
        if (other != null) { open = other.CollisionBoxes; shut = block.CollisionBoxes; return true; }
        other = OtherState(api, block, "opened", "closed");
        if (other != null) { open = block.CollisionBoxes; shut = other.CollisionBoxes; return true; }
        return false;
    }

    static Block OtherState(ICoreAPI api, Block b, string from, string to)
    {
        if (b.Variant?["state"] != from) return null;
        var o = api.World.GetBlock(b.CodeWithVariant("state", to));
        return o == null || o.Id == 0 ? null : o;
    }

    /// <summary>Whether this entity may use the door: not locked, and allowed by the claim rules.</summary>
    public bool MayUse(Entity who, DoorRef d, int dim, DoorPolicy policy)
    {
        if (policy == DoorPolicy.Never) return false;
        var p = new BlockPos(d.X, d.Y, d.Z, dim); var block = api.World.BlockAccessor.GetBlock(p);
        if (block is BlockMultiblock m) p = p.AddCopy(m.OffsetInv);
        // Companions with a player body have the rights of that player, keys included.
        if (who is EntityPlayer ep && ep.Player != null) return locks?.IsLockedForInteract(p, ep.Player) != true && api.World.Claims.TestAccess(ep.Player, p, EnumBlockAccessFlags.Use) == EnumWorldAccessResponse.Granted;
        if (locks?.GetReinforcment(p)?.Locked == true) return false;
        if (policy == DoorPolicy.Any) return true;
        var claims = api.World.Claims.Get(p);
        return claims == null || claims.All(c => c.AllowUseEveryone || c.OwnedByEntityId != 0);
    }

    public bool? IsOpen(DoorRef d, int dim)
    {
        var p = new BlockPos(d.X, d.Y, d.Z, dim); var block = api.World.BlockAccessor.GetBlock(p);
        var door = At(api.World.BlockAccessor, block, p);
        if (door != null) return door.Opened;
        var hatch = HatchAt(api.World.BlockAccessor, block, p); if (hatch != null) return hatch.Opened;
        return block.Variant?["state"] switch { "opened" => true, "closed" => false, _ => null };
    }

    bool Set(DoorRef d, int dim, bool open)
    {
        var p = new BlockPos(d.X, d.Y, d.Z, dim); var ba = api.World.BlockAccessor; var block = ba.GetBlock(p);
        var door = At(ba, block, p);
        if (door != null) { if (door.Opened != open) door.ToggleDoorState(null, open); return door.Opened == open; }
        var hatch = HatchAt(ba, block, p);
        if (hatch != null) { if (hatch.Opened != open) hatch.ToggleDoorState(null, open); return hatch.Opened == open; }
        if (block is BlockBaseDoor bd)
        {
            var args = new TreeAttribute(); args.SetBool("opened", open);
            bd.Activate(api.World, new Caller { Type = EnumCallerType.Block, Pos = p.ToVec3d() }, new BlockSelection { Position = p, Block = block, HitPosition = new Vec3d(.5, .5, .5), Face = BlockFacing.NORTH }, args);
            Sound(p); return IsOpen(d, dim) == open;
        }
        var other = OtherState(api, block, open ? "closed" : "opened", open ? "opened" : "closed");
        if (other == null) return false;
        ba.ExchangeBlock(other.Id, p); Sound(p); return true;
    }

    void Sound(BlockPos p) => api.World.PlaySoundAt(new AssetLocation("sounds/block/door"), p.X + .5, p.InternalY + .5, p.Z + .5, null, true, 16, .5f);

    /// <summary>Opens a closed door for someone about to walk through. Doors that were already open are left as found.</summary>
    public bool Open(Entity who, DoorRef d, int dim, DoorPolicy policy)
    {
        var state = IsOpen(d, dim);
        if (state == null) return true; // the door is gone
        if (held.TryGetValue(d, out var h)) { h.Users.Add(who.EntityId); h.Until = api.World.ElapsedMilliseconds + 8000; if (state == true) return true; }
        else if (state == true) return true;
        if (!MayUse(who, d, dim, policy) || !Set(d, dim, true)) return false;
        if (h == null) held[d] = h = new Held { Dim = dim, Until = api.World.ElapsedMilliseconds + 8000 };
        h.Users.Add(who.EntityId);
        return true;
    }

    public void Done(Entity who, DoorRef d) { if (held.TryGetValue(d, out var h)) h.Users.Remove(who.EntityId); }

    /// <summary>Closes doors nobody is using any more, once the doorway is empty.</summary>
    public void Tick()
    {
        if (held.Count == 0) return;
        long now = api.World.ElapsedMilliseconds;
        foreach (var (d, h) in held.ToArray())
        {
            if (h.Users.Count > 0 && now < h.Until) continue;
            if (IsOpen(d, h.Dim) == true)
            {
                var mid = new Vec3d(d.X + .5, d.Y + .5 + h.Dim * BlockPos.DimensionBoundary, d.Z + .5);
                if (api.World.GetEntitiesAround(mid, 1.1f, 2f, e => e is EntityAgent && e.Alive).Length > 0) continue;
                Set(d, h.Dim, false);
            }
            held.Remove(d);
        }
    }

    public void CloseAll() { foreach (var (d, h) in held) if (IsOpen(d, h.Dim) == true) Set(d, h.Dim, false); held.Clear(); }
}
