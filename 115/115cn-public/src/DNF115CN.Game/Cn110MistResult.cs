using System;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115AsrahanPrePreparation
{
    // The same persisted claim is used after reconnect and on network delivery retries.
    private async Task PublishMistResult(AsrahanPreRun run, AsrahanPreBattle.Participant p,
        DateTimeOffset now, CancellationToken ct)
    {
        var stamp = p.Connection.Session.ReadIdentity();
        bool CurrentR600() => stamp.Account == p.Account && stamp.Character == p.Character &&
            p.Connection.Session.Owns(stamp) && !p.Connection.Disconnected.IsCancellationRequested;
        if (!CurrentR600()) return;
        if (!p.ClearSent)
        {
            await adventure.ClearAsrahanPreAsync(p, ct);
            if (!CurrentR600()) return;
            p.ClearSent = true;
        }
        if (run.SucceededAt is not { } cleared || now < cleared.AddSeconds(rules.Times.Movie))
            return;

        var id = run.Id.ToString("N");
        var owner = new SpecialDungeonOwner(p.Account, p.Character);
        if (!await PrepareMistClaimAsync(runs, rewards, SpiralQuest, characters, owner, id, now,
            CurrentR600,
            async () =>
            {
                if (p.ResultWaiting) return;
                await Return(p, run, waiting: true, ct);
                if (!CurrentR600()) return;
                p.ResultWaiting = true;
            })) return;
        if (!CurrentR600()) return;
        if (!p.RewardSent)
        {
            await inventory.SendBagsAsync(p.Connection, characters.Find(p.Account, p.Character), ct);
            if (!CurrentR600()) return;
            await adventure.PublishAsrahanPreQuests(p.Connection, ct);
            if (!CurrentR600()) return;
            await Send(p.Connection, 0, 2433, awards.View(run), ct);
            if (!CurrentR600()) return;
            p.RewardSent = true;
        }
        if (!CurrentR600()) return;
        Commit(owner, id, "result-waiting:" + p.Character, now, next =>
        {
            if (!next.Exited.Contains(p.Character) && !next.Exit(p.Character))
                throw new System.IO.InvalidDataException("Mist result claim belongs to another character");
        });
    }
}
