// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Globalization;

namespace Uohd.Physics
{
    public interface IJumpTerrain : IProjectileTerrain
    {
        // Unlike the raw map corners, this is the tile's walkable land height.
        bool TryGetJumpLandZ(int x, int y, out int z);
    }

    public readonly struct JumpPoint
    {
        public readonly int X, Y, Z; // Global fine-grid X/Y, UO height.

        public JumpPoint(int x, int y, int z) { X = x; Y = y; Z = z; }

        public int TileX => SpherePhysics.TileOf(X * SpherePhysics.FineUnit);
        public int TileY => SpherePhysics.TileOf(Y * SpherePhysics.FineUnit);
        public int SubX => X - TileX * 22;
        public int SubY => Y - TileY * 22;
    }

    public readonly struct CharacterJump
    {
        public const int StandingPreparationMs = 60;
        private const int MountedPreparationMs = 120;
        public const int RecoveryMs = 220;
        private const int MountedRecoveryMs = 180;
        private const int FootStandingFlightMs = 400;
        private const int MountedStandingFlightMs = 400;
        public const int TileDistance = 22;
        public const int MaxDownhillDrop = TileDistance / 2;
        private const int WalkReach = 3 * TileDistance / 2;
        private const int MountedWalkReach = 5 * TileDistance / 2;
        private const int RunSpeedMultiplier = 2;
        public const int MinTicks = 12, MaxTicks = 26;
        private const int MountedMovingTicks = 9;
        private const int MountedStandingTicks = 11;
        public const int FootHeight = 16, MountedHeight = 22;
        public readonly JumpPoint Start, End;
        public readonly byte Facing, Ticks;
        public readonly ushort TravelMs;
        public readonly bool Mounted, Running;
        private readonly long _arc, _elevationChange;

        public CharacterJump(JumpPoint start, JumpPoint end, byte facing, byte ticks, ushort travelMs = 0, bool mounted = false, bool running = false)
        {
            Start = start;
            End = end;
            Facing = facing;
            Ticks = ticks;
            TravelMs = travelMs;
            Mounted = mounted;
            Running = running && (start.X != end.X || start.Y != end.Y);
            _arc = LevelArc(ticks);
            _elevationChange = SpherePhysics.ZToQ(end.Z - start.Z);
            if (ticks != 0 && _elevationChange < 0)
            {
                // Preserve the rise above takeoff and give the parabola more room to descend.
                long drop = -_elevationChange;
                _arc = drop + (_arc + SpherePhysics.Isqrt(_arc * (_arc + 4 * drop))) / 2;
            }
        }

        private static long LevelArc(int ticks) => SpherePhysics.Gravity * ticks * ticks / 2;
        public bool Moving => Start.X != End.X || Start.Y != End.Y;
        public bool ValidTiming => Ticks >= (Mounted ? MountedMovingTicks : MinTicks) &&
            Ticks <= MaxTicks && Moving == (TravelMs != 0) &&
            (_elevationChange == 0 || Moving && _elevationChange < _arc / 4);
        public bool ValidPlayback => ValidTiming && Facing < 16 &&
            Distance(Start, End) <= TravelLimit(Running, Start.Z - End.Z, Mounted);
        public int PreparationMs => Moving ? 0 : Mounted ? MountedPreparationMs : StandingPreparationMs;
        public int FlightMs => Moving || Ticks == 0 ? TravelMs :
            (Mounted ? MountedStandingFlightMs : FootStandingFlightMs);
        public int LandingMs => PreparationMs + FlightMs;
        public int ApexMs => _arc == 0 ? 0 : _elevationChange > 0
            ? (int)((_arc / 2 - _elevationChange) * FlightMs / _arc)
            : (int)((_arc + _elevationChange) * FlightMs / (2 * _arc));
        public int PostLandingMs => Moving ? 0 : Mounted ? MountedRecoveryMs : RecoveryMs;
        public int BodyHeight => Mounted ? MountedHeight : FootHeight;
        public static int TravelLimit(bool running, int drop = 0, bool mounted = false)
        {
            int downhillReach = Math.Max(0, Math.Min(drop, MaxDownhillDrop));
            int levelReach = mounted ? MountedWalkReach : WalkReach;
            return (levelReach + downhillReach) * (running ? RunSpeedMultiplier : 1);
        }

        private static long Distance(JumpPoint from, JumpPoint to) =>
            Math.Max(Math.Abs((long)to.X - from.X), Math.Abs((long)to.Y - from.Y));

        public void Sample(int airMs, out long x, out long y, out long z)
        {
            airMs = Math.Max(0, Math.Min(airMs, FlightMs));
            x = Start.X * SpherePhysics.FineUnit;
            y = Start.Y * SpherePhysics.FineUnit;
            z = SpherePhysics.ZToQ(Start.Z);
            if (FlightMs == 0) return;
            x += (End.X - Start.X) * SpherePhysics.FineUnit * airMs / FlightMs;
            y += (End.Y - Start.Y) * SpherePhysics.FineUnit * airMs / FlightMs;
            if (_elevationChange > 0 && _elevationChange < _arc / 4)
            {
                // The same apex comes earlier on a rise, so the feet clear the lip before landing.
                int apex = Math.Max(1, Math.Min(FlightMs - 1, ApexMs));
                long height = _arc / 4;
                if (airMs < apex)
                {
                    long remaining = apex - airMs;
                    z += height - height * remaining * remaining / ((long)apex * apex);
                }
                else
                {
                    long descent = FlightMs - apex;
                    long elapsed = airMs - apex;
                    z += descent == 0 ? _elevationChange :
                        height - (height - _elevationChange) * elapsed * elapsed / (descent * descent);
                }
            }
            else
            {
                z += (SpherePhysics.ZToQ(End.Z) - z) * airMs / FlightMs;
                z += _arc * airMs * (FlightMs - airMs) / ((long)FlightMs * FlightMs);
            }
        }

        public static bool TryPlan(ISphereTerrain terrain, JumpPoint start, int endX, int endY,
            byte facing, out CharacterJump jump, int? waterSurfaceZ = null, int movementBeatMs = 0,
            bool mounted = false, bool running = false)
        {
            jump = default;
            var target = new JumpPoint(endX, endY, start.Z);
            long distance = Distance(start, target);
            if (facing >= 16 || distance > TravelLimit(running, MaxDownhillDrop, mounted))
                return false;

            bool moving = distance != 0;
            if (!terrain.GetLand(target.TileX, target.TileY, out _, out _)) return false;

            int preferredTicks = mounted
                ? (moving ? MountedMovingTicks : MountedStandingTicks)
                : (moving ? 21 : 19);
            int maxTicks = mounted && moving ? MaxTicks : preferredTicks;
            long maxRise = LevelArc(maxTicks) / 4;
            int endZ = start.Z;
            if (moving)
            {
                if (waterSurfaceZ.HasValue)
                {
                    endZ = waterSurfaceZ.Value;
                }
                else
                {
                    int? walkZ = GetJumpLandZ(terrain, target);
                    long floor = SpherePhysics.GroundAt(terrain, endX * SpherePhysics.FineUnit,
                        endY * SpherePhysics.FineUnit, SpherePhysics.ZToQ(start.Z), walkZ,
                        stepUpZ: SpherePhysics.QToZ(maxRise - 1));
                    endZ = SpherePhysics.QToZ(floor + SpherePhysics.ZToQ(1) / 2);
                }
                if (endZ < sbyte.MinValue || endZ > sbyte.MaxValue || SpherePhysics.ZToQ(endZ - start.Z) >= maxRise ||
                    distance > TravelLimit(running, start.Z - endZ, mounted))
                    return false;
            }

            var end = new JumpPoint(endX, endY, endZ);
            if (movementBeatMs <= 0)
            {
                int walkBeatMs = mounted ? 200 : 400;
                movementBeatMs = running ? walkBeatMs / RunSpeedMultiplier : walkBeatMs;
            }
            long travelMs = moving ? Math.Max(1, (movementBeatMs * distance + TileDistance / 2) / TileDistance) : 0;
            if (travelMs > ushort.MaxValue)
                return false;
            // A horse normally takes a shallow leap at its current gait. Use the extra height
            // only when the terrain or an obstacle makes the shallow arc fail.
            return TryArcs(preferredTicks, mounted ? MountedMovingTicks : MinTicks, -1, out jump) ||
                TryArcs(preferredTicks + 1, maxTicks, 1, out jump);

            bool TryArcs(int first, int last, int step, out CharacterJump result)
            {
                for (int ticks = first; step > 0 ? ticks <= last : ticks >= last; ticks += step)
                {
                    var candidate = new CharacterJump(start, end, facing, (byte)ticks, (ushort)travelMs, mounted, running);
                    if (candidate.ValidTiming && SpherePhysics.ClearJump(candidate, terrain, moving && waterSurfaceZ.HasValue))
                    {
                        result = candidate;
                        return true;
                    }
                }
                result = default;
                return false;
            }
        }

        internal static int? GetJumpLandZ(ISphereTerrain terrain, JumpPoint point) =>
            terrain is IJumpTerrain jumpTerrain && jumpTerrain.TryGetJumpLandZ(point.TileX, point.TileY, out int z)
                ? z : (int?)null;
    }

