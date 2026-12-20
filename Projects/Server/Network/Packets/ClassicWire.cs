// SPDX-License-Identifier: BSD-2-Clause
// Byte layouts of the classic UO packets that carry UOHD movement extensions (PROTOCOL.md
// sections 4 and 5), shared by ClassicUO, ServUO, ModernUO and GUO.
// Pure C# 7.3, no dependencies, no allocation: every method works on (data, offset, length).
//
// Conventions:
// - Multi-byte fields are big-endian.
// - A fixed-size decoder requires length to be exactly the frame length of the selected framing.
// - An encoder needs length (the space available from offset) of at least the frame length.
// - A failed call returns false with written = 0 and value = default, and does not write to data.
// - Without the Extended framing the UOHD fields are not sent; decoders then report sub-position
//   0, model 0 and facing FineDirection.None (0x02: distance 22 and the legacy heading).
namespace Uohd.Movement
{
    public static class ClassicWire
    {
        public const byte MoveRequestId = 0x02;
        public const byte DropRequestId = 0x08;
        public const byte PlayerUpdateId = 0x20;
        public const byte MoveRejectId = 0x21;
        public const byte MoveAckId = 0x22;
        public const byte MobileMovingId = 0x77;
        public const byte MobileIncomingId = 0x78;
        public const byte WorldObjectId = 0xF3;
        public const byte BundleId = 0xF7;

        /// <summary>Returned by PacketLength for a variable-length packet (0x78).</summary>
        public const int Variable = -1;

        public const int MoveRequestLength = 7, MoveRequestExtendedLength = 9;
        public const int DropRequestLength = 14, DropRequestGridLength = 15, DropRequestGridExtendedLength = 17;
        public const int PlayerUpdateLength = 19, PlayerUpdateExtendedLength = 22;
        public const int MoveRejectLength = 8, MoveRejectExtendedLength = 11;
        public const int ResyncRequestLength = 3;
        public const int MoveAckLength = 3, MoveAckExtendedLength = 5;
        public const int MobileMovingLength = 17, MobileMovingExtendedLength = 20;
        public const int MobileIncomingEquipmentOffset = 19, MobileIncomingExtendedEquipmentOffset = 22;
        public const int MobileIncomingTerminatorLength = 4;
        public const int MaxMobileIncomingLength = 0xFFFF;
        public const int WorldObjectLength = 24, WorldObjectHighSeasLength = 26, WorldObjectExtendedLength = 31;

        /// <summary>
        ///     The frame length of a packet in the given direction and framing: the fixed length,
        ///     Variable for 0x78, or 0 for a packet this codec does not describe.
        /// </summary>
        public static int PacketLength(byte id, PacketDirection direction, in ClassicFraming framing)
        {
            if (direction == PacketDirection.ClientToServer)
            {
                switch (id)
                {
                    case MoveRequestId:
                        return framing.Extended ? MoveRequestExtendedLength : MoveRequestLength;
                    case DropRequestId:
                        return !framing.ContainerGrid ? DropRequestLength :
                            framing.Extended ? DropRequestGridExtendedLength : DropRequestGridLength;
                    case MoveAckId:
                        return ResyncRequestLength;
                    default:
                        return 0;
                }
            }

            if (direction != PacketDirection.ServerToClient)
            {
                return 0;
            }

            switch (id)
            {
                case PlayerUpdateId:
                    return framing.Extended ? PlayerUpdateExtendedLength : PlayerUpdateLength;
                case MoveRejectId:
                    return framing.Extended ? MoveRejectExtendedLength : MoveRejectLength;
                case MoveAckId:
                    return framing.Extended ? MoveAckExtendedLength : MoveAckLength;
                case MobileMovingId:
                    return framing.Extended ? MobileMovingExtendedLength : MobileMovingLength;
                case MobileIncomingId:
                    return Variable;
                case WorldObjectId:
                    return WorldObjectFrame(framing);
                default:
                    return 0;
            }
        }

        /// <summary>Offset of the first 0x78 equipment row (after the optional UOHD tail).</summary>
        public static int MobileIncomingEquipmentStart(in ClassicFraming framing)
        {
            return framing.Extended ? MobileIncomingExtendedEquipmentOffset : MobileIncomingEquipmentOffset;
        }

