// SPDX-License-Identifier: BSD-2-Clause
namespace Uohd.Movement
{
    // The perspective stream is opt-in. Frame records independently of the client's
    // classic packet lengths so a mixed-version peer can simply ignore the command.
    public static class FixtureWire
    {
        public const string Subscribe = "view:far", Cache = "view:cache", Unsubscribe = "view:near";
        public const ushort Subcommand = 0x0089;
        public const byte Version = 1;
        public const int Radius = 252, FlightRadius = 412, MaxRecords = 128;
        // Retain already delivered scenery for a return flight. Never use the
        // retention boundary to discover items or grant interaction range.
        public const int CacheRadius = FlightRadius + 96;
        public const int Header = 7, Record = ClassicWire.WorldObjectExtendedLength;
        private static readonly ClassicFraming Framing = new ClassicFraming(true, true, true, true, false);

        public static byte[] Encode(byte map, WorldObjectFields[] records, int count)
        {
            if (count <= 0 || count > MaxRecords || records == null || count > records.Length)
            {
                return null;
            }

            int length = Header + count * Record;
            var data = new byte[length];
            data[0] = 0xBF;
            data[1] = (byte)(length >> 8);
            data[2] = (byte)length;
            data[3] = (byte)(Subcommand >> 8);
            data[4] = (byte)Subcommand;
            data[5] = Version;
            data[6] = map;
            for (int i = 0; i < count; i++)
            {
                ClassicWire.TryWriteWorldObject(data, Header + i * Record, Record, Framing, records[i], out _);
            }
            return data;
        }

        // Starts immediately after the extended command ID. Validate the entire batch
        // before changing the world. A zero graphic withdraws a previous far record.
        public static int Decode(byte[] data, int offset, int length, int map, WorldObjectFields[] records)
        {
            if (data == null || offset < 0 || length < 2 + Record || offset > data.Length - length ||
                data[offset] != Version || data[offset + 1] != map || (length - 2) % Record != 0)
            {
                return 0;
            }

            int count = (length - 2) / Record;
            if (count > MaxRecords || records == null || count > records.Length)
            {
                return 0;
            }
            for (int i = 0; i < count; i++)
            {
                if (!ClassicWire.TryReadWorldObject(data, offset + 2 + i * Record, Record, Framing, out var f) ||
                    f.Type != 0 || f.Serial < 0x40000000 || f.Serial >= 0x80000000 || f.GraphicInc != 0)
                {
                    return 0;
                }
                records[i] = f;
            }
            return count;
        }
    }
}
