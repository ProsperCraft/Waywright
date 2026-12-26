namespace Waywright;

/// <summary>
/// Moves the NPC's real collision box along a straight line the way the game's physics would: it steps up onto
/// ledges no higher than its step height, falls off edges, and bumps into anything else. Heights are exact, so a
/// path block (15/16 high) is a different floor from a full block.
/// </summary>
public sealed class BodySim
{
    const double Eps = 1e-3, Stride = 0.2;
    public readonly NavAgent A;
    /// <summary>Set once any road surface has been walked on.</summary>
    public bool SawRoad;
    /// <summary>Set once the search has touched the edge of the loaded world.</summary>
    public bool SawUnknown;
    readonly NavMap map;

    public BodySim(NavMap map, NavAgent agent) { this.map = map; A = agent; }

    public static int Floor(double v) { int i = (int)v; return v < i ? i - 1 : i; }
    public NavCell Cell(int x, int y, int z) => map.Cell(x, y, z);

    /// <summary>True when the standing body would overlap something solid. Also reports closed doors it would pass through.</summary>
    public bool Blocked(double x, double feet, double z, double height, double half, List<DoorRef> doors, ref bool door)
    {
        double x1 = x - half + Eps, x2 = x + half - Eps, z1 = z - half + Eps, z2 = z + half - Eps, y1 = feet + Eps, y2 = feet + height - Eps;
        int cx1 = Floor(x1), cx2 = Floor(x2), cz1 = Floor(z1), cz2 = Floor(z2), cy1 = Floor(y1) - 1, cy2 = Floor(y2);
        for (int cy = cy1; cy <= cy2; cy++)
            for (int cx = cx1; cx <= cx2; cx++)
                for (int cz = cz1; cz <= cz2; cz++)
                {
                    var c = Cell(cx, cy, cz);
                    if (cy > cy1 && c.Has(CellFlags.Forbidden)) return true;
                    foreach (ref readonly var b in c.Boxes.AsSpan())
                        if (cx + b.X1 < x2 && cx + b.X2 > x1 && cy + b.Y1 < y2 && cy + b.Y2 > y1 && cz + b.Z1 < z2 && cz + b.Z2 > z1) return true;
                    if (c.Shut == null) continue;
                    foreach (ref readonly var b in c.Shut.AsSpan())
                        if (cx + b.X1 < x2 && cx + b.X2 > x1 && cy + b.Y1 < y2 && cy + b.Y2 > y1 && cz + b.Z1 < z2 && cz + b.Z2 > z1)
                        {
                            door = true;
                            if (doors != null) { var d = new DoorRef(cx, cy, cz); if (!doors.Contains(d)) doors.Add(d); }
                            break;
                        }
                }
        return false;
    }

    public bool Blocked(double x, double feet, double z) { bool d = false; return Blocked(x, feet, z, A.Height, A.HalfWidth, null, ref d); }

    /// <summary>The highest surface under the footprint between the two heights, or NaN.</summary>
    public double Support(double x, double z, double top, double bottom, double half, out NavCell on)
    {
        double x1 = x - half + Eps, x2 = x + half - Eps, z1 = z - half + Eps, z2 = z + half - Eps, best = double.NaN; on = null;
        int cx1 = Floor(x1), cx2 = Floor(x2), cz1 = Floor(z1), cz2 = Floor(z2);
        for (int cy = Floor(top + Eps); cy >= Floor(bottom) - 1; cy--)
        {
            if (best >= cy + 1.5) break; // nothing further down can be higher
            for (int cx = cx1; cx <= cx2; cx++)
                for (int cz = cz1; cz <= cz2; cz++)
                {
                    var c = Cell(cx, cy, cz);
                    foreach (ref readonly var b in c.Floor.AsSpan())
                    {
                        double t = cy + b.Y2;
                        if (t <= top + Eps && t >= bottom - Eps && !(t <= best) && cx + b.X1 < x2 && cx + b.X2 > x1 && cz + b.Z1 < z2 && cz + b.Z2 > z1) { best = t; on = c; }
                    }
                }
        }
        return best;
    }