        /// <summary>Smallest 0x78: the header and the terminator, 23 bytes (26 extended).</summary>
        public static int MobileIncomingMinLength(in ClassicFraming framing)
        {
            return MobileIncomingEquipmentStart(framing) + MobileIncomingTerminatorLength;
        }

        /// <summary>
        ///     Bytes an equipment row takes: 9 in the new format; in the legacy format 9 with a hue,
        ///     7 without, or 0 when the legacy format cannot carry the graphic (0x8000 or above).
        /// </summary>
        public static int EquipmentRowLength(in ClassicFraming framing, in EquipmentFields row)
        {
            if (framing.NewEquipment)
            {
                return 9;
            }

            if ((row.Graphic & 0x8000) != 0)
            {
                return 0;
            }

            return row.Hue != 0 ? 9 : 7;
        }

        // ---------------------------------------------------------------- 0x02 move request (C->S)

        public static bool TryReadMoveRequest(byte[] data, int offset, int length, in ClassicFraming framing,
            out MoveRequestFields value)
        {
            value = default(MoveRequestFields);
            int frame = framing.Extended ? MoveRequestExtendedLength : MoveRequestLength;
            if (!IsFrame(data, offset, length, frame, MoveRequestId))
            {
                return false;
            }

            byte direction = data[offset + 1];
            byte distance = framing.Extended ? data[offset + 7] : (byte)FineGrid.UnitsPerTile;
            byte facing = framing.Extended ? data[offset + 8] : FineDirection.FromLegacy(direction);
            value = new MoveRequestFields(direction, data[offset + 2], ReadU32(data, offset + 3), distance, facing);
            return true;
        }

        public static bool TryWriteMoveRequest(byte[] data, int offset, int length, in ClassicFraming framing,
            in MoveRequestFields value, out int written)
        {
            written = 0;
            int frame = framing.Extended ? MoveRequestExtendedLength : MoveRequestLength;
            if (!HasRoom(data, offset, length, frame))
            {
                return false;
            }

            data[offset] = MoveRequestId;
            data[offset + 1] = value.Direction;
            data[offset + 2] = value.Sequence;
            WriteU32(data, offset + 3, value.FastWalkKey);
            if (framing.Extended)
            {
                data[offset + 7] = value.Distance;
                data[offset + 8] = value.Facing;
            }

            written = frame;
            return true;
        }

        // ---------------------------------------------------------------- 0x08 drop request (C->S)

        public static bool TryReadDropRequest(byte[] data, int offset, int length, in ClassicFraming framing,
            out DropRequestFields value)
        {
            value = default(DropRequestFields);
            int frame = DropFrame(framing);
            if (!IsFrame(data, offset, length, frame, DropRequestId))
            {
                return false;
            }

            uint serial = ReadU32(data, offset + 1);
            ushort x = ReadU16(data, offset + 5), y = ReadU16(data, offset + 7);
            sbyte z = (sbyte)data[offset + 9];
            if (!framing.ContainerGrid)
            {
                // The pre-6017 form has no grid byte: the destination follows Z directly.
                value = new DropRequestFields(serial, x, y, z, 0, ReadU32(data, offset + 10), 0, 0);
                return true;
            }

            bool sub = framing.Extended;
            value = new DropRequestFields(serial, x, y, z, data[offset + 10], ReadU32(data, offset + 11),
                sub ? (sbyte)data[offset + 15] : FineGrid.Center, sub ? (sbyte)data[offset + 16] : FineGrid.Center);
            return true;
        }

        public static bool TryWriteDropRequest(byte[] data, int offset, int length, in ClassicFraming framing,
            in DropRequestFields value, out int written)
        {
            written = 0;
            int frame = DropFrame(framing);
            if (!HasRoom(data, offset, length, frame))
            {
                return false;
            }

            data[offset] = DropRequestId;
            WriteU32(data, offset + 1, value.Serial);
            WriteU16(data, offset + 5, value.X);
            WriteU16(data, offset + 7, value.Y);
            data[offset + 9] = (byte)value.Z;
            if (!framing.ContainerGrid)
            {
                WriteU32(data, offset + 10, value.Destination);
            }
            else
            {
                data[offset + 10] = value.Grid;
                WriteU32(data, offset + 11, value.Destination);
                if (framing.Extended)
                {
                    data[offset + 15] = (byte)value.SubX;
                    data[offset + 16] = (byte)value.SubY;
                }
            }

            written = frame;
            return true;
        }

