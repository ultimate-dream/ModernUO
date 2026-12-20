// SPDX-License-Identifier: BSD-2-Clause
// Field sets of the classic UO packets that carry UOHD movement extensions (PROTOCOL.md
// sections 4 and 5). Pure C# 7.3 immutable value types; ClassicWire encodes and decodes them.

namespace Uohd.Movement
{
    public enum PacketDirection : byte
    {
        ClientToServer = 0,
        ServerToClient = 1
    }

    /// <summary>
    ///     The negotiated layout of a connection or record.
    ///     <para>Extended: UOHD framing (BF 0085 offer or explicit configuration) appends the fine fields.</para>
    ///     <para>ContainerGrid: 6017+ clients send the grid byte in 0x08.</para>
    ///     <para>HighSeas: 7090+ clients use the 26-byte 0xF3 (24 bytes in Stygian Abyss).</para>
    ///     <para>NewEquipment: 7.0.33.1+ 0x78 rows always carry a hue and the full graphic.</para>
    ///     <para>Bundled: the record is a 0xF3 inside a 0xF7 list, which never carries the UOHD tail.</para>
    /// </summary>
    public readonly struct ClassicFraming
    {
        public readonly bool Extended, ContainerGrid, HighSeas, NewEquipment, Bundled;

        public ClassicFraming(bool extended, bool containerGrid, bool highSeas, bool newEquipment, bool bundled)
        {
            Extended = extended;
            ContainerGrid = containerGrid;
            HighSeas = highSeas;
            NewEquipment = newEquipment;
            Bundled = bundled;
        }

        public ClassicFraming WithBundled(bool bundled)
        {
            return new ClassicFraming(Extended, ContainerGrid, HighSeas, NewEquipment, bundled);
        }
    }

    /// <summary>0x02 move request. Distance and Facing are UOHD fields (22 and the legacy heading otherwise).</summary>
    public readonly struct MoveRequestFields
    {
        public readonly byte Direction, Sequence;
        public readonly uint FastWalkKey;
        public readonly byte Distance, Facing;

        public MoveRequestFields(byte direction, byte sequence, uint fastWalkKey, byte distance, byte facing)
        {
            Direction = direction;
            Sequence = sequence;
            FastWalkKey = fastWalkKey;
            Distance = distance;
            Facing = facing;
        }
    }

    /// <summary>0x08 drop request. Grid exists from 6017; SubX/SubY are UOHD fields of the grid form.</summary>
    public readonly struct DropRequestFields
    {
        public readonly uint Serial;
        public readonly ushort X, Y;
        public readonly sbyte Z;
        public readonly byte Grid;
        public readonly uint Destination;
        public readonly sbyte SubX, SubY;

        public DropRequestFields(uint serial, ushort x, ushort y, sbyte z, byte grid, uint destination, sbyte subX, sbyte subY)
        {
            Serial = serial;
            X = x;
            Y = y;
            Z = z;
            Grid = grid;
            Destination = destination;
            SubX = subX;
            SubY = subY;
        }
    }

    /// <summary>0x20 player update. SubX, SubY and Facing form the UOHD tail.</summary>
    public readonly struct PlayerUpdateFields
    {
        public readonly uint Serial;
        public readonly ushort Body;
        public readonly byte GraphicInc;
        public readonly ushort Hue;
        public readonly byte Flags;
        public readonly ushort X, Y, ServerId;
        public readonly byte Direction;
        public readonly sbyte Z, SubX, SubY;
        public readonly byte Facing;

        public PlayerUpdateFields(uint serial, ushort body, byte graphicInc, ushort hue, byte flags, ushort x, ushort y,
            ushort serverId, byte direction, sbyte z, sbyte subX, sbyte subY, byte facing)
        {
            Serial = serial;
            Body = body;
            GraphicInc = graphicInc;
            Hue = hue;
            Flags = flags;
            X = x;
            Y = y;
            ServerId = serverId;
            Direction = direction;
            Z = z;
            SubX = subX;
            SubY = subY;
            Facing = facing;
        }
    }

    /// <summary>0x21 move reject. SubX, SubY and Facing form the UOHD tail.</summary>
    public readonly struct MoveRejectFields
    {
        public readonly byte Sequence;
        public readonly ushort X, Y;
        public readonly byte Direction;
        public readonly sbyte Z, SubX, SubY;
        public readonly byte Facing;

        public MoveRejectFields(byte sequence, ushort x, ushort y, byte direction, sbyte z, sbyte subX, sbyte subY, byte facing)
        {
            Sequence = sequence;
            X = x;
            Y = y;
            Direction = direction;
            Z = z;
            SubX = subX;
            SubY = subY;
            Facing = facing;
        }
    }

