namespace Citris60.Server;

/// <summary>
/// 永久属性增长书、经验胶囊、遗忘河水滴洗点与复活币补充包处理器
/// （1:1 对应 C++ handlers/permanent_items.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    internal DispatchResult Handle_INCREASE_STATUS(WireFrame frame)
    {
        if (TryHandleSpecialIncreaseStatus(frame, out DispatchResult specialResult))
            return specialResult;

        byte[] raw = frame.Body;
        bool sized = (raw.Length == 2 || raw.Length == 16) &&
                     ItemScriptSectionHelpers.AllZero(raw.AsSpan(2));
        ushort slot = sized ? BinaryHelpers.RdU16(raw.AsSpan(0, 2)) : ushort.MaxValue;
        bool used = false;
        uint itemId = 0;
        uint experienceAwarded = 0;
        byte previousLevel = character.selectedCharacter.Level;
        var rule = new PermanentItemRule();

        if (sized &&
            character.selectedCharacterValid &&
            services.Pvf is not null &&
            !character.dungeon.dungeonLoadingPending &&
            !character.dungeon.characterDead)
        {
            List<CharacterItem> items = services.Characters.ListItems(character.selectedCharacter.CharacterId);
            for (int i = 0; i < items.Count; i++)
            {
                CharacterItem item = items[i];
                if (item.Space != 0 || item.SlotIndex != slot)
                    continue;

                itemId = item.ItemKey;
                if (!services.StackableList.TryGetValue(itemId, out string? stackPath))
                    break;

                rule = PermanentItemRules.ReadPermanentItemRule(itemId, services.Pvf.ReadText("stackable/" + stackPath));
                if (rule.Effect == 10)
                {
                    if (services.Characters.Get(accountId, character.selectedCharacter.Slot, out CharacterRecord current) &&
                        current.Level >= rule.MinimumLevel &&
                        services.ResetSkillSet(current, current.GrowType, out List<CharacterSkill> initial))
                    {
                        used = services.Characters.ResetCharacterSkills(
                            accountId,
                            current.CharacterId,
                            current.Job,
                            current.GrowType,
                            initial,
                            services.ExperienceThresholds,
                            item);
                    }
                }
                else
                {
                    used = services.Characters.ConsumePermanentItem(
                        accountId,
                        character.selectedCharacter.CharacterId,
                        slot,
                        itemId,
                        item.ItemCount,
                        rule,
                        services.ExperienceThresholds,
                        out experienceAwarded);
                }

                break;
            }
        }

        var body = new ByteBuffer(10);
        body.U8(used ? (byte)1 : (byte)0);
        if (used)
        {
            body.U16(slot);
            body.U8(rule.Effect);
            body.U32(rule.Effect == 1 ? experienceAwarded : rule.Amount);
            body.U16(0);
        }
        else
        {
            body.U8(19);
        }

        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = (ushort)ClientCommand.INCREASE_STATUS,
            Body = body.Raw(),
        };
        var codec = new WireCodec(services.Config.Mode);
        byte[] bytes = codec.EncodeServer(reply);

        DnfLog.Info(
            "server",
            $"Citris permanent item character={character.selectedCharacter.CharacterId} slot={slot} item={itemId} effect={rule.Effect} amount={rule.Amount} committed={(used ? 1u : 0u)}");

        if (!TcpServer.SendAll(client, bytes))
            return DispatchResult.Disconnect;

        if (used && !services.Characters.Get(accountId, character.selectedCharacter.Slot, character.selectedCharacter))
            return DispatchResult.Disconnect;

        if (used && rule.Effect == 1)
        {
            var progress = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.CITRIS_NOTIFICATION_37,
                Body = WorldAndPvpPackets.BuildProgressUpdate(character.selectedCharacter),
            };
            byte[] update = codec.EncodeServer(progress);
            if (!TcpServer.SendAll(client, update))
                return DispatchResult.Disconnect;

            if (previousLevel != 0 &&
                character.selectedCharacter.Level > previousLevel &&
                !recoverStaminaOnLevelUp())
            {
                return DispatchResult.Disconnect;
            }

            if (!sendUpdatedStats())
                return DispatchResult.Disconnect;

            var quests = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.ACCEPTABLE_QUEST_LIST,
                Body = WorldAndPvpPackets.BuildAcceptableQuests(character.selectedCharacter.Level, availableQuests()),
            };
            byte[] questBytes = codec.EncodeServer(quests);
            if (!TcpServer.SendAll(client, questBytes))
                return DispatchResult.Disconnect;
        }

        if (used && rule.IsRevivalCoin())
        {
            var balance = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
                Body = InventoryPackets.BuildInventorySync(0, [InventoryPackets.CharacterCurrencyItems(character.selectedCharacter)[1]]),
            };
            byte[] update = codec.EncodeServer(balance);
            if (!TcpServer.SendAll(client, update))
                return DispatchResult.Disconnect;
        }

        if (used && rule.Effect == 10)
        {
            var skills = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.CITRIS_NOTIFICATION_19,
                Body = WorldAndPvpPackets.BuildSkillInfo(character.selectedCharacter),
            };
            byte[] update = codec.EncodeServer(skills);
            if (!TcpServer.SendAll(client, update))
                return DispatchResult.Disconnect;
        }

        return DispatchResult.Continue;
    }
}
