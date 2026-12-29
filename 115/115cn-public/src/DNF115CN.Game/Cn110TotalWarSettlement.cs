using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.SpecialDungeons;

namespace DNF115CN.Game.Protocol;

internal static class Cn110TotalWarSettlementState
{
    // 1.1.0 RVA 112dc80. Success and abandon use distinct outcome bytes;
    // closing the scene overrides phase only, not the settlement outcome.
    internal static (int Phase, int Outcome) Select(TotalWarRun.RunState state, bool closingScene,
        bool suppressSuccessMovie = false)
    {
        int phase = closingScene ? 4 : state switch
        {
            TotalWarRun.RunState.Countdown => 1,
            TotalWarRun.RunState.Fighting or TotalWarRun.RunState.Suspended => 2,
            TotalWarRun.RunState.Succeeded => suppressSuccessMovie ? 2 : 3,
            TotalWarRun.RunState.Result or TotalWarRun.RunState.Complete or TotalWarRun.RunState.Abandoned => 5,
            _ => 4
        };
        int outcome = !suppressSuccessMovie &&
            (state is TotalWarRun.RunState.Succeeded or TotalWarRun.RunState.Result or TotalWarRun.RunState.Complete)
            ? 1 : state == TotalWarRun.RunState.Abandoned ? 2 : 0;
        return (phase, outcome);
    }
}

public sealed partial class Cn115TotalWarPreparation
{
    // 1.1.0 RVA d0c780: rewards must reach the client while the dungeon scene
    // still exists. N3 is deferred until after the final N2282 result state.
    private async Task PresentResult(GameConnectionState c, TotalWarRun run, CancellationToken ct)
    {
        var key = (run.Id.ToString("N"), c.ConnectionId);
        if (resultViews.Contains(key) || Awards == null || Inventory == null || Characters == null || adventure == null)
            return;
        try
        {
            var character = Characters.Find(c.Session.AccountId!.Value, c.Session.SelectedCharacterId!.Value)
                ?? throw new InvalidDataException("Missing Total War reward owner");
            var ownerR620 = c.Session.ReadIdentity();
            bool CurrentR620() => ownerR620.Account == character.AccountId && ownerR620.Character == character.Id &&
                c.Session.Owns(ownerR620) && run.Owns(character.AccountId,character.Id,c.ConnectionId) &&
                !c.Disconnected.IsCancellationRequested;
            if (!CurrentR620()) return;
            await Inventory.SendBagsAsync(c, character, ct);
            if (!CurrentR620()) return;
            if (!await TrySend(c, 2284, Awards.View(run), ct)) return;
            if (!CurrentR620()) return;
            await adventure.SendTotalWarResultPreludeAsync(c, ct);
            if (!CurrentR620()) return;
            if (!await TrySend(c, 2282, Cn115TotalWarState.Build(run, Clock.GetUtcNow(), Wire, closingScene: true), ct)) return;
            if (!CurrentR620()) return;
            if (c.QuestAdventure?.TotalWar is { } battle)
            {
                TotalWarBattle.Participant participant = battle.Members.Single(p => p.Connection == c);
                if (!CurrentR620()) return;
                participant.State.Settled = true;
                await adventure.NotifyCn110ContentCompletionAsync(c, participant.Account, participant.Character,
                    participant.State, "total-war", ct);
                if (!CurrentR620()) return;
                await adventure.ReturnTotalWarAsync(participant,
                    acknowledge: false, ct, restoreUserState: false);
                if (!CurrentR620()) return;
            }
            if (!await TrySend(c, 2282, Cn115TotalWarState.Build(run, Clock.GetUtcNow(), Wire), ct)) return;
            if (!CurrentR620()) return;
            await Cn115TownQuestRefresh.RestoreUserStateAsync(c, character.Id, ct);
            if (!CurrentR620()) return;
            resultViews.Add(key);
        }
        catch (IOException ex)
        {
            // Delivery only: rewards were frozen/committed by Awards.Complete.
            // A retry must never invoke settlement or grant items again.
            log.Write(ProtocolLogLevel.Warn, "TOTAL-WAR", "Result retained for retry: " + ex.Message, c.ConnectionId);
        }
    }
}

public sealed partial class Cn115QuestAdventure
{
    // 1.1.0 RVA 951570 sends N31 with one little-endian Int32 zero.
    internal Task SendTotalWarResultPreludeAsync(GameConnectionState c, CancellationToken ct)
        => Send(c, 0, 31, new byte[4], ct);

    // Native 9bc0c0 adds the last switch. Ordinary retreat keeps the former
    // default; successful settlement restores user state after its result UI.
    internal async Task ReturnTotalWarAsync(TotalWarBattle.Participant p, bool acknowledge,
        CancellationToken ct, bool restoreUserState = true)
    {
        if (p.Connection.QuestAdventure != p.State || p.Connection.Session.AccountId != p.Account ||
            p.Connection.Session.SelectedCharacterId != p.Character) return;
        var character = _characters.Find(p.Account, p.Character)
            ?? throw new InvalidDataException("Missing Total War return owner");
        var ownerR620 = p.Connection.Session.ReadIdentity();
        bool CurrentR620() => ownerR620.Account == p.Account && ownerR620.Character == p.Character &&
            p.Connection.Session.Owns(ownerR620) && ReferenceEquals(p.Connection.QuestAdventure,p.State) &&
            !p.Connection.Disconnected.IsCancellationRequested;
        if (!CurrentR620()) return;
        await Send(p.Connection, 0, 36, Convert.FromHexString(_options.TutorialReturnHex), ct);
        if (!CurrentR620()) return;
        if (acknowledge)
        {
            await Send(p.Connection, 1, 42, Convert.FromHexString(_options.LoadingAckHex), ct);
            if (!CurrentR620()) return;
        }
        await Cn115TownQuestRefresh.SendAsync(p.Connection, p.Character, character.TownState, _options, ct);
        if (!CurrentR620()) return;
        if (restoreUserState)
        {
            await Cn115TownQuestRefresh.RestoreUserStateAsync(p.Connection, p.Character, ct);
            if (!CurrentR620()) return;
        }
        p.Connection.QuestAdventure = null;
        p.Connection.QuestDungeonMenu = false;
        p.Connection.QuestObservedCinematics.Clear();
    }
}
