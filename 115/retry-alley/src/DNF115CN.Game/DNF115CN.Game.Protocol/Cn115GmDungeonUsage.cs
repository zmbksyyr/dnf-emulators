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

	/// <summary>规则源读不出时回落的额度：PVF 原值（不设 GM 上限），而不是整片封禁。</summary>
	private static readonly DungeonUsagePolicy PvfLimits = new DungeonUsagePolicy();

	private const int MaximumScope = 128;

	private readonly ConditionalWeakTable<GameConnectionState, DisplayState> displays = new ConditionalWeakTable<GameConnectionState, DisplayState>();

	public static string Scope(QuestAdventureState r)
	{
		return r.Legion?.RunId ?? r.Raid?.RunId ?? r.TotalWar?.RunId ?? r.Meister?.RunId ?? r.Castle?.RunId ?? r.Seon?.RunId ?? r.Oculus?.RunId ?? r.BlackPurgatory?.RunId ?? r.Tayberrs?.RunId ?? r.Assault?.RunId ?? r.Arbitrator?.RunId ?? r.AsrahanLibrary?.RunId ?? r.AsrahanScriptorium?.RunId ?? r.AsrahanPre?.RunId ?? r.Storm?.RunId ?? r.Watcher?.RunId ?? r.RubyCurse?.RunId ?? r.Grave?.RunId ?? r.Grief?.RunId ?? r.Dazzlement?.RunId ?? r.SpiritHeaven?.RunId ?? r.Inflorescence?.RunId ?? r.RunId;
	}

	/// <summary>
	/// 规则作用域校验：额度行按 (角色, 作用域, 副本) 落库，作用域必须是本次运行的身份，
	/// 副本必须是当前运行真正在打的副本，否则一次读坏的行会套到所有副本上。
	/// </summary>
	private static bool IsRunScope(string scope, uint dungeon)
	{
		return !string.IsNullOrWhiteSpace(scope) && scope.Length <= MaximumScope && dungeon != 0 && dungeon != uint.MaxValue;
	}

	/// <summary>取快照前的硬校验：作用域/副本不合法时抛错，绝不让错行的额度落库。</summary>
	private static void ValidateScope(string scope, uint dungeon)
	{
		if (!IsRunScope(scope, dungeon))
		{
			throw new InvalidDataException("Dungeon allowance requires a run identity and a dungeon identity");
		}
	}

	/// <summary>
	/// 解析当前副本的 GM 额度。规则源不可用（换/关 MOD 后规则文件与当前资源不符、读盘失败等）时
	/// 回落到 PVF 额度，避免"一条规则对所有副本失效"。
	/// </summary>
	private DungeonUsagePolicy Resolve(uint dungeon)
	{
		try
		{
			GmDungeonUsagePolicy rule = policy(dungeon);
			if (rule == null)
			{
				return PvfLimits;
			}
			// Cn115GmDungeonRules.UsagePolicy 的异常分支固定返回 (RuleId null, 0, 0)；
			// 正常"无匹配规则"返回 (null, null, null)。只有前者代表规则源读不出。
			if (!rule.RuleId.HasValue && rule.ReviveLimit.HasValue && rule.ReviveLimit.Value == 0 && rule.PotionLimit.HasValue && rule.PotionLimit.Value == 0)
			{
				return PvfLimits;
			}
			return new DungeonUsagePolicy(rule.RuleId, rule.ReviveLimit, rule.PotionLimit);
		}
		catch (Exception ex) when (((ex is InvalidOperationException || ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException) ? 1 : 0) != 0)
		{
			return PvfLimits;
		}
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
				string scope = Scope(run);
				uint dungeon = run.Profile.Id;
				ValidateScope(scope, dungeon);
				DungeonUsageSnapshot dungeonUsageSnapshot = store.Capture(valueOrDefault, valueOrDefault2, scope, dungeon, delegate
				{
					return Resolve(dungeon);
				});
				if (!string.Equals(dungeonUsageSnapshot.Scope, scope, StringComparison.Ordinal) || dungeonUsageSnapshot.Dungeon != dungeon)
				{
					throw new InvalidDataException("Dungeon allowance snapshot does not belong to the current run");
				}
				return dungeonUsageSnapshot;
			}
		}
		throw new InvalidDataException("Dungeon allowance requires a selected character");
	}

	/// <summary>
	/// 绑定运行时顺手预取额度（<see cref="GameConnectionState.QuestAdventure" /> 的 setter 用）。
	/// 作用域不合法（未选角、副本号非法、额度行不属于本次运行）时只是不预取并返回 false，
	/// 绝不把异常抛进切图主流程——否则一次坏行会让所有副本都进不去。
	/// </summary>
	public bool TryCapture(GameConnectionState connection, QuestAdventureState run)
	{
		try
		{
			Capture(connection, run);
			return true;
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is IOException || ex is InvalidOperationException) ? 1 : 0) != 0)
		{
			return false;
		}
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
		// 作用域不合法（未选角的运行、副本号非法）时不扣额度、也不写错作用域的额度行，
		// 让喝药/复活照常走完 —— 一次坏行不能让所有副本都失效。
		if (!IsRunScope(Scope(questAdventure), questAdventure.Profile.Id))
		{
			return null;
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
		if (view.Snapshot != null && (!string.Equals(view.Snapshot.Scope, Scope(run), StringComparison.Ordinal) || view.Snapshot.Dungeon != run.Profile.Id))
		{
			// 快照属于别的运行/副本：按作用域校验作废，重新取快照，不拿旧额度发通知。
			view.Dirty = true;
			view.Sent = null;
		}
		if (view.Dirty || view.Run != run || view.Account != connection.Session.AccountId || view.Character != connection.Session.SelectedCharacterId)
		{
			try
			{
				view.Snapshot = Capture(connection, run);
			}
			catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is IOException || ex is InvalidOperationException) ? 1 : 0) != 0)
			{
				// 额度取不到（作用域非法或存储异常）时只跳过本轮显示，不打断连接循环。
				view.Snapshot = null;
				view.Sent = null;
				return;
			}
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
