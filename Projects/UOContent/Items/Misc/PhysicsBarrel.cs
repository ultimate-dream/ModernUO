using ModernUO.Serialization;
using Uohd.Physics;

namespace Server.Items;

/// <summary>
///     uohd physics barrel (3D model 3). It is placed, and comes out of a pack, standing on its end,
///     where it slides like a box; a running kick knocks it over, and lying down it rolls across its
///     axis like a cylinder, spinning when kicked off centre. See PhysicsItem.
/// </summary>
[SerializationGenerator(0)]
public partial class PhysicsBarrel : PhysicsItem
{
    public const ushort BarrelModelID = 3;

    // Barrel art: the backpack icon.
    [Constructible]
    public PhysicsBarrel() : base(0xE77) => Name = "barrel";

    public override ushort ModelID => BarrelModelID;

    public override BodyShape Shape => BodyShape.Barrel;
}
