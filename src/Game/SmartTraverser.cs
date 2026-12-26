using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.Essentials;

namespace Waywright;

/// <summary>
/// Drop-in replacement for the game's WaypointsTraverser. AI tasks keep calling NavigateTo, NavigateTo_Async and
/// WalkTowards and get the same callbacks; the route and the walking come from Waywright.
/// </summary>
public class SmartTraverser : WaypointsTraverser
{
    public readonly Navigator Nav; readonly float minTurn, maxTurn;
    Action onGoal, onStuck, onNoPath; bool asked;
    /// <summary>Why the last walk ended early.</summary>
    public string LastProblem => Nav.Problem;

    public SmartTraverser(EntityAgent entity, EnumAICreatureType type, WaywrightSystem sys, NavProfile profile) : base(entity, type)
    {
        Nav = sys.NavigatorFor(entity, profile); Nav.RouteFound += () => OnFoundPath?.Invoke();
        var t = entity.Properties.Server?.Attributes?.GetTreeAttribute("pathfinder");
        minTurn = (float)(t?.GetDecimal("minTurnAnglePerSec", 250) ?? 250); maxTurn = (float)(t?.GetDecimal("maxTurnAnglePerSec", 450) ?? 450);
    }

    // Tasks move this object to steer a walk in progress, read it after the walk has ended, and wait for Ready before
    // looking at the outcome, so all three have to keep working whatever state the walk is in.
    public override Vec3d CurrentTarget => asked ? target : base.CurrentTarget;
    public override bool Ready => asked ? !Nav.Planning || Nav.Route != null : base.Ready;

    bool Go(Vec3d target, float movingSpeed, float targetDistance, Action goalReached, Action stuck, Action noPath, int searchDepth, double flee, EnumAICreatureType? type, bool leg = false)
    {
        if (Nav.Active && Nav.Planning && ReferenceEquals(this.target, target) && flee <= 0) return false; // already on it
        Nav.Creature = creatureType = type ?? creatureType;
        // Kept by reference on purpose: some tasks update the vector they passed in.
        this.target = target; asked = true;
        OnGoalReached = onGoal = goalReached; OnStuck = onStuck = stuck; onNoPath = noPath;
        Nav.Speed = this.movingSpeed = movingSpeed; TargetDistance = targetDistance;
        curTurnRadPerSec = (minTurn + (float)entity.World.Rand.NextDouble() * (maxTurn - minTurn)) * 0.87266463f;
        // The caller's search depth is tuned for the old search, which stops early on purpose for idle animals.
        int nodes = Math.Min(Nav.Profile.MaxNodes, Math.Max(1500, searchDepth * 2));
        if (flee > 0) Nav.Flee(target, flee, nodes); else Nav.Start(target, targetDistance, nodes, leg);
        Active = true; entity.Controls.Forward = true; entity.ServerControls.Forward = true;
        return true;
    }

    public override bool NavigateTo(Vec3d target, float movingSpeed, float targetDistance, Action OnGoalReached, Action OnStuck, Action onNoPath = null, bool giveUpWhenNoPath = false, int searchDepth = 999, int mhdistanceTolerance = 0, EnumAICreatureType? creatureType = null)
        => Go(target, movingSpeed, targetDistance, OnGoalReached, OnStuck, onNoPath, searchDepth, 0, creatureType);

    public override bool NavigateTo_Async(Vec3d target, float movingSpeed, float targetDistance, Action OnGoalReached, Action OnStuck, Action onNoPath = null, int searchDepth = 999, int mhdistanceTolerance = 0, EnumAICreatureType? creatureType = null)
        => Go(target, movingSpeed, targetDistance, OnGoalReached, OnStuck, onNoPath, searchDepth, 0, creatureType);