    /// <summary>0x22 server move acknowledge. SubX and SubY are the authoritative UOHD sub-position.</summary>
    public readonly struct MoveAckFields
    {
        public readonly byte Sequence, Notoriety;
        public readonly sbyte SubX, SubY;

        public MoveAckFields(byte sequence, byte notoriety, sbyte subX, sbyte subY)
        {
            Sequence = sequence;
            Notoriety = notoriety;
            SubX = subX;
            SubY = subY;
        }
    }

    /// <summary>0x77 mobile moving. SubX, SubY and Facing form the UOHD tail.</summary>
    public readonly struct MobileMovingFields
    {
        public readonly uint Serial;
        public readonly ushort Body, X, Y;
        public readonly sbyte Z;
        public readonly byte Direction;
        public readonly ushort Hue;
        public readonly byte Flags, Notoriety;
        public readonly sbyte SubX, SubY;
        public readonly byte Facing;

        public MobileMovingFields(uint serial, ushort body, ushort x, ushort y, sbyte z, byte direction, ushort hue,
            byte flags, byte notoriety, sbyte subX, sbyte subY, byte facing)
        {
            Serial = serial;
            Body = body;
            X = x;
            Y = y;
            Z = z;
            Direction = direction;
            Hue = hue;
            Flags = flags;
            Notoriety = notoriety;
            SubX = subX;
            SubY = subY;
            Facing = facing;
        }
    }

    /// <summary>0x78 mobile incoming header (before the equipment list). SubX, SubY and Facing form the UOHD tail.</summary>
    public readonly struct MobileIncomingFields
    {
        public readonly uint Serial;
        public readonly ushort Body, X, Y;
        public readonly sbyte Z;
        public readonly byte Direction;
        public readonly ushort Hue;
        public readonly byte Flags, Notoriety;
        public readonly sbyte SubX, SubY;
        public readonly byte Facing;

        public MobileIncomingFields(uint serial, ushort body, ushort x, ushort y, sbyte z, byte direction, ushort hue,
            byte flags, byte notoriety, sbyte subX, sbyte subY, byte facing)
        {
            Serial = serial;
            Body = body;
            X = x;
            Y = y;
            Z = z;
            Direction = direction;
            Hue = hue;
            Flags = flags;
            Notoriety = notoriety;
            SubX = subX;
            SubY = subY;
            Facing = facing;
        }
    }

    /// <summary>One 0x78 equipment row. Serial 0 is the list terminator.</summary>
    public readonly struct EquipmentFields
    {
        public readonly uint Serial;
        public readonly ushort Graphic;
        public readonly byte Layer;
        public readonly ushort Hue;

        public EquipmentFields(uint serial, ushort graphic, byte layer, ushort hue)
        {
            Serial = serial;
            Graphic = graphic;
            Layer = layer;
            Hue = hue;
        }

        public bool IsTerminator
        {
            get { return Serial == 0; }
        }
    }

    /// <summary>
    ///     0xF3 world object. HighSeasWord exists in the High Seas form; SubX, SubY, ModelId and
    ///     Facing are the UOHD tail of a standalone High Seas record (0, 0, 0, 0xFF when absent).
    /// </summary>
    public readonly struct WorldObjectFields
    {
        public readonly byte Type;
        public readonly uint Serial;
        public readonly ushort Graphic;
        public readonly byte GraphicInc;
        public readonly ushort Amount, Amount2, X, Y;
        public readonly sbyte Z;
        public readonly byte Direction;
        public readonly ushort Hue;
        public readonly byte Flags;
        public readonly ushort HighSeasWord;
        public readonly sbyte SubX, SubY;
        public readonly ushort ModelId;
        public readonly byte Facing;

        public WorldObjectFields(byte type, uint serial, ushort graphic, byte graphicInc, ushort amount, ushort amount2,
            ushort x, ushort y, sbyte z, byte direction, ushort hue, byte flags, ushort highSeasWord,
            sbyte subX, sbyte subY, ushort modelId, byte facing)
        {
            Type = type;
            Serial = serial;
            Graphic = graphic;
            GraphicInc = graphicInc;
            Amount = amount;
            Amount2 = amount2;
            X = x;
            Y = y;
            Z = z;
            Direction = direction;
            Hue = hue;
            Flags = flags;
            HighSeasWord = highSeasWord;
            SubX = subX;
            SubY = subY;
            ModelId = modelId;
            Facing = facing;
        }
    }
}
