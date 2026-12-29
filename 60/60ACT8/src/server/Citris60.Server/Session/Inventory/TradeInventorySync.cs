namespace Citris60.Server;

/// <summary>
/// 商业与物品流转后的背包增量同步及交易结果读取
/// （1:1 对应 C++ session/trade_inventory_sync.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    internal bool readTradeResults(IReadOnlyList<CharacterItem> delivered, List<CharacterItem> result)
    {
        if (delivered is null || result is null)
            return false;

        List<CharacterItem> inventory = services.Characters.ListItems(character.selectedCharacter.CharacterId);
        var finalRows = new SortedDictionary<(byte Space, uint SlotIndex), CharacterItem>();

        for (int i = 0; i < delivered.Count; i++)
        {
            CharacterItem item = delivered[i];
            CharacterItem? found = null;
            for (int j = 0; j < inventory.Count; j++)
            {
                CharacterItem stored = inventory[j];
                if (stored.Space == item.Space &&
                    stored.SlotIndex == item.SlotIndex &&
                    stored.ItemKey == item.ItemKey)
                {
                    found = stored;
                    break;
                }
            }

            if (found is null)
                return false;

            finalRows[(found.Space, found.SlotIndex)] = found;
        }

        if (finalRows.Count == 0 || finalRows.Count > byte.MaxValue)
            return false;

        result.Clear();
        foreach (var row in finalRows)
            result.Add(row.Value);

        return true;
    }

    internal bool syncTradeInventory(IReadOnlyList<CharacterItem> affected, uint gold)
    {
        List<CharacterItem> inventory = services.Characters.ListItems(character.selectedCharacter.CharacterId);
        var changes = new SortedDictionary<(byte Space, uint SlotIndex), CharacterItem>();

        if (affected is not null)
        {
            for (int i = 0; i < affected.Count; i++)
            {
                CharacterItem item = affected[i];
                CharacterItem empty = item.Clone();
                empty.ItemKey = uint.MaxValue;
                empty.ItemCount = 0;
                empty.CreatureUid = 0;
                changes[(item.Space, item.SlotIndex)] = empty;
            }
        }

        for (int i = 0; i < inventory.Count; i++)
        {
            CharacterItem row = inventory[i];
            var key = (row.Space, row.SlotIndex);
            if (changes.ContainsKey(key))
                changes[key] = row;
        }

        changes[(0, 0)] = new CharacterItem
        {
            Space = 0,
            SlotIndex = 0,
            ItemKey = 0,
            ItemCount = gold,
        };
        character.selectedCharacter.Gold = gold;

        // Citris notification 14 无法在已占用槽位直接替换任意物品大类。
        // 当复用同一槽位且物品 ID 发生变化时，先下发空槽位清除旧实例；普通数量/属性变更保留原对象。
        var replacements = new SortedDictionary<(byte Space, uint SlotIndex), CharacterItem>();
        if (affected is not null)
        {
            for (int i = 0; i < affected.Count; i++)
            {
                CharacterItem before = affected[i];
                var key = (before.Space, before.SlotIndex);
                if (before.ItemKey == 0 ||
                    before.ItemKey == uint.MaxValue ||
                    !changes.TryGetValue(key, out CharacterItem? after) ||
                    after.ItemKey == uint.MaxValue ||
                    after.ItemKey == before.ItemKey ||
                    (before.Space == 0 && before.SlotIndex < 3))
                {
                    continue;
                }

                replacements[key] = new CharacterItem
                {
                    Space = before.Space,
                    SlotIndex = before.SlotIndex,
                    ItemKey = uint.MaxValue,
                    ItemCount = 0,
                };
            }
        }

        var codec = new WireCodec(services.Config.Mode);
        ReadOnlySpan<byte> spaces = [0, 1, 3, 7];
        bool equippedChanged = false;
        foreach (byte space in spaces)
        {
            var cleared = new List<CharacterItem>();
            foreach (var row in replacements)
            {
                if (row.Key.Space == space)
                    cleared.Add(row.Value);
            }

            if (cleared.Count > 0)
            {
                var clearFrame = new WireFrame
                {
                    Type = 0,
                    ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
                    Body = InventoryPackets.BuildInventorySync(space, cleared),
                };
                byte[] clearBytes = codec.EncodeServer(clearFrame);
                if (!TcpServer.SendAll(client, clearBytes))
                    return false;
            }

            var rows = new List<CharacterItem>();
            foreach (var row in changes)
            {
                if (row.Key.Space == space)
                    rows.Add(row.Value);
            }

            if (rows.Count == 0)
                continue;

            if (space == 3)
                equippedChanged = true;

            var frame = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
                Body = InventoryPackets.BuildInventorySync(space, rows),
            };
            byte[] bytes = codec.EncodeServer(frame);
            if (!TcpServer.SendAll(client, bytes))
                return false;
        }

        if (equippedChanged)
        {
            refreshTownPresence(true);
            if (!sendUpdatedStats())
                return false;
        }

        return true;
    }
}
