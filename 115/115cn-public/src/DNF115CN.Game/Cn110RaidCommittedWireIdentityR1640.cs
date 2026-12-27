#nullable enable
using System;
using System.IO;
using System.Threading.Tasks;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115RaidPreparation
{
    private Task<bool> PublishModernCommittedWireR1640Async(uint raid, GameConnectionState connection,
        string kind, ushort opcode, byte[] body, Func<Task<bool>> publish)
    {
        if (!kind.StartsWith("r1640:", StringComparison.Ordinal) || kind.Length > 160 || opcode == 0)
            throw new InvalidDataException("Invalid R1640 modern committed raid wire identity");
        Cn115RaidDirectory.Snapshot? snapshot = raids.Find(raid);
        if (snapshot?.RunId is not string id || connection.Session.AccountId is not long account ||
            connection.Session.SelectedCharacterId is not long character)
            return publish(); // Candidate/pre-admission traffic deliberately remains outside persistent checkpoints.
        ModernRaidRun? run = runs.Find(new SpecialDungeonOwner(account, character), id, Clock.GetUtcNow());
        if (run is null || !run.Owns(account, character, connection.ConnectionId))
            return publish();
        return PublishModernWireR700Async(run, connection, kind, opcode, body, publish);
    }
}

public sealed partial class Cn115LegacyRaidPreparation
{
    private Task<bool> PublishLegacyCommittedWireR1640Async(uint raid, GameConnectionState connection,
        string kind, ushort opcode, byte[] body, Func<Task<bool>> publish)
    {
        if (!kind.StartsWith("r1640:", StringComparison.Ordinal) || kind.Length > 160 || opcode == 0)
            throw new InvalidDataException("Invalid R1640 legacy committed raid wire identity");
        Cn115RaidDirectory.Snapshot? snapshot = raids.Find(raid);
        if (snapshot?.RunId is not string id || connection.Session.AccountId is not long account ||
            connection.Session.SelectedCharacterId is not long character)
            return publish(); // Candidate/pre-admission traffic deliberately remains outside persistent checkpoints.
        RaidRun? run = runs.Find(new SpecialDungeonOwner(account, character), id, Clock.GetUtcNow());
        if (run is null || run.Find(character) is not RaidRun.Member member || member.Expired ||
            member.Connection != connection.ConnectionId)
            return publish();
        return PublishLegacyWireR700Async(run, connection, kind, opcode, body, publish);
    }
}