    public static class JumpWire
    {
        public const ushort Subcommand = 0x7C;
        public const byte Version = 4;
        public const int PayloadLength = 28;
        public const byte MountedFlag = 1, RunningFlag = 2;
        public const byte StandingAction = 243, TakeoffAction = 244, AirAction = 245, LandingAction = 246;
        public const byte WalkTakeoffAction = 250, WalkAirAction = 251, WalkLandingAction = 252;
        public const byte HorseWalkAction = 253, HorseRunAction = 254;

        public static bool IsJumpAction(int action) => (action >= StandingAction && action <= LandingAction) ||
            (action >= WalkTakeoffAction && action <= HorseRunAction);

        // Mount items (the rider's Mount layer) that may jump: the four horses and the horse-shaped
        // nightmares and dark steed, which the client draws with the horse model and its jump clips.
        // Other mounts keep the old rule (no jumping while mounted).
        public static bool IsJumpingMount(int itemId)
        {
            switch (itemId)
            {
                case 0x3E9F: case 0x3EA0: case 0x3EA1: case 0x3EA2:
                case 0x3EA7: case 0x3EA9: case 0x3EB5: case 0x3EB6: case 0x3EB7:
                    return true;
                default:
                    return false;
            }
        }

        public static string Request(bool moving) => moving ? "jumpf" : "jump";
        public static string Request(int tileX, int tileY) =>
            FormattableString.Invariant($"jumpt:{tileX}:{tileY}");