    /// <summary>Feet height while floating here, or NaN when the water is shallow enough to stand in or there is none.</summary>
    double Float(double x, double feet, double z, double floor)
    {
        int cx = Floor(x), cz = Floor(z), y = Floor(feet + 0.6);
        for (int i = 0; i < 2 + (int)A.MaxFall && !Holds(cx, y, cz); i++) { y--; if (y + 1 <= floor) return double.NaN; }
        if (!Holds(cx, y, cz) || Cell(cx, y, cz).Has(CellFlags.Forbidden)) return double.NaN;
        while (Holds(cx, y + 1, cz)) y++;
        return floor >= y - Eps ? double.NaN : y;
    }
    /// <summary>Water that carries a body. A waterfall does not: one walks or falls through it.</summary>
    bool Holds(int x, int y, int z) { var c = Cell(x, y, z); return c.Has(CellFlags.Liquid) && !c.Has(CellFlags.Falling); }

    public bool OnLadder(double x, double feet, double z)
    {
        if (!A.Climbs) return false;
        int cx = Floor(x), cz = Floor(z);
        return Cell(cx, Floor(feet + 0.01), cz).Has(CellFlags.Climbable) || Cell(cx, Floor(feet - 0.02), cz).Has(CellFlags.Climbable);
    }

    /// <summary>Whether it would fit here with its head down.</summary>
    public bool FitsLow(double x, double feet, double z) { bool d = false; return A.Duck > 0 && !Blocked(x, feet, z, A.Height - A.Duck, A.DuckHalf, null, ref d); }

    /// <summary>Finds where the body stands at a spot, looking a little up and further down.</summary>
    public double Stand(double x, double y, double z, double up, double down, bool low = false)
    {
        for (double top = y + up; ;)
        {
            double s = Support(x, z, top, y - down, low ? A.DuckHalf : A.HalfWidth, out _);
            if (double.IsNaN(s)) break;
            if (low ? FitsLow(x, s, z) : !Blocked(x, s, z)) return s;
            top = s - 0.02;
        }
        double f = A.Swims ? Float(x, y, z, double.NegativeInfinity) : double.NaN;
        return !double.IsNaN(f) && !Blocked(x, f, z) ? f : double.NaN;
    }

    public struct Move { public double Feet, Cost; public MoveKind Kind; public bool Door, Duck; }
    /// <summary>Set when the last Walk failed only because of something at head height.</summary>
    public bool HeadOnly;

    /// <summary>Ordinary ground at exactly this height with nothing at all standing on it.</summary>
    bool Plain(int x, double feet, int z, out NavCell ground)
    {
        int y = Floor(feet - 0.01); ground = Cell(x, y, z);
        if (!ground.Ground || ground.Has(CellFlags.Forbidden | CellFlags.Liquid | CellFlags.Climbable) || Math.Abs(y + ground.Boxes[0].Y2 - feet) > Eps) return false;
        for (int cy = y + 1; cy < feet + A.Height; cy++) if (!Cell(x, cy, z).Empty) return false;
        return true;
    }

    bool Open(int x1, int x2, int z1, int z2, double feet)
    {
        for (int x = x1; x <= x2; x++) for (int z = z1; z <= z2; z++) if (!Plain(x, feet, z, out _)) return false;
        return true;
    }

    /// <summary>Quick answer for a step between the middles of two neighbouring blocks on level, open ground. False means: use Walk.</summary>
    public bool Stroll(int x, double feet, int z, int dx, int dz, out Move m)
    {
        m = new Move { Feet = feet, Kind = MoveKind.Walk };
        if (A.HalfWidth > 0.5 || !Plain(x, feet, z, out var a) || !Plain(x + dx, feet, z + dz, out var b)) return false;
        if (dx != 0 && dz != 0 && (!Plain(x + dx, feet, z, out _) || !Plain(x, feet, z + dz, out _))) return false;
        if (a.Cost < 0 || b.Cost < 0) SawRoad = true;
        double len = dx != 0 && dz != 0 ? 1.41421356 : 1;
        m.Cost = len * (1 + (a.Cost + b.Cost) / 2);
        return true;
    }

