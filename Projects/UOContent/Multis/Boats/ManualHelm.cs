// Shared by both shards. Edit UltimateProtocol/shared/ships.
using System;

namespace Uohd.Ships
{
    // One sample per ShipFrame.TickMs. Keep the movement vector in world
    // axes when the underlying cardinal multi rotates under the deck.
    public struct ManualHelm
    {
        private int _recent, _older;
        private double _east, _south;
        public bool Turning => _recent != 0 || _older != 0;

        // One unit of thrust travels one tile per five ticks (2 tiles/s).
        public static double Throttle(SailSetting sail, int northID)
        {
            if (sail == SailSetting.Slow) return .5;
            if (sail == SailSetting.Cruise) return 1;
            return ShipFrame.FullSpeed(northID) / 20.0;
        }

        // Measure committed travel across the multi's tile rebase. A wrap
        // crosses one edge, irrespective of the distance between map tiles.
        public static byte GroundSpeed(ShipFrame previous, ShipFrame next, int dx, int dy, out ShipMotion motion)
        {
            double x = dx * ShipFrame.Tile + next.X - previous.X;
            double y = dy * ShipFrame.Tile + next.Y - previous.Y;
            var speed = (byte)Math.Round(Math.Sqrt(x * x + y * y) * 10000 / (ShipFrame.TickMs * ShipFrame.Tile));
            if (speed == 0)
            {
                motion = previous.Heading == next.Heading ? ShipMotion.Stopped : ShipMotion.Turning;
                return 0;
            }
            ShipFrame.Rotate(x, y, -next.Heading, out double side, out double aft);
            motion = Math.Abs(side) > Math.Abs(aft)
                ? side > 0 ? ShipMotion.Starboard : ShipMotion.Port
                : aft > 0 ? ShipMotion.Astern : ShipMotion.Ahead;
            return speed;
        }

        // A pilot can take over an existing course or reapply the rudder
        // after the input timeout while the tillerman maintains throttle.
        public ManualHelm(int heading, double forward, double side)
        {
            _recent = _older = 0;
            ShipFrame.Rotate(side, -forward, heading, out _east, out _south);
        }

        public int Advance(ref ShipFrame next, double forward, double side, int turn, bool aiming,
            out int dx, out int dy)
        {
            // Three taps of a finite response curve. One keyboard tick still
            // produces exactly 4.5 degrees, spread across 0.3 seconds.
            int demand = Math.Sign(turn) * Math.Min(Math.Abs(turn), ShipFrame.TurnStep);
            int yaw = (7 * demand + 5 * _recent + 3 * _older) / 15;
            _older = _recent;
            _recent = demand;
            if (aiming)
            {
                // A fixed mouse bearing must neither overshoot nor stall one
                // tenth of a degree short of the target.
                yaw = Math.Sign(turn) * Math.Min(Math.Abs(turn), Math.Max(1, Math.Sign(turn) * yaw));
                if (yaw == turn) _older = _recent = 0;
            }

            ShipFrame.Rotate(side, -forward, next.Heading + yaw, out double x, out double y);
            // Drag removes about half the old velocity each tick. Never coast
            // past a brake or reverse command, or accelerate by drifting.
            double limit = Math.Sqrt(x * x + y * y);
            _east += (x - _east) * .48;
            _south += (y - _south) * .48;
            double speed = Math.Sqrt(_east * _east + _south * _south);
            if (speed > limit)
            {
                _east *= limit / speed;
                _south *= limit / speed;
            }
            ShipFrame.Rotate(_east, _south, -(next.Heading + yaw), out double lateral, out double aft);
            next.Advance(-aft, lateral, yaw, out dx, out dy);
            return yaw;
        }
    }
}
