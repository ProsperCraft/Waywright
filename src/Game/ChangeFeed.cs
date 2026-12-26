using System.Collections.Concurrent;
using HarmonyLib;
using Vintagestory.API.MathTools;
using Vintagestory.Server;

namespace Waywright;

/// <summary>
/// Hears about every block the server changes and passes the positions on to whoever keeps a map. The hooks only note
/// the position; all thinking happens on the listener's own thread.
/// </summary>
public static class ChangeFeed
{
    public sealed class Listener
    {
        internal readonly ConcurrentQueue<(int x, int y, int z)> Queue = new(); internal volatile bool Overrun;
        /// <summary>Takes one change (y includes the dimension). Restart is set when too many were missed to keep up.</summary>
        public bool Next(out int x, out int y, out int z, out bool restart)
        {
            x = y = z = 0; restart = false;
            if (Overrun) { Queue.Clear(); Overrun = false; restart = true; return true; }
            if (!Queue.TryDequeue(out var c)) return false;
            (x, y, z) = c; return true;
        }
    }
    static Listener[] listeners = Array.Empty<Listener>();
    public static Listener Listen() { var l = new Listener(); lock (typeof(ChangeFeed)) listeners = listeners.Append(l).ToArray(); return l; }
    public static void Reset() => listeners = Array.Empty<Listener>();

    /// <summary>Returns false when this game version has changed too much; maps must then not be kept.</summary>
    public static bool Install(Harmony h)
    {
        var t = typeof(ServerWorldMap); var me = typeof(ChangeFeed); var pos = new[] { typeof(BlockPos), typeof(bool) };
        var all = new (System.Reflection.MethodInfo what, string how)[]
        {
            (AccessTools.Method(t, "SendSetBlock"), nameof(ByXyz)), (AccessTools.Method(t, "SendExchangeBlock"), nameof(ByXyz)),
            (AccessTools.Method(t, "MarkBlockModified", pos), nameof(ByPos)),
            (AccessTools.Method(t, "MarkBlockDirty", new[] { typeof(BlockPos), typeof(Action) }), nameof(ByPos)),
            (AccessTools.Method(t, "MarkBlockDirty", new[] { typeof(BlockPos), typeof(Vintagestory.API.Common.IPlayer) }), nameof(ByPos)),
            (AccessTools.Method(t, "MarkBlockEntityDirty"), nameof(ByPos)), (AccessTools.Method(t, "SendBlockUpdateBulkMinimal"), nameof(ByBulk)),
        };
        if (all.Any(a => a.what == null)) return false;
        foreach (var (what, how) in all) h.Patch(what, postfix: new HarmonyMethod(me, how));
        return true;
    }

    static void ByXyz(int posX, int posY, int posZ) => Tell(posX, posY, posZ);
    static void ByPos(BlockPos pos) => Tell(pos.X, pos.InternalY, pos.Z);
    static void ByBulk(Dictionary<BlockPos, Vintagestory.API.Common.BlockUpdate> updates) { foreach (var p in updates.Keys) Tell(p.X, p.InternalY, p.Z); }
    static void Tell(int x, int y, int z)
    {
        foreach (var l in listeners) if (!l.Overrun) { l.Queue.Enqueue((x, y, z)); if ((x & 63) == 0 && l.Queue.Count > 200_000) l.Overrun = true; }
    }
}
