// SPDX-License-Identifier: BSD-2-Clause
using System;
using Server.Network;
using Server.Physics;
using Uohd.Physics;

namespace Server
{
    public partial class Mobile
    {
        private bool _jumpInProgress;
        private long? _nextJumpTime;
        private CharacterJump _landingJump;
#if ServUO
        private Timer _jumpTimer;
#else
        private TimerExecutionToken _jumpTimer;
#endif

        private bool CanJump => !Deleted && Player && NetState != null && Alive && Body.IsHuman &&
            (!Mounted || OnJumpingMount) && !Flying && !Frozen && !Paralyzed && Spell == null && Stam > 1 &&
            Map != null && Map != Map.Internal && !Server.Movement.Movement.IsWetSupportAt(Map, Location);

        public bool LandingJumpIsWet => _landingJump.Moving && Map != null &&
            Server.Movement.Movement.TryGetWetSupportZ(Map, _landingJump.End.TileX, _landingJump.End.TileY, _landingJump.End.Z, out var wetZ) &&
            wetZ == _landingJump.End.Z;

        private bool OnJumpingMount
        {
            get
            {
                var mount = FindItemOnLayer(Layer.Mount);
                return mount != null && JumpWire.IsJumpingMount(mount.ItemID);
            }
        }

        protected virtual bool AllowJump(Direction direction) => true;

        public void RequestJump(bool moving, int targetX, int targetY)
        {
            var state = NetState;
            long now = Core.TickCount;
            if (state == null || _jumpInProgress || _flight != null)
            {
                return;
            }
            if (_nextJumpTime is long next && unchecked(now - next) < 0)
            {
                SendJump(state, default);
                return;
            }
            _nextJumpTime = unchecked(now + 200);

            bool mounted = Mounted;
            bool running = (Direction & Direction.Running) != 0;
            int reach = CharacterJump.TravelLimit(running, CharacterJump.MaxDownhillDrop, mounted) / FineUnitsPerTile;
            if (!CanJump || targetX < -1 ||
                targetX >= 0 && (Math.Abs(targetX - X) > reach || Math.Abs(targetY - Y) > reach))
            {
                SendJump(state, default);
                return;
            }

            int dx = 0, dy = 0;
            int facing = FineFacing;
            if (targetX >= 0)
            {
                dx = (targetX - X) * FineUnitsPerTile;
                dy = (targetY - Y) * FineUnitsPerTile;
                if (dx != 0 || dy != 0)
                {
                    facing = (int)GetDirectionFromDelta(dx, dy) * 2;
                }
            }
            var start = new JumpPoint(X * FineUnitsPerTile + SubX, Y * FineUnitsPerTile + SubY, Z);
            var map = Map;
            var terrain = new MapSphereTerrain(map);
            int movementBeatMs = ComputeMovementSpeed(Direction, false);
            CharacterJump jump;
            bool accepted = moving && targetX < 0
                ? TryPlanForwardJump(map, terrain, start, (byte)facing, movementBeatMs, mounted, running, out jump)
                : TryPlanLandableJump(map, terrain, start, dx, dy, (byte)facing, movementBeatMs, mounted, running, out jump);
            if (!accepted)
            {
                SendJump(state, default);
                return;
            }

            _jumpInProgress = true;
            _nextJumpTime = unchecked(now + jump.LandingMs + jump.PostLandingMs);
            DisruptiveAction();
            ProcessDelta();
            BroadcastJump(map, Location, jump);
            var landingDelay = TimeSpan.FromMilliseconds(jump.LandingMs);
#if ServUO
            _jumpTimer = Timer.DelayCall(landingDelay, () => CompleteJump(map, state, jump));
#else
            Timer.StartTimer(landingDelay, () => CompleteJump(map, state, jump), out _jumpTimer);
#endif
        }

        private bool TryPlanForwardJump(Map map, MapSphereTerrain terrain, JumpPoint start,
            byte facing, int movementBeatMs, bool mounted, bool running, out CharacterJump jump)
        {
            // Try farther landings first. The planner checks the actual drop at each candidate.
            for (int drop = CharacterJump.MaxDownhillDrop; drop > 0; drop--)
            {
                GetFineStepDelta(facing, CharacterJump.TravelLimit(running, drop, mounted), out int dx, out int dy);
                if (TryPlanLandableJump(map, terrain, start, dx, dy, facing, movementBeatMs, mounted, running, out jump))
                {
                    return true;
                }
            }

            int distance = CharacterJump.TravelLimit(running, mounted: mounted);
            int fallbackStep = mounted ? FineUnitsPerTile / 2 : FineUnitsPerTile;
            while (true)
            {
                GetFineStepDelta(facing, distance, out int dx, out int dy);
                if (TryPlanLandableJump(map, terrain, start, dx, dy, facing, movementBeatMs, mounted, running, out jump))
                {
                    return true;
                }
                if (distance == FineUnitsPerTile)
                {
                    return false;
                }
                distance = Math.Max(FineUnitsPerTile, distance - fallbackStep);
            }
        }

