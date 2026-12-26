using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Server;

namespace Waywright;

/// <summary>Who is near whom: one shared look at everybody a few times a second, instead of every walker asking for itself. Main thread only.</summary>
public sealed class Neighbours
{
    readonly ICoreServerAPI api; readonly Dictionary<long, List<EntityAgent>> cells = new(); readonly Stack<List<EntityAgent>> spare = new(); long at = -1000;
    public Neighbours(ICoreServerAPI api) => this.api = api;
    static long Key(int x, int z, int dim) => ((long)(x & 0xFFFFFFF) << 36) | ((long)(z & 0xFFFFFFF) << 8) | (uint)(dim & 255);

    void Look()
    {
        long now = api.World.ElapsedMilliseconds;
        if (now - at < 90) return;
        at = now;
        foreach (var l in cells.Values) { l.Clear(); spare.Push(l); }
        cells.Clear();
        foreach (var e in api.World.LoadedEntities.Values)
            if (e is EntityAgent a && a.Alive)
            {
                long k = Key((int)Math.Floor(a.Pos.X) >> 2, (int)Math.Floor(a.Pos.Z) >> 2, a.Pos.Dimension);
                if (!cells.TryGetValue(k, out var l)) cells[k] = l = spare.Count > 0 ? spare.Pop() : new();
                l.Add(a);
            }
    }

    /// <summary>Everyone else within reach, into the list given.</summary>
    public void Around(EntityAgent who, double r, double height, List<EntityAgent> into)
    {
        Look(); into.Clear(); var p = who.Pos;
        int x1 = (int)Math.Floor(p.X - r) >> 2, x2 = (int)Math.Floor(p.X + r) >> 2, z1 = (int)Math.Floor(p.Z - r) >> 2, z2 = (int)Math.Floor(p.Z + r) >> 2;
        for (int x = x1; x <= x2; x++)
            for (int z = z1; z <= z2; z++)
                if (cells.TryGetValue(Key(x, z, p.Dimension), out var l))
                    foreach (var o in l)
                    {
                        if (o.EntityId == who.EntityId || !o.Alive) continue;
                        double dx = o.Pos.X - p.X, dz = o.Pos.Z - p.Z;
                        if (dx * dx + dz * dz <= r * r && Math.Abs(o.Pos.Y - p.Y) <= height) into.Add(o);
                    }
    }
}

static class Distance
{
    public static double HorizontalSquareDistanceTo(this EntityPos p, double x, double z) => (p.X - x) * (p.X - x) + (p.Z - z) * (p.Z - z);
}
