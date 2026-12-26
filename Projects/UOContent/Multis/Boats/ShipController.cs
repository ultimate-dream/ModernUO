// Shared shard implementation. Edit UltimateProtocol/shared/ships.
using System;
using System.Collections.Generic;
using Server.Gumps;
using Server.Items;
using Server.Network;
using Uohd.Ships;
#if NET10_0_OR_GREATER
using System.Buffers;
#endif

namespace Server
{
    // Keep map storage, walk packets and multi collision in deck coordinates.
    // Resolve entities before comparing positions or spawning world-space effects.
    public static class PhysicalPosition
    {
        public static WorldPose Of(IPoint3D point, bool hands = false)
        {
            if (point is Item held && held.RootParent is IEntity root)
            {
                point = root;
            }
            if (point is Mobile m)
            {
                return Multis.ShipController.FrameOf(m).Resolve(
                    WorldPose.FromTile(m.X, m.Y, m.Z, m.SubX, m.SubY, m.FineFacing), hands);
            }
            if (point is Item item)
            {
                return Multis.ShipController.FrameOf(item).Resolve(WorldPose.FromTile(
                    item.X, item.Y, item.Z, item.SubX, item.SubY, item.FineFacing == Item.FineFacingNone ? 0 : item.FineFacing));
            }
            return WorldPose.FromTile(point.X, point.Y, point.Z);
        }

        public static Point3D Tile(IPoint3D point)
        {
            var pose = Of(point);
            return new Point3D(pose.TileX, pose.TileY, pose.Z);
        }

        // Physics bodies are simulated in their own frame, including when the
        // actor and the body belong to different sides of a gangplank.
        public static WorldPose RelativeTo(WorldPose actor, IEntity body) =>
            Multis.ShipController.FrameOf(body).ToLocal(actor);
    }
}

namespace Server.Multis
{
    public sealed class ShipController
    {
        private static readonly Dictionary<BaseBoat, ShipController> Ships = new Dictionary<BaseBoat, ShipController>();
        private static readonly HashSet<Mobile> Clients = new HashSet<Mobile>();
        private static readonly HashSet<Mobile> InstrumentClients = new HashSet<Mobile>();
        private static readonly HashSet<Mobile> Seated = new HashSet<Mobile>();
        public static bool Enabled { get; private set; }
        public static bool UnderWay(BaseBoat boat) => Ships.TryGetValue(boat, out var ship) && ship.Moving;

        // A nearby body's storage tile can be several tiles away from its
        // world contact point. Widen only the broad phase near active boats.
        internal static int ContactRange(Map map, WorldPose actor, int radius)
        {
            foreach (var boat in Ships.Keys)
            {
                if (boat.Map == map && Math.Abs(boat.X - actor.TileX) <= ShipHull.Radius + radius &&
                    Math.Abs(boat.Y - actor.TileY) <= ShipHull.Radius + radius)
                {
                    return radius + ShipHull.Radius;
                }
            }
            return radius;
        }

        private static bool AtDeckHeight(BaseBoat boat, IEntity entity) =>
            entity.Z >= boat.Z && entity.Z < boat.Z + 20;

        private static Rectangle2D ExpandBounds(Map map, Rectangle2D bounds)
        {
            const int radius = ShipHull.Radius;
            int left = bounds.X, top = bounds.Y, right = bounds.End.X, bottom = bounds.End.Y;
            foreach (var boat in Ships.Keys)
            {
                if (boat.Map != map || boat.X + radius < bounds.X || boat.X - radius >= bounds.End.X ||
                    boat.Y + radius < bounds.Y || boat.Y - radius >= bounds.End.Y)
                {
                    continue;
                }
                left = Math.Min(left, boat.X - radius);
                top = Math.Min(top, boat.Y - radius);
                right = Math.Max(right, boat.X + radius + 1);
                bottom = Math.Max(bottom, boat.Y + radius + 1);
            }
            return new Rectangle2D(left, top, right - left, bottom - top);
        }

        internal static EntityFrame FrameOf(IEntity entity)
        {
            if (Ships.Count == 0 || entity?.Map == null)
            {
                return default;
            }
            var boat = BaseBoat.FindBoatAt(entity.Location, entity.Map);
            if (boat == null || !Ships.TryGetValue(boat, out var ship) || !AtDeckHeight(boat, entity))
            {
                return default;
            }
            return new EntityFrame((uint)boat.Serial.Value, ship._frame, boat.X, boat.Y, (int)boat.Facing * 450,
                ship._pilot == entity ? -boat.TillerManDistance : 0, ship._tiller.Z);
        }

        private readonly BaseBoat _boat;
        private readonly TillerMan _tiller;
        private Mobile _captain, _pilot;
        private ShipFrame _frame;
        private readonly ShipHull _hull;
        private bool _checkedTerrain;

        // Only the synchronous proxy update for a validated step can skip
        // the cardinal water test. Placement and stock sailing still use it.
        internal static bool CheckedTerrain(BaseBoat boat) =>
            Ships.TryGetValue(boat, out var ship) && ship._checkedTerrain;
        private double _forward, _side;
        private SailSetting _sail = SailSetting.Cruise;
        private double _throttle;
        private byte _speed;
        private ShipMotion _motion;
        private double TargetThrottle => ManualHelm.Throttle(_sail, _boat.NorthID);
        private int _nudge, _turn, _aim = -1, _stepsLeft;
        private bool _course;
        private bool _manual, _braking;
        private ManualHelm _helm;
        private int _brakeKey;
        private long _lastInput;
        private int _idle;
        private bool Moving => _course || _forward != 0 || _side != 0 || _turn != 0 || _nudge != 0 || _helm.Turning;

