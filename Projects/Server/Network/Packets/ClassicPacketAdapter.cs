using System;
using System.Buffers;
using Server.Buffers;
using Uohd.Movement;

namespace Server.Network;

public static class ClassicPacketAdapter
{
    public static readonly ClassicFraming Extended = new ClassicFraming(true, true, true, true, false);

    private delegate bool Decoder<T>(byte[] data, int offset, int length, in ClassicFraming frame, out T value);
    internal delegate bool Encoder<T>(byte[] data, int offset, int length, in ClassicFraming frame, in T value, out int written);

    // NetState dispatches a bounded payload after consuming the packet ID.
    private static bool Read<T>(SpanReader reader, byte id, in ClassicFraming frame, Decoder<T> decode, out T value)
    {
        int length = ClassicWire.PacketLength(id, PacketDirection.ClientToServer, frame);
        if (reader.Remaining != length - 1)
        {
            value = default;
            return false;
        }

        var bytes = STArrayPool<byte>.Shared.Rent(length);
        try
        {
            bytes[0] = id;
            reader.Buffer[reader.Position..].CopyTo(bytes.AsSpan(1));
            return decode(bytes, 0, length, frame, out value);
        }
        finally
        {
            STArrayPool<byte>.Shared.Return(bytes);
        }
    }

    public static bool ReadMove(SpanReader reader, out MoveRequestFields value) =>
        Read(reader, ClassicWire.MoveRequestId, Extended, ClassicWire.TryReadMoveRequest, out value);

    public static bool ReadDrop(SpanReader reader, bool grid, out DropRequestFields value) =>
        Read(reader, ClassicWire.DropRequestId, grid ? Extended : default, ClassicWire.TryReadDropRequest, out value);

    public static bool ReadResync(SpanReader reader) =>
        Read(reader, ClassicWire.MoveAckId, Extended, DecodeResync, out bool _);

    private static bool DecodeResync(byte[] bytes, int offset, int length, in ClassicFraming frame, out bool valid) =>
        valid = ClassicWire.TryReadResyncRequest(bytes, offset, length);

    internal static int Write<T>(Span<byte> destination, byte id, in ClassicFraming frame, in T value, Encoder<T> encode)
    {
        int length = ClassicWire.PacketLength(id, PacketDirection.ServerToClient, frame);
        var bytes = STArrayPool<byte>.Shared.Rent(length);
        try
        {
            if (!encode(bytes, 0, length, frame, value, out int written) || written != length)
            {
                throw new InvalidOperationException($"Cannot encode packet {id:X2}.");
            }
            bytes.AsSpan(0, written).CopyTo(destination);
            return written;
        }
        finally
        {
            STArrayPool<byte>.Shared.Return(bytes);
        }
    }

    internal static int AddEquipment(byte[] bytes, int offset, in ClassicFraming frame,
        uint serial, int graphic, Layer layer, int hue)
    {
        // Bit 15 signals the optional hue in legacy rows.
        var row = new EquipmentFields(serial, (ushort)(graphic & (frame.NewEquipment ? 0xFFFF : 0x7FFF)),
            (byte)layer, (ushort)hue);
        if (!ClassicWire.TryWriteEquipment(bytes, offset, bytes.Length - offset, frame, row, out int written))
        {
            throw new InvalidOperationException("Invalid equipment row.");
        }
        return offset + written;
    }
}
