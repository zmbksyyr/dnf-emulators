namespace Citris60.Server;

/// <summary>
/// 地下城放弃/返回城镇（GIVEUP_GAME / EPLP_COMMAND / CITRIS_COMMAND_142）与开启选图界面（START_GAME）处理器
/// （对应 C++ handlers/dungeon_selection.cpp）。
/// CitrisCore 与 Citris2009 均支持 module 30 新手引导门控；仅 Hf2009 跳过门控直接下发选图通知。
/// </summary>
public sealed partial class ServerSession
{
    internal DispatchResult Handle_GIVEUP_GAME(WireFrame frame)
    {
        if (frame.ProtocolId == (ushort)ClientCommand.CITRIS_COMMAND_142 &&
            (character.dungeon.activeDungeonId != 0 || !character.selectedCharacterValid))
        {
            return DispatchResult.Continue;
        }

        if (frame.ProtocolId == (ushort)ClientCommand.EPLP_COMMAND)
        {
            if (character.dungeon.partyRun is not null &&
                !character.dungeon.partyReturnTogether &&
                partyRunSlot() != character.dungeon.partyRun.Leader)
            {
                return DispatchResult.Continue;
            }

            DungeonWorldState world = character.dungeon.World();
            bool settlementFinished = world.Altar is not null
                ? world.Altar.Finish.CurrentPhase() == AltarFinishState.Phase.Finished
                : character.dungeon.towerFloor != 0
                    ? character.dungeon.towerReward.Phase == 3
                    : character.dungeon.clearCards.SelectionClosed;

            if (!character.selectedCharacterValid ||
                !world.dungeonClearSent ||
                !character.dungeon.playResultSent ||
                !settlementFinished ||
                frame.Body.Length < 2 ||
                (frame.Body[0] != 1 && frame.Body[0] != 2) ||
                frame.Body[1] > 2)
            {
                return DispatchResult.Continue;
            }

            if (frame.Body[0] == 1 && character.dungeon.partyRun is not null)
            {
                using PartyRunGuard guard = lockPartyRun();
                if (character.dungeon.partyRun is { } activeRun &&
                    !character.dungeon.partyReturnTogether &&
                    activeRun.Members.Any(m =>
                        m.Active &&
                        m.Character != 0 &&
                        m.Character != character.selectedCharacter.CharacterId &&
                        m.Connection is { IsClosed: false } &&
                        m.SecretShopOpen))
                {
                    var blocked = new WireFrame
                    {
                        Type = 1,
                        ProtocolId = (ushort)ClientCommand.EPLP_COMMAND,
                        Body = [0, 19],
                    };
                    byte[] blockedBytes = new WireCodec(services.Config.Mode).EncodeServer(blocked);
                    return TcpServer.SendAll(client, blockedBytes) ? DispatchResult.Continue : DispatchResult.Disconnect;
                }
            }

            var reply = new WireFrame
            {
                Type = 1,
                ProtocolId = (ushort)ClientCommand.EPLP_COMMAND,
                Body = [1, frame.Body[0], frame.Body[1]],
            };
            var codec = new WireCodec(services.Config.Mode);
            byte[] bytes = codec.EncodeServer(reply);
            if (!TcpServer.SendAll(client, bytes))
                return DispatchResult.Disconnect;

            DnfLog.Info(
                "server",
                $"Citris settlement action phase={frame.Body[0]} action={frame.Body[1]} confirmed={(frame.Body[0] == 1 ? 1u : 0u)}");

            if (frame.Body[0] != 1)
                return DispatchResult.Continue;
        }

        if (!character.selectedCharacterValid)
            return DispatchResult.Continue;

        DnfLog.Info("server", $"Citris return-town request command={frame.ProtocolId}");

        if (frame.ProtocolId == (ushort)ClientCommand.CITRIS_COMMAND_142 &&
            character.dungeon.partyRun is null &&
            !character.dungeon.dungeonLoadingPending &&
            services.Parties.Count(character.selectedActorId) > 1)
        {
            if (services.Parties.EntrySnapshot(services.Town, character.actorConnection, out PartyEntrySnapshot members))
            {
                if (!returnPartySelection(members))
                    return DispatchResult.Continue;
                return flushTownPresence() ? DispatchResult.Continue : DispatchResult.Disconnect;
            }
        }

        if (frame.ProtocolId == (ushort)ClientCommand.EPLP_COMMAND &&
            character.dungeon.partyRun is not null &&
            character.dungeon.World().dungeonClearSent &&
            !character.dungeon.partyRun.Returning &&
            partyRunSlot() == character.dungeon.partyRun.Leader)
        {
            PartyDungeonRun run = character.dungeon.partyRun;
            run.Returning = true;
            character.dungeon.partyReturnTogether = true;
            foreach (PartyDungeonMember member in run.Members)
            {
                if (member.Active && member.Character != character.selectedCharacter.CharacterId)
                {
                    member.Events.Enqueue(new PartyDungeonEvent
                    {
                        Type = PartyDungeonEvent.Kind.ReturnAction,
                        Packet = frame.Clone(),
                    });
                }
            }
        }

        // Citris EPLP action 0 重试保存的选图；action 1 重新打开选图界面；action 2 返回城镇。
        // 跨返回城镇切换仅保留该单次普通重试，不保留上一次显式深渊模式。
        bool retry = frame.ProtocolId == (ushort)ClientCommand.EPLP_COMMAND && frame.Body[1] == 0;
        ushort retryDungeon = character.dungeon.activeDungeonId;
        byte retryDifficulty = character.dungeon.dungeonDifficulty;
        if (!returnToTown())
            return DispatchResult.Disconnect;

        if (retry)
        {
            character.dungeon.retryDungeonId = retryDungeon;
            character.dungeon.retryDifficulty = retryDifficulty;
        }

        return DispatchResult.Continue;
    }