        // ---------------------------------------------------------------- 0x22 resync request (C->S)

        /// <summary>The client's 0x22 is always the classic 3 bytes, in every framing.</summary>
        public static bool TryReadResyncRequest(byte[] data, int offset, int length)
        {
            return IsFrame(data, offset, length, ResyncRequestLength, MoveAckId);
        }

        /// <summary>Writes <c>22 00 00</c>.</summary>
        public static bool TryWriteResyncRequest(byte[] data, int offset, int length, out int written)
        {
            written = 0;
            if (!HasRoom(data, offset, length, ResyncRequestLength))
            {
                return false;
            }

            data[offset] = MoveAckId;
            data[offset + 1] = 0;
            data[offset + 2] = 0;
            written = ResyncRequestLength;
            return true;
        }

        // ---------------------------------------------------------------- 0x20 player update (S->C)

        public static bool TryReadPlayerUpdate(byte[] data, int offset, int length, in ClassicFraming framing,
            out PlayerUpdateFields value)
        {
            value = default(PlayerUpdateFields);
            bool ext = framing.Extended;
            if (!IsFrame(data, offset, length, ext ? PlayerUpdateExtendedLength : PlayerUpdateLength, PlayerUpdateId))
            {
                return false;
            }

            value = new PlayerUpdateFields(ReadU32(data, offset + 1), ReadU16(data, offset + 5), data[offset + 7],
                ReadU16(data, offset + 8), data[offset + 10], ReadU16(data, offset + 11), ReadU16(data, offset + 13),
                ReadU16(data, offset + 15), data[offset + 17], (sbyte)data[offset + 18],
                ext ? (sbyte)data[offset + 19] : FineGrid.Center, ext ? (sbyte)data[offset + 20] : FineGrid.Center,
                ext ? data[offset + 21] : FineDirection.None);
            return true;
        }

        public static bool TryWritePlayerUpdate(byte[] data, int offset, int length, in ClassicFraming framing,
            in PlayerUpdateFields value, out int written)
        {
            written = 0;
            int frame = framing.Extended ? PlayerUpdateExtendedLength : PlayerUpdateLength;
            if (!HasRoom(data, offset, length, frame))
            {
                return false;
            }

            data[offset] = PlayerUpdateId;
            WriteU32(data, offset + 1, value.Serial);
            WriteU16(data, offset + 5, value.Body);
            data[offset + 7] = value.GraphicInc;
            WriteU16(data, offset + 8, value.Hue);
            data[offset + 10] = value.Flags;
            WriteU16(data, offset + 11, value.X);
            WriteU16(data, offset + 13, value.Y);
            WriteU16(data, offset + 15, value.ServerId);
            data[offset + 17] = value.Direction;
            data[offset + 18] = (byte)value.Z;
            if (framing.Extended)
            {
                data[offset + 19] = (byte)value.SubX;
                data[offset + 20] = (byte)value.SubY;
                data[offset + 21] = value.Facing;
            }

            written = frame;
            return true;
        }

        // ---------------------------------------------------------------- 0x21 move reject (S->C)

        public static bool TryReadMoveReject(byte[] data, int offset, int length, in ClassicFraming framing,
            out MoveRejectFields value)
        {
            value = default(MoveRejectFields);
            bool ext = framing.Extended;
            if (!IsFrame(data, offset, length, ext ? MoveRejectExtendedLength : MoveRejectLength, MoveRejectId))
            {
                return false;
            }

            value = new MoveRejectFields(data[offset + 1], ReadU16(data, offset + 2), ReadU16(data, offset + 4),
                data[offset + 6], (sbyte)data[offset + 7],
                ext ? (sbyte)data[offset + 8] : FineGrid.Center, ext ? (sbyte)data[offset + 9] : FineGrid.Center,
                ext ? data[offset + 10] : FineDirection.None);
            return true;
        }

