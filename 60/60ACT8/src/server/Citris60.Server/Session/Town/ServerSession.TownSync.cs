using System.Text;

namespace Citris60.Server;

/// <summary>
/// 会话进入城镇、外观刷新、跨玩家排空投递与在线 GM 指令冲刷
/// （1:1 对应 C++ session/town_sync.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    internal bool enterTownPresence(bool bootstrapParty = true)
    {
        ulong started = TickMs();
        if (!character.selectedCharacterValid || character.actorConnection is null || services.Pvf is null)
            return false;

        if (!services.Characters.ReadVillageSiegeGhost(
                character.selectedCharacter.CharacterId,
                out long ghostUntil))
        {
            return false;
        }
        character.selectedCharacter.VillageSiegeGhostUntil = ghostUntil;

        CharacterRecord selected = character.selectedCharacter;
        var state = new TownPresenceState
        {
            VillageSiegeGhost = selected.VillageSiegeGhostUntil > UnixNow(),
            Channel = channelId,
            Town = selected.Town,
            Area = selected.Area,
            X = selected.X,
            Y = selected.Y,
            Direction = selected.Direction,
            AccountId = accountId,
            CharacterId = selected.CharacterId,
            Slot = selected.Slot,
            Name = selected.Name,
            Fatigue = selected.Fatigue,
            Stamina = selected.Stamina,
            Network = peerAddress,
        };

        Dictionary<uint, string> towns = PvfScriptHelpers.ParseItemList(services.Pvf.ReadText("town/town.lst"));
        byte privateArea = byte.MaxValue;
        if (towns.TryGetValue(selected.Town, out string? townPath) &&
            PvfScriptHelpers.TownLoginArea(services.Pvf.ReadText("town/" + townPath), out privateArea) &&
            selected.Area == privateArea)
        {
            state.PrivateOwner = selected.CharacterId;
        }

        state.Identity = WorldAndPvpPackets.BuildCurrentCharacterInfo(
            selected,
            character.selectedActorId,
            services.Characters.ListItems(selected.CharacterId),
            services.ChannelServerGroup);

        bool entered = services.Town.Enter(character.actorConnection, state);
        if (entered)
        {
            services.MentorDefinitions();
            if (!character.mentorOnlineAnnounced)
            {
                if (!services.Mentors.Presence(services, character.actorConnection, true) ||
                    !syncFriends(true) ||
                    !syncGuild() ||
                    !GuildPresence.NotifyGuildPresence(services, character.actorConnection, true))
                {
                    return false;
                }
                character.mentorOnlineAnnounced = true;
            }

            // 完整公会信息包含上线公告，切图时不得重播；公会变更由下方 TakeGuildChanged 处理。
            services.Stores.List(services, character.actorConnection);
            services.DisjointShops.List(services, character.actorConnection);

            // Citris 收到队伍列表会对未变动的队伍重弹等级差提示，仅首次进城主动下发。
            if (bootstrapParty)
                services.Parties.SendList(services.Town, character.actorConnection);

            services.Town.Send(
                character.actorConnection,
                WorldAndPvpPackets.BuildPvpRecord(selected, GmCommandRules.ReadPvpProgress(services.Pvf)));

            byte type = services.Channels.ChannelType(channelId);
            if ((type >= 4 && type <= 10) || type == 13)
                services.Pvp.List(services.Town, character.actorConnection);
        }

        bool flushed = entered && flushTownPresence();
        bool ok = flushed && syncVillageSiege(true);
        if (!ok)
        {
            DnfLog.Err(
                "server",
                $"town entry synchronization failed actor={character.selectedActorId} " +
                $"entered={(entered ? 1u : 0u)} flushed={(flushed ? 1u : 0u)}");
        }

        DnfLog.Info(
            "server",
            $"Citris town presence actor={character.selectedActorId} channel={channelId} " +
            $"town={selected.Town} area={selected.Area} private={(selected.Area == privateArea ? 1u : 0u)} " +
            $"ok={(ok ? 1u : 0u)} elapsed_ms={TickMs() - started} tick={started}");
        return ok;
    }

    internal void refreshTownPresence(bool includeSelf = false)
    {
        if (!character.selectedCharacterValid ||
            character.actorConnection is null ||
            character.dungeon.activeDungeonId != 0)
        {
            return;
        }

        var identity = new WireFrame
        {
            ProtocolId = (ushort)ServerNotification.USERINFO,
            Body = WorldAndPvpPackets.BuildCurrentCharacterInfo(
                character.selectedCharacter,
                character.selectedActorId,
                services.Characters.ListItems(character.selectedCharacter.CharacterId),
                services.ChannelServerGroup),
        };
        services.Town.Refresh(character.actorConnection, identity.Body);

        if (includeSelf)
        {
            services.Town.Send(character.actorConnection, identity);
            // Identity 会用仅含外观的数据重建穿戴时装对象，必须紧跟完整角色详情（含徽章插槽数据）。
            if (services.Characters.Get(accountId, character.selectedCharacter.Slot, out CharacterRecord current))
            {
                var detail = new WireFrame
                {
                    ProtocolId = (ushort)ServerNotification.USERINFO,
                    Body = WorldAndPvpPackets.BuildCharacterDetails(
                        current,
                        character.selectedActorId,
                        services.Characters.ListItems(current.CharacterId),
                        channelId),
                };
                services.Town.Send(character.actorConnection, detail);
            }
        }
    }

    internal bool flushTownPresence()
    {
        bool Fail(string tag)
        {
            DnfLog.Warn(
                "server",
                $"Citris flushTownPresence fail at {tag} actor={(character.selectedCharacterValid ? character.selectedActorId : 0)}");
            return false;
        }

        if (character.selectedCharacterValid && character.actorConnection is { } actorConn)
        {
            if (actorConn.DisjointForceClosed)
            {
                actorConn.DisjointForceClosed = false;
                character.disjointShop = new DisjointShopState();
            }

            if (actorConn.DisjointUpdated)
            {
                actorConn.DisjointUpdated = false;
                if (!services.Characters.Get(accountId, character.selectedCharacter.Slot, character.selectedCharacter) ||
                    !syncExpertProgress())
                {
                    return Fail("disjoint-updated");
                }
            }
        }

        if (character.selectedCharacterValid && services.Town.TakeGuildChanged(character.actorConnection))
        {
            if (!services.Characters.Get(accountId, character.selectedCharacter.Slot, out CharacterRecord current) ||
                current.CharacterId != character.selectedCharacter.CharacterId)
            {
                return Fail("guild-changed-get");
            }

            if (character.selectedCharacter.Gold != current.Gold)
            {
                character.selectedCharacter.Gold = current.Gold;
                var money = new WireFrame
                {
                    ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
                    Body = InventoryPackets.BuildCharacterInventorySync(
                        0,
                        current,
                        services.Characters.ListItems(current.CharacterId)),
                };
                if (!services.Town.Send(character.actorConnection, money, current.CharacterId))
                    return Fail("guild-changed-money");
            }

            character.selectedCharacter.GuildId = current.GuildId;
            character.selectedCharacter.GuildName = current.GuildName;
            character.selectedCharacter.GuildLevel = current.GuildLevel;

            List<GuildSkillLevel> previous = character.selectedCharacter.GuildSkills;
            bool changed = !GuildSkillsEqual(previous, current.GuildSkills);
            bool suppressSkillInfo = character.suppressNextGuildSkillInfo;
            character.suppressNextGuildSkillInfo = false;
            character.selectedCharacter.GuildSkills = [.. current.GuildSkills];
            if (changed && !suppressSkillInfo)
            {
                var skills = new WireFrame
                {
                    ProtocolId = (ushort)ServerNotification.CITRIS_NOTIFICATION_19,
                    Body = WorldAndPvpPackets.BuildSkillInfo(character.selectedCharacter),
                };
                if (!services.Town.Send(character.actorConnection, skills, current.CharacterId))
                    return Fail("guild-changed-skills");
            }

            refreshTownPresence(true);
            if (!syncGuild())
                return Fail("guild-changed-syncguild");
        }

        if (character.selectedCharacterValid &&
            services.Town.TakeFriendsChanged(character.actorConnection) &&
            !syncFriends())
        {
            return Fail("friends-changed");
        }

        if (character.selectedCharacterValid &&
            services.Town.TakeGuildRosterChanged(character.actorConnection) &&
            !syncGuildMembers(character.guildRosterAll))
        {
            return Fail("guild-roster-changed");
        }

        var packets = new List<WireFrame>();
        if (!services.Town.Drain(character.actorConnection, packets))
            return Fail("drain");
        if (packets.Count > 0)
        {
            DnfLog.Info(
                "server",
                $"Citris flushTownPresence drain packets={packets.Count} actor={character.selectedActorId} " +
                $"conn={(character.actorConnection is null ? 0u : 1u)}");
            var drainDetail = new StringBuilder();
            foreach (WireFrame dp in packets)
            {
                if (drainDetail.Length > 0)
                    drainDetail.Append(" | ");
                drainDetail.Append(dp.Type).Append(':').Append(dp.ProtocolId).Append(':').Append(dp.Body.Length);
            }
            DnfLog.Info(
                "server",
                $"Citris flushTownPresence drain detail actor={character.selectedActorId} {drainDetail}");
        }

        var codec = new WireCodec(services.Config.Mode);
        foreach (WireFrame packet in packets)
        {
            if (packet.Type == 0 && packet.ProtocolId == 48 && character.selectedCharacterValid)
            {
                if (!services.Characters.Get(accountId, character.selectedCharacter.Slot, out CharacterRecord current) ||
                    current.CharacterId != character.selectedCharacter.CharacterId)
                {
                    return Fail("packet48-get");
                }

                CharacterRecord selected = character.selectedCharacter;
                selected.PvpExperience = current.PvpExperience;
                selected.PvpGrade = current.PvpGrade;
                selected.PvpWins = current.PvpWins;
                selected.PvpLosses = current.PvpLosses;
                selected.PvpDraws = current.PvpDraws;
                selected.WinPoints = current.WinPoints;
            }

            if ((packet.ProtocolId == 13 || (packet.Type == 0 && (packet.ProtocolId == 76 || packet.ProtocolId == 82))) &&
                character.selectedCharacterValid)
            {
                if (!services.Characters.Get(accountId, character.selectedCharacter.Slot, out CharacterRecord current) ||
                    current.CharacterId != character.selectedCharacter.CharacterId)
                {
                    return Fail("packet13-get");
                }

                character.selectedCharacter.Gold = current.Gold;
                if (packet.ProtocolId == 76)
                {
                    character.selectedCharacter.Fatigue = current.Fatigue;
                    character.selectedCharacter.UsedFatigue = current.UsedFatigue;
                }
            }

            byte[] bytes = codec.EncodeServer(packet);
            ulong sendStarted = TickMs();
            bool sent = TcpServer.SendAll(client, bytes);
            ulong sendElapsed = TickMs() - sendStarted;
            if (!sent || sendElapsed >= 100)
            {
                DnfLog.Warn(
                    "server",
                    $"Citris queued send actor={character.selectedActorId} character={character.selectedCharacter.CharacterId} " +
                    $"type={packet.Type} opcode={packet.ProtocolId} bytes={bytes.Length} " +
                    $"sent={(sent ? 1u : 0u)} elapsed_ms={sendElapsed} tick={sendStarted}");
            }
            if (!sent)
                return Fail($"sendall type={packet.Type} opcode={packet.ProtocolId}");

            if (packet.Type == 0 &&
                packet.ProtocolId == (ushort)ServerNotification.ITEM_LIST &&
                character.selectedCharacterValid)
            {
                lastItemLockSync = [];
                if (!syncItemLocks(true))
                    return Fail("item-locks");
            }

            if (packet.Type == 0 && (packet.ProtocolId == 27 || packet.ProtocolId == 30))
            {
                DnfLog.Info(
                    "server",
                    $"Citris party queued packet character={character.selectedCharacter.CharacterId} " +
                    $"opcode={packet.ProtocolId} dungeon={character.dungeon.activeDungeonId} " +
                    $"loading={(character.dungeon.dungeonLoadingPending ? 1u : 0u)}");
            }

            if (packet.Type == 0 &&
                (packet.ProtocolId == 23 || packet.ProtocolId == 24) &&
                (packet.ProtocolId == 24 ||
                 (packet.Body.Length >= 2 && BinaryHelpers.RdU16(packet.Body.AsSpan(0, 2)) == character.selectedActorId)))
            {
                DnfLog.Info(
                    "server",
                    $"Citris self area packet character={character.selectedCharacter.CharacterId} " +
                    $"actor={character.selectedActorId} opcode={packet.ProtocolId} " +
                    $"bytes={packet.Body.Length} body={ChannelCodec.HexPrefix(packet.Body, 32)}");
            }

            if (packet.ProtocolId == 30 &&
                character.dungeon.partyLoading is not null &&
                character.dungeon.dungeonLoadingPending)
            {
                character.dungeon.dungeonLoadingPending = false;
                if (character.dungeon.World().roomPlayStarted == 0)
                    character.dungeon.World().roomPlayStarted = TickMs();
                character.dungeon.partyLoading = null;
                if (!syncCof() || !syncEvents(false) || (character.dungeon.towerFloor == 0 && !syncFatigue(true)))
                    return Fail("packet30-sync");
            }
        }

        if (!receivePartyDungeon())
            return Fail("receive-party-dungeon");
        if (!flushPartyDungeon())
            return Fail("flush-party-dungeon");

        var gmCommands = new List<string>();
        services.Town.DrainGmCommands(character.actorConnection, gmCommands);
        if (gmCommands.Count > 0)
            DnfLog.Info("gm", $"online GM command drained count={gmCommands.Count}");
        foreach (string cmdText in gmCommands)
        {
            if (string.IsNullOrEmpty(cmdText) || cmdText.Contains('\0'))
                continue;

            if (!ClientText.EncodeClientText(cmdText, 256, out byte[] cmdBytes))
            {
                byte[] utf8 = Encoding.UTF8.GetBytes(cmdText);
                if (utf8.Length == 0 || utf8.Length >= 256 || utf8.AsSpan().IndexOf((byte)0) >= 0)
                    continue;
                cmdBytes = utf8;
            }

            if (cmdBytes.Length == 0 || cmdBytes.Length >= 256 || cmdBytes.AsSpan().IndexOf((byte)0) >= 0)
                continue;

            var chatBody = new ByteBuffer(11 + cmdBytes.Length);
            chatBody.U8(0);
            chatBody.U16(0);
            chatBody.U32(0);
            chatBody.U32((uint)cmdBytes.Length);
            chatBody.Append(cmdBytes);

            var gmChat = new WireFrame
            {
                Type = 1,
                ProtocolId = (ushort)ClientCommand.CHAT,
                Body = chatBody.Raw(),
            };
            if (Handle_CHAT(gmChat) == DispatchResult.Disconnect)
                return Fail("gm-chat");
        }

        // 2026-12-20 phase11: GM 调试口 op=simcmd 注入的模拟上行帧（用于无客户端 UI 入口时的协议级验证，如副职业制作/附魔/分解）。
        var simFrames = new List<WireFrame>();
        services.Town.DrainSimFrames(character.actorConnection, simFrames);
        foreach (WireFrame simFrame in simFrames)
        {
            if (simFrame.Type == 255)
                continue;
            DnfLog.Info("gm", $"simcmd dispatch id={simFrame.ProtocolId} bodyLen={simFrame.Body.Length}");
            if (Dispatch(simFrame) == DispatchResult.Disconnect)
                return Fail("sim-frame");
        }

        return true;
    }

    private static bool GuildSkillsEqual(IReadOnlyList<GuildSkillLevel> left, IReadOnlyList<GuildSkillLevel> right)
    {
        if (left.Count != right.Count)
            return false;

        for (int i = 0; i < left.Count; i++)
        {
            if (left[i].Id != right[i].Id || left[i].Level != right[i].Level)
                return false;
        }
        return true;
    }
}
