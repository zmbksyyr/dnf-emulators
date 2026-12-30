using System.Text;

namespace Citris60.Server;

/// <summary>
/// GM 模式激活同步、DEBUG_COMMAND（含 career 转职/觉醒整套技能重建）、GM 房间清怪/必成效果与在线玩家查询/踢下线处理器
/// （1:1 对应 C++ handlers/gm.cpp、handlers/gm_actions.cpp 与 handlers/player_interaction.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    internal bool syncGmMode()
    {
        if (!character.selectedCharacterValid ||
            (!character.townEntryInitialized &&
             (character.dungeon.activeDungeonId == 0 || character.dungeon.dungeonLoadingPending)))
        {
            return true;
        }

        bool enabled = services.Characters.GmEnabled(accountId);
        if (character.gmModeActive)
            return enabled;
        if (!enabled)
            return true;

        // 默认不向客户端主动下发 DEBUG_COMMAND [1, 0]，防止触发客户端内置开发者调试态导致进图三速暴走失控；
        // 服务端聊天框 // 指令与 27002 控制口直接按账号 gm_enabled 鉴权。如需开启客户端原生 GM 快捷键可在 server.ini 设置 [gameplay] client_gm_mode=1。
        if (!services.Config.ClientGmMode)
            return true;

        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = (ushort)ClientCommand.DEBUG_COMMAND,
            Body = [1, 0],
        };
        byte[] bytes = new WireCodec(services.Config.Mode).EncodeServer(reply);
        character.gmModeActive = TcpServer.SendAll(client, bytes);
        DnfLog.Info(
            "server",
            $"Citris GM activation account={accountId} character={character.selectedCharacter.CharacterId} sent={(character.gmModeActive ? 1u : 0u)}");
        return character.gmModeActive &&
               (character.selectedCharacter.Stamina == 100 || syncStamina(false));
    }

    internal DispatchResult Handle_DEBUG_COMMAND(WireFrame frame)
    {
        byte[] raw = frame.Body;
        if (raw.Length == 0 || !character.selectedCharacterValid)
            return DispatchResult.Continue;

        byte command = raw[0];
        if (command is 12 or 23)
            return Handle_GM_PLAYER(frame);

        // 区分 DNF.exe 原生 2 字节 //pvprank (cmd=8, len=2 或 16 字节对齐) 与启动器 3 字节 //career (cmd=8, len=3)
        bool isCareerCommand = command == 8 && raw.Length == 3;
        bool isNativeSingleItem = command == 6 && (raw.Length == 5 || (raw.Length == 16 && ItemScriptSectionHelpers.AllZero(raw.AsSpan(5))));

        int length = command switch
        {
            0 or 1 or 2 or 4 or 9 or 10 or 11 or 16 or 18 or 29 or 30 => 1,
            7 => 2,
            8 => isCareerCommand ? 3 : 2,
            3 or 5 => 3,
            6 => isNativeSingleItem ? 5 : 9,
            14 or 15 or 19 or 20 or 24 or 27 => 5,
            17 => 7,
            _ => 0,
        };

        bool valid = length != 0 &&
                     (raw.Length == length || raw.Length == 16) &&
                     ItemScriptSectionHelpers.AllZero(raw.AsSpan(length));

        bool success = false;
        uint key = 0;
        uint count = 0;
        uint slot = 0;
        byte space = 0;
        var delivered = new List<CharacterItem>();
        var gmGuildMembers = new List<long>();
        CreatureRecord? updatedCreature = null;
        byte evolvedCreatureSpecies = 0;
        string? customMessage = null;
        // s221 GM 等级指令（//levelto、//level up|down、//up|//down）：记录改级前的角色快照与联动结果，供发包与聊天回显使用
        CharacterRecord? gmLevelBefore = null;
        bool gmLevelRespec = false;
        bool gmLevelCareerChanged = false;
        bool gmLevelExpertCleared = false;
        bool gmExpertSkillsChanged = false;
        // s233：降级自动卸下的穿戴物（装备/称号/装扮/宠物）与因目标容器已满未能卸下的件数
        List<UnequipGearMove> gmLevelUnequipped = [];
        int gmLevelUnequipSkipped = 0;

        if (valid && services.Characters.GmEnabled(accountId))
        {
            if (command == 0)
            {
                success = true;
                character.gmModeActive = true;
            }
            else if (command is 1 or 2 or 7)
            {
                if (services.Characters.Get(accountId, character.selectedCharacter.Slot, out CharacterRecord current))
                {
                    int target = command == 7 ? raw[1] : current.Level + (command == 1 ? 1 : -1);
                    if (target is > 0 and <= byte.MaxValue)
                    {
                        if (target == current.Level)
                        {
                            gmLevelBefore = current;
                            success = true;
                            customMessage = $"GM 等级调整：已是 {current.Level} 级，未变化";
                        }
                        else if (gmApplyLevel(current, (byte)target, out gmLevelRespec, out gmLevelCareerChanged, out gmLevelExpertCleared, out gmLevelUnequipped, out gmLevelUnequipSkipped))
                        {
                            gmLevelBefore = current;
                            success = true;
                        }
                    }
                }
            }
            else if (command is 3 or 4 or 5 && services.Pvf is not null)
            {
                if (services.Characters.Get(accountId, character.selectedCharacter.Slot, out CharacterRecord current))
                {
                    if (command is 3 or 4)
                    {
                        byte target = command == 3 ? raw[2] : current.GrowType;
                        if ((command == 4 || raw[1] == 1) &&
                            target <= 4 &&
                            services.ResetSkillSet(current, target, out List<CharacterSkill> initial))
                        {
                            success = services.Characters.ResetCharacterSkills(
                                accountId,
                                current.CharacterId,
                                current.Job,
                                current.GrowType,
                                initial,
                                services.ExperienceThresholds,
                                null,
                                target);
                        }
                    }
                    else if (current.Job < CharacterGrowthAndSkillRules.SkillListPaths.Length)
                    {
                        if (PvfScriptHelpers.FindListPath(
                                services.Pvf.ReadText("skill/" + CharacterGrowthAndSkillRules.SkillListPaths[current.Job]),
                                raw[1],
                                out string path) &&
                            CharacterGrowthAndSkillRules.PrepareGmSkill(
                                services.Pvf.ReadText("skill/" + PvfScriptHelpers.LowerPath(path)),
                                current,
                                0,
                                raw[1],
                                raw[2],
                                out CharacterSkill skill))
                        {
                            success = services.Characters.SetGmSkill(accountId, current.CharacterId, current, skill);
                        }
                    }
                }
            }
            // career GROW AWAKEN（3字节）：转职/觉醒一次到位；pvprank RANK（2字节，DNF.exe 原生 cmd=8）：设置决斗段位。
            else if (command == 8 && isCareerCommand && services.Pvf is not null)
            {
                if (services.Characters.Get(accountId, character.selectedCharacter.Slot, out CharacterRecord current))
                {
                    byte targetGrow = raw[1];
                    byte targetAwakening = raw[2];
                    if (services.CareerSkillSet(current.Job, targetGrow, targetAwakening, out List<CharacterSkill> careerSet))
                    {
                        bool expertSkillsOk = true;
                        if (current.ExpertJob != 0)
                        {
                            List<CharacterSkill>? expertSkills = services.BuildExpertPassiveSkills(
                                current.Job,
                                current.ExpertJob,
                                current.ExpertExperience);
                            expertSkillsOk = expertSkills is not null &&
                                             CharacterGrowthAndSkillRules.MergeGrantedSkills(careerSet, expertSkills, out _);
                        }

                        if (expertSkillsOk)
                        {
                            success = services.Characters.GmChangeCareer(
                                accountId,
                                current.CharacterId,
                                current.Job,
                                targetGrow,
                                targetAwakening,
                                careerSet,
                                services.ExperienceThresholds);
                        }
                    }
                }
            }
            else if (command == 8 && !isCareerCommand && services.Pvf is not null)
            {
                byte rank = raw[1];
                if (rank <= 34)
                {
                    PvpProgressRules pvpRules = PvpProgressRules.ReadPvpProgress(services.Pvf);
                    uint rankExp = pvpRules.Lower(rank);
                    success = services.Characters.SetGmPvpGrade(
                        accountId,
                        character.selectedCharacter.CharacterId,
                        rank,
                        rankExp);
                    if (success)
                        customMessage = $"GM PvP rank set to {rank}.";
                }
            }
            else if (command == 9)
            {
                character.gmUpgradeForceFail = false;
                success = services.Characters.SetGmEffect(accountId, character.selectedCharacter.CharacterId, 1);
                if (success)
                    customMessage = "Next reinforce will succeed.";
            }
            else if (command == 10)
            {
                services.Characters.ClearGmEffects(accountId, character.selectedCharacter.CharacterId);
                character.gmUpgradeForceFail = true;
                success = true;
                customMessage = "Next reinforce will fail.";
            }
            else if (command == 11)
            {
                character.gmUpgradeForceFail = false;
                success = services.Characters.ClearGmEffects(accountId, character.selectedCharacter.CharacterId);
                if (success)
                    customMessage = "Reinforce probability restored to normal.";
            }
            else if (command is 14 or 15 or 16 && services.Pvf is not null)
            {
                CharacterItem? equippedPet = null;
                foreach (CharacterItem it in services.Characters.ListItems(character.selectedCharacter.CharacterId))
                {
                    if (it.Space == 3 && it.SlotIndex == 19 && it.CreatureUid != 0)
                    {
                        equippedPet = it;
                        break;
                    }
                }
                if (equippedPet is not null && services.EquipmentList.TryGetValue(equippedPet.ItemKey, out string? petEqPath))
                {
                    string petEqText = services.Pvf.ReadText("equipment/" + petEqPath);
                    CreatureEquipmentRule petEqRule = CreatureRules.ReadCreatureEquipment(petEqText);
                    Dictionary<uint, string> speciesMap = PvfScriptHelpers.ParseItemList(services.Pvf.ReadText("creature/creature.lst"));
                    if (speciesMap.TryGetValue(petEqRule.Species, out string? spPath))
                    {
                        CreatureDefinition petDef = CreatureRules.ReadCreatureDefinition(petEqText, services.Pvf.ReadText("creature/" + spPath));
                        if (petDef.Valid)
                        {
                            List<uint> expTable = CreatureRules.ReadCreatureExperience(services.Pvf.ReadText("creature/exptable.tbl"));
                            uint? addExp = command == 14 ? BinaryHelpers.RdU32(raw.AsSpan(1, 4)) : null;
                            double? setStomach = command == 15 ? Math.Min(100u, BinaryHelpers.RdU32(raw.AsSpan(1, 4))) : null;
                            bool evo = command == 16;
                            Func<uint, byte, CreatureEvolutionTarget>? resolveEvolution = command is 14 or 16
                                ? (curItemKey, curLv) => CreatureRules.ResolveEvolutionChain(
                                    services.Pvf,
                                    services.EquipmentList,
                                    speciesMap,
                                    curItemKey,
                                    petDef,
                                    curLv,
                                    ignoreEvolutionQuest: evo)
                                : null;
                            if ((command != 14 || (addExp ?? 0) > 0) &&
                                services.Characters.UpdateGmEquippedCreature(
                                    accountId,
                                    character.selectedCharacter.CharacterId,
                                    equippedPet.CreatureUid,
                                    addExp,
                                    (byte)petDef.MaximumLevel,
                                    expTable,
                                    setStomach,
                                    evo,
                                    resolveEvolution,
                                    out CreatureRecord petResult,
                                    out byte evolvedSp,
                                    out bool pendingQuestEvo))
                            {
                                updatedCreature = petResult;
                                evolvedCreatureSpecies = evolvedSp;
                                success = true;
                                if (command == 14)
                                {
                                    string suffix = pendingQuestEvo
                                        ? " (next evolution requires quest or //creature evolution)"
                                        : "";
                                    customMessage = evolvedSp != 0
                                        ? $"Creature Lv{petResult.Level} Exp={petResult.Experience} evolved (item={petResult.ItemKey}, species={evolvedSp}){suffix}."
                                        : $"Creature Lv{petResult.Level} Exp={petResult.Experience}{suffix}.";
                                }
                                else if (command == 15)
                                {
                                    customMessage = $"Creature satiety set to {(int)petResult.Stomach}.";
                                }
                                else
                                {
                                    customMessage = evolvedSp != 0
                                        ? $"Creature evolved to Lv{petResult.Level} (item={petResult.ItemKey}, species={evolvedSp})."
                                        : $"Creature reached max Lv{petResult.Level} (no further evolution stage).";
                                }
                            }
                        }
                    }
                }
                if (!success)
                    customMessage = "Equip a creature first.";
            }
            else if (command == 17 && services.Pvf is not null)
            {
                // DNF.exe 原生 //add avatar <itemId> [option] [period]（7字节：[17, u32 itemId, u8 period, u8 option]）
                key = BinaryHelpers.RdU32(raw.AsSpan(1, 4));
                byte periodDays = raw[5];
                byte avatarOption = raw[6];
                count = 1;
                ItemDefinition rule = services.ResolveItemDefinition(key);
                if (rule.Valid &&
                    !rule.Stackable &&
                    rule.Space == 1 &&
                    services.EquipmentList.TryGetValue(key, out string? avPath))
                {
                    string avText = services.Pvf.ReadText("equipment/" + avPath);
                    AvatarShopRules.ReadAvatarAbilityCount(PvfScriptHelpers.ItemScriptTokens(avText), out int abilities);
                    ushort optValue = abilities > 0 && avatarOption < abilities ? avatarOption : (ushort)0;
                    long expiresAt = periodDays is > 0 and < byte.MaxValue
                        ? DateTimeOffset.UtcNow.ToUnixTimeSeconds() + periodDays * 86400L
                        : 0L;
                    space = 1;
                    var grant = new QuestItemGrant
                    {
                        Item = new CharacterItem
                        {
                            Space = 1,
                            ItemKey = key,
                            ItemCount = 1,
                            Durability = optValue,
                            ExpiresAt = expiresAt,
                            Sealed = false,
                        },
                        Begin = rule.Begin,
                        End = rule.End,
                        Stackable = false,
                        StackLimit = 1,
                    };
                    success = services.Characters.GrantGmItem(
                                  accountId,
                                  character.selectedCharacter.CharacterId,
                                  grant,
                                  out slot,
                                  delivered) == StoreItemResult.Ok;
                    if (success)
                        customMessage = $"Avatar #{key} granted (option={optValue}, {(expiresAt == 0 ? "permanent" : periodDays + "d")}).";
                }
                if (!success)
                    customMessage = "Invalid avatar ID or avatar inventory full.";
            }
            else if (command == 18)
            {
                character.gmForceHellNext = true;
                success = true;
                customMessage = "Next eligible dungeon entry will trigger Hell Party.";
            }
            else if (command is 19 or 20)
            {
                uint targetAcc = BinaryHelpers.RdU32(raw.AsSpan(1, 4));
                if (targetAcc > 0)
                {
                    bool enableTarget = command == 19;
                    success = services.Characters.SetGmEnabled(targetAcc, enableTarget);
                    if (success)
                        customMessage = $"Account {targetAcc} GM {(enableTarget ? "enabled" : "disabled")}.";
                }
            }
            else if (command == 24)
            {
                uint pct = BinaryHelpers.RdU32(raw.AsSpan(1, 4));
                if (pct <= 100)
                {
                    character.gmHellLuckPoint = (int)pct;
                    success = true;
                    customMessage = $"Hell luck point set to {pct}%.";
                }
            }
            else if (command == 27)
            {
                uint amount = BinaryHelpers.RdU32(raw.AsSpan(1, 4));
                if (amount > 0 && amount <= int.MaxValue)
                {
                    services.TryGetExpertMaxExperience(character.selectedCharacter.ExpertJob, out uint maxExp);
                    success = services.Characters.AddGmExpertExperience(
                        accountId,
                        character.selectedCharacter.CharacterId,
                        amount,
                        out uint newExp,
                        out gmExpertSkillsChanged,
                        maxExp,
                        (job, expertJob, exp) => services.BuildExpertPassiveSkills(job, expertJob, exp));
                    customMessage = success
                        ? $"Expert experience updated to {newExp}."
                        : "Learn an expert job first.";
                }
            }
            else if (command is 29 or 30)
            {
                int delta = command == 29 ? 1 : -1;
                IReadOnlyList<GuildLevelCost>? levels = null;
                if (services.Pvf is not null)
                {
                    GuildRules rules = SocialAndGuildRules.ReadGuildRules(services.Pvf.ReadText("etc/guild.etc"));
                    if (rules.Valid)
                        levels = rules.Levels;
                }
                success = services.Characters.AdjustGmGuildLevel(
                    accountId,
                    character.selectedCharacter.CharacterId,
                    delta,
                    out _,
                    out byte newGuildLv,
                    levels,
                    gmGuildMembers);
                customMessage = success
                    ? $"Guild level updated to {newGuildLv + 1}."
                    : "Join a guild first or level limit reached.";
            }
            else if (command == 6 && services.Pvf is not null)
            {
                key = BinaryHelpers.RdU32(raw.AsSpan(1, 4));
                count = isNativeSingleItem ? 1u : BinaryHelpers.RdU32(raw.AsSpan(5, 4));
                if (key <= 2)
                {
                    success = services.Characters.GrantGmCurrency(
                        accountId,
                        character.selectedCharacter.CharacterId,
                        key,
                        count);
                }
                else
                {
                    ItemDefinition rule = services.ResolveItemDefinition(key);
                    IReadOnlyDictionary<uint, string> index = rule.Stackable ? services.StackableList : services.EquipmentList;
                    if (rule.Valid &&
                        count != 0 &&
                        count <= int.MaxValue &&
                        (rule.Stackable || count == 1) &&
                        index.TryGetValue(key, out string? foundPath))
                    {
                        string prefix = rule.Stackable ? "stackable/" : "equipment/";
                        ItemCommerce info = PvfScriptHelpers.ReadItemCommerce(services.Pvf.ReadText(prefix + foundPath));
                        if (info.Valid)
                        {
                            space = rule.Space;
                            bool isAvatar = !rule.Stackable && space == 1;
                            var grant = new QuestItemGrant
                            {
                                Item = new CharacterItem
                                {
                                    Space = space,
                                    ItemKey = key,
                                    ItemCount = count,
                                    Durability = isAvatar ? 0u : info.Durability,
                                    Sealed = !rule.Stackable && !isAvatar &&
                                             (info.Attach == "`[sealing]`" || info.Attach == "`[sealing trade]`"),
                                },
                                Begin = rule.Begin,
                                End = rule.End,
                                Stackable = rule.Stackable,
                                StackLimit = rule.StackLimit,
                            };

                            if (rule.Stackable && rule.Space == 0 && rule.Begin == 41 && rule.End == 72)
                            {
                                grant.ExtraStackBegin = 3;
                                grant.ExtraStackEnd = 8;
                            }

                            success = services.Characters.GrantGmItem(
                                          accountId,
                                          character.selectedCharacter.CharacterId,
                                          grant,
                                          out slot,
                                          delivered) == StoreItemResult.Ok;
                        }
                    }
                }
            }
        }

        var codec = new WireCodec(services.Config.Mode);
        if (success && (command is 3 or 4 or 5 || (command == 8 && isCareerCommand)))
        {
            if (!services.Characters.Get(accountId, character.selectedCharacter.Slot, out CharacterRecord refreshed))
                return DispatchResult.Disconnect;
            character.selectedCharacter = refreshed;

            if (command is 3 or 8)
            {
                // 转职/觉醒修改了 job/grow/觉醒状态，需通过 USERINFO 刷新职业标识与外观。
                var identity = new WireFrame
                {
                    Type = 0,
                    ProtocolId = (ushort)ServerNotification.USERINFO,
                    Body = WorldAndPvpPackets.BuildCurrentCharacterInfo(
                        character.selectedCharacter,
                        character.selectedActorId,
                        services.Characters.ListItems(character.selectedCharacter.CharacterId),
                        services.ChannelServerGroup),
                };
                services.Town.Refresh(character.actorConnection, identity.Body);
                byte[] idBytes = codec.EncodeServer(identity);
                if (!TcpServer.SendAll(client, idBytes))
                    return DispatchResult.Disconnect;
            }

            var skills = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.CITRIS_NOTIFICATION_19,
                Body = WorldAndPvpPackets.BuildSkillInfo(character.selectedCharacter),
            };
            byte[] skillBytes = codec.EncodeServer(skills);
            if (!TcpServer.SendAll(client, skillBytes) || !sendUpdatedStats())
                return DispatchResult.Disconnect;
        }

        if (success && command == 8 && !isCareerCommand && services.Pvf is not null)
        {
            if (!services.Characters.Get(accountId, character.selectedCharacter.Slot, out CharacterRecord refreshed))
                return DispatchResult.Disconnect;
            character.selectedCharacter = refreshed;

            var identity = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.USERINFO,
                Body = WorldAndPvpPackets.BuildCurrentCharacterInfo(
                    character.selectedCharacter,
                    character.selectedActorId,
                    services.Characters.ListItems(character.selectedCharacter.CharacterId),
                    services.ChannelServerGroup),
            };
            services.Town.Refresh(character.actorConnection, identity.Body);
            if (!TcpServer.SendAll(client, codec.EncodeServer(identity)))
                return DispatchResult.Disconnect;

            WireFrame pvpNotice = WorldAndPvpPackets.BuildPvpRecord(
                character.selectedCharacter,
                GmCommandRules.ReadPvpProgress(services.Pvf));
            if (!TcpServer.SendAll(client, codec.EncodeServer(pvpNotice)))
                return DispatchResult.Disconnect;
        }

        if (success && command is 14 or 15 or 16 && updatedCreature is not null)
        {
            if (command is 14 or 16)
            {
                var expBody = new ByteBuffer(5);
                expBody.U8(updatedCreature.Level);
                expBody.U32(updatedCreature.Experience);
                var expNotice = new WireFrame
                {
                    Type = 0,
                    ProtocolId = (ushort)ServerNotification.CREATURE_EXPERIENCE,
                    Body = expBody.Raw(),
                };
                if (!TcpServer.SendAll(client, codec.EncodeServer(expNotice)))
                    return DispatchResult.Disconnect;
            }
            if (!syncCreatureInventory())
                return DispatchResult.Disconnect;
            if (evolvedCreatureSpecies != 0 && !sendCreatureEvolutionSync(evolvedCreatureSpecies))
                return DispatchResult.Disconnect;
        }

        if (success && command is 18 or 24)
        {
            uint showPct = command == 18 ? 100u : (uint)Math.Clamp(character.gmHellLuckPoint, 0, 100);
            var hellBody = new ByteBuffer(4);
            hellBody.U32(showPct);
            var hellNotice = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.HELL_PARTY_VALUE,
                Body = hellBody.Raw(),
            };
            if (!TcpServer.SendAll(client, codec.EncodeServer(hellNotice)))
                return DispatchResult.Disconnect;
        }

        if (success && command == 27)
        {
            if (!services.Characters.Get(accountId, character.selectedCharacter.Slot, out CharacterRecord refreshed))
                return DispatchResult.Disconnect;
            character.selectedCharacter = refreshed;
            if (!syncExpertProgress(syncSkills: gmExpertSkillsChanged))
                return DispatchResult.Disconnect;
        }

        if (success && command is 29 or 30)
        {
            if (!services.Characters.Get(accountId, character.selectedCharacter.Slot, out CharacterRecord refreshed))
                return DispatchResult.Disconnect;
            character.selectedCharacter = refreshed;
            character.guildInfoPacket = [];
            if (gmGuildMembers.Count > 0)
            {
                gmGuildMembers.RemoveAll(id => id == character.selectedCharacter.CharacterId);
                if (gmGuildMembers.Count > 0)
                    services.Town.MarkGuildChanged(gmGuildMembers);
            }
            var identity = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.USERINFO,
                Body = WorldAndPvpPackets.BuildCurrentCharacterInfo(
                    character.selectedCharacter,
                    character.selectedActorId,
                    services.Characters.ListItems(character.selectedCharacter.CharacterId),
                    services.ChannelServerGroup),
            };
            services.Town.Refresh(character.actorConnection, identity.Body);
            if (!TcpServer.SendAll(client, codec.EncodeServer(identity)) ||
                !syncGuild(forceSyncExperience: true) ||
                !flushTownPresence())
            {
                return DispatchResult.Disconnect;
            }
        }

        if (success && command is 1 or 2 or 7)
        {
            byte previousGmLevel = character.selectedCharacter.Level;
            if (!services.Characters.Get(accountId, character.selectedCharacter.Slot, out CharacterRecord refreshed))
                return DispatchResult.Disconnect;
            character.selectedCharacter = refreshed;

            // s233：降级自动卸装的装备/称号/装扮/宠物放回对应背包 → 先同步穿戴栏墓碑与目标容器新行
            if (gmLevelUnequipped.Count > 0 && !gmSyncUnequippedGear(gmLevelUnequipped, codec))
                return DispatchResult.Disconnect;

            // s224：降级回退职业/觉醒（如 狱血魔神→狂战士）必须重发角色身份包，否则客户端仍按旧觉醒显示（还会弹「完全觉醒」）
            if (gmLevelCareerChanged)
            {
                var identity = new WireFrame
                {
                    Type = 0,
                    ProtocolId = (ushort)ServerNotification.USERINFO,
                    Body = WorldAndPvpPackets.BuildCurrentCharacterInfo(
                        character.selectedCharacter,
                        character.selectedActorId,
                        services.Characters.ListItems(character.selectedCharacter.CharacterId),
                        services.ChannelServerGroup),
                };
                services.Town.Refresh(character.actorConnection, identity.Body);
                if (!TcpServer.SendAll(client, codec.EncodeServer(identity)))
                    return DispatchResult.Disconnect;
            }

            var progress = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.CITRIS_NOTIFICATION_37,
                Body = WorldAndPvpPackets.BuildProgressUpdate(character.selectedCharacter),
            };
            byte[] progBytes = codec.EncodeServer(progress);
            if (!TcpServer.SendAll(client, progBytes))
                return DispatchResult.Disconnect;

            // s221：降级已按遗忘河水滴洗点 → 重发技能与 SP；副职业被清空 → 重发副职业信息（NOTI 219）
            if (gmLevelRespec)
            {
                var skills = new WireFrame
                {
                    Type = 0,
                    ProtocolId = (ushort)ServerNotification.CITRIS_NOTIFICATION_19,
                    Body = WorldAndPvpPackets.BuildSkillInfo(character.selectedCharacter),
                };
                if (!TcpServer.SendAll(client, codec.EncodeServer(skills)))
                    return DispatchResult.Disconnect;
            }

            if (gmLevelExpertCleared && !syncExpertJob())
                return DispatchResult.Disconnect;

            if (previousGmLevel != 0 &&
                character.selectedCharacter.Level > previousGmLevel &&
                !recoverStaminaOnLevelUp())
            {
                return DispatchResult.Disconnect;
            }

            if (!sendUpdatedStats())
                return DispatchResult.Disconnect;

            if (gmLevelBefore is not null && gmLevelBefore.Level != character.selectedCharacter.Level)
            {
                string levelDetail = gmLevelChangeDetail(
                    gmLevelBefore,
                    character.selectedCharacter,
                    gmLevelRespec,
                    gmLevelCareerChanged,
                    gmLevelExpertCleared,
                    gmLevelUnequipped,
                    gmLevelUnequipSkipped);
                customMessage = $"GM 等级调整：{gmLevelBefore.Level} → {character.selectedCharacter.Level}；{levelDetail}";
                DnfLog.Info(
                    "gm",
                    $"level adjust character={character.selectedCharacter.CharacterId} {gmLevelBefore.Level}->{character.selectedCharacter.Level} " +
                    $"respec={(gmLevelRespec ? 1 : 0)} careerChanged={(gmLevelCareerChanged ? 1 : 0)} expertCleared={(gmLevelExpertCleared ? 1 : 0)} " +
                    $"unequip={gmLevelUnequipped.Count} unequipSkipped={gmLevelUnequipSkipped} " +
                    $"grow={character.selectedCharacter.GrowType} awaken={character.selectedCharacter.AwakeningType} sp={character.selectedCharacter.SkillPoints[0]}");
            }
        }

        if (success && command is 6 or 17)
        {
            List<CharacterItem> rows;
            if (command == 6 && key <= 2)
            {
                if (!services.Characters.Get(accountId, character.selectedCharacter.Slot, out CharacterRecord current))
                    return DispatchResult.Disconnect;

                character.selectedCharacter.Gold = current.Gold;
                character.selectedCharacter.RevivalCoins = current.RevivalCoins;
                character.selectedCharacter.WinPoints = current.WinPoints;
                rows = InventoryPackets.CharacterCurrencyItems(current);
            }
            else
            {
                rows = [];
                foreach (CharacterItem item in services.Characters.ListItems(character.selectedCharacter.CharacterId))
                {
                    bool matched = false;
                    foreach (CharacterItem changed in delivered)
                    {
                        if (item.Space == changed.Space && item.SlotIndex == changed.SlotIndex)
                        {
                            matched = true;
                            break;
                        }
                    }
                    if (matched)
                        rows.Add(item);
                }
            }

            var update = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
                Body = InventoryPackets.BuildInventorySync(space, rows),
            };
            byte[] updBytes = codec.EncodeServer(update);
            if (!TcpServer.SendAll(client, updBytes))
                return DispatchResult.Disconnect;
        }

        if (!sendChat(
                0,
                customMessage ?? (success
                    ? "GM command completed."
                    : "GM command rejected: check arguments, PVF rules and inventory capacity.")))
        {
            return DispatchResult.Disconnect;
        }

        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = (ushort)ClientCommand.DEBUG_COMMAND,
            Body = [success ? (byte)1 : (byte)0, command],
        };
        byte[] bytes = codec.EncodeServer(reply);
        DnfLog.Info(
            "server",
            $"Citris GM account={accountId} character={character.selectedCharacter.CharacterId} command={command} " +
            $"item={key} amount={count} committed={(success ? 1u : 0u)} raw={ChannelCodec.HexPrefix(raw, 32)}");

        if (!TcpServer.SendAll(client, bytes))
            return DispatchResult.Disconnect;

        if (success && command == 0 && character.selectedCharacter.Stamina < 100 && !syncStamina(false))
            return DispatchResult.Disconnect;

        return DispatchResult.Continue;
    }

    internal DispatchResult Handle_GM_ACTION(string action)
    {
        if (!character.selectedCharacterValid ||
            character.characterLease is null ||
            !character.characterLease.IsActive ||
            character.characterLease.CharacterId != character.selectedCharacter.CharacterId ||
            !services.Characters.GmEnabled(accountId))
        {
            return DispatchResult.Continue;
        }

        DispatchResult Message(string text) =>
            sendChat(0, text) ? DispatchResult.Continue : DispatchResult.Disconnect;

        if (action is "next reinforce" or "next amplify")
        {
            byte effect = action == "next reinforce" ? (byte)1 : (byte)2;
            return Message(
                services.Characters.SetGmEffect(accountId, character.selectedCharacter.CharacterId, effect)
                    ? "Next matching upgrade will succeed; costs still apply; rejected requests preserve the effect."
                    : "GM effect rejected.");
        }

        if (action == "next rare")
        {
            return Message(
                services.Characters.SetGmEffect(accountId, character.selectedCharacter.CharacterId, 3)
                    ? "Next avatar compound will produce rare avatar; consumed only after successful delivery."
                    : "GM effect rejected.");
        }

        if (action == "revive")
        {
            DungeonSessionState dState = character.dungeon;
            if (dState.activeDungeonId == 0 || dState.dungeonLoadingPending)
                return Message("Enter a dungeon first.");
            dState.characterDead = false;
            dState.deathReturnDeadline = 0;
            if (dState.partyRun is not null)
            {
                foreach (var m in dState.partyRun.Members)
                {
                    if (m.Active && m.Actor == character.selectedActorId)
                    {
                        m.Alive = true;
                        dState.partyRun.DeathDeadline = 0;
                        m.Events.Enqueue(new PartyDungeonEvent { Type = PartyDungeonEvent.Kind.Revive });
                        break;
                    }
                }
            }
            var liveBody = new ByteBuffer(3);
            liveBody.U16(character.selectedActorId);
            liveBody.U8(1);
            var liveNotice = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.CHANGE_CHARAC_LIVE,
                Body = liveBody.Raw(),
            };
            if (!sendDungeonPacket(liveNotice))
                return DispatchResult.Disconnect;
            return Message("Character revived (free GM revive).");
        }

        if (action is not ("killall" or "allkill" or "kill monster"))
            return DispatchResult.Continue;

