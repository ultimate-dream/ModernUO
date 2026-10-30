using System;
using System.Collections.Generic;

namespace Uohd.Enclosures
{
    public sealed class MobileTemplate
    {
        public uint Owner, Definition, Revision;
        public int Map, X, Y, Z;
        public RoomTable Topology;
        public static RoomTable Bake(uint owner, uint definition, IList<ColumnInput> local)
        {
            var columns = new List<EnclosureColumn>(); foreach (var c in local) { columns.Add(ColumnBuilder.Build(c)); }
            VolumeBuilder.Calculate(unchecked((int)owner), columns, new EdgeBarrier[0]);
            return RoomTopology.Build(unchecked((int)owner), 0, 0, definition, true, columns);
        }
        public SpatialStamp Locate(EnclosureColumn localGeometry, int subX, int subY, int worldZ)
        {
            if (Topology == null) { return new SpatialStamp(); }
            var stamp = Topology.Locate(localGeometry, subX, subY, worldZ-Z);
            if (stamp.Floor != EnclosureConstants.Below) { stamp.Floor += Z; }
            if (stamp.Cap != EnclosureConstants.Sky) { stamp.Cap += Z; }
            return stamp;
        }
    }
}