    /// <summary>Walks the body from one spot to another. False when it cannot get there in a straight line.</summary>
    public bool Walk(double x, double feet, double z, double tx, double tz, out Move m, List<DoorRef> doors = null, double margin = 0, bool duck = false)
    {
        m = new Move { Feet = feet, Kind = MoveKind.Walk, Duck = duck }; HeadOnly = false; double tall = duck ? A.Height - A.Duck : A.Height;
        double dx = tx - x, dz = tz - z, len = Math.Sqrt(dx * dx + dz * dz), half = duck ? A.DuckHalf : A.HalfWidth + margin;
        int n = Math.Max(1, (int)Math.Ceiling(len / Stride));
        bool held = OnLadder(x, feet, z), swim = Holds(Floor(x), Floor(feet + 0.01), Floor(z));
        bool hot = OverHazard(x, feet, z); // already on the edge of something nasty: let it leave
        double px = x, pz = z, cur = feet, step = len / n; int fx1 = int.MinValue, fx2 = 0, fz1 = 0, fz2 = 0; double flatAt = double.NaN;
        for (int i = 1; i <= n; i++)
        {
            double qx = x + dx * i / n, qz = z + dz * i / n;
            // Level, open ground under and around the whole body: nothing to work out.
            if (!held && !swim && !hot)
            {
                int gx1 = Floor(qx - half + Eps), gx2 = Floor(qx + half - Eps), gz1 = Floor(qz - half + Eps), gz2 = Floor(qz + half - Eps);
                bool same = gx1 == fx1 && gx2 == fx2 && gz1 == fz1 && gz2 == fz2 && flatAt == cur;
                if (same || Open(gx1, gx2, gz1, gz2, cur))
                {
                    fx1 = gx1; fx2 = gx2; fz1 = gz1; fz2 = gz2; flatAt = cur;
                    float c = Cell(Floor(qx), Floor(cur - 0.01), Floor(qz)).Cost;
                    if (c != 0) { if (c < 0) SawRoad = true; m.Cost += step * c; }
                    px = qx; pz = qz; continue;
                }
            }
            double rise = swim ? Math.Max(A.MaxRise, 1.05) : A.MaxRise;
            double s = Support(qx, qz, cur + rise, cur - A.MaxFall, half, out var on);
            if (A.Swims)
            {
                double f = Float(qx, cur, qz, double.IsNaN(s) ? double.NegativeInfinity : s);
                if (!double.IsNaN(f)) { if (f > cur + 1) m.Cost += (f - cur) * 3; s = f; on = null; m.Kind = MoveKind.Swim; m.Cost += step * 4; swim = true; }
                else if (on != null) swim = false;
            }
            bool ladder = OnLadder(qx, cur, qz);
            if ((double.IsNaN(s) || s < cur - 0.3) && (ladder || held)) { s = cur; on = null; m.Kind = MoveKind.Climb; m.Cost += step; }
            else held = false;
            if (double.IsNaN(s)) return false;
            if (s > cur + Eps)
            {
                if (on != null && on.Has(CellFlags.NoStep)) return false;
                if (s - cur > A.Step + Eps && !swim) { m.Kind = MoveKind.Jump; m.Cost += 1.5; }
                // The physics lifts the body in place first, then lets it move over the ledge. Tight stairs leave no room for
                // guessing where that is: find the spot where the foot meets the step.
                double near = 0, far = 1;
                for (int k = 0; k < 6; k++) { double mid = (near + far) / 2; if (Support(px + (qx - px) * mid, pz + (qz - pz) * mid, cur + rise, cur - A.MaxFall, half, out _) > cur + Eps) far = mid; else near = mid; }
                px += (qx - px) * near; pz += (qz - pz) * near;
                if (Blocked(px, s + 0.03, pz, tall, half, doors, ref m.Door)) return Head(px, s + 0.03, cur, pz, duck);
            }
            else if (s < cur - Eps)
            {
                // Passes over the edge at the old height, then falls through everything in between. On tight stairs it has to
                // start falling right at the edge, before its head reaches the lower ceiling.
                double ex = qx, ez = qz;
                if (Blocked(ex, s, ez, cur - s + tall, half, doors, ref m.Door))
                {
                    double near = 0, far = 1;
                    for (int k = 0; k < 6; k++) { double mid = (near + far) / 2, hs = Support(px + (qx - px) * mid, pz + (qz - pz) * mid, cur + Eps, cur - A.MaxFall, half, out _); if (double.IsNaN(hs) || hs < cur - Eps) far = mid; else near = mid; }
                    ex = px + (qx - px) * far; ez = pz + (qz - pz) * far;
                    if (Blocked(ex, s, ez, cur - s + tall, half, doors, ref m.Door)) return Head(ex, s, cur, ez, duck);
                }
                if (cur - s > A.Step) { if (m.Kind == MoveKind.Walk) m.Kind = MoveKind.Drop; m.Cost += 1 + (cur - s); }
            }
            if (Blocked(qx, s, qz, tall, half, doors, ref m.Door)) return Head(qx, s, cur, qz, duck);
            if (on != null) { if (!hot && OverHazard(qx, s, qz)) return false; if (on.Cost < 0) SawRoad = true; m.Cost += step * on.Cost; }
            cur = s; px = qx; pz = qz;
        }
        if (held && !OnLadder(tx, cur, tz)) return false; // still hanging in the air
        m.Feet = cur; m.Cost += len;
        if (m.Door) m.Cost += 2;
        if (duck) m.Cost += Blocked(tx, cur, tz) ? 4 : 2; // head down all the way through a low passage is no fun
        return true;
    }

