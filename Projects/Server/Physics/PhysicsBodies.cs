// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections.Generic;
using Server.Network;
using Uohd.Physics;

namespace Server
{
    public partial class Mobile
    {
        private BodyState? _flightRelease;

        /// <summary>True while a ground drop from flight runs its drop checks and callbacks.</summary>
        public bool IsReleasingInFlight => _flightRelease.HasValue;

        /// <summary>
        ///     Drops the held item on the ground. In flight the requested tile is ignored: the item
        ///     leaves the flyer's own position with its velocity, after the usual drop callbacks.
        /// </summary>
        public bool DropToGround(Point3D target)
        {
            if (!TryGetFlightDrop(out var body))
            {
                return Drop(target);
            }

            _flightRelease = body;

            try
            {
                return Drop(Location);
            }
            finally
            {
                _flightRelease = null;
            }
        }

        // Item.DropToWorld ends here instead of searching for a resting place on the target tile.
        internal bool ReleaseInFlight(Item item)
        {
            if (!(_flightRelease is BodyState body))
            {
                return false;
            }

            var map = Map;
            var location = Location;

            if (!OnDroppedItemToWorld(item, location) || !item.OnDroppedToWorld(this, location) ||
                item.Deleted || Map != map || Location != location)
            {
                return false;
            }

            Physics.PhysicsBodies.Release(item, map, body);

            var sound = item.GetDropSound();
            SendSound(sound == -1 ? 0x42 : sound, location);
            return true;
        }
    }
}

namespace Server.Physics
{
    /// <summary>
    ///     Marks an item that mobiles can kick and other bodies can knock while it rests on the
    ///     ground. Any other item is a body only from its release in flight until it comes to rest.
    ///     An implementation keeps itself registered (Register, Unregister) while it exists.
    /// </summary>
    public interface IPhysicsItem
    {
        /// <summary>The way it was turned when it last came to rest. Not saved.</summary>
        int RestYaw { get; set; }
    }

    /// <summary>
    ///     A stack that falls as one body and breaks into single items when it first touches the
    ///     floor. A stack larger than MaxPieces never moves or breaks: refuse to drop one. It also
    ///     stays whole while too many other bodies are moving, and breaks the next time it falls.
    /// </summary>
    public interface IPhysicsClump : IPhysicsItem
    {
        int MaxPieces { get; }

        /// <summary>A new item like this one, of amount 1 and not in the world yet.</summary>
        Item CreatePiece();
    }

    /// <summary>
    ///     The moving items of the world. The server is authoritative; clients run the same
    ///     simulation (SpherePhysics) and are corrected by 0xFE snapshots, each sent after the
    ///     item itself. The state is transient: bodies are put on the ground before a world save.
    /// </summary>
    public static class PhysicsBodies
    {
        // Snapshot cadence while moving, besides kicks, impacts and coming to rest.
        private const int SnapshotTicks = 20;

        // Bodies within this many tiles of a moving one take part in its collisions.
        private const int CollisionRange = 2;

        // A body still moving after a minute (or one too many) is put on the ground below it.
        private const int MaxTicks = 60 * 1000 / SpherePhysics.TickMs;
        private const int MaxActive = 256;

        private const int ReleaseSpin = 1200;

        // An item dropped on foot falls from about the height of a hand, in z units.
        private const int HandHeight = 8;

        private sealed class Body
        {
            public Item Item;
            public Map Map;
            public BodyState State;
            public Point3D Location; // where the simulation last put the item
            public int SubX, SubY;
            public int Ticks, SinceSnapshot;

            // Anything else that moves, takes or deletes the item ends its simulation.
            public bool Valid => InWorld(Item) && Item.Map == Map && Item.Location == Location &&
                                 Item.SubX == SubX && Item.SubY == SubY;
        }

        // Every IPhysicsItem that exists, so a mobile's step costs nothing where there are none.
        private static readonly HashSet<Item> _kickable = new HashSet<Item>();
        private static readonly Dictionary<Item, Body> _active = new Dictionary<Item, Body>();
        private static readonly Dictionary<Map, MapSphereTerrain> _terrains = new Dictionary<Map, MapSphereTerrain>();
        private static BodyState[] _states = new BodyState[16];
        private static bool[] _notify = new bool[16];
        private static Item _releasing;
        private static bool _initialized;
#if ServUO
        private static Timer _timer;
#else
        private static TimerExecutionToken _timer;
#endif

        public static int ActiveCount => _active.Count;

