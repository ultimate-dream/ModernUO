using System;
using System.Collections.Generic;
using System.Buffers;
using Server.Targeting;
using Server.Physics;
using Uohd.Physics;
using ModernUO.Serialization;
using Server.Network;
namespace Server.Items
{
    [SerializationGenerator(0)]
    public partial class WandOfPhysicsAndLighting : MagicWand
    {
        private DateTime _nextUse;

        [Constructible(AccessLevel.Administrator)]
        public WandOfPhysicsAndLighting() : base()
        {
            Name = "Wand of Physics and Lighting (unlimited charges)";
            Weight = 1.0;
            LootType = LootType.Blessed;
        }

        public override void OnDoubleClick(Mobile from)
        {
            if (CanUse(from))
            {
                from.Target = new FireworkTarget(this);
                from.SendMessage("Choose a surface for the firework.");
            }
        }

        private bool CanUse(Mobile from)
        {
            return !Deleted && from.AccessLevel >= AccessLevel.Administrator &&
                (IsChildOf(from.Backpack) || Parent == from) && from.Map != null && from.Map != Map.Internal;
        }

        private sealed class FireworkTarget : Target
        {
            private readonly WandOfPhysicsAndLighting _wand;
            public FireworkTarget(WandOfPhysicsAndLighting wand) : base(12, true, TargetFlags.None)
            {
                _wand = wand;
                CheckLOS = false; // Walls themselves must be targetable; collision stops the shot.
            }

            protected override void OnTarget(Mobile from, object targeted)
            {
                var point = targeted as IPoint3D;
                if (!_wand.CanUse(from) || point == null || !from.InRange(new Point3D(point), 12) ||
                    DateTime.UtcNow < _wand._nextUse || PhysicsFireworks.ActiveCount >= 16)
                {
                    return;
                }

                _wand._nextUse = DateTime.UtcNow + TimeSpan.FromMilliseconds(600);
                var terrain = new MapSphereTerrain(from.Map);
                var state = SpherePhysics.LaunchFirework(terrain,
                    SpherePhysics.FromTile(from.X, from.SubX), SpherePhysics.FromTile(from.Y, from.SubY),
                    SpherePhysics.ZToQ(from.Z + 6), point.X * SpherePhysics.One, point.Y * SpherePhysics.One,
                    SpherePhysics.ZToQ(point.Z + 1));
                PhysicsFireworks.Launch(from.Map, state, unchecked((uint)Utility.RandomMinMax(1, int.MaxValue)));
            }
        }

    }


    public static class PhysicsFireworks
    {
        private sealed class Flight
        {
            public uint Id;
            public Map Map;
            public MapSphereTerrain Terrain;
            public FireworkBurst Burst;
            public int FinishedTicks;
            public readonly HashSet<NetState> Seen = new HashSet<NetState>();
            public readonly Dictionary<NetState, int> Corrected = new Dictionary<NetState, int>();
        }
        private static readonly List<Flight> _flights = new List<Flight>();
        private static uint _nextId;
        private static TimerExecutionToken _timer;
        public static int ActiveCount { get { return _flights.Count; } }

        public static unsafe void Configure()
        {
            IncomingExtendedCommandPackets.RegisterExtended(FireworkWire.Subcommand, true, &RequestCorrection);
        }
        private static void RequestCorrection(NetState ns, SpanReader reader)
        {
            var id = reader.ReadUInt32();
            foreach (var flight in _flights)
            {
                if (flight.Id != id || !flight.Seen.Contains(ns) || ns.Mobile == null || ns.Mobile.Map != flight.Map)
                {
                    continue;
                }
                int tick;
                if (flight.Corrected.TryGetValue(ns, out tick) && flight.Burst.Tick - tick < 10)
                {
                    return;
                }
                flight.Corrected[ns] = flight.Burst.Tick;
                Send(ns, FireworkWire.Encode(flight.Id, flight.Burst, true));
                return;
            }
        }

        public static void Launch(Map map, BodyState launch, uint seed)
        {
            var flight = new Flight { Id = ++_nextId, Map = map, Terrain = new MapSphereTerrain(map), Burst = new FireworkBurst(seed, launch) };
            _flights.Add(flight);
            Broadcast(flight);
            if (!_timer.Running)
            {
                Timer.StartTimer(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(50), Tick, out _timer);
            }
        }

        private static void Tick()
        {
            for (var i = _flights.Count - 1; i >= 0; i--)
            {
                var flight = _flights[i];
                if (flight.Burst.Finished)
                {
                    // Keep the final snapshot briefly so a late mismatch can still be repaired.
                    if (++flight.FinishedTicks >= 20)
                    {
                        _flights.RemoveAt(i);
                    }
                    continue;
                }
                flight.Burst.Step(flight.Terrain);
                if (flight.Burst.Tick % 20 == 0 || flight.Burst.Finished)
                {
                    Broadcast(flight);
                }
            }
            if (_flights.Count == 0)
            {
                _timer.Cancel();
            }
        }

        private static void Broadcast(Flight flight)
        {
            var point = new Point3D(SpherePhysics.TileOf(flight.Burst.Launch.X), SpherePhysics.TileOf(flight.Burst.Launch.Y), SpherePhysics.QToZ(flight.Burst.Launch.Z));
            var bytes = FireworkWire.Encode(flight.Id, flight.Burst, false);
            var clients = flight.Map.GetClientsInRange(point, 24);
            foreach (NetState ns in clients)
            {
                if (ns.Mobile != null)
                {
                    Send(ns, bytes);
                    flight.Seen.Add(ns);
                }
            }

        }
        private static void Send(NetState ns, byte[] bytes) => ns.Send(bytes);
    }
}
