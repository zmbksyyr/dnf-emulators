using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DNF115CN.Game.Protocol;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class DazzlementRunStore(SqliteSpecialDungeonStore store, SqliteInventoryStore inventory, SqliteDazzlementStore stashes, PvfDazzlementCatalog rules, Func<int, PvfLegacyRaidScene> scene, int disconnectSeconds, SqliteSpecialDungeonBindings bindings)
{
	public sealed record StashView(long Revision, DazzlementStash State);

	public sealed record Envelope(string Process, DazzlementRun.Checkpoint State);

	public sealed record Transition(byte[] Response)
	{
		public IReadOnlyList<SpecialDungeonQuestProgress> Quests { get; init; } = Array.Empty<SpecialDungeonQuestProgress>();
	}

	public const string Content = "dazzlement";

	private readonly string process = Guid.NewGuid().ToString("N");

	public Cn115GmDropRules? GmDrops { get; init; }

	private int RosterGroup => rules.Variants.Keys.Min();

	private byte[] Serialize(DazzlementRun run)
	{
		return JsonSerializer.SerializeToUtf8Bytes(new Envelope(process, run.Capture()));
	}

	public StashView? Stash(SpecialDungeonOwner owner, string period)
	{
		SavedDazzlement savedDazzlement = stashes.Read(owner, period);
		if ((object)savedDazzlement == null)
		{
			return null;
		}
		DazzlementStash dazzlementStash = ((savedDazzlement.Revision < 0) ? new DazzlementStash(rules, owner, period) : DazzlementStash.Restore(rules, JsonSerializer.Deserialize<DazzlementStash.Checkpoint>(savedDazzlement.Payload) ?? throw Bad("stash payload")));
		if (dazzlementStash.Owner != owner || dazzlementStash.Period != period)
		{
			throw Bad("stash owner/period");
		}
		return new StashView(savedDazzlement.Revision, dazzlementStash);
	}

	public StashView? TownStash(SpecialDungeonOwner owner, DateTimeOffset now)
	{
		string current = DazzlementStash.Week(now);
		foreach (string item in from p in stashes.Periods(owner)
			where string.CompareOrdinal(p, current) < 0
			select p)
		{
			StashView stashView = Stash(owner, item);
			if ((object)stashView != null)
			{
				DazzlementStash state = stashView.State;
				if (state != null && state.Pending)
				{
					return stashView;
				}
			}
		}
		return Stash(owner, current);
	}

	public long[] Roster(long account, string period)
	{
		return bindings.Read(account, RosterGroup, period);
	}

	public int DailyClears(SpecialDungeonOwner owner, DateTimeOffset now)
	{
		return store.Usage(owner.Account, owner.Character, "dazzlement", DazzlementStash.Day(now), "clear", -1);
	}

	private static DazzlementChange Change(StashView view)
	{
		return new DazzlementChange(view.State.Period, view.Revision, JsonSerializer.SerializeToUtf8Bytes(view.State.Capture()));
	}

	/// <summary>
	/// 每日通关计数（眩惑之塔的唯一入场次数额度：etc/towerofdazzlement.etc 没有入场次数段，
	/// 计数完全由服务端这一行给出）。
	/// PVF [dungeon type] 判定为塔类且 GM 未恢复原额度时：上界抬到 Unlimited，
	/// 并把"今日尚未通关"的期望值换成当前计数 —— 既不消费额度也不再拦第二次入场，
	/// 而计数本身照 +1 写入，翻牌/材料/分层的结算读数与奖励完全不变。
	/// </summary>
	private SpecialDungeonUsage ClearCredit(SpecialDungeonOwner owner, DateTimeOffset at, bool grant, int dungeon)
	{
		Cn115TowerEntryAllowance allowance = Cn115TowerEntryAllowance.For(dungeon);
		string day = DazzlementStash.Day(at);
		int maximum = allowance.Daily(1);
		int expected = ((maximum == 1) ? 0 : store.Usage(owner.Account, owner.Character, "dazzlement", day, "clear", -1));
		return new SpecialDungeonUsage(day, "clear", -1, grant ? 1 : 0, maximum, expected)
		{
			CheckOnly = !grant
		};
	}

	private SpecialDungeonEconomy Admission(DazzlementRun run, DateTimeOffset now)
	{
		StashView stashView = Stash(run.Owner, run.Period) ?? throw Bad("missing owner");
		if (run.Period != DazzlementStash.Week(now) || stashView.State.Cleared != run.Before || stashView.State.NextDungeon != run.Dungeon || stashView.State.MaterialClaimed)
		{
			throw Bad("entry progress");
		}
		return new SpecialDungeonEconomy(run.Owner, checked((uint)inventory.Gold(run.Owner.Account, run.Owner.Character)), 0u, 0u, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), Array.Empty<CashShopDelivery>(), Array.Empty<InventoryStackUpdate>(), new global::_003C_003Ez__ReadOnlySingleElementList<SpecialDungeonUsage>(ClearCredit(run.Owner, now, grant: false, run.Dungeon)))
		{
			Dazzlement = Change(stashView),
			CharacterBinding = new SpecialDungeonCharacterBinding(RosterGroup, run.Period, 5)
		};
	}

	private void Validate(DazzlementRun run, DateTimeOffset now)
	{
		if (run.DisconnectSeconds != disconnectSeconds)
		{
			throw Bad("recovery policy changed");
		}
		DazzlementRun.Restore(rules, scene(run.Dungeon), run.Capture(), now, disconnect: false);
	}

	public SpecialDungeonCommitResult? Create(SpecialDungeonOwner actor, DazzlementRun run, string key, byte[] identity, byte[] response, DateTimeOffset now)
	{
		run.FreezeGm(GmDrops?.Snapshot.Profile((uint)run.Dungeon, run.Encounter.Scene.Profile.Difficulty));
		Validate(run, now);
		if (actor != run.Owner || run.State != DazzlementRun.RunState.Ready)
		{
			throw Bad("creation owner/state");
		}
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(run.Id.ToString("N"), "dazzlement", rules.Fingerprint, -1L, Serialize(run)), new global::_003C_003Ez__ReadOnlySingleElementList<SpecialDungeonOwner>(actor), key, identity, response, new global::_003C_003Ez__ReadOnlySingleElementList<SpecialDungeonEconomy>(Admission(run, now)));
	}

	public DazzlementRun? Find(SpecialDungeonOwner actor, string? id, DateTimeOffset now)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (!(savedSpecialDungeon?.Content == "dazzlement"))
		{
			return null;
		}
		return Decode(savedSpecialDungeon, now);
	}

	public SpecialDungeonCommitResult? Admit(SpecialDungeonOwner actor, string id, long connection, DateTimeOffset now)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "dazzlement")
		{
			return null;
		}
		byte[] bytes = Encoding.UTF8.GetBytes("entry");
		SpecialDungeonCommitResult specialDungeonCommitResult = store.FindReceipt(actor.Account, actor.Character, id, "entry", bytes);
		if ((object)specialDungeonCommitResult != null)
		{
			return specialDungeonCommitResult;
		}
		if (savedSpecialDungeon.Closed)
		{
			return null;
		}
		DazzlementRun dazzlementRun = Decode(savedSpecialDungeon, now);
		if (!dazzlementRun.Start(connection, now))
		{
			return null;
		}
		SpecialDungeonEconomy item = Admission(dazzlementRun, now);
		Validate(dazzlementRun, now);
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(id, "dazzlement", rules.Fingerprint, savedSpecialDungeon.Revision, Serialize(dazzlementRun)), new global::_003C_003Ez__ReadOnlySingleElementList<SpecialDungeonOwner>(actor), "entry", bytes, new byte[1] { 1 }, new global::_003C_003Ez__ReadOnlySingleElementList<SpecialDungeonEconomy>(item));
	}

	public DazzlementRun[] RecoverOpen(DateTimeOffset now)
	{
		List<DazzlementRun> list = new List<DazzlementRun>();
		foreach (var item in store.OpenRuns("dazzlement"))
		{
			string text = "recover:" + process;
			if ((object)Execute(item.Owner, item.RunId, text, Encoding.UTF8.GetBytes(text), now, (DazzlementRun _) => new Transition(new byte[1] { 1 })) == null)
			{
				throw Bad("recovery conflict");
			}
			list.Add(Find(item.Owner, item.RunId, now));
		}
		return list.ToArray();
	}

	public SpecialDungeonCommitResult? Execute(SpecialDungeonOwner actor, string id, string key, byte[] identity, DateTimeOffset now, Func<DazzlementRun, Transition> transition)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "dazzlement")
		{
			return null;
		}
		SpecialDungeonCommitResult specialDungeonCommitResult = store.FindReceipt(actor.Account, actor.Character, id, key, identity);
		if ((object)specialDungeonCommitResult != null)
		{
			return specialDungeonCommitResult;
		}
		if (savedSpecialDungeon.Closed)
		{
			return null;
		}
		DazzlementRun run = Decode(savedSpecialDungeon, now);
		DazzlementRun.Checkpoint before = run.Capture();
		Transition transition2 = transition(run);
		SemiraidEncounter.Death[] array = run.Encounter.Deaths.Except(before.Encounter.Deaths).ToArray();
		bool flag = !before.StartedAt.HasValue && run.StartedAt.HasValue;
		if ((actor != run.Owner || before.Claimed != run.Claimed || before.Encounter.Deaths.Any((SemiraidEncounter.Death d) => !run.Encounter.Deaths.Contains(d)) || array.Length > 1 || array.Any((SemiraidEncounter.Death d) => d.Room != before.Encounter.Room || d.Layer != -1) || transition2.Quests.Any((SpecialDungeonQuestProgress q) => q.Owner != actor) || (transition2.Quests.Count > 0 && array.Length != 1)) | flag)
		{
			throw Bad("state/quest progression");
		}
		Validate(run, now);
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(id, "dazzlement", rules.Fingerprint, savedSpecialDungeon.Revision, Serialize(run), run.Closed), new global::_003C_003Ez__ReadOnlySingleElementList<SpecialDungeonOwner>(actor), key, identity, transition2.Response, Array.Empty<SpecialDungeonEconomy>(), transition2.Quests);
	}

	public SpecialDungeonCommitResult? Deposit(SpecialDungeonOwner actor, string id, Cn115ContentRewards delivery, DateTimeOffset now, IReadOnlyList<SpecialDungeonQuestProgress>? quests = null)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "dazzlement")
		{
			return null;
		}
		byte[] bytes = Encoding.UTF8.GetBytes("deposit");
		SpecialDungeonCommitResult specialDungeonCommitResult = store.FindReceipt(actor.Account, actor.Character, id, "deposit", bytes);
		if ((object)specialDungeonCommitResult != null)
		{
			return specialDungeonCommitResult;
		}
		if (savedSpecialDungeon.Closed)
		{
			return null;
		}
		DazzlementRun dazzlementRun = Decode(savedSpecialDungeon, now);
		if (dazzlementRun.Owner != actor || !dazzlementRun.Claim())
		{
			return null;
		}
		StashView stashView = Stash(actor, dazzlementRun.Period) ?? throw Bad("missing stash");
		PvfContentRewardRecipe.Selection[] selections = dazzlementRun.Rewards.Select((PvfDazzlementCatalog.Reward r) => checked(new PvfContentRewardRecipe.Selection((uint)r.Item, (uint)r.Count, null))).ToArray();
		Cn115ContentRewards.Draw[] items = delivery.ResolveSelections(selections, "dazzlement", new Random((int)dazzlementRun.Seed));
		if (!stashView.State.Deposit(dazzlementRun.Before, dazzlementRun.Dungeon, dazzlementRun.Seed, items, dazzlementRun.GmRewards))
		{
			return null;
		}
		DazzlementStash.Restore(rules, stashView.State.Capture());
		Validate(dazzlementRun, now);
		SpecialDungeonEconomy item = new SpecialDungeonEconomy(actor, checked((uint)inventory.Gold(actor.Account, actor.Character)), 0u, 0u, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), Array.Empty<CashShopDelivery>(), Array.Empty<InventoryStackUpdate>(), new global::_003C_003Ez__ReadOnlySingleElementList<SpecialDungeonUsage>(ClearCredit(actor, dazzlementRun.CompletedAt.Value, grant: true, dazzlementRun.Dungeon)))
		{
			Dazzlement = Change(stashView)
		};
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(id, "dazzlement", rules.Fingerprint, savedSpecialDungeon.Revision, Serialize(dazzlementRun))
		{
			// [SERVER_POLICY V5-W96] Only the first committed floor deposit earns a clear.
			// Returning to town and claiming the accumulated stash are not additional clears.
			Weekly96Content = new[] { new Weekly96CompletedContent(actor,
				"dazzlement-deposit:" + id, "dazzlement", dazzlementRun.Floor, checked((uint)dazzlementRun.Dungeon)) }
		}, new global::_003C_003Ez__ReadOnlySingleElementList<SpecialDungeonOwner>(actor), "deposit", bytes, new byte[1] { 1 }, new global::_003C_003Ez__ReadOnlySingleElementList<SpecialDungeonEconomy>(item), quests);
	}

	public SpecialDungeonCommitResult? ClaimRewards(SpecialDungeonOwner actor, string period, long viewedRevision, IReadOnlyList<DazzlementCn115.Choice> choices, Cn115ContentRewards delivery, DateTimeOffset now, string? activeRun = null, IReadOnlyList<SpecialDungeonQuestProgress>? quests = null)
	{
		string text = "stash:" + period + ":" + viewedRevision;
		string text2 = activeRun ?? new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"dazzlement-claim:{actor.Account}:{actor.Character}:{text}")).AsSpan(0, 16)).ToString("N");
		byte[] identity = JsonSerializer.SerializeToUtf8Bytes(choices);
		SpecialDungeonCommitResult specialDungeonCommitResult = store.FindReceipt(actor.Account, actor.Character, text2, text, identity);
		if ((object)specialDungeonCommitResult != null)
		{
			return specialDungeonCommitResult;
		}
		StashView stashView = Stash(actor, period);
		if ((object)stashView == null || stashView.Revision != viewedRevision)
		{
			return null;
		}
		Cn115ContentRewards.Draw[] array = stashView.State.Claim(choices, now);
		if (array == null)
		{
			return null;
		}
		Cn115ContentRewards.Delivery delivery2 = delivery.AllocateWithMail(inventory.List(actor.Account, actor.Character), array);
		if ((object)delivery2 == null || delivery2.Direct.Gold != 0)
		{
			return null;
		}
		DazzlementStash.Restore(rules, stashView.State.Capture());
		long num = now.ToUnixTimeSeconds();
		Guid request = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes("dazzlement-mail:" + text2 + ":" + text)).AsSpan(0, 16));
		SpecialDungeonEconomy item = checked(new SpecialDungeonEconomy(actor, (uint)inventory.Gold(actor.Account, actor.Character), 0u, 0u, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), delivery2.Direct.Inventory.NewItems, delivery2.Direct.Inventory.Updates, Array.Empty<SpecialDungeonUsage>())
		{
			Dazzlement = Change(stashView),
			Mail = ((delivery2.Mail.Length == 0) ? null : new SpecialDungeonMail(request, "眩惑之塔奖励", num, num + 2592000, delivery2.Mail))
		});
		SpecialDungeonCheckpoint state;
		if (activeRun != null)
		{
			SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, activeRun);
			if (savedSpecialDungeon?.Content != "dazzlement" || savedSpecialDungeon.Closed)
			{
				return null;
			}
			DazzlementRun dazzlementRun = Decode(savedSpecialDungeon, now);
			if (dazzlementRun.State != DazzlementRun.RunState.Succeeded || !dazzlementRun.Claimed)
			{
				return null;
			}
			state = new SpecialDungeonCheckpoint(text2, "dazzlement", rules.Fingerprint, savedSpecialDungeon.Revision, Serialize(dazzlementRun));
		}
		else
		{
			state = new SpecialDungeonCheckpoint(text2, "dazzlement-claim", rules.Fingerprint, -1L, JsonSerializer.SerializeToUtf8Bytes(stashView.State.Capture()), Closed: true);
		}
		return inventory.CommitSpecialDungeon(actor, state, new global::_003C_003Ez__ReadOnlySingleElementList<SpecialDungeonOwner>(actor), text, identity, new byte[1] { 1 }, new global::_003C_003Ez__ReadOnlySingleElementList<SpecialDungeonEconomy>(item), quests);
	}

	public SpecialDungeonCheckpoint PrepareBattleUse(SpecialDungeonOwner actor, string id, DateTimeOffset now, Func<DazzlementRun, bool> update)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "dazzlement" || savedSpecialDungeon.Closed)
		{
			throw Bad("battle use owner");
		}
		DazzlementRun dazzlementRun = Decode(savedSpecialDungeon, now);
		DazzlementRun.Checkpoint checkpoint = dazzlementRun.Capture();
		if (dazzlementRun.State != DazzlementRun.RunState.Fighting || !update(dazzlementRun))
		{
			throw Bad("battle use state");
		}
		if (JsonSerializer.Serialize(dazzlementRun.Capture()with
		{
			Dead = checkpoint.Dead,
			LifeGeneration = checkpoint.LifeGeneration,
			LifeX = checkpoint.LifeX,
			LifeY = checkpoint.LifeY
		}) != JsonSerializer.Serialize(checkpoint))
		{
			throw Bad("battle use transition");
		}
		Validate(dazzlementRun, now);
		return new SpecialDungeonCheckpoint(id, "dazzlement", rules.Fingerprint, savedSpecialDungeon.Revision, Serialize(dazzlementRun));
	}

	private DazzlementRun Decode(SavedSpecialDungeon saved, DateTimeOffset now)
	{
		Envelope envelope = JsonSerializer.Deserialize<Envelope>(saved.Payload) ?? throw Bad("checkpoint");
		DazzlementRun run = DazzlementRun.Restore(rules, scene(envelope.State.Dungeon), envelope.State, now, envelope.Process != process);
		if (saved.RunId != run.Id.ToString("N") || saved.RulesHash != rules.Fingerprint || saved.Closed != run.Closed || saved.Owners.Any((SpecialDungeonOwner o) => o != run.Owner) || (!saved.Closed && saved.Owners.Length != 1))
		{
			throw Bad("checkpoint identity");
		}
		Validate(run, now);
		return run;
	}

	private static InvalidDataException Bad(string reason)
	{
		return new InvalidDataException("Invalid Dazzlement storage " + reason);
	}
}
