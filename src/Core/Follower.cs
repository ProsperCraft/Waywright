namespace Waywright;

public enum FollowState { Moving, Arrived, EndOfPartial, Blocked }

/// <summary>Where to head right now.</summary>
public struct Steering
{
    public FollowState State;
    /// <summary>Unit direction to move in, and the vertical direction while climbing or swimming.</summary>
    public double DirX, DirZ, DirY;
    public MoveKind Kind;
    /// <summary>Lower the head on this leg.</summary>
    public bool Duck;
    /// <summary>Blocks left along the route.</summary>
    public double Remaining;
    /// <summary>Slow down below 1 for tight corners.</summary>
    public double Pace;
}

/// <summary>Keeps a body on its route. Feed it the position each tick; it never touches the game itself.</summary>
public sealed class Follower
{
    public readonly Route Route;
    public int Next { get; private set; } = 1;
    readonly double[] left;
    readonly double reach;
    double bestLeft = double.MaxValue; long bestAt; bool begun;
    /// <summary>Milliseconds without getting closer before the route counts as blocked.</summary>
    public int Patience = 1500;

    public Follower(Route route, double reach)
    {
        Route = route; this.reach = reach;
        var p = route.Points; left = new double[Math.Max(1, p.Count)];
        for (int i = p.Count - 2; i >= 0; i--) left[i] = left[i + 1] + Dist(p[i], p[i + 1]);
    }

    static double Dist(RoutePoint a, RoutePoint b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z)) + Math.Abs(a.Y - b.Y) * 0.5;

    public Steering Update(double x, double y, double z, long nowMs)
    {
        var p = Route.Points; var s = new Steering { Pace = 1 };
        if (!begun) { begun = true; bestAt = nowMs; }
        while (Next < p.Count && Passed(p[Next - 1], p[Next], Next + 1 < p.Count ? p[Next + 1] : null, x, y, z)) Next++;
        if (Next >= p.Count) { s.State = Route.Status == RouteStatus.Partial ? FollowState.EndOfPartial : FollowState.Arrived; return s; }

        var a = p[Next - 1]; var b = p[Next];
        double toX = b.X - x, toZ = b.Z - z, h = Math.Sqrt(toX * toX + toZ * toZ);
        s.Remaining = left[Next] + h + Math.Abs(b.Y - y) * 0.5;
        if (Route.Status == RouteStatus.Complete && s.Remaining <= reach && Math.Abs(p[^1].Y - y) < 0.8) { s.State = FollowState.Arrived; return s; }

        if (s.Remaining < bestLeft - 0.12) { bestLeft = s.Remaining; bestAt = nowMs; }
        else if (nowMs - bestAt > Patience) { s.State = FollowState.Blocked; return s; }

        s.Kind = b.Kind; s.Duck = b.Duck;
        if (b.Kind == MoveKind.Climb && Math.Abs(b.Y - a.Y) > 0.3)
        {
            // Line up with the ladder, then go straight up or down.
            if (h > 0.05) { s.DirX = toX / h * Math.Min(1, h * 4); s.DirZ = toZ / h * Math.Min(1, h * 4); }
            s.DirY = h > 0.25 ? 0 : Math.Sign(b.Y - y);
            return s;
        }
        // Aim a little ahead on the line itself, so a nudge sideways is corrected instead of carried along.
        double lx = b.X - a.X, lz = b.Z - a.Z, l2 = lx * lx + lz * lz, l = Math.Sqrt(l2);
        if (l > 0.05)
        {
            double t = ((x - a.X) * lx + (z - a.Z) * lz) / l2;
            double ahead = Math.Clamp(t + 0.6 / l, 0, 1);
            toX = a.X + lx * ahead - x; toZ = a.Z + lz * ahead - z; h = Math.Sqrt(toX * toX + toZ * toZ);
        }
        if (h > 1e-4) { s.DirX = toX / h; s.DirZ = toZ / h; }
        s.DirY = Math.Clamp(b.Y - y, -1, 1);
        if (Next == p.Count - 1 && h < 0.6) s.Pace = Math.Max(0.35, h / 0.6);
        return s;
    }

    static bool Passed(RoutePoint a, RoutePoint b, RoutePoint c, double x, double y, double z)
    {
        bool climb = b.Kind == MoveKind.Climb && Math.Abs(b.Y - a.Y) > 0.3;
        if (climb) return b.Y > a.Y ? y >= b.Y - 0.01 : y <= b.Y + 0.05;
        if (Math.Abs(y - b.Y) > (b.Kind == MoveKind.Swim ? 1.0 : 0.55)) return false;
        double dx = b.X - x, dz = b.Z - z, d2 = dx * dx + dz * dz;
        if (d2 < 0.0144) return true;
        double lx = b.X - a.X, lz = b.Z - a.Z, l = Math.Sqrt(lx * lx + lz * lz);
        double beyond = l < 1e-6 ? 0 : -(dx * lx + dz * lz) / l;
        if (beyond >= -0.03 && d2 < 0.36) return true;
        // Carrying straight on: no need to touch the point itself.
        if (c == null || c.Kind == MoveKind.Climb || d2 > 0.09) return false;
        double nx = c.X - b.X, nz = c.Z - b.Z, n = Math.Sqrt(nx * nx + nz * nz);
        return l > 1e-6 && n > 1e-6 && (lx * nx + lz * nz) / (l * n) > 0.9;
    }
}
