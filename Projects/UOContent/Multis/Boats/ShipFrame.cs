// Shared by both shards and ClassicUO. Edit UltimateProtocol/shared/ships.
using System;
using System.Collections.Generic;

namespace Uohd.Ships
{
    public enum Helm : byte
    {
        Hello, Open, Sit, Stand, Raise, Lower, Stop, Forward, Backward, Port, Starboard,
        Left, Right, Manual, Aim, Rename, ReadName, SetName, SetSail, Instruments
    }

    public enum SailSetting : byte { Slow, Cruise, Full }
    public enum ShipMotion : byte { Stopped, Turning, Ahead, Astern, Port, Starboard }

    [Flags]
    public enum ShipFlags : byte
    {
        Active = 1, Anchored = 2, Moving = 4, Open = 8, Enabled = 16, Name = 32, Instruments = 64
    }

    // Map coordinates increase east and south. Heading is clockwise in tenths
    // of a degree from north. The multi is a cardinal collision proxy. Keep
    // the residual in world axes, even when the proxy turns underneath it.
    public struct ShipFrame
    {
        public const int Tile = 22 * 4096, TickMs = 100, TurnStep = 45, StepsPerTile = 5;
        public const int SeatSide = 14, SeatAft = 3, SeatDeck = 3;
        // Centre of the tiller crossbar relative to the north stern tile,
        // in fine units horizontally and UO height units vertically.
        public const int GripSide = 5, GripAft = -6;
        public const double GripHeight = 10.75;
        public int X, Y, Heading;

        // Full sail in tenths of a tile/s, indexed by the north-facing multi.
        // Dragon prows retain their hull class. Other ships use the large rate.
        public static int FullSpeed(int northID) =>
            northID == 0 || northID == 4 ? 35 : northID == 8 || northID == 12 ? 32 : 30;

        public static int Wrap(int angle) => (angle % 3600 + 3600) % 3600;
        public static int Delta(int from, int to) => Wrap(to - from + 1800) - 1800;

        public static void Rotate(double x, double y, int angle, out double dx, out double dy)
        {
            double a = angle * (Math.PI / 1800), c = Math.Cos(a), s = Math.Sin(a);
            dx = x * c - y * s;
            dy = x * s + y * c;
        }

        public int QuarterTurn(int proxy)
        {
            int delta = Delta(proxy, Heading);
            return Math.Abs(delta) >= 480 ? Math.Sign(delta) : 0;
        }

        // Physics uses tile centres. A standing rider is in the current multi's
        // axes, while the visual pilot is anchored to the canonical north stern.
        public void ToWorld(int rootX, int rootY, int proxy, long x, long y, out long wx, out long wy)
        {
            Rotate(x - rootX * (long)Tile, y - rootY * (long)Tile, Heading - proxy, out double u, out double v);
            wx = rootX * (long)Tile + X + (long)Math.Round(u);
            wy = rootY * (long)Tile + Y + (long)Math.Round(v);
        }

        public void PilotPosition(int rootX, int rootY, int sternDistance, out long x, out long y, bool hands = false)
        {
            int side = hands ? GripSide : SeatSide, aft = hands ? GripAft : SeatAft;
            ToWorld(rootX, rootY, 0, rootX * (long)Tile + side * 4096,
                (rootY + sternDistance) * (long)Tile + aft * 4096, out x, out y);
        }

        public void Advance(double forward, double side, int yaw, out int dx, out int dy)
        {
            Heading = Wrap(Heading + yaw);
            Rotate(side, -forward, Heading, out double x, out double y);
            X += (int)Math.Round(x * Tile / StepsPerTile);
            Y += (int)Math.Round(y * Tile / StepsPerTile);
            Rebase(out dx, out dy);
        }

        internal void Rebase(out int dx, out int dy)
        {
            dx = (X + Tile + Tile / 2) / Tile - 1;
            dy = (Y + Tile + Tile / 2) / Tile - 1;
            X -= dx * Tile;
            Y -= dy * Tile;
        }

        public static int Direction(int dx, int dy) =>
            dy < 0 ? (8 + dx) & 7 : dy > 0 ? 4 - dx : dx > 0 ? 2 : 6;
    }

