using ModernUO.Serialization;
using Server.Physics;

namespace Server.Items;

/// <summary>
///     Festive wrapped boxes that tumble when kicked, knocked or let go of in flight (PhysicsBodies).
///     Clients know each by its graphic and hue (BodyWire.ShapeFor) and draw it as a 3D box.
/// </summary>
[SerializationGenerator(0)]
public abstract partial class PhysicsGift : Item, IPhysicsItem
{
    protected PhysicsGift(int itemID, int hue) : base(itemID)
    {
        Hue = hue;
        Weight = 1.0;
        PhysicsBodies.Register(this);
    }

    [AfterDeserialization]
    private void AfterDeserialization() => PhysicsBodies.Register(this);

    public override void OnAfterDelete()
    {
        base.OnAfterDelete();
        PhysicsBodies.Unregister(this);
    }

    public override string DefaultName => "a festive gift box";

    public int RestYaw { get; set; }
}

[SerializationGenerator(0)]
public partial class PhysicsGiftCube : PhysicsGift
{
    [Constructible]
    public PhysicsGiftCube() : base(0x46A2, 0x21)
    {
    }
}

[SerializationGenerator(0)]
public partial class PhysicsGiftLong : PhysicsGift
{
    [Constructible]
    public PhysicsGiftLong() : base(0x46A5, 0x48F)
    {
    }

    public override string DefaultName => "a long festive gift box";
}

[SerializationGenerator(0)]
public partial class PhysicsGiftTall : PhysicsGift
{
    [Constructible]
    public PhysicsGiftTall() : base(0x46A6, 0x53)
    {
    }

    public override string DefaultName => "a tall festive gift box";
}
