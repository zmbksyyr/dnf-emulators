namespace Citris60.Server;

/// <summary>
/// 地下城剧情暂停、加载确认（Command 40 / 297）与组队全员加载同步门闩处理器
/// （对应 C++ handlers/dungeon_loading.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    internal DispatchResult Handle_DUNGEON_EVENT_STORY_PAUSE(WireFrame frame)
    {
        if (!character.selectedCharacterValid || character.dungeon.activeDungeonId == 0 || frame.Body.Length < 2)
            return DispatchResult.Continue;

        byte pause = frame.Body[0];
        byte phase = frame.Body[1];
        if (pause > 1 || phase > 1)
            return DispatchResult.Continue;

        var body = new ByteBuffer(3);
        body.U16(character.selectedActorId);
        body.U8(pause);

        var notice = new WireFrame
        {
            Type = 0,
            ProtocolId = (ushort)ServerNotification.DUNGEON_EVENT_STORY_PAUSE,
            Body = body.Raw(),
        };

        bool sent = sendDungeonPacket(notice);
        DnfLog.Info(
            "server",
            $"Citris dungeon story pause actor={character.selectedActorId} pause={pause} phase={phase} party={partyRunCount()} sent={(sent ? 1u : 0u)}");

        return sent ? DispatchResult.Continue : DispatchResult.Disconnect;
    }

    internal DispatchResult Handle_CITRIS_COMMAND_297(WireFrame frame)
    {
        return acknowledgeDungeonLoading(frame, false);
    }

    internal DispatchResult Handle_FINISH_LOADING(WireFrame frame)
    {
        return acknowledgeDungeonLoading(frame, true);
    }

    internal DispatchResult acknowledgeDungeonLoading(WireFrame frame, bool canCommit)
    {
        var codec = new WireCodec(services.Config.Mode);
        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = frame.ProtocolId,
            Body = WorldAndPvpPackets.BuildCommandOk(),
        };
        byte[] bytes = codec.EncodeServer(reply);
        if (!TcpServer.SendAll(client, bytes))
            return DispatchResult.Disconnect;

        DungeonSessionState dungeon = character.dungeon;
        DnfLog.Info(
            "server",
            $"Citris loading character={character.selectedCharacter.CharacterId} actor={character.selectedActorId} " +
            $"dungeon={dungeon.activeDungeonId} command={frame.ProtocolId} pending={(dungeon.dungeonLoadingPending ? 1u : 0u)} " +
            $"tower={dungeon.towerFloor} commit={(canCommit ? 1u : 0u)} body={BinaryHelpers.HexPrefix(frame.Body, 64)}");

        if (!canCommit || !dungeon.dungeonLoadingPending)
            return DispatchResult.Continue;

        if (dungeon.partyLoading is not null)
        {
            PartyDungeonLoading loading = dungeon.partyLoading;
            lock (loading.Mutex)
            {
                if (loading.Committed)
                    return DispatchResult.Continue;

                int memberIndex = Array.IndexOf(loading.Members, character.actorConnection);
                if (memberIndex < 0)
                    return DispatchResult.Continue;

                if (!loading.Ready[memberIndex])
                {
                    loading.Ready[memberIndex] = true;
#if !VANILLA
                    // s194：组队进副本——该成员加载完成，记一次进本序号（供内辅无限霸体药水自动触发）
                    int infSeqP = services.Qol.NoteInfArmorDungeonEnter(character.selectedCharacter.CharacterId);
                    DnfLog.Info("qol", $"infarmor enter(party) character={character.selectedCharacter.CharacterId} seq={infSeqP}");
#endif
                }
                for (int slot = 0; slot < loading.Members.Length; slot++)
                {
                    if (loading.Members[slot] is not null && !loading.Ready[slot])
                        return DispatchResult.Continue;
                }

                if (!commitCofRoom())
                    return DispatchResult.Disconnect;

                loading.Committed = true;
                if (dungeon.partyRun is not null)
                    dungeon.partyRun.Loading = false;

                var commit = new WireFrame
                {
                    Type = 0,
                    ProtocolId = 30,
                    Body = new byte[4],
                };

                bool sent = true;
                foreach (TownPresence.Connection? peer in loading.Members)
                {
                    if (peer is not null)
                        sent = services.Town.Send(peer, commit) && sent;
                }

                DnfLog.Info("server", $"Citris party dungeon all members loaded dungeon={dungeon.activeDungeonId} sent={(sent ? 1u : 0u)}");
                return sent ? DispatchResult.Continue : DispatchResult.Disconnect;
            }
        }

        if (!commitCofRoom())
            return DispatchResult.Disconnect;

        // 新手教程不消耗疲劳；但 DNF.exe 收到 NOTI 29 (room_state=1) 时会先本地预扣 1 点显示疲劳，
        // 需在 NOTI 30 之前强制下发 NOTI 36 将客户端显示值校准回实际值，避免界面误显 155/156 并抑制扣疲劳动画。
        if (character.tutorialActive && !syncFatigue(inDungeonRoom: true, forceSend: true))
            return DispatchResult.Disconnect;

        var notice = new WireFrame
        {
            Type = 0,
            ProtocolId = 30,
            Body = new byte[4],
        };
        byte[] noticeBytes = codec.EncodeServer(notice);
        if (!TcpServer.SendAll(client, noticeBytes))
            return DispatchResult.Disconnect;

        if (!syncCof() || !syncEvents(false) || (dungeon.towerFloor == 0 && !syncFatigue(inDungeonRoom: true)))
            return DispatchResult.Disconnect;

        dungeon.World().roomPlayStarted = TickMs();
        dungeon.dungeonLoadingPending = false;
#if !VANILLA
        // s194：单/普通进副本——NOTI 30 已发，客户端进入第一间房可操作；记一次进本序号（供内辅无限霸体药水自动触发）
        {
            int infSeqS = services.Qol.NoteInfArmorDungeonEnter(character.selectedCharacter.CharacterId);
            DnfLog.Info("qol", $"infarmor enter character={character.selectedCharacter.CharacterId} dungeon={dungeon.activeDungeonId} seq={infSeqS}");
        }
#endif
        return DispatchResult.Continue;
    }
}