        private ShipController(TillerMan tiller)
        {
            _boat = tiller.Boat;
            _tiller = tiller;
            _frame.Heading = (int)_boat.Facing * 450;
            if ((uint)_boat.NorthID < 24 && _boat.HoldDistance >= 4 && _boat.HoldDistance <= 5 &&
                _boat.TillerManDistance >= -5 && _boat.TillerManDistance <= -4)
            {
                _hull = new ShipHull();
            }
        }

        public const string ModernUoSettingKey = "movement.subTileSailingEnabled";
        public const string ServUoConfigKey = "Movement.SubTileSailingEnabled";
        private static bool _configured;
        private static bool _initialized;

        public static void Configure()
        {
            _configured = true;
#if NET10_0_OR_GREATER
            SetEnabled(ServerConfiguration.GetOrUpdateSetting(ModernUoSettingKey, false));
#else
            SetEnabled(Config.Get(ServUoConfigKey, false));
#endif
        }

        public static void SetEnabled(bool enabled)
        {
            Enabled = enabled;
            if (!Enabled)
            {
                foreach (var ship in Ships.Values)
                {
                    ship.Release();
                }
                Ships.Clear();
                EntityPosition.Project = null;
            }
            foreach (var client in Clients)
            {
                Policy(client);
            }
        }

        public static void Initialize()
        {
            if (!_configured)
            {
                Configure();
            }
            if (_initialized)
            {
                return;
            }
            _initialized = true;
            EntityPosition.ExpandBounds = ExpandBounds;
            EventSink.Movement += e =>
            {
                if (Seated.Contains(e.Mobile))
                {
                    e.Blocked = true;
                }
            };
#if NET10_0_OR_GREATER
            EventSink.Disconnected += Disconnect;
            unsafe
            {
                IncomingExtendedCommandPackets.RegisterExtended(ShipSnapshot.Command, true, &Receive);
            }
#else
            EventSink.Disconnected += e => Disconnect(e.Mobile);
            PacketHandlers.RegisterExtended(ShipSnapshot.Command, true, Receive);
#endif
        }

        private static void Disconnect(Mobile from)
        {
            Clients.Remove(from);
            InstrumentClients.Remove(from);
            foreach (var ship in Ships.Values)
            {
                if (ship._captain == from)
                {
                    ship.Release();
                    ship.Broadcast();
                }
            }
        }

