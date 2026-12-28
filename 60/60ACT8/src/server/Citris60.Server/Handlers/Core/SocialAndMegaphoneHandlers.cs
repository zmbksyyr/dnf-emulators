using System.Text;

namespace Citris60.Server;

/// <summary>
/// 聊天分发（私聊、喇叭、公会/师徒、组队/普通/决斗场）、聊天 GM 快捷指令（含 //cera 实时下发 CERA）与表情气泡处理器
/// （1:1 对应 C++ handlers/social.cpp 与 handlers/megaphone.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    internal bool sendChat(byte type, string text)
    {
        if (string.IsNullOrEmpty(text))
            return false;

        // s221b：旧逻辑 EncodeClientText 失败（含 CP936 不可表示字符或超长）时回退 UTF-8 → 客户端聊天栏整行乱码。
        // 改为按 CP936 清洗 + 分条切分，每条独立 CHAT 包，单条 < 256 字节。
        List<byte[]> chunks = ClientText.EncodeClientChatLines(text, 256);
        if (chunks.Count == 0)
            return false;

        ushort actor = type == 0 ? (ushort)0 : character.selectedActorId;
        foreach (byte[] textBytes in chunks)
        {
            if (textBytes.Length == 0 || textBytes.Length >= 256)
                continue;

            // ACT8(60版本) CHAT(12) 通知正文 = [u8 type][u16 actor][u32 正文长][正文]（对齐 60ACT4/A4 Noti12MessageBody.toBytes：u8+u16+string；
            // 旧 Citris2009 的 u8 serverGroup 与 V5A9 才有的尾部发言人 DSTR 在 ACT8 客户端都会把长度字段读歪 → 「信息长度有误」）
            var body = new ByteBuffer(8 + textBytes.Length);
            body.U8(type);
            body.U16(actor);
            body.WireString(textBytes);

            var notice = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.CHAT,
                Body = body.Raw(),
            };
            byte[] bytes = new WireCodec(services.Config.Mode).EncodeServer(notice);
            if (!TcpServer.SendAll(client, bytes))
                return false;
        }
        return true;
    }

    internal DispatchResult Handle_CHAT(WireFrame frame)
    {
        byte[] raw = frame.Body;
        if (!character.selectedCharacterValid || raw.Length < 11)
            return DispatchResult.Continue;

        uint length = BinaryHelpers.RdU32(raw.AsSpan(7, 4));
        if (length == 0 || length >= 256 || length > (uint)(raw.Length - 11))
            return DispatchResult.Continue;

        int used = 11 + (int)length;
        byte[] recipientWire = [];
        string recipient = string.Empty;
        byte recipientGroup = 0;
        bool privateChat = raw[0] is 1 or 7 or 33;

        if (privateChat)
        {
            // HF2009 / Citris 2009 原版客户端（DNF.exe 0x00A036D8 / 0x00A63478）上行私聊不含末尾 1 字节 recipientGroup，
            // 若强行读取会把 AES 零填充误判为 group=0，或在 16 字节边界丢弃合法私聊包。
            bool hasRecipientGroup = _frontend.Profile == FrontendProfile.CitrisCore;
            int minTrailer = hasRecipientGroup ? 5 : 4;
            if (raw.Length - used < minTrailer)
                return DispatchResult.Continue;

            uint nameLength = BinaryHelpers.RdU32(raw.AsSpan(used, 4));
            if (nameLength > 30 || nameLength > (uint)(raw.Length - used - minTrailer))
                return DispatchResult.Continue;

            ReadOnlySpan<byte> recipientSlice = raw.AsSpan(used + 4, (int)nameLength);
            if (recipientSlice.IndexOf((byte)0) >= 0)
                return DispatchResult.Continue;

            recipientWire = recipientSlice.ToArray();
            if (nameLength > 0)
            {
                recipient = ClientText.DecodeClientText(recipientSlice, out string decodedRecipient)
                    ? decodedRecipient
                    : Encoding.Latin1.GetString(recipientSlice);
            }

            recipientGroup = hasRecipientGroup
                ? raw[used + 4 + (int)nameLength]
                : services.ChannelServerGroup;
            used += minTrailer + (int)nameLength;
        }

        if ((raw.Length != used && raw.Length != ((used + 15) & ~15)) ||
            !ItemScriptSectionHelpers.AllZero(raw.AsSpan(used)))
        {
            return DispatchResult.Continue;
        }

        ReadOnlySpan<byte> textSlice = raw.AsSpan(11, (int)length);
        if (textSlice.IndexOf((byte)0) >= 0)
            return DispatchResult.Continue;

        byte[] textWire = textSlice.ToArray();
        string text = ClientText.DecodeClientText(textSlice, out string decodedText)
            ? decodedText
            : Encoding.Latin1.GetString(textSlice);

        if (privateChat)
        {
            TownPresence.Connection? target = null;
            var targetState = new TownPresenceState();

            if (recipientGroup == services.ChannelServerGroup)
            {
                if (string.IsNullOrEmpty(recipient))
                {
                    services.Town.LookupChannel(
                        character.actorConnection,
                        BinaryHelpers.RdU16(raw.AsSpan(1, 2)),
                        out targetState,
                        out target,
                        requireTown: false);
                    if (target is not null)
                    {
                        recipient = targetState.Name;
                        recipientWire = SocialSessionHelpers.EncodeWireBytes(recipient, 30);
                    }
                }
                else
                {
                    target = services.Town.FindOnlineName(recipient);
                }
            }

            if (target is not null &&
                (!services.Town.Snapshot(target, out targetState, requireTown: false) ||
                 !string.Equals(targetState.Name, recipient, StringComparison.Ordinal)))
            {
                target = null;
            }

            bool blocked = false;
            if (target is not null &&
                !services.Characters.PrivateChatBlocked(
                    character.selectedCharacter.CharacterId,
                    targetState.CharacterId,
                    out blocked))
            {
                return DispatchResult.Disconnect;
            }

            WireFrame BuildPrivatePacket(byte error, byte[] nameBytes)
            {
                var message = new ByteBuffer(10 + nameBytes.Length + textWire.Length);
                message.U8(raw[0] == 7 ? (byte)1 : raw[0]);
                message.U8(error);
                message.WireString(nameBytes);
                message.WireString(textWire);
                return new WireFrame
                {
                    ProtocolId = 65,
                    Body = message.Raw(),
                };
            }

            byte[] senderNameBytes = SocialSessionHelpers.EncodeWireBytes(character.selectedCharacter.Name, 30);
            bool delivered = target is not null &&
                             !blocked &&
                             services.Town.Send(target, BuildPrivatePacket(0, senderNameBytes), targetState.CharacterId);

            if (!delivered &&
                !services.Town.Send(
                    character.actorConnection,
                    BuildPrivatePacket(blocked ? (byte)77 : (byte)1, recipientWire),
                    character.selectedCharacter.CharacterId))
            {
                return DispatchResult.Disconnect;
            }

            return flushTownPresence() ? DispatchResult.Continue : DispatchResult.Disconnect;
        }

        if (raw[0] is >= 13 and <= 15)
        {
            return sendMegaphone(
                raw[0],
                BinaryHelpers.RdU16(raw.AsSpan(1, 2)),
                BinaryHelpers.RdU32(raw.AsSpan(3, 4)),
                text,
                textWire);
        }

        // 拦截会长聊天解散指令（Citris 2009 原版客户端对会长隐藏了右键“退出公会”按钮，支持在任意聊天频道输入 /解散公会 或 /guilddisband 解散）
        string trimmedChat = text.Trim();
        if (string.Equals(trimmedChat, "/解散公会", StringComparison.Ordinal) ||
            string.Equals(trimmedChat, "/guilddisband", StringComparison.OrdinalIgnoreCase))
        {
            if (!HasValidSelectedCharacterLease() || character.dungeon.activeDungeonId != 0)
                return sendChat(0, "当前状态无法解散公会。") ? DispatchResult.Continue : DispatchResult.Disconnect;

            if (!services.Characters.DisbandGuild(
                    character.selectedCharacter.CharacterId,
                    out uint disbandedGuildId,
                    out string disbandedGuildName,
                    out List<long> formerMembers))
            {
                return sendChat(0, "只有公会会长才能解散公会。") ? DispatchResult.Continue : DispatchResult.Disconnect;
            }

            BroadcastGuildDisband(formerMembers);
            DnfLog.Info("guild", $"disband via chat character={character.selectedCharacter.CharacterId} guild={disbandedGuildId} name={disbandedGuildName} members={formerMembers.Count}");
            return flushTownPresence() ? DispatchResult.Continue : DispatchResult.Disconnect;
        }

        if (raw[0] is 6 or 8)
        {
            var members = new List<long>();
            if (raw[0] == 6)
            {
                if (!services.Characters.GuildMembers(character.selectedCharacter.CharacterId, members))
                    return DispatchResult.Disconnect;
            }
            else
            {
                var relations = new List<MentorMember>();
                if (!services.Characters.ReadMentors(character.selectedCharacter.CharacterId, relations))
                    return DispatchResult.Disconnect;
                if (relations.Count == 0)
                    return DispatchResult.Continue;

                members.Add(character.selectedCharacter.CharacterId);
                foreach (MentorMember relation in relations)
                    members.Add(relation.CharacterId);
            }

            if (members.Count == 0)
                return DispatchResult.Continue;

            byte[] senderNameBytes = SocialSessionHelpers.EncodeWireBytes(character.selectedCharacter.Name, 30);
            var chatBody = new ByteBuffer(10 + senderNameBytes.Length + textWire.Length);
            chatBody.U8(raw[0]);
            chatBody.U8(0);
            chatBody.WireString(senderNameBytes);
            chatBody.WireString(textWire);

            var chatNotice = new WireFrame
            {
                ProtocolId = 65,
                Body = chatBody.Raw(),
            };
            services.Town.SendToCharacters(members, chatNotice);
            return flushTownPresence() ? DispatchResult.Continue : DispatchResult.Disconnect;
        }

        if ((raw[0] == 3 || (raw[0] == 2 && character.dungeon.activeDungeonId != 0)) &&
            TryHandlePlayerShortcut(trimmedChat, out DispatchResult shortcutResult))
        {
            return shortcutResult;
        }

        if (GmCommandRules.NormalizeGmCommandText(text, out string gmText))
        {
#if !VANILLA
            // 2026-12-20 phase12 深渊燃魂：`/gm questclear abyss` 是玩家侧「深渊模式全局开关」，不要求 GM 权限；其余 GM 指令仍校验。
            bool abyssUnlockCmd = GmCommandRules.ParseGmQuestClear(gmText, out string abyssUnlockMode) && abyssUnlockMode == "abyss";
            // 2026-12-21 phase12 OP·105度游戏管家："/gm qol ..." 是内辅功能指令（session 线程内执行），同样不要求账号 GM 权限。
            bool qolInternalCmd = gmText.StartsWith("/gm qol", StringComparison.Ordinal) && (gmText.Length == 7 || gmText[7] == ' ');
            if (!abyssUnlockCmd && !qolInternalCmd && !services.Characters.GmEnabled(accountId))
                return sendChat(0, "GM permission denied.") ? DispatchResult.Continue : DispatchResult.Disconnect;
            if (qolInternalCmd)
                return Handle_QolInternal(gmText);
#else
            if (!services.Characters.GmEnabled(accountId))
                return sendChat(0, "GM permission denied.") ? DispatchResult.Continue : DispatchResult.Disconnect;
#endif

            if (GmCommandRules.ParseGmCera(gmText, out uint ceraAmount))
            {
                bool granted = services.Characters.GrantGmCera(accountId, ceraAmount, out uint ceraBalance);
                if (granted)
                {
                    var ceraBody = new ByteBuffer(5);
                    ceraBody.U8(1);
                    ceraBody.U32(ceraBalance);
                    var ceraNotice = new WireFrame
                    {
                        Type = 0,
                        ProtocolId = (ushort)ServerNotification.CERA,
                        Body = ceraBody.Raw(),
                    };
                    byte[] bytes = new WireCodec(services.Config.Mode).EncodeServer(ceraNotice);
                    if (!TcpServer.SendAll(client, bytes))
                        return DispatchResult.Disconnect;
                }

                return sendChat(0, granted ? "GM Cera granted." : "GM Cera request rejected.")
                    ? DispatchResult.Continue
                    : DispatchResult.Disconnect;
            }

            if (GmCommandRules.ParseGmQuestClear(gmText, out string questClearMode))
            {
                string questClearSummary;
                try
                {
                    Handle_GmQuestClear(questClearMode, out questClearSummary);
                }
                catch (Exception ex)
                {
                    questClearSummary = "[GM任务] 执行异常: " + ex.Message;
                    DnfLog.Err("gm", $"GM questclear failed: {ex}");
                }
                return sendChat(0, questClearSummary)
                    ? DispatchResult.Continue
                    : DispatchResult.Disconnect;
            }

            if (GmCommandRules.ParseGmQuest(gmText, out ushort questId, out ushort questChoice))
            {
                var reqBody = new ByteBuffer(8);
                reqBody.U16((ushort)ClientCommand.FINISH_QUEST);
                reqBody.U16(questId);
                reqBody.U16(questChoice);
                reqBody.U16(1);

                var request = new WireFrame
                {
                    Type = 1,
                    ProtocolId = (ushort)ClientCommand.FINISH_QUEST,
                    Body = reqBody.Raw(),
                };
                return Handle_SET_QUEST_TRIGGER(request, true);
            }

            if (gmText.Length > 4)
            {
                string subAction = gmText[4..].Trim();
                if (subAction is "killall" or "allkill" or "kill monster" or "revive" or "next rare" or "next reinforce" or "next amplify")
                    return Handle_GM_ACTION(subAction);
            }

            if (GmCommandRules.ParseGmFatigue(gmText, out int? targetRemainingFatigue))
            {
                if (!character.selectedCharacterValid)
                    return DispatchResult.Continue;
                bool ok = services.Characters.SetGmFatigueAndStamina(
                    accountId,
                    character.selectedCharacter.CharacterId,
                    targetRemainingFatigue,
                    out ushort maxF,
                    out ushort usedF,
                    out long staminaUpdatedAt);
                DnfLog.Info("gm", $"GM fatigue command account={accountId} character={character.selectedCharacter.CharacterId} ok={ok} remaining={maxF - usedF}/{maxF}");
                if (ok)
                {
                    character.selectedCharacter.MaxFatigue = maxF;
                    character.selectedCharacter.UsedFatigue = usedF;
                    character.selectedCharacter.Fatigue = (ushort)Math.Max(0, maxF - usedF);
                    character.selectedCharacter.Stamina = 100;
                    character.selectedCharacter.StaminaUpdatedAt = staminaUpdatedAt;
                    if (!syncFatigue(character.dungeon.activeDungeonId != 0 && !character.dungeon.dungeonLoadingPending, forceSend: true) ||
                        !syncStamina(false))
                    {
                        return DispatchResult.Disconnect;
                    }
                }
                return sendChat(0, ok ? $"Fatigue restored ({maxF - usedF}/{maxF}) and stamina 100%." : "Fatigue update rejected.")
                    ? DispatchResult.Continue
                    : DispatchResult.Disconnect;
            }

            if (GmCommandRules.ParseGmMove(gmText, out byte moveTown, out byte moveArea, out ushort moveX, out ushort moveY))
            {
                if (!character.selectedCharacterValid || character.dungeon.activeDungeonId != 0)
                    return sendChat(0, "Move command is only available in town.") ? DispatchResult.Continue : DispatchResult.Disconnect;
                // s316：带队伍（含组队回城后只剩 1 人的残队 party=3）时切区，ACT8 客户端收到 23/24 后 ~60ms 掉线
                // （s315 17:58–18:04 五次 /gm move area 全部如此，party publish mode=3 紧接连接关闭）。
                // GM 传送前先把队伍退干净（客户端收到退队/解散通知），再走切区，避免带队伍状态切图。
                if (services.Parties.Get(character.selectedActorId) is not null)
                {
                    byte leaveCode = services.Parties.Leave(services.Town, character.actorConnection);
                    character.party = services.Parties.Get(character.selectedActorId);
                    DnfLog.Info("gm", $"GM move area: left party before teleport character={character.selectedCharacter.CharacterId} actor={character.selectedActorId} code={leaveCode}");
                }
                var moveBody = new ByteBuffer(7);
                moveBody.U8(moveTown);
                moveBody.U8(moveArea);
                moveBody.U16(moveX);
                moveBody.U16(moveY);
                moveBody.U8(1);
                var moveReq = new WireFrame
                {
                    Type = 1,
                    ProtocolId = (ushort)ClientCommand.SET_USER_AREA,
                    Body = moveBody.Raw(),
                };
                return Handle_SET_USER_AREA(moveReq);
            }

            // s301：GM 直达副本 `/gm dgn <id> [difficulty] [mode]` —— 不走客户端选图，直接复用 SELECT_DUNGEON 进图流程
            // （grim02-04 等废案副本在选图里不可点，只能靠服务端代发进图请求）。
            if (GmCommandRules.ParseGmDungeon(gmText, out ushort gdDungeon, out byte gdDifficulty, out byte gdMode))
            {
                if (!character.selectedCharacterValid || character.dungeon.activeDungeonId != 0 || character.dungeon.dungeonLoadingPending)
                    return sendChat(0, "Dungeon command is only available in town.") ? DispatchResult.Continue : DispatchResult.Disconnect;

                // s318：站错城镇进副本会让 ACT8 客户端在进图完成后 ~1.5s 崩溃（19:14/19:38 在赫顿玛尔 town2 进洛兰 dungeon=1 双端崩；
                // 19:55 先 /gm move area 1 2 到艾尔文防线（洛兰入口）再进则双端存活；17:52 成功那次也在 town1 area2）。
                // 保护：目标副本不属于当前 (town, area) 时，先自动把角色送回该副本的入口城镇（town/*.twn [dungeon gate] → wdm [dungeon]）。
                if (GmDungeonTownRules.TryResolveEntry(services.Pvf, gdDungeon, out byte gdEntryTown, out byte gdEntryArea) &&
                    (character.selectedCharacter.Town != gdEntryTown || character.selectedCharacter.Area != gdEntryArea))
                {
                    byte gdFromTown = character.selectedCharacter.Town;
                    byte gdFromArea = character.selectedCharacter.Area;
                    bool gdInParty = services.Parties.Get(character.selectedActorId) is not null;
                    int gdPartyOnline = 0;
                    if (gdInParty && services.Parties.EntrySnapshot(services.Town, character.actorConnection, out PartyEntrySnapshot gdSnap))
                    {
                        foreach (PartyEntryMember gdMember in gdSnap.Members)
                            if (gdMember.Connection is not null) gdPartyOnline++;
                    }
                    if (gdPartyOnline > 1)
                    {
                        // 组队（>1 人在线）时只能挪自己：其他成员在别的城镇会被组队进图快照拒绝（why=member-area），直接拒绝并提示
                        DnfLog.Info("gm", $"GM dungeon direct entry: wrong area town={gdFromTown} area={gdFromArea} for dungeon={gdDungeon} (needs town={gdEntryTown} area={gdEntryArea}) party={gdPartyOnline} -> refused");
                        return sendChat(0, $"Dungeon {gdDungeon} belongs to town {gdEntryTown} area {gdEntryArea}; party members are not all there. Each member: /gm move area {gdEntryTown} {gdEntryArea}, then regroup.") ? DispatchResult.Continue : DispatchResult.Disconnect;
                    }
                    if (gdInParty)
                    {
                        byte leaveCode = services.Parties.Leave(services.Town, character.actorConnection);
                        character.party = services.Parties.Get(character.selectedActorId);
                        DnfLog.Info("gm", $"GM dungeon direct entry: left party before auto-relocate character={character.selectedCharacter.CharacterId} actor={character.selectedActorId} code={leaveCode}");
                    }
                    var gdMoveBody = new ByteBuffer(7);
                    gdMoveBody.U8(gdEntryTown);
                    gdMoveBody.U8(gdEntryArea);
                    gdMoveBody.U16(300);
                    gdMoveBody.U16(300);
                    gdMoveBody.U8(1);
                    var gdMoveReq = new WireFrame
                    {
                        Type = 1,
                        ProtocolId = (ushort)ClientCommand.SET_USER_AREA,
                        Body = gdMoveBody.Raw(),
                    };
                    DispatchResult gdMoved = Handle_SET_USER_AREA(gdMoveReq);
                    if (gdMoved != DispatchResult.Continue)
                        return gdMoved;
                    DnfLog.Info("gm", $"GM dungeon direct entry: auto-relocated character={character.selectedCharacter.CharacterId} dungeon={gdDungeon} from town={gdFromTown} area={gdFromArea} -> town={gdEntryTown} area={gdEntryArea}");
                }

                var gdBody = new ByteBuffer(4);
                gdBody.U16(gdDungeon);
                gdBody.U8(gdDifficulty);
                gdBody.U8(gdMode);
                var gdReq = new WireFrame
                {
                    Type = 1,
                    ProtocolId = (ushort)ClientCommand.SELECT_DUNGEON,
                    Body = gdBody.Raw(),
                };
                DnfLog.Info("gm", $"GM dungeon direct entry account={accountId} character={character.selectedCharacter.CharacterId} dungeon={gdDungeon} difficulty={gdDifficulty} mode={gdMode}");
                return Handle_SELECT_DUNGEON(gdReq);
            }

            if (GmCommandRules.ParseGmPremium(gmText, out ushort premKind, out uint premSeconds))
            {
                if (!character.selectedCharacterValid)
                    return DispatchResult.Continue;

                var terms = new AccountTrade
                {
                    AccountId = accountId,
                    RequireGm = true,
                    Premium = new PremiumPurchase(premKind, premSeconds),
                };
                var added = new List<CharacterItem>();
                var removed = new List<CharacterItem>();
                bool granted = services.Characters.TradeItems(
                                   character.selectedCharacter.CharacterId,
                                   [],
                                   [],
                                   [],
                                   0,
                                   0,
                                   [],
                                   added,
                                   removed,
                                   out _,
                                   terms) == StoreItemResult.Ok;

                if (granted && !syncPremiums(true))
                    return DispatchResult.Disconnect;

                return sendChat(0, granted ? "Account premium extended." : "Premium request rejected.")
                    ? DispatchResult.Continue
                    : DispatchResult.Disconnect;
            }

            if (!GmCommandRules.ParseGmCommand(gmText, out byte[] cmdBody))
            {
                return sendChat(
                    0,
                    "//level up|down | //levelto N | //grow N | //career G A | //clear skill | //add skill ID LV | //add item ID [N] | //add avatar ID [OPT] [DAYS] | //gold/coin/pvp/cera N | //pvprank 0..34 | //fatigue [N] | //quest ID | //kill monster | //revive | //hell | //luckpoint 0..100 | //upgrade success|fail|random | //next reinforce|amplify|rare | //creature exp N|fill N|evolution | //expert exp N | //guild level up|down | //move area T A | //premium blackdiamond|monarch|expert DAYS")
                    ? DispatchResult.Continue
                    : DispatchResult.Disconnect;
            }

            if (!syncGmMode())
                return DispatchResult.Disconnect;

            var command = new WireFrame
            {
                Type = 1,
                ProtocolId = (ushort)ClientCommand.DEBUG_COMMAND,
                Body = cmdBody,
            };
            return Handle_DEBUG_COMMAND(command);
        }

        var body = new ByteBuffer(8 + textWire.Length);
        body.U8(raw[0]);
        body.U16(character.selectedActorId);
        body.WireString(textWire);

        var notice = new WireFrame
        {
            ProtocolId = (ushort)ServerNotification.CHAT,
            Body = body.Raw(),
        };

        switch (raw[0])
        {
            case 2:
                if (!services.Parties.Chat(services.Town, character.actorConnection, notice) &&
                    character.dungeon.activeDungeonId != 0)
                {
                    // 单人地下城中客户端“一般(Gen.)”输入栏上报 chatType=2（地下城/队伍频道）；
                    // 玩家未组队时 Parties.Chat 无队伍可广播，需直接回发给本人以显示聊天记录与头顶气泡。
                    services.Town.Send(character.actorConnection, notice, character.selectedCharacter.CharacterId);
                }
                break;
            case 3:
                if (character.dungeon.activeDungeonId != 0)
                {
                    if (!services.Parties.Chat(services.Town, character.actorConnection, notice))
                        services.Town.Send(character.actorConnection, notice, character.selectedCharacter.CharacterId);
                }
                else
                {
                    services.Town.SendToArea(character.actorConnection, notice);
                }
                break;
            case 5:
                services.Pvp.Chat(services.Town, character.actorConnection, notice, false);
                break;
            case 9:
                services.Pvp.Chat(services.Town, character.actorConnection, notice, true);
                break;
            default:
                return DispatchResult.Continue;
        }

        return flushTownPresence() ? DispatchResult.Continue : DispatchResult.Disconnect;
    }

    internal DispatchResult Handle_CHANGE_EMOTION(WireFrame frame)
    {
        byte[] raw = frame.Body;
        bool sized = (raw.Length == 2 || raw.Length == 16) &&
                     ItemScriptSectionHelpers.AllZero(raw.AsSpan(Math.Min(2, raw.Length)));
        ushort emotion = sized ? BinaryHelpers.RdU16(raw.AsSpan(0, 2)) : ushort.MaxValue;
        bool saved = false;
        byte error = 3;

        if (character.selectedCharacterValid && sized && services.Pvf is not null)
        {
            List<ushort> allowed = EmotionRules.ReadEmotionIds(services.Pvf.ReadText("etc/emotionexpressiondata.etc"));
            error = 1;
            if (allowed.Contains(emotion))
                saved = services.Characters.SetEmotion(accountId, character.selectedCharacter.CharacterId, emotion);
        }

        var body = new ByteBuffer(3);
        body.U8(saved ? (byte)1 : (byte)0);
        if (saved)
            body.U16(emotion);
        else
            body.U8(error);

        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = (ushort)ClientCommand.CHANGE_EMOTION,
            Body = body.Raw(),
        };
        var codec = new WireCodec(services.Config.Mode);
        byte[] bytes = codec.EncodeServer(reply);
        if (!TcpServer.SendAll(client, bytes))
            return DispatchResult.Disconnect;

        if (saved)
        {
            character.selectedCharacter.Emotion = emotion;
            var info = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.USERINFO,
                Body = WorldAndPvpPackets.BuildCurrentCharacterInfo(
                    character.selectedCharacter,
                    character.selectedActorId,
                    services.Characters.ListItems(character.selectedCharacter.CharacterId),
                    services.ChannelServerGroup),
            };
            services.Town.Refresh(character.actorConnection, info.Body);
            byte[] packet = codec.EncodeServer(info);
            if (!TcpServer.SendAll(client, packet))
                return DispatchResult.Disconnect;
        }

        DnfLog.Info("server", $"Citris emotion character={character.selectedCharacter.CharacterId} value={emotion} persisted={(saved ? 1u : 0u)}");
        return DispatchResult.Continue;
    }

    internal DispatchResult sendMegaphone(byte type, ushort space, uint slot, string text, byte[]? rawTextWire = null)
    {
        DispatchResult Reject()
        {
            var reply = new WireFrame
            {
                Type = 1,
                ProtocolId = (ushort)ClientCommand.CHAT,
                Body = [0, 8],
            };
            return services.Town.Send(character.actorConnection, reply) && flushTownPresence()
                ? DispatchResult.Continue
                : DispatchResult.Disconnect;
        }

        if (space != 0 ||
            slot < 3 ||
            slot > 231 ||
            character.characterLease is null ||
            !character.characterLease.IsActive ||
            character.characterLease.CharacterId != character.selectedCharacter.CharacterId ||
            services.Pvf is null)
        {
            return Reject();
        }

        uint itemId = type == 13 ? 36u : type == 14 ? 37u : 1120u;
        if (type == 15 && !services.Characters.GmEnabled(accountId))
            return Reject();

        List<CharacterItem> items = services.Characters.ListItems(character.selectedCharacter.CharacterId);
        CharacterItem? item = null;
        foreach (CharacterItem candidate in items)
        {
            if (candidate.Space == space && candidate.SlotIndex == slot && candidate.ItemKey == itemId)
            {
                item = candidate;
                break;
            }
        }

        if (item is null ||
            item.ItemCount == 0 ||
            (item.ExpiresAt != 0 && item.ExpiresAt <= UnixNow()))
        {
            return Reject();
        }

        if (!PvfScriptHelpers.FindListPath(services.Pvf.ReadText("stackable/stackable.lst"), itemId, out string path))
            return Reject();

        var fields = QuestRules.ReadQuestFields(services.Pvf.ReadText("stackable/" + PvfScriptHelpers.LowerPath(path)));
        IReadOnlyList<string> kind = QuestRules.QuestValues(fields, "[stackable type]");
        if (!QuestRules.QuestNumbers(fields, "[minimum level]", out List<int> minimum) ||
            minimum.Count != 1 ||
            minimum[0] < 0 ||
            character.selectedCharacter.Level < minimum[0] ||
            kind.Count == 0 ||
            (kind[0] != "`[waste]`" && kind[0] != "`[unlimited waste]`"))
        {
            return Reject();
        }

        var delivered = new List<CharacterItem>();
        var consumed = new List<CharacterItem>();
        if (kind[0] != "`[unlimited waste]`" &&
            services.Characters.TradeItems(
                character.selectedCharacter.CharacterId,
                [item],
                [1],
                [],
                0,
                0,
                [],
                delivered,
                consumed,
                out _) != StoreItemResult.Ok)
        {
            return Reject();
        }

        byte[] nameBytes = SocialSessionHelpers.EncodeWireBytes(character.selectedCharacter.Name, 30);
        // 优先透传客户端原始多字节编码（兼容 CP936 简中 / CP949 韩文 / CP950 繁中 / CP932 日文，避免跨代码页重编码乱码）
        byte[] textBytes = rawTextWire is { Length: > 0 and < 256 }
            ? rawTextWire
            : SocialSessionHelpers.EncodeWireBytes(text, 256);

        var body = new ByteBuffer(12 + nameBytes.Length + textBytes.Length);
        body.U8(type);
        body.U8(channelId);
        body.U16(character.selectedActorId);
        body.WireString(nameBytes);
        body.WireString(textBytes);

        var notice = new WireFrame
        {
            ProtocolId = (ushort)ServerNotification.MEGAPHONE,
            Body = body.Raw(),
        };
        services.Town.BroadcastOnline(notice, type == 14 ? channelId : -1);

        if (consumed.Count > 0)
        {
            CharacterItem remaining = item.Clone();
            remaining.ItemCount--;
            if (remaining.ItemCount == 0)
                remaining.ItemKey = uint.MaxValue;

            var inventory = new WireFrame
            {
                ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
                Body = InventoryPackets.BuildInventorySync(0, [remaining]),
            };
            if (!services.Town.Send(character.actorConnection, inventory))
                return DispatchResult.Disconnect;
        }

        return flushTownPresence() ? DispatchResult.Continue : DispatchResult.Disconnect;
    }

    private const uint DnfAdminTitleItemId = 26058u;

    private static bool TryParseAsciiNonNegativeInt(string token, uint max, out uint value)
    {
        value = 0;
        if (string.IsNullOrEmpty(token) || token.Length > 10)
            return false;

        ulong acc = 0;
        for (int i = 0; i < token.Length; i++)
        {
            char c = token[i];
            if (c < '0' || c > '9')
                return false;
            acc = acc * 10UL + (uint)(c - '0');
            if (acc > max)
                return false;
        }

        value = (uint)acc;
        return true;
    }

    private bool IsBusyOutsidePlainTown()
    {
        byte chType = services.Channels.ChannelType(channelId);
        bool pvpChannel = (chType >= 4 && chType <= 10) || chType == 13;
        return !character.areaInitialized ||
               character.tutorialActive ||
               character.dungeon.activeDungeonId != 0 ||
               character.dungeon.dungeonLoadingPending ||
               character.dungeon.siegeFight is not null ||
               pvpChannel ||
               services.Pvp.Contains(character.actorConnection) ||
               services.Trades.Contains(character.actorConnection) ||
               services.Stores.Contains(character.actorConnection) ||
               services.Enchants.Contains(character.actorConnection) ||
               character.disjointShop.Open;
    }

    private bool TryHandlePlayerShortcut(string trimmedText, out DispatchResult result)
    {
        result = DispatchResult.Continue;
        if (string.IsNullOrEmpty(trimmedText))
            return false;

        // 60ACT8 客户端把以 '/' 开头的聊天当本地命令吞掉（实测 "//avopt ..." 根本不会发到服务端），
        // 因此除 "//cmd" 外也接受不带斜杠的裸命令（如 "avopt list" / "avopt 3"），服务端拦截后不会广播出去。
        string normalized = trimmedText;
        if (!normalized.StartsWith("//", StringComparison.Ordinal))
        {
            if (!normalized.Equals("avopt", StringComparison.OrdinalIgnoreCase) &&
                !normalized.StartsWith("avopt ", StringComparison.OrdinalIgnoreCase) &&
                !normalized.Equals("avdel", StringComparison.OrdinalIgnoreCase) &&
                !normalized.StartsWith("avdel ", StringComparison.OrdinalIgnoreCase))
                return false;
            normalized = "//" + normalized;
        }

        string[] parts = normalized.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            return false;

        string command = parts[0].ToLowerInvariant();
        if (command is not ("//pl" or "//hirokun" or "//mscp" or "//style" or "//tech" or "//technic" or "//avopt" or "//avdel"))
            return false;

        if (!HasValidSelectedCharacterLease())
        {
            result = DispatchResult.Continue;
            return true;
        }

        result = command switch
        {
            "//pl" => HandlePlayerShortcutFatigue(parts),
            "//hirokun" => HandlePlayerShortcutAdminTitle(parts),
            "//mscp" => HandlePlayerShortcutPrepareQuests(parts),
            "//avopt" => HandlePlayerShortcutAvatarOption(parts),
            "//avdel" => HandlePlayerShortcutAvatarDelete(parts),
            _ => HandlePlayerShortcutScoreLock(command, parts),
        };
        return true;
    }

    /// <summary>
    /// avdel —— 删除装扮（BUG-024 替代通道）：60ACT8 客户端装扮栏不支持拖出丢弃（拖出装扮栏不发 DELETE_ITEM 帧，
    /// 服务端侧已放宽 space==1 可丢弃但客户端无此入口）。玩家在聊天框输入 avdel 槽位号，由服务端删除 space=1
    /// 指定槽位（0..104）的装扮，并下发 DELETE_ITEM 回复 + UPDATE_ITEM_LIST 墓碑同步客户端。
    /// </summary>
    private DispatchResult HandlePlayerShortcutAvatarDelete(string[] parts)
    {
        if (parts.Length != 2 || !TryParseAsciiNonNegativeInt(parts[1], 104, out uint slot))
        {
            return sendChat(0, "用法：聊天框输入 avdel 槽位号（0-104，装扮栏格子从左到右、从上到下从 0 开始数）")
                ? DispatchResult.Continue
                : DispatchResult.Disconnect;
        }

        if (!character.selectedCharacterValid)
            return DispatchResult.Continue;

        if (character.dungeon.activeDungeonId != 0 || character.dungeon.dungeonLoadingPending)
        {
            return sendChat(0, "请在城镇安全区使用 avdel 删除装扮")
                ? DispatchResult.Continue
                : DispatchResult.Disconnect;
        }

        long cid = character.selectedCharacter.CharacterId;
        CharacterItem? target = null;
        foreach (CharacterItem it in services.Characters.ListItems(cid))
        {
            if (it.Space == 1 && it.SlotIndex == slot)
            {
                target = it;
                break;
            }
        }

        if (target is null)
        {
            return sendChat(0, $"装扮槽位 {slot} 没有装扮")
                ? DispatchResult.Continue
                : DispatchResult.Disconnect;
        }

        uint amount = target.ItemCount == 0 ? 1u : target.ItemCount;
        var delivered = new List<CharacterItem>();
        var consumed = new List<CharacterItem>();
        StoreItemResult result = services.Characters.TradeItems(
            cid,
            [target],
            [amount],
            [],
            0,
            0,
            [],
            delivered,
            consumed,
            out _);
        if (result != StoreItemResult.Ok)
        {
            return sendChat(0, $"删除失败（{result}）")
                ? DispatchResult.Continue
                : DispatchResult.Disconnect;
        }

        var codec = new WireCodec(services.Config.Mode);
        var packets = new List<byte>();

        // 与 Handle_DELETE_ITEM 成功回复同构：[u8 ok=1][u8 space][u8 count][u16 slot][u32 itemKey]
        var replyBody = new ByteBuffer(8);
        replyBody.U8(1);
        replyBody.U8(1);
        replyBody.U8(1);
        replyBody.U16((ushort)slot);
        replyBody.U32(target.ItemKey);
        packets.AddRange(codec.EncodeServer(new WireFrame
        {
            Type = 1,
            ProtocolId = (ushort)ClientCommand.DELETE_ITEM,
            Body = replyBody.Raw(),
        }));

        CharacterItem tomb = target.Clone();
        tomb.ItemKey = uint.MaxValue;
        tomb.ItemCount = 0;
        packets.AddRange(codec.EncodeServer(new WireFrame
        {
            Type = 0,
            ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
            Body = InventoryPackets.BuildInventorySync(1, [tomb]),
        }));

        if (!TcpServer.SendAll(client, packets.ToArray()))
            return DispatchResult.Disconnect;

        DnfLog.Info(
            "server",
            $"Player shortcut avdel character={cid} space=1 slot={slot} item={target.ItemKey} committed=1");

        return sendChat(0, $"已删除装扮（槽位 {slot}，物品 {target.ItemKey}）")
            ? DispatchResult.Continue
            : DispatchResult.Disconnect;
    }

    /// <summary>
    /// //avopt —— 装扮属性定选（可选覆盖）：[cera package] 固定礼包客户端本来就有「装扮套装属性设置」窗口，
    /// 不需要它；只对不弹窗的随机礼包（[cera booster]）有用：未指定（-1）时按礼包权重随机，指定 N 后
    /// 买到/开到的不弹窗装扮统一用 N 号属性。
    /// </summary>
    private DispatchResult HandlePlayerShortcutAvatarOption(string[] parts)
    {
        if (parts.Length == 1)
        {
            string current = character.avatarPreferredOption switch
            {
                -1 => "未指定（默认：固定礼包用客户端属性设置窗口，随机礼包按权重随机）",
                -2 => "随机（按礼包权重）",
                _ => $"{character.avatarPreferredOption} 号",
            };
            return sendChat(0, $"当前定选装扮属性：{current}。用法：聊天框输入 avopt list 查看可选项，avopt 序号(0-99) 指定，avopt random 随机，avopt -1 恢复默认")
                ? DispatchResult.Continue
                : DispatchResult.Disconnect;
        }

        if (parts.Length == 2 && parts[1] is "list" or "l" or "?")
            return SendAvatarOptionList();

        if (parts.Length == 2 && parts[1] is "random" or "r" or "rand")
        {
            character.avatarPreferredOption = -2;
            DnfLog.Info("server", $"Citris avatar preferred option character={character.selectedCharacter.CharacterId} option=random(-2)");
            return sendChat(0, "装扮属性已设为随机：随机礼包按礼包自带权重随机发放。")
                ? DispatchResult.Continue
                : DispatchResult.Disconnect;
        }

        if (parts.Length != 2 || !int.TryParse(parts[1], out int option) || option < -1 || option > 99)
        {
            return sendChat(0, "用法：聊天框输入 avopt list 查看可选项，avopt 0-99 指定属性序号，avopt random 随机，avopt -1 恢复默认")
                ? DispatchResult.Continue
                : DispatchResult.Disconnect;
        }

        character.avatarPreferredOption = option;
        DnfLog.Info("server", $"Citris avatar preferred option character={character.selectedCharacter.CharacterId} option={option}");
        return sendChat(0, option < 0
                ? "装扮属性已恢复默认：固定礼包用客户端「装扮套装属性设置」窗口，随机礼包按权重随机。"
                : $"装扮属性已定为 {option} 号：之后购买/开启不弹属性窗的随机礼包装扮都用该属性（超出该部位可选范围时取最后一项）")
            ? DispatchResult.Continue
            : DispatchResult.Disconnect;
    }

    /// <summary>//avopt list：按最近一次购买的相关礼包，列出礼包内每件可选属性装扮的序号→属性文案。</summary>
    private DispatchResult SendAvatarOptionList()
    {
        uint goodsItem = character.avatarOptionPromptGoods;
        List<AvatarOptionPart> parts = goodsItem != 0 ? AvatarOptionGateRules.CollectParts(services, goodsItem) : [];
        if (parts.Count == 0)
        {
            return sendChat(0, "请先在商城购买一次「带可选属性装扮的礼包」（如 野生力量套装 / 福包），再在聊天框输入 avopt list 查看该礼包的可选属性表。")
                ? DispatchResult.Continue
                : DispatchResult.Disconnect;
        }

        if (!sendChat(0, $"该礼包共有 {parts.Count} 件可选属性装扮（序号从 0 起，聊天框输入 avopt 序号 定选）："))
            return DispatchResult.Disconnect;

        for (int p = 0; p < parts.Count; p++)
        {
            AvatarOptionPart part = parts[p];
            var sb = new StringBuilder();
            sb.Append($"[{p + 1}]{part.PartName}#{part.Item}({part.Options.Count}项): ");
            int lineLen = sb.Length;
            for (int i = 0; i < part.Options.Count; i++)
            {
                string label = part.Options[i];
                if (label.Length > 16)
                    label = label[..16];
                string entry = $"{i}={label}";
                if (lineLen + entry.Length + 2 > 88)
                {
                    if (!sendChat(0, sb.ToString()))
                        return DispatchResult.Disconnect;
                    sb.Clear();
                    sb.Append("    ");
                    lineLen = 4;
                }
                sb.Append(entry).Append("  ");
                lineLen += entry.Length + 2;
            }
            if (sb.Length > 4 && !sendChat(0, sb.ToString()))
                return DispatchResult.Disconnect;
        }
        return DispatchResult.Continue;
    }

    private DispatchResult HandlePlayerShortcutFatigue(string[] parts)
    {
        if (!services.Characters.Get(accountId, character.selectedCharacter.Slot, out CharacterRecord current))
            return DispatchResult.Disconnect;

        ushort maximum = current.MaxFatigue;
        if (parts.Length != 2 || !TryParseAsciiNonNegativeInt(parts[1], maximum, out uint remaining))
        {
            return sendChat(0, $"Usage: //pl 0-{maximum}")
                ? DispatchResult.Continue
                : DispatchResult.Disconnect;
        }

        long today = ExperienceAndFatigueRules.CurrentGameDay();
        if (!services.Characters.SetRemainingFatigue(current.CharacterId, (ushort)remaining, today, out ushort actualMax))
        {
            return sendChat(0, $"Usage: //pl 0-{maximum}")
                ? DispatchResult.Continue
                : DispatchResult.Disconnect;
        }

        if (!syncFatigue(inDungeonRoom: false, forceSend: true))
            return DispatchResult.Disconnect;

        services.Town.UpdateStatus(
            character.actorConnection,
            character.selectedCharacter.Fatigue,
            character.selectedCharacter.Stamina);

        DnfLog.Info(
            "server",
            $"Player shortcut //pl character={current.CharacterId} remaining={remaining}/{actualMax}");

        return sendChat(0, $"Fatigue: {remaining}/{actualMax}")
            ? DispatchResult.Continue
            : DispatchResult.Disconnect;
    }

    private DispatchResult HandlePlayerShortcutAdminTitle(string[] parts)
    {
        if (parts.Length != 1 || IsBusyOutsidePlainTown())
        {
            return sendChat(0, "Use //hirokun in town with other activities closed.")
                ? DispatchResult.Continue
                : DispatchResult.Disconnect;
        }

        if (services.Pvf is null ||
            !ItemRewardGrantRules.MakeItemRewardGrant(services, DnfAdminTitleItemId, 1u, out QuestItemGrant titleGrant))
        {
            return sendChat(0, "No space for the DNF Administrator title.")
                ? DispatchResult.Continue
                : DispatchResult.Disconnect;
        }

        // 确保领取后可直接穿戴，无需解封。
        titleGrant.Item.Sealed = false;

        var delivered = new List<CharacterItem>();
        StoreItemResult grantResult = services.Characters.GrantUniqueItem(
            character.selectedCharacter.CharacterId,
            titleGrant,
            delivered,
            out bool alreadyOwned);

        if (alreadyOwned)
        {
            return sendChat(0, "You already own the DNF Administrator title.")
                ? DispatchResult.Continue
                : DispatchResult.Disconnect;
        }

        if (grantResult != StoreItemResult.Ok)
        {
            return sendChat(0, "No space for the DNF Administrator title.")
                ? DispatchResult.Continue
                : DispatchResult.Disconnect;
        }

        var rows = new List<CharacterItem>();
        foreach (CharacterItem item in services.Characters.ListItems(character.selectedCharacter.CharacterId))
        {
            foreach (CharacterItem changed in delivered)
            {
                if (item.Space == changed.Space && item.SlotIndex == changed.SlotIndex)
                {
                    rows.Add(item);
                    break;
                }
            }
        }

        if (rows.Count > 0)
        {
            var update = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
                Body = InventoryPackets.BuildInventorySync(0, rows),
            };
            byte[] updBytes = new WireCodec(services.Config.Mode).EncodeServer(update);
            if (!TcpServer.SendAll(client, updBytes))
                return DispatchResult.Disconnect;
        }

        DnfLog.Info(
            "server",
            $"Player shortcut //hirokun character={character.selectedCharacter.CharacterId} title={DnfAdminTitleItemId}");

        return sendChat(0, "DNF Administrator title received.")
            ? DispatchResult.Continue
            : DispatchResult.Disconnect;
    }

    private DispatchResult HandlePlayerShortcutPrepareQuests(string[] parts)
    {
        if (parts.Length != 1 || IsBusyOutsidePlainTown())
        {
            return sendChat(0, "Use //mscp in town with other activities closed.")
                ? DispatchResult.Continue
                : DispatchResult.Disconnect;
        }

        if (services.Pvf is null)
            return sendChat(0, "Quests ready: 0/0") ? DispatchResult.Continue : DispatchResult.Disconnect;

        if (!services.Characters.Get(accountId, character.selectedCharacter.Slot, character.selectedCharacter))
            return DispatchResult.Disconnect;

        long cid = character.selectedCharacter.CharacterId;
        string questList = services.Pvf.ReadText("quest/quest.lst");
        var reserved = new Dictionary<uint, ulong>();
        var changedSlots = new HashSet<(byte Space, uint Slot)>();
        var readyQuestIds = new List<ushort>();
        bool anyCurrencyChanged = false;
        int readyCount = 0;
        int totalCount = character.selectedCharacter.Quests.Count;

        List<QuestItemGrant>? BuildSeekingGrants(uint itemId, uint missingCount)
        {
            ItemDefinition rule = services.ResolveItemDefinition(itemId);
            if (!rule.Valid || rule.Space != 0 || missingCount == 0)
                return null;

            var list = new List<QuestItemGrant>();
            if (rule.Stackable)
            {
                uint limit = Math.Max(1u, rule.StackLimit);
                uint left = missingCount;
                while (left > 0)
                {
                    if (list.Count >= 100)
                        return null;
                    uint chunk = Math.Min(left, limit);
                    if (!ItemRewardGrantRules.MakeItemRewardGrant(services, itemId, chunk, out QuestItemGrant grant))
                        return null;
                    list.Add(grant);
                    left -= chunk;
                }
                return list;
            }

            if (!ItemRewardGrantRules.AppendItemRewardGrants(services, itemId, missingCount, list))
                return null;
            return list;
        }

        for (int i = 0; i < character.selectedCharacter.Quests.Count; i++)
        {
            CharacterQuest active = character.selectedCharacter.Quests[i];
            if (!DungeonLoader.FindListPath(questList, active.Id, out string questPath))
                continue;

            string questScript = services.Pvf.ReadText("quest/" + DungeonLoader.LowerPath(questPath));
            if (!QuestRules.ReadQuestDefinition(QuestRules.ReadQuestFields(questScript), out QuestDefinition definition))
                continue;

            if (definition.Type == 0)
            {
                var needs = new Dictionary<uint, ulong>();
                for (int t = 0; t + 1 < definition.Targets.Count; t += 2)
                {
                    uint id = (uint)definition.Targets[t];
                    uint count = (uint)definition.Targets[t + 1];
                    if (count == 0)
                        continue;
                    needs[id] = needs.GetValueOrDefault(id) + count;
                }

                var targets = new List<(uint Id, ulong TargetTotal)>(needs.Count);
                foreach (var kv in needs)
                    targets.Add((kv.Key, reserved.GetValueOrDefault(kv.Key) + kv.Value));

                var delivered = new List<CharacterItem>();
                StoreItemResult supplyResult = services.Characters.SupplyQuestProofs(
                    cid,
                    targets,
                    BuildSeekingGrants,
                    out uint newGold,
                    out uint newWinPoints,
                    out bool currencyChanged,
                    delivered);

                if (supplyResult != StoreItemResult.Ok)
                    continue;

                foreach (var kv in needs)
                    reserved[kv.Key] = reserved.GetValueOrDefault(kv.Key) + kv.Value;

                if (currencyChanged)
                {
                    anyCurrencyChanged = true;
                    character.selectedCharacter.Gold = newGold;
                    character.selectedCharacter.WinPoints = newWinPoints;
                }

                foreach (CharacterItem item in delivered)
                    changedSlots.Add((item.Space, item.SlotIndex));

                if (active.Progress != 0)
                {
                    if (!services.Characters.SetQuestProgress(cid, active.Id, active.Progress, 0))
                        return DispatchResult.Disconnect;
                    active.Progress = 0;
                    character.selectedCharacter.Quests[i] = active;
                }

                readyCount++;
                readyQuestIds.Add(active.Id);
            }
            else if (definition.Type is 1 or 2 or 3 or 4 or 5 or 6)
            {
                if (active.Progress != 0)
                {
                    if (!services.Characters.SetQuestProgress(cid, active.Id, active.Progress, 0))
                        return DispatchResult.Disconnect;
                    active.Progress = 0;
                    character.selectedCharacter.Quests[i] = active;
                }

                readyCount++;
                readyQuestIds.Add(active.Id);
            }
        }

        var codec = new WireCodec(services.Config.Mode);
        if (anyCurrencyChanged)
        {
            var currencyUpdate = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
                Body = InventoryPackets.BuildInventorySync(0, InventoryPackets.CharacterCurrencyItems(character.selectedCharacter)),
            };
            byte[] currBytes = codec.EncodeServer(currencyUpdate);
            if (!TcpServer.SendAll(client, currBytes))
                return DispatchResult.Disconnect;
        }

        if (changedSlots.Count > 0)
        {
            var updatedRows = new List<CharacterItem>();
            foreach (CharacterItem row in services.Characters.ListItems(cid))
            {
                if (row.Space == 0 && changedSlots.Contains((row.Space, row.SlotIndex)))
                    updatedRows.Add(row);
            }

            if (updatedRows.Count > 0)
            {
                var itemUpdate = new WireFrame
                {
                    Type = 0,
                    ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
                    Body = InventoryPackets.BuildInventorySync(0, updatedRows),
                };
                byte[] itemBytes = codec.EncodeServer(itemUpdate);
                if (!TcpServer.SendAll(client, itemBytes))
                    return DispatchResult.Disconnect;
            }
        }

        foreach (ushort questId in readyQuestIds)
        {
            var trigBody = new ByteBuffer(7);
            trigBody.U8(1);
            trigBody.U16(questId);
            trigBody.U32(0);
            var trigReply = new WireFrame
            {
                Type = 1,
                ProtocolId = (ushort)ClientCommand.SET_QUEST_TRIGGER,
                Body = trigBody.Raw(),
            };
            byte[] trigBytes = codec.EncodeServer(trigReply);
            if (!TcpServer.SendAll(client, trigBytes))
                return DispatchResult.Disconnect;
        }

        DnfLog.Info(
            "server",
            $"Player shortcut //mscp character={cid} ready={readyCount}/{totalCount} slots={changedSlots.Count}");

        return sendChat(0, $"Quests ready: {readyCount}/{totalCount}")
            ? DispatchResult.Continue
            : DispatchResult.Disconnect;
    }

    private DispatchResult HandlePlayerShortcutScoreLock(string command, string[] parts)
    {
        if (character.dungeon.activeDungeonId == 0 ||
            character.dungeon.dungeonLoadingPending ||
            character.dungeon.towerFloor != 0 ||
            character.dungeon.World().Altar is not null)
        {
            return sendChat(0, "Score locks apply only during the current dungeon.")
                ? DispatchResult.Continue
                : DispatchResult.Disconnect;
        }

        int value = 70;
        if (parts.Length > 1)
        {
            if (parts.Length != 2 || !TryParseAsciiNonNegativeInt(parts[1], 70u, out uint parsed))
            {
                return sendChat(0, "Score must be 0-70.")
                    ? DispatchResult.Continue
                    : DispatchResult.Disconnect;
            }
            value = (int)parsed;
        }

        string metric;
        if (command == "//style")
        {
            character.dungeon.lockedStyleScore = value;
            metric = "style";
        }
        else
        {
            character.dungeon.lockedTechnicScore = value;
            metric = "tech";
        }

        DnfLog.Info(
            "server",
            $"Player shortcut {command} character={character.selectedCharacter.CharacterId} dungeon={character.dungeon.activeDungeonId} {metric}={value}");

        return sendChat(0, $"{metric}: {value} (this dungeon)")
            ? DispatchResult.Continue
            : DispatchResult.Disconnect;
    }
}
