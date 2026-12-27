#nullable enable
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.SpecialDungeons;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115RaidPreparation
{
	internal Task<bool> SendRaidPartyNetworkPreludeAsync(
		IReadOnlyList<Cn115RaidDirectory.Member> squad,
		Cn115RaidDirectory.Member recipient,
		uint raidKey,
		string tag,
		CancellationToken ct,
		bool sendAppearances = true)
	{
		_ = squad;
		_ = raidKey;
		_ = tag;
		_ = ct;
		_ = sendAppearances;
		return Task.FromResult(recipient.Connection != null && Current(recipient));
	}

	internal static byte ResolveRaidSquadLeaderSeat(IReadOnlyList<Cn115RaidDirectory.Member> squad, long raidLeaderCharacter)
	{
		for (int i = 0; i < squad.Count; i++)
		{
			if (squad[i].Character == raidLeaderCharacter)
			{
				return checked((byte)i);
			}
		}
		return 0;
	}

	internal static long ResolveRaidSquadLeader(Cn115RaidDirectory.Snapshot group, byte party)
	{
		return ResolveDiregiePartyLeader(group, null, party);
	}

	internal static long ResolveDiregiePartyLeader(Cn115RaidDirectory.Snapshot? raid, ModernRaidRun? run, byte party)
	{
		byte normalized = party == 0 ? (byte)1 : party;
		long raidLeader = run?.Leader ?? raid?.Leader ?? 0;
		if (run != null)
		{
			ModernRaidRun.Member[] members = run.ActiveMembers
				.Where(m => (m.Party == 0 ? (byte)1 : m.Party) == normalized)
				.OrderBy(m => m.Seat)
				.ToArray();
			if (members.Length > 0)
			{
				if (members.Any(m => m.Character == raidLeader))
				{
					return raidLeader;
				}
				return members[0].Character;
			}
		}
		if (raid != null)
		{
			Cn115RaidDirectory.Member[] members = raid.Members
				.Where(m => (m.Party == 0 ? (byte)1 : m.Party) == normalized)
				.OrderBy(m => m.Seat)
				.ToArray();
			if (members.Length > 0)
			{
				if (members.Any(m => m.Character == raidLeader))
				{
					return raidLeader;
				}
				return members[0].Character;
			}
		}
		return raidLeader;
	}
}
