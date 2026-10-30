using System;
using Server.Items;

namespace Server.Enclosures
{
    // Structural lifecycle only. Gameplay and rendering consumers remain disconnected.
    public static class EnclosureEvents
    {
        public static event Action<Map, Point3D, BaseMulti, bool, bool> Changed;
        public static event Action<Map, Point3D, Item, bool> ItemChanged;
        public static Action<Map, int, int, Uohd.Enclosures.ColumnInput> ReadDoors;
        public static void NotifyItem(Map map, Point3D position, Item item, bool present)
        { var handler = ItemChanged; if (handler != null) { handler(map,position,item,present); } }
        public static void Notify(Map map, Point3D position, BaseMulti multi, bool present, bool definitionChanged)
        { var handler = Changed; if (handler != null) { handler(map, position, multi, present, definitionChanged); } }
    }
}