        private bool TryPlanLandableJump(Map map, MapSphereTerrain terrain, JumpPoint start, int dx, int dy,
            byte facing, int movementBeatMs, bool mounted, bool running, out CharacterJump jump)
        {
            if (!AllowsSubTileMovement)
            {
                // Round toward takeoff so the centered landing stays within the jump's reach.
                dx = dx / FineUnitsPerTile * FineUnitsPerTile;
                dy = dy / FineUnitsPerTile * FineUnitsPerTile;
            }

            var target = new JumpPoint(start.X + dx, start.Y + dy, start.Z);
            int? waterZ = null;
            if ((dx != 0 || dy != 0) &&
                Server.Movement.Movement.TryGetWetSupportZ(map, target.TileX, target.TileY, start.Z, out var wetZ))
            {
                waterZ = wetZ;
            }

            // A dry deck above the water is the first landing candidate.
            if (CharacterJump.TryPlan(terrain, start, target.X, target.Y, facing, out jump,
                    movementBeatMs: movementBeatMs, mounted: mounted, running: running) &&
                (!waterZ.HasValue || jump.End.Z > waterZ.Value) && CanLandJump(map, jump))
            {
                return true;
            }

            return !mounted && waterZ.HasValue &&
                CharacterJump.TryPlan(terrain, start, target.X, target.Y, facing, out jump,
                    waterZ, movementBeatMs, mounted, running) && CanLandJump(map, jump);
        }

        private bool CanLandJump(Map map, CharacterJump jump)
        {
            var end = jump.End;
            var direction = jump.Moving ? GetDirectionFromDelta(end.TileX - X, end.TileY - Y) : Direction;
            if (!AllowJump(direction))
            {
                return false;
            }
            var wetLanding = IsWetLanding(map, jump);
            if (wetLanding && Mounted)
            {
                return false;
            }
            var fits = wetLanding
                ? Server.Movement.Movement.CanFitWetLanding(map, end.TileX, end.TileY, end.Z, jump.BodyHeight)
                : map.CanFit(end.TileX, end.TileY, end.Z, jump.BodyHeight, true, true, true);
            return !jump.Moving || (fits &&
                Region.CanMove(this, direction, new Point3D(end.TileX, end.TileY, end.Z), Location, map));
        }

        private static bool IsWetLanding(Map map, CharacterJump jump) =>
            jump.Moving && Server.Movement.Movement.TryGetWetSupportZ(map, jump.End.TileX, jump.End.TileY, jump.End.Z, out var wetZ) &&
            wetZ == jump.End.Z;

        private void CompleteJump(Map map, NetState state, CharacterJump jump)
        {
            var start = jump.Start;
            var launch = new Point3D(start.TileX, start.TileY, start.Z);
            try
            {
                if (CanJump && Mounted == jump.Mounted && Map == map && NetState == state && Location == launch &&
                    SubX == start.SubX && SubY == start.SubY)
                {
                    if (!jump.Moving)
                    {
                        return;
                    }
                    // The landing uses the normal Move path for movement events, region and
                    // item hooks. Its sweep was already checked at launch and is rechecked here.
                    var wetLanding = IsWetLanding(map, jump);
                    if (CanLandJump(map, jump) && SpherePhysics.ClearJump(jump, new MapSphereTerrain(map), wetLanding: wetLanding))
                    {
                        _landingJump = jump;
                        var run = Direction & Direction.Running;
                        // Normal movement applies fall damage from the current location to the destination.
                        if (Move((Direction)(jump.Facing >> 1) | run))
                        {
#if ServUO
                            state.Sequence = 0;
                            ClearFastwalkStack();
                            if (state.StygianAbyss)
                            {
                                state.Send(new MobileUpdate(this));
                            }
                            else
                            {
                                state.Send(new MobileUpdateOld(this));
                            }
#else
                            state.ResetMovementState();
                            state.SendMobileUpdate(this);
#endif
                            return;
                        }
                    }
                }
                BroadcastJump(map, launch, default);
                if (Map != map && NetState == state)
                {
                    SendJump(state, default);
                }
            }
            finally
            {
                _landingJump = default;
                _jumpInProgress = false;
                _jumpTimer = default;
            }
        }

        private void CancelJumpTimer()
        {
#if ServUO
            _jumpTimer?.Stop();
#else
            _jumpTimer.Cancel();
#endif
            _jumpTimer = default;
        }

        private void BroadcastJump(Map map, Point3D location, CharacterJump jump)
        {
            var clients = map.GetClientsInRange(location);
            foreach (var state in clients)
            {
                if (state.Mobile?.CanSee(this) == true || state == NetState)
                {
                    SendJump(state, jump);
                }
            }
#if ServUO
            clients.Free();
#endif
        }

        private void SendJump(NetState state, CharacterJump jump)
        {
#if ServUO
            state.Send(new JumpPacket(JumpWire.Play(unchecked((uint)Serial.Value), jump)));
#else
            state.Send(JumpWire.Play((uint)Serial, jump));
#endif
        }

#if ServUO
        private sealed class JumpPacket : Packet
        {
            public JumpPacket(byte[] bytes) : base(0xBF)
            {
                EnsureCapacity(bytes.Length);
                m_Stream.Write(bytes, 3, bytes.Length - 3);
            }
        }
#endif
    }
}