        // Return false for unrelated emotes. Malformed jump targets are consumed and rejected.
        public static bool TryRequest(string name, out bool moving, out int x, out int y)
        {
            moving = name == "jumpf";
            x = y = -1;
            if (moving || name == "jump") return true;
            if (name == null || !name.StartsWith("jumpt:", StringComparison.Ordinal)) return false;
            if (name.Length > "jumpt:65535:65535".Length)
            {
                x = -2;
                return true;
            }
            string[] parts = name.Split(':');
            if (parts.Length == 3 && ushort.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out ushort tx) &&
                ushort.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out ushort ty))
            {
                x = tx;
                y = ty;
            }
            else
            {
                x = -2;
            }
            return true;
        }

        public static byte[] Play(uint serial, CharacterJump jump)
        {
            byte[] packet = new byte[5 + PayloadLength];
            packet[0] = 0xBF;
            packet[2] = (byte)packet.Length;
            packet[3] = (byte)(Subcommand >> 8);
            packet[4] = (byte)Subcommand;
            int p = 5;
            packet[p++] = Version;
            Put32(packet, ref p, serial);
            packet[p++] = jump.Facing;
            packet[p++] = jump.Ticks; // Zero releases a denied or interrupted jump.
            packet[p++] = (byte)(jump.TravelMs >> 8);
            packet[p++] = (byte)jump.TravelMs;
            packet[p++] = (byte)((jump.Mounted ? MountedFlag : 0) | (jump.Running ? RunningFlag : 0));
            PutPoint(packet, ref p, jump.Start);
            PutPoint(packet, ref p, jump.End);
            return packet;
        }

        private static void PutPoint(byte[] packet, ref int p, JumpPoint point)
        {
            Put32(packet, ref p, (uint)point.X);
            Put32(packet, ref p, (uint)point.Y);
            packet[p++] = unchecked((byte)point.Z);
        }

        private static void Put32(byte[] packet, ref int p, uint value)
        {
            packet[p++] = (byte)(value >> 24);
            packet[p++] = (byte)(value >> 16);
            packet[p++] = (byte)(value >> 8);
            packet[p++] = (byte)value;
        }
    }

    public static partial class SpherePhysics
    {
        internal static bool ClearJump(CharacterJump jump, ISphereTerrain terrain, bool wetLanding = false)
        {
            // Allow a resting foot to touch the support geometry at either endpoint.
            long skin = ZToQ(1) / 16;
            long height = ZToQ(jump.BodyHeight);
            long radius = (jump.Mounted ? Uohd.World.Shapes.MountedBodyRadius : Uohd.World.Shapes.BodyRadius) * FineUnit;
            bool supportedLaunch = wetLanding || CharacterJump.GetJumpLandZ(terrain, jump.Start) == jump.Start.Z;
            bool supportedLanding = wetLanding || CharacterJump.GetJumpLandZ(terrain, jump.End) == jump.End.Z;
            jump.Sample(0, out long x, out long y, out long z);
            int sampleMs = Math.Max(1, Math.Min(10, jump.FlightMs / 60));
            for (int time = sampleMs; ; time += sampleMs)
            {
                jump.Sample(time, out long tx, out long ty, out long tz);
                int? supportZ = null;
                bool enteringWater = false;
                if (supportedLaunch || supportedLanding)
                {
                    int tileX = TileOf(tx), tileY = TileOf(ty);
                    // Endpoints rest on the accepted walking height or water plane.
                    // Between those tiles, use the unmodified interpolated terrain.
                    if (supportedLanding && tileX == jump.End.TileX && tileY == jump.End.TileY)
                    {
                        supportZ = jump.End.Z;
                        enteringWater = wetLanding;
                    }
                    else if (supportedLaunch && tileX == jump.Start.TileX && tileY == jump.Start.TileY)
                    {
                        supportZ = jump.Start.Z;
                    }
                }
                if (ProjectileBlocked(terrain, x, y, z + skin, tx, ty, tz + skin, radius, height, supportZ, enteringWater,
                    jumpStartZ: jump.Start.Z))
                    return false;
                if (time >= jump.FlightMs) return true;
                x = tx;
                y = ty;
                z = tz;
            }
        }
    }
}
