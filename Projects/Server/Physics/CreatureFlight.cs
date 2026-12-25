// SPDX-License-Identifier: BSD-2-Clause
using System;
using Uohd.World;

namespace Uohd.Physics
{
    // Only the shard advances the integrator. Keep fractions across beats, including
    // shallow banks where rounding each individual movement would erase the turn.
    public sealed class CreatureFlight
    {
        private double _x, _y, _z, _heading;
        private double _dx, _dy, _dz;
        // The feet stay planted through the crouch. Movement is displayed
        // one beat behind the server, with push-off around 250 ms.
        private static readonly int[] LiftSteps = { 0, 0, 6, 8, 6 };
        public const int LiftHeight = 20;
        public const int ApproachHeight = 7;
        private readonly int _ceiling;
        private int _roll, _pitch, _speed = 40, _lift;
        public bool Landing { get; private set; }
        public FlightFrame Frame { get; private set; }

        public CreatureFlight(JumpPoint start, byte facing, bool highFlight = true)
        {
            _ceiling = highFlight ? FlightWire.Ceiling : FlightWire.LegacyCeiling;
            _x = start.X;
            _y = start.Y;
            _z = start.Z;
            _heading = facing * 22.5;
            Frame = new FlightFrame(start, facing, 0, 0, 0, true, true);
        }

        private static int Approach(int value, int target, int step) =>
            value + Math.Max(-step, Math.Min(step, target - value));

        public FlightFrame Advance(FlightKeys keys, int? supportZ = null)
        {
            Landing |= keys == FlightKeys.Land;
            if (Landing)
            {
                _lift = LiftSteps.Length;
            }
            bool lifting = _lift < LiftSteps.Length;
            // Only flare over a verified landing surface under our feet. A
            // neighbouring roof or wall must not initiate a landing.
            int gap = supportZ.HasValue ? Frame.Point.Z - supportZ.Value : int.MaxValue;
            bool dive = (keys & FlightKeys.Up) != 0 && (keys & FlightKeys.Down) == 0;
            bool brake = Landing || !lifting && gap > 0 &&
                (dive && gap <= 5 || gap == 1 && (keys & (FlightKeys.Down | FlightKeys.Flap)) == 0 && _pitch <= 0);
            bool flap = lifting || !brake && (keys & FlightKeys.Flap) != 0;
            if (brake)
            {
                keys = FlightKeys.None;
            }
            int bank = ((keys & FlightKeys.Right) != 0 ? 1 : 0) - ((keys & FlightKeys.Left) != 0 ? 1 : 0);
            int climb = ((keys & FlightKeys.Down) != 0 ? 1 : 0) - ((keys & FlightKeys.Up) != 0 ? 1 : 0);
            _roll = Approach(_roll, bank * 45, 9);
            _pitch = Approach(_pitch, climb * 30, 6);
            _heading = (_heading + _roll * .2 + 360) % 360;
            // Pitch changes the sustainable airspeed. Ease back to cruise on
            // levelling off and keep each horizontal sweep under one tile.
            int trim = _pitch < 0 ? -_pitch * 3 / 2 : -_pitch * 2 / 3;
            int target = Math.Max(FlightWire.MinimumGlideSpeed, Math.Min(98, (flap ? 85 : 40) + trim));
            if (!lifting)
            {
                _speed = Approach(_speed, brake ? 0 : target, brake ? FlightWire.BrakeStep : flap ? 5 : 3);
                if (!brake)
                {
                    _speed = Math.Max(_speed, FlightWire.MinimumGlideSpeed);
                }
            }
            double distance = lifting ? 0 : _speed * CharacterJump.TileDistance / 100.0;
            _dx = distance * Math.Sin(_heading * Math.PI / 180);
            _dy = -distance * Math.Cos(_heading * Math.PI / 180);
            double dz = lifting ? LiftSteps[_lift++] : Landing ? -3 : _pitch * .08 - (flap ? 0 : .25);
            if (brake && gap > 0 && gap <= ApproachHeight)
            {
                // Ease the last few steps and finish braking before planting.
                dz = Math.Max(dz, gap > 5 ? -2 : -1);
                if (_speed > 0 && gap == 1)
                {
                    dz = 0;
                }
            }
            _dz = Math.Min(_ceiling - _z, dz);
            _x += _dx;
            _y += _dy;
            _z += _dz;
            var point = new JumpPoint((int)Math.Round(_x), (int)Math.Round(_y), (int)Math.Round(_z));
            Frame = new FlightFrame(point, (byte)((int)Math.Round(_heading / 22.5) & 15),
                (byte)(lifting ? 0 : _speed), (sbyte)_roll, (sbyte)_pitch, true, flap);
            return Frame;
        }