        public static bool TryWriteMoveReject(byte[] data, int offset, int length, in ClassicFraming framing,
            in MoveRejectFields value, out int written)
        {
            written = 0;
            int frame = framing.Extended ? MoveRejectExtendedLength : MoveRejectLength;
            if (!HasRoom(data, offset, length, frame))
            {
                return false;
            }

            data[offset] = MoveRejectId;
            data[offset + 1] = value.Sequence;
            WriteU16(data, offset + 2, value.X);
            WriteU16(data, offset + 4, value.Y);
            data[offset + 6] = value.Direction;
            data[offset + 7] = (byte)value.Z;
            if (framing.Extended)
            {
                data[offset + 8] = (byte)value.SubX;
                data[offset + 9] = (byte)value.SubY;
                data[offset + 10] = value.Facing;
            }

            written = frame;
            return true;
        }

        // ---------------------------------------------------------------- 0x22 move acknowledge (S->C)

        public static bool TryReadMoveAck(byte[] data, int offset, int length, in ClassicFraming framing,
            out MoveAckFields value)
        {
            value = default(MoveAckFields);
            bool ext = framing.Extended;
            if (!IsFrame(data, offset, length, ext ? MoveAckExtendedLength : MoveAckLength, MoveAckId))
            {
                return false;
            }

            value = new MoveAckFields(data[offset + 1], data[offset + 2],
                ext ? (sbyte)data[offset + 3] : FineGrid.Center, ext ? (sbyte)data[offset + 4] : FineGrid.Center);
            return true;
        }

        public static bool TryWriteMoveAck(byte[] data, int offset, int length, in ClassicFraming framing,
            in MoveAckFields value, out int written)
        {
            written = 0;
            int frame = framing.Extended ? MoveAckExtendedLength : MoveAckLength;
            if (!HasRoom(data, offset, length, frame))
            {
                return false;
            }

            data[offset] = MoveAckId;
            data[offset + 1] = value.Sequence;
            data[offset + 2] = value.Notoriety;
            if (framing.Extended)
            {
                data[offset + 3] = (byte)value.SubX;
                data[offset + 4] = (byte)value.SubY;
            }

            written = frame;
            return true;
        }

        // ---------------------------------------------------------------- 0x77 mobile moving (S->C)

        public static bool TryReadMobileMoving(byte[] data, int offset, int length, in ClassicFraming framing,
            out MobileMovingFields value)
        {
            value = default(MobileMovingFields);
            bool ext = framing.Extended;
            if (!IsFrame(data, offset, length, ext ? MobileMovingExtendedLength : MobileMovingLength, MobileMovingId))
            {
                return false;
            }

            value = new MobileMovingFields(ReadU32(data, offset + 1), ReadU16(data, offset + 5),
                ReadU16(data, offset + 7), ReadU16(data, offset + 9), (sbyte)data[offset + 11], data[offset + 12],
                ReadU16(data, offset + 13), data[offset + 15], data[offset + 16],
                ext ? (sbyte)data[offset + 17] : FineGrid.Center, ext ? (sbyte)data[offset + 18] : FineGrid.Center,
                ext ? data[offset + 19] : FineDirection.None);
            return true;
        }

        public static bool TryWriteMobileMoving(byte[] data, int offset, int length, in ClassicFraming framing,
            in MobileMovingFields value, out int written)
        {
            written = 0;
            int frame = framing.Extended ? MobileMovingExtendedLength : MobileMovingLength;
            if (!HasRoom(data, offset, length, frame))
            {
                return false;
            }

            data[offset] = MobileMovingId;
            WriteU32(data, offset + 1, value.Serial);
            WriteU16(data, offset + 5, value.Body);
            WriteU16(data, offset + 7, value.X);
            WriteU16(data, offset + 9, value.Y);
            data[offset + 11] = (byte)value.Z;
            data[offset + 12] = value.Direction;
            WriteU16(data, offset + 13, value.Hue);
            data[offset + 15] = value.Flags;
            data[offset + 16] = value.Notoriety;
            if (framing.Extended)
            {
                data[offset + 17] = (byte)value.SubX;
                data[offset + 18] = (byte)value.SubY;
                data[offset + 19] = value.Facing;
            }

            written = frame;
            return true;
        }