    // Tile-centred physics units for XY, UO height for Z and clockwise tenths
    // of a degree from north. A pose never contains screen or camera offsets.
    public readonly struct WorldPose
    {
        public readonly long X, Y;
        public readonly int Z, Heading;

        public WorldPose(long x, long y, int z, int heading = 0)
        {
            X = x;
            Y = y;
            Z = z;
            Heading = ShipFrame.Wrap(heading);
        }

        public static WorldPose FromTile(int x, int y, int z, int subX = 0, int subY = 0, int fineFacing = 0) =>
            new WorldPose(x * (long)ShipFrame.Tile + subX * 4096, y * (long)ShipFrame.Tile + subY * 4096,
                z, fineFacing * 225);

        public int TileX => (int)Math.Floor((double)X / ShipFrame.Tile + .5);
        public int TileY => (int)Math.Floor((double)Y / ShipFrame.Tile + .5);
        public int FineFacing => ((Heading + 112) / 225) & 15;
        public int PhysicsYaw => ((int)Math.Round(Heading * (65536.0 / 3600)) - 16384) & 65535;
    }

    // The default frame is the map. The same transform applies to passengers,
    // loose items and predicted steps. The helm overrides the standing pose
    // only when resolving a person, never when converting an arbitrary point.
    public readonly struct EntityFrame
    {
        private readonly ShipFrame _frame;
        private readonly int _x, _y, _proxy, _stern, _z;
        public readonly uint Boat;

        public EntityFrame(uint boat, ShipFrame frame, int x, int y, int proxy, int pilotStern = 0, int z = 0)
        {
            Boat = boat;
            _frame = frame;
            _x = x;
            _y = y;
            _proxy = proxy;
            _stern = pilotStern;
            _z = z;
        }

        public WorldPose Resolve(WorldPose local, bool hands = false)
        {
            if (_stern != 0)
            {
                _frame.PilotPosition(_x, _y, _stern, out long x, out long y, hands);
                return new WorldPose(x, y, _z + (hands ? (int)Math.Round(ShipFrame.GripHeight) : ShipFrame.SeatDeck),
                    _frame.Heading - 450);
            }
            if (hands)
            {
                local = new WorldPose(local.X, local.Y, local.Z + 6, local.Heading);
            }
            if (Boat == 0)
            {
                return local;
            }
            _frame.ToWorld(_x, _y, _proxy, local.X, local.Y, out long wx, out long wy);
            return new WorldPose(wx, wy, local.Z, local.Heading + _frame.Heading - _proxy);
        }

        public WorldPose ToLocal(WorldPose world)
        {
            if (Boat == 0)
            {
                return world;
            }
            long x = _x * (long)ShipFrame.Tile, y = _y * (long)ShipFrame.Tile;
            int angle = _proxy - _frame.Heading;
            ShipFrame.Rotate(world.X - x - _frame.X, world.Y - y - _frame.Y, angle, out double dx, out double dy);
            return new WorldPose(x + (long)Math.Round(dx), y + (long)Math.Round(dy), world.Z, world.Heading + angle);
        }
    }

    // North deck outline from skara-ferry.json. Insert the straight midship
    // run between the two curved ends. In tile-centred coordinates the first
    // station is one and a half tiles ahead of the hold, the last is half a
    // tile behind the tillerman. Sails and the submerged blade are excluded.
    public sealed class ShipHull
    {
        private static readonly double[] Bow = { 1.25, 6.125, 11, 17.125, 22.5, 26.9375, 30, 32.125, 33 };
        private static readonly double[] Stern = { 33, 31.375, 27, 20.5, 11 };
        public const int Radius = 8;
        private const double Epsilon = 1e-7;
        private readonly int[] _lo = new int[2 * Radius + 1], _hi = new int[2 * Radius + 1];
        private readonly (double X, double Y)[] _outline = new (double, double)[2 * (Bow.Length + Stern.Length)];

        public int Left(int y) => _lo[y + Radius];
        public int Right(int y) => _hi[y + Radius];

        // Area in square tiles. A retreat of a few fine units can leave every
        // occupied tile unchanged. Integrate the signed width under each edge
        // clipped to the tile's row, so even a partial retreat is measurable.
        public double OverlapArea(int x, int y)
        {
            double area = 0;
            var a = _outline[_outline.Length - 1];
            foreach (var b in _outline)
            {
                double lo = Math.Max(y - .5, Math.Min(a.Y, b.Y));
                double hi = Math.Min(y + .5, Math.Max(a.Y, b.Y));
                if (hi > lo)
                {
                    double slope = (b.X - a.X) / (b.Y - a.Y);
                    double left = x - .5;
                    double u = a.X + (lo - a.Y) * slope - left;
                    double v = a.X + (hi - a.Y) * slope - left;
                    area += (b.Y > a.Y ? hi - lo : lo - hi) * MeanWidth(Math.Min(u, v), Math.Max(u, v));
                }
                a = b;
            }
            return Math.Abs(area);
        }

