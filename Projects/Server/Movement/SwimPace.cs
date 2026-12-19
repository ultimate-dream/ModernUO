// SPDX-License-Identifier: BSD-2-Clause

namespace Uohd.Movement
{
    public static class SwimPace
    {
        // Time in milliseconds to cover one tile at either swimming pace.
        public static int TileDuration(bool run) => run ? 420 : 520;

        // Only extend the step limit for dry terrain. Use the landing height,
        // not a low corner of the bank or the top of a nearby bridge.
        public const int MaxBankRise = 6;

        public static bool CanClimbBank(int waterZ, int landingZ) =>
            landingZ > waterZ && landingZ - waterZ <= MaxBankRise;
    }
}
