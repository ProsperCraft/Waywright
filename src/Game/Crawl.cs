using System.Reflection;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;

namespace Waywright;

/// <summary>Lets companions with a player body crawl, the way players do with the Crawl&amp;Dive mod. Does nothing when that mod is not there.</summary>
static class Crawl
{
    const int Source = 1; static MethodInfo down, up;
    public static bool Available => down != null && up != null;

    public static void Look(ICoreAPI api)
    {
        down = up = null; if (!api.ModLoader.IsModEnabled("crawlanddive")) return;
        var t = AccessTools.TypeByName("CrawlAndDive.PlayerDims"); if (t == null) return;
        var sig = new[] { typeof(Entity), typeof(int) }; down = AccessTools.Method(t, "Activate", sig); up = AccessTools.Method(t, "Deactivate", sig);
    }

    /// <summary>The body's standing height, whatever it is doing right now.</summary>
    public static double Tall(EntityAgent e) => e.Attributes.HasAttribute("crawlanddive:baseCol") ? e.Attributes.GetFloat("crawlanddive:baseCol") : e.Properties.CollisionBoxSize.Y;

    public static void Set(EntityAgent e, bool crawl)
    {
        (crawl ? down : up).Invoke(null, new object[] { e, Source });
        if (crawl) e.StartAnimation("Crawl"); else e.StopAnimation("Crawl");
    }
}
