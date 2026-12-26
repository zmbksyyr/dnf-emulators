using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed partial class TotalWarBattle
{
    public sealed partial record Participant
    {
        public bool ClearSent { get; set; }
        public bool ClearAcknowledged { get; set; }
    }
}

public sealed partial class Cn115QuestAdventure
{
    internal Task SendTotalWarClearAsync(GameConnectionState c, int elapsedMilliseconds, CancellationToken ct)
    {
        byte[] body = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(body, elapsedMilliseconds);
        return Send(c, 0, 31, body, ct);
    }
}

public sealed partial class Cn115TotalWarPreparation
{
    // Native d0d0e0: the N31/C46 exchange precedes phase 3 and C1646.
    // These flags belong to the battle participant, not a character globally.
    private async Task PublishState(TotalWarRun run, CancellationToken ct)
    {
        string id = run.Id.ToString("N");
        var party = parties.FindRun(id);
        if (party == null || run.State == TotalWarRun.RunState.Result) return;
        byte[] state = Cn115TotalWarState.Build(run, Clock.GetUtcNow(), Wire);
        byte[] gauges = TotalWarCn115.Gauges(run.Battlefield.Gauges);
        foreach (var member in party.Members)
        {
            var c = member.Connection;
            if (c == null || !run.Owns(member.Account, member.Character, c.ConnectionId)) continue;
            var ownerR600 = c.Session.ReadIdentity();
            bool CurrentR600() => ownerR600.Account == member.Account && ownerR600.Character == member.Character &&
                c.Session.Owns(ownerR600) && run.Owns(member.Account,member.Character,c.ConnectionId) &&
                !c.Disconnected.IsCancellationRequested;
            if (!CurrentR600()) continue;
            var participant = battles.TryGetValue(id, out var battle)
                ? battle.Members.SingleOrDefault(p => p.Connection == c) : null;
            if (run.State == TotalWarRun.RunState.Succeeded && participant != null && !participant.ClearAcknowledged)
            {
                if (!participant.ClearSent && adventure != null)
                {
                    if (!await TrySend(c, 2283, gauges, ct)) continue;
                    if (!CurrentR600()) continue;
                    var beforeMovie = Cn115TotalWarState.Build(run, Clock.GetUtcNow(), Wire, suppressSuccessMovie: true);
                    if (!await TrySend(c, 2282, beforeMovie, ct)) continue;
                    if (!CurrentR600()) continue;
                    try
                    {
                        await adventure.SendTotalWarClearAsync(c, run.ElapsedMilliseconds, ct);
                        if (!CurrentR600()) continue;
                        participant.ClearSent = true;
                    }
                    catch (IOException ex)
                    {
                        log.Write(ProtocolLogLevel.Warn, "TOTAL-WAR", "Clear notification retained for retry: " + ex.Message, c.ConnectionId);
                    }
                }
                // Do not cache the suppressed phase as a movie projection.
                // C1646 remains gated on a successfully delivered phase 3.
                continue;
            }
            foreach (var (opcode, body) in new (ushort, byte[])[] { (2282, state), (2283, gauges) })
            {
                var key = (id, c.ConnectionId, opcode);
                if ((!projected.TryGetValue(key, out var old) || !old.AsSpan().SequenceEqual(body)) &&
                    await TrySend(c, opcode, body, ct) && CurrentR600()) projected[key] = body;
            }
        }
    }

    // Native d06400: a 77-byte C46 acknowledges notification, not combat proof.
    private async Task HandleTotalWarClearAsync(GameConnectionState c, Cn115PartyDirectory.Snapshot party,
        TotalWarRun run, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        if (frame.Length != 77) return;
        string id = run.Id.ToString("N");
        if (run.State == TotalWarRun.RunState.Succeeded && c.QuestAdventure?.TotalWar is { } battle && battle.RunId == id)
        {
            var participant = battle.Members.SingleOrDefault(p => p.Connection == c);
            if (participant is { ClearSent: true })
            {
                participant.ClearAcknowledged = true;
                await PublishState(run, ct);
                return;
            }
        }
        if (run.State != TotalWarRun.RunState.Result || !resultViews.Contains((id, c.ConnectionId))) return;
        var owner = new SpecialDungeonOwner(c.Session.AccountId!.Value, c.Session.SelectedCharacterId!.Value);
        string key = $"result-return:{owner.Character}";
        if (runs.Execute(owner, id, key, Encoding.UTF8.GetBytes(key), Clock.GetUtcNow(), next =>
        {
            if (!next.Acknowledge(owner.Character)) throw new InvalidDataException("Total War result owner changed");
            return new TotalWarRunStore.Transition(new byte[] { 1 }, Array.Empty<SpecialDungeonEconomy>());
        }) != null) await AdvanceAsync(party, ct);
    }
}
