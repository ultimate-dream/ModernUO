using ModernUO.Serialization;
using Uohd.Physics;

namespace Server.Items;

/// <summary>
///     uohd physics sphere (3D model 2): a ball that rolls when kicked, follows slopes, slows by
///     friction and bounces off walls, ledges and other bodies. See PhysicsItem.
/// </summary>
[SerializationGenerator(0)]
public partial class Sphere : PhysicsItem
{
    public const ushort SphereModelID = 2;

    // Crystal ball art: the backpack icon.
    [Constructible]
    public Sphere() : base(0xE2D) => Name = "sphere";

    public override ushort ModelID => SphereModelID;

    public override BodyShape Shape => BodyShape.Sphere;

    [AfterDeserialization]
    private void AfterDeserialization() => Movable = true;
}