        // ---------------------------------------------------------------- 0x78 mobile incoming (S->C)

        /// <summary>
        ///     Writes the 0x78 header with a zero length placeholder (see FinalizeMobileIncoming):
        ///     19 bytes, or 22 with the UOHD tail.
        /// </summary>
        public static bool TryWriteMobileIncomingHeader(byte[] data, int offset, int length, in ClassicFraming framing,
            in MobileIncomingFields value, out int written)
        {
            written = 0;
            int frame = MobileIncomingEquipmentStart(framing);
            if (!HasRoom(data, offset, length, frame))
            {
                return false;
            }

            data[offset] = MobileIncomingId;
            data[offset + 1] = 0;
            data[offset + 2] = 0;
            WriteU32(data, offset + 3, value.Serial);
            WriteU16(data, offset + 7, value.Body);
            WriteU16(data, offset + 9, value.X);
            WriteU16(data, offset + 11, value.Y);
            data[offset + 13] = (byte)value.Z;
            data[offset + 14] = value.Direction;
            WriteU16(data, offset + 15, value.Hue);
            data[offset + 17] = value.Flags;
            data[offset + 18] = value.Notoriety;
            if (framing.Extended)
            {
                data[offset + 19] = (byte)value.SubX;
                data[offset + 20] = (byte)value.SubY;
                data[offset + 21] = value.Facing;
            }

            written = frame;
            return true;
        }

        /// <summary>
        ///     Writes one equipment row. Legacy rows set the graphic's high bit (0x8000) when a hue
        ///     follows; new-format rows always carry the hue and keep the full graphic. Fails for a
        ///     zero serial (the terminator) and for a legacy graphic of 0x8000 or above.
        /// </summary>
        public static bool TryWriteEquipment(byte[] data, int offset, int length, in ClassicFraming framing,
            in EquipmentFields value, out int written)
        {
            written = 0;
            int frame = EquipmentRowLength(framing, value);
            if (value.Serial == 0 || frame == 0 || !HasRoom(data, offset, length, frame))
            {
                return false;
            }

            WriteU32(data, offset, value.Serial);
            bool hue = frame == 9;
            WriteU16(data, offset + 4, framing.NewEquipment || !hue ? value.Graphic : (ushort)(value.Graphic | 0x8000));
            data[offset + 6] = value.Layer;
            if (hue)
            {
                WriteU16(data, offset + 7, value.Hue);
            }

            written = frame;
            return true;
        }

        /// <summary>Writes the four-byte zero serial that ends the equipment list.</summary>
        public static bool TryWriteMobileIncomingTerminator(byte[] data, int offset, int length, out int written)
        {
            written = 0;
            if (!HasRoom(data, offset, length, MobileIncomingTerminatorLength))
            {
                return false;
            }

            WriteU32(data, offset, 0);
            written = MobileIncomingTerminatorLength;
            return true;
        }

        /// <summary>
        ///     Validates the whole packet in [offset, offset + length) as a 0x78 (header, rows, the
        ///     terminator ending exactly at the end) with the length placeholder ignored, then writes
        ///     the big-endian length. Nothing is written unless the packet is valid.
        /// </summary>
        public static bool FinalizeMobileIncoming(byte[] data, int offset, int length, in ClassicFraming framing,
            out int written)
        {
            written = 0;
            int rows;
            if (!InBounds(data, offset, length) || length > MaxMobileIncomingLength ||
                !WalkMobileIncoming(data, offset, length, framing, out rows))
            {
                return false;
            }

            WriteU16(data, offset + 1, (ushort)length);
            written = length;
            return true;
        }

        /// <summary>
        ///     Validates a complete received 0x78: its id, a declared length equal to
        ///     <paramref name="length" />, the header, every equipment row (repeated layers are
        ///     allowed) and a terminator ending exactly at the end.
        /// </summary>
        public static bool TryValidateMobileIncoming(byte[] data, int offset, int length, in ClassicFraming framing,
            out int equipmentCount)
        {
            equipmentCount = 0;
            int rows;
            if (!InBounds(data, offset, length) || length < 3 || ReadU16(data, offset + 1) != length ||
                !WalkMobileIncoming(data, offset, length, framing, out rows))
            {
                return false;
            }

            equipmentCount = rows;
            return true;
        }

