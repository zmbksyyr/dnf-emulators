#nullable enable
using System;
using System.IO;
using System.Linq;
using DNF115CN.Game.Sessions;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

/// <summary>One authoritative path for the existing AzureMainRunStore and party state.</summary>
public sealed class Cn115AzureMainAdmission(Cn115PartyDirectory parties, AzureMainRunStore runs,
    SqliteSpecialDungeonStore store, ITimedSoloCatalog rules, Func<int, QuestAdventureProfile> scene,
    ICharacterStore characters, Cn115Fatigue fatigue, Cn115ContentRewards rewards,
    Func<PvfAzureMainRewards>? pool, Func<DateTimeOffset, string> week,
    Cn115SpecialChannelTown town, Cn115Inventory inventory, PvfSpecialChannelCatalog channels)
{
    private static InvalidDataException Invalid(string why) => new("Azure admission: " + why);
    public ITimedSoloCatalog Rules => rules;
    internal string LogTag => rules switch
    {
        PvfNightmareRotation { Challenge: true } => "NIGHTMARE-C",
        PvfNightmareRotation => "NIGHTMARE-N",
        PvfFinalTrialExpedition => "FINAL-TRIAL",
        PvfCastleExpedition => "CASTLE-SOLO",
        PvfAfterglowExpedition => "AFTERGLOW",
        PvfContagionRotation => "CONTAGION",
        PvfFeatExpedition => "FEAT-SOLO",
        PvfMoonLakeExpedition => "MOON-LAKE",
        PvfTempleExpedition => "TEMPLE-SOLO",
        PvfLibraryExpedition => "TURTLE-LIBRARY",
        _ => "AZURE-MAIN"
    };
    public AzureMainRunStore Runs => runs;
    public Cn115PartyDirectory Parties => parties;
    internal static SpecialDungeonOwner Owner(GameConnectionState c)
    {
        if (c.Session.State != SessionState.CharacterSelected || c.Session.AccountId is not long account ||
            c.Session.SelectedCharacterId is not long id || c.Disconnected.IsCancellationRequested)
            throw Invalid("not selected");
        return new(account, id);
    }

    private bool Matches(PartyCn115.CreateRequest request) => request.Mode == rules.PartyMode;
    public void ValidateRecruitment(GameConnectionState c, PartyCn115.CreateRequest request)
    {
        if (!Matches(request)) return;
        var owner = Owner(c);
        var role = characters.Find(owner.Account, owner.Character);
        if (role is null || town.Room(c) is not { } room || room.Type != rules.ChannelType || room.Town != rules.Recruiting.Town ||
            !town.Eligible(c, role) || !channels.ChannelMinimumFame.TryGetValue(room.Type, out var minimumFame) ||
            inventory.Fame(role) < minimumFame || !role.TutorialCompleted || role.Level < rules.MinimumLevel || c.QuestAdventure != null ||
            c.QuestDungeonMenu || request.Capacity is < 1 or > 4 || request.SlotFilters is not { Length: 8 } ||
            c.QuestTownId != rules.Recruiting.Town ||
            (c.QuestTownArea != rules.Recruiting.Index && c.QuestTownArea != rules.Waiting.Index))
            throw Invalid("recruitment level, town, or party configuration");
        if (rules is (PvfContagionRotation or PvfAfterglowExpedition or PvfCastleExpedition or PvfFinalTrialExpedition) && request.Capacity!=1) throw Invalid("solo capacity");
        if (rules is PvfFeatExpedition && (characters is not ICharacterProgressStore featProgress ||
            !featProgress.CompletedQuests(owner.Account,owner.Character).Contains((uint)PvfFeatExpedition.Unlock)))
            throw Invalid("Memory of Feat character prerequisite");
        if (rules is PvfMoonLakeExpedition && (characters is not ICharacterProgressStore moonProgress ||
            !moonProgress.CompletedQuests(owner.Account,owner.Character).Contains((uint)PvfMoonLakeExpedition.Unlock)))
            throw Invalid("Moon Lake character prerequisite");
        if (rules is PvfTempleExpedition && (characters is not ICharacterProgressStore templeProgress ||
            !templeProgress.CompletedQuests(owner.Account,owner.Character).Contains((uint)PvfTempleExpedition.Unlock)))
            throw Invalid("temple character prerequisite");
        if (rules is PvfNightmareRotation nightmare && (request.Capacity > nightmare.Capacity ||
            characters is not ICharacterProgressStore progress || !progress.CompletedQuests(owner.Account,owner.Character)
                .Contains((uint)PvfNightmareRotation.UnlockQuest))) throw Invalid("nightmare character prerequisite or capacity");
    }

    // [SERVER_POLICY] Single-participant instance. No silent reduction of a multi-member roster.
    internal AzureMainRun Start(GameConnectionState c, DateTimeOffset now, byte[] request, int actorStart)
    {
        if (!SpecialContentStartRequestCn115.TryRead(request, out var start) || start is null ||
            start.Raw0 != rules.StartContent || (rules is PvfContagionRotation contagion
                ? !contagion.Matches(now,start.Raw4) : start.Raw4 != 0)) throw Invalid("content");
        if (rules is PvfAzureMainCatalog && AzureMainCn115.ParseStart(request) != AzureMainCn115.StartContent)
            throw Invalid("azure content");
        var owner = Owner(c);
        var party = parties.Find(c) ?? throw Invalid("no party");
        if (!Matches(party.Options) || party.Closing || party.RunId != null || party.Leader != owner.Character ||
            party.Server != c.Cn115ServerNo || party.Channel != c.Cn115ChannelNo || party.Members.Length != 1 ||
            party.Members[0] is not { Seat: 0 } member || member.Connection != c || member.Account != owner.Account ||
            member.Character != owner.Character || store.Find(owner.Account, owner.Character) != null)
            throw Invalid("roster or previous instance");
        ValidateRecruitment(c, party.Options);
        if (c.QuestTownArea != rules.Waiting.Index) throw Invalid("waiting area required");
        string period = week(now);
        // Resolve the current, content-specific prize pool before paying. Never debit an unresolvable run.
        if (rules is not (PvfNightmareRotation or PvfFeatExpedition or PvfContagionRotation or PvfAfterglowExpedition) && (pool is null || pool().Equipment.Length == 0)) throw Invalid("reward pool");
        // These modes have no fatigue fee. Do not manufacture a zero-cost consumption.
        var cost = rules is PvfNightmareRotation { Challenge: true } or PvfFeatExpedition or PvfContagionRotation or PvfAfterglowExpedition ? null :
            fatigue.Quote(owner.Account, owner.Character, checked((ushort)rules.Fatigue), now) ?? throw Invalid("fatigue");
        var entry = new AzureMainRun.EntryContext(party.Server, party.Channel, party.Options,
            new(c.QuestTownId ?? throw Invalid("missing town"), c.QuestTownArea, c.QuestTownX, c.QuestTownY));
        var run = new AzureMainRun(rules, scene(rules.SelectMaze(Random.Shared).Index), owner, c.ConnectionId, actorStart, now, entry);
        string id = run.Id.ToString("N");
        // TryCommitRun holds the roster gate through the existing atomic fatigue/usage/checkpoint transaction.
        var bound = parties.TryCommitRun(c, party, id, new(owner.Account, owner.Character, member.Seat), () =>
            Owner(c) == owner && runs.Create(owner, run, period, cost, "entry", request, AzureMainCn115.StartReply(true)) != null);
        return bound is not null ? run : throw Invalid("admission conflict");
    }

    internal AzureMainRun Settle(AzureMainRun run, DateTimeOffset now)
    {
        if (run.StartContent != rules.StartContent || run.State != AzureMainRun.Phase.Succeeded || run.Exited) throw Invalid("uncleared");
        string id = run.Id.ToString("N");
        var owner = run.Owner;
        // [SERVER_POLICY] Keep entry and reward in the original period, including reconnects.
        var period = week(run.ReadyAt.AddSeconds(-rules.StartSeconds));
        if (!runs.FreezeRewards(owner, id, period, now, () => rewards.ResolveSelections(
                rules is PvfAfterglowExpedition afterglow ? afterglow.FullClear() :
                rules is PvfContagionRotation contagion ? contagion.KillReward() :
                rules is PvfFeatExpedition feat ? feat.FullClear() :
                rules is PvfNightmareRotation nightmare ? nightmare.Roll(Random.Shared) :
                    (pool ?? throw Invalid("reward pool"))().Roll(Random.Shared, new AzureMainLocalRewardPolicy()), rules.StorageKey, Random.Shared)) ||
            !runs.Claim(owner, id, now, rewards)) throw Invalid("pending settlement");
        var result = runs.Find(owner, id, now);
        return result is { Claimed: true, RewardsFrozen: true } ? result : throw Invalid("settlement readback");
    }
}
