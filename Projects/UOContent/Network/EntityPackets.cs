/*************************************************************************
 * ModernUO                                                              *
 * Copyright 2019-2026 - ModernUO Development Team                       *
 * Email: hi@modernuo.com                                                *
 * File: EntityPackets.cs                                                *
 *                                                                       *
 * This program is free software: you can redistribute it and/or modify  *
 * it under the terms of the GNU General Public License as published by  *
 * the Free Software Foundation, either version 3 of the License, or     *
 * (at your option) any later version.                                   *
 *                                                                       *
 * You should have received a copy of the GNU General Public License     *
 * along with this program.  If not, see <http://www.gnu.org/licenses/>. *
 *************************************************************************/

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace Server.Network
{
    public static class EntityPackets
    {
        public const int MaxRecordsPerBundle =
            (ushort.MaxValue - PacketContainerBuilder.MinPacketLength) / OutgoingEntityPackets.BundledWorldEntityLength;
        private const int MaxInitialStackBytes = 1024;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void SendBatchEntities(this NetState ns, IReadOnlyCollection<IEntity> entities) =>
            ns.SendBatchEntities(entities, entities.Count);

        public static void SendBatchEntities(this NetState ns, IEnumerable<IEntity> entities, int estimatedCount)
        {
            if (ns?.HighSeas != true || ns.CannotSendPackets())
            {
                return;
            }

            long estimatedLength = PacketContainerBuilder.MinPacketLength
                                   + (long)OutgoingEntityPackets.BundledWorldEntityLength * Math.Max(0, estimatedCount);
            int stackLength = (int)Math.Clamp(estimatedLength, PacketContainerBuilder.MinPacketLength, MaxInitialStackBytes);
            Span<byte> initialBuffer = stackalloc byte[stackLength];

            var builder = new PacketContainerBuilder(initialBuffer);
            var chunkCount = 0;
            var sentAny = false;

            try
            {
                foreach (var entity in entities)
                {
                    if (chunkCount == MaxRecordsPerBundle)
                    {
                        ns.Send(builder.Finalize());
                        builder.Dispose();
                        builder = new PacketContainerBuilder(initialBuffer);
                        chunkCount = 0;
                        sentAny = true;
                    }

                    var buffer = builder.GetSpan(OutgoingEntityPackets.BundledWorldEntityLength).InitializePacket();
                    var bytesWritten = OutgoingEntityPackets.CreateWorldEntity(buffer, entity, true, uohdFields: false);
                    builder.Advance(bytesWritten);
                    chunkCount++;
                }

                if (chunkCount > 0 || !sentAny)
                {
                    ns.Send(builder.Finalize());
                }
            }
            finally
            {
                builder.Dispose();
            }
        }
    }
}
