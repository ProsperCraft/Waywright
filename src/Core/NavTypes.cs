namespace Waywright;

/// <summary>A collision box in block-local coordinates.</summary>
public readonly struct Box
{
    public readonly float X1, Y1, Z1, X2, Y2, Z2;
    public Box(float x1, float y1, float z1, float x2, float y2, float z2)
    { X1 = Math.Min(x1, x2); Y1 = Math.Min(y1, y2); Z1 = Math.Min(z1, z2); X2 = Math.Max(x1, x2); Y2 = Math.Max(y1, y2); Z2 = Math.Max(z1, z2); }
}

[Flags]
public enum CellFlags : byte
{
    None = 0,
    /// <summary>Chunk not loaded, or never to be entered (lava, fire, a lit pit kiln).</summary>
    Forbidden = 1,
    /// <summary>The body may not step onto this block (fences).</summary>
    NoStep = 2,
    Liquid = 4,
    Climbable = 8,
    /// <summary>Together with Liquid: water on its way down. It does not carry a body.</summary>
    Falling = 16,
}

/// <summary>What the planner needs to know about one block position. Immutable, so instances are shared between positions and threads.</summary>
public sealed class NavCell
{
    public static readonly NavCell Air = new(null, CellFlags.None, 0);
    /// <summary>Not loaded, so not known.</summary>
    public static readonly NavCell Closed = new(null, CellFlags.Forbidden, 0);

    /// <summary>Collision boxes. For a door the mover may open, these are the boxes it has once open.</summary>
    public readonly Box[] Boxes;
    /// <summary>Set only for doors the mover may open: the boxes it has while closed. The same whether it is open or closed right now.</summary>
    public readonly Box[] Shut;
    public readonly CellFlags Flags;
    /// <summary>Extra cost of walking on or through this block; negative on roads.</summary>
    public readonly float Cost;
    /// <summary>One box covering the whole block horizontally, starting at the bottom: ordinary ground, a slab, a path.</summary>
    public readonly bool Ground;
    public readonly bool Full, Empty;
    /// <summary>A trapdoor the mover may open, closed right now: floor to walk over, and a way through for whoever is on the ladder below.</summary>
    public readonly bool Hatch;
    /// <summary>The boxes a body can stand on.</summary>
    public Box[] Floor => Hatch ? Shut : Boxes;

    public NavCell(Box[] boxes, CellFlags flags, float cost, Box[] shut = null, bool hatch = false)
    {
        Boxes = boxes ?? Array.Empty<Box>(); Flags = flags; Cost = cost; Shut = shut; Hatch = hatch;
        Ground = Boxes.Length == 1 && shut == null && Boxes[0] is { X1: <= 0, Y1: <= 0, Z1: <= 0, X2: >= 1, Y2: <= 1, Z2: >= 1 };
        Full = Ground && Boxes[0].Y2 == 1;
        Empty = Boxes.Length == 0 && shut == null && flags == CellFlags.None;
    }
    public bool Has(CellFlags f) => (Flags & f) != 0;
    /// <summary>Whether two cells mean the same to a walker.</summary>
    public static bool Same(NavCell a, NavCell b) => ReferenceEquals(a, b) || (a.Flags == b.Flags && a.Hatch == b.Hatch && Math.Abs(a.Cost - b.Cost) < 1e-4f && Same(a.Boxes, b.Boxes) && Same(a.Shut, b.Shut));
    static bool Same(Box[] a, Box[] b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a == null || b == null || a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++) if (a[i].X1 != b[i].X1 || a[i].Y1 != b[i].Y1 || a[i].Z1 != b[i].Z1 || a[i].X2 != b[i].X2 || a[i].Y2 != b[i].Y2 || a[i].Z2 != b[i].Z2) return false;
        return true;
    }
}

/// <summary>Read access to the world for one search. Implementations need not be thread safe; each worker owns one.</summary>
public interface INavWorld
{
    NavCell Get(int x, int y, int z);
    /// <summary>Extra cost learned at run time, for example where others recently got stuck.</summary>
    float Extra(int x, int y, int z);
    /// <summary>False when Extra would return 0 everywhere, so it need not be asked.</summary>
    bool HasExtra => true;
}

