#nullable enable
using System;
using System.Text;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

internal static class Cn110RaidFailureDeliveryR175
{
    internal static ModernRaidRun? Confirm(
        ModernRaidRunStore runs, ModernRaidRun run, string id,
        long account, long character, string process, long connection,
        DateTimeOffset now)
    {
        ModernRaidRun.Checkpoint checkpoint = run.Capture();
        long phaseStarted = checkpoint.PhaseStartedAt?.ToUnixTimeMilliseconds() ?? long.MinValue;
        long deadline = run.Deadline?.ToUnixTimeMilliseconds() ?? long.MinValue;
        if (run.State != ModernRaidRun.RunState.Failed || phaseStarted <= 0 ||
            process.Length != 32 || connection <= 0 ||
            !run.Owns(account, character, connection))
            return null;

        var owner = new SpecialDungeonOwner(account, character);
        string key = $"failure-delivered-r175:{character}:{run.PhaseIndex}:{process}:{connection}";
        byte[] identity = Encoding.UTF8.GetBytes(
            $"{id}|{account}|{character}|{run.RaidId}|{run.PhaseIndex}|{phaseStarted}|{deadline}|{process}|{connection}");
        SpecialDungeonCommitResult? committed = runs.Execute(owner, id, key, identity, now, next =>
        {
            if (!next.ConfirmFailureDeliveryR175(account, character, run.PhaseIndex,
                    phaseStarted, deadline, process, connection))
                throw new System.IO.InvalidDataException("Modern raid failure delivery generation changed");
            return new ModernRaidRunStore.Transition([1], Array.Empty<SpecialDungeonEconomy>());
        });
        return committed is null ? null : runs.Find(owner, id, now);
    }
}