        public static void Initialize()
        {
            if (!_initialized)
            {
                _initialized = true;
                Mobile.FineMoved += OnFineMoved;
            }
        }

        public static void Register(Item item) => _kickable.Add(item);

        public static void Unregister(Item item)
        {
            _kickable.Remove(item);
            _active.Remove(item);
        }

        /// <summary>Whether the item is falling or rolling, and so no obstacle to anything else.</summary>
        public static bool IsMoving(Item item) => _active.Count > 0 && _active.ContainsKey(item);

        public static bool TryGetState(Item item, out BodyState state)
        {
            if (_active.TryGetValue(item, out var body) && body.Valid)
            {
                state = body.State;
                return true;
            }

            state = default;
            return false;
        }

        /// <summary>Puts an item in the world as a moving body.</summary>
        public static void Release(Item item, Map map, BodyState state)
        {
            state.Shape = BodyWire.ShapeFor(item.ItemID, item.Hue);
            state.YawRate = (SerialOf(item) & 1) == 0 ? ReleaseSpin : -ReleaseSpin;
            state.Grounded = false;
            state.Asleep = false;
            state.Upright = false;

            var location = LocationOf(state);
            _releasing = item;
            item.RequestFineDrop(SpherePhysics.SubOf(state.X), SpherePhysics.SubOf(state.Y));

            try
            {
                item.MoveToWorld(location, map); // sends the item
            }
            finally
            {
                item.CancelFineDrop();
                _releasing = null;
            }

            if (!InWorld(item) || item.Map != map || item.Location != location)
            {
                return; // a callback took it
            }

            var body = Track(item, state);

            if (_active.Count > MaxActive)
            {
                Settle(body);
            }
            else
            {
                Broadcast(body);
            }
        }

        /// <summary>Lets an item that was just put down fall there from hand height, or from below a ceiling.</summary>
        public static void Fall(Item item)
        {
            if (!InWorld(item))
            {
                return;
            }

            var state = new BodyState
            {
                X = SpherePhysics.FromTile(item.X, item.SubX),
                Y = SpherePhysics.FromTile(item.Y, item.SubY),
                Z = SpherePhysics.ZToQ(item.Z)
            };
            var rise = SpherePhysics.ZToQ(HandHeight);

            if (SpherePhysics.SweepWorld(TerrainOf(item.Map), state.X, state.Y, state.Z, state.X, state.Y, state.Z + rise,
                SpherePhysics.SphereRadius, SpherePhysics.SphereRadius * 2, out var ceiling, staticOnly: true))
            {
                rise = rise * ceiling.Fraction / SpherePhysics.HitFractionOne;
            }

            state.Z += rise;
            Release(item, item.Map, state);
        }

        /// <summary>Keeps what is left of a moving stack moving when a part of it is lifted.</summary>
        public static void Split(Item lifted, Item rest)
        {
            if (TryGetState(lifted, out var state))
            {
                Release(rest, lifted.Map, state);
            }
        }

        /// <summary>Forgets the motion of an item that something else is moving.</summary>
        public static void Cancel(Item item)
        {
            if (_active.Count > 0)
            {
                _active.Remove(item);
            }

            if (item is IPhysicsItem gift)
            {
                gift.RestYaw = 0;
            }
        }

        /// <summary>Follows an item sent to a client with its motion, if it has any.</summary>
        public static void SendStateTo(NetState ns, Item item)
        {
            // Release sends the motion itself, once the item is in place.
            if (ns == null || item == _releasing || _active.Count == 0 && !(item is IPhysicsItem) || !InWorld(item))
            {
                return;
            }

            if (!TryGetState(item, out var state))
            {
                if (!(item is IPhysicsItem))
                {
                    return;
                }

                state = RestState(item);
            }

            Send(ns, BodyWire.Encode(SerialOf(item), state));
        }

        /// <summary>Puts every moving body on the ground, so that none is saved in the air.</summary>
        public static void SettleAll()
        {
            foreach (var body in new List<Body>(_active.Values))
            {
                Settle(body);
            }

            StopIfIdle();
        }

        private static bool InWorld(Item item) =>
            !item.Deleted && item.Parent == null && item.Map != null && item.Map != Map.Internal;

        // Bodies meet each other in StepWorld, so they are no obstacle in the terrain.
        private static bool IsBody(Item item) => item is IPhysicsItem && CanBeKnocked(item) || IsMoving(item);

        private static bool CanBeKnocked(Item item) =>
            item.Movable && !(item is IPhysicsClump clump && item.Amount > clump.MaxPieces);

