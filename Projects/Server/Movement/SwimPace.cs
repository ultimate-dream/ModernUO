// SPDX-License-Identifier: BSD-2-Clause

namespace Uohd.Movement
{
    public static class SwimPace
    {
        // Time in milliseconds to cover one tile at either swimming pace.
        public static int TileDuration(bool run) => run ? 420 : 520;
    }
}
