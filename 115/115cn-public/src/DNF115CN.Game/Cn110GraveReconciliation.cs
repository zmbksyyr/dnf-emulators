using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115GravePreparation
{
    // 1.1.0 RVA cfe880/cf93c0. Channel transfer is permitted only after disconnect.
	public Task ReconcileAsync(GameConnectionState c, CancellationToken ct) => ReconcileAsync(c, ct, null);

	public async Task ReconcileAsync(GameConnectionState c, CancellationToken ct, ActiveSpecialDungeonLookup? activeRuns)
	{
		if (!Live(c))
		{
			rosterSent.Remove(c.ConnectionId);
			bindingsSent.Remove(c.ConnectionId);
		}
		KeyValuePair<string, (SpecialDungeonOwner, GameConnectionState)>[] array = pending.Where((KeyValuePair<string, (SpecialDungeonOwner Owner, GameConnectionState Connection)> p) => p.Value.Connection == c).ToArray();
		for (int num = 0; num < array.Length; num++)
		{
			var (text2, tuple2) = array[num];
			if ((!Live(c) || !(Owner(c) == tuple2.Item1)) && Disconnect(tuple2.Item1, text2, c.ConnectionId))
			{
				pending.Remove(text2);
			}
		}
		GraveBattle[] array2 = battles.Values.Where((GraveBattle graveBattle) => graveBattle.Connection == c).ToArray();
		foreach (GraveBattle b in array2)
		{
			if (Live(c) && Owner(c) == b.Owner)
			{
				GraveRun graveRun = runs.Find(b.Owner, b.RunId, Clock.GetUtcNow());
				if (graveRun != null && graveRun.Closed)
				{
					var graveOwnerR1600 = c.Session.ReadIdentity();
					await Return(b, graveRun, ct);
					if (c.Session.Owns(graveOwnerR1600) && Live(c) && Owner(c) == b.Owner &&
						battles.TryGetValue(b.RunId, out GraveBattle currentBattleR1600) &&
						ReferenceEquals(currentBattleR1600, b)) battles.Remove(b.RunId);
				}
			}
			else if (Disconnect(b.Owner, b.RunId, c.ConnectionId))
			{
				battles.Remove(b.RunId);
				if (c.QuestAdventure == b.State)
				{
					c.QuestAdventure = null;
				}
			}
		}
		SettleActive();
		if (!Live(c) || adventure == null)
		{
			return;
		}
		SpecialDungeonOwner owner = Owner(c);
		var savedSpecialDungeon = counters.FindActive(owner.Account, owner.Character, activeRuns);
		if (savedSpecialDungeon?.Content != "grave")
		{
			if ((object)savedSpecialDungeon == null && c.QuestAdventure == null)
			{
				await PublishRoster(c, ct);
			}
			return;
		}
		DateTimeOffset now = Clock.GetUtcNow();
		GraveRun graveRun2 = runs.Find(owner, savedSpecialDungeon.RunId, now);
		if (graveRun2.Closed || (graveRun2.Connection != 0 && (graveRun2.Server != c.Cn115ServerNo || graveRun2.Channel != c.Cn115ChannelNo)) || (c.QuestAdventure != null && c.QuestAdventure.Grave?.RunId != savedSpecialDungeon.RunId))
		{
			return;
		}
		active[savedSpecialDungeon.RunId] = owner;
		if (!graveRun2.Owns(owner, c.ConnectionId))
		{
			if (graveRun2.Connection != 0L)
			{
				return;
			}
			string text3 = $"reconnect:{process}:{c.ConnectionId}:{graveRun2.Attempt}:{graveRun2.DisconnectedAt?.UtcTicks}:{c.Cn115ServerNo}:{c.Cn115ChannelNo}";
			if ((object)runs.Execute(owner, savedSpecialDungeon.RunId, text3, Encoding.UTF8.GetBytes(text3), now, (GraveRun r) =>
			{
				if (!r.Reconnect(owner, c.ConnectionId, now, c.Cn115ServerNo, c.Cn115ChannelNo))
				{
					throw new InvalidDataException("Grave reconnect expired");
				}
				return new GraveRunStore.Transition(new byte[1] { 1 });
			}) == null)
			{
				return;
			}
		}
		StartTimer();
		await Advance(c, savedSpecialDungeon.RunId, ct);
	}

}
