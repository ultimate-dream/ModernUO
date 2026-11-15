#define ENCLOSURES_MODERN
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
#if ENCLOSURES_MODERN
using System.Buffers;
#endif
using Server.Items;
using Server.Network;
using Uohd.Enclosures;

namespace Server.Enclosures
{
    public static class EnclosureService
    {
        private sealed class Observer
        {
            public NetState State;
            public int Map;
            public bool Accepted;
            public ulong Content;
            public Task<Tuple<bool,string>> Verification;
            public readonly Dictionary<ChunkKey, uint> Sent = new Dictionary<ChunkKey, uint>();
            public readonly Dictionary<uint, uint> Boats = new Dictionary<uint, uint>();
            public readonly Dictionary<uint, uint> Definitions = new Dictionary<uint, uint>();
        }
        private static readonly Dictionary<int, EnclosureRebuilder> _maps = new Dictionary<int, EnclosureRebuilder>();
        private static readonly Dictionary<uint, MobileTemplate> _boats = new Dictionary<uint, MobileTemplate>();
        private static readonly Dictionary<int, ColumnInput[]> _hulls = new Dictionary<int, ColumnInput[]>();
        private static readonly Dictionary<int,Task<Tuple<bool,string>>> _verification = new Dictionary<int,Task<Tuple<bool,string>>>();
        private static readonly List<Observer> _observers = new List<Observer>();
        private static readonly string _root = Path.Combine(Core.BaseDirectory, "Data", "enclosures");
#if ENCLOSURES_MODERN
        private static TimerExecutionToken _timer;
        public static unsafe void Configure()
        {
            IncomingExtendedCommandPackets.RegisterExtended(EnclosureWire.Subcommand, true, &Subscribe);
            EnsureShapes(); EnclosureEvents.Changed += Changed; EnclosureEvents.ItemChanged += DoorChanged; EnclosureEvents.ReadDoors = AppendDoors;
        }
        public static void Initialize()
        { Timer.StartTimer(TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(100), Tick, out _timer); }
        private static void Subscribe(NetState ns, SpanReader reader)
        {
            if (reader.Remaining != 10) { return; }
            var body = new byte[10]; for (int i = 0; i < body.Length; i++) { body[i] = reader.ReadByte(); }
            Subscribe(ns, body);
        }
        private static void Send(NetState ns, byte[] bytes) { ns.Send(bytes); }
#else
        private static Timer _timer;
        public static void Configure()
        { PacketHandlers.RegisterExtended(EnclosureWire.Subcommand, true, Subscribe); EnsureShapes(); EnclosureEvents.Changed += Changed; EnclosureEvents.ItemChanged += DoorChanged; EnclosureEvents.ReadDoors = AppendDoors; }
        public static void Initialize()
        { _timer = Timer.DelayCall(TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(100), Tick); }
        private static void Subscribe(NetState ns, PacketReader reader)
        {
            if (reader.Size != 15) { return; }
            var body = new byte[10]; for (int i = 0; i < body.Length; i++) { body[i] = reader.ReadByte(); }
            Subscribe(ns, body);
        }
        private sealed class EnclosurePacket : Packet
        {
            public EnclosurePacket(byte[] bytes) : base(0xBF)
            { EnsureCapacity(bytes.Length); m_Stream.Write(bytes, 3, bytes.Length - 3); }
        }
        private static void Send(NetState ns, byte[] bytes) { ns.Send(new EnclosurePacket(bytes)); }
#endif
        private static bool DeferVerification()
        {
#if ENCLOSURES_MODERN
            return World.Saving || World.WorldState == WorldState.PendingSave;
#else
            return World.Saving;
#endif
        }
        private static void EnsureShapes()
        { if (!Uohd.World.Shapes.Loaded) { Uohd.World.Shapes.Load(Path.Combine(Core.BaseDirectory, "Data", "shapes.jsonl")); } }
        private static ulong Content(int map)
        {
            string directory=Path.Combine(_root,map.ToString());
            try { return File.Exists(Path.Combine(directory,MapArchive.FileName)) ? new MapArchive(directory).Content : 0; }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { return 0; }
        }
        private static void Subscribe(NetState ns, byte[] body)
        {
            if (ns.Mobile == null || ns.Mobile.Map == null || ns.Mobile.Map == Map.Internal) { return; }
            ulong expected;
            try { expected = EnclosureWire.ReadControl(body, EnclosureWire.Subscribe); }
            catch (InvalidDataException) { return; }
            int map = ns.Mobile.Map.MapID; ulong content = Content(map);
            if (content == 0 || content != expected) { Send(ns, EnclosureWire.Control(EnclosureWire.Unavailable, content)); return; }
            for (int i = _observers.Count - 1; i >= 0; i--) { if (_observers[i].State == ns) { _observers.RemoveAt(i); } }
            Task<Tuple<bool,string>> verification;
            if (!_verification.TryGetValue(map,out verification))
            {
                string archive=Path.Combine(_root,map.ToString()), assets=Path.GetDirectoryName(Core.FindDataFile("tiledata.mul")), shapes=Path.Combine(Core.BaseDirectory,"Data");
                verification=Task.Run(()=> { string reason; bool valid=GeometryContract.Verify(archive,assets,shapes,out reason,DeferVerification); return Tuple.Create(valid,reason); });
                _verification[map]=verification;
            }
            _observers.Add(new Observer { State=ns,Map=map,Content=content,Verification=verification });
        }
        private static EnclosureRebuilder Rebuilder(Map map)
        {
            EnclosureRebuilder result;
            if (!_maps.TryGetValue(map.MapID, out result))
            { _maps.Add(map.MapID, result = new EnclosureRebuilder(_root, map.MapID, new MapEnclosureSource(map))); }
            return result;
        }
        private static void Changed(Map map, Point3D position, BaseMulti multi, bool present, bool definitionChanged)
        {
            if (map == null || map == Map.Internal) { return; }
            if (multi.EnclosureMobile)
            {
                uint owner = unchecked((uint)multi.Serial.Value); MobileTemplate boat;
                if (!_boats.TryGetValue(owner, out boat)) { _boats.Add(owner, boat = new MobileTemplate { Owner = owner }); }
                if (present && (boat.Topology == null || definitionChanged))
                {
                    ColumnInput[] local;
                    if (!_hulls.TryGetValue(multi.ItemID, out local))
                    {
                        var list = multi.Components; var inputs = new List<ColumnInput>();
                        for (int x = 0; x < list.Width; x++)
                        {
                            for (int y = 0; y < list.Height; y++)
                            {
                                var c = new ColumnInput { X = x + list.Min.X, Y = y + list.Min.Y };
                                foreach (var t in list.Tiles[x][y])
                                { var shape = ShapeAdapter.Get(t.ID); if (shape != null) { c.Pieces.Add(new StructuralPiece { X = c.X, Y = c.Y, Z = t.Z, Graphic = t.ID, Shape = shape, Roof = shape.Class == PieceClass.Roof }); } }
                                if (c.Pieces.Count != 0) { inputs.Add(c); }
                            }
                        }
                        _hulls[multi.ItemID] = local = inputs.ToArray();
                    }
                    boat.Definition++; boat.Topology = MobileTemplate.Bake(owner, boat.Definition, local);
                }
                boat.Revision++; boat.Map = present ? map.MapID : -1; boat.X = position.X; boat.Y = position.Y; boat.Z = position.Z;
                return;
            }
            var components = multi.Components;
            Rebuilder(map).Invalidate(position.X + components.Min.X, position.Y + components.Min.Y, position.X + components.Max.X, position.Y + components.Max.Y);
        }
        private sealed class DoorSite { public Map Map; public Point3D Position; public int Graphic; }
        private static bool _initialized, _loadingBaseline;
        private static readonly Dictionary<int,RebuildIndex> _baseline=new Dictionary<int,RebuildIndex>();
        private static bool Baseline(Map map,Point3D p,int graphic)
        {
            RebuildIndex index;
            if (!_baseline.TryGetValue(map.MapID,out index)) { _baseline[map.MapID]=index=new RebuildIndex(Path.Combine(_root,map.MapID.ToString()),map.MapID); }
            return index.HasDoor(p.X,p.Y,p.Z,graphic);
        }
        private static readonly Dictionary<uint,DoorSite> _doors = new Dictionary<uint,DoorSite>();
        private static void DoorChanged(Map map, Point3D position, Item item, bool present)
        {
            // Base Item.Deserialize can enter the map before BaseDoor fields are read.
            // The first timer tick audits fully loaded items after every initializer.
            if (!_initialized) { return; }
            var door = item as BaseDoor; if (door == null || map == null || map == Map.Internal) { return; }
            uint serial = unchecked((uint)door.Serial.Value); DoorSite old;
#if ENCLOSURES_MODERN
            int graphic=door.ClosedId;
#else
            int graphic=door.ClosedID;
#endif
            var closed = door.Open ? new Point3D(door.X-door.Offset.X,door.Y-door.Offset.Y,door.Z-door.Offset.Z) : door.Location;
            if (_doors.TryGetValue(serial,out old))
            {
                if (present && old.Map == map && old.Position == closed && old.Graphic == graphic) { return; }
                Rebuilder(old.Map).Invalidate(old.Position.X-1,old.Position.Y-1,old.Position.X+1,old.Position.Y+1); _doors.Remove(serial);
            }
            if (present)
            {
                _doors[serial] = new DoorSite { Map=map,Position=closed,Graphic=graphic };
                // An unchanged baked door needs no dynamic table, including during world load.
                if (!_loadingBaseline || !Baseline(map,closed,graphic)) { Rebuilder(map).Invalidate(closed.X-1,closed.Y-1,closed.X+1,closed.Y+1); }
            }
            else if (old==null && Baseline(map,closed,graphic)) { Rebuilder(map).Invalidate(closed.X-1,closed.Y-1,closed.X+1,closed.Y+1); }
        }
        private static void AuditDoors()
        {
            _initialized=true; _loadingBaseline=true;
            foreach (var item in World.Items.Values)
            { var door=item as BaseDoor; if (door!=null && !door.Deleted && door.Parent==null) { DoorChanged(door.Map,door.Location,door,true); } }
            _loadingBaseline=false;
            var present=new HashSet<string>();
            foreach (var d in _doors.Values) { present.Add(d.Map.MapID+":"+d.Position.X+":"+d.Position.Y+":"+d.Position.Z+":"+d.Graphic); }
            // Missing or changed saved doors are edits relative to the baked standard world.
            for (int id=0;id<Map.Maps.Length;id++)
            {
                var map=Map.Maps[id]; if (map==null || map==Map.Internal) { continue; }
                string directory=Path.Combine(_root,map.MapID.ToString()); if (!File.Exists(Path.Combine(directory,RebuildIndex.FileName))) { continue; }
                RebuildIndex index; if (!_baseline.TryGetValue(map.MapID,out index)) { _baseline[map.MapID]=index=new RebuildIndex(directory,map.MapID); }
                foreach (var d in index.Doors)
                { if (!present.Contains(map.MapID+":"+d.X+":"+d.Y+":"+d.Z+":"+d.Graphic)) { Rebuilder(map).Invalidate(d.X-1,d.Y-1,d.X+1,d.Y+1); } }
            }
        }
        private static void AppendDoors(Map map,int x,int y,ColumnInput input)
        {
#if ENCLOSURES_MODERN
            foreach (var door in map.GetItemsInRange<BaseDoor>(new Point3D(x,y,0),2))
#else
            var items = map.GetItemsInRange(new Point3D(x,y,0),2);
            foreach (Item item in items)
#endif
            {
#if !ENCLOSURES_MODERN
                var door = item as BaseDoor; if (door == null) { continue; }
#endif
                if (door.Deleted || door.Parent != null) { continue; }
                var closed = door.Open ? new Point3D(door.X-door.Offset.X,door.Y-door.Offset.Y,door.Z-door.Offset.Z) : door.Location;
                if (closed.X != x || closed.Y != y) { continue; }
#if ENCLOSURES_MODERN
                int graphic = door.ClosedId;
#else
                int graphic = door.ClosedID;
#endif
                var shape = ShapeAdapter.Get(graphic);
                input.Pieces.Add(new StructuralPiece { Graphic=graphic,X=x,Y=y,Z=closed.Z,Door=true,Open=false,Shape=shape,Height=TileData.ItemTable[graphic].Height });
            }
#if !ENCLOSURES_MODERN
            items.Free();
#endif
        }
        private static void Tick()
        {
            EnsureShapes();
            if (!_initialized) { AuditDoors(); }
            foreach (var map in _maps.Values) { if (map.Busy) { map.Step(32); break; } }
            for (int i = _observers.Count - 1; i >= 0; i--)
            {
                var observer = _observers[i]; var ns = observer.State; var mobile = ns.Mobile;
                if (!ns.Running || mobile == null || mobile.Map == null || mobile.Map.MapID != observer.Map)
                { _observers.RemoveAt(i); continue; }
                if (!observer.Accepted)
                {
                    if (!observer.Verification.IsCompleted) { continue; }
                    if (observer.Verification.IsFaulted || !observer.Verification.Result.Item1)
                    { Send(ns,EnclosureWire.Control(EnclosureWire.Unavailable,observer.Content)); _observers.RemoveAt(i); continue; }
                    Send(ns,EnclosureWire.Control(EnclosureWire.Reset,observer.Content)); observer.Accepted=true;
                }
#if ENCLOSURES_MODERN
                // As far as items go (doors, multis), plus the light margin (PROTOCOL.md, items).
                int range = Core.ItemUpdateRange + EnclosureConstants.LightMargin;
#else
                // As far as items go (doors, multis), plus the light margin (PROTOCOL.md, items).
                int range = Math.Max(ns.UpdateRange, Core.ItemUpdateRange) + EnclosureConstants.LightMargin;
#endif
                int x0 = mobile.X-range, x1 = mobile.X+range, y0 = mobile.Y-range, y1 = mobile.Y+range;
                EnclosureRebuilder rebuilder;
                if (_maps.TryGetValue(observer.Map, out rebuilder))
                {
                    var stale = new List<ChunkKey>();
                    foreach (var key in observer.Sent.Keys)
                    { RoomTable t; if (!rebuilder.Tables.TryGetValue(key,out t) || !t.Near(x0,y0,x1,y1)) { stale.Add(key); } }
                    foreach (var key in stale) { observer.Sent.Remove(key); }
                    int budget = 2;
                    foreach (var pair in rebuilder.Tables)
                    {
                        var table = pair.Value; uint sent;
                        if (!table.Near(x0,y0,x1,y1) || observer.Sent.TryGetValue(pair.Key,out sent) && sent == table.Revision) { continue; }
                        foreach (var packet in EnclosureWire.Encode(table)) { Send(ns,packet); }
                        observer.Sent[pair.Key] = table.Revision; if (--budget == 0) { break; }
                    }
                }
                foreach (var pair in _boats)
                {
                    var boat = pair.Value; uint sent;
                    bool visible = boat.Map == observer.Map && Math.Abs(boat.X - mobile.X) <= range + 32 && Math.Abs(boat.Y - mobile.Y) <= range + 32;
                    if (!visible)
                    {
                        if (observer.Boats.Remove(pair.Key)) { Send(ns, EnclosureWire.Place(pair.Key, boat.Revision, -1, 0, 0, 0, boat.Definition, 0)); observer.Definitions.Remove(pair.Key); }
                        continue;
                    }
                    if (!observer.Definitions.TryGetValue(pair.Key, out sent) || sent != boat.Definition)
                    { foreach (var packet in EnclosureWire.Encode(boat.Topology, EnclosureWire.Template)) { Send(ns, packet); } observer.Definitions[pair.Key] = boat.Definition; }
                    if (!observer.Boats.TryGetValue(pair.Key, out sent) || sent != boat.Revision)
                    { Send(ns, EnclosureWire.Place(pair.Key, boat.Revision, boat.Map, boat.X, boat.Y, boat.Z, boat.Definition, 1)); observer.Boats[pair.Key] = boat.Revision; }
                }
            }
        }
    }
}
