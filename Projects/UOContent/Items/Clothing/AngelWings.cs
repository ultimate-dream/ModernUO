using ModernUO.Serialization;
using Uohd.Physics;

namespace Server.Items;

[SerializationGenerator(0)]
public partial class AngelWings : Item, IFlightWings
{
    [Constructible]
    public AngelWings() : base(FlightWire.AngelWingGraphic)
    {
        Layer = Layer.Cloak;
        Weight = 3;
    }

    public override string DefaultName => "angel wings";

    public override void OnDoubleClick(Mobile from)
    {
        if (from.Backpack != null && IsChildOf(from.Backpack))
        {
            from.EquipItem(this);
        }
    }
}
