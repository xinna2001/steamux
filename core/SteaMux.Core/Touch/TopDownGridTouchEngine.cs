namespace SteaMux.Core.Touch;

public readonly record struct GridCoord(int X, int Y)
{
    public int ManhattanDistanceTo(GridCoord other) =>
        Math.Abs(X - other.X) + Math.Abs(Y - other.Y);
}

public enum WorldTargetCategory
{
    EmptyPassableGround,
    ImpassableObstacle,
    CropOrSoilTile,
    StationaryMachineOrChest,
    MovingNpcOrAnimal,
    ResourceClumpOrMonster,
}

public enum RecommendedToolKind
{
    None,
    Hoe,
    WateringCan,
    Pickaxe,
    Axe,
    ScytheOrHarvest,
    MeleeWeapon,
    InteractHand,
}

public sealed record WorldTileInspection(
    GridCoord Tile,
    WorldTargetCategory Category,
    string? MovingEntityId,
    string? ContextActionLabelZh,
    RecommendedToolKind RecommendedTool);

public interface ITopDownWorldBinding
{
    int MapWidth { get; }
    int MapHeight { get; }
    bool IsTilePassable(GridCoord tile, int clearanceWidthTiles = 1);
    WorldTileInspection InspectTile(GridCoord tile);
    GridCoord? GetMovingEntityTile(string entityId);
    bool IsBlockingModalOrMinigameOpen { get; }
}

public enum LockedTargetMode
{
    None,
    FixedTileOnly,
    TrackMovingEntity,
}

public sealed record QueuedGridAction(
    GridCoord InitialTile,
    LockedTargetMode LockMode,
    string? TrackedEntityId,
    RecommendedToolKind Tool,
    string? ContextLabelZh);

public sealed record StackSplitSnapshot(
    int CurrentSelectedCount,
    int MaxAvailableCount,
    float FloatingBadgeOffsetYPt);

public enum ModTouchEntryCapability
{
    InheritsVanillaDirectTouch,
    OptionalPlayerBoundKey,
    UnsupportedNoTouchEntry,
}

public sealed record ModOptionalTriggerPolicy(
    string ModId,
    string DisplayTitle,
    ModTouchEntryCapability Capability,
    string? ExposedKeyCode,
    string? PlayerChosenTriggerGesture);

/// <summary>
/// Reusable Genre Kit #2: 2D Top-Down Sandbox Direct-Touch State Machine
/// (aligned with Android Stardew 1.6.15.2 reference behavior + Hitman 3 context-only actions).
/// Built-in to SteaMux engine bootstrapper — ALWAYS active even when all player mods are disabled!
/// </summary>
public sealed class TopDownGridTouchEngine
{
    public const double HoldToWalkThresholdSec = 0.35;
    public const double PinchReleaseCooldownSec = 0.22;
    public const int MaxActionQueueDepth = 8;
    public const float SplitCountBadgeAboveFingerOffsetPt = -56.0f;

    public bool IsBuiltInTouchAlwaysActive => true;
    public bool IsHoldToWalkActive { get; private set; }
    public bool IsPinchZoomActive { get; private set; }

    private readonly List<QueuedGridAction> _actionQueue = new();
    private readonly HashSet<int> _downFingers = new();
    private double _primaryDownSec;
    private GridCoord _primaryDownTile;
    private double _pinchCooldownUntilSec = -1.0;

    // Optional Mod Trigger Registry: 0 buttons shown by default unless player explicitly binds a key-capable mod!
    private readonly Dictionary<string, ModOptionalTriggerPolicy> _modPolicies = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<QueuedGridAction> ActionQueue => _actionQueue;

    public int VisibleModHudButtonCount => 0; // Strictly 0 permanent HUD clutter!

    public bool IsToolSwingSuppressedAt(double timestampSec) =>
        IsPinchZoomActive || timestampSec < _pinchCooldownUntilSec;

    public void RegisterModPolicy(ModOptionalTriggerPolicy policy)
    {
        if (policy.PlayerChosenTriggerGesture == "single-finger-double-tap")
        {
            throw new ArgumentException("单指双击禁止全局占用，以免与缩放或局内点按抢手势");
        }
        _modPolicies[policy.ModId] = policy;
    }

