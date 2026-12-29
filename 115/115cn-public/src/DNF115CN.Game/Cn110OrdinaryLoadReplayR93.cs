using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    private async Task ReplayOrdinaryLoadR93Async(
        GameConnectionState connection,
        QuestAdventureState run,
        CancellationToken ct)
    {
        var ownerR640 = connection.Session.ReadIdentity();
        bool CurrentR640() => connection.Session.Owns(ownerR640) &&
            ReferenceEquals(connection.QuestAdventure,run) && !connection.Disconnected.IsCancellationRequested;
        if (!CurrentR640()) return;
        await Send(connection, 1, 37, Convert.FromHexString(run.Profile.LoadingAckHex), ct);
        if (!CurrentR640()) return;
        PvfAbyssRewards.Prepared? abyss = run.Abyss;
        if (abyss != null)
        {
            var (stateOp, counterOp, gradeOp) = AbyssNotiOpCodes(run.Profile.Id);
            byte[] partyState = run.EndkeeperOmen != null
                ? Cn115EndkeeperOmen.BuildPartyState(run.EndkeeperOmen, cleared: false)
                : Convert.FromHexString(_options.AbyssPartyStateHex);
            byte[] counterState = run.EndkeeperOmen != null
                ? Cn115EndkeeperOmen.BuildCounterState(run.EndkeeperOmen)
                : Convert.FromHexString(_options.AbyssCounterStateHex);
            await Send(connection, 0, stateOp, partyState, ct);
            if (!CurrentR640()) return;
            await Send(connection, 0, counterOp, counterState, ct);
            if (!CurrentR640()) return;
            await Send(connection, 0, gradeOp, AbyssGradeCn115.Build(abyss.PrimerGrade, abyss.OathGrade), ct);
            if (!CurrentR640()) return;
        }
        await Send(connection, 0, 30, Convert.FromHexString(run.Profile.LoadingResultHex), ct);
        if (!CurrentR640()) return;

        foreach (var death in run.DeathDrops)
        {
            byte[]? actor = run.CurrentRoom.Map.Records.FirstOrDefault(
                record => BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(6)) == death.Key);
            if (actor == null)
            {
                continue;
            }
            DungeonDropCn115.Drop[] drops = death.Value
                .Where(key => run.Drops[key].Room == run.Room &&
                    run.DropLayers.GetValueOrDefault(key, -1) == run.Layer &&
                    !run.PickedDrops.Contains(key))
                .Select(key => run.Drops[key].Drop)
                .ToArray();
            if (drops.Length != 0)
            {
                await SendGroundDeath(connection, run, death.Key, drops, actor, ct);
                if (!CurrentR640()) return;
            }
        }

        await ReplayBaseDeaths(connection, run, ct);
        if (!CurrentR640()) return;
        await Cn110LegacyHellDeaths.ReplayAsync(
            connection, run, packet => HandleAsync(connection, 39, packet, ct), ct);
        if (!CurrentR640()) return;
        await TunerReplayLoaded(connection, run, ct);
        if (!CurrentR640()) return;
        await SendBossEntrance(connection, run, ct);
        if (!CurrentR640()) return;
        await StartElevator(connection, run, ct);
        if (!CurrentR640()) return;

        if (run.Clear)
        {
            if (abyss != null)
            {
                byte[] complete;
                if (run.EndkeeperOmen != null)
                {
                    complete = Cn115EndkeeperOmen.BuildPartyState(run.EndkeeperOmen, cleared: true);
                }
                else
                {
                    complete = new byte[69];
                    complete[68] = 1;
                }
                await Send(connection, 0, AbyssNotiOpCodes(run.Profile.Id).State, complete, ct);
                if (!CurrentR640()) return;
            }
            await Send(connection, 0, 31, Convert.FromHexString(run.Profile.ClearHex), ct);
            if (!CurrentR640()) return;
        }
        else if (run.Profile.Graph)
        {
            await TryClear(connection, run, ct);
            if (!CurrentR640()) return;
        }
    }
}
