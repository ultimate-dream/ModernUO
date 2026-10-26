using System;
using System.Collections.Generic;
using Server.Collections;
using Server.Network;
using Server.Physics;
using Uohd.Physics;

namespace Server.Items;

/// <summary>
///     uohd physics body: an item the client draws as a 3D model, simulated by the shared physics
///     core (shared/physics/SpherePhysics.cs). The server is authoritative; clients run the same
///     simulation and are corrected by 0xFE snapshots. Mobiles stepping into a body kick it (harder
///     when running), bodies collide with each other, and an item picked up and dropped again
///     restarts at rest where it lands.
///     The simulation state is transient: this class serializes nothing, so subclasses keep their
///     own save formats, and after a restart bodies rest where they were saved.
/// </summary>
public abstract class PhysicsItem : Item
{
    // Authoritative snapshot cadence while moving, besides kicks, impacts and coming to rest.
    private const int SnapshotTicks = 20;

    // Bodies within this many tiles of a moving one take part in its collisions.
    private const int CollisionRange = 2;

    private static readonly List<PhysicsItem> _active = new();
    private static readonly List<PhysicsItem> _group = new();
    private static readonly Dictionary<Map, MapSphereTerrain> _terrains = new();
    private static TimerExecutionToken _timerToken;
    private static bool _initialized;

    private static BodyState[] _bodies = new BodyState[16];
    private static bool[] _notify = new bool[16];

    private BodyState _state;
    private bool _hasState;
    private int _ticksSinceSnapshot;

    // Where the simulation last put the item; anything else moving it resets the simulation.
    private Point3D _stateLocation;
    private Map _stateMap;
    private byte _stateSub;

    protected PhysicsItem(int itemID) : base(itemID) => Movable = true;

    protected PhysicsItem(Serial serial) : base(serial)
    {
    }

    public abstract BodyShape Shape { get; }

    /// <summary>Yaw a body starts with when placed or dropped (binary angle).</summary>
    protected virtual int RestYaw => 0;

    /// <summary>The simulated state, as clients receive it (only meaningful in the world).</summary>
    public BodyState PhysicsState
    {
        get
        {
            if (InWorld(this))
            {
                EnsureState();
            }

            return _state;
        }
    }

    public static void Initialize()
    {
        if (!_initialized)
        {
            _initialized = true;
            Mobile.FineMoved += OnFineMoved;
        }
    }

    private static MapSphereTerrain GetTerrain(Map map)
    {
        if (!_terrains.TryGetValue(map, out var terrain))
        {
            _terrains[map] = terrain = new MapSphereTerrain(map);
        }

        return terrain;
    }

    private static bool InWorld(Item item) =>
        !item.Deleted && item.Parent == null && item.Map != null && item.Map != Map.Internal;

    private static void OnFineMoved(Mobile m)
    {
        var map = m.Map;

        if (map == null || map == Map.Internal)
        {
            return;
        }

        using var bodies = PooledRefList<PhysicsItem>.Create();

        foreach (var body in map.GetItemsInRange<PhysicsItem>(m.Location, CollisionRange))
        {
            bodies.Add(body);
        }

        // A uohd mobile steps the way it faces.
        var yaw = SpherePhysics.YawOfFineFacing(m.FineFacing);
        var running = (m.Direction & Direction.Running) != 0;

        SpherePhysics.MobilePosition(m.X, m.Y, m.SubX, m.SubY, m.Z, out var mx, out var my, out var mz);

        for (var i = 0; i < bodies.Count; i++)
        {
            bodies[i].OnContact(mx, my, mz, SpherePhysics.Cos(yaw), SpherePhysics.Sin(yaw), running);
        }
    }

    private void OnContact(long mx, long my, long mz, long moveX, long moveY, bool running)
    {
        if (!InWorld(this))
        {
            return;
        }

        EnsureState();

        if (SpherePhysics.TryKick(ref _state, mx, my, mz, moveX, moveY, running))
        {
            Wake();
            SendState();
        }
    }

    /// <summary>Discards the simulation state; it restarts at rest on next use (and is re-sent).</summary>
    protected void ResetPhysics() => _hasState = false;

