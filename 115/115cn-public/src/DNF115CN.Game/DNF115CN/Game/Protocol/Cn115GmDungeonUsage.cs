using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Protocol.Handlers;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115GmDungeonUsage(SqliteDungeonUsageStore store, Func<uint, GmDungeonUsagePolicy> policy, IReadOnlySet<uint> potions)
{
	private sealed class DisplayState
	{
		public QuestAdventureState? Run;

		public long? Account;

		public long? Character;

		public DungeonUsageSnapshot? Snapshot;

		public (QuestAdventureState Run, int Maximum, int Used)? Sent;

		public bool Dirty = true;
	}

	private readonly ConditionalWeakTable<GameConnectionState, DisplayState> displays = new ConditionalWeakTable<GameConnectionState, DisplayState>();

	public static string Scope(QuestAdventureState r)
	{
		return r.Legion?.RunId ?? r.Raid?.RunId ?? r.TotalWar?.RunId ?? r.Meister?.RunId ?? r.Castle?.RunId ?? r.Seon?.RunId ?? r.Oculus?.RunId ?? r.BlackPurgatory?.RunId ?? r.Tayberrs?.RunId ?? r.Assault?.RunId ?? r.Arbitrator?.RunId ?? r.AsrahanLibrary?.RunId ?? r.AsrahanScriptorium?.RunId ?? r.AsrahanPre?.RunId ?? r.Storm?.RunId ?? r.Watcher?.RunId ?? r.RubyCurse?.RunId ?? r.Grave?.RunId ?? r.Grief?.RunId ?? r.Dazzlement?.RunId ?? r.SpiritHeaven?.RunId ?? r.Inflorescence?.RunId ?? r.RunId;
	}

	public DungeonUsageSnapshot Capture(GameConnectionState connection, QuestAdventureState run)
	{
		long? accountId = connection.Session.AccountId;
		if (accountId.HasValue)
		{
			long valueOrDefault = accountId.GetValueOrDefault();
			accountId = connection.Session.SelectedCharacterId;
			if (accountId.HasValue)
			{
				long valueOrDefault2 = accountId.GetValueOrDefault();
				return store.Capture(valueOrDefault, valueOrDefault2, Scope(run), run.Profile.Id, () =>
				{
					GmDungeonUsagePolicy gmDungeonUsagePolicy = policy(run.Profile.Id);
					return new DungeonUsagePolicy(gmDungeonUsagePolicy.RuleId, gmDungeonUsagePolicy.ReviveLimit, gmDungeonUsagePolicy.PotionLimit);
				});
			}
		}
		throw new InvalidDataException("Dungeon allowance requires a selected character");
	}

	public DungeonUsageDebit? Prepare(GameConnectionState connection, bool revive, uint item = 0u)
	{
		QuestAdventureState questAdventure = connection.QuestAdventure;
		if (questAdventure == null || (!revive && !potions.Contains(item)))
		{
			return null;
		}
		if (!revive)
		{
			displays.GetOrCreateValue(connection).Dirty = true;
		}
		DungeonUsageSnapshot dungeonUsageSnapshot = Capture(connection, questAdventure);
		if (questAdventure.Loaded && !questAdventure.Clear && !questAdventure.Settled && !questAdventure.DeferredLayerMove && !connection.WeiyangRecoveryPending)
		{
			if (!revive)
			{
				DungeonCharacterLife life = questAdventure.Life;
				if ((object)life != null && life.Dead)
				{
					goto IL_0078;
				}
			}
			return new DungeonUsageDebit(dungeonUsageSnapshot.Scope, dungeonUsageSnapshot.Dungeon, revive);
		}
		goto IL_0078;
		IL_0078:
		if ((revive ? dungeonUsageSnapshot.Policy.ReviveLimit : dungeonUsageSnapshot.Policy.PotionLimit).HasValue)
		{
			throw new InvalidDataException("GM dungeon allowance requires an active usable run");
		}
		return null;
	}

	public async Task NotifyAsync(GameConnectionState connection, CancellationToken ct)
	{
		DisplayState view = displays.GetOrCreateValue(connection);
		QuestAdventureState run = connection.QuestAdventure;
		if (connection.Disconnected.IsCancellationRequested || connection.Cn115KeyMaterial == null)
		{
			return;
		}
		if (run == null)
		{
			(QuestAdventureState, int, int)? sent = view.Sent;
			if (!sent.HasValue)
			{
				return;
			}
		}
		Func<bool>? gmPotionDisplayReady = connection.GmPotionDisplayReady;
		if (gmPotionDisplayReady == null || !gmPotionDisplayReady())
		{
			view.Sent = null;
			return;
		}
		if (run == null || !run.Loaded || run.Clear || run.Settled || !connection.Session.AccountId.HasValue || !connection.Session.SelectedCharacterId.HasValue)
		{
			(QuestAdventureState, int, int)? sent = view.Sent;
			if (sent.HasValue)
			{
				await Send(connection, 0, 0, 0u, ct).ConfigureAwait(continueOnCapturedContext: false);
				view.Sent = null;
			}
			return;
		}
		if (view.Dirty || view.Run != run || view.Account != connection.Session.AccountId || view.Character != connection.Session.SelectedCharacterId)
		{
			view.Snapshot = Capture(connection, run);
			view.Run = run;
			view.Account = connection.Session.AccountId;
			view.Character = connection.Session.SelectedCharacterId;
			view.Dirty = false;
		}
		int? num = view.Snapshot?.Policy.PotionLimit;
		if (num.HasValue)
		{
			int maximum = num.GetValueOrDefault();
			int used = Math.Min(maximum, view.Snapshot.Potions);
			(QuestAdventureState, int, int)? sent = view.Sent;
			QuestAdventureState questAdventureState = run;
			int num2 = maximum;
			int num3 = used;
			bool hasValue = sent.HasValue;
			int num4;
			if (!hasValue)
			{
				num4 = 0;
			}
			else if (!hasValue)
			{
				num4 = 1;
			}
			else
			{
				(QuestAdventureState, int, int) valueOrDefault = sent.GetValueOrDefault();
				num4 = ((valueOrDefault.Item1 == questAdventureState && valueOrDefault.Item2 == num2 && valueOrDefault.Item3 == num3) ? 1 : 0);
			}
			if (num4 == 0)
			{
				await Send(connection, maximum, used, run.Profile.Id, ct).ConfigureAwait(continueOnCapturedContext: false);
				view.Sent = (run, maximum, used);
			}
		}
	}

	private static Task Send(GameConnectionState connection, int maximum, int used, uint dungeon, CancellationToken ct)
	{
		byte[] array = new byte[16];
		BinaryPrimitives.WriteInt32LittleEndian(array, maximum);
		"GMP1"u8.CopyTo(array.AsSpan(4));
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(8), used);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(12), dungeon);
		byte[] array2 = Cn115PacketCipher.Transform(connection.Cn115KeyMaterial, 1584, array, encrypt: true);
		return connection.Sink.SendAsync(GamePacketCn115.Seal(0, 1584, array2), "N1584 local GM potion display", ct);
	}
}
