using System;
using System.Collections.Generic;
using Server.Items;
using Server.Collections;
using Uohd.WorldModels;

namespace Server.Movement;

public struct ServerColumnSource : IColumnSource
{
    private readonly Map _map;
    private readonly Mobile _actor;
    private readonly List<Item>[] _items;
    private readonly List<Mobile>[] _mobiles;
    private readonly bool _flying;
    private readonly bool _staticOnly, _includeMultis;
    private int _slot;

    public ServerColumnSource(Map map, Mobile actor = null, List<Item>[] items = null,
        List<Mobile>[] mobiles = null, bool staticOnly = false, bool includeMultis = true)
        : this()
    {
        _map = map;
        _actor = actor;
        _items = items;
        _mobiles = mobiles;
        _flying = actor != null && actor.Flying;
        _staticOnly = staticOnly;
        _includeMultis = includeMultis;
        _slot = -1;
    }

    public bool TryGetColumn(int x, int y, out TileColumn column)
    {
        if (_map == null || _map == Map.Internal || (uint)x >= _map.Width || (uint)y >= _map.Height)
        {
            column = default;
            return false;
        }

        var land = _map.Tiles.GetLandTile(x, y);
        var flags = TileData.LandTable[land.ID & TileData.MaxLandValue].Flags;
        var bits = LandFlags.Available | LandFlags.HasLand;
        if (land.Ignored) { bits |= LandFlags.Ignored; }
        if ((flags & TileFlag.Wet) != 0) { bits |= LandFlags.Wet; }
        if ((flags & TileFlag.Impassable) != 0) { bits |= LandFlags.Impassable; }
        _map.GetAverageZ(x, y, out var low, out var average, out var top);
        column = new TileColumn(x, y, bits, land.ID, land.Z, low, average, top);

        // A live request visits start, forward and at most two sides. Nested clearance
        // scans borrow the same list with an independent cursor.
        if (_items != null)
        {
            var list = _items[++_slot];
            foreach (var item in _map.GetItemsAt(x, y))
            {
                if (Eligible(item)) { list.Add(item); }
            }
            if (_mobiles != null && _slot > 0)
            {
                var mobs = _mobiles[_slot - 1];
                foreach (var mob in _map.GetSector(x, y).Mobiles)
                {
                    if (mob != _actor && mob.X == x && mob.Y == y && mob.Alive && !mob.IsDeadBondedPet &&
                        !(mob.Hidden && mob.AccessLevel > AccessLevel.Player))
                    {
                        mobs.Add(mob);
                    }
                }
            }
        }
        return true;
    }

    private static bool Eligible(Item item) =>
        item.Parent == null && !(item is BaseMulti) && (uint)item.ItemID <= TileData.MaxItemValue &&
        (item.ItemData.Flags & (TileFlag.Surface | TileFlag.Impassable | TileFlag.Wet)) != 0;

    public static TileItemFlags Flags(int graphic, bool flying = false)
    {
        var data = TileData.ItemTable[graphic];
        var flags = data.Flags;
        var bits = TileItemFlags.None;
        if ((flags & TileFlag.Surface) != 0) { bits |= TileItemFlags.Surface; }
        if ((flags & TileFlag.Impassable) != 0) { bits |= TileItemFlags.Impassable; }
        if ((flags & TileFlag.Wet) != 0) { bits |= TileItemFlags.Wet; }
        if ((flags & TileFlag.Bridge) != 0) { bits |= TileItemFlags.Bridge; }
        if ((flags & TileFlag.Door) != 0) { bits |= TileItemFlags.Door; }
        if (flying && string.Equals(data.Name, "hover over", StringComparison.OrdinalIgnoreCase))
        {
            bits |= TileItemFlags.Hover;
        }
        return bits;
    }

    private bool VisitItem<T>(Item item, ColumnPass pass, ref T visitor) where T : struct, ITileVisitor
    {
        int id = item.ItemID & TileData.MaxItemValue;
        var flags = Flags(id, _flying);
        if (item.Visible) { flags |= TileItemFlags.Visible; }
        if (item.Movable) { flags |= TileItemFlags.Movable; }
        if (pass == ColumnPass.WetLanding && item.BlocksFit) { flags |= TileItemFlags.BlocksFit; }
        return visitor.Visit(new TileItemSample(TileItemKind.Item, id, item.Z, TileData.ItemTable[id].Height,
            flags, (sbyte)item.SubX, (sbyte)item.SubY));
    }

    public void Visit<T>(in TileColumn column, ColumnPass pass, ref T visitor) where T : struct, ITileVisitor
    {
        if (pass == ColumnPass.MobileBlocking)
        {
            var mobs = _mobiles[_slot - 1];
            for (int i = 0; i < mobs.Count; i++)
            {
                if (!visitor.Visit(new TileItemSample(TileItemKind.Mobile, 0, mobs[i].Z, 15, 0))) { return; }
            }
            return;
        }

        int x = column.X, y = column.Y;
        // Keep each ref struct cursor local. A support visitor can start a nested clearance scan.
        foreach (var tile in _map.Tiles.GetStaticTiles(x, y))
        {
            int id = tile.ID & TileData.MaxItemValue;
            if (!visitor.Visit(new TileItemSample(TileItemKind.Static, id, tile.Z, TileData.ItemTable[id].Height,
                    Flags(id, _flying))))
            {
                return;
            }
        }

        // Multi components participate in clearance even during the static bake.
        if (_includeMultis || pass == ColumnPass.Clearance)
        {
            foreach (var tile in _map.Tiles.GetMultiTiles(x, y))
            {
                int id = tile.ID & TileData.MaxItemValue;
                if (!visitor.Visit(new TileItemSample(TileItemKind.Multi, id, tile.Z, TileData.ItemTable[id].Height,
                        Flags(id, _flying))))
                {
                    return;
                }
            }
        }
        if (_staticOnly) { return; }

        if (_items != null)
        {
            var list = _items[_slot];
            for (int i = 0; i < list.Count; ++i)
            {
                if (!VisitItem(list[i], pass, ref visitor)) { return; }
            }
            return;
        }

        if (pass != ColumnPass.WetLanding)
        {
            foreach (var item in _map.GetItemsAt(x, y))
            {
                if (pass == ColumnPass.WaterSupport && (item is BaseMulti || (uint)item.ItemID > TileData.MaxItemValue))
                {
                    continue;
                }
                if (!VisitItem(item, pass, ref visitor)) { return; }
            }
            return;
        }

        var sector = _map.GetSector(x, y);
        foreach (var item in sector.Items)
        {
            if (item.AtWorldPoint(x, y) && !(item is BaseMulti) && (uint)item.ItemID <= TileData.MaxItemValue &&
                !VisitItem(item, pass, ref visitor)) { return; }
        }
        foreach (var mob in sector.Mobiles)
        {
            if (mob.X == x && mob.Y == y && (!mob.Hidden || mob.AccessLevel == AccessLevel.Player) &&
                !visitor.Visit(new TileItemSample(TileItemKind.Mobile, 0, mob.Z, 16, 0))) { return; }
        }
    }
}
