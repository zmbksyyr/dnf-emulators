using System.Globalization;

namespace Citris60.Server;

/// <summary>
/// 宠物饱食度心跳推进、死亡与城镇复活同步、饲料投喂与副本宠物经验结算
/// （1:1 对应 C++ session/creature_runtime.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    internal bool sendCreatureLife(bool dead)
    {
        var body = new ByteBuffer(2);
        body.U16(character.selectedActorId);
        var notice = new WireFrame
        {
            Type = 0,
            ProtocolId = (ushort)(dead ? ServerNotification.CREATURE_DIE : ServerNotification.CREATURE_REVIVAL),
            Body = body.Raw(),
        };
        var codec = new WireCodec(services.Config.Mode);
        byte[] bytes = codec.EncodeServer(notice);
        if (!TcpServer.SendAll(client, bytes))
            return false;

        character.creatureDead = dead;
        return true;
    }

    internal bool tickCreature(bool force = false)
    {
        if (!character.selectedCharacterValid || !character.creatureCommon.Valid)
            return true;

        ulong now = TickMs();
        if (!force && character.creatureTick != 0 && now - character.creatureTick < 1000)
            return true;

        List<CharacterItem> items = services.Characters.ListItems(character.selectedCharacter.CharacterId);
        CharacterItem? pet = null;
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i].Space == 3 && items[i].SlotIndex == 19)
            {
                pet = items[i];
                break;
            }
        }

        uint uid = pet?.CreatureUid ?? 0;
        double stomach = 0;
        bool elapsed = uid != 0 && uid == character.activeCreatureUid && character.creatureTick != 0;

        if (elapsed && !services.Characters.UpdateCreatureStomach(
                accountId,
                character.selectedCharacter.CharacterId,
                uid,
                now - character.creatureTick,
                character.creatureConsuming,
                character.creatureCommon,
                out stomach))
        {
            return false;
        }

        if (character.creatureTick != 0)
        {
            for (int i = 0; i < items.Count; i++)
            {
                CharacterItem item = items[i];
                if (item.Space == 7 && item.SlotIndex < 140 && item.CreatureUid != 0)
                {
                    if (!services.Characters.UpdateCreatureStomach(
                            accountId,
                            character.selectedCharacter.CharacterId,
                            item.CreatureUid,
                            now - character.creatureTick,
                            consuming: false,
                            character.creatureCommon,
                            out _))
                    {
                        return false;
                    }
                }
            }
        }

        if (uid != character.activeCreatureUid)
        {
            character.creatureDead = false;
            character.lastSyncedCreatureStomach = uint.MaxValue;
        }

        if (elapsed && character.areaInitialized && character.creatureConsuming)
        {
            uint currentIntStomach = (uint)Math.Clamp(Math.Floor(stomach), 0.0, 255.0);
            if (currentIntStomach != character.lastSyncedCreatureStomach)
            {
                character.lastSyncedCreatureStomach = currentIntStomach;
                var stateBody = new ByteBuffer(8);
                stateBody.U32(uid);
                stateBody.U32(currentIntStomach);
                var stateNotice = new WireFrame
                {
                    Type = 0,
                    ProtocolId = (ushort)ServerNotification.CREATURE_STATE,
                    Body = stateBody.Raw(),
                };
                byte[] stateBytes = new WireCodec(services.Config.Mode).EncodeServer(stateNotice);
                if (!TcpServer.SendAll(client, stateBytes))
                    return false;
            }
        }

        if (elapsed &&
            character.areaInitialized &&
            character.creatureConsuming &&
            stomach < 1.0 &&
            !character.creatureDead &&
            !sendCreatureLife(true))
        {
            return false;
        }

        if (elapsed && character.creatureDead && character.dungeon.activeDungeonId == 0)
        {
            if (!services.Characters.ReviveCreatureInTown(
                    accountId,
                    character.selectedCharacter.CharacterId,
                    uid,
                    out stomach) ||
                !sendCreatureLife(false))
            {
                return false;
            }

            var body = new ByteBuffer(8);
            body.U32(uid);
            body.U32((uint)stomach);
            var notice = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.CREATURE_STATE,
                Body = body.Raw(),
            };
            var codec = new WireCodec(services.Config.Mode);
            byte[] bytes = codec.EncodeServer(notice);
            if (!TcpServer.SendAll(client, bytes))
                return false;
        }

        character.creatureTick = now;
        character.activeCreatureUid = uid;
        character.creatureConsuming = character.dungeon.activeDungeonId != 0;
        return true;
    }

    internal bool consumeCreatureFeed(ushort slot, out uint itemId, out uint uid, out double stomach)
    {
        itemId = 0;
        uid = 0;
        stomach = 0;

        if (!character.selectedCharacterValid ||
            services.Pvf is null ||
            slot < 189 ||
            slot > 237 ||
            !tickCreature(true))
        {
            return false;
        }

        List<CharacterItem> items = services.Characters.ListItems(character.selectedCharacter.CharacterId);
        CharacterItem? feed = null;
        CharacterItem? pet = null;
        for (int i = 0; i < items.Count; i++)
        {
            CharacterItem row = items[i];
            if (feed is null && row.Space == 7 && row.SlotIndex == slot)
                feed = row;
            if (pet is null && row.Space == 3 && row.SlotIndex == 19)
                pet = row;
        }

        if (feed is null || pet is null || pet.CreatureUid == 0)
            return false;

        if (!services.StackableList.TryGetValue(feed.ItemKey, out string? path))
            return false;

        CreatureFeedRule rule = CreatureRules.ReadCreatureFeedRule(services.Pvf.ReadText("stackable/" + path));
        itemId = feed.ItemKey;
        uid = pet.CreatureUid;

        return services.Characters.FeedCreature(
            accountId,
            character.selectedCharacter.CharacterId,
            uid,
            feed,
            rule,
            (byte)character.creatureCommon.Maximum,
            out stomach);
    }

    internal bool awardCreatureExperience()
    {
        uint baseExp = character.dungeon.pendingCreatureExperience;
        if (baseExp == 0)
            return true;

        if (!tickCreature(true))
            return false;

        List<CharacterItem> items = services.Characters.ListItems(character.selectedCharacter.CharacterId);
        CharacterItem? pet = null;
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i].Space == 3 && items[i].SlotIndex == 19)
            {
                pet = items[i];
                break;
            }
        }

        if (pet is null || pet.CreatureUid == 0)
        {
            character.dungeon.pendingCreatureExperience = 0;
            return true;
        }

        if (services.Pvf is null || !services.EquipmentList.TryGetValue(pet.ItemKey, out string? path))
            return false;

        string text = services.Pvf.ReadText("equipment/" + path);
        CreatureEquipmentRule equipment = CreatureRules.ReadCreatureEquipment(text);
        Dictionary<uint, string> species = PvfScriptHelpers.ParseItemList(services.Pvf.ReadText("creature/creature.lst"));
        if (!species.TryGetValue(equipment.Species, out string? script))
            return false;

        CreatureDefinition rule = CreatureRules.ReadCreatureDefinition(text, services.Pvf.ReadText("creature/" + script));
        if (!rule.Valid)
            return false;

        var pets = new List<CreatureRecord>();
        if (!services.Characters.ListCreatures(accountId, character.selectedCharacter.CharacterId, pets))
            return false;

        CreatureRecord? state = null;
        for (int i = 0; i < pets.Count; i++)
        {
            if (pets[i].Uid == pet.CreatureUid)
            {
                state = pets[i];
                break;
            }
        }

        if (state is null)
            return false;

        double bonus = 0;
        for (int i = 0; i < items.Count; i++)
        {
            CharacterItem item = items[i];
            if (item.Space != 3 ||
                item.SlotIndex < 20 ||
                item.SlotIndex > 22 ||
                (rule.ArtifactSlots & (1u << (int)(item.SlotIndex - 20))) == 0)
            {
                continue;
            }

            if (!services.EquipmentList.TryGetValue(item.ItemKey, out string? artifact))
                return false;

            string artifactText = services.Pvf.ReadText("equipment/" + artifact);
            if (EquipmentRules.ReadEquipmentRule(artifactText).CreatureMinimumLevel > state.Level)
                continue;

            List<string> fields = PvfScriptHelpers.ItemScriptTokens(artifactText);
            for (int f = 0; f + 1 < fields.Count; f++)
            {
                if (fields[f] == "[creature experience amount rate]")
                {
                    if (!double.TryParse(
                            fields[f + 1],
                            NumberStyles.Float,
                            CultureInfo.InvariantCulture,
                            out double rate) ||
                        !double.IsFinite(rate) ||
                        rate < 0.0 ||
                        rate > 10000.0)
                    {
                        return false;
                    }

                    bonus += rate;
                }
            }
        }

        double amount = baseExp + Math.Truncate(baseExp * bonus / 100.0);
        if (amount > int.MaxValue)
            return false;

        if (!services.Characters.GainCreatureExperience(
                accountId,
                character.selectedCharacter.CharacterId,
                pet.CreatureUid,
                (uint)amount,
                (byte)rule.MaximumLevel,
                CreatureRules.ReadCreatureExperience(services.Pvf.ReadText("creature/exptable.tbl")),
                (curItemKey, curLv) => CreatureRules.ResolveEvolutionChain(
                    services.Pvf,
                    services.EquipmentList,
                    species,
                    curItemKey,
                    rule,
                    curLv,
                    ignoreEvolutionQuest: false),
                out CreatureRecord result,
                out byte evolvedSpecies))
        {
            return false;
        }

        character.dungeon.pendingCreatureExperience = 0;
        var body = new ByteBuffer(5);
        body.U8(result.Level);
        body.U32(result.Experience);
        var notice = new WireFrame
        {
            Type = 0,
            ProtocolId = (ushort)ServerNotification.CREATURE_EXPERIENCE,
            Body = body.Raw(),
        };
        var codec = new WireCodec(services.Config.Mode);
        byte[] bytes = codec.EncodeServer(notice);
        DnfLog.Info(
            "server",
            $"Citris creature experience uid={result.Uid} base={baseExp} bonus={bonus:F2} total={result.Experience} level={result.Level} evolvedSpecies={evolvedSpecies}");
        if (!TcpServer.SendAll(client, bytes))
            return false;

        if (evolvedSpecies != 0)
        {
            if (!syncCreatureInventory())
                return false;
            if (!sendCreatureEvolutionSync(evolvedSpecies))
                return false;
        }

        return true;
    }

    /// <summary>
    /// 宠物进化后向客户端同步穿戴栏槽位 19 (NOTI 14) 与进化特效/物种变更 (NOTI 106: u8 species + u16 actorId)，
    /// 在城镇中同步刷新外观缓存并广播同区域玩家（对应 ENUM_NOTIPACKET_EVOLUTE_CREATURE）。
    /// </summary>
    internal bool sendCreatureEvolutionSync(byte newSpecies)
    {
        if (newSpecies == 0 || !character.selectedCharacterValid)
            return true;

        List<CharacterItem> items = services.Characters.ListItems(character.selectedCharacter.CharacterId);
        CharacterItem? evolvedPet = null;
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i].Space == 3 && items[i].SlotIndex == 19 && items[i].CreatureUid != 0)
            {
                evolvedPet = items[i];
                break;
            }
        }

        var codec = new WireCodec(services.Config.Mode);
        if (evolvedPet is not null)
        {
            byte[] invBody = InventoryPackets.BuildInventorySync(3, [evolvedPet]);
            if (invBody.Length > 0)
            {
                var invNotice = new WireFrame
                {
                    Type = 0,
                    ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
                    Body = invBody,
                };
                if (!TcpServer.SendAll(client, codec.EncodeServer(invNotice)))
                    return false;
            }
        }

        var evoBody = new ByteBuffer(3);
        evoBody.U8(newSpecies);
        evoBody.U16(character.selectedActorId);
        var evoNotice = new WireFrame
        {
            Type = 0,
            ProtocolId = (ushort)ServerNotification.CREATURE_EVOLUTION,
            Body = evoBody.Raw(),
        };
        if (!TcpServer.SendAll(client, codec.EncodeServer(evoNotice)))
            return false;

        if (character.dungeon.activeDungeonId == 0)
        {
            refreshTownPresence(false);
            services.Town.SendToArea(character.actorConnection, evoNotice);
        }

        DnfLog.Info(
            "server",
            $"Citris creature evolution character={character.selectedCharacter.CharacterId} item={evolvedPet?.ItemKey ?? 0} species={newSpecies}");
        return true;
    }
}