    internal DispatchResult Handle_START_GAME(WireFrame frame)
    {
        DnfLog.Info(
            "server",
            $"Citris START_GAME received account={accountId} character={character.selectedCharacter.CharacterId} valid={character.selectedCharacterValid} " +
            $"activeDungeon={character.dungeon.activeDungeonId} loadingPending={character.dungeon.dungeonLoadingPending} " +
            $"partyRun={(character.dungeon.partyRun is not null ? 1 : 0)} town={character.selectedCharacter.Town} area={character.selectedCharacter.Area} " +
            $"body={frame.Body.Length}");

        if (!character.selectedCharacterValid)
            return DispatchResult.Continue;

        if (character.dungeon.activeDungeonId != 0 ||
            character.dungeon.dungeonLoadingPending ||
            character.dungeon.partyRun is not null)
        {
            return DispatchResult.Continue;
        }

        // Hf2009 前端不走 module 30 新手引导自动发图链路，直接跳过门控下发选图通知。
        if (!_frontend.SupportsBootstrapTutorial)
        {
            character.moduleDungeonRequestPending = false;
            character.moduleDungeonSelectPending = false;
        }

        // 自动重试会在 SELECT_DUNGEON 前先发一次 START_GAME；再次打开选图则放弃该重试并允许显式深渊。
        if (character.dungeon.retrySelectionOpened)
            character.dungeon.retryDungeonId = 0;
        character.dungeon.retrySelectionOpened = character.dungeon.retryDungeonId != 0;

        bool moduleGatePending = _frontend.SupportsBootstrapTutorial && character.moduleDungeonRequestPending;
        if (!moduleGatePending && services.Parties.Count(character.selectedActorId) > 1)
        {
            if (!services.Parties.EntrySnapshot(services.Town, character.actorConnection, out PartyEntrySnapshot party))
                return DispatchResult.Continue;

            if (services.Pvf is null || party.Identity is null || !party.Identity.Hell.Initialize(services.Pvf))
                return DispatchResult.Disconnect;

            var details = new List<WireFrame>();
            byte minimumLevel = byte.MaxValue;
            byte maximumLevel = 0;
            foreach (PartyEntryMember member in party.Members)
            {
                if (member.Connection is null)
                    continue;

                if (!services.Characters.Get(member.State.AccountId, member.State.Slot, out CharacterRecord current) ||
                    current.CharacterId != member.State.CharacterId)
                {
                    return DispatchResult.Continue;
                }

                minimumLevel = Math.Min(minimumLevel, current.Level);
                maximumLevel = Math.Max(maximumLevel, current.Level);
                details.Add(new WireFrame
                {
                    Type = 0,
                    ProtocolId = 2,
                    Body = WorldAndPvpPackets.BuildCharacterDetails(
                        current,
                        member.Connection.ActorId,
                        services.Characters.ListItems(current.CharacterId),
                        member.State.Channel),
                });
            }

            if (!ClaimSelectionDifficultyNoticeForSession(accountId, character.selectedCharacter, out bool difficultyNotice))
                return DispatchResult.Disconnect;

            byte[] selection = BuildHellSelectionForSession(
                character.selectedCharacter,
                party.Identity.Hell.Percent(),
                party,
                party.Leader,
                difficultyNotice,
                out bool regionHasHell);

            WireFrame? levelNotice = null;
            bool levelGap = regionHasHell && details.Count > 1 && maximumLevel - minimumLevel > 8;
            if (levelGap)
            {
                if (!HellSelectionRules.BuildHellLevelGapMessage(minimumLevel, maximumLevel, out WireFrame gapFrame))
                    return DispatchResult.Disconnect;
                levelNotice = gapFrame;
            }

            bool partySent = services.Parties.BeginSelection(
                services.Town,
                character.actorConnection,
                party,
                details,
                selection,
                levelNotice);

            if (levelGap)
            {
                DnfLog.Info(
                    "server",
                    $"Citris hell level-gap notice leader={character.selectedActorId} minimum={minimumLevel} maximum={maximumLevel} " +
                    $"difference={maximumLevel - minimumLevel} limit=8 members={details.Count} sent={(partySent ? 1u : 0u)}");
            }

            DnfLog.Info(
                "server",
                $"Citris party dungeon selection leader={character.selectedActorId} members={details.Count} sent={(partySent ? 1u : 0u)}");

            return partySent && !flushTownPresence() ? DispatchResult.Disconnect : DispatchResult.Continue;
        }

        PartyIdentity? soloParty = services.Parties.Get(character.selectedActorId);
        if (soloParty is not null && services.Pvf is not null && services.Parties.Count(character.selectedActorId) <= 1)
        {
            if (!soloParty.Hell.Initialize(services.Pvf))
                return DispatchResult.Disconnect;
            services.Parties.ResetSoloHell(character.selectedActorId, soloParty);
        }

        if (!services.Parties.HostSlot(services.Town, character.actorConnection, out byte hostSlot))
            return DispatchResult.Continue;

        // Command 15 回复固定为 { 0x00, 0x15 }，使客户端进入安全空操作分支而不弹出虚假“疲劳值为 0”提示框。
        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = (ushort)ClientCommand.START_GAME,
            Body = [0x00, 0x15],
        };
        var codec = new WireCodec(services.Config.Mode);
        byte[] replyBytes = codec.EncodeServer(reply);
        bool sent = TcpServer.SendAll(client, replyBytes);

