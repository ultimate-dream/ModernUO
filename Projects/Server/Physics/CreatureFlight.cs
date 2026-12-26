// SPDX-License-Identifier: BSD-2-Clause
using System;
using Uohd.World;

namespace Uohd.Physics
{
    // Input can change several times between shard beats. Land is an edge,
    // while even a quick press and release of Flap must drive one beat.
    internal struct FlightInput
    {
        private FlightKeys _held, _pending;

        public void Receive(FlightKeys keys)
        {
            if (keys == FlightKeys.Land)
            {
                if (_held != FlightKeys.Land) _pending = FlightKeys.Land;
            }
            else if ((keys & (FlightKeys.Flap | FlightKeys.Down)) != 0)
            {
                if (_pending == FlightKeys.Land) _pending = FlightKeys.None;
                _pending |= keys & FlightKeys.Flap;
            }
            _held = keys;
        }

        public FlightKeys Take()
        {
            var pending = _pending;
            _pending = FlightKeys.None;
            if (pending == FlightKeys.Land) return pending;
            return _held == FlightKeys.Land ? FlightKeys.None : _held | pending;
        }
    }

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
        public const int SkimHeight = 3;
        public const int ApproachHeight = 7;
        public const int SupportProbeHeight = ApproachHeight + 8;
        private int _roll, _pitch, _lift;
        // Airspeed in tenths of a tile/s. Only round for the byte on the wire.
        private double _speed = 40;
        private byte ReportedSpeed => (byte)Math.Round(_speed, MidpointRounding.AwayFromZero);
        private int _turnRate, _holdTicks;
        private bool _hover;
        private double _wingPhase;
        public bool Landing { get; private set; }
        public FlightFrame Frame { get; private set; }
        public bool Perched { get; private set; }

        public CreatureFlight(JumpPoint start, byte facing)
        {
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
            if (keys == FlightKeys.Land) Landing = true;
            else if ((keys & (FlightKeys.Flap | FlightKeys.Down)) != 0) Landing = false;
            if (Landing)
            {
                _lift = LiftSteps.Length;
            }
            bool lifting = _lift < LiftSteps.Length;
            // Only flare over a verified landing surface under our feet. A
            // neighbouring roof or wall must not initiate a landing.
            int gap = supportZ.HasValue ? Frame.Point.Z - supportZ.Value : int.MaxValue;
            bool dive = (keys & FlightKeys.Up) != 0 && (keys & FlightKeys.Down) == 0;
            // Both turn keys act as an air brake. Ignore brief overlaps while
            // reversing a turn. Releasing the controls normally keeps gliding.
            const FlightKeys both = FlightKeys.Left | FlightKeys.Right;
            bool powered = (keys & FlightKeys.Flap) != 0;
            _holdTicks = !lifting && !Landing && !powered && (keys & both) == both ? Math.Min(3, _holdTicks + 1) : 0;
            if (powered || Landing) _hover = false;
            else if (_holdTicks == 3) _hover = true;
            bool brake = Landing || !lifting && gap > 0 &&
                (dive && gap <= ApproachHeight || !_hover && gap == 1 && (keys & (FlightKeys.Down | FlightKeys.Flap)) == 0 && _pitch <= 0);
            bool flap = lifting || !brake && (powered || _hover);
            if (brake)
            {
                keys = FlightKeys.None;
            }
            int bank = ((keys & FlightKeys.Right) != 0 ? 1 : 0) - ((keys & FlightKeys.Left) != 0 ? 1 : 0);
            int climb = ((keys & FlightKeys.Down) != 0 ? 1 : 0) - ((keys & FlightKeys.Up) != 0 ? 1 : 0);
            _turnRate = Approach(_turnRate, bank * 90, 30);
            _heading = (_heading + _turnRate * .1 + 360) % 360;
            _roll = Approach(_roll, _turnRate / (_hover ? 6 : 2), 9);
            _pitch = Approach(_pitch, _hover ? 0 : climb * 70, 14);
            // Scale the powered envelope by 25%. Clear sweeps the entire
            // displacement in fine steps even above one tile per beat.
            int trim = _pitch < 0 ? -_pitch * 45 / 70 : -_pitch * 20 / 70;
            double target = flap ? 1.25 * Math.Min(98, 85 + trim) : Math.Max(FlightWire.MinimumGlideSpeed, 40 + trim);
            double stroke = 0;
            if (!lifting)
            {
                double previous = _wingPhase;
                _wingPhase = (_wingPhase + FlightWire.WingKeysPerMs(Frame.Speed) * FlightWire.TickMs / 10) % 1;
                // Difference of heights, so holding level never accumulates lift.
                if (flap) stroke = Math.Sin(_wingPhase * 2 * Math.PI) - Math.Sin(previous * 2 * Math.PI);
                double thrust = flap ? 5 + Math.Round(2 * stroke) : _speed > target ? 1.5 : 3;
                double step = brake ? FlightWire.BrakeStep : _hover ? 9 : thrust;
                double delta = (brake || _hover ? 0 : target) - _speed;
                _speed += Math.Max(-step, Math.Min(step, delta));
                if (!brake && !_hover)
                {
                    _speed = Math.Max(_speed, FlightWire.MinimumGlideSpeed);
                }
            }
            double radians = _pitch * Math.PI / 180;
            double distance = lifting ? 0 : _speed * Math.Cos(radians) * CharacterJump.TileDistance / 100.0;
            _dx = distance * Math.Sin(_heading * Math.PI / 180);
            _dy = -distance * Math.Cos(_heading * Math.PI / 180);
            // A tile is 70/9 height units. Slow powered hovering moves
            // vertically without steering into a dive or pitching the body.
            double dz = lifting ? LiftSteps[_lift++] : Landing ? -3 :
                _hover ? climb * 2 : Math.Sin(radians) * _speed * 7 / 90 - (flap ? 0 : .25 * Math.Cos(radians));
            if (!lifting && flap && (_z < FlightWire.Ceiling || dz < 0)) dz += stroke * .42;
            if (!brake && gap > 0 && gap <= SupportProbeHeight) dz = Math.Max(dz, 1 - gap);
            if (brake && gap > 0 && gap <= ApproachHeight)
            {
                if (dive) dz = Math.Min(-1, dz);
                // Ease the last few steps and finish braking before planting.
                dz = Math.Max(dz, gap > 5 ? -2 : -1);
                if (_speed > 0 && gap == 1)
                {
                    dz = 0;
                }
            }
            _dz = Math.Min(FlightWire.Ceiling - _z, dz);
            _x += _dx;
            _y += _dy;
            _z += _dz;
            var point = new JumpPoint((int)Math.Round(_x), (int)Math.Round(_y), (int)Math.Round(_z));
            Frame = new FlightFrame((byte)Math.Round(_heading / 1.5), point,
                lifting ? (byte)0 : ReportedSpeed, (sbyte)_roll, (sbyte)_pitch, true, flap);
            return Frame;
        }

