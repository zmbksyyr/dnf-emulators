using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

// One party in an ordinary dungeon. Added after 1.0.3: every member holds its own run built from the same profile,
// because rewards and progress stay personal. Recording sniff-multi-20261102-220949 shows the shared entry, C37
// answered only when every member sent it, and each kill reaching every member. Room moves and settlement were
// not captured; they follow the same rule.
public sealed class Cn115PartyRun(GameConnectionState[] connections)
{
	public Dictionary<GameConnectionState, byte[]> Loading { get; } = new Dictionary<GameConnectionState, byte[]>();

	public GameConnectionState[] Members => connections.Where((GameConnectionState c) => !c.Disconnected.IsCancellationRequested && c.QuestAdventure?.Party == this).ToArray();
}

// Lets the frame loop reach the dungeon code: a member that left must not keep the others waiting on C37.
public sealed class Cn115PartyDungeon(Cn115PartyDirectory parties)
{
	public Cn115PartyDirectory Parties => parties;

	public Func<GameConnectionState, CancellationToken, Task>? ReleaseLoading { get; set; }

	public Func<GameConnectionState, bool, CancellationToken, Task<bool>>? Leave { get; set; }

	public async Task ObserveAsync(GameConnectionState c, CancellationToken ct)
	{
		QuestAdventureState run = c.QuestAdventure;
		if (ReleaseLoading != null && run?.Party != null && run.Party.Loading.Count != 0)
		{
			await ReleaseLoading(c, ct);
		}
	}
}
