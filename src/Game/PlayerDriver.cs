using Vintagestory.API.Common;

namespace Waywright;

/// <summary>
/// Works a player body's movement keys along a route: for companions that are players to the game rather than AI
/// creatures. Call Drive once per physics step, before CalcMovementVectors and SimPhysics.
/// </summary>
public sealed class PlayerDriver
{
    const float MaxTurn = 10f * ((float)Math.PI / 180f);
    readonly EntityPlayer entity; int held;
    public readonly Navigator Nav;
    /// <summary>Run on longer stretches.</summary>
    public bool MaySprint = true;

    RoutePoint leapFrom, leapTo; long leapAt; string took; bool backing;
    /// <summary>In the air over a gap. Letting go of the keys now means falling in: keep calling Drive until this is false, whatever else has come up.</summary>
    public bool Leaping => leapTo != null;

    public PlayerDriver(EntityPlayer entity, Navigator nav) { this.entity = entity; Nav = nav; nav.Speed = 0.05f; }

    /// <summary>Sets the movement keys and turns the body. Keys are released whenever the status is not Walking.</summary>
    public NavStatus Drive()
    {
        var c = entity.Controls;
        // A jump is finished before anything else is listened to: a new goal, a new route, or being close enough already.
        if (Leaping && Fly(c)) return NavStatus.Walking;
        var status = Nav.Tick(out var s);
        c.Forward = c.Backward = c.Left = c.Right = c.Jump = c.Sprint = c.Sneak = false;
        if (status != NavStatus.Walking) return status;
        double l = Math.Sqrt(s.DirX * s.DirX + s.DirZ * s.DirZ); float off = 0;
        if (l > 0.05)
        {
            float want = (float)Math.Atan2(s.DirX, s.DirZ); off = Wrap(want - entity.Pos.Yaw);
            float yaw = Wrap(entity.Pos.Yaw + Math.Clamp(off, -MaxTurn, MaxTurn));
            entity.Pos.Yaw = yaw; entity.Pos.HeadYaw = 0; entity.BodyYaw = yaw; entity.WalkYaw = yaw;
        }
        bool facing = l > 0.05 && Math.Abs(off) < 0.6;
        var pts = Nav.Route.Points; var next = pts[Math.Min(Nav.NextPoint, pts.Count - 1)];
        if (s.Kind == MoveKind.Climb && Math.Abs(next.Y - entity.Pos.Y) > 0.02 && Math.Abs(s.DirY) > 0)
        {
            // Jump climbs, sneak descends; steer only when drifting off the ladder.
            if (s.DirY > 0) c.Jump = true; else c.Sneak = true;
            c.Forward = facing && l > 0.4;
            return status;
        }
        if (s.Kind == MoveKind.Leap && Nav.NextPoint > 0)
        {
            var from = pts[Nav.NextPoint - 1]; double gx = next.X - from.X, gz = next.Z - from.Z, gap = Math.Sqrt(gx * gx + gz * gz);
            double along = ((entity.Pos.X - from.X) * gx + (entity.Pos.Z - from.Z) * gz) / gap, side = Math.Abs((entity.Pos.X - from.X) * gz - (entity.Pos.Z - from.Z) * gx) / gap;
            bool lined = l > 0.05 && Math.Abs(off) < 0.12 && side < 0.2;
            // Line up on the last block, run, and jump from the edge.
            c.Forward = lined || along < 0.1 && facing;
            c.Sprint = c.Forward && gap > 2.5;
            c.Jump = entity.OnGround && lined && along > 0.42 && along < 1;
            // A standing jump falls short: step back for a run-up. The planner made sure there is ground for it.
            double speed = (entity.Pos.Motion.X * gx + entity.Pos.Motion.Z * gz) / gap;
            if (along < -0.6 || along > 1 || !entity.OnGround) backing = false; else if (along > 0.42 && speed < (gap > 2.5 ? 0.075 : 0.045)) backing = true;
            // Wait for the lane to clear, well before the edge. If it does not, the route counts as blocked and another one is found.
            if (backing) { c.Forward = c.Sprint = c.Jump = false; c.Backward = Math.Abs(off) < 0.3; }
            else if (along > -0.8 && along < 0.3 && Nav.Taken(from, next)) c.Forward = c.Sprint = c.Jump = false;
            if (c.Jump) { leapFrom = from; leapTo = next; leapAt = entity.World.ElapsedMilliseconds; if (WaywrightSystem.Tracing) took = FormattableString.Invariant($"from {along:0.00} side {side:0.00} turn {off:0.00} speed {(entity.Pos.Motion.X * gx + entity.Pos.Motion.Z * gz) / gap:0.000} gap {gap:0.0}"); }
            return status;
        }
        c.Forward = facing;
        // Crouch a step early, it takes a moment.
        bool low = s.Duck || Nav.DuckSoon; c.Sneak = low && !Crawl.Available;
        double dx = next.X - entity.Pos.X, dz = next.Z - entity.Pos.Z, flat = Math.Sqrt(dx * dx + dz * dz);
        // Hopping through shallow water is quick, but it bounces past the turns: near one, wade along the bed.
        bool wade = flat < 2.5 && !entity.Swimming && s.Kind is (MoveKind.Walk or MoveKind.Drop) && entity.Pos.Y > next.Y - 0.3;
        if ((entity.FeetInLiquid || entity.Swimming) && !wade) c.Jump = true;
        else if (s.Kind == MoveKind.Jump) c.Jump = facing && entity.Pos.Y < next.Y - 0.02 && flat < 1.5;
        else
        {
            // Pushing against something the plan says is passable: a hop gets over the lip of a block.
            held = entity.CollidedHorizontally && entity.OnGround ? held + 1 : 0;
            if (held > 20) { c.Jump = true; held = 0; }
            c.Sprint = MaySprint && !low && s.Kind == MoveKind.Walk && s.Remaining > 8 && flat > 2.5 && Math.Abs(off) < 0.2;
        }
        return status;
    }