        private static uint SerialOf(Item item)
        {
#if ServUO
            return unchecked((uint)item.Serial.Value);
#else
            return (uint)item.Serial;
#endif
        }

        // What stands on each tile, looked up once: a crowd of bodies asks for the same few tiles
        // over and over, and each lookup goes through every item around. Good only while no script
        // can run, as within one step of the world.
        private sealed class TickTerrain : IProjectileTerrain
        {
            private readonly MapSphereTerrain _terrain;
            private readonly Dictionary<long, SphereStatic[]> _tiles = new Dictionary<long, SphereStatic[]>();

            public TickTerrain(MapSphereTerrain terrain) => _terrain = terrain;

            public void Forget() => _tiles.Clear();

            public bool GetLand(int x, int y, out int z, out bool impassable) =>
                _terrain.GetLand(x, y, out z, out impassable);

            public int GetStatics(int x, int y, SphereStatic[] buffer) => GetProjectileStatics(x, y, buffer);

            public int GetProjectileStatics(int x, int y, SphereStatic[] buffer)
            {
                var key = ((long)x << 32) | (uint)y;

                if (!_tiles.TryGetValue(key, out var tile))
                {
                    var found = _terrain.GetProjectileStatics(x, y, _found);
                    tile = found == 0 ? Array.Empty<SphereStatic>() : new SphereStatic[found];
                    Array.Copy(_found, tile, found);
                    _tiles[key] = tile;
                }

                var count = Math.Min(tile.Length, buffer.Length);
                Array.Copy(tile, buffer, count);
                return count;
            }
        }

        private static readonly SphereStatic[] _found = new SphereStatic[256];
        private static readonly Dictionary<Map, TickTerrain> _tickTerrains = new Dictionary<Map, TickTerrain>();

        private static TickTerrain TickTerrainOf(Map map)
        {
            if (!_tickTerrains.TryGetValue(map, out var terrain))
            {
                _tickTerrains[map] = terrain = new TickTerrain(TerrainOf(map));
            }

            return terrain;
        }

        private static MapSphereTerrain TerrainOf(Map map)
        {
            if (!_terrains.TryGetValue(map, out var terrain))
            {
                _terrains[map] = terrain = new MapSphereTerrain(map, IsBody);
            }

            return terrain;
        }

        // To the nearest height: the one a body rests on converts to a little less than itself.
        private static Point3D LocationOf(in BodyState state) => new Point3D(
            SpherePhysics.TileOf(state.X),
            SpherePhysics.TileOf(state.Y),
            Math.Max(sbyte.MinValue, Math.Min(sbyte.MaxValue, SpherePhysics.QToZ(state.Z + SpherePhysics.ZToQ(1) / 2)))
        );

        private static Body Track(Item item, BodyState state)
        {
            var body = new Body
            {
                Item = item, Map = item.Map, State = state,
                Location = item.Location, SubX = item.SubX, SubY = item.SubY
            };
            _active[item] = body;

#if ServUO
            if (_timer == null)
            {
                var beat = TimeSpan.FromMilliseconds(SpherePhysics.TickMs);
                _timer = Timer.DelayCall(beat, beat, Tick);
            }
#else
            if (!_timer.Running)
            {
                var beat = TimeSpan.FromMilliseconds(SpherePhysics.TickMs);
                Timer.StartTimer(beat, beat, Tick, out _timer);
            }
#endif
            return body;
        }

        private static void StopIfIdle()
        {
            if (_active.Count > 0)
            {
                return;
            }
#if ServUO
            _timer?.Stop();
            _timer = null;
#else
            _timer.Cancel();
#endif
        }

        private static BodyState RestState(Item item) => RestState(item, TerrainOf(item.Map));

        private static BodyState RestState(Item item, ISphereTerrain terrain) => SpherePhysics.Rest(
            terrain, BodyWire.ShapeFor(item.ItemID, item.Hue),
            SpherePhysics.FromTile(item.X, item.SubX), SpherePhysics.FromTile(item.Y, item.SubY),
            SpherePhysics.ZToQ(item.Z), (item as IPhysicsItem)?.RestYaw ?? 0);

        // Null when there are none.
        private static List<Item> KickableNear(Map map, Point3D location)
        {
            List<Item> found = null;

            foreach (var item in _kickable)
            {
                if (item.Map == map && Math.Abs(item.X - location.X) <= CollisionRange &&
                    Math.Abs(item.Y - location.Y) <= CollisionRange && CanBeKnocked(item) && InWorld(item))
                {
                    (found ?? (found = new List<Item>())).Add(item);
                }
            }

            // Serial order: the order of kicks must not depend on the set's.
            found?.Sort((a, b) => a.Serial.CompareTo(b.Serial));
            return found;
        }

