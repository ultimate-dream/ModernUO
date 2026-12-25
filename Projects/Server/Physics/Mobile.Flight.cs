// SPDX-License-Identifier: BSD-2-Clause
using System;
using Server.Network;
using Server.Physics;
using Uohd.Physics;

namespace Server
{
    public partial class Mobile
    {
        private sealed class FlightSession
        {
            public Map Map;
            public MapSphereTerrain Terrain;
            public CreatureFlight Motion;
            public Point3D SafeGround, Expected;
            public FlightKeys Input;
            public int? SupportZ;
            public FlightFrame? PendingMove;
            public long LastInput;
#if ServUO
            public Timer Timer;
#else
            public TimerExecutionToken Timer;
#endif
        }

        private FlightSession _flight;
        public bool InCreatureFlight => _flight != null;

        public bool TryGetFlightDrop(out BodyState body)
        {
            var flight = _flight;
            if (flight == null || !CanFlyForm || flight.Map != Map || flight.Expected != Location ||
                flight.PendingMove.HasValue)
            {
                body = default;
                return false;
            }
            body = flight.Motion.Drop();
            return true;
        }

        private FlightFrame? TakeFlightMove()
        {
            var flight = _flight;
            if (flight == null)
            {
                return null;
            }
            var move = flight.PendingMove;
            flight.PendingMove = null;
            return move;
        }

        private JumpPoint FlightPosition => new JumpPoint(X * FineUnitsPerTile + SubX, Y * FineUnitsPerTile + SubY, Z);
        private bool CanFlyForm => Server.Movement.Movement.FlightEnabled && !Deleted && Player &&
            NetState != null && Alive && FlightWire.HasWings(Body.BodyID) && !Mounted && !Flying &&
            !Frozen && !Paralyzed && Spell == null && Stam > 1 && Map != null && Map != Map.Internal;

        // An explicit takeoff distinguishes a flight-aware client from a legacy jump.
        public bool HandleFlightRequest(string request)
        {
            if (FlightWire.TryControl(request, out var input))
            {
                if (_flight != null)
                {
                    _flight.Input = input;
                    _flight.LastInput = Core.TickCount;
                }
                return true;
            }
            if (!FlightWire.IsTakeoff(request))
            {
                return false;
            }
            long now = Core.TickCount;
            if (_flight != null || _jumpInProgress || NetState == null)
            {
                return true;
            }
            if (!CanFlyForm || _nextJumpTime is long next && unchecked(now - next) < 0 ||
                !AllowJump(Direction) || Server.Movement.Movement.IsWetSupportAt(Map, Location))
            {
                SendJump(NetState, default);
                return true;
            }

            _nextJumpTime = unchecked(now + 500);
            var start = FlightPosition;
            var terrain = new MapSphereTerrain(Map);
            bool highFlight = request == FlightWire.HighTakeoff;
            int liftZ = Z + CreatureFlight.LiftHeight;
            if (Z > sbyte.MaxValue || liftZ > (highFlight ? FlightWire.Ceiling : FlightWire.LegacyCeiling) ||
                !CreatureFlight.Clear(terrain, start, new JumpPoint(start.X, start.Y, liftZ)))
            {
                SendJump(NetState, default);
                return true;
            }

            _flight = new FlightSession
            {
                Map = Map, Terrain = terrain, Motion = new CreatureFlight(start, (byte)FineFacing, highFlight),
                SafeGround = Location, Expected = Location, LastInput = now
            };
            var beat = TimeSpan.FromMilliseconds(FlightWire.TickMs);
#if ServUO
            _flight.Timer = Timer.DelayCall(beat, beat, TickFlight);
#else
            Timer.StartTimer(beat, beat, TickFlight, out _flight.Timer);
#endif
            DisruptiveAction();
            ProcessDelta();
            BroadcastFlight(_flight.Motion.Frame);
            return true;
        }

        private bool CanTouchDown(JumpPoint ground)
        {
            return ground.Z >= sbyte.MinValue && ground.Z <= sbyte.MaxValue &&
                Map.CanFit(ground.TileX, ground.TileY, ground.Z, CharacterJump.FootHeight, true,
                    ground.TileX != X || ground.TileY != Y, true) &&
                !Server.Movement.Movement.IsWetSupportAt(Map, new Point3D(ground.TileX, ground.TileY, ground.Z));
        }