        /// <summary>Reads the header of a complete 0x78, which must validate (TryValidateMobileIncoming).</summary>
        public static bool TryReadMobileIncoming(byte[] data, int offset, int length, in ClassicFraming framing,
            out MobileIncomingFields value, out int equipmentCount)
        {
            value = default(MobileIncomingFields);
            if (!TryValidateMobileIncoming(data, offset, length, framing, out equipmentCount))
            {
                return false;
            }

            bool ext = framing.Extended;
            value = new MobileIncomingFields(ReadU32(data, offset + 3), ReadU16(data, offset + 7),
                ReadU16(data, offset + 9), ReadU16(data, offset + 11), (sbyte)data[offset + 13], data[offset + 14],
                ReadU16(data, offset + 15), data[offset + 17], data[offset + 18],
                ext ? (sbyte)data[offset + 19] : FineGrid.Center, ext ? (sbyte)data[offset + 20] : FineGrid.Center,
                ext ? data[offset + 21] : FineDirection.None);
            return true;
        }

        /// <summary>
        ///     Reads the equipment row or terminator starting at <paramref name="offset" />, with
        ///     <paramref name="length" /> bytes available. The terminator reads as Serial 0 and
        ///     consumes 4 bytes. Legacy graphics are returned without the hue bit.
        /// </summary>
        public static bool TryReadEquipment(byte[] data, int offset, int length, in ClassicFraming framing,
            out EquipmentFields value, out int consumed)
        {
            value = default(EquipmentFields);
            consumed = 0;
            int size = RowSize(data, offset, length, framing);
            if (size <= 0)
            {
                return false;
            }

            uint serial = ReadU32(data, offset);
            if (serial != 0)
            {
                ushort graphic = ReadU16(data, offset + 4);
                bool hue = size == 9;
                value = new EquipmentFields(serial, framing.NewEquipment ? graphic : (ushort)(graphic & 0x7FFF),
                    data[offset + 6], hue ? ReadU16(data, offset + 7) : (ushort)0);
            }

            consumed = size;
            return true;
        }

        // ---------------------------------------------------------------- 0xF3 world object (S->C)

        public static bool TryReadWorldObject(byte[] data, int offset, int length, in ClassicFraming framing,
            out WorldObjectFields value)
        {
            value = default(WorldObjectFields);
            int frame = WorldObjectFrame(framing);
            if (!IsFrame(data, offset, length, frame, WorldObjectId))
            {
                return false;
            }

            bool hs = frame >= WorldObjectHighSeasLength, tail = frame == WorldObjectExtendedLength;
            value = new WorldObjectFields(data[offset + 3], ReadU32(data, offset + 4), ReadU16(data, offset + 8),
                data[offset + 10], ReadU16(data, offset + 11), ReadU16(data, offset + 13), ReadU16(data, offset + 15),
                ReadU16(data, offset + 17), (sbyte)data[offset + 19], data[offset + 20], ReadU16(data, offset + 21),
                data[offset + 23], hs ? ReadU16(data, offset + 24) : (ushort)0,
                tail ? (sbyte)data[offset + 26] : FineGrid.Center, tail ? (sbyte)data[offset + 27] : FineGrid.Center,
                tail ? ReadU16(data, offset + 28) : (ushort)0, tail ? data[offset + 30] : FineDirection.None);
            return true;
        }

