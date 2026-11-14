// SPDX-License-Identifier: BSD-2-Clause
using System;

namespace Uohd.BedPose
{
    public static class BedDefinition
    {
        public static bool TryGetAxis(ushort graphic, out bool alongX)
        {
            switch (graphic)
            {
                case 0x0A5D: case 0x0A62: case 0x0A78: case 0x0A79:
                case 0x0A7C: case 0x0A7D: case 0x0A8C: case 0x0A8D:
                case 0x0A90: case 0x0A91: case 0x304C: case 0x304D:
                    alongX = true; return true;
                case 0x0A5C: case 0x0A63: case 0x0A7E: case 0x0A7F:
                case 0x0A82: case 0x0A83:
                case 0x0DB0: case 0x0DB1: case 0x0DB4: case 0x0DB5:
                case 0x3050: case 0x3051:
                    alongX = false; return true;
                default: alongX = false; return false;
            }
        }

        public static bool IsFootPiece(ushort graphic)
        {
            switch (graphic)
            {
                case 0x0A62: case 0x304C: // Single East foot
                case 0x0A5C: case 0x3050: // Single South foot
                case 0x0A79: case 0x0A78: // Double East foot
                case 0x0A7F: case 0x0A7E: // Double South foot
                case 0x0A8D: case 0x0A8C: // Unmade East foot
                case 0x0DB1: case 0x0DB0: // Unmade South foot
                    return true;
                default:
                    return false;
            }
        }

        public static bool IsHeadPiece(ushort graphic)
        {
            switch (graphic)
            {
                case 0x0A5D: case 0x304D: // Single East head
                case 0x0A63: case 0x3051: // Single South head
                case 0x0A7D: case 0x0A7C: // Double East head
                case 0x0A83: case 0x0A82: // Double South head
                case 0x0A91: case 0x0A90: // Unmade East head
                case 0x0DB5: case 0x0DB4: // Unmade South head
                    return true;
                default:
                    return false;
            }
        }

        // Component locations from the bed addon layouts. Every component of one bed
        // resolves to the same center, even beside another bed or before its art arrives.
        public static void CenterOffset(ushort graphic, out int fineX, out int fineY)
        {
            fineX = fineY = 0;
            switch (graphic)
            {
                case 0x0A5D: case 0x304D: fineX = 11; break;
                case 0x0A62: case 0x304C: fineX = -11; break;
                case 0x0A63: case 0x3051: fineY = 11; break;
                case 0x0A5C: case 0x3050: fineY = -11; break;
                case 0x0A7D: case 0x0A83: case 0x0A91: case 0x0DB5:
                    fineX = fineY = 11; break;
                case 0x0A7C: case 0x0A7F: case 0x0A90: case 0x0DB1:
                    fineX = 11; fineY = -11; break;
                case 0x0A79: case 0x0A82: case 0x0A8D: case 0x0DB4:
                    fineX = -11; fineY = 11; break;
                case 0x0A78: case 0x0A7E: case 0x0A8C: case 0x0DB0:
                    fineX = fineY = -11; break;
            }
        }

        public static bool InReach(int mobileX, int mobileY, int mobileZ, int mobileSubX, int mobileSubY, int bedX, int bedY, int bedZ, int bedSubX, int bedSubY)
        {
            return Math.Abs(mobileZ - bedZ) <= 4 &&
                Math.Abs((mobileX - bedX) * 22 + mobileSubX - bedSubX) <= 33 &&
                Math.Abs((mobileY - bedY) * 22 + mobileSubY - bedSubY) <= 33;
        }
    }
}
