using Uohd.Movement;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Server.Mobiles;

namespace Server.Movement;

public class MovementImpl : IMovementImpl
{
    private static Point3D _goal;

    public static void Configure()
    {
        Movement.Impl = new MovementImpl();
    }

    private readonly List<Mobile>[] _mobPools = { new(), new(), new() };

    private readonly List<Item>[] _pools = { new(), new(), new(), new() };

    private MovementImpl()
    {
    }

    public static bool AlwaysIgnoreDoors { get; set; }
    public static bool IgnoreMovableImpassables { get; set; }

    public static Point3D Goal
    {
        get => _goal;
        set => _goal = value;
    }

    public bool CheckMovement(Mobile m, Map map, Point3D loc, Direction d, out int newZ)
    {
        if (map == null || map == Map.Internal)
        {
            newZ = 0;
            return false;
        }

        int x = loc.X, y = loc.Y;
        Movement.Offset(d, ref x, ref y);
        if ((uint)x >= map.Width || (uint)y >= map.Height)
        {
            newZ = 0;
            return false;
        }

        bool dead = !m.Alive || m.IsDeadBondedPet;
        bool ignoreDoors = AlwaysIgnoreDoors || dead || m.Body.BodyID == 0x3DB;
        bool checkMobs = m is BaseCreature creature && !creature.Controlled && (x != Goal.X || y != Goal.Y);
        var caps = new WalkerCapabilities(MoveProfile.ServerLive,
            cornerPolicy: m.Player && m.AccessLevel < AccessLevel.GameMaster ? CornerPolicy.BothSides : CornerPolicy.EitherSide,
            swimState: Movement.Swimming(m, map, loc),
            cantWalk: m.CantWalk, ignoreDoors: ignoreDoors, ignoreSpellFields: m is PlayerMobile,
            inFelucca: map == Map.Felucca, filterMovable: IgnoreMovableImpassables,
            checkMobiles: checkMobs, isFlying: m.Flying, isDeadOrGhost: dead,
            nativeSpecialMovement: m.Body == 826 && map == Map.TerMur,
            strictImpassableWetLand: true);
        var request = new MoveRequest(loc.X, loc.Y, loc.Z, m.Z, (int)d, fineTarget: Movement.CurrentTarget);
        var source = new ServerColumnSource(map, m, _pools, caps.CheckMobiles ? _mobPools : null);
        var footprints = new ServerFootprintSource();
        try
        {
            var result = TileMovementSolver.CheckMovement(ref source, ref footprints, request, caps);
            newZ = result.StandingZ;
            return result.Success;
        }
        finally
        {
            foreach (var list in _pools) { list.Clear(); }
            if (caps.CheckMobiles)
            {
                foreach (var list in _mobPools) { list.Clear(); }
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool CheckMovement(Mobile m, Direction d, out int newZ) => CheckMovement(m, m.Map, m.Location, d, out newZ);
}
