using System;
using Server.Movement;
using Uohd.Movement;
using Uohd.WorldModels;

namespace Server.Engines.Pathing.Cache;

/// <summary>
/// Computes the 8-direction "can step" mask and destination Zs for a single cell from land and
/// statics alone. Uses the same solver as <see cref="MovementImpl"/> without the item and mobile collision
/// phases, which belong to the caller's dynamic-obstacle pass.
///
/// Multis (houses, boats) are excluded from the static bake because they are dynamic content;
/// cells they cover route to the live movement path via <see cref="StepCache"/>'s multi halo.
/// <see cref="ComputeMultiMaskAt"/> is the opt-in exception for those cells.
///
/// Each call bakes both rule sets: walker (canSwim=false, cantWalk=false) and swim-only
/// (canSwim=true, cantWalk=true). Diagonal corner-cut is not applied — callers hold the partner
/// bits in the same mask byte and combine them at query time.
/// </summary>
public static class StepProbe
{
    private static readonly WalkerCapabilities Walker = new(MoveProfile.StaticProbe);

    /// <summary>
    /// Writes the surface Zs at (x, y) a default walker can actually stand on into
    /// <paramref name="zs"/>, ascending, and returns the count. A candidate surface — the
    /// walkable land centre, or any walkable static's top — qualifies only if a PersonHeight
    /// envelope above it is clear of impassable statics.
    ///
    /// The clearance test is what makes this the exact set of standing Zs the slow path can
    /// resolve to: it drops surfaces a creature cannot occupy, like the land beneath a sewer
    /// walkway or a low bridge. That in turn means two surviving surfaces are always at least
    /// PersonHeight apart (an upper surface any closer would have taken the lower one's
    /// clearance away), so one ascending pass with a duplicate skip suffices.
    ///
    /// The baker anchors each cell here so static-over-land geometry — walkways, bridges, raised
    /// foundations, upper floors — bakes at the Z a creature stands on rather than the land average.
    /// </summary>
    public static int ComputeStandableSurfaceZs(Map map, int x, int y, Span<sbyte> zs)
    {
        var source = new ServerColumnSource(map, staticOnly: true, includeMultis: false);
        if (!source.TryGetColumn(x, y, out var column)) { return 0; }

        var candidates = new SurfaceVisitor();
        if (!column.IsIgnored && !column.IsImpassable)
        {
            candidates.Zs[candidates.Count++] = column.AverageZ;
        }
        source.Visit(column, ColumnPass.Support, ref candidates);
        Span<int> cand = candidates.Zs;
        var count = candidates.Count;
        var footprints = new ServerFootprintSource();
        if (count == 0)
        {
            return 0;
        }

        cand[..count].Sort();

        var n = 0;
        for (var i = 0; i < count && n < zs.Length; i++)
        {
            var cz = (sbyte)TileMovementSolver.ClampProbeZ(cand[i]);
            if (n > 0 && zs[n - 1] == cz)
            {
                continue;
            }
            // Standable iff the creature's PersonHeight body envelope above this surface is
            // free of impassable statics. The surface itself never blocks (its top == cz,
            // which is the envelope floor, not inside it).
            if (!TileMovementSolver.IsOk(ref source, ref footprints, column, cz, cz + Walker.PersonHeight, Walker, FineTarget.None))
            {
                continue;
            }
            zs[n++] = cz;
        }

        return n;
    }

    public static StepMask ComputeMaskAt(Map map, int x, int y, sbyte sourceZ) =>
        ComputeMaskCore(map, x, y, sourceZ, includeMultis: false);

    /// <summary>
    /// Multi-aware counterpart to <see cref="ComputeMaskAt"/>, for cells a multi covers or
    /// neighbours: folds house/boat component tiles into the same surface/step logic. Builds the
    /// whole 8-direction mask in one pass, where the slow path would run CheckMovement eight times.
    /// </summary>
    public static StepMask ComputeMultiMaskAt(Map map, int x, int y, sbyte sourceZ) =>
        ComputeMaskCore(map, x, y, sourceZ, includeMultis: true);