#if VANILLA
        // 发布版 V：GM /killall 原生实现（原版服务端 GM 清房）
        DispatchResult killRes = GmKillRoom(out string killMsg);
        if (killRes == DispatchResult.Disconnect)
            return killRes;
        return Message(killMsg);
    }

    /// <summary>GM /killall：秒杀当前房间全部怪物（领主先代答 boss-check 127 再结算死亡）。</summary>
    private DispatchResult GmKillRoom(out string msg)
    {
        DungeonSessionState dungeon = character.dungeon;
        DungeonWorldState world = dungeon.World();
        if (!character.selectedCharacterValid || dungeon.activeDungeonId == 0 || dungeon.dungeonLoadingPending ||
            dungeon.characterDead || world.dungeonClearSent)
        {
            msg = "[GM] 当前不在战斗房间内";
            return DispatchResult.Continue;
        }

        if (world.Altar is not null)
            return GmKillAltarRoom(world.Altar, out msg);

        if (!world.roomLiveUids.TryGetValue(world.currentRoomKey, out List<ushort>? roomMobs))
        {
            msg = "[GM] 当前房间没有怪物";
            return DispatchResult.Continue;
        }

        List<ushort> targets = GmCommandRules.GmRoomKillTargets(
            roomMobs,
            world.runtimeToTemplate,
            world.conditionalMonsters,
            world.bossChecks);

        int killed = 0;
        foreach (ushort uid in targets)
        {
            if (!world.runtimeToTemplate.ContainsKey(uid))
                continue;
            if (world.bossChecks.ContainsKey(uid))
            {
                var reqBody = new ByteBuffer(8);
                reqBody.U16(character.selectedActorId);
                reqBody.U16(uid);
                reqBody.U32(0);
                var request = new WireFrame { Body = reqBody.Raw() };
                if (Handle_CITRIS_COMMAND_127(request) == DispatchResult.Disconnect)
                {
                    msg = "[GM] 连接中断";
                    return DispatchResult.Disconnect;
                }
            }
            if (processMonsterDeath(uid, character.selectedActorId, 0) == DispatchResult.Disconnect)
            {
                msg = "[GM] 连接中断";
                return DispatchResult.Disconnect;
            }
            killed++;
        }

        msg = killed == 0 ? "[GM] 当前房间没有可秒杀的怪物" : $"[GM] 已秒杀当前房间 {killed} 只怪物";
        return DispatchResult.Continue;
    }

    /// <summary>GM /killall（极限祭坛）：清空当前轮剩余波次并补发 DIE_MONSTER。</summary>
    private DispatchResult GmKillAltarRoom(AltarRunState altar, out string msg)
    {
        if (!tickAltar())
        {
            msg = "[GM] 连接中断";
            return DispatchResult.Disconnect;
        }
        if (altar.Finish.CurrentPhase() != AltarFinishState.Phase.Fighting || !altar.Waves.IsStarted())
        {
            msg = "[GM] 祭坛波次尚未开始";
            return DispatchResult.Continue;
        }
        if (altar.Waves.MapComplete())
        {
            msg = "[GM] 祭坛本房间已清空，请前往下一房间";
            return DispatchResult.Continue;
        }
        int extra = altar.Waves.SpawnRemainingOfRound(TickMs(), SendAltarSpawn);
        if (extra < 0)
        {
            msg = "[GM] 连接中断";
            return DispatchResult.Disconnect;
        }
        var living = new List<ushort>(altar.Waves.Living());
        living.Sort();
        int killed = living.Count;
        foreach (ushort uid in living)
        {
            var body = new ByteBuffer(6);
            body.U16(uid);
            body.U8(0);
            body.U8(0);
            body.U8(byte.MaxValue);
            body.U8(0);
            var died = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.DIE_MONSTER,
                Body = body.Raw(),
            };
            if (!sendDungeonPacket(died))
            {
                msg = "[GM] 连接中断";
                return DispatchResult.Disconnect;
            }
        }
        altar.Waves.ClearCurrentRound();
        msg = killed == 0 ? "[GM] 祭坛当前轮没有可秒杀的怪物" : $"[GM] 已秒杀祭坛当前轮 {killed} 只怪物";
        return DispatchResult.Continue;
    }