        // Mean of a linear width clamped to [0, 1]. Between the two tile
        // boundaries it forms a trapezoid, beyond the right one a rectangle.
        private static double MeanWidth(double lo, double hi)
        {
            if (hi <= 0)
            {
                return 0;
            }
            if (lo >= 1)
            {
                return 1;
            }
            if (lo >= 0 && hi <= 1)
            {
                return (lo + hi) * .5;
            }
            double a = Math.Max(0, lo), b = Math.Min(1, hi);
            return ((b - a) * (b + a) * .5 + Math.Max(0, hi - 1)) / (hi - lo);
        }

        // Clip both sides of the outline to each tile row. A shared boundary
        // with a quay is legal. Even a narrow corner crossing it is occupied.
        private void Edge(double ax, double ay, double bx, double by)
        {
            if (by < ay)
            {
                Edge(bx, by, ax, ay);
                return;
            }
            int first = (int)Math.Floor(ay + .5 + Epsilon);
            int last = (int)Math.Ceiling(by - .5 - Epsilon);
            double slope = by == ay ? 0 : (bx - ax) / (by - ay);
            for (int y = first; y <= last; y++)
            {
                double start = ay >= y - .5 ? ax : ax + (y - .5 - ay) * slope;
                double end = by <= y + .5 ? bx : bx - (by - y - .5) * slope;
                int i = y + Radius;
                _lo[i] = Math.Min(_lo[i], (int)Math.Floor(Math.Min(start, end) + .5 + Epsilon));
                _hi[i] = Math.Max(_hi[i], (int)Math.Ceiling(Math.Max(start, end) - .5 - Epsilon));
            }
        }

        public void Place(int hold, int tiller, double x, double y, double heading)
        {
            for (int i = 0; i < _lo.Length; i++)
            {
                _lo[i] = Radius + 1;
                _hi[i] = -Radius - 1;
            }
            double radians = heading * (Math.PI / 1800), c = Math.Cos(radians), s = Math.Sin(radians);
            int count = Bow.Length + Stern.Length;
            for (int i = 0; i < count * 2; i++)
            {
                int j = i < count ? i : count * 2 - 1 - i;
                int k = j - Bow.Length;
                double u = (i < count ? 1 : -1) * (k < 0 ? Bow[j] : Stern[k]) / 22;
                double v = k < 0 ? -hold - 1.5 + .5 * j : -tiller - 1.5 + .5 * k;
                var point = _outline[i] = (x + c * u - s * v, y + s * u + c * v);
                if (i > 0)
                {
                    var previous = _outline[i - 1];
                    Edge(previous.X, previous.Y, point.X, point.Y);
                }
            }
            var last = _outline[_outline.Length - 1];
            Edge(last.X, last.Y, _outline[0].X, _outline[0].Y);
        }
    }

    // 0xBF/0087. Big endian. Requests contain intent only. Each snapshot
    // replaces the complete visible manifest, so a lost view needs no replay.
    public sealed class ShipSnapshot
    {
        public const byte Command = 0x87, Version = 1;
        // Standard gump type, independent of the shard's class-name hash.
        public const int StandardHelmGump = 0x554F484D; // UOHM
        private const int BasicHeader = 27;
        public const int RequestSize = 13, Header = BasicHeader + 3, MaxMembers = 2048;
        public const int MaxName = 40;
        public string ShipName;
        public uint Boat, Tiller, Pilot;
        public ShipFlags Flags;
        public ushort X, Y, Heading;
        public short OffsetX, OffsetY;
        public byte Facing;
        public SailSetting Sail = SailSetting.Cruise;
        public ShipMotion Motion;
        public byte Speed; // Actual speed over ground, tenths of a tile per second.
        public bool HasSailTelemetry
        {
            get => (Flags & ShipFlags.Instruments) != 0;
            set => Flags = value ? Flags | ShipFlags.Instruments : Flags & ~ShipFlags.Instruments;
        }
        public readonly List<uint> Members = new List<uint>();

        private static void Put(byte[] b, int i, int n)
        {
            b[i] = (byte)(n >> 8);
            b[i + 1] = (byte)n;
        }

        private static void Serial(byte[] b, int i, uint n)
        {
            Put(b, i, (int)(n >> 16));
            Put(b, i + 2, (int)n);
        }

        private static int Get(byte[] b, int i) => b[i] * 256 + b[i + 1];
        private static uint Id(byte[] b, int i) => ((uint)Get(b, i) << 16) | (uint)Get(b, i + 2);

