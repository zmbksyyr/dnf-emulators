using System;
using System.IO;
using System.Linq;
using System.Text;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Persists that one Mist member received the complete committed result chain:
/// result/state, inventory and quest projections, town state, every card row,
/// and the final card state. It does not create or grant any reward.
/// </summary>
internal static class Cn110MistMemberResultAckR118
{
	public static bool Confirmed(ModernRaidRun run, long character) =>
		run.RaidId == 11 && run.Acknowledgements.Contains(character);

	public static ModernRaidRun Confirm(
		ModernRaidRunStore runs,
		ModernRaidRun run,
		string id,
		long account,
		long character,
		string process,
		long connection,
		DateTimeOffset now)
	{
		if (run.RaidId != 11 || !run.IsFinalResult ||
			run.State is not (ModernRaidRun.RunState.Result or ModernRaidRun.RunState.Complete) ||
			!run.Members.Any(member => member.Account == account && member.Character == character) ||
			string.IsNullOrWhiteSpace(process) ||
			process.Length != 32 || connection <= 0 || !run.Owns(account, character, connection))
			throw new InvalidDataException("Mist result acknowledgement does not own the committed member");

		if (!run.Participants.Contains(character) || run.Acknowledgements.Contains(character))
			return run;

		var owner = new SpecialDungeonOwner(account, character);
		string key = $"mist-member-result-delivered:{character}:{process}:{connection}";
		byte[] identity = Encoding.UTF8.GetBytes(
			$"{id}|{account}|{character}|{run.PhaseIndex}|{process}|{connection}|complete");
		SpecialDungeonCommitResult? committed = runs.Execute(owner, id, key, identity, now, next =>
		{
			if (!next.Owns(account, character, connection) ||
				!next.Acknowledge(character) && !next.Acknowledgements.Contains(character))
				throw new InvalidDataException("Mist member result acknowledgement changed");
			return new ModernRaidRunStore.Transition([1], Array.Empty<SpecialDungeonEconomy>());
		});
		if (committed is null)
			throw new InvalidDataException("Mist member result acknowledgement conflicted");
		return runs.Find(owner, id, now)
			?? throw new InvalidDataException("Committed Mist run disappeared");
	}
}
