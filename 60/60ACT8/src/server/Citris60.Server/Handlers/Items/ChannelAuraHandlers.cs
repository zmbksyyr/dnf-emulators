namespace Citris60.Server;

/// <summary>
/// 幸运光环 [global effect] 道具（7451 成长 / 7452 财富 / 7453 成功，s158）的会话侧驱动：
/// 官方语义是「获得此物品后立即令当前频道获得光环 60 分钟」——客户端对这类道具右键不发任何协议，
/// 所以由服务端每 ~800ms 扫描主背包，发现 [global effect] 道具即自动消耗 1 个并触发/续期频道光环。
/// 这样无论从 GM、邮件、商城、售货机还是拾取获得，只要进了背包就会立即生效。
/// </summary>
public sealed partial class ServerSession
{
    internal bool tickChannelAura()
    {
        services.ExpireChannelAuras(channelId, UnixNow());

        if (!character.selectedCharacterValid || TickMs() < character.nextAuraSweep)
            return true;
        character.nextAuraSweep = TickMs() + 800UL;

        long charId = character.selectedCharacter.CharacterId;
        List<CharacterItem> items = services.Characters.ListItems(charId);
        for (int i = 0; i < items.Count; i++)
        {
            CharacterItem item = items[i];
            if (item.Space != 0 || item.SlotIndex < 3 || item.SlotIndex > 231 || item.ItemCount == 0)
                continue;
            if (!services.TryGetGlobalEffectInfo(item.ItemKey, out GlobalEffectInfo info))
                continue;

            uint count = item.ItemCount;
            if (!services.Characters.RemoveBagItems(charId, [item], [count]))
            {
                DnfLog.Warn("aura", $"consume global effect item failed character={charId} slot={item.SlotIndex} item={item.ItemKey} count={count}");
                continue;
            }

            services.ActivateChannelAura(channelId, info.Type, info.Value, info.DurationSec, character.selectedCharacter.Name);
            if (!sendBagSlotRefresh(0, (ushort)item.SlotIndex))
                return false;

            DnfLog.Info(
                "aura",
                $"consumed global effect item character={charId} slot={item.SlotIndex} item={item.ItemKey} count={count} " +
                $"type={info.Type} value={info.Value} duration={info.DurationSec}");
            break; // 每拍只触发一个，避免同拍多个广播挤在一起；下一拍继续扫描剩余光环
        }

        return true;
    }
}