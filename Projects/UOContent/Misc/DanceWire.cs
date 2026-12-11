// SPDX-License-Identifier: BSD-2-Clause
namespace Uohd.Dances
{
    public static class DanceWire
    {
        public const ushort Subcommand = 0x7B;
        public const byte Version = 1;
        public const byte TavernReel = 240, CourtlyPavane = 241, TambourineSpin = 242;

        public static bool IsDance(int action) => action >= TavernReel && action <= TambourineSpin;

        public static string RequestName(byte action)
        {
            switch (action)
            {
                case TavernReel: return "tavernreel";
                case CourtlyPavane: return "courtlypavane";
                case TambourineSpin: return "tambourinespin";
                default: return null;
            }
        }

        public static byte Action(string request)
        {
            switch (request)
            {
                case "tavernreel": return TavernReel;
                case "courtlypavane": return CourtlyPavane;
                case "tambourinespin": return TambourineSpin;
                default: return 0;
            }
        }

        public static byte[] Play(uint serial, byte action)
        {
            return new byte[]
            {
                0xBF, 0, 11, (byte)(Subcommand >> 8), (byte)Subcommand,
                Version, (byte)(serial >> 24), (byte)(serial >> 16),
                (byte)(serial >> 8), (byte)serial, action
            };
        }
    }
}
