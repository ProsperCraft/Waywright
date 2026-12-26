using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.API.Util;
using Vintagestory.GameContent;

namespace Waywright;

/// <summary>How a kind of NPC gets around. Match is an entity code wildcard such as "mymod:worker-*".</summary>
public sealed class NavProfile
{
    public string Match = "";
    public bool Enabled = true;
    [JsonConverter(typeof(StringEnumConverter))]
    public DoorPolicy Doors = DoorPolicy.Unclaimed;
    public bool Swims = true, Climbs = true;
    /// <summary>Deepest drop it will take on purpose. 0 works it out from the entity's own fall damage setting.</summary>
    public double MaxFall = 0;
    /// <summary>How far it lowers its head, in blocks, where a ceiling is only just too low, such as on steep stairs. Player bodies crouch as far as players can, or crawl where the Crawl&amp;Dive mod is installed. 0 turns it off.</summary>
    public double Duck = 0.45;
    /// <summary>Widest gap, in blocks, that a player body (a companion) jumps across. NPCs with ordinary AI never do, so a two block moat still keeps them out. 0 turns it off.</summary>
    public int Leap = 2;
    /// <summary>Search effort per route. Higher finds longer detours.</summary>
    public int MaxNodes = 6000;

    public NavAgent AgentFor(EntityAgent e)
    {
        var box = e.OriginCollisionBox ?? e.CollisionBox; var ph = e.GetBehavior<EntityBehaviorControlledPhysics>();
        bool player = e is EntityPlayer; double tall = player ? Crawl.Tall(e) : box.YSize; // a player's own box shrinks while crouching
        double fall = MaxFall > 0 ? MaxFall : e.Properties.FallDamage ? 3 : 8;
        return new NavAgent
        {
            HalfWidth = Math.Max(box.XSize, box.ZSize) / 2, Height = tall, Step = ph?.StepHeight ?? 0.6,
            Swims = Swims && e.Properties.Habitat != EnumHabitat.Air, Climbs = Climbs && e.Properties.CanClimb, MaxFall = fall,
            // A player's jump peaks near 1.3. Snow on a ledge puts it 1.19 above a path.
            Jump = player ? 1.2 : 0, Leap = player ? Math.Clamp(Leap, 0, 2) : 0, DucksNarrow = !player,
            Duck = Duck <= 0 || e.AdjustCollisionBoxToAnimation ? 0 : player ? tall * (Crawl.Available ? 0.495 : 0.195) : Math.Clamp(Duck, 0, tall * 0.4),
        };
    }
}

public sealed class WaywrightConfig
{
    /// <summary>Checked top to bottom; the first match wins. Anything not matched keeps the game's own pathfinding.</summary>
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public List<NavProfile> Profiles = new()
    {
        new() { Match = "hearthandhold:villager*", Doors = DoorPolicy.Unclaimed },
        new() { Match = "holdfast:*", Doors = DoorPolicy.Any },
        new() { Match = "*:villager*", Doors = DoorPolicy.Unclaimed },
    };
    /// <summary>Also use it for every other entity whose AI is set to the Humanoid creature type. These never open doors.</summary>
    public bool AllHumanoidAi = true;
    /// <summary>One is plenty for hundreds of NPCs.</summary>
    public int WorkerThreads = 1;
    /// <summary>Block codes nobody walks into, on top of lava and fire.</summary>
    public string[] AvoidBlocks = { "fire", "fire-*", "ember", "lava*", "metalspikes*", "caltrops*" };
}