        if (moduleGatePending)
        {
            character.moduleDungeonRequestPending = false;
            character.moduleDungeonSelectPending = true;
            DnfLog.Info("server", "Citris module-generated command 15 acknowledged");
        }
        else if (sent && character.selectedCharacterValid)
        {
            bool difficultyNotice = false;
            if (!character.tutorialActive &&
                !ClaimSelectionDifficultyNoticeForSession(accountId, character.selectedCharacter, out difficultyNotice))
            {
                return DispatchResult.Disconnect;
            }

            services.Town.EnterDungeon(character.actorConnection);
            if (!flushTownPresence())
                return DispatchResult.Disconnect;

            // 下发地下城选图三连通知包：3 = 角色状态切换为 1，26 = 房主槽位 HOST_INFO，27 = 选图/深渊预构建数据。
            (ushort ProtocolId, byte[] Body)[] notifications =
            [
                (3, WorldAndPvpPackets.BuildUserState(character.selectedActorId, 1)),
                ((ushort)ServerNotification.HOST_INFO, [hostSlot]),
                (27, BuildHellSelectionForSession(character.selectedCharacter, 0, null, hostSlot, difficultyNotice, out _)),
            ];

            foreach (var notification in notifications)
            {
                var notice = new WireFrame
                {
                    Type = 0,
                    ProtocolId = notification.ProtocolId,
                    Body = notification.Body,
                };
                byte[] noticeBytes = codec.EncodeServer(notice);
                bool noticeSent = TcpServer.SendAll(client, noticeBytes);
                DnfLog.Info(
                    "server",
                    $"Citris dungeon-select notification {notification.ProtocolId} sent ok={(noticeSent ? 1u : 0u)} body={notice.Body.Length}");

                if (!noticeSent)
                    break;
            }
        }

        DnfLog.Info(
            "server",
            $"Citris command 15 sent ok={(sent ? 1u : 0u)} tutorial={(character.tutorialActive ? 1u : 0u)}");

        return DispatchResult.Continue;
    }
}