#else
        // 2026-12-20 phase13：与内辅「上帝模式 · 一键秒杀」共用同一实现（QolInternalHandlers.QolKillRoom）
        DispatchResult killRes = QolKillRoom(out string killMsg);
        if (killRes == DispatchResult.Disconnect)
            return killRes;
        return Message(killMsg);
    }
#endif

    internal DispatchResult Handle_GM_PLAYER(WireFrame frame)
    {
        byte[] raw = frame.Body;
        if (!character.selectedCharacterValid ||
            !services.Characters.GmEnabled(accountId))
        {
            return DispatchResult.Continue;
        }

        if (raw.Length < 5)
            return DispatchResult.Continue;

        uint length = BinaryHelpers.RdU32(raw.AsSpan(1, 4));
        int used = 5 + (int)length;
        if (length == 0 ||
            length > 29 ||
            used > raw.Length ||
            (raw.Length != used && raw.Length != ((used + 15) & ~15)) ||
            !ItemScriptSectionHelpers.AllZero(raw.AsSpan(used)))
        {
            return DispatchResult.Continue;
        }

        ReadOnlySpan<byte> nameSlice = raw.AsSpan(5, (int)length);
        if (nameSlice.IndexOf((byte)0) >= 0)
            return DispatchResult.Continue;

        string lookupName = ClientText.DecodeClientText(nameSlice, out string decoded)
            ? decoded
            : Encoding.Latin1.GetString(nameSlice);

        bool found = services.Town.FindName(character.actorConnection, lookupName, out TownPresenceState targetState, out TownPresence.Connection? target);
        if (raw[0] == 23)
        {
            var body = new ByteBuffer(8 + (int)length);
            bool valid = found && targetState.AccountId > 0 && targetState.AccountId < uint.MaxValue;
            body.U32(valid ? (uint)targetState.AccountId : uint.MaxValue);
            if (valid)
                body.WireString(nameSlice);

            var notice = new WireFrame
            {
                ProtocolId = 138,
                Body = body.Raw(),
            };
            byte[] bytes = new WireCodec(services.Config.Mode).EncodeServer(notice);
            return TcpServer.SendAll(client, bytes) ? DispatchResult.Continue : DispatchResult.Disconnect;
        }

        bool kicked = found &&
                      !ReferenceEquals(target, character.actorConnection) &&
                      services.Town.DisconnectPlayer(target);

        DnfLog.Info(
            "server",
            $"Citris GM player command={raw[0]} operator={accountId} target={(found ? targetState.AccountId : 0)} committed={(kicked ? 1u : 0u)}");

        return sendChat(0, kicked ? "Player disconnected." : "Player unavailable.")
            ? DispatchResult.Continue
            : DispatchResult.Disconnect;
    }
}