        // Keep the turn so the pilot can bank away. A blocked displacement
        // must not accumulate or become the velocity of a dropped item.
        public FlightFrame Deflect(JumpPoint start, JumpPoint accepted)
        {
            _x = accepted.X;
            _y = accepted.Y;
            _z = accepted.Z;
            _dx = accepted.X - start.X;
            _dy = accepted.Y - start.Y;
            _dz = accepted.Z - start.Z;
            if (_dx == 0 && _dy == 0)
            {
                _speed = 0;
            }
            _lift = LiftSteps.Length;
            Landing = false;
            Frame = new FlightFrame(accepted, Frame.Facing, (byte)_speed, Frame.Roll, Frame.Pitch, true, true);
            return Frame;
        }

        // Use the unrounded movement of the last accepted beat. Deriving this
        // from successive integer Z positions would lose most shallow descents.
        public BodyState Drop()
        {
            const double scale = (double)SpherePhysics.TickMs / FlightWire.TickMs;
            return new BodyState
            {
                X = Frame.Point.X * SpherePhysics.FineUnit,
                Y = Frame.Point.Y * SpherePhysics.FineUnit,
                Z = SpherePhysics.ZToQ(Frame.Point.Z),
                VX = (long)Math.Round(_dx * SpherePhysics.FineUnit * scale),
                VY = (long)Math.Round(_dy * SpherePhysics.FineUnit * scale),
                VZ = (long)(_dz * SpherePhysics.One * 9 / 70 * scale),
                Yaw = SpherePhysics.YawOfFineFacing(Frame.Facing)
            };
        }

        public static int Floor(IJumpTerrain terrain, JumpPoint point, int fromZ)
        {
            long support = SpherePhysics.GroundAt(terrain, point.X * SpherePhysics.FineUnit,
                point.Y * SpherePhysics.FineUnit, SpherePhysics.ZToQ(fromZ),
                CharacterJump.GetJumpLandZ(terrain, point), stepUpZ: 0, jumpLanding: true);
            return SpherePhysics.QToZ(support + SpherePhysics.ZToQ(1) / 2);
        }

        public static bool Clear(IJumpTerrain terrain, JumpPoint from, JumpPoint to)
        {
            const long unit = SpherePhysics.FineUnit;
            long skin = SpherePhysics.ZToQ(1) / 16;
            // Interpolated land and footprint tests sample the destination of each sweep.
            int count = Math.Max(1, Math.Max(Math.Abs(to.X - from.X), Math.Abs(to.Y - from.Y)));
            count = Math.Max(count, Math.Abs(to.Z - from.Z));
            long x = from.X * unit, y = from.Y * unit, z = SpherePhysics.ZToQ(from.Z) + skin;
            for (int i = 1; i <= count; i++)
            {
                long tx = from.X * unit + (to.X - from.X) * unit * i / count;
                long ty = from.Y * unit + (to.Y - from.Y) * unit * i / count;
                long tz = SpherePhysics.ZToQ(from.Z) + SpherePhysics.ZToQ(to.Z - from.Z) * i / count + skin;
                int? support = terrain.TryGetJumpLandZ(SpherePhysics.TileOf(tx), SpherePhysics.TileOf(ty), out int land)
                    ? land : (int?)null;
                if (SpherePhysics.SweepWorld(terrain, x, y, z, tx, ty, tz, Shapes.BodyRadius * unit,
                    SpherePhysics.ZToQ(CharacterJump.FootHeight), out _, support, jumpStartZ: from.Z))
                {
                    return false;
                }
                x = tx;
                y = ty;
                z = tz;
            }
            return true;
        }
    }
}