    public override bool FleeFrom(Vec3d target, float movingSpeed, float fleedistance, Action OnGoalReached, Action OnStuck, Action onNoPath = null, bool giveUpWhenNoPath = false, int searchDepth = 999, EnumAICreatureType? creatureType = null)
        => Go(target, movingSpeed, 1, OnGoalReached, OnStuck, onNoPath, searchDepth, fleedistance, creatureType);

    public override bool Flee_Async(Vec3d fleeFromPos, float fleeDistance, float movingSpeed, Action OnGoalReached, Action OnStuck, Action onNoPath = null, int searchDepth = 999, EnumAICreatureType? creatureType = null)
        => Go(fleeFromPos, movingSpeed, 1, OnGoalReached, OnStuck, onNoPath, searchDepth, fleeDistance, creatureType);

    /// <summary>Callers use this for short straight legs. A leg that turns out not to be straight is planned like any other walk.</summary>
    public override bool WalkTowards(Vec3d target, float movingSpeed, float targetDistance, Action OnGoalReached, Action OnStuck, EnumAICreatureType creatureType = EnumAICreatureType.Default)
        => Go(target, movingSpeed, targetDistance, OnGoalReached, OnStuck, null, 2000, 0, null, true);

    /// <summary>Carries on towards CurrentTarget with the same callbacks, also after the walk had ended.</summary>
    public override void Retarget() { if (asked) { Nav.Retarget(); Active = true; } else base.Retarget(); }

    public override void Stop() { Nav.Stop(); entity.Controls.FlyVector.Set(0, 0, 0); base.Stop(); }

    public override void OnGameTick(float dt)
    {
        if (!asked) { base.OnGameTick(dt); return; }
        if (!Active) return;
        switch (Nav.Tick(out var s))
        {
            case NavStatus.Walking: Move(s, dt); break;
            case NavStatus.Waiting: entity.Controls.WalkVector.Set(0, 0, 0); entity.Controls.FlyVector.Set(0, 0, 0); break;
            case NavStatus.Arrived: Stop(); onGoal?.Invoke(); break;
            case NavStatus.Stuck: Stop(); onStuck?.Invoke(); break;
            case NavStatus.NoRoute: Stop(); (onNoPath ?? onStuck)?.Invoke(); break;
        }
    }

    void Move(in Steering s, float dt)
    {
        var c = entity.MountedOn == null ? entity.Controls : entity.MountedOn.Controls;
        if (c == null) return;
        float pace = movingSpeed * GlobalConstants.OverallSpeedMultiplier;
        if (s.DirX * s.DirX + s.DirZ * s.DirZ > 0.01)
        {
            float turn = GameMath.AngleRadDistance(entity.Pos.Yaw, (float)Math.Atan2(s.DirX, s.DirZ));
            float max = curTurnRadPerSec * dt * GlobalConstants.OverallSpeedMultiplier * Math.Max(movingSpeed, .02f);
            entity.Pos.Yaw = (entity.Pos.Yaw + GameMath.Clamp(turn, -max, max)) % GameMath.TWOPI;
            // Turn first, then go: walks the planned line exactly instead of swinging wide off a bridge.
            pace *= Math.Abs(turn) > 1.2f ? 0.15f : 1f / Math.Max(1f, Math.Abs(turn) * 1.5f);
        }
        if (s.Kind == MoveKind.Climb && (entity.Controls.IsClimbing || Math.Abs(s.DirY) > 0))
        {
            float v = Math.Max(movingSpeed, .02f) * GlobalConstants.OverallSpeedMultiplier;
            c.WalkVector.Set(s.DirX * v, s.DirY * v, s.DirZ * v);
            return;
        }
        pace *= (float)s.Pace;
        c.WalkVector.Set(s.DirX * pace, 0, s.DirZ * pace);
        if (entity.Swimming) c.FlyVector.Set(c.WalkVector.X, entity.CollidedHorizontally ? .05 : .03, c.WalkVector.Z);
        else c.FlyVector.Set(0, 0, 0);
    }
}