        // A roof can be solid without being a legal floor to stand or log out on.
        // Only a deliberate approach may stop on it. Skim past during normal travel.
        public FlightFrame FollowRoof(JumpPoint start, int roof, FlightKeys keys)
        {
            var next = Frame.Point;
            bool approach = Landing || (keys & (FlightKeys.Up | FlightKeys.Down)) == FlightKeys.Up;
            bool touch = approach && Frame.Speed == 0 && start.Z >= roof && next.Z <= roof;
            int z = touch ? roof : Math.Min(FlightWire.Ceiling, Math.Max(next.Z, roof + (approach ? 1 : 2)));
            if (!touch && z == next.Z) return Frame;
            _z = z;
            _dz = z - start.Z;
            if (touch)
            {
                _dx = _dy = _dz = _speed = 0;
                _pitch = _roll = _turnRate = 0;
                Perched = true;
                Landing = false;
            }
            Frame = new FlightFrame(Frame.HeadingStep, new JumpPoint(next.X, next.Y, z), Frame.Speed,
                (sbyte)_roll, (sbyte)_pitch, true, !touch && Frame.Flapping);
            return Frame;
        }

        // Keep the turn so the pilot can bank away. A blocked displacement
        // must not accumulate or become the velocity of a dropped item.
        public FlightFrame Deflect(JumpPoint start, JumpPoint accepted, bool risingPastEave = false)
        {
            _x = accepted.X;
            _y = accepted.Y;
            _z = accepted.Z;
            _dx = accepted.X - start.X;
            _dy = accepted.Y - start.Y;
            _dz = accepted.Z - start.Z;
            if (_dx == 0 && _dy == 0 && !risingPastEave)
            {
                _speed = 0;
            }
            _lift = LiftSteps.Length;
            Perched = false;
            Landing = false;
            Frame = new FlightFrame(Frame.HeadingStep, accepted, ReportedSpeed, Frame.Roll, Frame.Pitch, true, true);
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

        public static bool Clear(IJumpTerrain terrain, JumpPoint from, JumpPoint to, bool airborne = false)
        {
            const long unit = SpherePhysics.FineUnit;
            // A flyer can tuck its feet over a lip. Keep the top of the box
            // fixed and leave launch, touchdown and recovery sweeps full size.
            int tuck = airborne ? SkimHeight : 0;
            long inset = SpherePhysics.ZToQ(tuck);
            long skin = SpherePhysics.ZToQ(1) / 16 + inset;
            long height = SpherePhysics.ZToQ(CharacterJump.FootHeight) - inset;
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
                    height, out _, support, jumpStartZ: from.Z + tuck))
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
