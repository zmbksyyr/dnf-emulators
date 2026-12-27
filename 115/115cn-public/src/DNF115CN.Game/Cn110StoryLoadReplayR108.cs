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
    private async Task ReplayStoryLoadR108Async(
        GameConnectionState connection,
        QuestAdventureState run,
        CancellationToken ct)
    {
        await Send(connection, 1, 37, Convert.FromHexString(run.Profile.LoadingAckHex), ct);
        await Send(connection, 0, 30, Convert.FromHexString(run.Profile.LoadingResultHex), ct);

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
            }
        }

        await ReplayBaseDeaths(connection, run, ct);
        await Cn110LegacyHellDeaths.ReplayAsync(
            connection, run, packet => HandleAsync(connection, 39, packet, ct), ct);
        await TunerReplayLoaded(connection, run, ct);
        await SendBossEntrance(connection, run, ct);
        await StartElevator(connection, run, ct);

        if (run.Clear)
        {
            await Send(connection, 0, 31, Convert.FromHexString(run.Profile.ClearHex), ct);
        }
        else if (run.Profile.Graph)
        {
            await TryClear(connection, run, ct);
        }
    }
}
