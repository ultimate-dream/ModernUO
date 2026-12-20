// SPDX-License-Identifier: BSD-2-Clause
// Canonical movement timing shared by ClassicUO, ServUO, ModernUO and GUO.
// Pure C# 7.3, no dependencies beyond SwimPace.cs.
using System;

namespace Uohd.Movement
{
    /// <summary>Milliseconds to cover one whole tile at each land pace.</summary>
    public readonly struct MovementRates
    {
        public readonly int WalkFoot, RunFoot, WalkMount, RunMount;

        public MovementRates(int walkFoot, int runFoot, int walkMount, int runMount)
        {
            WalkFoot = walkFoot;
            RunFoot = runFoot;
            WalkMount = walkMount;
            RunMount = runMount;
        }

        /// <summary>The classic client and server rates: 400/200 ms on foot, 200/100 ms mounted.</summary>
        public static MovementRates Default
        {
            get { return new MovementRates(400, 200, 200, 100); }
        }
    }

    public static class MoveTiming
    {
        /// <summary>Time to cover one tile. Swimming has its own pace regardless of mount (SwimPace).</summary>
        public static int TileDuration(in MovementRates rates, bool run, bool mounted, bool swimming)
        {
            if (swimming)
            {
                return SwimPace.TileDuration(run);
            }

            if (mounted)
            {
                return run ? rates.RunMount : rates.WalkMount;
            }

            return run ? rates.RunFoot : rates.WalkFoot;
        }

        /// <summary>
        ///     Server delay charged for a request (Mobile.GetMoveDelay). A turn costs the unscaled
        ///     <paramref name="turnMs" />. A fine step costs its fraction of the tile,
        ///     <c>max(1, tileMs * distance / 22)</c>; without fine positioning the whole tile.
        /// </summary>
        public static int RequestDelay(int tileMs, int distance, bool usesFine, bool turning, int turnMs)
        {
            if (turning)
            {
                return turnMs;
            }

            return usesFine ? Math.Max(1, (int)((long)tileMs * distance / FineGrid.UnitsPerTile)) : tileMs;
        }

        /// <summary>
        ///     Client interpolation time of a step (Mobile.StepInterpolationDuration). A fractional
        ///     step keeps its whole calculated duration; finishing it a frame early would pause before
        ///     the next request is due. A whole-tile step keeps the legacy frame lead.
        /// </summary>
        public static int InterpolationDuration(int tileMs, int distance, int frameLead)
        {
            int duration = (int)((long)tileMs * distance / FineGrid.UnitsPerTile);
            return distance < FineGrid.UnitsPerTile ? duration : duration - frameLead;
        }
    }
}