        private static byte[] Packet(int size, byte code, uint serial)
        {
            var b = new byte[size];
            b[0] = 0xBF;
            Put(b, 1, size);
            b[4] = Command;
            b[5] = Version;
            b[6] = code;
            Serial(b, 7, serial);
            return b;
        }

        public static byte[] Request(Helm op, uint tiller = 0, int value = 0)
        {
            var b = Packet(RequestSize, (byte)op, tiller);
            Put(b, 11, value);
            return b;
        }

        // Names use a separate exchange so regular movement frames stay fixed.
        public static byte[] NamePacket(uint tiller, string name, bool reply = false)
        {
            int length = Math.Min(name.Length, MaxName);
            if (length > 0 && char.IsHighSurrogate(name[length - 1])) length--;
            var b = Packet(RequestSize + 2 * length, reply ? (byte)ShipFlags.Name : (byte)Helm.SetName, tiller);
            Put(b, 11, length);
            for (int i = 0; i < length; i++) Put(b, RequestSize + 2 * i, name[i]);
            return b;
        }

        public static bool Valid(Helm op, int value) =>
            op == Helm.SetSail ? value >= 0 && value <= (int)SailSetting.Full :
            op == Helm.SetName ? value >= 0 && value <= MaxName :
            op == Helm.Aim ? value >= 0 && value < 3600 :
            op == Helm.Manual ? value >= 0 && value < 9 :
            (op < Helm.Manual || op == Helm.Rename || op == Helm.ReadName || op == Helm.Instruments) && value == 0;

        public byte[] Encode()
        {
            if (Flags == ShipFlags.Name) return NamePacket(Tiller, ShipName ?? "", true);
            if (Members.Count > MaxMembers)
            {
                throw new InvalidOperationException();
            }
            int header = HasSailTelemetry ? Header : BasicHeader;
            var b = Packet(5 + header + Members.Count * 4, (byte)Flags, Boat);
            Serial(b, 11, Tiller);
            Serial(b, 15, Pilot);
            Put(b, 19, X);
            Put(b, 21, Y);
            Put(b, 23, Heading);
            Put(b, 25, OffsetX);
            Put(b, 27, OffsetY);
            b[29] = Facing;
            Put(b, 30, Members.Count);
            if (HasSailTelemetry)
            {
                b[32] = (byte)Sail;
                b[33] = Speed;
                b[34] = (byte)Motion;
            }
            int i = 5 + header;
            foreach (var member in Members)
            {
                Serial(b, i, member);
                i += 4;
            }
            return b;
        }

        public static ShipSnapshot Decode(byte[] payload)
        {
            if (payload.Length >= 8 && payload[0] == Version && payload[1] == (byte)ShipFlags.Name)
            {
                int length = Get(payload, 6);
                if (length > MaxName || payload.Length != 8 + 2 * length) return null;
                return new ShipSnapshot
                {
                    Flags = ShipFlags.Name, Tiller = Id(payload, 2),
                    ShipName = System.Text.Encoding.BigEndianUnicode.GetString(payload, 8, 2 * length)
                };
            }
            if (payload.Length < BasicHeader || payload[0] != Version)
            {
                return null;
            }
            int count = Get(payload, 25);
            bool instruments = ((ShipFlags)payload[1] & ShipFlags.Instruments) != 0;
            int header = instruments ? Header : BasicHeader;
            if (count > MaxMembers || payload.Length != header + 4 * count ||
                instruments && (!Valid(Helm.SetSail, payload[27]) || payload[29] > (byte)ShipMotion.Starboard) ||
                payload[24] > 3 || Get(payload, 18) >= 3600)
            {
                return null;
            }
            var state = new ShipSnapshot
            {
                Flags = (ShipFlags)payload[1], Boat = Id(payload, 2), Tiller = Id(payload, 6),
                Pilot = Id(payload, 10), X = (ushort)Get(payload, 14), Y = (ushort)Get(payload, 16),
                Heading = (ushort)Get(payload, 18), OffsetX = (short)Get(payload, 20),
                OffsetY = (short)Get(payload, 22), Facing = payload[24]
            };
            if (instruments)
            {
                state.Sail = (SailSetting)payload[27];
                state.Speed = payload[28];
                state.Motion = (ShipMotion)payload[29];
            }
            for (int i = header; i < payload.Length; i += 4)
            {
                state.Members.Add(Id(payload, i));
            }
            return state;
        }
    }
}
