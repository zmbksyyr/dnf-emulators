namespace Citris60.Server;

/// <summary>
/// 附魔宝珠直接使用附魔装备处理器
/// （1:1 对应 C++ handlers/enchant.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    internal DispatchResult Handle_ENCHANT_BY_BEAD(WireFrame frame)
    {
        byte error = 17;
        uint card = 0;
        bool committed = false;
        var affected = new List<CharacterItem>();

        if (character.selectedCharacterValid &&
            character.characterLease is { IsActive: true } lease &&
            lease.CharacterId == character.selectedCharacter.CharacterId &&
            character.areaInitialized &&
            character.dungeon.activeDungeonId == 0 &&
            services.Pvf is not null &&
            EquipmentRules.ReadBeadEnchantRequest(frame.Body, out BeadEnchantRequest request))
        {
            List<CharacterItem> items = services.Characters.ListItems(character.selectedCharacter.CharacterId);
            CharacterItem? Find(byte space, ushort slot)
            {
                for (int i = 0; i < items.Count; i++)
                {
                    if (items[i].Space == space && items[i].SlotIndex == slot)
                        return items[i];
                }
                return null;
            }

            CharacterItem? bead = Find(0, request.BeadSlot);
            CharacterItem? equipment = Find(request.EquipmentSpace, request.EquipmentSlot);
            if (bead is not null && equipment is not null && equipment.ItemCount != 0)
            {
                ItemDefinition beadRule = services.ResolveItemDefinition(bead.ItemKey);
                ItemDefinition equipmentRule = services.ResolveItemDefinition(equipment.ItemKey);

                if (services.StackableList.TryGetValue(bead.ItemKey, out string? beadPath) &&
                    services.EquipmentList.TryGetValue(equipment.ItemKey, out string? equipmentPath) &&
                    beadRule.Stackable &&
                    !equipmentRule.Stackable &&
                    PvfScriptHelpers.FitsMainBagSlot(beadRule, request.BeadSlot) &&
                    EquipmentRules.ReadBeadCardId(services.Pvf.ReadText("stackable/" + beadPath), out card))
                {
                    EquipmentRule rule = EquipmentRules.ReadEquipmentRule(services.Pvf.ReadText("equipment/" + equipmentPath));
                    bool slotAllowed = request.EquipmentSpace == 0
                        ? (PvfScriptHelpers.FitsMainBagSlot(equipmentRule, request.EquipmentSlot) ||
                           request.EquipmentSlot is >= 3 and <= 8)
                        : (request.EquipmentSlot <= 22 && rule.Slot == request.EquipmentSlot);

                    if (slotAllowed && services.StackableList.TryGetValue(card, out string? cardPath) && rule.Valid)
                    {
                        if (!EquipmentRules.CardAllowsEquipment(services.Pvf.ReadText("stackable/" + cardPath), rule.Type))
                        {
                            error = 23;
                        }
                        else
                        {
                            committed = services.Characters.EnchantEquipment(
                                accountId,
                                character.selectedCharacter.CharacterId,
                                bead,
                                equipment,
                                card);
                            if (committed)
                            {
                                affected.Add(bead);
                                affected.Add(equipment);
                            }
                        }
                    }
                }
            }
        }
        else
        {
            request = default;
        }

        if (committed && !syncTradeInventory(affected, character.selectedCharacter.Gold))
            return DispatchResult.Disconnect;

        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = (ushort)ClientCommand.ENCHANT_BY_BEAD,
            Body = committed ? [1] : [0, error],
        };
        var codec = new WireCodec(services.Config.Mode);
        byte[] bytes = codec.EncodeServer(reply);

        DnfLog.Info(
            "server",
            $"Citris bead enchant character={character.selectedCharacter.CharacterId} beadSlot={request.BeadSlot} equipmentSlot={request.EquipmentSlot} card={card} committed={(committed ? 1u : 0u)} error={(committed ? (byte)0 : error)}");

        return TcpServer.SendAll(client, bytes) ? DispatchResult.Continue : DispatchResult.Disconnect;
    }
}