        private void TickFlight()
        {
            var flight = _flight;
            if (flight == null)
            {
                return;
            }
            if (!CanFlyForm || flight.Map != Map || flight.Expected != Location)
            {
                EndFlight();
                return;
            }
            long age = unchecked(Core.TickCount - flight.LastInput);
            var input = age > 3000 ? FlightKeys.Land : age > 750 ? FlightKeys.None : flight.Input;
            var start = flight.Motion.Frame.Point;
            var frame = flight.Motion.Advance(input, flight.SupportZ);
            var point = frame.Point;
            if (frame.Flapping && frame.Speed == 0 && point.Z == start.Z)
            {
                // Planted anticipation beat. Do not run ground movement callbacks.
                BroadcastFlight(frame);
                return;
            }
            int floor = CreatureFlight.Floor(flight.Terrain, point, start.Z);
            bool landing = point.Z <= floor && (start.Z > floor || flight.Motion.Landing && start.Z == floor);
            if (landing)
            {
                point = new JumpPoint(point.X, point.Y, floor);
                if (!AllowsSubTileMovement)
                {
                    point = new JumpPoint(point.TileX * FineUnitsPerTile, point.TileY * FineUnitsPerTile, floor);
                }
            }
            if (!AllowJump((Direction)(frame.Facing >> 1)))
            {
                EndFlight();
                return;
            }
            if (point.Z < sbyte.MinValue || (landing ? !CanTouchDown(point) : point.Z <= floor) ||
                !CreatureFlight.Clear(flight.Terrain, start, point))
            {
                // A wall, an eave, water, or an occupied tile isn't a touchdown.
                // Try level travel over it, or climb in place against a wall.
                if (age > 3000)
                {
                    EndFlight();
                    return;
                }
                point = new JumpPoint(frame.Point.X, frame.Point.Y, start.Z);
                if (floor >= start.Z || !CreatureFlight.Clear(flight.Terrain, start, point))
                {
                    point = new JumpPoint(start.X, start.Y, Math.Max(start.Z, frame.Point.Z));
                    if (point.Z == start.Z || !CreatureFlight.Clear(flight.Terrain, start, point))
                    {
                        HoldFlight(flight, start);
                        return;
                    }
                    floor = CreatureFlight.Floor(flight.Terrain, point, start.Z);
                }
                frame = flight.Motion.Deflect(start, point);
                landing = false;
            }
            var destination = landing ? point : frame.WorldPoint;
            flight.PendingMove = new FlightFrame(destination, frame.Facing, 0, 0, 0, !landing, false);
            bool moved;
            try
            {
                moved = Move((Direction)(frame.Facing >> 1));
            }
            finally
            {
                flight.PendingMove = null;
            }
            if (_flight != flight)
            {
                return;
            }
            if (!moved && age <= 3000 && Map == flight.Map && Location == flight.Expected)
            {
                HoldFlight(flight, start);
                return;
            }
            if (!moved || Map != flight.Map || Location != new Point3D(destination.TileX, destination.TileY, destination.Z))
            {
                EndFlight();
                return;
            }
            flight.Expected = Location;
            if (landing)
            {
                EndFlight(false);
                return;
            }
            flight.SupportZ = null;
            // Save a reachable, supported position for logout, world saves and lost forms.
            var ground = new JumpPoint(X * FineUnitsPerTile, Y * FineUnitsPerTile, floor);
            bool near = point.Z - floor <= CreatureFlight.ApproachHeight;
            bool changed = X != flight.SafeGround.X || Y != flight.SafeGround.Y || floor != flight.SafeGround.Z;
            if ((near || changed) && CanTouchDown(ground))
            {
                if (near)
                {
                    flight.SupportZ = floor;
                }
                var location = new Point3D(X, Y, floor);
                if (changed && CreatureFlight.Clear(flight.Terrain, point, ground) &&
                    Region.CanMove(this, Direction, location, Location, Map))
                {
                    flight.SafeGround = location;
                }
            }
            BroadcastFlight(frame);
        }

        private void HoldFlight(FlightSession flight, JumpPoint start)
        {
            flight.SupportZ = null;
            BroadcastFlight(flight.Motion.Deflect(start, start));
        }

        private void EndFlight(bool recover = true)
        {
            var flight = _flight;
            if (flight == null)
            {
                return;
            }
            _flight = null;
#if ServUO
            flight.Timer?.Stop();
#else
            flight.Timer.Cancel();
#endif
            if (Deleted || Map == null || Map == Map.Internal)
            {
                return;
            }
            if (recover && Map == flight.Map && Location == flight.Expected)
            {
                SetLocation(flight.SafeGround, true);
            }
            BroadcastFlight(new FlightFrame(FlightPosition, (byte)FineFacing, 0, 0, 0, false, false));
            _nextJumpTime = unchecked(Core.TickCount + 350);
        }

        private void BroadcastFlight(FlightFrame frame)
        {
#if ServUO
            var packet = FlightWire.Encode(unchecked((uint)Serial.Value), frame);
#else
            var packet = FlightWire.Encode((uint)Serial, frame);
#endif
            var clients = Map.GetClientsInRange(Location);
            foreach (var state in clients)
            {
                if (state.Mobile?.CanSee(this) == true || state == NetState)
                {
#if ServUO
                    state.Send(new JumpPacket(packet));
#else
                    state.Send(packet);
#endif
                }
            }
#if ServUO
            clients.Free();
#endif
        }
    }
}