/// <summary>The body that has to fit along the route and what it can do.</summary>
public sealed class NavAgent
{
    public double HalfWidth = 0.3, Height = 1.75;
    /// <summary>Highest ledge the body walks up without jumping (the physics behaviour's stepHeight).</summary>
    public double Step = 1.01;
    /// <summary>Highest ledge it can reach by jumping; 0 for bodies that never jump.</summary>
    public double Jump = 0;
    public double MaxFall = 3;
    /// <summary>Widest gap, in blocks, that it jumps across with a run-up. 0 for bodies that never do.</summary>
    public int Leap = 0;
    /// <summary>How far it can lower its head to pass under something, such as the ceiling of a steep stairway. 0 for bodies that cannot.</summary>
    public double Duck = 0;
    /// <summary>Half its width with the shoulders pulled in. A stairway with two blocks of headroom needs this too.</summary>
    public double DuckHalf => DucksNarrow ? Math.Min(HalfWidth, 0.24) : HalfWidth;
    /// <summary>False for player bodies: they crouch, but stay as wide as they are.</summary>
    public bool DucksNarrow = true;
    public bool Swims = true, Climbs = true;
    public double MaxRise => Math.Max(Step, Jump);
    /// <summary>Equal for bodies that can share a NavMap.</summary>
    public (int, int, int, int, int, int, int, bool, bool, bool) Shape => ((int)Math.Round(HalfWidth * 1000), (int)Math.Round(Height * 1000), (int)Math.Round(Step * 1000), (int)Math.Round(Jump * 1000), (int)Math.Round(MaxFall * 1000), (int)Math.Round(Duck * 1000), Leap, Swims, Climbs, DucksNarrow);
}

public enum MoveKind : byte { Walk, Jump, Drop, Climb, Swim, Leap }

public readonly struct DoorRef : IEquatable<DoorRef>
{
    public readonly int X, Y, Z;
    public DoorRef(int x, int y, int z) { X = x; Y = y; Z = z; }
    public bool Equals(DoorRef o) => X == o.X && Y == o.Y && Z == o.Z;
    public override bool Equals(object o) => o is DoorRef d && Equals(d);
    public override int GetHashCode() => HashCode.Combine(X, Y, Z);
}

/// <summary>One leg of a route: walk from the previous point to this one.</summary>
public sealed class RoutePoint
{
    public double X, Y, Z;
    public MoveKind Kind;
    /// <summary>The body has to lower its head on the way here.</summary>
    public bool Duck;
    /// <summary>Closed doors the body passes through on the way to this point. Doors merely nearby are never listed.</summary>
    public List<DoorRef> Doors;
}

public enum RouteStatus { Complete, Partial, None }

public sealed class Route
{
    /// <summary>With several goals: the index of the one this route leads to, or -1.</summary>
    public int Goal = -1;
    public RouteStatus Status = RouteStatus.None;
    /// <summary>Starts with where the body stood when the search ran.</summary>
    public List<RoutePoint> Points = new();
    public double Cost;
    public int Explored;
    public double Milliseconds;
    public string Reason = "";
    internal bool Doorway, ToGoal;
    /// <summary>The body stood where it cannot fit, such as half inside a block. The route begins at the nearest place where it can.</summary>
    public bool Wedged;
    /// <summary>Stopped by MaxNodes: a larger search might still find the way.</summary>
    public bool Limit;
    /// <summary>No way was found, and the search had to pass by a door that is locked or claimed against this body.</summary>
    public bool Shut;
    /// <summary>The search ran out of effort or of loaded world, not of options: searching again from the end may get further.</summary>
    public bool More;
}

public sealed class NavQuery
{
    public double X, Y, Z, GoalX, GoalY, GoalZ;
    /// <summary>Several places that would all do. The one with the shortest way there wins; Route.Goal says which. Replaces GoalX, GoalY and GoalZ.</summary>
    public (double X, double Y, double Z)[] Goals;
    public NavAgent Agent = new();
    /// <summary>How close counts as there when the goal itself cannot be stood on.</summary>
    public double Reach = 1.6;
    public int MaxNodes = 6000;
    /// <summary>When set, the goal position is something to get away from by at least this many blocks.</summary>
    public double FleeDistance;
    /// <summary>Places to avoid if possible, such as people standing still.</summary>
    public List<(double x, double y, double z)> Crowd;
    /// <summary>Doors this body has found it may not use. Null when there are none.</summary>
    public System.Func<DoorRef, bool> DoorDenied;
    /// <summary>Called now and then during a long search, for others to use the same map in between. Returns whether anyone did.</summary>
    internal System.Func<bool> Between;
}