    public IReadOnlyList<ModOptionalTriggerPolicy> GetPlayerBoundDrawerEntries() =>
        _modPolicies.Values
            .Where(p => p.Capability == ModTouchEntryCapability.OptionalPlayerBoundKey &&
                        !string.IsNullOrWhiteSpace(p.ExposedKeyCode) &&
                        !string.IsNullOrWhiteSpace(p.PlayerChosenTriggerGesture))
            .OrderBy(p => p.ModId, StringComparer.OrdinalIgnoreCase)
            .ToList();

    public void OnFingerDown(int fingerId, GridCoord worldTile, double timestampSec, ITopDownWorldBinding world)
    {
        _downFingers.Add(fingerId);

        if (_downFingers.Count >= 2)
        {
            // Entering multi-finger pinch zoom: immediately cancel single-finger walk/tool queue!
            IsPinchZoomActive = true;
            IsHoldToWalkActive = false;
            _actionQueue.Clear();
            return;
        }

        if (world.IsBlockingModalOrMinigameOpen || timestampSec < _pinchCooldownUntilSec)
        {
            return;
        }

        _primaryDownSec = timestampSec;
        _primaryDownTile = worldTile;
        IsHoldToWalkActive = false;
    }

    public void OnFingerHoldTick(int fingerId, GridCoord currentFingerTile, double timestampSec, ITopDownWorldBinding world)
    {
        if (IsPinchZoomActive || !_downFingers.Contains(fingerId) || _downFingers.Count != 1)
        {
            return;
        }

        if (world.IsBlockingModalOrMinigameOpen || timestampSec < _pinchCooldownUntilSec)
        {
            return;
        }

        if ((timestampSec - _primaryDownSec) >= HoldToWalkThresholdSec)
        {
            // Seamless transition from tap-pathfinding to continuous Hold-to-Walk; clears queued discrete tiles
            IsHoldToWalkActive = true;
            _actionQueue.Clear();
            _primaryDownTile = currentFingerTile;
        }
    }

    public bool OnFingerUp(
        int fingerId,
        GridCoord releaseTile,
        double timestampSec,
        ITopDownWorldBinding world,
        bool appendToQueue = true)
    {
        _downFingers.Remove(fingerId);

        if (IsPinchZoomActive)
        {
            if (_downFingers.Count == 0)
            {
                IsPinchZoomActive = false;
                _pinchCooldownUntilSec = timestampSec + PinchReleaseCooldownSec;
            }
            return false; // NEVER swing tool when lifting pinch-zoom fingers!
        }

        if (IsHoldToWalkActive)
        {
            IsHoldToWalkActive = false;
            return false;
        }

        if (world.IsBlockingModalOrMinigameOpen || timestampSec < _pinchCooldownUntilSec)
        {
            return false;
        }

        var inspected = world.InspectTile(releaseTile);
        var lockMode = inspected.Category switch
        {
            WorldTargetCategory.MovingNpcOrAnimal => LockedTargetMode.TrackMovingEntity,
            _ => LockedTargetMode.FixedTileOnly,
        };

        var candidate = new QueuedGridAction(
            InitialTile: releaseTile,
            LockMode: lockMode,
            TrackedEntityId: lockMode == LockedTargetMode.TrackMovingEntity ? inspected.MovingEntityId : null,
            Tool: inspected.RecommendedTool,
            ContextLabelZh: inspected.ContextActionLabelZh);

        if (!appendToQueue)
        {
            _actionQueue.Clear();
        }

        // De-duplicate consecutive identical tiles (A -> B -> B -> C collapses cleanly to A -> B -> C!)
        if (_actionQueue.Count > 0)
        {
            var last = _actionQueue[^1];
            if (last.LockMode == candidate.LockMode &&
                last.InitialTile == candidate.InitialTile &&
                last.TrackedEntityId == candidate.TrackedEntityId)
            {
                return false;
            }
        }

        if (_actionQueue.Count >= MaxActionQueueDepth)
        {
            return false;
        }

        _actionQueue.Add(candidate);
        return true;
    }

    /// <summary>
    /// Resolves the live target and interaction rules for the head of the action queue.
    /// Ensures tapping a machine NEVER accidentally gifts an NPC who walked onto the machine's tile!
    /// </summary>
    public (GridCoord EffectiveTile, bool IgnorePassingNpcs, QueuedGridAction Action)? PeekResolvedHead(ITopDownWorldBinding world)
    {
        if (_actionQueue.Count == 0) return null;
        var head = _actionQueue[0];

        if (head.LockMode == LockedTargetMode.TrackMovingEntity && head.TrackedEntityId is not null)
        {
            var livePos = world.GetMovingEntityTile(head.TrackedEntityId);
            if (livePos is null)
            {
                _actionQueue.RemoveAt(0);
                return null;
            }
            return (livePos.Value, IgnorePassingNpcs: false, head);
        }

        return (head.InitialTile, IgnorePassingNpcs: true, head);
    }

