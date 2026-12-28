namespace Citris60.Server;

/// <summary>
/// 组队地下城通关翻牌生成、全员结算包对齐下发与翻牌版本号增量同步
/// （1:1 对应 C++ session/party_settlement.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    internal bool preparePartyCards(int rank, uint clearedRooms, uint totalRooms)
    {
        PartyDungeonRun? run = character.dungeon.partyRun;
        if (run is null)
            return false;

        uint memberCount = run.ClearMemberCount != 0 ? run.ClearMemberCount : partyRunCount();
        float rankFactor = rank >= 0 && rank < services.ExperienceParametersData.Rank.Length
            ? services.ExperienceParametersData.Rank[rank]
            : 0f;

        for (int i = 0; i < run.Members.Length; i++)
        {
            PartyDungeonMember member = run.Members[i];
            if (!member.Active || member.Cards.Ready)
                continue;

            if (!services.RollClearCards(
                    character.dungeon.activeBasisLevel,
                    character.dungeon.dungeonDifficulty,
                    clearedRooms,
                    totalRooms,
                    run.World.dungeonKillsByKind.AsSpan(),
                    rankFactor,
                    out ClearCards rolled,
                    memberCount,
                    member.Account))
            {
                return false;
            }

            rolled.Allocation = run.Allocation;
            member.Cards = rolled;
        }

        int slot = partyRunSlot();
        if (slot < 0)
            return false;

        character.dungeon.clearCards = CloneClearCards(run.Members[slot].Cards);
        return true;
    }

    internal bool sendPartySettlement()
    {
        PartyDungeonRun? run = character.dungeon.partyRun;
        if (run is null)
            return true;

        int slot = partyRunSlot();
        if (slot < 0)
            return false;

        if (run.Members[slot].ResultSent)
            return true;

        var members = new ClearCards?[4];
        for (int i = 0; i < 4; i++)
        {
            PartyDungeonMember member = run.Members[i];
            if (!member.Active)
                continue;
            if (!member.ResultRequested)
                return true;
            members[i] = member.Cards;
        }

        var packet = new WireFrame
        {
            ProtocolId = 35,
            Body = DungeonAndTowerPackets.BuildClearReward(
                character.dungeon.clearCards,
                members,
                run.World.HellProgress is not null ? run.World.HellProgress.Percent() : 0u,
                EventStateHelpers.HasPartyEventExperienceField(character.eventPacket)),
        };

        var codec = new WireCodec(services.Config.Mode);
        byte[] bytes = codec.EncodeServer(packet);
        if (!TcpServer.SendAll(client, bytes))
            return false;

        run.Members[slot].ResultSent = true;
        return true;
    }

    internal byte[] currentCardSelection()
    {
        PartyDungeonRun? run = character.dungeon.partyRun;
        if (run is null)
            return DungeonAndTowerPackets.BuildCardSelection(character.dungeon.clearCards);

        var members = new ClearCards?[4];
        for (int i = 0; i < 4; i++)
        {
            if (run.Members[i].Character != 0 && run.Members[i].Cards.Ready)
                members[i] = run.Members[i].Cards;
        }
        return DungeonAndTowerPackets.BuildCardSelection(members);
    }

    internal bool publishPartyCards()
    {
        PartyDungeonRun? run = character.dungeon.partyRun;
        int slot = partyRunSlot();
        if (run is null || slot < 0)
            return false;

        run.Members[slot].Cards = CloneClearCards(character.dungeon.clearCards);
        run.CardRevision++;
        return syncPartyCards();
    }

    internal bool syncPartyCards()
    {
        PartyDungeonRun? run = character.dungeon.partyRun;
        int slot = partyRunSlot();
        if (run is null)
            return true;
        if (slot < 0)
            return false;

        PartyDungeonMember member = run.Members[slot];
        if (!member.ResultSent ||
            !character.dungeon.clearCards.SelectionStarted ||
            member.CardRevisionSent == run.CardRevision)
        {
            return true;
        }

        var packet = new WireFrame
        {
            Type = 1,
            ProtocolId = (ushort)ClientCommand.SELECT_CARD,
            Body = currentCardSelection(),
        };
        if (packet.Body.Length == 0)
            return false;

        byte[] bytes = new WireCodec(services.Config.Mode).EncodeServer(packet);
        if (!TcpServer.SendAll(client, bytes))
            return false;

        member.CardRevisionSent = run.CardRevision;
        DnfLog.Info(
            "server",
            $"Citris party cards delivered character={member.Character} revision={member.CardRevisionSent} body={BinaryHelpers.HexPrefix(packet.Body, 128)}");
        return true;
    }
}
