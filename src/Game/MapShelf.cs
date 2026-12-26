using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace Waywright;

/// <summary>The maps one thread keeps: one for every kind of body in every dimension.</summary>
public sealed class MapShelf : IDisposable
{
    readonly System.Func<int, EnumAICreatureType, bool, GameWorld> open; readonly ChangeFeed.Listener changes; readonly int limit;
    readonly Dictionary<(int, EnumAICreatureType, bool, (int, int, int, int, int, int, int, bool, bool, bool)), (NavMap map, long used)> maps = new(); long uses;
    /// <summary>Changes is null when they cannot be followed; maps are then started over for every search.</summary>
    public MapShelf(System.Func<int, EnumAICreatureType, bool, GameWorld> open, ChangeFeed.Listener changes, int limit = 8) { this.open = open; this.changes = changes; this.limit = limit; }

    /// <summary>Whether maps are kept, so that a search can be paused for another.</summary>
    public bool Kept => changes != null;
    public int Count => maps.Count; public long Places => maps.Values.Sum(m => (long)m.map.NodeCount);

    /// <summary>The map for this kind of body, brought up to date. Between: another search on these maps is only paused, so nothing may be dropped or changed.</summary>
    public NavMap For(int dim, EnumAICreatureType type, bool doors, NavAgent body, IReadOnlyList<System.Func<BlockPos, float>> costs, bool between = false)
    {
        if (!between) { foreach (var m in maps.Values) ((GameWorld)m.map.World).Begin(); Update(); }
        var key = (dim, type, doors, body.Shape);
        if (!maps.TryGetValue(key, out var hit))
        {
            if (maps.Count >= limit && !between) { var old = maps.MinBy(m => m.Value.used); ((GameWorld)old.Value.map.World).Dispose(); maps.Remove(old.Key); }
            hit.map = new NavMap(open(dim, type, doors), body);
        }
        if (changes == null) hit.map.Clear();
        maps[key] = (hit.map, ++uses);
        ((GameWorld)hit.map.World).Costs = costs;
        return hit.map;
    }

    void Update()
    {
        if (changes == null) return;
        while (changes.Next(out int x, out int y, out int z, out bool restart))
        {
            if (restart) { foreach (var m in maps.Values) m.map.Clear(); continue; }
            int dim = y / BlockPos.DimensionBoundary; y %= BlockPos.DimensionBoundary;
            foreach (var m in maps.Values) if (((GameWorld)m.map.World).Dim == dim) m.map.Changed(x, y, z);
        }
    }
    public void Clear() { foreach (var m in maps.Values) m.map.Clear(); }
    public void Dispose() { foreach (var m in maps.Values) ((GameWorld)m.map.World).Dispose(); maps.Clear(); }
}