        private static void OnFineMoved(Mobile m)
        {
            if (_kickable.Count == 0)
            {
                return;
            }

            var map = m.Map;

            // A flyer would kick what it has just let go of.
            if (map == null || map == Map.Internal || !m.Alive || m.InCreatureFlight)
            {
                return;
            }

            var items = KickableNear(map, m.Location);

            if (items == null)
            {
                return;
            }

            // A uohd mobile steps the way it faces.
            var yaw = SpherePhysics.YawOfFineFacing(m.FineFacing);
            var running = (m.Direction & Direction.Running) != 0;
            SpherePhysics.MobilePosition(m.X, m.Y, m.SubX, m.SubY, m.Z, out var mx, out var my, out var mz);

            foreach (var item in items)
            {
                if (!TryGetState(item, out var state))
                {
                    if (_active.Count >= MaxActive)
                    {
                        continue;
                    }

                    state = RestState(item);
                }

                if (SpherePhysics.TryKick(ref state, mx, my, mz, SpherePhysics.Cos(yaw), SpherePhysics.Sin(yaw), running))
                {
                    Broadcast(Track(item, state));
                }
            }
        }

        // The resting bodies that a moving one may run into.
        private static void AddResting(Dictionary<Map, List<Body>> maps)
        {
            foreach (var pair in maps)
            {
                TickTerrainOf(pair.Key).Forget();
            }

            foreach (var item in _kickable)
            {
                if (item.Map == null || !maps.TryGetValue(item.Map, out var group) || _active.ContainsKey(item) ||
                    !CanBeKnocked(item) || !InWorld(item))
                {
                    continue;
                }

                foreach (var body in group)
                {
                    if (!body.State.Asleep && Math.Abs(item.X - body.Location.X) <= CollisionRange &&
                        Math.Abs(item.Y - body.Location.Y) <= CollisionRange)
                    {
                        group.Add(new Body
                        {
                            Item = item, Map = item.Map, State = RestState(item, TickTerrainOf(item.Map)),
                            Location = item.Location, SubX = item.SubX, SubY = item.SubY
                        });
                        break;
                    }
                }
            }
        }

        private static void Tick()
        {
            // Every moving body and those near it, in serial order: clients step the bodies they
            // know in the same order, so collisions resolve the same way.
            var maps = new Dictionary<Map, List<Body>>();

            foreach (var body in new List<Body>(_active.Values))
            {
                if (!body.Valid)
                {
                    _active.Remove(body.Item);
                    continue;
                }

                if (!maps.TryGetValue(body.Map, out var group))
                {
                    maps[body.Map] = group = new List<Body>();
                }

                group.Add(body);
            }

            if (_active.Count > 0)
            {
                AddResting(maps);
            }

            foreach (var pair in maps)
            {
                pair.Value.Sort((a, b) => a.Item.Serial.CompareTo(b.Item.Serial));
                StepMap(pair.Key, pair.Value);
            }

            StopIfIdle();
        }

        private static void StepMap(Map map, List<Body> bodies)
        {
            if (_states.Length < bodies.Count)
            {
                _states = new BodyState[bodies.Count * 2];
                _notify = new bool[bodies.Count * 2];
            }

            for (var i = 0; i < bodies.Count; i++)
            {
                _states[i] = bodies[i].State;
            }

            var terrain = TickTerrainOf(map);
            terrain.Forget(); // a script on another map may have changed this one
            SpherePhysics.StepWorld(_states, bodies.Count, terrain, _notify);

            for (var i = 0; i < bodies.Count; i++)
            {
                var body = bodies[i];
                var wasAsleep = body.State.Asleep;

                // Moving an earlier body may have run a script that took this one.
                if (!body.Valid || wasAsleep && _states[i].Asleep)
                {
                    continue;
                }

                if (wasAsleep)
                {
                    if (_active.Count >= MaxActive)
                    {
                        continue; // one too many: it stays where it lies
                    }

                    body = Track(body.Item, _states[i]); // knocked by another body
                }
                else if (!_active.TryGetValue(body.Item, out var current) || current != body)
                {
                    continue;
                }

                Apply(body, _states[i], _notify[i]);
            }
        }

