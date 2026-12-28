namespace Citris60.Server;

/// <summary>
/// 地下城前置任务准入校验与深渊选图会话桥接方法
/// （对应 C++ session/dungeon_admission.cpp 与 hell_selection.h 会话适配）。
/// </summary>
public sealed partial class ServerSession
{
    internal bool dungeonQuestAccess(long owner, CharacterRecord current, ushort dungeon)
    {
        if (services.Pvf is null)
            return false;
        if (services.Characters.GmEnabled(owner))
            return true;

        var catalog = PvfScriptHelpers.ParseItemList(services.Pvf.ReadText("worldmap/worldmap.lst"));
        var required = new List<ushort>();
        foreach (var entry in catalog)
        {
            if (!QuestRules.QuestNumbers(
                    QuestRules.ReadQuestFields(services.Pvf.ReadText("worldmap/" + DungeonLoader.LowerPath(entry.Value))),
                    "[dungeon]",
                    out List<int> rows) ||
                (rows.Count % 2) != 0)
            {
                return false;
            }

            for (int i = 0; i < rows.Count; i += 2)
            {
                if (rows[i] != dungeon)
                    continue;
                if (rows[i + 1] == -1)
                    return true;
                if (rows[i + 1] <= 0 || rows[i + 1] > ushort.MaxValue)
                    return false;
                ushort reqQuestId = (ushort)rows[i + 1];
                if (services.QuestCatalog.ContainsKey(reqQuestId))
                    required.Add(reqQuestId);
            }
        }

        if (required.Count == 0)
            return true;

        List<ushort> completed = services.Characters.CompletedQuests(current.CharacterId);
        foreach (ushort quest in required)
        {
            if (completed.Contains(quest))
                return true;
            foreach (CharacterQuest active in current.Quests)
            {
                if (active.Id == quest)
                    return true;
            }
        }

        DnfLog.Info("server", $"Citris dungeon quest admission denied character={current.CharacterId} dungeon={dungeon}");
        return false;
    }

    private static List<HellSelectionPartyMember>? ToHellSelectionPartyMembers(PartyEntrySnapshot? party)
    {
        if (party is null)
            return null;

        var result = new List<HellSelectionPartyMember>(party.Members.Length);
        foreach (PartyEntryMember member in party.Members)
        {
            result.Add(new HellSelectionPartyMember
            {
                Connected = member.Connection is not null,
                ActorId = member.Connection?.ActorId ?? 0,
                AccountId = member.State.AccountId,
                Slot = member.State.Slot,
                CharacterId = member.State.CharacterId,
                Name = member.State.Name,
            });
        }
        return result;
    }

    private bool ClaimSelectionDifficultyNoticeForSession(long account, CharacterRecord leader, out bool show)
    {
        return HellSelectionRules.ClaimSelectionDifficultyNotice(
            services.Pvf,
            account,
            leader,
            services.Characters.ClaimDungeonDifficultyNotice,
            out show);
    }

    private byte[] BuildHellSelectionForSession(
        CharacterRecord leader,
        uint percent,
        PartyEntrySnapshot? party,
        byte soloSlot,
        bool difficultyNotice,
        out bool regionHasHell)
    {
        ushort? soloActorId = party is null
            ? services.Town.FindOnlineCharacter(leader.CharacterId)?.ActorId
            : null;

        return HellSelectionRules.BuildHellSelection(
            services.Pvf,
            leader,
            abyssAwareCompletedQuests,
            services.Characters.ReadAltarEntryCounts,
            out regionHasHell,
            services.Characters.Get,
            soloActorId,
            percent,
            ToHellSelectionPartyMembers(party),
            soloSlot,
            difficultyNotice,
#if VANILLA
            false);
#else
            services.Characters.ReadModSwitch(ModSwitches.ExtremeAltar));
#endif
    }

    /// <summary>
    /// 2026-12-20 phase12 深渊燃魂：已解锁深渊模式的角色，在选图面板（BuildHellSelection）口径下视同完成全部 [hell quest]，
    /// 与 DungeonEntryHandler 入图时的 bypassQuest 保持一致。
    /// </summary>
    private IReadOnlyCollection<ushort> abyssAwareCompletedQuests(long characterId)
    {
#if VANILLA
        return services.Characters.CompletedQuests(characterId);
#else
        IReadOnlyCollection<ushort> done = services.Characters.CompletedQuests(characterId);
        AbyssSettings abyss = services.Abyss;
        if (abyss.HellQuestIds.Count == 0 || !abyss.IsUnlocked(characterId))
            return done;
        var merged = new HashSet<ushort>(done);
        foreach (ushort id in abyss.HellQuestIds)
            merged.Add(id);
        return merged;
#endif
    }

    private List<ushort> MissingHellTicketsForSession(
        IReadOnlyList<EntryItemCost> costs,
        long soloCharacter,
        ushort soloSlot,
        PartyEntrySnapshot? party)
    {
        return HellSelectionRules.MissingHellTickets(
            costs,
            soloCharacter,
            soloSlot,
            ToHellSelectionPartyMembers(party),
            services.Characters.ListItems);
    }

    private bool BuildHellEntryMessagesForSession(
        IReadOnlyList<EntryItemCost> costs,
        CharacterRecord solo,
        IReadOnlyList<ushort> missing,
        PartyEntrySnapshot? party,
        out List<WireFrame> messages)
    {
        return HellSelectionRules.BuildHellEntryMessages(
            services.Pvf,
            costs,
            solo,
            missing,
            ToHellSelectionPartyMembers(party),
            services.Characters.ListItems,
            out messages);
    }
}
