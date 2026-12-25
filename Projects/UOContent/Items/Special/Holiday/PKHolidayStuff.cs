using ModernUO.Serialization;
using Server.Physics;

namespace Server.Items;

/// <summary>Rocks that roll when kicked. A dropped stack falls as a clump and breaks into rocks (PhysicsBodies).</summary>
[SerializationGenerator(0, false)]
public partial class Coal : Item, IPhysicsClump
{
    // Each rock is an item of its own once the stack breaks.
    public const int MaxDrop = 100;

    [Constructible]
    public Coal() : this(1)
    {
    }

    [Constructible]
    public Coal(int amount) : base(0x19b9)
    {
        Stackable = true;
        Amount = amount;
        LootType = LootType.Blessed;
        Hue = 0x965;
        PhysicsBodies.Register(this);
    }

    [AfterDeserialization]
    private void AfterDeserialization()
    {
        Stackable = true; // coal saved before it could stack
        PhysicsBodies.Register(this);
    }

    public override void OnAfterDelete()
    {
        base.OnAfterDelete();
        PhysicsBodies.Unregister(this);
    }

    public override int LabelNumber => 1041426;

    public override double DefaultWeight => 1.0;

    public int RestYaw { get; set; }

    public int MaxPieces => MaxDrop;

    public Item CreatePiece() => new Coal
    {
        Name = Name,
        Hue = Hue,
        ItemID = ItemID,
        LootType = LootType,
        Movable = Movable,
        Visible = Visible,
        Weight = Weight
    };

    public override bool OnDroppedToWorld(Mobile from, Point3D p)
    {
        if (Amount > MaxDrop)
        {
            from.SendMessage($"You can drop at most {MaxDrop} coal on the ground at once. Take a smaller pile.");
            return false;
        }

        return base.OnDroppedToWorld(from, p);
    }

    public override bool DropToWorld(Mobile from, Point3D p)
    {
        var inFlight = from.IsReleasingInFlight; // then it is falling already

        if (!base.DropToWorld(from, p))
        {
            return false;
        }

        if (!inFlight)
        {
            PhysicsBodies.Fall(this);
        }

        return true;
    }
}

[SerializationGenerator(0, false)]
public partial class BadCard : Item
{
    private static readonly int[] _cardHues = { 0x45, 0x27, 0x3d0 };

    [Constructible]
    public BadCard() : base(0x14ef)
    {
        Hue = _cardHues.RandomElement();
        Stackable = false;
        LootType = LootType.Blessed;
        Movable = true;
    }

    public override int LabelNumber => 1041428; // Maybe next year you will get a nicer gift.
}

[SerializationGenerator(0, false)]
public partial class Spam : Food
{
    [Constructible]
    public Spam() : base(0x1044)
    {
        Stackable = false;
        LootType = LootType.Blessed;
    }
}