    // (Re)starts the simulation at rest wherever the item is, unless the simulation put it there.
    private void EnsureState()
    {
        if (_hasState && Location == _stateLocation && Map == _stateMap && PackedSubPosition == _stateSub)
        {
            return;
        }

        var sub = PackedSubPosition;

        _state = SpherePhysics.Rest(
            GetTerrain(Map),
            Shape,
            SpherePhysics.FromTile(X, sub >> 4),
            SpherePhysics.FromTile(Y, sub & 0x0F),
            SpherePhysics.ZToQ16(Z),
            RestYaw
        );

        _hasState = true;
        _stateLocation = Location;
        _stateMap = Map;
        _stateSub = sub;
    }

    private void Wake()
    {
        if (_state.Asleep || _active.Contains(this))
        {
            return;
        }

        _active.Add(this);

        if (!_timerToken.Running)
        {
            var interval = TimeSpan.FromMilliseconds(SpherePhysics.TickMs);
            Timer.StartTimer(interval, interval, TickAll, out _timerToken);
        }
    }

    private static void TickAll()
    {
        _active.RemoveAll(b => !InWorld(b));

        // Each moving body and every body near it, in serial order so the client (which steps the
        // bodies it knows in the same order) resolves collisions the same way.
        _group.Clear();

        for (var i = 0; i < _active.Count; i++)
        {
            var body = _active[i];

            if (!_group.Contains(body))
            {
                _group.Add(body);
            }

            foreach (var near in body.Map.GetItemsInRange<PhysicsItem>(body.Location, CollisionRange))
            {
                if (InWorld(near) && !_group.Contains(near))
                {
                    _group.Add(near);
                }
            }
        }

        _group.Sort((a, b) => a.Serial.CompareTo(b.Serial));

        using var maps = PooledRefList<Map>.Create();

        for (var i = 0; i < _group.Count; i++)
        {
            if (!maps.Contains(_group[i].Map))
            {
                maps.Add(_group[i].Map);
            }
        }

        for (var i = 0; i < maps.Count; i++)
        {
            StepMap(maps[i]);
        }

        _group.Clear();
        _active.RemoveAll(b => b._state.Asleep);

        if (_active.Count == 0)
        {
            _timerToken.Cancel();
        }
    }

    private static void StepMap(Map map)
    {
        using var bodies = PooledRefList<PhysicsItem>.Create();

        for (var i = 0; i < _group.Count; i++)
        {
            var body = _group[i];

            if (body.Map == map)
            {
                body.EnsureState();
                bodies.Add(body);
            }
        }

        if (_bodies.Length < bodies.Count)
        {
            _bodies = new BodyState[bodies.Count * 2];
            _notify = new bool[bodies.Count * 2];
        }

        for (var i = 0; i < bodies.Count; i++)
        {
            _bodies[i] = bodies[i]._state;
        }

        SpherePhysics.StepWorld(_bodies, bodies.Count, GetTerrain(map), _notify);

        for (var i = 0; i < bodies.Count; i++)
        {
            var body = bodies[i];
            var wasAsleep = body._state.Asleep;

            body._state = _bodies[i];

            if (wasAsleep && body._state.Asleep)
            {
                continue;
            }

            body.SyncItem();

            if (wasAsleep)
            {
                body.Wake(); // knocked by another body
            }

            if (_notify[i] || body._state.Asleep || ++body._ticksSinceSnapshot >= SnapshotTicks)
            {
                body.SendState();
            }
        }
    }

    // Moves the item to the simulated position (tile, fine sub-position and height).
    private void SyncItem()
    {
        var subX = SpherePhysics.SubOf(_state.X);
        var subY = SpherePhysics.SubOf(_state.Y);
        var location = new Point3D(
            SpherePhysics.TileOf(_state.X),
            SpherePhysics.TileOf(_state.Y),
            SpherePhysics.Q16ToZ(_state.Z)
        );
        var sub = (byte)((subX << 4) | subY);

        // Record first: moving the item re-sends it (SendInfoTo), which checks this.
        _stateLocation = location;
        _stateMap = Map;
        _stateSub = sub;

        SetFineLocation(location, sub);
    }

    private void SendState()
    {
        _ticksSinceSnapshot = 0;

        foreach (var ns in Map.GetClientsInRange(Location))
        {
            if (ns.Mobile?.CanSee(this) == true)
            {
                ns.SendBodyState(Serial, _state);
            }
        }
    }

    public override void SendInfoTo(NetState ns, ReadOnlySpan<byte> world = default)
    {
        base.SendInfoTo(ns, world);

        if (InWorld(this))
        {
            EnsureState();
            ns.SendBodyState(Serial, _state);
        }
    }

    public override void OnAfterDelete()
    {
        base.OnAfterDelete();
        _active.Remove(this);
    }
}
