// SPDX-License-Identifier: BSD-2-Clause
namespace Uohd.BedPose
{
    public static class BedWire
    {
        public const ushort Subcommand = 0x7A;
        public const byte Version = 1, ClearRequest = 0, LieRequest = 1, Set = 2, Clear = 3;

        private static void Put16(byte[] b, ref int i, int v) { b[i++] = (byte)(v >> 8); b[i++] = (byte)v; }
        private static void Put32(byte[] b, ref int i, uint v) { Put16(b, ref i, (int)(v >> 16)); Put16(b, ref i, (int)v); }
        private static byte[] Header(int length, byte op)
        {
            var b = new byte[length]; int i = 0;
            b[i++] = 0xBF; Put16(b, ref i, length); Put16(b, ref i, Subcommand);
            b[i++] = Version; b[i] = op;
            return b;
        }
        public static byte[] ClearMessage(bool request, uint mobile = 0)
        {
            var b = Header(request ? 7 : 11, request ? ClearRequest : Clear);
            if (!request) { int i = 7; Put32(b, ref i, mobile); }
            return b;
        }
        public static byte[] LieMessage(bool request, uint mobile, uint item, ushort graphic, ushort x, ushort y, sbyte z, sbyte subX, sbyte subY)
        {
            var b = Header(request ? 20 : 24, request ? LieRequest : Set); int i = 7;
            if (!request) { Put32(b, ref i, mobile); }
            Put32(b, ref i, item); Put16(b, ref i, graphic); Put16(b, ref i, x); Put16(b, ref i, y);
            b[i++] = unchecked((byte)z); b[i++] = unchecked((byte)subX); b[i] = unchecked((byte)subY);
            return b;
        }
    }
}