    /// <summary>Keeps going until over the other side. False once back on the ground.</summary>
    bool Fly(EntityControls c)
    {
        long t = entity.World.ElapsedMilliseconds - leapAt;
        if (t > 2000 || t > 150 && entity.OnGround || entity.Swimming || entity.Pos.Y < Math.Min(leapFrom.Y, leapTo.Y) - 1.3) 
        {
            if (WaywrightSystem.Tracing) entity.Api.Logger.Notification("[waywright] leap {0}: {1} after {2} ms, {3}", entity.Pos.Y < Math.Min(leapFrom.Y, leapTo.Y) - 0.6 ? "FELL" : "landed", entity.Pos.XYZ, t, took);
            leapFrom = leapTo = null; Nav.Landed(); return false;
        }
        double gx = leapTo.X - leapFrom.X, gz = leapTo.Z - leapFrom.Z, gap = Math.Sqrt(gx * gx + gz * gz), along = ((entity.Pos.X - leapFrom.X) * gx + (entity.Pos.Z - leapFrom.Z) * gz) / gap;
        if (WaywrightSystem.Tracing) took += FormattableString.Invariant($" | {t} {along:0.00} {entity.Pos.Y - leapFrom.Y:0.00}{(entity.OnGround ? "g" : "")}{(entity.CollidedHorizontally ? "c" : "")}");
        c.Backward = c.Left = c.Right = c.Sneak = false;
        c.Forward = along < gap - 0.25; c.Sprint = c.Forward && gap > 2.5; c.Jump = t < 150 && entity.OnGround;
        return true;
    }

    static float Wrap(float a) { while (a > Math.PI) a -= 2 * (float)Math.PI; while (a < -Math.PI) a += 2 * (float)Math.PI; return a; }
}