        private static void Policy(Mobile m) =>
            Send(m, new ShipSnapshot { Flags = Enabled ? ShipFlags.Enabled : 0 });

#if NET10_0_OR_GREATER
        private static void Receive(NetState state, SpanReader reader)
        {
            int extra = reader.Remaining - (ShipSnapshot.RequestSize - 5);
#else
        private static void Receive(NetState state, PacketReader reader)
        {
            int extra = reader.Size - ShipSnapshot.RequestSize;
#endif
            if (extra < 0 || reader.ReadByte() != ShipSnapshot.Version) return;
            var op = (Helm)reader.ReadByte();
#if NET10_0_OR_GREATER
            var serial = (Serial)reader.ReadUInt32();
#else
            var serial = (Serial)reader.ReadInt32();
#endif
            int value = reader.ReadUInt16();
            if (op != Helm.SetName)
            {
                if (extra == 0) Request(state.Mobile, op, serial, value);
                return;
            }
            if (!ShipSnapshot.Valid(op, value) || extra != value * 2) return;
            var chars = new char[value];
            for (int i = 0; i < value; i++)
            {
                chars[i] = (char)reader.ReadUInt16();
                if (char.IsControl(chars[i])) return;
            }
            string name = new string(chars);
            for (int i = 0; i < name.Length; i++)
            {
                if (!char.IsSurrogate(name[i])) continue;
                if (!char.IsSurrogatePair(name, i)) return;
                i++;
            }
            Request(state.Mobile, op, serial, value, name);
        }

#if NET10_0_OR_GREATER
        private static void Send(Mobile m, ShipSnapshot snapshot) => m.NetState?.Send(snapshot.Encode());
#else
        private sealed class FramePacket : Packet
        {
            public FramePacket(byte[] bytes) : base(0xBF)
            {
                EnsureCapacity(bytes.Length);
                m_Stream.Write(bytes, 3, bytes.Length - 3);
            }
        }

        private static void Send(Mobile m, ShipSnapshot snapshot) => m.NetState?.Send(new FramePacket(snapshot.Encode()));
#endif

        private static bool Eligible(Mobile m, BaseBoat boat)
        {
            return m != null && !m.Deleted && m.Alive && m.NetState != null &&
                boat != null && !boat.Deleted && boat.Map != Map.Internal && m.Map == boat.Map &&
#if !NET10_0_OR_GREATER
                !boat.Scuttled && boat.Pilot == null &&
#endif
                AtDeckHeight(boat, m) && boat.Contains(m) && boat.CanCommand(m);
        }

        private static bool CanUse(Mobile m, TillerMan tiller) =>
            tiller != null && !tiller.Deleted && Eligible(m, tiller.Boat) &&
            tiller.Boat.TillerMan == tiller && m.CanSee(tiller);

        private static bool CanSit(Mobile m) =>
            !m.Mounted && !m.Flying && m.Body.IsHuman && !Seated.Contains(m);

        private void TakeHelm(Mobile m)
        {
            Seated.Add(m);
            _captain = _pilot = m;
            Broadcast(openViewer: m);
        }

        private void StandUp()
        {
            // Hand the current course to the tillerman. The captain must
            // remain aboard and connected, just as for a spoken order.
            Seated.Remove(_pilot);
            _pilot = null;
            Turn(0);
            _brakeKey = 0;
            Broadcast();
        }

        public static bool Open(Mobile m, TillerMan tiller, bool togglePilot = false)
        {
            if (!CanUse(m, tiller))
            {
                return false;
            }
            var boat = tiller.Boat;
            Ships.TryGetValue(boat, out var ship);
            // The movement switch controls the simulation, not access to the helm.
            // A stock movement timer must be stopped before taking fine control.
#if NET10_0_OR_GREATER
            m.CloseGump<BoatControlsGump>();
#else
            m.CloseGump(typeof(BoatControlsGump));
#endif
            if (!Enabled || !Clients.Contains(m) || ship == null && (boat.IsMoving || boat.IsTurning))
            {
                m.SendGump(new BoatControlsGump(tiller));
                return true;
            }
            ship = ship ?? Attach(tiller);
            if (togglePilot && ship._pilot == m)
            {
                ship.StandUp();
                return true;
            }
            if (togglePilot && ship._pilot == null && CanSit(m))
            {
                ship.TakeHelm(m);
                return true;
            }
            ship.Publish(m, ShipFlags.Open);
            return true;
        }

        private static ShipController Attach(TillerMan tiller)
        {
            var ship = new ShipController(tiller);
            Ships.Add(tiller.Boat, ship);
            EntityPosition.Project = PhysicalPosition.Tile;
            ship.Schedule();
            return ship;
        }

        // Use the localized speech.mul keywords. Naming, navigation queries and
        // special vessels with a mobile crew still belong to the shard.
        public static bool TrySpeech(BaseBoat boat, SpeechEventArgs e, int keyword)
        {
            if (!Enabled || keyword < 0x45 || keyword > 0x6B || keyword == 0x60 ||
                !(boat.TillerMan is TillerMan tiller))
            {
                return false;
            }
            var from = e.Mobile;
            if (e.Handled || e.Blocked || tiller.Deleted || tiller.Boat != boat || !Eligible(from, boat))
            {
                return true;
            }
            Ships.TryGetValue(boat, out var ship);
            if (ship?._pilot != null && ship._pilot != from)
            {
                from.SendMessage("The helm is unavailable.");
                return true;
            }
            if (ship == null)
            {
                // The switch may have been enabled with a stock timer in flight.
                bool underway = boat.IsMoving && boat.Order == BoatOrder.Move;
                var direction = boat.Moving;
                if (boat.IsMoving || boat.IsTurning)
                {
                    boat.CancelStockMotion();
                }
                ship = Attach(tiller);
                if (underway)
                {
                    ship._captain = from;
                    ship.Sail(direction);
                }
            }
            ship.SpokenOrder(from, keyword, e.Speech);
            ship.Broadcast();
            return true;
        }

        private void SpokenOrder(Mobile from, int keyword, string speech)
        {
            if (keyword == 0x6A || keyword == 0x6B)
            {
                Order(keyword == 0x6A ? Helm.Lower : Helm.Raise);
                return;
            }
            if (keyword == 0x4F || keyword == 0x69)
            {
                _tiller.Say(Moving ? 501429 : 501443);
                Halt();
                return;
            }
            if (_boat.Anchored)
            {
                _tiller.Say(501419);
                return;
            }
            bool slow = keyword >= 0x50 && keyword <= 0x57;
            bool single = keyword >= 0x58 && keyword <= 0x5F;
            switch (keyword)
            {
                case 0x45: case 0x52: case 0x5A: case 0x68: Sail(Direction.North, slow, single); break;
                case 0x46: case 0x53: case 0x5B: Sail(Direction.South, slow, single); break;
                case 0x47: case 0x50: case 0x58: Sail(Direction.West, slow, single); break;
                case 0x48: case 0x51: case 0x59: Sail(Direction.East, slow, single); break;
                case 0x4B: case 0x54: case 0x5C: Sail(Direction.Up, slow, single); break;
                case 0x4C: case 0x55: case 0x5D: Sail(Direction.Right, slow, single); break;
                case 0x4D: case 0x57: case 0x5F: Sail(Direction.Left, slow, single); break;
                case 0x4E: case 0x56: case 0x5E: Sail(Direction.Down, slow, single); break;
                case 0x49: case 0x65: Turn(900); break;
                case 0x4A: case 0x66: Turn(-900); break;
                case 0x67: Turn(-1800); break;
                case 0x61: case 0x62: case 0x63: case 0x64:
                    if (!StartCourse(keyword, speech))
                    {
                        return;
                    }
                    break;
                default: return;
            }
            _captain = from;
            _tiller.Say(501429);
        }

        private void Turn(int angle)
        {
            _helm = default;
            _manual = _course = false;
            _nudge = 0;
            _aim = -1;
            _turn = angle;
        }

        private void Sail(Direction direction, bool? slow = null, bool single = false)
        {
            // Preserve a finite turn already in progress, but never latch a
            // mouse target or the last held rudder key as a spoken order.
            if (_manual || _course)
            {
                Halt();
            }
            _braking = false;
            _brakeKey = 0;
            // Explicit speech speeds retain their stock first step. Panel
            // orders leave the selected sail alone and build up thrust.
            if (slow.HasValue)
            {
                _sail = slow.Value ? SailSetting.Slow : SailSetting.Cruise;
                _throttle = TargetThrottle;
            }
            int x = 0, y = 0;
            Movement.Movement.Offset(direction, ref x, ref y);
            _forward = -y;
            _side = x;
            _stepsLeft = single ? ShipFrame.StepsPerTile : 0;
        }

        private bool StartCourse(int keyword, string speech)
        {
            int previous = _boat.NextNavPoint;
            if (keyword == 0x61)
            {
                _boat.NextNavPoint = 0;
            }
            else if (keyword >= 0x63 && !_boat.SelectNavPoint(speech, true))
            {
                return false;
            }
            if (!_boat.PrepareCourse(keyword == 0x64, true))
            {
                _boat.NextNavPoint = previous;
                return false;
            }
            Halt();
            _course = true;
            return true;
        }

        // The map points at a tile centre. Finish the fractional approach
        // after the multi crosses into the destination tile.
        internal bool SailTo(int x, int y)
        {
            double dx = x - _boat.X - _frame.X / (double)ShipFrame.Tile;
            double dy = y - _boat.Y - _frame.Y / (double)ShipFrame.Tile;
            double distance = Math.Sqrt(dx * dx + dy * dy);
            if (distance < .001)
            {
                return false;
            }
            _aim = ShipFrame.Wrap((int)Math.Round(Math.Atan2(dx, -dy) * 1800 / Math.PI));
            if (Math.Abs(ShipFrame.Delta(_frame.Heading, _aim)) <= ShipFrame.TurnStep)
            {
                _forward = Math.Min(1, distance * ShipFrame.StepsPerTile / _throttle);
            }
            return true;
        }

        // Standard gump packets let the helm work even without a ship-frame handshake.
        public sealed class BoatControlsGump : Gump
        {
            private readonly TillerMan _helm;

            internal BoatControlsGump(TillerMan helm) : base(48, 75)
            {
                TypeID = ShipSnapshot.StandardHelmGump;
                _helm = helm;
                var boat = helm.Boat;
                AddPage(0);
                // Name the control group after the actual tiller so the
                // standard helm can follow it through cardinal turns.
                AddGroup((int)helm.Serial.Value);
                AddBackground(0, 0, 316, 246, 5054);
                AddTextEntry(22, 15, 137, 24, 0x481, 1, boat.ShipName ?? "", ShipSnapshot.MaxName);
                AddLabel(166, 15, 0x35, boat.Anchored ? "At anchor" : boat.IsMoving ? "Under way" : "Stopped");
                Order(22, 48, Helm.Forward, "Forward");
                Order(166, 48, Helm.Backward, "Backward");
                Order(22, 80, Helm.Port, "Port");
                Order(166, 80, Helm.Starboard, "Starboard");
                Order(22, 112, Helm.Left, "Turn left");
                Order(166, 112, Helm.Right, "Turn right");
                Order(22, 144, boat.Anchored ? Helm.Raise : Helm.Lower, boat.Anchored ? "Raise anchor" : "Drop anchor");
                Order(166, 144, Helm.Stop, "Stop");
                Order(22, 176, Helm.Rename, "Save name");
                AddLabel(22, 207, 0x481, Enabled ? "Standard ship controls" : "Subtile sailing is off");
            }

            private void Order(int x, int y, Helm order, string label)
            {
                AddButton(x, y, 4005, 4007, (int)order, GumpButtonType.Reply, 0);
                AddLabel(x + 36, y, 0x481, label);
            }

#if NET10_0_OR_GREATER
            public override void OnResponse(NetState state, in RelayInfo info)
#else
            public override void OnResponse(NetState state, RelayInfo info)
#endif
            {
                var m = state.Mobile;
                if (info.ButtonID <= 0 || info.ButtonID > (int)Helm.Rename || !CanUse(m, _helm))
                {
                    return;
                }
                var boat = _helm.Boat;
                var order = (Helm)info.ButtonID;
                if (order == Helm.Rename)
                {
#if NET10_0_OR_GREATER
                    var name = info.GetTextEntry(1);
#else
                    var name = info.GetTextEntry(1)?.Text;
#endif
                    if (name == null) boat.BeginRename(m);
                    else
                    {
                        boat.EndRename(m, name);
                        Open(m, _helm);
                    }
                    return;
                }
                if (order < Helm.Raise || order > Helm.Right)
                {
                    return;
                }
                // Speech can start a ship even for a standard client. Keep
                // its panel usable without allowing it to override a pilot.
                if (Ships.TryGetValue(boat, out var current))
                {
                    if (!Clients.Contains(m) && current._pilot == null)
                    {
                        current._captain = m;
                        current.Order(order);
                        current.Broadcast();
                    }
                    Open(m, _helm);
                    return;
                }
                switch (order)
                {
                    case Helm.Raise: boat.RaiseAnchor(true); break;
                    case Helm.Lower: boat.LowerAnchor(true); break;
                    case Helm.Stop: boat.StopMove(true); break;
                    case Helm.Forward: boat.StartMove(Direction.North, true); break;
                    case Helm.Backward: boat.StartMove(Direction.South, true); break;
                    case Helm.Port: boat.StartMove(Direction.West, true); break;
                    case Helm.Starboard: boat.StartMove(Direction.East, true); break;
                    case Helm.Left: boat.StartTurn(-2, true); break;
                    case Helm.Right: boat.StartTurn(2, true); break;
                    default: return;
                }
                Open(m, _helm);
            }
        }

        private static void Request(Mobile m, Helm op, Serial serial, int value, string name = null)
        {
            if (m == null || !ShipSnapshot.Valid(op, value))
            {
                return;
            }
            if (op == Helm.Hello)
            {
                Clients.Add(m);
                InstrumentClients.Remove(m);
                Policy(m);
                return;
            }
            if (op == Helm.Instruments)
            {
                if (Clients.Contains(m)) InstrumentClients.Add(m);
                return;
            }
            if (!Clients.Contains(m) || !(World.FindItem(serial) is TillerMan tiller))
            {
                return;
            }
            if (op == Helm.Open)
            {
                if (!Open(m, tiller))
                {
                    m.SendMessage("Board the ship to use its helm.");
                }
                return;
            }
            if (!Enabled)
            {
                return;
            }
            var boat = tiller.Boat;
            if (boat == null || boat.TillerMan != tiller)
            {
                return;
            }
            Ships.TryGetValue(boat, out var ship);
            if (op == Helm.Stand && ship != null && ship._pilot == m)
            {
                ship.StandUp();
                return;
            }
            if (!CanUse(m, tiller) || ship == null)
            {
                return;
            }
            if (op == Helm.ReadName || op == Helm.SetName)
            {
                if (op == Helm.SetName) boat.EndRename(m, name);
                Send(m, new ShipSnapshot { Flags = ShipFlags.Name, Tiller = (uint)serial.Value, ShipName = boat.ShipName });
                return;
            }
            if (op == Helm.Rename)
            {
                boat.BeginRename(m);
                return;
            }
            if (op == Helm.Stand || (ship._pilot != null && ship._pilot != m))
            {
                m.SendMessage("The helm is unavailable.");
                return;
            }
            if (op == Helm.SetSail)
            {
                // A setting is not a movement order. Permit preselection at
                // anchor and leave any held rudder, aim and braking intact.
                if (InstrumentClients.Contains(m) && ship._sail != (SailSetting)value)
                {
                    ship._sail = (SailSetting)value;
                    ship.Broadcast();
                }
                return;
            }
            if (op == Helm.Manual || op == Helm.Aim)
            {
                if (ship._pilot == m)
                {
                    ship.Steer(op, value);
                }
                return;
            }
            if (op == Helm.Sit)
            {
                if (!CanSit(m))
                {
                    m.SendMessage("You must be human, standing and unmounted to sit here.");
                    return;
                }
                ship.TakeHelm(m);
                return;
            }
            ship._captain = m;
            ship.Order(op);
            ship.Broadcast();
        }

        private void Halt()
        {
            _helm = default;
            _braking = false;
            _brakeKey = 0;
            _forward = _side = _turn = _nudge = 0;
            _throttle = _speed = 0;
            _motion = ShipMotion.Stopped;
            _stepsLeft = 0;
            _aim = -1;
            _manual = _course = false;
        }

        private void Release()
        {
            Halt();
            Seated.Remove(_pilot);
            _captain = _pilot = null;
        }

        private void Order(Helm op)
        {
            if (op == Helm.Raise)
            {
                _boat.RaiseAnchor(true);
                return;
            }
            if (op == Helm.Lower || op == Helm.Stop)
            {
                Halt();
                if (op == Helm.Lower)
                {
                    _boat.LowerAnchor(true);
                }
                return;
            }
            if (_boat.Anchored)
            {
                _captain.SendMessage("Raise the anchor first.");
                return;
            }
            if (op == Helm.Left || op == Helm.Right)
            {
                // Fine panels repeat one tick per held button. Spoken turns keep their full arc.
                Turn(0);
                _nudge = op == Helm.Left ? -ShipFrame.TurnStep : ShipFrame.TurnStep;
                return;
            }
            if ((op == Helm.Forward && _forward < 0) || (op == Helm.Backward && _forward > 0))
            {
                _braking = true;
                return;
            }
            Sail(op == Helm.Forward ? Direction.North : op == Helm.Backward ? Direction.South :
                op == Helm.Port ? Direction.West : Direction.East);
        }

        private void Steer(Helm op, int value)
        {
            if (_boat.Anchored)
            {
                return;
            }
            // A centred stick releases the rudder, not the throttle.
            if (!_manual) _helm = new ManualHelm(_frame.Heading, _forward * _throttle, _side * _throttle);
            int previousRudder = _manual ? _turn : 0;
            _course = false;
            _stepsLeft = 0;
            _turn = 0;
            _aim = -1;
            _manual = true;
            _lastInput = Core.TickCount;
            if (op == Helm.Aim)
            {
                _nudge = 0;
                _aim = value;
                _side = 0;
                _braking = false;
                _brakeKey = 0;
                _forward = 1;
            }
            else
            {
                int thrust = value / 3 - 1;
                if (thrust != _brakeKey) _brakeKey = 0;
                if (thrust != 0 && _brakeKey == 0)
                {
                    _side = 0;
                    if (thrust * _forward < 0)
                    {
                        _braking = true;
                        _brakeKey = thrust;
                    }
                    else
                    {
                        _forward = thrust;
                        _braking = false;
                    }
                }
                _turn = (value % 3 - 1) * ShipFrame.TurnStep;
                // A tap can begin and end between successive simulation ticks.
                if (_turn != 0 && _turn != previousRudder) _nudge = _turn;
            }
        }

        private bool Step()
        {
            // One-tile speech orders always cover exactly five stock steps.
            // Manual steering already smooths acceleration from a standstill.
            if (_stepsLeft > 0) _throttle = 1;
            else if (_manual && _throttle == 0) _throttle = TargetThrottle;
            else if (!_braking) _throttle += Math.Max(-.25, Math.Min(.25, TargetThrottle - _throttle));

            if (_course)
            {
                _forward = 0;
                _aim = -1;
                if (_boat.Order == BoatOrder.Move || !_boat.DoMovement(true, this))
                {
                    Halt();
                    return true;
                }
            }
            int turn = _aim < 0 ? _turn : ShipFrame.Delta(_frame.Heading, _aim);
            if (_nudge != 0) turn = _nudge;
            int yaw = Math.Sign(turn) * Math.Min(Math.Abs(turn), ShipFrame.TurnStep);
            var next = _frame;
            int dx, dy;
            if (_manual)
            {
                yaw = _helm.Advance(ref next, _forward * _throttle, _side * _throttle, turn, _aim >= 0, out dx, out dy);
            }
            else
            {
                next.Advance(_forward * _throttle, _side * _throttle, yaw, out dx, out dy);
            }
            bool clear = true;
            if (_hull != null)
            {
                clear = ClearPath(ref next, ref dx, ref dy, ref yaw);
                if (!clear && dx == 0 && dy == 0 && yaw == 0 && next.X == _frame.X && next.Y == _frame.Y)
                {
                    return false;
                }
                _checkedTerrain = true;
            }
            try
            {
                // Commit the last clear fraction, then stop the order on contact.
                return CommitStep(next, dx, dy, yaw) && clear;
            }
            finally
            {
                _checkedTerrain = false;
            }
        }

        private bool CommitStep(ShipFrame next, int dx, int dy, int yaw)
        {
            int quarter = next.QuarterTurn((int)_boat.Facing * 450);
            if (quarter != 0 && !_boat.Turn(quarter * 2, false))
            {
                return false;
            }
            // Check the leading edge before displaying a fractional move into a
            // blocked tile. At a crossing Move owns the actual fit and wrap.
            int sx = Math.Sign(next.X), sy = Math.Sign(next.Y);
            if (_hull == null && dx == 0 && dy == 0 && (_forward != 0 || _side != 0) &&
                ((Math.Abs(next.X) > Math.Abs(_frame.X) && !Fits(sx, 0)) ||
                 (Math.Abs(next.Y) > Math.Abs(_frame.Y) && !Fits(0, sy))))
            {
                return false;
            }
            if (dx != 0 || dy != 0)
            {
                var dir = (Direction)((ShipFrame.Direction(dx, dy) - (int)_boat.Facing) & 7);
                if (!_boat.Move(dir, 1, 1, false))
                {
                    return false;
                }
            }
            _speed = ManualHelm.GroundSpeed(_frame, next, dx, dy, out _motion);
            _frame = next;
            if (_nudge != 0)
            {
                _nudge = 0;
            }
            else if (!_manual && !_course)
            {
                _turn -= yaw;
            }
            if (_stepsLeft > 0 && --_stepsLeft == 0)
            {
                _forward = _side = 0;
                _throttle = _speed = 0;
                _motion = ShipMotion.Stopped;
            }
            return true;
        }

        private bool Fits(int x, int y) =>
            _boat.CanFit(new Point3D(_boat.X + x, _boat.Y + y, _boat.Z), _boat.Map, _boat.ItemID);

        private bool ClearPath(ref ShipFrame next, ref int dx, ref int dy, ref int yaw)
        {
            // The visible bow can sweep over half a tile in a single tick.
            // Interpolate in one frame even when the multi changes tile or facing.
            int travelX = dx * ShipFrame.Tile + next.X - _frame.X;
            int travelY = dy * ShipFrame.Tile + next.Y - _frame.Y;
            int rotation = yaw;
            double? lastOverlap = null;
            bool Clear(double t, out ShipFrame pose, out int stepX, out int stepY)
            {
                pose = _frame;
                pose.X += (int)Math.Round(t * travelX);
                pose.Y += (int)Math.Round(t * travelY);
                pose.Heading = ShipFrame.Wrap(pose.Heading + (int)Math.Round(t * rotation));
                _hull.Place(_boat.HoldDistance, _boat.TillerManDistance,
                    pose.X / (double)ShipFrame.Tile, pose.Y / (double)ShipFrame.Tile, pose.Heading);
                pose.Rebase(out stepX, out stepY);
                if (!TryShoreOverlap(_boat.X, _boat.Y, out double overlap) || !ClearWrap(stepX, stepY))
                {
                    return false;
                }

                // Measure the starting pose only for a sweep that touches shore.
                // Each accepted fraction becomes the limit for the next one,
                // including the bisection probes after a blocked sample.
                if (overlap > 0)
                {
                    if (!lastOverlap.HasValue)
                    {
                        _hull.Place(_boat.HoldDistance, _boat.TillerManDistance,
                            _frame.X / (double)ShipFrame.Tile, _frame.Y / (double)ShipFrame.Tile, _frame.Heading);
                        if (!TryShoreOverlap(_boat.X, _boat.Y, out double initial))
                        {
                            return false;
                        }
                        lastOverlap = initial;
                    }
                    // Ignore floating-point noise when sliding along a straight bank.
                    if (overlap >= lastOverlap.Value - 1e-10)
                    {
                        return false;
                    }
                }
                lastOverlap = overlap;
                return true;
            }

            int samples = yaw == 0 ? 2 : 4;
            next = _frame;
            dx = dy = 0;
            double low = 0;
            for (int i = 1; i <= samples; i++)
            {
                double high = i / (double)samples;
                if (Clear(high, out var sample, out int sx, out int sy))
                {
                    next = sample;
                    dx = sx;
                    dy = sy;
                    low = high;
                    continue;
                }
                // Four subdivisions of the blocked interval put even a large
                // ship's moving bow within about one fine unit of contact.
                for (int j = 0; j < 4; j++)
                {
                    double mid = (low + high) * .5;
                    if (Clear(mid, out sample, out sx, out sy))
                    {
                        low = mid;
                        next = sample;
                        dx = sx;
                        dy = sy;
                    }
                    else
                    {
                        high = mid;
                    }
                }
                yaw = ShipFrame.Delta(_frame.Heading, next.Heading);
                return false;
            }
            return true;
        }

        private bool ClearWrap(int dx, int dy)
        {
            if (dx == 0 && dy == 0)
            {
                return true;
            }
            // A wrap is a discontinuity. Also test the actual arrival, without
            // sweeping through the intervening map or its cardinal proxy.
            int tx = _boat.X + dx, ty = _boat.Y + dy;
            foreach (var r in BaseBoat.GetWrapFor(_boat.Map))
            {
                if (r.Contains(new Point2D(_boat.X, _boat.Y)) && !r.Contains(new Point2D(tx, ty)))
                {
                    tx = tx < r.X ? r.X + r.Width - 1 : tx >= r.X + r.Width ? r.X : tx;
                    ty = ty < r.Y ? r.Y + r.Height - 1 : ty >= r.Y + r.Height ? r.Y : ty;
                    return TryShoreOverlap(tx - dx, ty - dy, out double overlap) && overlap == 0;
                }
            }
            return true;
        }

        // Only missing water is recoverable. Bounds, statics, other multis
        // and loose objects remain hard stops regardless of the area change.
        private bool TryShoreOverlap(int cx, int cy, out double overlap)
        {
            overlap = 0;
            var map = _boat.Map;
            for (int y = -ShipHull.Radius; y <= ShipHull.Radius; y++)
            {
                for (int x = _hull.Left(y); x <= _hull.Right(y); x++)
                {
                    if (!TryWaterAt(cx + x, cy + y, out bool water))
                    {
                        return false;
                    }
                    if (!water)
                    {
                        overlap += _hull.OverlapArea(x, y);
                    }
                }
            }
            const int r = ShipHull.Radius;
            var items = map.GetItemsInBounds(new Rectangle2D(cx - r, cy - r, r * 2 + 1, r * 2 + 1));
#if !NET10_0_OR_GREATER
            try
            {
#endif
                foreach (Item item in items)
                {
                    int y = item.Y - cy;
                    if (item.X - cx < _hull.Left(y) || item.X - cx > _hull.Right(y) ||
                        item is BaseMulti || !item.Visible || item.Z < _boat.Z || _boat.Contains(item))
                    {
                        continue;
                    }
#if !NET10_0_OR_GREATER
                    if (_boat.CanMoveOver(item) || _boat.CheckItem(_boat.ItemID, item, _boat.Location))
                    {
                        continue;
                    }
#endif
                    return false;
                }
#if !NET10_0_OR_GREATER
            }
            finally
            {
                items.Free();
            }
#endif
            return true;
        }

        private bool TryWaterAt(int x, int y, out bool water)
        {
            var map = _boat.Map;
            water = false;
            if ((uint)x >= map.Width || (uint)y >= map.Height)
            {
                return false;
            }
            var land = map.Tiles.GetLandTile(x, y);
            water = (land.ID >= 168 && land.ID <= 171 || land.ID >= 310 && land.ID <= 311) &&
#if NET10_0_OR_GREATER
                land.Z == _boat.Z;
#else
                Math.Abs(land.Z - _boat.Z) <= 1;
#endif
            // The proxy can cover dry land outside the visible hull. Never use
            // Contains to skip the underlying ground, even when turning in place.
            foreach (var tile in map.Tiles.GetStaticTiles(x, y))
            {
                if (tile.ID >= 0x1796 && tile.ID <= 0x17B2)
                {
                    water |= tile.Z == _boat.Z;
                }
                else if (tile.Z >= _boat.Z)
                {
                    return false;
                }
            }
#if NET10_0_OR_GREATER
            foreach (var multi in map.GetMultisInSector(x, y))
#else
            foreach (var multi in map.GetSector(x, y).Multis)
#endif
            {
                if (multi != _boat && multi.Contains(x, y))
                {
                    return false;
                }
            }
            return true;
        }

        // A deck translation is not a teleport. Preserve fine walk offsets.
        public static void Carry(BaseBoat boat, IEntity entity, Point3D destination, int quarters = 0)
        {
            // Stay and idle pets have a world-space post. Leave shore homes,
            // spawners and the zero sentinel used by Follow/Guard alone.
            if (entity is Server.Mobiles.BaseCreature pet && pet.Controlled &&
                pet.Home != Point3D.Zero && boat.Contains(pet.Home.X, pet.Home.Y) &&
                pet.Home.Z >= boat.Z && pet.Home.Z < boat.Z + 20)
            {
                var home = pet.Home;
                pet.Home = quarters != 0 ? boat.Rotate(home, quarters) :
                    new Point3D(home.X + destination.X - pet.X, home.Y + destination.Y - pet.Y,
                        home.Z + destination.Z - pet.Z);
            }
            if (entity is Mobile mobile && mobile.NoMoveHS && Ships.ContainsKey(boat) &&
                (mobile.NetState == null || mobile.NetState.HighSeas))
            {
                mobile.SetLocation(destination, false);
            }
            else
            {
                entity.Location = destination;
            }
        }

        public static bool Busy(BaseBoat boat)
        {
            if (!Ships.TryGetValue(boat, out var ship))
            {
                return false;
            }
            if (ship._pilot != null || ship.Moving)
            {
                return true;
            }
            Forget(boat);
            return false;
        }

        private static void Detach(BaseBoat boat)
        {
            Ships.Remove(boat);
            if (Ships.Count == 0)
            {
                EntityPosition.Project = null;
            }
        }

        public static void Forget(BaseBoat boat)
        {
            if (Ships.TryGetValue(boat, out var ship))
            {
                Detach(boat);
                ship.Release();
                ship.Broadcast(true);
            }
        }

        private void Schedule() => Timer.DelayCall(TimeSpan.FromMilliseconds(ShipFrame.TickMs), Tick);

        private void Tick()
        {
            if (!Ships.TryGetValue(_boat, out var current) || current != this)
            {
                return;
            }
            if (_boat.Deleted || _tiller.Deleted || _boat.Map == null || _boat.Map == Map.Internal || _boat.CheckDecay())
            {
                Forget(_boat);
                return;
            }
            bool changed = Moving;
            if (_captain != null && (!Eligible(_captain, _boat) ||
                _pilot != null && (_pilot.Mounted || _pilot.Flying || !_pilot.Body.IsHuman)))
            {
                Release();
                changed = true;
            }
            if (_boat.Anchored)
            {
                Halt();
            }
            else if (_manual && Core.TickCount - _lastInput > 600)
            {
                _helm = default;
                _nudge = 0;
                _turn = _brakeKey = 0;
                _aim = -1;
                _manual = false;
            }
            if (_braking)
            {
                _forward = Math.Sign(_forward) * Math.Max(0, Math.Abs(_forward) - 0.2);
                if (Math.Abs(_forward) < 0.000001)
                {
                    _forward = 0;
                    _throttle = _speed = 0;
                    _motion = ShipMotion.Stopped;
                    _helm = default;
                    _braking = false;
                }
            }
            if (Moving && !Step())
            {
                Halt();
                _captain?.SendMessage("The way is blocked.");
            }
            if (changed || ++_idle >= 8)
            {
                _idle = 0;
                if (!Broadcast() && _pilot == null && !Moving)
                {
                    Detach(_boat);
                    return;
                }
            }
            Schedule();
        }

        private bool Broadcast(bool end = false, Mobile openViewer = null)
        {
            bool seen = false;
            foreach (var m in Clients)
            {
                if (m.Map == _boat.Map && m.InRange(_boat.Location, 24) && m.CanSee(_boat))
                {
                    seen = true;
                    if (end)
                    {
                        Send(m, new ShipSnapshot { Boat = (uint)_boat.Serial.Value });
                    }
                    else
                    {
                        Publish(m, m == openViewer ? ShipFlags.Open : 0);
                    }
                }
            }
            return seen;
        }

        private void Publish(Mobile viewer, ShipFlags flags)
        {
            var snapshot = new ShipSnapshot
            {
                Flags = flags | ShipFlags.Active | (_boat.Anchored ? ShipFlags.Anchored : 0) |
                    (Moving ? ShipFlags.Moving : 0),
                HasSailTelemetry = InstrumentClients.Contains(viewer),
                Sail = _sail, Speed = Moving ? _speed : (byte)0,
                Motion = Moving ? _motion : ShipMotion.Stopped,
                Boat = (uint)_boat.Serial.Value, Tiller = (uint)_tiller.Serial.Value,
                Pilot = _pilot != null && viewer.CanSee(_pilot) ? (uint)_pilot.Serial.Value : 0,
                X = (ushort)_boat.X, Y = (ushort)_boat.Y, Facing = (byte)((int)_boat.Facing / 2),
                Heading = (ushort)_frame.Heading, OffsetX = (short)(_frame.X / 2), OffsetY = (short)(_frame.Y / 2)
            };
            // The client closes the helm when the viewer leaves the deck. Reserve
            // their place even at the tiller, outside the multi's scan bounds.
            if (viewer.Map == _boat.Map && AtDeckHeight(_boat, viewer) && _boat.Contains(viewer))
            {
                snapshot.Members.Add((uint)viewer.Serial.Value);
            }
            // Fixtures can sit just outside the multi component bounds.
            foreach (var item in new Item[] { _boat.PPlank, _boat.SPlank, _boat.Hold })
            {
                if (item != null && viewer.CanSee(item))
                {
                    snapshot.Members.Add((uint)item.Serial.Value);
                }
            }
#if NET10_0_OR_GREATER
            foreach (var entity in _boat.GetMovingEntities(true))
#else
            foreach (var entity in _boat.GetEntitiesOnBoard())
#endif
            {
                if (AtDeckHeight(_boat, entity) && entity != viewer && entity != _boat && entity != _tiller && entity != _boat.Hold && entity != _boat.PPlank &&
                    entity != _boat.SPlank && snapshot.Members.Count < ShipSnapshot.MaxMembers &&
                    (entity is Mobile mobile && viewer.CanSee(mobile) || entity is Item item && viewer.CanSee(item)))
                {
                    snapshot.Members.Add((uint)entity.Serial.Value);
                }
            }
            Send(viewer, snapshot);
        }
    }
}
