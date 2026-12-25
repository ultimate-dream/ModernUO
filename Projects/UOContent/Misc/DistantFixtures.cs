// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections.Generic;
using Server.Items;
using Server.Network;
using Uohd.Movement;

namespace Server.Misc
{
    // The normal update range also governs gameplay. Keep the horizon a separate,
    // opt-in stream of visible ground scenery. Never enumerate mobiles or contents.
    public sealed class DistantFixtures
    {
        private const int Stripe = 16, Half = 264, Width = Half * 2;
        private static readonly Dictionary<Mobile, DistantFixtures> Views = new Dictionary<Mobile, DistantFixtures>();
        private readonly Mobile _viewer;
        private readonly NetState _connection;
        private readonly Dictionary<Item, Entry> _known = new Dictionary<Item, Entry>();
        private readonly List<Item> _expired = new List<Item>();
        private readonly WorldObjectFields[] _batch = new WorldObjectFields[FixtureWire.MaxRecords];
        private Map _map;
        private int _left, _top, _stripe;
        private long _renewed;
        private bool _enabled;
#if ServUO
        private readonly Timer _timer;
#else
        private TimerExecutionToken _timer;
#endif

        private sealed class Entry
        {
            public WorldObjectFields Last;
        }

        private DistantFixtures(Mobile viewer)
        {
            _viewer = viewer;
            _connection = viewer.NetState;
            var beat = TimeSpan.FromMilliseconds(200);
#if ServUO
            _timer = Timer.DelayCall(beat, beat, Tick);
#else
            Timer.StartTimer(beat, beat, Tick, out _timer);
#endif
        }

        public static bool Handle(Mobile viewer, string command)
        {
            bool enable = command == FixtureWire.Subscribe;
            if (!enable && command != FixtureWire.Unsubscribe)
            {
                return false;
            }

            if (viewer.NetState == null)
            {
                return true;
            }
            if (!Views.TryGetValue(viewer, out var view) || view._connection != viewer.NetState)
            {
                if (!enable)
                {
                    return true;
                }
                view?.Stop();
                Views[viewer] = view = new DistantFixtures(viewer);
            }

            // Do all scans on the timer, even if the camera toggles repeatedly in a frame.
            if (!enable)
            {
                view._map = null;
            }
            view._enabled = enable;
            view._renewed = Core.TickCount;
            return true;
        }

        private void Stop()
        {
#if ServUO
            _timer.Stop();
#else
            _timer.Cancel();
#endif
            Views.Remove(_viewer);
        }

        private static bool Fixture(Item item) =>
            !item.Deleted && item.Parent == null &&
            (item is BaseDoor || item is BaseLight || item is BaseSign ||
             (item.ItemData.Flags & (TileFlag.Door | TileFlag.LightSource)) != 0);

        private void Scan(int x, int y, int width, int height)
        {
            int right = Math.Min(_map.Width, x + width), bottom = Math.Min(_map.Height, y + height);
            x = Math.Max(0, x);
            y = Math.Max(0, y);
            if (right <= x || bottom <= y)
            {
                return;
            }

            var items = _map.GetItemsInBounds(new Rectangle2D(x, y, right - x, bottom - y));
            foreach (var item in items)
            {
                if (Fixture(item) && !_known.ContainsKey(item))
                {
                    _known.Add(item, new Entry());
                }
            }
#if ServUO
            items.Free();
#endif
        }

        private void Discover()
        {
            int x = (_viewer.X / Stripe) * Stripe + Stripe / 2 - Half;
            int y = (_viewer.Y / Stripe) * Stripe + Stripe / 2 - Half;
            int dx = x - _left, dy = y - _top;
            if (_map != _viewer.Map)
            {
                _known.Clear();
                _map = _viewer.Map;
                Scan(x, y, Width, Width);
            }
            else if (Math.Abs(dx) >= Width || Math.Abs(dy) >= Width)
            {
                Scan(x, y, Width, Width);
            }
            else
            {
                // Read just the entering edges plus one stripe for newly placed fixtures.
                if (dx != 0)
                {
                    Scan(dx < 0 ? x : _left + Width, y, Math.Abs(dx), Width);
                }
                if (dy != 0)
                {
                    Scan(Math.Max(x, _left), dy < 0 ? y : _top + Width, Width - Math.Abs(dx), Math.Abs(dy));
                }
                Scan(x + _stripe, y, Stripe, Width);
                _stripe = (_stripe + Stripe) % Width;
            }
            _left = x;
            _top = y;
        }

        private static WorldObjectFields Record(Item item) =>
            new WorldObjectFields(0, unchecked((uint)item.Serial.Value), (ushort)item.ItemID, 0,
                (ushort)item.Amount, (ushort)item.Amount, (ushort)item.X, (ushort)item.Y, (sbyte)item.Z,
                (byte)item.Light, (ushort)item.Hue, (byte)item.GetPacketFlags(), 0, (sbyte)item.SubX,
                (sbyte)item.SubY, item.ModelID, item.FineFacing);

        private static bool Same(in WorldObjectFields a, in WorldObjectFields b) =>
            a.Graphic == b.Graphic && a.Amount == b.Amount && a.X == b.X && a.Y == b.Y && a.Z == b.Z &&
            a.Direction == b.Direction && a.Hue == b.Hue && a.Flags == b.Flags && a.SubX == b.SubX &&
            a.SubY == b.SubY && a.ModelId == b.ModelId && a.Facing == b.Facing;

        private void Tick()
        {
            if (!_enabled || _viewer.Deleted || _viewer.NetState != _connection ||
                unchecked(Core.TickCount - _renewed) > 12000)
            {
                Stop();
                return;
            }
            if (_viewer.Map == null || _viewer.Map == Map.Internal)
            {
                _map = null;
                return;
            }

            Discover();
            int count = 0;
            foreach (var pair in _known)
            {
                var item = pair.Key;
                var entry = pair.Value;
                int dx = item.X - _viewer.X, dy = item.Y - _viewer.Y;
                bool discard = item.Map != _map || item.X < _left || item.X >= _left + Width ||
                               item.Y < _top || item.Y >= _top + Width || !Fixture(item);
                if (discard || !item.Visible || dx * dx + dy * dy > FixtureWire.Radius * FixtureWire.Radius ||
                    !_viewer.CanSee(item))
                {
                    if (entry.Last.Serial != 0)
                    {
                        _batch[count++] = new WorldObjectFields(0, entry.Last.Serial, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
                        entry.Last = default;
                    }
                    if (discard)
                    {
                        _expired.Add(item);
                    }
                }
                else if (Math.Max(Math.Abs(dx), Math.Abs(dy)) < item.GetUpdateRange(_viewer) - 6)
                {
                    // Near updates take ownership. Resend before leaving the ordinary range.
                    entry.Last = default;
                }
                else
                {
                    var record = Record(item);
                    if (!Same(entry.Last, record))
                    {
                        _batch[count++] = entry.Last = record;
                    }
                }
                if (count == _batch.Length)
                {
                    break;
                }
            }

            foreach (var item in _expired)
            {
                _known.Remove(item);
            }
            _expired.Clear();
            if (count != 0)
            {
                var bytes = FixtureWire.Encode((byte)_map.MapID, _batch, count);
#if ServUO
                _connection.Send(new FixturePacket(bytes));
#else
                _connection.Send(bytes);
#endif
            }
        }

#if ServUO
        private sealed class FixturePacket : Packet
        {
            public FixturePacket(byte[] bytes) : base(0xBF)
            {
                EnsureCapacity(bytes.Length);
                m_Stream.Write(bytes, 3, bytes.Length - 3);
            }
        }
#endif
    }
}
