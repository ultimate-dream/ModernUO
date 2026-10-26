using System;
using ModernUO.Serialization;
using Uohd.Physics;

namespace Server.Items;

/// <summary>
///     Implemented by items that want to know who placed them with [add.
/// </summary>
public interface IPlacedByCommand
{
    void OnPlacedBy(Mobile from);
}

/// <summary>
///     uohd physics box (3D model 1): a heavy cube that slides when shoved and collides with other
///     bodies (see PhysicsItem). The client draws it rotated to its Facing, which is also its yaw at
///     rest; placed with [add cube it turns to face the placer.
/// </summary>
[SerializationGenerator(0)]
public partial class Cube : PhysicsItem, IPlacedByCommand
{
    public const ushort CubeModelID = 1;

    // 16 steps clockwise from north (Item.FineFacingCount).
    [SerializableField(0, allowFieldChange: nameof(CoerceFacing), fieldChanged: nameof(OnFacingChanged))]
    [SerializedCommandProperty(AccessLevel.GameMaster)]
    private int _facing;

    // "block" art: the cube's backpack icon and tiledata flags.
    [Constructible]
    public Cube() : base(0x126D) => Name = "cube";

    public override ushort ModelID => CubeModelID;

    public override byte FineFacing => (byte)_facing;

    public override BodyShape Shape => BodyShape.Box;

    protected override int RestYaw => SpherePhysics.YawOfFineFacing(_facing);

    public void OnPlacedBy(Mobile from) => FaceToward(from);

    private bool CoerceFacing(ref int value)
    {
        value = (value % FineFacingCount + FineFacingCount) % FineFacingCount;
        return true;
    }

    private void OnFacingChanged(int oldValue, int newValue)
    {
        ResetPhysics();
        Delta(ItemDelta.Update);
    }

    /// <summary>
    ///     Turns to face <paramref name="m" />, using fine (sub-tile) positions so a mobile standing
    ///     on the same tile still gets a meaningful direction.
    /// </summary>
    public void FaceToward(Mobile m)
    {
        if (m == null || m.Map != Map)
        {
            return;
        }

        var dx = (m.X - X) * Mobile.FineUnitsPerTile + (m.SubX - (PackedSubPosition >> 4));
        var dy = (m.Y - Y) * Mobile.FineUnitsPerTile + (m.SubY - (PackedSubPosition & 0x0F));

        if (dx == 0 && dy == 0)
        {
            // Same spot: face the way the mobile faces (both use 16 steps clockwise from north).
            Facing = m.FineFacing;
            return;
        }

        // Angle clockwise from north (-Y), matching UO's direction order (North, Right, East, ...).
        var angle = Math.Atan2(dx, -dy);

        if (angle < 0)
        {
            angle += 2 * Math.PI;
        }

        Facing = (int)Math.Round(angle / (2 * Math.PI) * FineFacingCount) % FineFacingCount;
    }
}