    public QueuedGridAction? CompleteHeadAction()
    {
        if (_actionQueue.Count == 0) return null;
        var done = _actionQueue[0];
        _actionQueue.RemoveAt(0);
        return done;
    }

    /// <summary>
    /// Computes 4-directional A* path on the game's grid, respecting horse/mount clearance width
    /// and automatically stopping on an adjacent passable tile when targeting an impassable machine/crop/chest.
    /// </summary>
    public static IReadOnlyList<GridCoord> FindPathAStar(
        GridCoord start,
        GridCoord goal,
        ITopDownWorldBinding world,
        int clearanceWidthTiles = 1)
    {
        if (start == goal) return [start];

        var goalPassable = InBounds(goal, world) && world.IsTilePassable(goal, clearanceWidthTiles);
        var open = new PriorityQueue<GridCoord, int>();
        var cameFrom = new Dictionary<GridCoord, GridCoord>();
        var gScore = new Dictionary<GridCoord, int> { [start] = 0 };

        open.Enqueue(start, start.ManhattanDistanceTo(goal));
        ReadOnlySpan<(int Dx, int Dy)> dirs = [(1, 0), (-1, 0), (0, 1), (0, -1)];

        var visitedBudget = Math.Min(4096, world.MapWidth * world.MapHeight);
        var expanded = 0;

        while (open.Count > 0 && expanded < visitedBudget)
        {
            var current = open.Dequeue();
            expanded++;

            if (current == goal || (!goalPassable && current.ManhattanDistanceTo(goal) == 1))
            {
                return ReconstructPath(cameFrom, current);
            }

            var currentG = gScore[current];
            foreach (var (dx, dy) in dirs)
            {
                var next = new GridCoord(current.X + dx, current.Y + dy);
                if (!InBounds(next, world)) continue;
                if (!world.IsTilePassable(next, clearanceWidthTiles)) continue;

                var tentativeG = currentG + 1;
                if (!gScore.TryGetValue(next, out var prevG) || tentativeG < prevG)
                {
                    cameFrom[next] = current;
                    gScore[next] = tentativeG;
                    open.Enqueue(next, tentativeG + next.ManhattanDistanceTo(goal));
                }
            }
        }

        return [];
    }

    /// <summary>
    /// Accelerating press-and-hold stack splitter with live badge above fingertip so finger never covers count.
    /// </summary>
    public static StackSplitSnapshot ComputeAcceleratingStackSplit(double holdDurationSec, int maxStackCount)
    {
        if (maxStackCount <= 1 || holdDurationSec <= 0)
        {
            return new StackSplitSnapshot(Math.Min(1, Math.Max(0, maxStackCount)), maxStackCount, SplitCountBadgeAboveFingerOffsetPt);
        }

        var count = 1;
        // Phase 1 (0..0.8s): +1 every 0.16s (up to +5)
        var p1 = Math.Min(holdDurationSec, 0.80);
        count += (int)(p1 / 0.16);

        // Phase 2 (0.8..2.0s): +5 every 0.15s
        if (holdDurationSec > 0.80)
        {
            var p2 = Math.Min(holdDurationSec - 0.80, 1.20);
            count += (int)(p2 / 0.15) * 5;
        }

        // Phase 3 (>2.0s): +25 every 0.12s
        if (holdDurationSec > 2.00)
        {
            var p3 = holdDurationSec - 2.00;
            count += (int)(p3 / 0.12) * 25;
        }

        var clamped = Math.Clamp(count, 1, maxStackCount);
        return new StackSplitSnapshot(clamped, maxStackCount, SplitCountBadgeAboveFingerOffsetPt);
    }

    private static bool InBounds(GridCoord c, ITopDownWorldBinding w) =>
        c.X >= 0 && c.Y >= 0 && c.X < w.MapWidth && c.Y < w.MapHeight;

    private static List<GridCoord> ReconstructPath(Dictionary<GridCoord, GridCoord> cameFrom, GridCoord end)
    {
        var path = new List<GridCoord> { end };
        var cur = end;
        while (cameFrom.TryGetValue(cur, out var prev))
        {
            path.Add(prev);
            cur = prev;
        }
        path.Reverse();
        return path;
    }
}