        // Only a fall ends in a bounce upward or on the ground; walls and ceilings do neither.
        private static bool HitFloor(in BodyState before, in BodyState after)
        {
            var falling = before.VZ - SpherePhysics.Gravity;
            return !before.Grounded && (after.Grounded || falling <= 0 && after.VZ > falling);
        }

        // The motion of one of the pieces of a clump that hit the floor: its own way out, and a hop.
        private static BodyState Scatter(BodyState state, int index, int count)
        {
            // Multiples of the golden angle spread any number of pieces evenly, each its own way.
            var yaw = (index * 40503) & (SpherePhysics.Turn - 1);
            var speed = SpherePhysics.One * 4 / 100 + SpherePhysics.One * 6 / 100 * index / count;
            state.VX += speed * SpherePhysics.Cos(yaw) / SpherePhysics.TrigOne;
            state.VY += speed * SpherePhysics.Sin(yaw) / SpherePhysics.TrigOne;
            state.VZ = SpherePhysics.One * (4 + index % 4) / 100;
            state.Grounded = false;
            return state;
        }

        // The stack itself becomes the first piece. Each unit leaves it as its new item appears, so
        // the total stays right wherever this stops.
        private static void Shatter(Body body, in BodyState impact)
        {
            var item = body.Item;
            var count = item.Amount;

            for (var i = 1; i < count && item.Amount > 1 && body.Valid; i++)
            {
                var piece = ((IPhysicsClump)item).CreatePiece();
                item.Amount--;
                Release(piece, body.Map, Scatter(impact, i, count));
            }
        }

        private static void Apply(Body body, BodyState state, bool notify)
        {
            if (!state.Asleep && ++body.Ticks >= MaxTicks)
            {
                body.State = state;
                Settle(body);
                return;
            }

            var impact = state;
            var shatters = body.Item is IPhysicsClump clump && body.Item.Amount > 1 &&
                           body.Item.Amount <= clump.MaxPieces && HitFloor(body.State, state) &&
                           _active.Count + body.Item.Amount - 1 <= MaxActive; // else it stays whole

            if (shatters)
            {
                state = Scatter(impact, 0, body.Item.Amount);
            }

            Place(body, state);

            if (!body.Valid)
            {
                _active.Remove(body.Item);
                return;
            }

            if (shatters)
            {
                Shatter(body, impact);
            }

            if (notify || state.Asleep || ++body.SinceSnapshot >= SnapshotTicks)
            {
                Broadcast(body);
            }

            if (state.Asleep)
            {
                _active.Remove(body.Item);
            }
        }

        // Moves the item to the simulated tile, sub-position and height. Record first: a change of
        // tile sends the item, and SendStateTo then follows it with this state.
        private static void Place(Body body, in BodyState state)
        {
            body.State = state;
            body.Location = LocationOf(state);
            body.SubX = SpherePhysics.SubOf(state.X);
            body.SubY = SpherePhysics.SubOf(state.Y);

            if (state.Asleep && body.Item is IPhysicsItem gift)
            {
                gift.RestYaw = state.Yaw;
            }

            body.Item.SetFineLocation(body.Location, body.SubX, body.SubY);
        }

        private static void Settle(Body body)
        {
            if (body.Valid)
            {
                var state = body.State;
                Place(body, SpherePhysics.Rest(TerrainOf(body.Map), state.Shape, state.X, state.Y, state.Z, state.Yaw));

                if (body.Valid)
                {
                    Broadcast(body);
                }
            }

            _active.Remove(body.Item);
        }

        private static void Broadcast(Body body)
        {
            body.SinceSnapshot = 0;

            var packet = BodyWire.Encode(SerialOf(body.Item), body.State);
            var clients = body.Map.GetClientsInRange(body.Location, body.Item.GetMaxUpdateRange());

            foreach (NetState state in clients)
            {
                var m = state.Mobile;

                if (m != null && m.CanSee(body.Item) && m.InRange(body.Location, body.Item.GetUpdateRange(m)))
                {
                    Send(state, packet);
                }
            }
#if ServUO
            clients.Free();
#endif
        }

#if ServUO
        private static void Send(NetState ns, byte[] bytes) => ns.Send(new BodyPacket(bytes));

        private sealed class BodyPacket : Packet
        {
            public BodyPacket(byte[] bytes) : base(BodyWire.PacketId, BodyWire.Length)
            {
                m_Stream.Write(bytes, 1, bytes.Length - 1);
            }
        }
#else
        private static void Send(NetState ns, byte[] bytes) => ns.Send(bytes);
#endif
    }
}