    /// <summary>
    /// Shared 8-direction mask builder behind <see cref="ComputeMaskAt"/> and
    /// <see cref="ComputeMultiMaskAt"/>. <paramref name="includeMultis"/> is the only difference:
    /// it swaps the tile source to GetStaticAndMultiTiles so house and boat components participate.
    /// </summary>
    private static StepMask ComputeMaskCore(Map map, int x, int y, sbyte sourceZ, bool includeMultis)
    {
        if (map == null || map == Map.Internal)
        {
            return default;
        }

        var source = new ServerColumnSource(map, staticOnly: true, includeMultis: includeMultis);
        var footprints = new ServerFootprintSource();
        var walk = new WalkerCapabilities(MoveProfile.StaticProbe, includeMultis: includeMultis,
            strictImpassableWetLand: true);
        var swim = new WalkerCapabilities(MoveProfile.StaticProbe, swimState: new SwimState(true, false, true, false),
            cantWalk: true, includeMultis: includeMultis, strictImpassableWetLand: true);
        var origin = new MoveRequest(x, y, sourceZ, 0);
        var walkStart = TileMovementSolver.GetStartZ(ref source, origin, walk);
        var swimStart = TileMovementSolver.GetStartZ(ref source, origin, swim);

        byte walkMask = 0;
        byte wetMask = 0;
        Span<sbyte> walkZs = stackalloc sbyte[8];
        Span<sbyte> swimZs = stackalloc sbyte[8];
        // stackalloc is not zero-initialized, and the loop below writes a slot only where the
        // step succeeds, so blocked directions would otherwise carry stack garbage.
        walkZs.Clear();
        swimZs.Clear();

        for (var d = 0; d < 8; d++)
        {
            var request = new MoveRequest(x, y, sourceZ, d);
            var dry = TileMovementSolver.EvaluateDestination(ref source, ref footprints, request, walkStart, walk);
            if (dry.Success)
            {
                walkMask |= (byte)(1 << d);
                walkZs[d] = (sbyte)dry.StandingZ;
            }

            var wet = TileMovementSolver.EvaluateDestination(ref source, ref footprints, request, swimStart, swim);
            if (wet.Success)
            {
                wetMask |= (byte)(1 << d);
                swimZs[d] = (sbyte)wet.StandingZ;
            }
        }

        return new StepMask(
            walkMask, wetMask,
            walkZs[0], walkZs[1], walkZs[2], walkZs[3],
            walkZs[4], walkZs[5], walkZs[6], walkZs[7],
            swimZs[0], swimZs[1], swimZs[2], swimZs[3],
            swimZs[4], swimZs[5], swimZs[6], swimZs[7]
        );
    }

    /// <summary>
    /// The standing-Z a default walker at (x, y) resolves to under the slow path's
    /// surface-selection rules: paver Z+1 over paver-on-ground, land centre on bare land.
    /// The baker anchors cells with <see cref="ComputeStandableSurfaceZs"/> instead, which is
    /// clearance-aware; this remains the direct MovementImpl equivalent for parity checks.
    /// </summary>
    public static int ComputeStandingZ(Map map, int x, int y, int locZ)
    {
        var source = new ServerColumnSource(map, staticOnly: true, includeMultis: false);
        return TileMovementSolver.GetStartZ(ref source, new MoveRequest(x, y, locZ, 0), Walker).Center;
    }

    /// <summary>
    /// Returns the water-surface standing Z at (x, y) — the Z a swim-only mob would stand
    /// at on this cell — or <see cref="int.MinValue"/> if no water surface exists. Used
    /// by <see cref="StepCache"/> to detect shore cells (cells with both walk and swim
    /// surfaces separated by &gt; StepHeight) and bake their swim layer at swim-perspective Z.
    /// </summary>
    public static int ComputeSwimStandingZ(Map map, int x, int y)
    {
        var source = new ServerColumnSource(map, staticOnly: true, includeMultis: false);
        return TileMovementSolver.ComputeSwimStandingZ(ref source, x, y);
    }

    [System.Runtime.CompilerServices.InlineArray(16)]
    private struct SurfaceBuffer
    {
        private int _first;
    }

    private struct SurfaceVisitor : ITileVisitor
    {
        public SurfaceBuffer Zs;
        public int Count;

        public bool Visit(in TileItemSample tile)
        {
            if (tile.IsSurface && !tile.IsImpassable)
            {
                Zs[Count++] = tile.BaseZ + tile.CalcHeight;
            }
            return Count < 16;
        }
    }
}