        public static bool TryWriteWorldObject(byte[] data, int offset, int length, in ClassicFraming framing,
            in WorldObjectFields value, out int written)
        {
            written = 0;
            int frame = WorldObjectFrame(framing);
            if (!HasRoom(data, offset, length, frame))
            {
                return false;
            }

            data[offset] = WorldObjectId;
            WriteU16(data, offset + 1, 1);
            data[offset + 3] = value.Type;
            WriteU32(data, offset + 4, value.Serial);
            WriteU16(data, offset + 8, value.Graphic);
            data[offset + 10] = value.GraphicInc;
            WriteU16(data, offset + 11, value.Amount);
            WriteU16(data, offset + 13, value.Amount2);
            WriteU16(data, offset + 15, value.X);
            WriteU16(data, offset + 17, value.Y);
            data[offset + 19] = (byte)value.Z;
            data[offset + 20] = value.Direction;
            WriteU16(data, offset + 21, value.Hue);
            data[offset + 23] = value.Flags;
            if (frame >= WorldObjectHighSeasLength)
            {
                WriteU16(data, offset + 24, value.HighSeasWord);
            }

            if (frame == WorldObjectExtendedLength)
            {
                data[offset + 26] = (byte)value.SubX;
                data[offset + 27] = (byte)value.SubY;
                WriteU16(data, offset + 28, value.ModelId);
                data[offset + 30] = value.Facing;
            }

            written = frame;
            return true;
        }

        // ---------------------------------------------------------------- helpers

        private static int DropFrame(in ClassicFraming framing)
        {
            return !framing.ContainerGrid ? DropRequestLength :
                framing.Extended ? DropRequestGridExtendedLength : DropRequestGridLength;
        }

        private static int WorldObjectFrame(in ClassicFraming framing)
        {
            if (!framing.HighSeas)
            {
                return WorldObjectLength;
            }

            return framing.Extended && !framing.Bundled ? WorldObjectExtendedLength : WorldObjectHighSeasLength;
        }

        // Header, rows and terminator ending exactly at offset + length; the length field is not read.
        private static bool WalkMobileIncoming(byte[] data, int offset, int length, in ClassicFraming framing,
            out int rows)
        {
            rows = 0;
            int start = MobileIncomingEquipmentStart(framing);
            if (length < start + MobileIncomingTerminatorLength || data[offset] != MobileIncomingId)
            {
                return false;
            }

            int end = offset + length;
            int at = offset + start;
            int count = 0;
            while (true)
            {
                int size = RowSize(data, at, end - at, framing);
                if (size <= 0)
                {
                    return false;
                }

                if (size == MobileIncomingTerminatorLength && ReadU32(data, at) == 0)
                {
                    if (at + size != end)
                    {
                        return false;
                    }

                    rows = count;
                    return true;
                }

                at += size;
                count++;
            }
        }

        // Size of the row or terminator at offset, or 0 if it does not fit in length bytes.
        private static int RowSize(byte[] data, int offset, int length, in ClassicFraming framing)
        {
            if (!InBounds(data, offset, length) || length < 4)
            {
                return 0;
            }

            if (ReadU32(data, offset) == 0)
            {
                return MobileIncomingTerminatorLength;
            }

            if (length < 7)
            {
                return 0;
            }

            int size = framing.NewEquipment || (data[offset + 4] & 0x80) != 0 ? 9 : 7;
            return length < size ? 0 : size;
        }

        private static bool InBounds(byte[] data, int offset, int length)
        {
            return data != null && offset >= 0 && length >= 0 && offset <= data.Length - length;
        }

        private static bool HasRoom(byte[] data, int offset, int length, int frame)
        {
            return InBounds(data, offset, length) && length >= frame;
        }

        private static bool IsFrame(byte[] data, int offset, int length, int frame, byte id)
        {
            return InBounds(data, offset, length) && length == frame && data[offset] == id;
        }

        private static ushort ReadU16(byte[] b, int o)
        {
            return (ushort)((b[o] << 8) | b[o + 1]);
        }

        private static uint ReadU32(byte[] b, int o)
        {
            return ((uint)b[o] << 24) | ((uint)b[o + 1] << 16) | ((uint)b[o + 2] << 8) | b[o + 3];
        }

        private static void WriteU16(byte[] b, int o, ushort v)
        {
            b[o] = (byte)(v >> 8);
            b[o + 1] = (byte)v;
        }

        private static void WriteU32(byte[] b, int o, uint v)
        {
            b[o] = (byte)(v >> 24);
            b[o + 1] = (byte)(v >> 16);
            b[o + 2] = (byte)(v >> 8);
            b[o + 3] = (byte)v;
        }
    }
}