    /// <summary>Would a smaller body have fitted, either up on the ledge or still on the old level beside it?</summary>
    bool Head(double x, double feet, double level, double z, bool duck)
    {
        if (duck || A.Duck <= 0) return false;
        HeadOnly = FitsLow(x, feet, z) || (feet != level && FitsLow(x, level, z)); return false;
    }

    /// <summary>True when any part of the footprint hangs over lava, fire or the like.</summary>
    bool OverHazard(double x, double feet, double z)
    {
        int y = Floor(feet - 0.05), x1 = Floor(x - A.HalfWidth), x2 = Floor(x + A.HalfWidth), z1 = Floor(z - A.HalfWidth), z2 = Floor(z + A.HalfWidth);
        for (int cx = x1; cx <= x2; cx++) for (int cz = z1; cz <= z2; cz++) if (Cell(cx, y, cz).Has(CellFlags.Forbidden)) return true;
        return false;
    }

    /// <summary>True when stepping off to that side would be a dangerous fall, or land in something nasty.</summary>
    public bool Ledge(double x, double feet, double z) => !Safe(x, feet, z) && LedgeSlow(x, feet, z);
    bool Safe(double x, double feet, double z) { var c = Cell(Floor(x), Floor(feet - 0.05), Floor(z)); return c.Ground && !c.Has(CellFlags.Forbidden | CellFlags.Liquid); }
    bool LedgeSlow(double x, double feet, double z) => Cell(Floor(x), Floor(feet - 0.05), Floor(z)).Has(CellFlags.Forbidden) || double.IsNaN(Support(x, z, feet + A.Step, feet - A.MaxFall, 0.1, out _)) && !Cell(Floor(x), Floor(feet - 0.5), Floor(z)).Has(CellFlags.Liquid);

    /// <summary>Like Ledge, but also true at the water's edge: nothing to fear, just nowhere to cut a corner.</summary>
    public bool Edge(double x, double feet, double z) => !Safe(x, feet, z) && EdgeSlow(x, feet, z);
    bool EdgeSlow(double x, double feet, double z) =>
        LedgeSlow(x, feet, z) || (Cell(Floor(x), Floor(feet - 0.5), Floor(z)).Has(CellFlags.Liquid) && double.IsNaN(Support(x, z, feet + A.Step, feet - 0.4, 0.1, out _)));

    public bool InLiquid(double x, double feet, double z) => Cell(Floor(x), Floor(feet + 0.01), Floor(z)).Has(CellFlags.Liquid);
}
